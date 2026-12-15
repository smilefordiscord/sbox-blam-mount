using System;
using System.Collections.Generic;
using System.Numerics;
using Blam.Vehicles;
using Xunit;

namespace Blam.Tests.Tier1;

// Halo 3's collision damage, impact sounds, vehicle death and the scout, tank and aiming audio inputs, against the sandbox map's tags and the Ghost recording (docs/halo3/vehicles/collision-damage.md).
public sealed class VehicleCollisionTests
{
	const float Tick = 1 / 30f;

	// globals\collision_damage\default, vehicle_small, vehicle_medium and biped_player as sandbox.map has them.
	static readonly CollisionDamageDefinition Default = CollisionDamageDefinition.FromFloats( [1, 1, 1.5f, 4.5f, 0.1f, 1, 7, 14, 0.1f, 1] );
	static readonly CollisionDamageDefinition VehicleSmall = CollisionDamageDefinition.FromFloats( [1.2f, 1, 3, 8, 0, 0, 0, 0, 0, 0] ).Resolve( Default );
	static readonly CollisionDamageDefinition VehicleMedium = CollisionDamageDefinition.FromFloats( [1.2f, 1, 3, 8, 0, 0, 8, 14, 0, 0] ).Resolve( Default );
	static readonly CollisionDamageDefinition BipedPlayer = CollisionDamageDefinition.FromFloats( [0.5f, 0.25f, 0, 0, 0, 0, 9, 11, 0, 0] ).Resolve( Default );

	[Fact]
	public void UnsetFieldsTakeTheGlobalDefault()
	{
		Assert.Equal( CollisionDamageDefinition.FromFloats( [1.2f, 1, 3, 8, 0.1f, 1, 7, 14, 0.1f, 1] ), VehicleSmall );
		Assert.Equal( CollisionDamageDefinition.FromFloats( [0.5f, 0.25f, 1.5f, 4.5f, 0.1f, 1, 9, 11, 0.1f, 1] ), BipedPlayer );
	}

	[Fact]
	public void GhostRunningOverAPlayer()
	{
		// 5 wu/s into a standing player: 5 x 1.2 = 6, past biped_player's 4.5, so all of the player's health and a fifth more.
		var impact = VehicleCollisionDamage.Impact( 5, Vector3.Zero, new Vector3( 5, 0, 0 ), VehicleSmall, allies: false );
		Assert.Equal( 6, impact, 4 );
		var amount = VehicleCollisionDamage.ImpactAmount( impact, BipedPlayer );
		Assert.Equal( 1, amount, 4 );
		Assert.Equal( 120.01f, VehicleCollisionDamage.ImpactPoints( amount, 100, 100 ), 2 );

		// 2 wu/s: 2.4 lands 0.9 / 3 of the way from 0.1 to 1.
		amount = VehicleCollisionDamage.ImpactAmount( VehicleCollisionDamage.Impact( 2, Vector3.Zero, new Vector3( 2, 0, 0 ), VehicleSmall, false ), BipedPlayer );
		Assert.Equal( 0.37f, amount, 4 );
		Assert.Equal( 0.37f * 100 * (1 + 0.0001f), VehicleCollisionDamage.ImpactPoints( amount, 100, 100 ), 2 );

		// Allies use the recoil scale: 2 x 1.0 is past 1.5 by 0.5.
		amount = VehicleCollisionDamage.ImpactAmount( VehicleCollisionDamage.Impact( 2, Vector3.Zero, new Vector3( 2, 0, 0 ), VehicleSmall, true ), BipedPlayer );
		Assert.Equal( 0.25f, amount, 4 );
	}

	[Fact]
	public void SharedMotionAndSlowImpactsDealNothing()
	{
		// Catching a player running the same way: only the hitter's speed across the victim's counts.
		Assert.Equal( 0, VehicleCollisionDamage.Impact( 5, new Vector3( 4, 0, 0 ), new Vector3( 5, 0, 0 ), VehicleSmall, false ), 4 );
		// Both under 1.5 wu/s.
		Assert.Equal( 0, VehicleCollisionDamage.Impact( 1.4f, Vector3.Zero, new Vector3( 1.4f, 0, 0 ), VehicleSmall, false ) );
		// Under biped_player's 1.5 minimum after scaling.
		Assert.Equal( 0, VehicleCollisionDamage.ImpactAmount( 1.5f, BipedPlayer ) );
	}

	[Fact]
	public void AbsoluteDamageCapsHealth()
	{
		// vehicle_medium: 0.1 at 8 wu/s of change up to 1 at 14, only above 4 wu/s.
		var amount = VehicleCollisionDamage.AbsoluteAmount( 10, 11, VehicleMedium );
		Assert.Equal( 0.55f, amount, 4 );
		Assert.Equal( 0, VehicleCollisionDamage.AbsoluteAmount( 3.9f, 11, VehicleMedium ) );
		// Full health keeps (1 - amount); a damaged vehicle never drops below a twentieth.
		Assert.Equal( 220, VehicleCollisionDamage.AbsolutePoints( amount, 400, 400 ), 2 );
		Assert.Equal( 10, VehicleCollisionDamage.AbsolutePoints( 1, 30, 400 ), 2 );
		Assert.Equal( 0, VehicleCollisionDamage.AbsolutePoints( 1, 15, 400 ) );
	}

	[Fact]
	public void ImpactPlaysOnceAtItsScale()
	{
		// Halo 3 vehicle: 0.6..4 wu/s. A one-tick hit of 2.3 queues when it ends and plays then.
		var tracker = new VehicleImpactTracker( VehicleImpactTracker.RangeOf( false, VehicleImpactKind.Vehicle ) );
		Assert.Equal( 0, tracker.Tick( 2.3f, 3, 0, 0 ).Scale );
		Assert.Equal( 0.5f, tracker.Tick( 0, 3, 0, 0 ).Scale, 4 );
		// Within 0.2 s a repeat must be 1.3 times louder; three ticks must pass first.
		tracker.Tick( 0, 3, 0, 0 );
		tracker.Tick( 2.6f, 3, 0, 0 );
		Assert.Equal( 0, tracker.Tick( 0, 3, 0, 0 ).Scale );
		tracker.Tick( 3.5f, 3, 0, 0 );
		Assert.Equal( (3.5f - 0.6f) / 3.4f, tracker.Tick( 0, 3, 0, 0 ).Scale, 4 );

		// Halo 2 has no vehicle range: 0.3..2 saturates at 2.
		var halo2 = new VehicleImpactTracker( VehicleImpactTracker.RangeOf( true, VehicleImpactKind.Default ) );
		halo2.Tick( 2.3f, 3, 0, 0 );
		Assert.Equal( 1, halo2.Tick( 0, 3, 0, 0 ).Scale, 4 );

		// Too slow overall and not spinning: no hit.
		var slow = new VehicleImpactTracker( VehicleImpactTracker.RangeOf( false, VehicleImpactKind.Vehicle ) );
		slow.Tick( 2.3f, 0.4f, 0, 0 );
		Assert.Equal( 0, slow.Tick( 0, 0.4f, 0, 0 ).Scale );
	}

	[Fact]
	public void ScrapeLoopsAfterThreeTicksAndHoldsHalfASecond()
	{
		var tracker = new VehicleImpactTracker( VehicleImpactTracker.RangeOf( false, VehicleImpactKind.Vehicle ) );
		// Slipping as fast as it moves: sliding at (2 - 0.05) / 3.95.
		Assert.Equal( VehicleImpactLoop.None, tracker.Tick( 0, 2, 0, 2 ).Loop );
		Assert.Equal( VehicleImpactLoop.None, tracker.Tick( 0, 2, 0, 2 ).Loop );
		var started = tracker.Tick( 0, 2, 0, 2 );
		Assert.True( started.LoopStarted );
		Assert.Equal( VehicleImpactLoop.Sliding, started.Loop );
		Assert.Equal( 1.95f / 3.95f, started.LoopScale, 4 );
		// Stopped dead, it holds until half a second has passed since it started.
		for ( var i = 0; i < 14; i++ ) Assert.Equal( VehicleImpactLoop.Sliding, tracker.Tick( 0, 0, 0, 0 ).Loop );
		Assert.True( tracker.Tick( 0, 0, 0, 0 ).LoopStopped || tracker.Tick( 0, 0, 0, 0 ).LoopStopped );
		Assert.Equal( VehicleImpactLoop.None, tracker.Loop );
	}

	// The Ghost's engine (0.5, 2, 0.5, 4) and contrail (0.5, 2, 2.5, 8) from sandbox.map, against scratch/mcchost/vehtel/h3/ghost: full stick at 5.08 wu/s with hover 0.9955 holds scout state +4 at 0.7013, +8 at 0.6714, boosting +4 at 0.9004.
	[Fact]
	public void GhostEngineAndContrailMatchTheRecording()
	{
		var engine = new ScoutThrottleFunction( 0.5f, 2, 0.5f, 4 );
		var contrail = new ScoutThrottleFunction( 0.5f, 2, 2.5f, 8 );
		var velocity = new Vector3( 5.08f, 0, 0 );
		Assert.Equal( 0.70135f, VehicleAudioFormulas.ScoutEngineTarget( engine, 1, velocity, 0.9955f, false ), 4 );
		Assert.Equal( 0.90045f, VehicleAudioFormulas.ScoutEngineTarget( engine, 1, velocity, 0.9955f, true ), 4 );
		Assert.Equal( 0.6715f, VehicleAudioFormulas.ScoutContrailTarget( contrail, 1, velocity, Vector3.UnitX, false ), 4 );
		// Reversing, the contrail's speed term is nothing.
		Assert.Equal( 0.1f, VehicleAudioFormulas.ScoutContrailTarget( contrail, 1, -velocity, Vector3.UnitX, false ), 4 );
		// The seek moves at the response per second.
		Assert.Equal( 0.5f * Tick, VehicleAudioFormulas.Seek( 0, 0.70135f, engine.Response, Tick ), 6 );
		Assert.Equal( 0, VehicleAudioFormulas.ScoutEngineTarget( new ScoutThrottleFunction( 1, 1, 1, 1 ), 1, velocity, 1, false ) );
	}

	[Fact]
	public void TreadGrindAndAimingChange()
	{
		Assert.Equal( 0.5f, VehicleAudioFormulas.TreadGrind( 1, -1, 2, 50, 100 ), 5 );
		Assert.Equal( 0, VehicleAudioFormulas.TreadGrind( -1, 1, 2, 50, 100 ) );
		Assert.Equal( 0.25f, VehicleAudioFormulas.TreadGrind( 0, 0, 0, 50, 100 ), 5 );

		// 0.05 rad in a tick at 2 rad/s maximum is 0.75, kept as a byte; pitch doesn't count.
		var turned = new Vector3( MathF.Cos( 0.05f ), MathF.Sin( 0.05f ), 0.5f );
		Assert.Equal( 191 / 255f, VehicleAudioFormulas.HorizontalAimingChange( Vector3.UnitX, turned, 2, Tick ), 5 );
		Assert.Equal( 0, VehicleAudioFormulas.HorizontalAimingChange( Vector3.UnitX, turned, 0, Tick ) );
		Assert.Equal( 1, VehicleAudioFormulas.HorizontalAimingChange( Vector3.UnitX, Vector3.UnitY, 2, Tick ) );
	}

	// The Ghost's hull section (half the 400 vitality) and death section as sandbox.map's ghost.model has them.
	[Fact]
	public void GhostTakesDamageAndDies()
	{
		var state = new DestructiblePropState( Ghost() );
		var actions = new List<DestructibleAction>();
		// 50 points on the hull: a quarter of the section, so its 0.75 response sets hull to minor damage.
		state.ApplyDamage( 50, false, false, actions, "hard_metal_thick_cov_ghost" );
		var minor = Assert.Single( actions, a => a.Kind == DestructibleActionKind.RegionState );
		Assert.Equal( ("hull", 1), (minor.Region, minor.NewState) );
		Assert.False( state.Dead );
		actions.Clear();

		// The rest kills it: the death section explodes at once and destroys the hull and wing, then explodes again 8 s later.
		state.ApplyDamage( 360, false, false, actions, "hard_metal_thick_cov_ghost" );
		Assert.True( state.Dead );
		Assert.Contains( actions, a => a.Kind == DestructibleActionKind.Transition && a.EffectMarker == "fx_hull_explosion_start" );
		Assert.Equal( 4, state.GetRegionState( "l_wing" ) );
		actions.Clear();
		for ( var i = 0; i < 239; i++ ) state.Tick( actions );
		Assert.DoesNotContain( actions, a => a.EffectMarker == "fx_hull_explosion" );
		state.Tick( actions );
		var late = Assert.Single( actions, a => a.Kind == DestructibleActionKind.Transition );
		Assert.Equal( "fx_hull_explosion", late.EffectMarker );
		Assert.Equal( "objects/vehicles/damage_effects/med_trans_damage", late.DamageEffect );
	}

	static DestructiblePropDefinition Ghost()
	{
		const BarrelInstantResponseFlags NotSpecial = BarrelInstantResponseFlags.OnlyNotOnSpecialDeath;
		const string Explosion = "fx/scenery_fx/explosions/covenant_explosion_medium/covenant_explosion_medium";
		return new(
			"halo3", "objects/vehicles/ghost/ghost", MaximumVitality: 400, IndirectDamageSection: 2, GlobalIndirectMaterial: "",
			0, 0, 0, 0, CannotDieFromDamage: false, OnlyDamagedByExplosives: false,
			[new BarrelMaterial( "hull_metal", "hard_metal_thick_cov_ghost", 2 )],
			[
				new BarrelDamageSection( "death", BarrelDamageSectionFlags.TakesFullDamageWhenObjectDies, 1, [
					new BarrelInstantResponse( 0, NotSpecial, 0, Explosion, null, null, "hull", 4, "fx_hull_explosion_start", "", 0, null, "", 0 ),
					new BarrelInstantResponse( 0, NotSpecial, 0, "objects/vehicles/ghost/fx/destruction/trans_lwing_destroyed", null, null, "l_wing", 4, "", "", 0, null, "", 0 ),
					new BarrelInstantResponse( 0, NotSpecial, 0, Explosion, "objects/vehicles/ghost/fx/destruction/trans_hull_destroyed", "objects/vehicles/damage_effects/med_trans_damage", "seat", 4, "fx_hull_explosion", "", 8, null, "", 0 ),
				] ),
				new BarrelDamageSection( "special_death", BarrelDamageSectionFlags.None, 1, [] ),
				new BarrelDamageSection( "hull", BarrelDamageSectionFlags.None, 0.5f, [
					new BarrelInstantResponse( 0, BarrelInstantResponseFlags.None, 0.75f, null, null, null, "hull", 1, "", "", 0, null, "", 0 ),
					new BarrelInstantResponse( 0, BarrelInstantResponseFlags.None, 0.25f, "fx/scenery_fx/destruction/covenant_mech_break_medium/covenant_mech_break_medium", null, null, "hull", 2, "fx_hull_damage", "", 0, null, "", 0 ),
				] ),
			],
			[],
			new Dictionary<string, BarrelDamageEffect>(),
			new Dictionary<string, BarrelEffectMeta>() );
	}
}
