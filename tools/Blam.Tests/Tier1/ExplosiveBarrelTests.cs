using Xunit;

namespace Blam.Tests.Tier1;

public sealed class ExplosiveBarrelTests
{
	[Theory]
	[InlineData( "mount://halo2/objects/gear/human/military/fusion_coil/fusion_coil_physics.vmdl", "halo2", "objects/gear/human/military/fusion_coil/fusion_coil" )]
	[InlineData( "halo2/objects/gear/human/military/fusion_coil/fusion_coil_physics_rc0123abcd.vmdl", "halo2", "objects/gear/human/military/fusion_coil/fusion_coil" )]
	[InlineData( "halo2/scenarios/objects/multi/lockout/power_module/power_module_baked_0123456789abcdef.vmdl", "halo2", "scenarios/objects/multi/lockout/power_module/power_module" )]
	[InlineData( "mount://halo3/objects/gear/human/military/fusion_coil/fusion_coil.vmdl", "halo3", "objects/gear/human/military/fusion_coil/fusion_coil" )]
	[InlineData( "mount://halo3/objects/gear/human/industrial/propane_tank/propane_tank.vmdl", "halo3", "objects/gear/human/industrial/propane_tank/propane_tank" )]
	[InlineData( "mount://halo3odst/objects/gear/human/industrial/propane_tank/propane_tank.vmdl", "halo3odst", "objects/gear/human/industrial/propane_tank/propane_tank" )]
	public void ModelNameNormalizesToGameAndHlmtPath( string modelName, string expectedGame, string expectedPath )
	{
		Assert.True( ExplosiveBarrelPaths.TryParseModelName( modelName, out var game, out var path ) );
		Assert.Equal( expectedGame, game );
		Assert.Equal( expectedPath, path );
	}

	[Theory]
	[InlineData( "" )]
	[InlineData( "mount://haloce/weapons/pistol/pistol.vmdl" )]
	[InlineData( "models/citizen/citizen.vmdl" )]
	public void NonHalo2Or3ModelsAreIgnored( string modelName )
	{
		Assert.False( ExplosiveBarrelPaths.TryParseModelName( modelName, out _, out _ ) );
	}

	[Fact]
	public void Halo2FusionCoilFuseAndChainReaction()
	{
		var def = MakeHalo2FusionCoil();
		var state = new ExplosiveBarrelState( def );
		var actions = new List<BarrelAction>();

		// 12 / 15 = 0.8 >= 0.75: triggers 4s kill fuse + major damage looping effect, body still alive at 0.2.
		state.ApplyDamage( 12, areaOfEffect: false, specialDeath: false, actions );
		Assert.False( state.Dead );
		Assert.False( state.Destroyed );
		Assert.Contains( actions, a => a.Kind == BarrelActionKind.StateEffect && a.GenericEffect == "effects/objects/gear/human/military/fusion_coil_major" );

		// Tick through 4.0s fuse (120 ticks) -> kills object -> sec[1] schedules 0.2s (6 ticks) detonation.
		actions.Clear();
		for ( var i = 0; i < 120; i++ )
			state.Tick( actions );
		Assert.True( state.Dead );
		Assert.False( state.Destroyed );
		Assert.Empty( actions );

		// 6 more ticks (0.2s) -> explodes and destroys.
		for ( var i = 0; i < 6; i++ )
			state.Tick( actions );
		Assert.True( state.Destroyed );
		var boom = Assert.Single( actions, a => a.Kind == BarrelActionKind.Transition );
		Assert.Equal( "effects/objects/gear/human/military/fusion_coil_destroyed", boom.GenericEffect );
		Assert.Equal( "objects/gear/human/military/damage_effects/fusion_coil_explosion", boom.DamageEffect );

		// Chain reaction via area damage hits indirect section (sec[1]) directly and detonates in 0.2s.
		var chain = new ExplosiveBarrelState( def );
		actions.Clear();
		chain.ApplyDamage( 60, areaOfEffect: true, specialDeath: true, actions );
		Assert.True( chain.Dead );
		Assert.False( chain.Destroyed );
		for ( var i = 0; i < 6; i++ )
			chain.Tick( actions );
		Assert.True( chain.Destroyed );
		Assert.Contains( actions, a => a.Kind == BarrelActionKind.Transition && a.DamageEffect == "objects/gear/human/military/damage_effects/fusion_coil_explosion" );
	}

	[Fact]
	public void SingleHitCrossingMultipleThresholdsTriggersBothResponses()
	{
		var def = MakeHalo2Battery();
		var state = new ExplosiveBarrelState( def );
		var actions = new List<BarrelAction>();

		// 40 / 50 = 0.8 -> remaining 0.2 crosses BOTH 0.5 (medium damage) AND 0.25 (5s fuse + delay effect).
		state.ApplyDamage( 40, areaOfEffect: false, specialDeath: false, actions );
		Assert.False( state.Dead );
		Assert.False( state.Destroyed );
		Assert.Contains( actions, a => a.Kind == BarrelActionKind.StateEffect && a.GenericEffect == "effects/objects/gear/covenant/battery/battery_damage_perm" );
		Assert.Contains( actions, a => a.Kind == BarrelActionKind.DelayEffect && a.GenericEffect == "effects/objects/gear/covenant/battery/battery_major_damage_perm" );

		// After 5s (150 ticks), the fuse explodes the battery.
		actions.Clear();
		for ( var i = 0; i < 150; i++ )
			state.Tick( actions );
		Assert.True( state.Destroyed );
		Assert.Contains( actions, a => a.Kind == BarrelActionKind.Transition && a.DamageEffect == "objects/gear/covenant/military/battery/damage_effects/battery_explosion" );
	}

	[Fact]
	public void Halo3BatteryFuseTriggersTakesFullDamageWhenDestroyedSection()
	{
		var def = MakeHalo3Battery();
		var state = new ExplosiveBarrelState( def );
		var actions = new List<BarrelAction>();

		// Cross 0.25 threshold (24 / 30 = 0.8 -> remaining 0.2).
		state.ApplyDamage( 24, areaOfEffect: false, specialDeath: false, actions );
		Assert.False( state.Destroyed );

		// 5s fuse fires DestroysObject on sec[0], which must trigger sec[1] (TakesFullDamageWhenObjectDestroyed, 0.1s delay).
		actions.Clear();
		for ( var i = 0; i < 150; i++ )
			state.Tick( actions );
		Assert.False( state.Destroyed );

		// 3 ticks (0.1s) later: explodes with SkipGenericSounds + specific effect + damage, then destroys.
		for ( var i = 0; i < 3; i++ )
			state.Tick( actions );
		Assert.True( state.Destroyed );
		var boom = Assert.Single( actions, a => a.Kind == BarrelActionKind.Transition );
		Assert.True( boom.SkipGenericSounds );
		Assert.Equal( "fx/scenery_fx/explosions/covenant_explosion_medium/covenant_explosion_medium", boom.GenericEffect );
		Assert.Equal( "objects/gear/covenant/military/battery/fx/trans_battery_destroyed", boom.SpecificEffect );
		Assert.Equal( "objects/gear/covenant/military/battery/damage_effects/battery_explosion", boom.DamageEffect );
	}

	[Fact]
	public void Halo3PropaneTankVentsOnNormalHitAndDetonatesFastOnSpecialDeath()
	{
		var def = MakeHalo3PropaneTank();

		// Normal bullet damage (30 / 40 = 0.75) starts 2s venting_gas delay.
		var normal = new ExplosiveBarrelState( def );
		var actions = new List<BarrelAction>();
		normal.ApplyDamage( 30, areaOfEffect: false, specialDeath: false, actions );
		Assert.False( normal.Destroyed );
		Assert.Contains( actions, a => a.Kind == BarrelActionKind.DelayEffect && a.GenericEffect == "objects/gear/human/industrial/propane_tank/fx/venting_gas" );

		// After 2s (60 ticks), explodes with human_explosion_medium.
		actions.Clear();
		for ( var i = 0; i < 60; i++ )
			normal.Tick( actions );
		Assert.True( normal.Destroyed );
		Assert.Contains( actions, a => a.Kind == BarrelActionKind.Transition && a.GenericEffect == "fx/scenery_fx/explosions/human_explosion_medium/human_explosion_medium" );

		// Explosive/special death hit triggers fast 0.1s human_explosion_large instead of venting.
		var blast = new ExplosiveBarrelState( def );
		actions.Clear();
		blast.ApplyDamage( 60, areaOfEffect: true, specialDeath: true, actions );
		Assert.DoesNotContain( actions, a => a.Kind == BarrelActionKind.DelayEffect );
		for ( var i = 0; i < 3; i++ )
			blast.Tick( actions );
		Assert.True( blast.Destroyed );
		Assert.Contains( actions, a => a.Kind == BarrelActionKind.Transition && a.GenericEffect == "fx/scenery_fx/explosions/human_explosion_large/human_explosion_large" );
	}

	static ExplosiveBarrelDefinition MakeHalo2FusionCoil() => new(
		"halo2",
		"objects/gear/human/military/fusion_coil/fusion_coil",
		MaximumVitality: 15,
		IndirectDamageSection: 1,
		GlobalIndirectMaterial: "hard_metal_thick_hum",
		0, 0, 0, 0, false,
		[new BarrelMaterial( "hard_metal_thick_hum", "hard_metal_thin_hum", 0 )],
		[
			new BarrelDamageSection( "main", BarrelDamageSectionFlags.Headshotable, 0.75f, [
				new BarrelInstantResponse( 0, BarrelInstantResponseFlags.KillsObject, 0, null, null, null, "", 0, "", "", 4f, null, "", 0 ),
				new BarrelInstantResponse( 0, BarrelInstantResponseFlags.None, 0, null, null, null, "coil", 3, "", "", 0f, null, "", 0 ),
			] ),
			new BarrelDamageSection( "coil", BarrelDamageSectionFlags.TakesFullDamageWhenObjectDies | BarrelDamageSectionFlags.TakesFullDamageWhenObjectDestroyed, 1f, [
				new BarrelInstantResponse( 0, BarrelInstantResponseFlags.DestroysObject | BarrelInstantResponseFlags.ForceUnattachedEffects, 0,
					"effects/objects/gear/human/military/fusion_coil_destroyed", null, "objects/gear/human/military/damage_effects/fusion_coil_explosion",
					"", 0, "core", "core", 0.2f, null, "", 0 ),
			] ),
		],
		[new BarrelVariantState( "coil", 3, "effects/objects/gear/human/military/fusion_coil_major", "core" )],
		new Dictionary<string, BarrelDamageEffect>(),
		new Dictionary<string, BarrelEffectMeta>() );

	static ExplosiveBarrelDefinition MakeHalo2Battery() => new(
		"halo2",
		"objects/gear/covenant/military/battery/battery",
		MaximumVitality: 50,
		IndirectDamageSection: 0,
		GlobalIndirectMaterial: "hard_metal_thin_cov",
		0, 0, 0, 0, false,
		[new BarrelMaterial( "metal", "hard_metal_thick_cov", 0 )],
		[
			new BarrelDamageSection( "body", BarrelDamageSectionFlags.None, 1f, [
				new BarrelInstantResponse( 0, BarrelInstantResponseFlags.None, 0.5f, null, null, null, "object", 2, "", "", 0f, null, "", 0 ),
				new BarrelInstantResponse( 0, BarrelInstantResponseFlags.DestroysObject | BarrelInstantResponseFlags.ForceUnattachedEffects, 0.25f,
					"effects/objects/gear/covenant/battery/battery_explosion", null, "objects/gear/covenant/military/battery/damage_effects/battery_explosion",
					"object", 3, "", "", 5f, "effects/objects/gear/covenant/battery/battery_major_damage_perm", "lens_flare", 0 ),
			] ),
			new BarrelDamageSection( "body_death", BarrelDamageSectionFlags.TakesFullDamageWhenObjectDies, 1f, [
				new BarrelInstantResponse( 0, BarrelInstantResponseFlags.DestroysObject | BarrelInstantResponseFlags.ForceUnattachedEffects, 0,
					"effects/objects/gear/covenant/battery/battery_explosion", null, "objects/gear/covenant/military/battery/damage_effects/battery_explosion",
					"object", 4, "", "", 0.1f, null, "", 0 ),
			] ),
		],
		[
			new BarrelVariantState( "object", 2, "effects/objects/gear/covenant/battery/battery_damage_perm", "lens_flare" ),
			new BarrelVariantState( "object", 3, "effects/objects/gear/covenant/battery/battery_major_damage_perm", "lens_flare" ),
		],
		new Dictionary<string, BarrelDamageEffect>(),
		new Dictionary<string, BarrelEffectMeta>() );

	static ExplosiveBarrelDefinition MakeHalo3Battery() => new(
		"halo3",
		"objects/gear/covenant/military/battery/battery",
		MaximumVitality: 30,
		IndirectDamageSection: 1,
		GlobalIndirectMaterial: "hard_metal_thin_cov",
		0, 0, 0, 0, false,
		[new BarrelMaterial( "hard_metal_thin_cov", "energy_shield_thin_cov", 0 )],
		[
			new BarrelDamageSection( "body", BarrelDamageSectionFlags.Headshotable, 1f, [
				new BarrelInstantResponse( 0, BarrelInstantResponseFlags.None, 0.5f, null, null, null, "object", 2, "", "", 0f, null, "", 0 ),
				new BarrelInstantResponse( 0, BarrelInstantResponseFlags.DestroysObject | BarrelInstantResponseFlags.ForceUnattachedEffects, 0.25f,
					null, null, null, "object", 3, "", "", 5f, null, "", 0 ),
			] ),
			new BarrelDamageSection( "body_death", BarrelDamageSectionFlags.TakesFullDamageWhenObjectDies | BarrelDamageSectionFlags.TakesFullDamageWhenObjectDestroyed, 1f, [
				new BarrelInstantResponse( 0, BarrelInstantResponseFlags.DestroysObject | BarrelInstantResponseFlags.ForceUnattachedEffects | BarrelInstantResponseFlags.SkipSoundsOnGenericEffect, 0,
					"fx/scenery_fx/explosions/covenant_explosion_medium/covenant_explosion_medium",
					"objects/gear/covenant/military/battery/fx/trans_battery_destroyed",
					"objects/gear/covenant/military/battery/damage_effects/battery_explosion",
					"object", 4, "explosion_center", "", 0.1f, null, "", 0 ),
			] ),
		],
		[],
		new Dictionary<string, BarrelDamageEffect>(),
		new Dictionary<string, BarrelEffectMeta>() );

	static ExplosiveBarrelDefinition MakeHalo3PropaneTank() => new(
		"halo3",
		"objects/gear/human/industrial/propane_tank/propane_tank",
		MaximumVitality: 40,
		IndirectDamageSection: 0,
		GlobalIndirectMaterial: "hard_metal_thin_hum",
		0, 0, 0, 0, false,
		[new BarrelMaterial( "hard_metal_thin_hum", "hard_metal_thin_hum", 0 )],
		[
			new BarrelDamageSection( "death", BarrelDamageSectionFlags.Headshotable, 0.75f, [
				new BarrelInstantResponse( 0, BarrelInstantResponseFlags.DestroysObject | BarrelInstantResponseFlags.OnlyOnSpecialDeath, 0,
					"fx/scenery_fx/explosions/human_explosion_large/human_explosion_large", null,
					"objects/gear/covenant/military/battery/damage_effects/battery_explosion",
					"propane", 4, "propane", "", 0.1f, null, "", 0 ),
				new BarrelInstantResponse( 0, BarrelInstantResponseFlags.DestroysObject | BarrelInstantResponseFlags.OnlyNotOnSpecialDeath, 0,
					"fx/scenery_fx/explosions/human_explosion_medium/human_explosion_medium", null,
					"objects/gear/covenant/military/battery/damage_effects/battery_explosion",
					"propane", 4, "propane", "", 2f, "objects/gear/human/industrial/propane_tank/fx/venting_gas", "", 0 ),
			] ),
		],
		[],
		new Dictionary<string, BarrelDamageEffect>(),
		new Dictionary<string, BarrelEffectMeta>() );
}
