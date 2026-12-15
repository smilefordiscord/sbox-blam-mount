using System;

namespace Blam.Vehicles;

// Every place the Halo 2 and Halo 3 vehicle code differs, so the shared sim reads one table instead of testing the game.
public sealed record HavokVehicleRules
{
	public string Game { get; init; } = "";
	public bool IsHalo3 { get; init; }

	// Gain of the gripping (viscous) friction branch: 0.033 in Halo 3, 1/30 in Halo 2.
	public float GripGain { get; init; }

	// Halo 3 clamps the gripping branch's normal force by maximum friction acceleration times mass.
	public bool ClampGripNormalForce { get; init; }

	// Halo 2 modulates damaged pads with its periodic noise function; Halo 3 with a sine.
	public bool NoiseOscillation { get; init; }

	// Halo 2 builds one 8-sphere multisphere from the friction points, so later points never touch (the Scorpion's four centre points).
	public int FrictionSphereLimit { get; init; } = int.MaxValue;

	// Parked damping touches only yaw in Halo 3 and every angular axis in Halo 2.
	public bool ParkedDampingYawOnly { get; init; }

	// Halo 3's havok component caps each body at 100 wu/s and 50 rad/s.
	public bool ClampBodyVelocity { get; init; }

	// The phmo linear/angular damping acts on the Havok body as max(0, 1 - dt * damping) per step, in both games.
	public bool BodyDamping { get; init; }

	// Halo 3 fades the engine function after a gear change; Halo 2 has no fade.
	public bool EngineShiftFade { get; init; }

	// Halo 2's fighter lift is an upward force of lift * g * gravity scale; Halo 3 scales gravity down by it instead.
	public bool FighterLiftIsForce { get; init; }

	// Halo 3 boosting forces the stick to full forward.
	public bool BoostForcesThrottle { get; init; }

	// Game ticks per second; the vehicle update and the Havok world advance run once per tick.
	public int TicksPerSecond { get; init; } = 30;
	public float TickLength => 1f / TicksPerSecond;

	// Halo 3 writes its tick-count thresholds for 30 Hz and multiplies them by floor(ticks per second / 30).
	public int TickCountScale => Math.Max( 1, TicksPerSecond / 30 );

	public const float Gravity = 4.1712594f;

	public static readonly HavokVehicleRules Halo3 = new()
	{
		Game = "halo3",
		IsHalo3 = true,
		TicksPerSecond = 60,
		GripGain = 0.033f,
		ClampGripNormalForce = true,
		ParkedDampingYawOnly = true,
		ClampBodyVelocity = true,
		BodyDamping = true,
		EngineShiftFade = true,
		FighterLiftIsForce = false,
		BoostForcesThrottle = true,
	};

	public static readonly HavokVehicleRules Halo2 = new()
	{
		Game = "halo2",
		IsHalo3 = false,
		TicksPerSecond = 60,
		GripGain = 1f / 30f,
		ClampGripNormalForce = false,
		NoiseOscillation = true,
		FrictionSphereLimit = 8,
		ParkedDampingYawOnly = false,
		ClampBodyVelocity = false,
		BodyDamping = true,
		EngineShiftFade = false,
		FighterLiftIsForce = true,
		BoostForcesThrottle = false,
	};

	public static HavokVehicleRules For( string game ) => game == "halo2" ? Halo2 : Halo3;
}
