using System.Collections.Generic;
using Xunit;

namespace Blam.Tests.Tier1;

public sealed class DestructibleTests
{
	[Fact]
	public void NonExplosiveGlassPanelShattersAndDestroysWithoutExplosion()
	{
		var def = MakeGlassPanel();
		var state = new DestructiblePropState( def );
		var actions = new List<DestructibleAction>();

		// Partial damage below threshold (8 / 20 = 0.4 -> remaining 0.6 > 0.5): no transition yet.
		state.ApplyDamage( 8, areaOfEffect: false, specialDeath: false, actions );
		Assert.False( state.Dead );
		Assert.False( state.Destroyed );
		Assert.Equal( 0, state.GetRegionState( "glass" ) );
		Assert.Empty( actions );

		// Second shot crosses 0.5 threshold -> cracks (minor damage) with permutation & transition effect.
		state.ApplyDamage( 4, areaOfEffect: false, specialDeath: false, actions );
		Assert.False( state.Destroyed );
		Assert.Equal( (int)DestructibleRegionDamageState.MinorDamage, state.GetRegionState( "glass" ) );
		var crack = Assert.Single( actions, a => a.Kind == DestructibleActionKind.RegionState );
		Assert.Equal( "glass", crack.Region );
		Assert.Equal( 1, crack.NewState );
		Assert.Equal( "cracked", crack.PermutationName );

		// Final shot reaches 0 -> shatters with effect, transitions region to destroyed, and destroys the object.
		actions.Clear();
		state.ApplyDamage( 10, areaOfEffect: false, specialDeath: false, actions );
		Assert.True( state.Destroyed );
		Assert.Equal( (int)DestructibleRegionDamageState.Destroyed, state.GetRegionState( "glass" ) );

		var shatter = Assert.Single( actions, a => a.Kind == DestructibleActionKind.Transition );
		Assert.Equal( "effects/objects/multi/zanzibar/glass_shatter", shatter.GenericEffect );
		Assert.Null( shatter.DamageEffect );
		Assert.Contains( actions, a => a.Kind == DestructibleActionKind.RegionState && a.Region == "glass" && a.NewState == 4 );

		// Further damage after destruction is ignored.
		actions.Clear();
		state.ApplyDamage( 50, areaOfEffect: false, specialDeath: false, actions );
		Assert.Empty( actions );
	}

	[Fact]
	public void MultiStageBarricadeTransitionsMonotonicallyAcrossPartialDamageStates()
	{
		var def = MakeMultiStageBarricade();
		var state = new DestructiblePropState( def );
		var actions = new List<DestructibleAction>();

		// 30 / 100 -> 0.70: crosses 0.75 (minor damage, state 1).
		state.ApplyDamage( 30, areaOfEffect: false, specialDeath: false, actions );
		Assert.Equal( 1, state.GetRegionState( "hull" ) );
		var minor = Assert.Single( actions, a => a.Kind == DestructibleActionKind.RegionState );
		Assert.Equal( "minor_damage", minor.PermutationName );
		Assert.Null( minor.GenericEffect );

		// Single heavy hit (50 / 100 -> 0.20) crosses BOTH 0.50 (medium) AND 0.25 (major with looping smoke).
		actions.Clear();
		state.ApplyDamage( 50, areaOfEffect: false, specialDeath: false, actions );
		Assert.Equal( 3, state.GetRegionState( "hull" ) );
		Assert.False( state.Destroyed );
		Assert.Contains( actions, a => a.Kind == DestructibleActionKind.RegionState && a.NewState == 2 && a.PermutationName == "medium_damage" );
		Assert.Contains( actions, a => a.Kind == DestructibleActionKind.RegionState && a.NewState == 3
			&& a.PermutationName == "major_damage"
			&& a.GenericEffect == "fx/scenery_fx/barricade_smoke" );

		// Remaining 20 -> 0.0: breaks hull to destroyed (state 4) with CannotDieFromDamage = true, keeping root object alive.
		actions.Clear();
		state.ApplyDamage( 20, areaOfEffect: false, specialDeath: false, actions );
		Assert.Equal( 4, state.GetRegionState( "hull" ) );
		Assert.False( state.Dead );
		Assert.False( state.Destroyed );
		Assert.Contains( actions, a => a.Kind == DestructibleActionKind.Transition && a.GenericEffect == "fx/scenery_fx/barricade_break" );
		Assert.Contains( actions, a => a.Kind == DestructibleActionKind.RegionState && a.Region == "hull" && a.NewState == 4 );
	}

	[Fact]
	public void MultiSectionCoverDamagesTargetedRegionIndependently()
	{
		var def = MakeDualPanelCover();
		var state = new DestructiblePropState( def );
		var actions = new List<DestructibleAction>();

		// Shoot left panel material until destroyed (vitality 40 * 0.5 = 20).
		state.ApplyDamage( 25, areaOfEffect: false, specialDeath: false, actions, globalMaterial: "hard_metal_thin_left" );
		Assert.Equal( 0f, state.GetSectionHealth( 0 ), precision: 4 );
		Assert.Equal( 1f, state.GetSectionHealth( 1 ), precision: 4 );
		Assert.Equal( 4, state.GetRegionState( "panel_left" ) );
		Assert.Equal( 0, state.GetRegionState( "panel_right" ) );
		Assert.False( state.Destroyed );
		Assert.Contains( actions, a => a.Kind == DestructibleActionKind.RegionState && a.Region == "panel_left" && a.NewState == 4 );

		// Shoot right panel material partially (10 / (40 * 0.5) = 0.5 remaining).
		actions.Clear();
		state.ApplyDamage( 10, areaOfEffect: false, specialDeath: false, actions, globalMaterial: "hard_metal_thin_right" );
		Assert.Equal( 0.5f, state.GetSectionHealth( 1 ), precision: 4 );
		Assert.Equal( 0, state.GetRegionState( "panel_right" ) );

		// Finish right panel -> panel_right destroyed.
		actions.Clear();
		state.ApplyDamage( 12, areaOfEffect: false, specialDeath: false, actions, globalMaterial: "hard_metal_thin_right" );
		Assert.Equal( 0f, state.GetSectionHealth( 1 ), precision: 4 );
		Assert.Equal( 4, state.GetRegionState( "panel_right" ) );
		Assert.Contains( actions, a => a.Kind == DestructibleActionKind.RegionState && a.Region == "panel_right" && a.NewState == 4 );
	}

	[Fact]
	public void OnlyDamagedByExplosivesIgnoresBulletsAndBreaksOnBlast()
	{
		var def = MakeExplosiveOnlyShutter();
		var state = new DestructiblePropState( def );
		var actions = new List<DestructibleAction>();

		// Direct bullet hit does nothing.
		state.ApplyDamage( 200, areaOfEffect: false, specialDeath: false, actions );
		Assert.Equal( 1f, state.BodyHealth, precision: 4 );
		Assert.False( state.Destroyed );
		Assert.Empty( actions );

		// Explosive area hit destroys the shutter.
		state.ApplyDamage( 60, areaOfEffect: true, specialDeath: true, actions );
		Assert.True( state.Destroyed );
		Assert.Contains( actions, a => a.Kind == DestructibleActionKind.Transition && a.GenericEffect == "fx/scenery_fx/shutter_blast" );
	}

	[Fact]
	public void DelayedDestructionTicksDownAt30HzAndPreemptsOnHeavyFollowUp()
	{
		var def = MakeDelayedLatch();

		// Path A: normal countdown over 0.5s (15 ticks).
		var timed = new DestructiblePropState( def );
		var actions = new List<DestructibleAction>();
		timed.ApplyDamage( 15, areaOfEffect: false, specialDeath: false, actions );
		Assert.False( timed.Destroyed );
		Assert.Contains( actions, a => a.Kind == DestructibleActionKind.DelayEffect && a.GenericEffect == "fx/latch_sparks" );
		Assert.Equal( 3, timed.GetRegionState( "latch" ) );

		actions.Clear();
		for ( var i = 0; i < 14; i++ )
			timed.Tick( actions );
		Assert.False( timed.Destroyed );
		Assert.Empty( actions );

		timed.Tick( actions );
		Assert.True( timed.Destroyed );
		Assert.Contains( actions, a => a.Kind == DestructibleActionKind.Transition && a.GenericEffect == "fx/latch_break" );

		// Path B: second heavy/explosive hit preempts pending timer immediately.
		var preempted = new DestructiblePropState( def );
		actions.Clear();
		preempted.ApplyDamage( 15, areaOfEffect: false, specialDeath: false, actions );
		Assert.False( preempted.Destroyed );

		actions.Clear();
		preempted.ApplyDamage( 20, areaOfEffect: true, specialDeath: true, actions );
		Assert.True( preempted.Destroyed );
		Assert.Contains( actions, a => a.Kind == DestructibleActionKind.Transition && a.GenericEffect == "fx/latch_break" );
	}

	[Fact]
	public void BodyHealthRechargesAfterStunTimeExpires()
	{
		var def = MakeRechargingShieldPanel();
		var state = new DestructiblePropState( def );
		var actions = new List<DestructibleAction>();

		// 50 / 100 -> BodyHealth 0.5, stun 1.0s (30 ticks), recharge velocity 0.5/s up to 1.0.
		state.ApplyDamage( 50, areaOfEffect: false, specialDeath: false, actions );
		Assert.Equal( 0.5f, state.BodyHealth, precision: 4 );

		// During 30 stun ticks, body health does not increase.
		for ( var i = 0; i < 30; i++ )
			state.Tick( actions );
		Assert.Equal( 0.5f, state.BodyHealth, precision: 4 );

		// Next 30 ticks (1.0s at 0.5/s) restores body health to 1.0.
		for ( var i = 0; i < 30; i++ )
			state.Tick( actions );
		Assert.Equal( 1.0f, state.BodyHealth, precision: 4 );
	}

	static DestructiblePropDefinition MakeGlassPanel() => new(
		"halo2",
		"scenarios/objects/multi/zanzibar/glass_panel/glass_panel",
		MaximumVitality: 20,
		IndirectDamageSection: 0,
		GlobalIndirectMaterial: "glass",
		0, 0, 0, 0,
		CannotDieFromDamage: false,
		OnlyDamagedByExplosives: false,
		[new BarrelMaterial( "glass", "glass", 0 )],
		[
			new BarrelDamageSection( "glass", BarrelDamageSectionFlags.TakesFullDamageWhenObjectDies, 1f, [
				new BarrelInstantResponse( 0, BarrelInstantResponseFlags.None, 0.5f,
					"effects/objects/multi/zanzibar/glass_crack", null, null,
					"glass", (int)DestructibleRegionDamageState.MinorDamage, "", "", 0f, null, "", 0 ),
				new BarrelInstantResponse( 0, BarrelInstantResponseFlags.DestroysObject, 0f,
					"effects/objects/multi/zanzibar/glass_shatter", null, null,
					"glass", (int)DestructibleRegionDamageState.Destroyed, "", "", 0f, null, "", 0 ),
			] ),
		],
		[
			new DestructibleVariantState( "glass", 1, "cracked", null, "" ),
			new DestructibleVariantState( "glass", 4, "none", null, "" ),
		],
		new Dictionary<string, BarrelDamageEffect>(),
		new Dictionary<string, BarrelEffectMeta>() );

	static DestructiblePropDefinition MakeMultiStageBarricade() => new(
		"halo3",
		"objects/levels/multi/high_ground/barricade/barricade",
		MaximumVitality: 100,
		IndirectDamageSection: 0,
		GlobalIndirectMaterial: "hard_metal_thin_hum",
		0, 0, 0, 0,
		CannotDieFromDamage: true,
		OnlyDamagedByExplosives: false,
		[new BarrelMaterial( "metal", "hard_metal_thin_hum", 0 )],
		[
			new BarrelDamageSection( "hull", BarrelDamageSectionFlags.None, 1f, [
				new BarrelInstantResponse( 0, BarrelInstantResponseFlags.None, 0.75f, null, null, null, "hull", 1, "", "", 0f, null, "", 0 ),
				new BarrelInstantResponse( 0, BarrelInstantResponseFlags.None, 0.50f, null, null, null, "hull", 2, "", "", 0f, null, "", 0 ),
				new BarrelInstantResponse( 0, BarrelInstantResponseFlags.None, 0.25f, null, null, null, "hull", 3, "", "", 0f, null, "", 0 ),
				new BarrelInstantResponse( 0, BarrelInstantResponseFlags.None, 0f, "fx/scenery_fx/barricade_break", null, null, "hull", 4, "", "", 0f, null, "", 0 ),
			] ),
		],
		[
			new DestructibleVariantState( "hull", 1, "minor_damage", null, "" ),
			new DestructibleVariantState( "hull", 2, "medium_damage", null, "" ),
			new DestructibleVariantState( "hull", 3, "major_damage", "fx/scenery_fx/barricade_smoke", "smoke" ),
			new DestructibleVariantState( "hull", 4, "destroyed", null, "" ),
		],
		new Dictionary<string, BarrelDamageEffect>(),
		new Dictionary<string, BarrelEffectMeta>() );

	static DestructiblePropDefinition MakeDualPanelCover() => new(
		"halo3",
		"objects/gear/covenant/military/cover/cover",
		MaximumVitality: 40,
		IndirectDamageSection: 0,
		GlobalIndirectMaterial: "hard_metal_thin_cov",
		0, 0, 0, 0,
		CannotDieFromDamage: true,
		OnlyDamagedByExplosives: false,
		[
			new BarrelMaterial( "left", "hard_metal_thin_left", 0 ),
			new BarrelMaterial( "right", "hard_metal_thin_right", 1 ),
		],
		[
			new BarrelDamageSection( "panel_left", BarrelDamageSectionFlags.AbsorbsBodyDamage, 0.5f, [
				new BarrelInstantResponse( 0, BarrelInstantResponseFlags.None, 0f, "fx/panel_break", null, null, "panel_left", 4, "", "", 0f, null, "", 0 ),
			] ),
			new BarrelDamageSection( "panel_right", BarrelDamageSectionFlags.AbsorbsBodyDamage, 0.5f, [
				new BarrelInstantResponse( 0, BarrelInstantResponseFlags.None, 0f, "fx/panel_break", null, null, "panel_right", 4, "", "", 0f, null, "", 0 ),
			] ),
		],
		[],
		new Dictionary<string, BarrelDamageEffect>(),
		new Dictionary<string, BarrelEffectMeta>() );

	static DestructiblePropDefinition MakeExplosiveOnlyShutter() => new(
		"halo3",
		"objects/levels/multi/standoff/shutter/shutter",
		MaximumVitality: 50,
		IndirectDamageSection: 0,
		GlobalIndirectMaterial: "hard_metal_thick_hum",
		0, 0, 0, 0,
		CannotDieFromDamage: false,
		OnlyDamagedByExplosives: true,
		[new BarrelMaterial( "metal", "hard_metal_thick_hum", 0 )],
		[
			new BarrelDamageSection( "main", BarrelDamageSectionFlags.TakesFullDamageWhenObjectDies, 1f, [
				new BarrelInstantResponse( 0, BarrelInstantResponseFlags.DestroysObject, 0f, "fx/scenery_fx/shutter_blast", null, null, "shutter", 4, "", "", 0f, null, "", 0 ),
			] ),
		],
		[],
		new Dictionary<string, BarrelDamageEffect>(),
		new Dictionary<string, BarrelEffectMeta>() );

	static DestructiblePropDefinition MakeDelayedLatch() => new(
		"halo3",
		"objects/levels/multi/zanzibar/bridge_latch/bridge_latch",
		MaximumVitality: 15,
		IndirectDamageSection: 0,
		GlobalIndirectMaterial: "hard_metal_thin_hum",
		0, 0, 0, 0,
		CannotDieFromDamage: false,
		OnlyDamagedByExplosives: false,
		[new BarrelMaterial( "latch", "hard_metal_thin_hum", 0 )],
		[
			new BarrelDamageSection( "latch", BarrelDamageSectionFlags.None, 1f, [
				new BarrelInstantResponse( 0, BarrelInstantResponseFlags.DestroysObject, 0f, "fx/latch_break", null, null,
					"latch", 3, "", "", 0.5f, "fx/latch_sparks", "spark", 0 ),
			] ),
		],
		[],
		new Dictionary<string, BarrelDamageEffect>(),
		new Dictionary<string, BarrelEffectMeta>() );

	[Fact]
	public void ZanzibarMainCraneLoosensEntireConstraintGroupAndDestroysPinRegion()
	{
		var def = MakeZanzibarMainCrane();
		var state = new DestructiblePropState( def );
		var actions = new List<DestructibleAction>();

		// Shooting the invulnerable ramp (hard_metal_thin_hum_grating, sec = -1) with strictMaterial does not trip the pin.
		state.ApplyDamage( 50, areaOfEffect: false, specialDeath: false, actions, globalMaterial: "hard_metal_thin_hum_grating", strictMaterial: true );
		Assert.Equal( 1f, state.GetSectionHealth( 0 ), precision: 4 );
		Assert.Empty( actions );

		// Shooting the pin below threshold (16 / 20 -> 0.2 remaining) destroys region 'pin' and loosens both swing_arm hinges.
		state.ApplyDamage( 16, areaOfEffect: false, specialDeath: false, actions, globalMaterial: "hard_metal_thin_hum_object", strictMaterial: true );
		Assert.False( state.Destroyed );
		Assert.Equal( (int)DestructibleRegionDamageState.Destroyed, state.GetRegionState( "pin" ) );
		Assert.Contains( actions, a => a.Kind == DestructibleActionKind.Transition && a.EffectMarker == "spooge" );
		Assert.Contains( actions, a => a.Kind == DestructibleActionKind.RegionState && a.Region == "pin" && a.NewState == 4 );
		var loosened = actions.Where( a => a.Kind == DestructibleActionKind.LoosenConstraint ).Select( a => a.ConstraintName ).ToList();
		Assert.Equal( ["b_hinge_arm", "b_hinge_link"], loosened );

		// Additional damage does not re-emit already loosened constraints.
		actions.Clear();
		state.ApplyDamage( 50, areaOfEffect: false, specialDeath: false, actions, globalMaterial: "hard_metal_thin_hum_object", strictMaterial: true );
		Assert.Empty( actions );
	}

	[Fact]
	public void ConstraintGroupOneOfAndDestroyResponsesFollowHaloRules()
	{
		var def = new DestructiblePropDefinition(
			"halo3",
			"objects/test/door/door",
			MaximumVitality: 100,
			IndirectDamageSection: 0,
			GlobalIndirectMaterial: "hard_metal_thin_hum",
			0, 0, 0, 0,
			CannotDieFromDamage: true,
			OnlyDamagedByExplosives: false,
			[new BarrelMaterial( "hard_metal_thin_hum", "hard_metal_thin_hum", 0 )],
			[
				new BarrelDamageSection( "hinge", BarrelDamageSectionFlags.None, 1f, [
					// Direct damage constraint name match (threshold 0.75) loosens b_hinge_a only.
					new BarrelInstantResponse( 0, BarrelInstantResponseFlags.None, 0.75f, null, null, null, "", 0, "", "", 0, null, "", 0,
						DestructibleConstraintDamageType.LoosenOneOfGroup, "hinge_a" ),
					// Group LoosenOneOfGroup (threshold 0.5) loosens the remaining unloosened member (b_hinge_b).
					new BarrelInstantResponse( 0, BarrelInstantResponseFlags.None, 0.50f, null, null, null, "", 0, "", "", 0, null, "", 0,
						DestructibleConstraintDamageType.LoosenOneOfGroup, "hinges" ),
					// Group DestroyEntireGroup (threshold 0) breaks both hinges.
					new BarrelInstantResponse( 0, BarrelInstantResponseFlags.None, 0f, null, null, null, "", 0, "", "", 0, null, "", 0,
						DestructibleConstraintDamageType.DestroyEntireGroup, "hinges" ),
				] ),
			],
			[],
			new Dictionary<string, BarrelDamageEffect>(),
			new Dictionary<string, BarrelEffectMeta>(),
			DamageConstraints:
			[
				new DestructibleDamageConstraint( "b_hinge_a", "hinge_a", "hinges", 1f ),
				new DestructibleDamageConstraint( "b_hinge_b", "hinge_b", "hinges", 1f ),
			] );

		var state = new DestructiblePropState( def, () => 0.1f );
		var actions = new List<DestructibleAction>();

		state.ApplyDamage( 25, false, false, actions );
		var first = Assert.Single( actions, a => a.Kind == DestructibleActionKind.LoosenConstraint );
		Assert.Equal( "b_hinge_a", first.ConstraintName );

		actions.Clear();
		state.ApplyDamage( 25, false, false, actions );
		var second = Assert.Single( actions, a => a.Kind == DestructibleActionKind.LoosenConstraint );
		Assert.Equal( "b_hinge_b", second.ConstraintName );

		actions.Clear();
		state.ApplyDamage( 50, false, false, actions );
		var destroyed = actions.Where( a => a.Kind == DestructibleActionKind.DestroyConstraint ).Select( a => a.ConstraintName ).ToList();
		Assert.Equal( ["b_hinge_a", "b_hinge_b"], destroyed );
	}

	[Fact]
	public void FallbackSectionResolutionSkipsZeroVitalityNullSection()
	{
		var def = new DestructiblePropDefinition(
			"halo2",
			"scenarios/objects/multi/zanzibar/main_crane/main_crane",
			MaximumVitality: 20,
			IndirectDamageSection: -1,
			GlobalIndirectMaterial: "hard_metal_thick",
			0, 0, 0, 0,
			CannotDieFromDamage: false,
			OnlyDamagedByExplosives: false,
			[
				new BarrelMaterial( "hard_metal_thin_hum_grating", "hard_metal_thin_hum_grating", 0 ),
				new BarrelMaterial( "destructable_metal", "hard_metal_thick_hum", 1 ),
			],
			[
				new BarrelDamageSection( "null", BarrelDamageSectionFlags.None, 0f, [] ),
				new BarrelDamageSection( "pin", BarrelDamageSectionFlags.None, 1f, [
					new BarrelInstantResponse( 0, BarrelInstantResponseFlags.None, 0f, "fx/pop", null, null, "pin", 4, "", "", 0, null, "", 0,
						DestructibleConstraintDamageType.LoosenEntireGroup, "crane_hinges" ),
				] ),
			],
			[],
			new Dictionary<string, BarrelDamageEffect>(),
			new Dictionary<string, BarrelEffectMeta>(),
			DamageConstraints: [new DestructibleDamageConstraint( "hinge01", "", "crane_hinges", 1f )] );

		var state = new DestructiblePropState( def );
		var actions = new List<DestructibleAction>();

		// Area damage with no global material skips the zero-vitality 'null' section and triggers 'pin'.
		state.ApplyDamage( 20, areaOfEffect: true, specialDeath: false, actions );
		Assert.Equal( 4, state.GetRegionState( "pin" ) );
		Assert.Contains( actions, a => a.Kind == DestructibleActionKind.LoosenConstraint && a.ConstraintName == "hinge01" );
	}

	static DestructiblePropDefinition MakeZanzibarMainCrane() => new(
		"halo3",
		"objects/levels/multi/zanzibar/main_crane/main_crane",
		MaximumVitality: 20,
		IndirectDamageSection: -1,
		GlobalIndirectMaterial: "hard_metal_thick",
		0, 0, 0, 0,
		CannotDieFromDamage: false,
		OnlyDamagedByExplosives: false,
		[
			new BarrelMaterial( "hard_metal_thick", "", -1 ),
			new BarrelMaterial( "hard_metal_thin_hum_grating", "", -1 ),
			new BarrelMaterial( "hard_metal_thin_hum_object", "", 0 ),
		],
		[
			new BarrelDamageSection( "pin", BarrelDamageSectionFlags.None, 1f, [
				new BarrelInstantResponse( 0, BarrelInstantResponseFlags.SkipSoundsOnGenericEffect, 0.2f,
					"fx/scenery_fx/explosions/human_explosion_small/human_explosion_small",
					"objects/levels/multi/zanzibar/main_crane/fx/main_crane_destroyed_for_sound",
					null, "pin", 4, "spooge", "", 0f, null, "", 0f,
					DestructibleConstraintDamageType.LoosenEntireGroup, "swing_arm" ),
			] ),
		],
		[],
		new Dictionary<string, BarrelDamageEffect>(),
		new Dictionary<string, BarrelEffectMeta>(),
		DamageConstraints:
		[
			new DestructibleDamageConstraint( "b_hinge_arm", "hinge_arm", "swing_arm", 1f ),
			new DestructibleDamageConstraint( "b_hinge_link", "hinge_link", "swing_arm", 1f ),
		],
		RegionExclusiveBones: new Dictionary<string, IReadOnlyList<string>> { ["pin"] = ["pin"] } );

	static DestructiblePropDefinition MakeRechargingShieldPanel() => new(
		"halo3",
		"objects/gear/covenant/military/shield_panel/shield_panel",
		MaximumVitality: 100,
		IndirectDamageSection: 0,
		GlobalIndirectMaterial: "energy_shield_thin_cov",
		MinimumStunDamage: 5f,
		StunTime: 1f,
		RechargeFraction: 1f,
		HealthRechargeVelocity: 0.5f,
		CannotDieFromDamage: false,
		OnlyDamagedByExplosives: false,
		[new BarrelMaterial( "shield", "energy_shield_thin_cov", 0 )],
		[
			new BarrelDamageSection( "shield", BarrelDamageSectionFlags.None, 1f, [
				new BarrelInstantResponse( 0, BarrelInstantResponseFlags.None, 0f, "fx/shield_pop", null, null, "shield", 4, "", "", 0f, null, "", 0 ),
			] ),
		],
		[],
		new Dictionary<string, BarrelDamageEffect>(),
		new Dictionary<string, BarrelEffectMeta>() );
}
