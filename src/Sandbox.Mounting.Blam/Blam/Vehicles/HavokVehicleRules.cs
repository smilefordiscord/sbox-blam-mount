using System;

namespace Blam.Vehicles;

// Every place the Halo 2 and Halo 3 vehicle code differs, so the shared sim reads one table instead of testing the game.
public sealed record HavokVehicleRules
{
	public string Game { get; init; } = "";
	public bool IsHalo3 { get; init; }

	// Gain of the gripping (viscous) friction branch: 0.033 in Halo 3, 1/30 in Halo 2.
	public float GripGain { get; init; }

	// Gain of the sliding friction branch on top of its sqrt(0.9 * dynamic friction): Reach scales it by 0.033 like the gripping branch, Halo 2 and 3 don't.
	public float SlidingFrictionGain { get; init; } = 1f;

	// Halo 3 clamps the gripping branch's normal force by maximum friction acceleration times mass.
	public bool ClampGripNormalForce { get; init; }

	// Halo 2 modulates damaged pads with its periodic noise function; Halo 3 with a sine.
	public bool NoiseOscillation { get; init; }

	// Both games query the ground through 8-sphere Havok multispheres, so friction points past the eighth never touch (the Scorpion's four centre points).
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

	// Halo 3 queries the ground through the vehicle's phantom: between queries each point keeps its cached plane, grounded even when it has lifted off.
	public bool GroundPhantom { get; init; }

	// The ground query reports ground this far past a point's sphere, grounding it at the minimum compression. Halo 3: the Warthog and Chopper drops bracket it at 0.045-0.066 m, and 0.05 m (the landscape convex radius' size) fits both. Halo 2: eleven Warthog drops bracket it at 0.0326-0.0332 wu, Havok's default 0.1 m collision tolerance.
	public float GroundQueryTolerance { get; init; }

	// The shell Havok's level shape keeps around its polygons, which closest-point queries see and rays don't. Halo 3: the collision surface shape's radius, 0.05 * 0.328 wu. Halo 2: every recording's friction-point contacts sit 0.0100 wu above the BSP.
	public float LandscapeShell { get; init; }

	// Game ticks per second; the vehicle update and the Havok world advance run once per tick.
	public int TicksPerSecond { get; init; } = 30;
	public float TickLength => 1f / TicksPerSecond;

	// Halo 3 writes its tick-count thresholds for 30 Hz and multiplies them by floor(ticks per second / 30).
	public int TickCountScale => Math.Max( 1, TicksPerSecond / 30 );

	// Reach's fighters trick by playing the trick block's animations (root motion drives the body) instead of Halo 3's scripted rolls and loop.
	public bool AnimatedTricks { get; init; }

	// Reach's plane (traced in haloreach.dll): jump stops the speed seeks unless boost power is up, boost scales all three axes, and the bank also follows the velocity across the facing.
	public bool PlaneBanksWithVelocity { get; init; }

	public const float Gravity = 4.1712594f;

	public static readonly HavokVehicleRules Halo3 = new()
	{
		Game = global::Blam.Gen3.Gen3Game.Halo3.Ident,
		IsHalo3 = true,
		TicksPerSecond = 60,
		GripGain = 0.033f,
		ClampGripNormalForce = true,
		ParkedDampingYawOnly = true,
		ClampBodyVelocity = true,
		BodyDamping = true,
		EngineShiftFade = true,
		FighterLiftIsForce = false,
		FrictionSphereLimit = 8,
		GroundPhantom = true,
		GroundQueryTolerance = 0.05f / 3.048f,
		LandscapeShell = 0.05f * 0.328f,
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
		GroundQueryTolerance = 0.1f / 3.048f,
		LandscapeShell = 0.01f,
		ParkedDampingYawOnly = false,
		ClampBodyVelocity = false,
		BodyDamping = true,
		EngineShiftFade = false,
		FighterLiftIsForce = true,
	};

	// Reach keeps Halo 3's vehicle code except where its tags carry new data (gear functions, energy boost, split anti-gravity damping, the rewritten vtol), and scales sliding friction.
	public static readonly HavokVehicleRules Reach = Halo3 with
	{
		Game = global::Blam.Gen3.Gen3Game.HaloReach.Ident,
		SlidingFrictionGain = 0.033f,
		AnimatedTricks = true,
		PlaneBanksWithVelocity = true,
	};

	// Halo 3 and ODST drive by Halo 3's rules.
	public static HavokVehicleRules For( string game ) =>
		string.Equals( game, Halo2.Game, StringComparison.OrdinalIgnoreCase ) ? Halo2
		: string.Equals( game, Reach.Game, StringComparison.OrdinalIgnoreCase ) ? Reach
		: Halo3;
}
