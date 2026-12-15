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

	// Halo 2 builds each friction point's frame from its marker rotation; Halo 3 uses the vehicle's.
	public bool FrictionFrameFromMarker { get; init; }

	// Halo 3 bank lift subtracts 0.1 then clamps; Halo 2 zeroes |m| < 0.1 and keeps the rest.
	public bool BankLiftDeadZoneSubtracts { get; init; }

	// Halo 3 computes the pad oscillation frequency step with integer division.
	public bool IntegerOscillationFrequency { get; init; }

	// Parked damping touches only yaw in Halo 3 and every angular axis in Halo 2.
	public bool ParkedDampingYawOnly { get; init; }

	// Halo 3 scales gravity (gravity scale, jeep/tank adjust, fighter lift) while the vehicle is powered; Halo 2 never does.
	public bool PoweredGravityScale { get; init; }

	// Halo 3's havok component caps each body at 100 wu/s and 50 rad/s.
	public bool ClampBodyVelocity { get; init; }

	// The phmo linear/angular damping acts on the Havok body as max(0, 1 - dt * damping) per step. Halo 3 confirmed; Halo 2 unresolved.
	public bool BodyDamping { get; init; }

	// Halo 3 fades the engine function after a gear change; Halo 2 has no fade.
	public bool EngineShiftFade { get; init; }

	// Halo 2's fighter lift is an upward force of lift * g * gravity scale; Halo 3 scales gravity down by it instead.
	public bool FighterLiftIsForce { get; init; }

	// Halo 2 is assumed to cap the stick at length 1; Halo 3's unit throttle is the raw square stick ((1, -1) on a diagonal, per telemetry).
	public bool NormalizesThrottle { get; init; }

	// Halo 2 is assumed to turn the driver's aim at the unit's aiming limits; Halo 3's unit aim takes the driver's look on the same tick (telemetry).
	public bool LimitsDriverAim { get; init; }

	// Halo 3 queries the ground through the vehicle's phantom of 8-sphere multispheres, and a hit lands in the slot of its sphere index whichever multisphere it came from: points past the first 8 never ground, but on a query tick their sphere stands in for point i mod 8 when closer. Between queries each point keeps its cached plane, grounded even when it has lifted off.
	public bool GroundPhantom { get; init; }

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
		FrictionFrameFromMarker = false,
		BankLiftDeadZoneSubtracts = true,
		IntegerOscillationFrequency = true,
		ParkedDampingYawOnly = true,
		PoweredGravityScale = true,
		ClampBodyVelocity = true,
		BodyDamping = true,
		EngineShiftFade = true,
		FighterLiftIsForce = false,
		BoostForcesThrottle = true,
		GroundPhantom = true,
	};

	// BodyDamping is assumed on until Halo 2 telemetry settles it; flip it here.
	public static readonly HavokVehicleRules Halo2 = new()
	{
		Game = "halo2",
		IsHalo3 = false,
		TicksPerSecond = 30,
		GripGain = 1f / 30f,
		ClampGripNormalForce = false,
		FrictionFrameFromMarker = true,
		BankLiftDeadZoneSubtracts = false,
		IntegerOscillationFrequency = false,
		ParkedDampingYawOnly = false,
		PoweredGravityScale = false,
		ClampBodyVelocity = false,
		BodyDamping = true,
		EngineShiftFade = false,
		FighterLiftIsForce = true,
		BoostForcesThrottle = false,
		NormalizesThrottle = true,
		LimitsDriverAim = true,
	};

	public static HavokVehicleRules For( string game ) => game == "halo2" ? Halo2 : Halo3;
}
