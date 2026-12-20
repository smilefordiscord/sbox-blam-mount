using System;
using System.Numerics;
using Blam.Gen3;
using Blam.Gen3.Tags;
using Xunit;

namespace Blam.Tests.Tier1;

public sealed class ReachArmorAbilityTests
{
	static byte[] LinearFunctionBytes( float min, float max, float a, float b )
	{
		// Header 0x20 (type 8 piecewise, flags 4 clamp) + u32 count=1 + segment kind 4 (16 bytes: kind, endX, a, b).
		var data = new byte[0x20 + 4 + 16];
		data[0] = Gen3Function.Piecewise;
		data[1] = 4;
		BitConverter.TryWriteBytes( data.AsSpan( 0x4, 4 ), min );
		BitConverter.TryWriteBytes( data.AsSpan( 0x8, 4 ), max );
		BitConverter.TryWriteBytes( data.AsSpan( 0x1C, 4 ), 20u );
		BitConverter.TryWriteBytes( data.AsSpan( 0x20, 4 ), 1u );
		data[0x24] = 4;
		BitConverter.TryWriteBytes( data.AsSpan( 0x28, 4 ), 1f );
		BitConverter.TryWriteBytes( data.AsSpan( 0x2C, 4 ), a );
		BitConverter.TryWriteBytes( data.AsSpan( 0x30, 4 ), b );
		return data;
	}

	[Fact]
	public void SprintToggleDrainAirborneAndFireCancel()
	{
		var def = new ReachEquipmentDefinition
		{
			TagPath = "objects/equipment/sprint/sprint",
			WarmupTime = 0f,
			Duration = -1f,
			EnergyRecoveryTime = 4.0f,
			MinimumActivationEnergy = 0.01f,
			ActivationEnergyCost = 0f,
			ActiveEnergyRate = -0.25f,
			RechargeRate = 5.0f,
			Charges = -1,
			ActivationType = ReachActivationType.Toggle,
			Flags = ReachEquipmentFlags.CannotActivateWhileAirborne | ReachEquipmentFlags.CannotBeActiveInVehicle | ReachEquipmentFlags.DeactivatedByFiringWeapon,
			HasSprint = true,
		};

		var state = new ReachArmorAbilityState();

		// Cannot activate airborne.
		var blocked = state.Step( def, new ReachAbilityStepInput( 0.1f, Pressed: true, Held: true, Grounded: false, InVehicle: false, StandingOnBiped: false, HorizontalSpeedWu: 0f ) );
		Assert.True( blocked.Blocked );
		Assert.Equal( ReachAbilityPhase.Idle, state.Phase );

		// Activates grounded, stays active when jumping (sprint-jump).
		var start = state.Step( def, new ReachAbilityStepInput( 0.1f, Pressed: true, Held: true, Grounded: true, InVehicle: false, StandingOnBiped: false, HorizontalSpeedWu: 2.2f ) );
		Assert.True( start.Activated );
		Assert.Equal( ReachAbilityPhase.Active, state.Phase );

		var jump = state.Step( def, new ReachAbilityStepInput( 1.0f, Pressed: false, Held: false, Grounded: false, InVehicle: false, StandingOnBiped: false, HorizontalSpeedWu: 3.5f ) );
		Assert.False( jump.Deactivated );
		Assert.Equal( ReachAbilityPhase.Active, state.Phase );
		Assert.Equal( 0.75f, state.Energy, 3 );

		// Cancels on firing weapon, then waits 4s recovery before recharging at +5/s.
		var fired = state.Step( def, new ReachAbilityStepInput( 0.1f, Pressed: false, Held: false, Grounded: true, InVehicle: false, StandingOnBiped: false, HorizontalSpeedWu: 3.5f, CombatCancelFired: true ) );
		Assert.True( fired.Deactivated );
		Assert.Equal( ReachAbilityPhase.Idle, state.Phase );

		state.Step( def, new ReachAbilityStepInput( 3.5f, Pressed: false, Held: false, Grounded: true, InVehicle: false, StandingOnBiped: false, HorizontalSpeedWu: 0f ) );
		Assert.True( state.Energy < 0.75f );

		state.Step( def, new ReachAbilityStepInput( 1.0f, Pressed: false, Held: false, Grounded: true, InVehicle: false, StandingOnBiped: false, HorizontalSpeedWu: 0f ) );
		Assert.Equal( 1.0f, state.Energy, 3 );
	}

	[Fact]
	public void JetpackHoldCostDrainAndImmediateRecharge()
	{
		var def = new ReachEquipmentDefinition
		{
			TagPath = "objects/equipment/jet_pack/jet_pack",
			EnergyRecoveryTime = 0f,
			MinimumActivationEnergy = 0.10f,
			ActivationEnergyCost = -0.05f,
			ActiveEnergyRate = -0.24f,
			RechargeRate = 0.15f,
			Charges = -1,
			ActivationType = ReachActivationType.Hold,
			Flags = ReachEquipmentFlags.CannotBeActiveInVehicle,
		};

		var state = new ReachArmorAbilityState();
		var act = state.Step( def, new ReachAbilityStepInput( 0.05f, Pressed: true, Held: true, Grounded: true, InVehicle: false, StandingOnBiped: false, HorizontalSpeedWu: 0f ) );
		Assert.True( act.Activated );
		Assert.Equal( 0.95f, state.Energy, 3 );

		state.Step( def, new ReachAbilityStepInput( 1.0f, Pressed: false, Held: true, Grounded: false, InVehicle: false, StandingOnBiped: false, HorizontalSpeedWu: 1f ) );
		Assert.Equal( 0.71f, state.Energy, 3 );

		var rel = state.Step( def, new ReachAbilityStepInput( 0.05f, Pressed: false, Held: false, Grounded: false, InVehicle: false, StandingOnBiped: false, HorizontalSpeedWu: 1f ) );
		Assert.True( rel.Deactivated );
		Assert.Equal( ReachAbilityPhase.Idle, state.Phase );

		// Immediate recharge with 0s recovery delay.
		var before = state.Energy;
		state.Step( def, new ReachAbilityStepInput( 1.0f, Pressed: false, Held: false, Grounded: false, InVehicle: false, StandingOnBiped: false, HorizontalSpeedWu: 0f ) );
		Assert.Equal( before + 0.15f, state.Energy, 3 );
	}

	[Fact]
	public void ArmorLockWarmupThresholdsAndDeactivatingExit()
	{
		var thresholds = new[]
		{
			new ReachInvincibilityThreshold( 0.01f, -0.25f, null, null ),
			new ReachInvincibilityThreshold( 0.11f, -0.33f, "discharge_small", null ),
			new ReachInvincibilityThreshold( 0.33f, -0.33f, "discharge_medium", null ),
			new ReachInvincibilityThreshold( 0.66f, -0.33f, "discharge_large", null ),
		};
		var def = new ReachEquipmentDefinition
		{
			TagPath = "objects/equipment/armor_lockup/armor_lockup",
			WarmupTime = 0.15f,
			EnergyRecoveryTime = 3.0f,
			MinimumActivationEnergy = 0.166f,
			ActivationEnergyCost = -0.05f,
			ActiveEnergyRate = -0.20f,
			RechargeRate = 0.09f,
			Charges = -1,
			ActivationType = ReachActivationType.Hold,
			Flags = ReachEquipmentFlags.CannotBeActiveWhileAirborne | ReachEquipmentFlags.HidesWeaponOnActivation | ReachEquipmentFlags.ThirdPersonCameraWhileActive,
			Invincibility = new ReachInvincibilityData( "energy_shield_invulnerable", 198, 0f, 0f, null, null, null, "armor_lock_shield_loop", "armor_lock_shield_post", Gen3Function.Empty, 0f, Gen3Function.Empty, thresholds ),
		};

		var state = new ReachArmorAbilityState();
		var w = state.Step( def, new ReachAbilityStepInput( 0.05f, Pressed: true, Held: true, Grounded: true, InVehicle: false, StandingOnBiped: false, HorizontalSpeedWu: 0f ) );
		Assert.True( w.WarmupStarted );
		Assert.Equal( ReachAbilityPhase.Warmup, state.Phase );

		var a = state.Step( def, new ReachAbilityStepInput( 0.16f, Pressed: false, Held: true, Grounded: true, InVehicle: false, StandingOnBiped: false, HorizontalSpeedWu: 0f ) );
		Assert.True( a.Activated );
		Assert.Equal( ReachAbilityPhase.Active, state.Phase );
		Assert.Equal( 0.95f, state.Energy, 3 );

		// Hold 1.5s: 0.05 + 0.30 = 0.35 burned -> discharge_medium (>= 0.33) + -0.33 energy adjustment.
		state.Step( def, new ReachAbilityStepInput( 1.5f, Pressed: false, Held: true, Grounded: true, InVehicle: false, StandingOnBiped: false, HorizontalSpeedWu: 0f ) );
		var exit = state.Step( def, new ReachAbilityStepInput( 0.01f, Pressed: false, Held: false, Grounded: true, InVehicle: false, StandingOnBiped: false, HorizontalSpeedWu: 0f, DeactivateDuration: 0.367f ) );
		Assert.True( exit.Deactivated );
		Assert.Equal( ReachAbilityPhase.Deactivating, state.Phase );
		Assert.NotNull( exit.TriggeredThreshold );
		Assert.Equal( "discharge_medium", exit.TriggeredThreshold.EffectTag );
		Assert.True( state.Energy < 0.35f );

		var done = state.Step( def, new ReachAbilityStepInput( 0.4f, Pressed: false, Held: false, Grounded: true, InVehicle: false, StandingOnBiped: false, HorizontalSpeedWu: 0f ) );
		Assert.True( done.DeactivateCompleted );
		Assert.Equal( ReachAbilityPhase.Idle, state.Phase );
	}

	[Fact]
	public void ActiveCamoSpeedCurveDrainsFasterWhenRunning()
	{
		// Matches active_camouflage.eqip: min=-0.067, max=0, linear curve 0.33..1.0 -> -0.02211 standing, -0.067 running.
		var fn = new Gen3Function( LinearFunctionBytes( 0f, -0.067f, 0.67f, 0.33f ) );
		var def = new ReachEquipmentDefinition
		{
			TagPath = "objects/equipment/active_camouflage/active_camouflage",
			EnergyRecoveryTime = 1.8f,
			MinimumActivationEnergy = 0.01f,
			ActivationEnergyCost = -0.02f,
			ActiveEnergyRate = 0f,
			RechargeRate = 0.067f,
			MovementSpeedToEnergyRate = fn,
			MovementSpeedDomain = 2.0f,
			Charges = -1,
			ActivationType = ReachActivationType.Toggle,
		};

		Assert.Equal( -0.02211f, def.EvaluateMoveSpeedEnergyRate( 0f ), 4 );
		Assert.Equal( -0.067f, def.EvaluateMoveSpeedEnergyRate( 2.0f ), 4 );

		var sStill = new ReachArmorAbilityState();
		sStill.Step( def, new ReachAbilityStepInput( 0.05f, Pressed: true, Held: true, Grounded: true, InVehicle: false, StandingOnBiped: false, HorizontalSpeedWu: 0f ) );
		sStill.Step( def, new ReachAbilityStepInput( 2.0f, Pressed: false, Held: false, Grounded: true, InVehicle: false, StandingOnBiped: false, HorizontalSpeedWu: 0f ) );

		var sRun = new ReachArmorAbilityState();
		sRun.Step( def, new ReachAbilityStepInput( 0.05f, Pressed: true, Held: true, Grounded: true, InVehicle: false, StandingOnBiped: false, HorizontalSpeedWu: 2.0f ) );
		sRun.Step( def, new ReachAbilityStepInput( 2.0f, Pressed: false, Held: false, Grounded: true, InVehicle: false, StandingOnBiped: false, HorizontalSpeedWu: 2.0f ) );

		Assert.True( sStill.Energy > sRun.Energy + 0.08f );
	}

	[Fact]
	public void DropShieldSpawnerDrainsEnergyAndBlocksOnBiped()
	{
		var def = new ReachEquipmentDefinition
		{
			TagPath = "objects/equipment/drop_shield/drop_shield",
			WarmupTime = 0.50f,
			EnergyRecoveryTime = 2.0f,
			MinimumActivationEnergy = 1.0f,
			ActivationEnergyCost = 0f,
			ActiveEnergyRate = 0f,
			RechargeRate = 0.054f,
			Charges = -1,
			ActivationType = ReachActivationType.Hold,
			Flags = ReachEquipmentFlags.CannotBeActiveWhileAirborne | ReachEquipmentFlags.CannotActivateWhileStandingOnBiped,
			Spawner = new ReachSpawnerData( "objects/equipment/drop_shield/drop_shield_shield/drop_shield_shield", null, 0f, 0.05f, 0f, 0f, 2 ),
		};

		var state = new ReachArmorAbilityState();
		var blocked = state.Step( def, new ReachAbilityStepInput( 0.05f, Pressed: true, Held: true, Grounded: true, InVehicle: false, StandingOnBiped: true, HorizontalSpeedWu: 0f ) );
		Assert.True( blocked.Blocked );

		state.Step( def, new ReachAbilityStepInput( 0.05f, Pressed: true, Held: true, Grounded: true, InVehicle: false, StandingOnBiped: false, HorizontalSpeedWu: 0f ) );
		Assert.Equal( ReachAbilityPhase.Warmup, state.Phase );

		var act = state.Step( def, new ReachAbilityStepInput( 0.50f, Pressed: false, Held: false, Grounded: true, InVehicle: false, StandingOnBiped: false, HorizontalSpeedWu: 0f ) );
		Assert.True( act.Activated );
		Assert.Equal( 0f, state.Energy, 4 );
	}

	[Fact]
	public void EvadeAllowsTwoBackToBackChargesAndSamplesDiveTrack()
	{
		var def = new ReachEquipmentDefinition
		{
			TagPath = "objects/equipment/evade/evade",
			EnergyRecoveryTime = 3.0f,
			MinimumActivationEnergy = 0.50f,
			ActivationEnergyCost = -0.50f,
			ActiveEnergyRate = 0f,
			RechargeRate = 2.0f,
			Charges = -1,
			ActivationType = ReachActivationType.Hold,
			Flags = ReachEquipmentFlags.CannotBeActiveWhileAirborne | ReachEquipmentFlags.BlocksTrackingWhileActive,
		};

		var state = new ReachArmorAbilityState();
		var first = state.Step( def, new ReachAbilityStepInput( 0.05f, Pressed: true, Held: true, Grounded: true, InVehicle: false, StandingOnBiped: false, HorizontalSpeedWu: 0f, IgnoreRelease: true ) );
		Assert.True( first.Activated );
		Assert.Equal( 0.50f, state.Energy, 3 );

		state.Step( def, new ReachAbilityStepInput( 0.733f, Pressed: false, Held: false, Grounded: true, InVehicle: false, StandingOnBiped: false, HorizontalSpeedWu: 0f, AbilityFinished: true, IgnoreRelease: true ) );
		Assert.Equal( ReachAbilityPhase.Idle, state.Phase );

		var second = state.Step( def, new ReachAbilityStepInput( 0.05f, Pressed: true, Held: true, Grounded: true, InVehicle: false, StandingOnBiped: false, HorizontalSpeedWu: 0f, IgnoreRelease: true ) );
		Assert.True( second.Activated );
		Assert.Equal( 0f, state.Energy, 3 );

		state.Step( def, new ReachAbilityStepInput( 0.733f, Pressed: false, Held: false, Grounded: true, InVehicle: false, StandingOnBiped: false, HorizontalSpeedWu: 0f, AbilityFinished: true, IgnoreRelease: true ) );
		var third = state.Step( def, new ReachAbilityStepInput( 0.05f, Pressed: true, Held: true, Grounded: true, InVehicle: false, StandingOnBiped: false, HorizontalSpeedWu: 0f, IgnoreRelease: true ) );
		Assert.True( third.Blocked );

		var track = new ReachDiveTrack( "dive_front", 3, 2f / 30f, [new Vector2( 0.10f, 0f ), new Vector2( 0.20f, 0f ), new Vector2( 0.10f, 0f )] );
		Assert.Equal( 0.40f, track.TotalDisplacementWu.X, 4 );
		Assert.Equal( 4.5f, track.SampleVelocityWuPerSec( 0.5f / 30f ).X, 3 );
	}

	[Fact]
	public void PoseOverlayMeshDecodesType0AndType1Blobs()
	{
		// Type 1 (2D triangulation): 3 points + 1 triangle (8-byte prim: v0,v1,v2,adj0,adj1,adj2,pad,pad).
		var tri = new byte[12 + 3 * 8 + 8];
		tri[0] = 1;
		tri[1] = 3;
		tri[2] = 1;
		BitConverter.TryWriteBytes( tri.AsSpan( 4, 4 ), 12 );
		BitConverter.TryWriteBytes( tri.AsSpan( 8, 4 ), 36 );
		BitConverter.TryWriteBytes( tri.AsSpan( 12, 4 ), -1.0f );
		BitConverter.TryWriteBytes( tri.AsSpan( 16, 4 ), 0.0f );
		BitConverter.TryWriteBytes( tri.AsSpan( 20, 4 ), 1.0f );
		BitConverter.TryWriteBytes( tri.AsSpan( 24, 4 ), 0.0f );
		BitConverter.TryWriteBytes( tri.AsSpan( 28, 4 ), 0.0f );
		BitConverter.TryWriteBytes( tri.AsSpan( 32, 4 ), 1.5f );
		tri[36] = 0; tri[37] = 1; tri[38] = 2; tri[39] = 255; tri[40] = 255; tri[41] = 255;

		var decodedTri = PoseOverlayMesh.Decode( tri );
		Assert.NotNull( decodedTri );
		Assert.Equal( 1, decodedTri.Type );
		Assert.Equal( 3, decodedTri.Points.Length );
		Assert.Equal( -1.0f, decodedTri.Points[0].Yaw, 4 );
		Assert.Equal( 1.5f, decodedTri.Points[2].Pitch, 4 );
		Assert.Equal( [0, 1, 2], decodedTri.Indices );

		// Type 0 (1D polyline): 2 points + 1 segment (4-byte prim: v0,v1,adj0,adj1).
		var seg = new byte[12 + 2 * 8 + 4];
		seg[0] = 0;
		seg[1] = 2;
		seg[2] = 1;
		BitConverter.TryWriteBytes( seg.AsSpan( 4, 4 ), 12 );
		BitConverter.TryWriteBytes( seg.AsSpan( 8, 4 ), 28 );
		BitConverter.TryWriteBytes( seg.AsSpan( 12, 4 ), -0.5f );
		BitConverter.TryWriteBytes( seg.AsSpan( 20, 4 ), 0.5f );
		seg[28] = 0; seg[29] = 1; seg[30] = 255; seg[31] = 255;

		var decodedSeg = PoseOverlayMesh.Decode( seg );
		Assert.NotNull( decodedSeg );
		Assert.Equal( 0, decodedSeg.Type );
		Assert.Equal( [0, 1], decodedSeg.Indices );

		// Truncated and out-of-range vertex index blobs must reject cleanly.
		Assert.Null( PoseOverlayMesh.Decode( new byte[8] ) );
		tri[38] = 9;
		Assert.Null( PoseOverlayMesh.Decode( tri ) );
	}

	[Fact]
	public void DropShieldThirdPersonRunningPhaseCoversWarmupActiveAndExit()
	{
		var def = new ReachEquipmentDefinition
		{
			TagPath = "objects/equipment/drop_shield/drop_shield",
			WarmupTime = 0.50f,
			EnergyRecoveryTime = 2.0f,
			MinimumActivationEnergy = 1.0f,
			RechargeRate = 0.054f,
			Charges = -1,
			ActivationType = ReachActivationType.Hold,
			Flags = ReachEquipmentFlags.ThirdPersonCameraWhileActive | ReachEquipmentFlags.HidesWeaponOnActivation | ReachEquipmentFlags.CannotBeActiveWhileAirborne,
			Spawner = new ReachSpawnerData( "objects/equipment/drop_shield/drop_shield_shield/drop_shield_shield", null, 0f, 0.05f, 0f, 0f, 2 ),
			ActivationAnimation = "drop_shield_enter",
			ActiveAnimation = "drop_shield_idle",
			DeactivateAnimation = "drop_shield_exit",
		};

		var state = new ReachArmorAbilityState();
		Assert.False( state.IsRunning );

		state.Step( def, new ReachAbilityStepInput( 0.05f, Pressed: true, Held: true, Grounded: true, InVehicle: false, StandingOnBiped: false, HorizontalSpeedWu: 0f ) );
		Assert.Equal( ReachAbilityPhase.Warmup, state.Phase );
		Assert.True( state.IsRunning );

		state.Step( def, new ReachAbilityStepInput( 0.50f, Pressed: false, Held: true, Grounded: true, InVehicle: false, StandingOnBiped: false, HorizontalSpeedWu: 0f ) );
		Assert.Equal( ReachAbilityPhase.Active, state.Phase );
		Assert.True( state.IsRunning );

		// Instant dome deploy finishes active phase and enters Deactivating for drop_shield_exit (15f = 0.467s).
		state.Step( def, new ReachAbilityStepInput( 0.05f, Pressed: false, Held: false, Grounded: true, InVehicle: false, StandingOnBiped: false, HorizontalSpeedWu: 0f, AbilityFinished: true, IgnoreRelease: true, DeactivateDuration: 0.467f ) );
		Assert.Equal( ReachAbilityPhase.Deactivating, state.Phase );
		Assert.True( state.IsRunning );

		state.Step( def, new ReachAbilityStepInput( 0.50f, Pressed: false, Held: false, Grounded: true, InVehicle: false, StandingOnBiped: false, HorizontalSpeedWu: 0f ) );
		Assert.Equal( ReachAbilityPhase.Idle, state.Phase );
		Assert.False( state.IsRunning );
	}
}
