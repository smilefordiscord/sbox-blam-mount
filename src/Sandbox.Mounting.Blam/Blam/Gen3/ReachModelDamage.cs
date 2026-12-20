using System;
using System.Collections.Generic;
using System.Linq;
using Blam.Gen3.TagData;

namespace Blam.Gen3;

// What the destructible readers take from a model's damage info, in Halo 3's terms: a body vitality that sections are fractions of.
internal sealed record ModelDamage(
	float MaximumVitality,
	string IndirectMaterial,
	int IndirectSection,
	float MinimumStunDamage,
	float StunTime,
	float RechargeFraction,
	float HealthRechargeVelocity,
	bool CannotDie,
	List<BarrelDamageSection> Sections,
	List<DestructibleDamageConstraint> DamageConstraints,
	int BodySection,
	IReadOnlyList<float> RechargeFractions,
	bool TakesDamageForChildren = false,
	bool ParentNeverTakesDamage = false,
	bool PassesAreaDamageToChildren = false );

// Reach's damage info on the hlmt itself (docs/reach/damage.md): every vitality, the body's and the shields' too, is a damage section, and sections pass damage to each other.
internal static class ReachModelDamage
{
	// Damage info (at ModelOffsets.DamageModel): flags 0x0, maximum vitality 0x4, indirect material 0x8, indirect section 0xC, damage sections 0x14 (0xC0), damage constraints 0x20 (0x14).
	const int SectionSize = 0xC0;
	const int ResponseSize = 0xB0;

	// The section named body holds the object's own vitality, as on all 222 Reach models that have one.
	static readonly string BodyName = "body";

	// Reads the damage info, naming effects and damage effects through the caller, which records them; null when the model has no vitality.
	public static ModelDamage Read( TagEntry hlmt, Func<TagEntry, string> effect, Func<TagEntry, string> damageEffect )
	{
		var at = hlmt.Cache.Game.Offsets.Model;
		if ( at.DamageModel < 0 )
			return null;
		var info = hlmt.Data.At( at.DamageModel );
		var maximum = info.F32( 0x4 );
		if ( !(maximum > 0) )
			return null;

		var sections = info.Block( 0x14, SectionSize );
		var body = -1;
		for ( var i = 0; i < sections.Count && body < 0; i++ )
		{
			if ( sections[i].StringId( 0x0 ) == BodyName && string.IsNullOrEmpty( sections[i].StringId( 0xC ) ) )
				body = i;
		}

		// Sections are fractions of the model's vitality; the body's becomes 1 so they stay fractions of the body, as in Halo 3.
		var bodyShare = body >= 0 && sections[body].F32( 0x8 ) > 0 ? sections[body].F32( 0x8 ) : 1f;
		var result = new List<BarrelDamageSection>( sections.Count );
		for ( var i = 0; i < sections.Count; i++ )
			result.Add( Section( sections[i], i == body, bodyShare, effect, damageEffect ) );

		var constraints = new List<DestructibleDamageConstraint>();
		foreach ( var c in info.Block( 0x20, 0x14 ) )
		{
			if ( c.StringId( 0x0 ) is { Length: > 0 } physics )
				constraints.Add( new DestructibleDamageConstraint( physics, c.StringId( 0x4 ) ?? "", c.StringId( 0x8 ) ?? "", c.F32( 0xC ) ) );
		}

		float minimumStun = 0, stun = 0, velocity = 0, fraction = 1;
		List<float> steps = null;
		if ( body >= 0 )
		{
			// Body section: stun time 0x10, minimum stun damage 0x14, recharge time 0x18 (seconds from empty to full), recharge fractions 0x28 (4).
			var b = sections[body];
			stun = b.F32( 0x10 );
			minimumStun = b.F32( 0x14 );
			velocity = b.F32( 0x18 ) > 0 ? 1 / b.F32( 0x18 ) : 0;
			foreach ( var step in b.Block( 0x28, 4 ) )
				(steps ??= new()).Add( step.F32( 0 ) );
			fraction = steps is null ? 1 : steps.Max();
		}

		var modelFlags = info.U32( 0x0 );
		return new ModelDamage(
			maximum * bodyShare,
			info.StringId( 0x8 ) ?? "",
			info.I16( 0xC ),
			minimumStun,
			stun,
			fraction,
			velocity,
			(modelFlags & (1u << 2)) != 0,
			result,
			constraints,
			body,
			steps,
			(modelFlags & (1u << 0)) != 0,
			(modelFlags & (1u << 1)) != 0,
			(modelFlags & (1u << 4)) != 0 );
	}

	// Section (0xC0): name 0x0, flags 0x4, vitality fraction 0x8, shield material 0xC, instant responses 0x84 (0xB0), section damage transfers 0x90 (0x10).
	static BarrelDamageSection Section( TagView s, bool isBody, float bodyShare, Func<TagEntry, string> effect, Func<TagEntry, string> damageEffect )
	{
		var flags = s.U32( 0x4 );
		var mapped = isBody ? BarrelDamageSectionFlags.None : BarrelDamageSectionFlags.AbsorbsBodyDamage;
		if ( (flags & (1u << 1)) != 0 ) mapped |= BarrelDamageSectionFlags.TakesFullDamageWhenObjectDies;
		if ( (flags & (1u << 2)) != 0 ) mapped |= BarrelDamageSectionFlags.TakesFullDamageWhenObjectDestroyed;
		if ( (flags & (1u << 4)) != 0 ) mapped |= BarrelDamageSectionFlags.Headshotable;

		// A section that starts inactive has no health until something fills it (Armor Lock's shields).
		var vitality = (flags & 1u) != 0 ? 0 : s.F32( 0x8 ) / bodyShare;

		var responses = new List<BarrelInstantResponse>();
		foreach ( var r in s.Block( 0x84, ResponseSize ) )
		{
			if ( Response( r, effect, damageEffect ) is { } response )
				responses.Add( response );
		}

		// Transfer (0x10): flags 0x0 (to section 0, to parent 1, to children 2, direct 4, area exposed 5, area obstructed 6), amount 0x4, function 0x8 (0 percent, 1 points, 2 ceiling), section 0xA.
		List<BarrelDamageTransfer> transfers = null;
		foreach ( var t in s.Block( 0x90, 0x10 ) )
		{
			var tf = t.U32( 0x0 );
			var fnRaw = t.I16( 0x8 );
			if ( fnRaw < 0 || fnRaw > 2 )
				continue;
			var fn = (BarrelDamageTransferFunction)fnRaw;
			var amount = t.F32( 0x4 );
			var sectionIndex = (int)t.I16( 0xA );
			var direct = (tf & (1u << 4)) != 0;
			var aoe = (tf & (3u << 5)) != 0;

			if ( (tf & 1u) != 0 && sectionIndex >= 0 )
				(transfers ??= new()).Add( new BarrelDamageTransfer( sectionIndex, amount, direct, aoe, BarrelDamageTransferTarget.Section, fn ) );
			if ( (tf & 2u) != 0 )
				(transfers ??= new()).Add( new BarrelDamageTransfer( sectionIndex, amount, direct, aoe, BarrelDamageTransferTarget.Parent, fn ) );
			if ( (tf & 4u) != 0 )
				(transfers ??= new()).Add( new BarrelDamageTransfer( sectionIndex, amount, direct, aoe, BarrelDamageTransferTarget.Children, fn ) );
		}

		return new BarrelDamageSection( s.StringId( 0x0 ) ?? "", mapped, vitality, responses, transfers );
	}

	// Instant response (0xB0): flags 0x0, threshold 0x8, generic effect 0xC (marker 0x1C), specific effect 0x20 (marker 0x30), damage effect 0x34 (marker 0x44), looping effect 0x48,
	// region transitions 0x58 (0x8: region 0x0, state 0x4), response damage transfers 0x64 (0x10), custom response behavior 0x72, delay 0x78, delay effect 0x7C (marker 0x8C),
	// seat eject 0x90 (0x4), skip fraction 0x9C, constraint or group 0xA8, constraint damage type 0xAC.
	static BarrelInstantResponse Response( TagView r, Func<TagEntry, string> effect, Func<TagEntry, string> damageEffect )
	{
		// "Plays if labels match" needs a damage label that only some damage carries (the fusion coil's detonates_grenades); nothing in the mount carries one.
		if ( r.I16( 0x72 ) == 1 )
			return null;

		var flags = r.U32( 0x0 );
		var regions = new List<BarrelRegionTransition>();
		foreach ( var t in r.Block( 0x58, 0x8 ) )
		{
			if ( t.StringId( 0x0 ) is { Length: > 0 } region )
				regions.Add( new BarrelRegionTransition( region, t.I16( 0x4 ) ) );
		}

		// A response transfer caps another section's health (toSection ceiling) or passes damage/ceilings to parent or children.
		List<BarrelSectionCeiling> ceilings = null;
		List<BarrelDamageTransfer> external = null;
		foreach ( var t in r.Block( 0x64, 0x10 ) )
		{
			var tf = t.U32( 0x0 );
			var fnRaw = t.I16( 0x8 );
			if ( fnRaw < 0 || fnRaw > 2 )
				continue;
			var fn = (BarrelDamageTransferFunction)fnRaw;
			var amount = t.F32( 0x4 );
			var sectionIndex = (int)t.I16( 0xA );
			var direct = (tf & (1u << 4)) != 0;
			var aoe = (tf & (3u << 5)) != 0;

			if ( (tf & 1u) != 0 && fn == BarrelDamageTransferFunction.Ceiling && sectionIndex >= 0 )
				(ceilings ??= new()).Add( new BarrelSectionCeiling( sectionIndex, amount ) );
			if ( (tf & 2u) != 0 )
				(external ??= new()).Add( new BarrelDamageTransfer( sectionIndex, amount, direct, aoe, BarrelDamageTransferTarget.Parent, fn ) );
			if ( (tf & 4u) != 0 )
				(external ??= new()).Add( new BarrelDamageTransfer( sectionIndex, amount, direct, aoe, BarrelDamageTransferTarget.Children, fn ) );
		}

		List<string> seats = null;
		foreach ( var seat in r.Block( 0x90, 0x4 ) )
		{
			if ( seat.StringId( 0x0 ) is { Length: > 0 } label )
				(seats ??= new()).Add( label );
		}

		var marker = r.StringId( 0x1C ) is { Length: > 0 } genericMarker ? genericMarker : r.StringId( 0x30 ) ?? "";
		return new BarrelInstantResponse(
			0,
			Flags( flags ),
			r.F32( 0x8 ),
			effect( r.Reference( 0xC ) ),
			effect( r.Reference( 0x20 ) ),
			damageEffect( r.Reference( 0x34 ) ),
			regions.Count > 0 ? regions[0].Region : "",
			regions.Count > 0 ? regions[0].NewState : 0,
			marker,
			r.StringId( 0x44 ) ?? "",
			r.F32( 0x78 ),
			effect( r.Reference( 0x7C ) ),
			r.StringId( 0x8C ) ?? "",
			r.F32( 0x9C ),
			(DestructibleConstraintDamageType)r.U16( 0xAC ),
			r.StringId( 0xA8 ) ?? "",
			regions.Count > 1 ? regions[1].Region : null,
			regions.Count > 1 ? regions[1].NewState : 0,
			effect( r.Reference( 0x48 ) ),
			regions.Count > 2 ? regions.GetRange( 2, regions.Count - 2 ) : null,
			seats,
			ceilings,
			(flags & (1u << 25)) != 0,
			external );
	}

	// Reach's response flag bits in Halo 3's terms: kills 0 (and 10, no player solo), destroys 7, detonation 11, unattached effects 13, only on special death 16, only not 17, skip generic sounds 20.
	static BarrelInstantResponseFlags Flags( uint f )
	{
		var mapped = BarrelInstantResponseFlags.None;
		if ( (f & (1u << 0 | 1u << 10)) != 0 ) mapped |= BarrelInstantResponseFlags.KillsObject;
		if ( (f & (1u << 7)) != 0 ) mapped |= BarrelInstantResponseFlags.DestroysObject;
		if ( (f & (1u << 11)) != 0 ) mapped |= BarrelInstantResponseFlags.CausesDetonation;
		if ( (f & (1u << 13)) != 0 ) mapped |= BarrelInstantResponseFlags.ForceUnattachedEffects;
		if ( (f & (1u << 16)) != 0 ) mapped |= BarrelInstantResponseFlags.OnlyOnSpecialDeath;
		if ( (f & (1u << 17)) != 0 ) mapped |= BarrelInstantResponseFlags.OnlyNotOnSpecialDeath;
		if ( (f & (1u << 20)) != 0 ) mapped |= BarrelInstantResponseFlags.SkipSoundsOnGenericEffect;
		return mapped;
	}

	// The region states the responses set, in tag order.
	public static IEnumerable<(string Region, int State)> RegionStates( TagEntry hlmt )
	{
		var at = hlmt.Cache.Game.Offsets.Model;
		if ( at.DamageModel < 0 )
			yield break;
		foreach ( var section in hlmt.Data.At( at.DamageModel ).Block( 0x14, SectionSize ) )
			foreach ( var response in section.Block( 0x84, ResponseSize ) )
				foreach ( var t in response.Block( 0x58, 0x8 ) )
					yield return (t.StringId( 0x0 ), t.I16( 0x4 ));
	}
}
