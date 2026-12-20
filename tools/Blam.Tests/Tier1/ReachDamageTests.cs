using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Blam.Tests.Tier1;

// Reach damage info as ReachModelDamage hands it over, with the numbers of forge_halo's Ghost, Warthog and fusion coil.
public sealed class ReachDamageTests
{
	const string Ghost = "objects/vehicles/covenant/ghost/fx/destruction/";
	const string CovBreak = "fx/fx_library/destruction/covenant_mech_break_medium/covenant_mech_break_medium";

	[Fact]
	public void GhostWingHitPassesToTheBodyAndSkipsRepeatedBreakEffects()
	{
		var state = new DestructiblePropState( MakeGhost() );
		var actions = new List<DestructibleAction>();

		// A direct hit lands on the first material's section, the right wing (0.3 of 355): 100 points take it through all three steps at once.
		state.ApplyDamage( 100, areaOfEffect: false, specialDeath: false, actions );
		Assert.Equal( 0.061, state.GetSectionHealth( 3 ), 3 );
		Assert.Equal( 3, state.GetRegionState( "wing_right" ) );
		Assert.Equal( 2, state.GetRegionState( "gun_right" ) );

		// The wing passes all of it to the body section, which is the body: 1 - 100 / 355.
		Assert.Equal( 0.718, state.BodyHealth, 3 );
		Assert.Equal( state.BodyHealth, state.GetSectionHealth( 0 ), 4 );
		Assert.Equal( 1, state.GetRegionState( "hull" ) );
		Assert.Contains( actions, a => a.Kind == DestructibleActionKind.LoopingEffect && a.NewState == 0 && a.GenericEffect == Ghost + "body_constant_minor" );

		// The wing's later steps fired in the same hit as the one before them, so their break effects stay quiet.
		Assert.DoesNotContain( actions, a => a.Kind == DestructibleActionKind.Transition );
		Assert.False( state.Dead );
	}

	[Fact]
	public void GhostGasTankCapsTheBodyAtZeroAndEjectsTheDriver()
	{
		var state = new DestructiblePropState( MakeGhost() );
		var actions = new List<DestructibleAction>();

		// The gas tank (brittle_mech_cov, 0.2 of 355 = 71 points) caps the body section at 0 when it goes.
		state.ApplyDamage( 71, areaOfEffect: false, specialDeath: false, actions, "brittle_mech_cov" );
		Assert.True( state.Dead );
		Assert.Equal( 0, state.BodyHealth );
		Assert.Equal( 4, state.GetRegionState( "hull" ) );
		var boom = Assert.Single( actions, a => a.Kind == DestructibleActionKind.Transition && a.DamageEffect is not null );
		Assert.Equal( "globals/damage_effects/trans_damage_medium", boom.DamageEffect );
		Assert.Equal( "fx_explosion", boom.EffectMarker );
		Assert.Contains( actions, a => a.Kind == DestructibleActionKind.EjectSeat && a.Region == "ghost_d" );

		// The death response has no looping effect, so the major smoke loop before it stops.
		Assert.Null( actions.Last( a => a.Kind == DestructibleActionKind.LoopingEffect ).GenericEffect );
	}

	[Fact]
	public void GhostBodyRechargesOnlyToTheNextStep()
	{
		var state = new DestructiblePropState( MakeGhost() );
		var actions = new List<DestructibleAction>();

		// Area damage strikes the indirect section, the body: 142 of 355 leaves 0.6.
		state.ApplyDamage( 142, areaOfEffect: true, specialDeath: false, actions );
		Assert.Equal( 0.6, state.BodyHealth, 4 );

		// 5 s stun, then 1/15 of the body per second, up to the 0.75 step and no further.
		for ( var t = 0; t < 30 * 30; t++ )
			state.Tick( actions );
		Assert.Equal( 0.75, state.BodyHealth, 4 );
		Assert.Equal( 0.75, state.GetSectionHealth( 0 ), 4 );
	}

	[Fact]
	public void WarthogDiesAtFiveHundredPointsAndEjectsBothRiders()
	{
		var state = new DestructiblePropState( MakeWarthog() );
		var actions = new List<DestructibleAction>();

		state.ApplyDamage( 499, areaOfEffect: true, specialDeath: false, actions );
		Assert.False( state.Dead );
		state.ApplyDamage( 1, areaOfEffect: true, specialDeath: false, actions );
		Assert.True( state.Dead );
		Assert.Contains( actions, a => a.Kind == DestructibleActionKind.Transition && a.DamageEffect == "globals/damage_effects/trans_damage_large" );
		Assert.Equal( ["warthog_d", "warthog_p"], actions.Where( a => a.Kind == DestructibleActionKind.EjectSeat ).Select( a => a.Region ).ToArray() );
	}

	[Fact]
	public void FusionCoilDetonatesAFifthOfASecondAfterThirtyPoints()
	{
		var state = new ExplosiveBarrelState( MakeFusionCoil() );
		var actions = new List<BarrelAction>();

		state.ApplyDamage( 25, areaOfEffect: false, specialDeath: false, actions );
		Assert.Empty( actions );
		state.ApplyDamage( 5, areaOfEffect: false, specialDeath: false, actions );
		Assert.False( state.Destroyed );

		for ( var t = 0; t < 6 && !state.Destroyed; t++ )
			state.Tick( actions );
		Assert.True( state.Destroyed );
		var boom = Assert.Single( actions, a => a.Kind == BarrelActionKind.Transition );
		var jpt = state.Definition.DamageEffects[boom.DamageEffect];
		Assert.Equal( 200, jpt.DamageUpperBoundMax );
		Assert.Equal( 2, jpt.CutoffRadius );
	}

	static BarrelInstantResponse Response( float threshold, string generic = null, string region = null, int state = 0, BarrelInstantResponseFlags flags = BarrelInstantResponseFlags.None,
		string marker = "", string specific = null, string damage = null, string looping = null, BarrelRegionTransition[] more = null, string[] eject = null,
		BarrelSectionCeiling[] ceilings = null, bool skip = false, float delay = 0 ) =>
		new( 0, flags, threshold, generic, specific, damage, region ?? "", state, marker, "", delay, null, "", 0,
			SecondaryRegion: more?.FirstOrDefault()?.Region, SecondaryNewState: more?.FirstOrDefault()?.NewState ?? 0,
			LoopingEffect: looping, EjectedSeats: eject, Ceilings: ceilings, SkipsEffectsAfterPrevious: skip );

	static BarrelSectionCeiling[] Wings( float health ) => [new( 1, health ), new( 2, health ), new( 3, health )];

	static BarrelDamageSection Part( string name, float vitality, params BarrelInstantResponse[] responses ) =>
		new( name, BarrelDamageSectionFlags.AbsorbsBodyDamage, vitality, responses, [new BarrelDamageTransfer( 0, 1, true, true )] );

	static BarrelInstantResponse[] Steps( string region, string effect, string marker, string secondary ) =>
	[
		Response( 0.75f, region: region, state: 1, skip: true ),
		Response( 0.5f, effect, region, 2, marker: marker, skip: true ),
		Response( 0.25f, effect, region, 3, marker: marker, more: secondary is null ? null : [new( secondary, 2 )], skip: true ),
	];

	// forge_halo ghost.hlmt: 355 vitality, body recharge 15 s to steps 1 / 0.75 / 0.5 / 0.25 after a 5 s stun.
	static DestructiblePropDefinition MakeGhost() => new(
		"haloreach",
		"objects/vehicles/covenant/ghost/ghost",
		355, 0, "hard_metal_thin_cov_ghost", 0, 5, 1, 1 / 15f,
		CannotDieFromDamage: false,
		OnlyDamagedByExplosives: false,
		[
			new BarrelMaterial( "wing_right", "hard_metal_thin_cov_ghost", 3 ),
			new BarrelMaterial( "hull", "hard_metal_thin_cov_ghost", 0 ),
			new BarrelMaterial( "gastank", "brittle_mech_cov", 4 ),
			new BarrelMaterial( "seat", "hard_metal_thin_cov_ghost", 1 ),
			new BarrelMaterial( "wing_left", "hard_metal_thin_cov_ghost", 2 ),
		],
		[
			new BarrelDamageSection( "body", BarrelDamageSectionFlags.TakesFullDamageWhenObjectDies, 1, [
				Response( 0.75f, region: "hull", state: 1, looping: Ghost + "body_constant_minor", ceilings: Wings( 0.75f ), skip: true ),
				Response( 0.5f, CovBreak, "hull", 2, marker: "fx_engine_damage", looping: Ghost + "body_constant_medium", ceilings: Wings( 0.5f ), skip: true ),
				Response( 0.25f, CovBreak, marker: "fx_engine_damage", looping: Ghost + "body_constant_major", ceilings: Wings( 0.25f ), skip: true ),
				Response( 0, "fx/fx_library/explosions/covenant_explosion_medium/covenant_explosion_medium", "hull", 4, marker: "fx_explosion",
					specific: Ghost + "hull_destroyed", damage: "globals/damage_effects/trans_damage_medium", eject: ["ghost_d"] ),
				Response( 0, region: "seat", state: 4, flags: BarrelInstantResponseFlags.OnlyOnSpecialDeath, specific: Ghost + "seat_destroyed" ),
			] ),
			Part( "seat", 0.4f, Steps( "seat", "fx/fx_library/destruction/covenant_mech_break_small/covenant_mech_break_small", "fx_seat_damage", null ) ),
			Part( "wing_left", 0.3f, Steps( "wing_left", CovBreak, "fx_wing_left_damage", "gun_left" ) ),
			Part( "wing_right", 0.3f, Steps( "wing_right", CovBreak, "fx_wing_right_damage", "gun_right" ) ),
			Part( "gastank", 0.2f, Response( 0, ceilings: [new( 0, 0 )] ) ),
		],
		[],
		new Dictionary<string, BarrelDamageEffect>(),
		new Dictionary<string, BarrelEffectMeta>(),
		BodySection: 0,
		RechargeFractions: [1, 0.75f, 0.5f, 0.25f] );

	// forge_halo warthog.hlmt: 500 vitality; the body's last response kills it and ejects driver and passenger.
	static DestructiblePropDefinition MakeWarthog() => new(
		"haloreach",
		"objects/vehicles/human/warthog/warthog",
		500, 0, "hard_metal_thick_hum_warthog", 0, 5, 1, 1 / 15f,
		CannotDieFromDamage: false,
		OnlyDamagedByExplosives: false,
		[new BarrelMaterial( "hull", "hard_metal_thick_hum_warthog", 0 )],
		[
			new BarrelDamageSection( "body", BarrelDamageSectionFlags.TakesFullDamageWhenObjectDies, 1, [
				Response( 0.75f, "fx/fx_library/destruction/human_engine_damage_minor/human_engine_damage_minor", "hull", 1, marker: "fx_hood_damage", skip: true ),
				Response( 0, "fx/fx_library/explosions/human_explosion_large/human_explosion_large", "hull", 4,
					BarrelInstantResponseFlags.KillsObject | BarrelInstantResponseFlags.SkipSoundsOnGenericEffect, "fx_explosion",
					"objects/vehicles/human/warthog/fx/destruction/body_destroyed", "globals/damage_effects/trans_damage_large", eject: ["warthog_d", "warthog_p"] ),
			] ),
		],
		[],
		new Dictionary<string, BarrelDamageEffect>(),
		new Dictionary<string, BarrelEffectMeta>(),
		BodySection: 0,
		RechargeFractions: [1, 0.75f, 0.5f, 0.2f] );

	// forge_halo fusion_coil.hlmt: 30 vitality; jpt! fusion_coil_explosion deals 200 out to 2 world units (full to 0.8).
	static ExplosiveBarrelDefinition MakeFusionCoil()
	{
		const string Explosion = "objects/gear/human/military/damage_effects/fusion_coil_explosion";
		return new ExplosiveBarrelDefinition(
			"haloreach",
			"objects/gear/human/military/fusion_coil/fusion_coil",
			30, 0, "hard_metal_thick", 0, 5, 1, 1 / 3f,
			CannotDieFromDamage: false,
			[new BarrelMaterial( "default", "hard_metal_thin", 0 )],
			[
				new BarrelDamageSection( "body", BarrelDamageSectionFlags.None, 1, [
					Response( 0, "fx/fx_library/explosions/human_explosion_medium/human_explosion_medium", flags: BarrelInstantResponseFlags.DestroysObject | BarrelInstantResponseFlags.SkipSoundsOnGenericEffect,
						marker: "core", specific: "objects/gear/human/military/fusion_coil/empty_for_sound", damage: Explosion, delay: 0.2f ),
				] ),
			],
			[],
			new Dictionary<string, BarrelDamageEffect>
			{
				[Explosion] = new( Explosion, 0.8f, 2, false, 0, 200, 200, 0, 0, 0, "linear", 0, 0, "one", 0, 0, 0, "linear", 0, 0, 0, 0, null ),
			},
			new Dictionary<string, BarrelEffectMeta>() );
	}
}
