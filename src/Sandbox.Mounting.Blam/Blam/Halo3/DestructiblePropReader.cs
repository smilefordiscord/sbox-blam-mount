using System;
using System.Collections.Generic;
using System.Linq;
using Blam.Halo3.TagData;
using Blam.Halo3.Tags;

namespace Blam.Halo3;

// Reads Halo 3 non-explosive destructible crate/scenery definitions (Last Resort bridge latches & glass,
// High Ground/Standoff/Ghost Town barricades, shutters, pallets, crates, traffic barriers) from a cache file.
// Explicitly skips models that qualify as explosive barrels (handled by ExplosiveBarrelReader).
public static class DestructiblePropReader
{
	const float RadToDeg = 180f / MathF.PI;
	static readonly TagClass CrateClass = new( "bloc" );
	static readonly TagClass SceneryClass = new( "scen" );
	static readonly TagClass DamageEffectClass = new( "jpt!" );

	static readonly string[] ExcludedPrefixes =
	[
		"objects\\giants\\",
		"objects\\vehicles\\",
		"objects\\characters\\",
		"objects\\weapons\\",
	];

	public static List<DestructiblePropDefinition> Read( CacheFile cache )
	{
		var results = new List<DestructiblePropDefinition>();
		var seenModels = new HashSet<string>( StringComparer.OrdinalIgnoreCase );

		foreach ( var tag in cache.Tags )
		{
			if ( tag.Address == 0 || string.IsNullOrEmpty( tag.Path ) )
				continue;
			if ( tag.Class != CrateClass && tag.Class != SceneryClass )
				continue;
			if ( ExcludedPrefixes.Any( p => tag.Path.StartsWith( p, StringComparison.OrdinalIgnoreCase ) ) )
				continue;

			var obj = new ObjectTag( tag );
			if ( obj.Model is not { Address: not 0 } hlmt || string.IsNullOrEmpty( hlmt.Path ) )
				continue;

			var modelPath = NormalizePath( hlmt.Path );
			if ( seenModels.Contains( modelPath ) )
				continue;

			if ( TryReadModel( hlmt, modelPath ) is { } def )
			{
				seenModels.Add( modelPath );
				results.Add( def );
			}
		}

		return results;
	}

	// Halo 3 hlmt layout (verified against Halo3MCC/hlmt.xml and MCC maps):
	// Variants +0x64 (0x30) -> Regions +0x14 (0x14) -> Permutations +0x8 (0x18) -> States +0xC (0x20: permutation 0x0, state 0x6, looping effect 0x8, marker 0x18)
	// Materials +0x7C (0x14: name 0x0, damage section 0x6, global material name 0xC)
	// New Damage Info +0x88 (0xA4: flags 0x0, indirect material 0x4, indirect section 0x8, max vitality 0xC, min stun 0x10, stun time 0x14, recharge fraction 0x1C, damage sections 0x68 (0x2C), health recharge velocity 0x88)
	// Damage Section (0x2C: name 0x0, flags 0x4, vitality percentage 0x8, instant responses 0xC (0x88))
	// Instant Response (0x88: type 0x0, flags 0x8, threshold 0xC, generic effect 0x10, specific effect 0x20, damage effect 0x30, region 0x40, new state 0x44, effect marker 0x58, damage marker 0x5C, delay 0x60, delay effect 0x64, delay marker 0x74, skip fraction 0x7C)
	static DestructiblePropDefinition TryReadModel( TagEntry hlmt, string modelPath )
	{
		var hd = hlmt.Data;
		var dmgInfos = hd.Block( 0x88, 0xA4 );
		if ( dmgInfos.Count == 0 )
			return null;

		var di = dmgInfos[0];
		var maxVitality = di.F32( 0xC );
		if ( !(maxVitality > 0) )
			return null;

		var dmgFlags = di.U32( 0x0 );
		var indirectMaterial = di.StringId( 0x4 ) ?? "";
		var indirectSection = (int)di.I16( 0x8 );
		var minStunDamage = di.F32( 0x10 );
		var stunTime = di.F32( 0x14 );
		var rechargeFraction = di.F32( 0x1C );
		var healthRechargeVelocity = di.F32( 0x88 );
		var onlyDamagedByExplosives = (dmgFlags & (1u << 5)) != 0;
		var cannotDie = (dmgFlags & (1u << 7)) != 0;

		var damageEffects = new Dictionary<string, BarrelDamageEffect>( StringComparer.OrdinalIgnoreCase );
		var effects = new Dictionary<string, BarrelEffectMeta>( StringComparer.OrdinalIgnoreCase );

		var sections = new List<BarrelDamageSection>();
		var hasDestroyingResponse = false;
		var hasDamagingExplosion = false;
		var hasRegionStateTransition = false;
		var hasBreakEffect = false;

		foreach ( var se in di.Block( 0x68, 0x2C ) )
		{
			var sName = se.StringId( 0x0 ) ?? "";
			var sFlags = (BarrelDamageSectionFlags)se.U32( 0x4 );
			var sVit = se.F32( 0x8 );

			var responses = new List<BarrelInstantResponse>();
			foreach ( var re in se.Block( 0xC, 0x88 ) )
			{
				var rType = re.I16( 0x0 );
				var rFlags = (BarrelInstantResponseFlags)re.U32( 0x8 );
				var rThresh = re.F32( 0xC );
				var rGenEff = re.Reference( 0x10 );
				var rSpecEff = re.Reference( 0x20 );
				var rDmg = re.Reference( 0x30 );
				var rRegion = re.StringId( 0x40 ) ?? "";
				var rState = re.I16( 0x44 );
				var rEffMarker = re.StringId( 0x58 ) ?? "";
				var rDmgMarker = re.StringId( 0x5C ) ?? "";
				var rDelay = re.F32( 0x60 );
				var rDelayEff = re.Reference( 0x64 );
				var rDelayMarker = re.StringId( 0x74 ) ?? "";
				var rSkip = re.F32( 0x7C );

				if ( rFlags.HasFlag( BarrelInstantResponseFlags.DestroysObject ) )
					hasDestroyingResponse = true;
				if ( !string.IsNullOrEmpty( rRegion ) && rState > 0 )
					hasRegionStateTransition = true;

				string genEffPath = null;
				if ( EffectTag.IsEffect( rGenEff ) && !string.IsNullOrEmpty( rGenEff.Path ) )
				{
					genEffPath = NormalizePath( rGenEff.Path );
					hasBreakEffect = true;
					if ( !effects.ContainsKey( genEffPath ) )
						effects[genEffPath] = ReadEffectMeta( rGenEff, genEffPath );
				}

				string specEffPath = null;
				if ( EffectTag.IsEffect( rSpecEff ) && !string.IsNullOrEmpty( rSpecEff.Path ) )
				{
					specEffPath = NormalizePath( rSpecEff.Path );
					hasBreakEffect = true;
					if ( !effects.ContainsKey( specEffPath ) )
						effects[specEffPath] = ReadEffectMeta( rSpecEff, specEffPath );
				}

				string delayEffPath = null;
				if ( EffectTag.IsEffect( rDelayEff ) && !string.IsNullOrEmpty( rDelayEff.Path ) )
				{
					delayEffPath = NormalizePath( rDelayEff.Path );
					hasBreakEffect = true;
					if ( !effects.ContainsKey( delayEffPath ) )
						effects[delayEffPath] = ReadEffectMeta( rDelayEff, delayEffPath );
				}

				string dmgPath = null;
				if ( rDmg is { Address: not 0 } && rDmg.Class == DamageEffectClass && !string.IsNullOrEmpty( rDmg.Path ) )
				{
					dmgPath = NormalizePath( rDmg.Path );
					if ( !damageEffects.TryGetValue( dmgPath, out var jpt ) )
						damageEffects[dmgPath] = jpt = ReadDamageEffect( rDmg, dmgPath );
					if ( jpt.DamageUpperBoundMax > 0 && jpt.CutoffRadius > 0 )
						hasDamagingExplosion = true;
				}

				responses.Add( new BarrelInstantResponse(
					rType, rFlags, rThresh, genEffPath, specEffPath, dmgPath, rRegion, rState,
					rEffMarker, rDmgMarker, rDelay, delayEffPath, rDelayMarker, rSkip ) );
			}

			sections.Add( new BarrelDamageSection( sName, sFlags, sVit, responses ) );
		}

		// Exclude explosive barrels (already handled by ExplosiveBarrelReader / ExplosiveBarrelCatalog).
		if ( hasDestroyingResponse && hasDamagingExplosion )
			return null;

		// Require at least one observable destructible behavior (destroys object, transitions a region state, or plays a break/shatter effect).
		if ( !hasDestroyingResponse && !hasRegionStateTransition && !hasBreakEffect )
			return null;

		var materials = new List<BarrelMaterial>();
		foreach ( var m in hd.Block( 0x7C, 0x14 ) )
			materials.Add( new BarrelMaterial( m.StringId( 0x0 ) ?? "", m.StringId( 0xC ) ?? "", m.I16( 0x6 ) ) );

		var variantStates = ReadVariantStates( hd, effects );

		return new DestructiblePropDefinition(
			"halo3",
			modelPath,
			maxVitality,
			indirectSection,
			indirectMaterial,
			minStunDamage,
			stunTime,
			rechargeFraction,
			healthRechargeVelocity,
			cannotDie,
			onlyDamagedByExplosives,
			materials,
			sections,
			variantStates,
			damageEffects,
			effects );
	}

	static List<DestructibleVariantState> ReadVariantStates( TagView hd, Dictionary<string, BarrelEffectMeta> effects )
	{
		var byKey = new Dictionary<(string Region, int State), DestructibleVariantState>();
		var order = new List<(string Region, int State)>();

		foreach ( var v in hd.Block( 0x64, 0x30 ) )
		{
			foreach ( var r in v.Block( 0x14, 0x14 ) )
			{
				var rName = r.StringId( 0x0 ) ?? "";
				if ( string.IsNullOrEmpty( rName ) )
					continue;

				foreach ( var p in r.Block( 0x8, 0x18 ) )
				{
					foreach ( var s in p.Block( 0xC, 0x20 ) )
					{
						var state = s.I16( 0x6 );
						if ( state <= 0 )
							continue;

						var permName = s.StringId( 0x0 ) ?? "";
						var loopEff = s.Reference( 0x8 );
						string loopPath = null;
						if ( EffectTag.IsEffect( loopEff ) && !string.IsNullOrEmpty( loopEff.Path ) )
						{
							loopPath = NormalizePath( loopEff.Path );
							if ( !effects.ContainsKey( loopPath ) )
								effects[loopPath] = ReadEffectMeta( loopEff, loopPath );
						}

						if ( string.IsNullOrEmpty( permName ) && string.IsNullOrEmpty( loopPath ) )
							continue;

						var marker = s.StringId( 0x18 ) ?? "";
						var key = (rName.ToLowerInvariant(), (int)state);

						if ( !byKey.TryGetValue( key, out var existing ) )
						{
							byKey[key] = new DestructibleVariantState( rName, state, permName, loopPath, marker );
							order.Add( key );
						}
						else
						{
							var mergedPerm = !string.IsNullOrEmpty( existing.PermutationName ) ? existing.PermutationName : permName;
							var mergedLoop = !string.IsNullOrEmpty( existing.LoopingEffect ) ? existing.LoopingEffect : loopPath;
							var mergedMarker = !string.IsNullOrEmpty( existing.Marker ) ? existing.Marker : marker;
							byKey[key] = existing with { PermutationName = mergedPerm, LoopingEffect = mergedLoop, Marker = mergedMarker };
						}
					}
				}
			}
		}

		var list = new List<DestructibleVariantState>( order.Count );
		foreach ( var key in order )
			list.Add( byKey[key] );
		return list;
	}

	static BarrelDamageEffect ReadDamageEffect( TagEntry tag, string path )
	{
		var d = tag.Data;
		var l = TagLayouts.DamageEffect;

		var radius = d.Vec2( l.Offset( "radius" ) );
		var flags = d.U32( l.Offset( "effect flags" ) );
		var lower = d.F32( l.Offset( "damage lower bound" ) );
		var upper = d.Vec2( l.Offset( "damage upper bound" ) );
		var accel = d.F32( l.Offset( "instantaneous acceleration" ) );
		var shakeRadius = d.F32( l.Offset( "shake radius" ) );

		var impulseDur = d.F32( l.Offset( "temporary camera impulse duration" ) );
		var impulseFade = EnumName( TagLayouts.Options.TransitionFunction, d.I16( l.Offset( "temporary camera impulse fade function" ) ) );
		var impulseRot = d.F32( l.Offset( "temporary camera impulse rotation" ) ) * RadToDeg;
		var impulsePush = d.F32( l.Offset( "temporary camera impulse pushback" ) );
		var impulseJitter = d.Vec2( l.Offset( "temporary camera impulse jitter" ) );

		var shakeDur = d.F32( l.Offset( "camera shaking duration" ) );
		var shakeFalloff = EnumName( TagLayouts.Options.TransitionFunction, d.I16( l.Offset( "camera shaking falloff function" ) ) );
		var shakeTrans = d.F32( l.Offset( "camera shaking random translation" ) );
		var shakeRot = d.F32( l.Offset( "camera shaking random rotation" ) ) * RadToDeg;
		var shakeWobble = EnumName( TagLayouts.Options.WaveFunction, d.I16( l.Offset( "camera shaking wobble function" ) ) );
		var shakePeriod = d.F32( l.Offset( "camera shaking wobble function period" ) );
		var shakeWeight = d.F32( l.Offset( "camera shaking wobble weight" ) );

		var sound = d.Reference( l.Offset( "sound" ) );
		var soundPath = sound is { Address: not 0 } && !string.IsNullOrEmpty( sound.Path ) ? NormalizePath( sound.Path ) : null;

		return new BarrelDamageEffect(
			path,
			radius.X,
			radius.Y > 0 ? radius.Y : radius.X,
			(flags & 1u) != 0,
			lower,
			upper.X,
			MathF.Max( upper.X, upper.Y ),
			accel,
			shakeRadius,
			shakeDur,
			shakeFalloff,
			shakeTrans,
			shakeRot,
			shakeWobble,
			shakePeriod,
			shakeWeight,
			impulseDur,
			impulseFade,
			impulseRot,
			impulsePush,
			impulseJitter.X,
			impulseJitter.Y,
			soundPath );
	}

	static BarrelEffectMeta ReadEffectMeta( TagEntry tag, string path )
	{
		var eff = new EffectTag( tag );
		var loopingSound = eff.LoopingSound is { Address: not 0 } && !string.IsNullOrEmpty( eff.LoopingSound.Path )
			? NormalizePath( eff.LoopingSound.Path )
			: null;

		var debris = new List<BarrelDebrisPart>();
		var accelerations = new List<BarrelAcceleration>();
		var parallel = (eff.Flags & 0x2) != 0;
		var cursor = 0f;

		foreach ( var ev in eff.Events )
		{
			if ( ev.Disabled )
				continue;

			var delay = parallel ? ev.Delay.X : cursor + ev.Delay.X;
			var duration = MathF.Max( ev.Duration.X, 1f / 30f );
			if ( !parallel )
				cursor = delay + duration;

			foreach ( var part in ev.Parts )
			{
				if ( part.Type is null || !ObjectTag.IsObject( part.Type ) )
					continue;

				var obj = new ObjectTag( part.Type );
				if ( obj.Model is not { Address: not 0 } fragHlmt || string.IsNullOrEmpty( fragHlmt.Path ) )
					continue;

				var loc = part.Location >= 0 && part.Location < eff.Locations.Count ? eff.Locations[part.Location] : "";
				debris.Add( new BarrelDebrisPart(
					NormalizePath( fragHlmt.Path ),
					loc,
					part.VelocityBounds.X,
					part.VelocityBounds.Y,
					part.VelocityConeAngle,
					part.AngularVelocityBounds.X,
					part.AngularVelocityBounds.Y ) );
			}

			foreach ( var ac in ev.Accelerations )
			{
				if ( MathF.Abs( ac.Acceleration ) < 1e-5f )
					continue;

				var loc = ac.Location >= 0 && ac.Location < eff.Locations.Count ? eff.Locations[ac.Location] : "";
				accelerations.Add( new BarrelAcceleration( loc, delay, duration, ac.Acceleration, ac.InnerConeAngle, ac.OuterConeAngle ) );
			}
		}

		return new BarrelEffectMeta( path, loopingSound, debris, accelerations );
	}

	static string EnumName( string[] options, int value ) =>
		value >= 0 && value < options.Length ? options[value] : options[0];

	static string NormalizePath( string path ) => path.Replace( '\\', '/' );
}
