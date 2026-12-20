using System;
using System.Collections.Generic;
using AnimationFrameInfo = Blam.Halo1.Tags.AnimationFrameInfo;

namespace Blam.Vehicles;

// Inside the namespace so these win over s&box's global vector types when this compiles into the mount.
using Quaternion = System.Numerics.Quaternion;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

public enum HavokHullShapeKind
{
	Sphere,
	Capsule,
	Hull,
}

// One solid shape of the vehicle's Havok body in model space (world units), with its own contact friction, restitution and global material.
public sealed record HavokHullShape( HavokHullShapeKind Kind, Vector3 Center, float Radius, Vector3 Bottom, Vector3 Top, IReadOnlyList<Vector3> Points,
	float Friction, float Restitution, string Material )
{
	public static HavokHullShape Sphere( Vector3 center, float radius, float friction, float restitution, string material ) =>
		new( HavokHullShapeKind.Sphere, center, radius, default, default, [], friction, restitution, material );

	public static HavokHullShape Capsule( Vector3 bottom, Vector3 top, float radius, float friction, float restitution, string material ) =>
		new( HavokHullShapeKind.Capsule, (bottom + top) * 0.5f, radius, bottom, top, [], friction, restitution, material );

	// A box grown by Havok's convex shell, as its eight corners.
	public static HavokHullShape Box( Vector3 center, Quaternion rotation, Vector3 halfExtents, float shell, float friction, float restitution, string material )
	{
		var half = halfExtents + new Vector3( MathF.Max( shell, 0f ) );
		var corners = new Vector3[8];
		for ( var i = 0; i < 8; i++ )
			corners[i] = center + Vector3.Transform( new Vector3( (i & 1) != 0 ? half.X : -half.X, (i & 2) != 0 ? half.Y : -half.Y, (i & 4) != 0 ? half.Z : -half.Z ), rotation );
		return new HavokHullShape( HavokHullShapeKind.Hull, center, 0f, default, default, corners, friction, restitution, material );
	}

	// A convex hull with Havok's shell approximated by pushing each point out from the centroid.
	public static HavokHullShape ConvexHull( IReadOnlyList<Vector3> points, float shell, float friction, float restitution, string material )
	{
		var centroid = Vector3.Zero;
		foreach ( var point in points ) centroid += point;
		centroid /= Math.Max( points.Count, 1 );
		var grown = new Vector3[points.Count];
		for ( var i = 0; i < grown.Length; i++ )
		{
			var outward = points[i] - centroid;
			grown[i] = shell > 0f && outward.LengthSquared() > 1e-12f ? points[i] + Vector3.Normalize( outward ) * shell : points[i];
		}
		return new HavokHullShape( HavokHullShapeKind.Hull, centroid, 0f, default, default, grown, friction, restitution, material );
	}

	// The shape moved from a body's space into the model by the body's bind pose.
	public HavokHullShape Placed( Vector3 position, Quaternion rotation )
	{
		Vector3 Move( Vector3 p ) => position + Vector3.Transform( p, rotation );
		var points = new Vector3[Points.Count];
		for ( var i = 0; i < points.Length; i++ ) points[i] = Move( Points[i] );
		return this with { Center = Move( Center ), Bottom = Move( Bottom ), Top = Move( Top ), Points = points };
	}
}

// Which Havok vehicle controller runs this vehicle (shared across Halo 2 and Halo 3).
public enum HavokVehicleKind
{
	HumanJeep,
	HumanTank,
	AlienScout,
	AlienFighter,
	Turret,
	Chopper,
	Vtol,
	HumanPlane,
	// Reach's space fighter (Sabre, Seraph).
	SpaceFighter,
}

public enum AlienScoutSpecificKind
{
	None = 0,
	Ghost = 1,
	Spectre = 2,
	Wraith = 3,
	HoverCraft = 4,
}

public enum HavokFrictionPointKind
{
	Point = 0,
	Forward = 1,
}

[Flags]
public enum HavokFrictionPointFlags
{
	None = 0,
	GetsDamageFromRegion = 1 << 0,
	Powered = 1 << 1,
	FrontTurning = 1 << 2,
	RearTurning = 1 << 3,
	AttachedToEBrake = 1 << 4,
	CanBeDestroyed = 1 << 5,
}

[Flags]
public enum HavokSeatFlags : uint
{
	None = 0,
	Invisible = 1u << 0,
	Locked = 1u << 1,
	Driver = 1u << 2,
	Gunner = 1u << 3,
	ThirdPersonCamera = 1u << 4,
	AllowsWeapons = 1u << 5,
	ThirdPersonOnEnter = 1u << 6,
	FirstPersonCameraSlavedToGun = 1u << 7,
	NotValidWithoutDriver = 1u << 9,
	BoardingSeat = 1u << 11,
	BoardingEntersSeat = 1u << 13,
	ControlsOpenAndClose = 1u << 15,
	InvalidForPlayer = 1u << 16,
	InvalidForNonPlayer = 1u << 17,
	GunnerPlayerOnly = 1u << 18,
	AllowsExitAndDetach = 1u << 22,
}

[Flags]
public enum HavokUnitFlags : uint
{
	None = 0,
	CircularAiming = 1u << 0,
	FiresFromCamera = 1u << 3,
	HasNoAiming = 1u << 10,
	ActsAsGunnerForParent = 1u << 25,
	ControlledByParentGunner = 1u << 26,
	ParentsPrimaryWeapon = 1u << 27,
	UnitHasBoost = 1u << 28,
}

// One torque curve inside a gear (loaded or cruising).
public readonly record struct TorqueCurveDefinition(
	float MinimumTorque,
	float MaximumTorque,
	float PeakTorqueScale,
	float PastPeakTorqueExponent,
	float TorqueAtMaxAngularVelocity,
	float TorqueAt2xMaxAngularVelocity );

// One gear of Halo 2 / Halo 3's automatic vehicle transmission (gear 0 = reverse, 1..N-1 = forward).
// Reach stores each torque curve as a function blob evaluated at the engine speed fraction clamped to 0-1; the six-float curves are then unused.
public sealed record HavokVehicleGearDefinition(
	TorqueCurveDefinition Loaded,
	TorqueCurveDefinition Cruising,
	float MinimumTimeToUpshift,
	float EngineUpshiftScale,
	float GearRatio,
	float MinimumTimeToDownshift,
	float EngineDownshiftScale,
	byte[] LoadedFunction = null,
	byte[] CruisingFunction = null );

// Shared engine block for jeeps, tanks and choppers.
public sealed record HavokVehicleEngineDefinition(
	float EngineMoment,
	float MaximumAngularVelocity,
	IReadOnlyList<HavokVehicleGearDefinition> Gears,
	string GearShiftSoundPath = null );

// A marker in model default pose (world units, Halo space: +X forward, +Y left, +Z up).
public readonly record struct HavokMarkerPose( string Name, int NodeIndex, Vector3 Position, Quaternion Rotation );

// A wheel's vehicle suspension from the animation graph: a ray from its marker sets how far its animation plays (destroyed values while its region's wheel is destroyed).
public sealed record HavokSuspensionDefinition(
	string Animation,
	string MarkerName,
	string RegionName,
	float MassPointOffset,
	float FullExtensionGroundDepth,
	float FullCompressionGroundDepth,
	float DestroyedMassPointOffset,
	float DestroyedFullExtensionGroundDepth,
	float DestroyedFullCompressionGroundDepth,
	IReadOnlyList<HavokSuspensionTrack> Tracks );

// A node a suspension animation moves: its pose relative to its parent at each frame, in world units.
public sealed record HavokSuspensionTrack( int NodeIndex, string NodeName, Vector3[] Translations, Quaternion[] Rotations );

// A graph object overlay the vehicle's functions play: the frame from FrameFunction when set, else looping at PlaybackFunction's speed (1 when empty), weighted by WeightFunction (1 when empty); Tracks hold each moved node's change from the default pose.
public sealed record HavokOverlayDefinition( string Label, string FrameFunction, string PlaybackFunction, string WeightFunction, int FrameCount, IReadOnlyList<HavokSuspensionTrack> Tracks );

// Where a Reach blend screen reads its yaw or pitch (jmad new blend screens, haloreach.dll's source switch).
public enum HavokBlendSource
{
	None = 0,
	ObjectFunction = 1,
	AimYaw = 4,
	AimPitch = 5,
	LookYaw = 6,
	LookPitch = 7,
	AccelerationYaw = 10,
	AccelerationPitch = 11,
	Steering = 12,
	VelocityYaw = 13,
	VelocityPitch = 14,
	ThrottleSide = 41,
	ThrottleForward = 42,
}

// A Reach blend screen overlay (steering, throttle, aiming): its yaw and pitch sources pick up to three frames through the animation's pose mesh, whose points are each frame's (yaw, pitch);
// WeightSource 0 weighs it 1, 1 by WeightFunction, 2 by the seat acceleration, 3 by speed, through WeightCurve when set. Tracks hold each moved node's change from the default pose.
// InterpolationRate is the share of the way to the sources' angles the screen moves each tick (0 snaps; outside 0..1 Reach reads 0).
public sealed record HavokBlendScreenDefinition( string Label, HavokBlendSource YawSource, HavokBlendSource PitchSource, string YawFunction, string PitchFunction,
	int WeightSource, string WeightFunction, Blam.Gen3.Tags.Gen3Function WeightCurve, int MeshType, (float Yaw, float Pitch)[] MeshPoints, int[] MeshIndices, int FrameCount, IReadOnlyList<HavokSuspensionTrack> Tracks,
	float InterpolationRate = 0f );

// One axis of a Reach seat acceleration tag: the filtered position's limit and output scale, how hard the raw acceleration pushes it, its velocity limit, and the spring and damping curves.
public sealed record SeatAccelerationAxis( float PositionLimit, float OutputScale, float InputScale, float VelocityLimit, byte[] SpringFunction, byte[] DampingFunction );

// Reach's seat acceleration (unit +0x2B4): a spring per local axis (null where the tag leaves it out) that turns the change in local velocity into the lean blend screens read.
public sealed record SeatAccelerationDefinition( SeatAccelerationAxis Forward, SeatAccelerationAxis Left, SeatAccelerationAxis Up );

// One anti-gravity point. Offset is read but Halo never uses it; DamageStateErrors are the oscillation per region damage state.
// Reach damps with DampFactor while the point moves toward the ground and ExtensionDampFactor while it moves away; water-only points touch only water.
public sealed record HavokAntiGravityPointDefinition(
	string MarkerName,
	Vector3 LocalPosition,
	Quaternion LocalRotation,
	float Strength,
	float Offset,
	float Height,
	float DampFactor,
	float NormalK1,
	float NormalK0,
	float Radius,
	int NodeIndex = 0,
	bool GetsDamageFromRegion = false,
	int DamageRegionIndex = -1,
	IReadOnlyList<float> DamageStateErrors = null,
	float? ExtensionDampFactor = null,
	bool OnlyActiveOnWater = false );

// One wheel or tread friction point. FractionOfTotalMass is the raw tag value, which Halo uses as a friction multiplier.
public sealed record HavokFrictionPointDefinition(
	string MarkerName,
	Vector3 LocalPosition,
	Quaternion LocalRotation,
	HavokFrictionPointFlags Flags,
	float FractionOfTotalMass,
	float Radius,
	float DamagedRadius,
	HavokFrictionPointKind FrictionType,
	float MovingFrictionVelocityDiff,
	float EBrakeMovingFriction,
	float EBrakeFriction,
	float EBrakeMovingFrictionVelocityDiff,
	string CollisionMaterial = "",
	int DestroyedState = 0,
	int DamageRegionIndex = -1 );

// Steering overdampening parameters (radians).
public readonly record struct SteeringControlDefinition( float OverdampenCuspAngle, float OverdampenExponent );

// Turning bounds and rate (radians, rad/s); the right bound is negative.
public readonly record struct TurningControlDefinition( float MaximumLeftTurn, float MaximumRightTurn, float TurnRate );

// Halo's physics_variable_speed limits: target = input times the limit of its sign, away/toward are rates from and to zero.
public readonly record struct VariableSpeedDefinition( float PositiveLimit, float NegativeLimit, float AwayRate, float TowardRate );

// Jeep (Warthog, Mongoose). GravityAdjust scales gravity along the ground while powered (Halo 2's code fixes it at 0.45).
public sealed record HumanJeepParams(
	SteeringControlDefinition Steering,
	TurningControlDefinition Turning,
	HavokVehicleEngineDefinition Engine,
	float WheelCircumference,
	float GravityAdjust,
	bool HasEBrake );

// Tank (Scorpion, Elephant). Halo 2 has one differential block, so its reverse fields repeat the forward ones.
// Reach blends the forward arc toward PerpendicularForwardArc as the aim turns away from the hull.
public sealed record HumanTankParams(
	float ForwardArc,
	float ForwardTurnScale,
	float ReverseTurnScale,
	float MaxLeftDifferential,
	float MaxRightDifferential,
	float DifferentialAcceleration,
	float DifferentialDeceleration,
	float MaxLeftReverseDifferential,
	float MaxRightReverseDifferential,
	float DifferentialReverseAcceleration,
	float DifferentialReverseDeceleration,
	HavokVehicleEngineDefinition Engine,
	float WheelCircumference,
	float GravityAdjust,
	float? PerpendicularForwardArc = null );

// Alien scout (Ghost, Wraith, Spectre, Prowler). The engine function fields only shape the cosmetic engine value.
// Reach scales the slide stick toward SlideSpeedAtTopSpeed / MaximumLeftSlide by the boost power.
public sealed record AlienScoutParams(
	SteeringControlDefinition Steering,
	float MaximumForwardSpeed,
	float MaximumReverseSpeed,
	float SpeedAcceleration,
	float SpeedDeceleration,
	float MaximumLeftSlide,
	float MaximumRightSlide,
	float SlideAcceleration,
	float SlideDeceleration,
	AlienScoutSpecificKind SpecificKind,
	float DragCoefficient,
	float ConstantDeceleration,
	float TurningScale,
	float EngineFunctionMinimum,
	float EngineFunctionMaximum,
	float EngineFunctionResponse,
	float EngineFunctionSpeedScale,
	float ContrailFunctionMinimum = 0,
	float ContrailFunctionMaximum = 0,
	float ContrailFunctionResponse = 0,
	float ContrailFunctionSpeedScale = 0,
	float? SlideSpeedAtTopSpeed = null )
{
	public ScoutThrottleFunction EngineFunction => new( EngineFunctionMinimum, EngineFunctionMaximum, EngineFunctionResponse, EngineFunctionSpeedScale );
	public ScoutThrottleFunction ContrailFunction => new( ContrailFunctionMinimum, ContrailFunctionMaximum, ContrailFunctionResponse, ContrailFunctionSpeedScale );
}

// Alien fighter (Banshee). Speeds are Halo's physics_variable_speed blocks: forward {max, reverse limit, away, toward}.
public sealed record AlienFighterParams(
	SteeringControlDefinition Steering,
	TurningControlDefinition Turning,
	float MaximumForwardSpeed,
	float MaximumReverseSpeed,
	float SpeedAcceleration,
	float SpeedDeceleration,
	float MaximumLeftSlide,
	float MaximumRightSlide,
	float SlideAcceleration,
	float SlideDeceleration,
	float FlyingTorqueScale,
	float FixedGunYaw,
	float FixedGunPitch,
	float MaximumTrickFrequency,
	float LoopTrickDuration,
	float RollTrickDuration,
	float ZeroGravitySpeed,
	float FullGravitySpeed,
	float StrafeBoostScale,
	float OffStickDecelerationScale,
	float CruisingThrottle,
	float DiveSpeedScale )
{
	public VariableSpeedDefinition Forward => new( MaximumForwardSpeed, MaximumReverseSpeed, SpeedAcceleration, SpeedDeceleration );
	public VariableSpeedDefinition Slide => new( MaximumLeftSlide, MaximumRightSlide, SlideAcceleration, SlideDeceleration );
}

// Brute Chopper (Halo 3): front-wheel steering, an anti-slip force at the rotation marker and lean by shrinking friction spheres.
public sealed record ChopperParams(
	SteeringControlDefinition Steering,
	TurningControlDefinition Turning,
	HavokVehicleEngineDefinition Engine,
	float WheelCircumference,
	string RotationMarker,
	float LateralForceScale,
	float LateralAcceleration,
	float MaximumLateralVelocity,
	float LateralAccelerationExponent,
	float LateralSlipVelocity,
	float LateralSlipExponent,
	float ForwardSlipVelocity,
	float ForwardSlipExponent,
	float MinimumRadiusScale,
	float SteeringResponseRate,
	float WheelAcceleration,
	float Damping );

// VTOL (Hornet). The lift/drop angles feed the player's vertical input; the lift angle rates and rotor speeds only animate.
// Yaw and pitch bounds of an aiming screen relative to the vehicle's forward, radians.
public readonly record struct VehicleAimingScreen( float MinYaw, float MaxYaw, float MinPitch, float MaxPitch );

public sealed record VtolParams(
	TurningControlDefinition Turning,
	string LeftLiftMarker,
	string RightLiftMarker,
	string ThrustMarker,
	Vector3 LeftLiftPosition,
	Vector3 RightLiftPosition,
	float LiftAngle,
	float LiftDeadAngle,
	float DropAngle,
	float DropDeadAngle,
	float AltitudeRange,
	float ActiveAltitudeRange,
	float MinimumAcceleration,
	float MaximumAcceleration,
	float TurnAcceleration,
	float TurnScale,
	float Damping,
	float LateralAcceleration,
	float ForwardAcceleration,
	float MarkerOffset,
	float Drag,
	float ConstantDrag,
	float UprightExponent,
	float UprightScale,
	float UprightAcceleration,
	float MaximumLiftAngleAcceleration,
	float MaximumBoostedLiftAngleAcceleration,
	float MinimumRotorSpeed,
	float MaximumRotorSpeed );

// One end of Reach's VTOL flight envelope: hover (slow) or cruise (fast), blended by the speed state.
public readonly record struct VtolSpeedParameters(
	float RotorDamping,
	float MaximumLeftAcceleration,
	float MaximumForwardAcceleration,
	float DragCoefficient,
	float ConstantDeceleration,
	float MagicAngularAccelerationExponent,
	float MagicAngularAccelerationScale,
	float MagicAngularAccelerationK );

// Reach's VTOL (Falcon): two lift rotors whose flight envelope blends from hover to cruise with speed, a vertical throttle, an altitude lock and a landing state. Functions are Gen3 function blobs.
public sealed record ReachVtolParams(
	TurningControlDefinition Turning,
	string LeftLiftMarker,
	string RightLiftMarker,
	string ThrustMarker,
	Vector3 LeftLiftPosition,
	Vector3 RightLiftPosition,
	byte[] TriggerToThrottleFunction,
	byte[] DescentToBoostFunction,
	float MaximumDownwardSpeed,
	float MaximumUpAcceleration,
	float MaximumDownAcceleration,
	float VerticalDecelerationTime,
	float LiftArmPivotLength,
	float MaximumTurnAcceleration,
	float TurnAccelerationGain,
	float InterpolationSpeedDomain,
	byte[] SpeedThrottleCeilingFunction,
	byte[] InterpolationAccelerationFunction,
	byte[] InterpolationFunction,
	VtolSpeedParameters Hover,
	VtolSpeedParameters Cruise,
	float LiftAnglesAcceleration,
	float RenderLiftAnglesAcceleration,
	float AltitudeLockOffsetCoefficient,
	float AltitudeLockVelocityCoefficient,
	float MinimumPropellerSpeed,
	float MaximumPropellerSpeed,
	float LandingTime,
	float TakeoffTime,
	float LandingLinearVelocity,
	float LandingAngularVelocity );

// Human plane (Pelican, Phantom). Halo 2 ships no plane; its reader maps the flat speed fields onto these.
public sealed record HumanPlaneParams(
	VariableSpeedDefinition Forward,
	VariableSpeedDefinition Left,
	VariableSpeedDefinition Vertical,
	float AngularAcceleration,
	float Drag,
	float VelocityScale,
	float BoostedTurnScale,
	float MaximumBankAngle );

// Reach's space fighter (Sabre, Seraph): the stick picks between neutral, full and reverse cruise speeds, the hull turns to the facing and banks by a spring.
public sealed record SpaceFighterParams(
	SteeringControlDefinition Steering,
	TurningControlDefinition Turning,
	float FullThrottleSpeed,
	float NeutralThrottleSpeed,
	float ReverseThrottleSpeed,
	float SpeedAcceleration,
	float SpeedDeceleration,
	float MaximumLeftSlide,
	float MaximumRightSlide,
	float SlideAcceleration,
	float SlideDeceleration,
	float FlyingTorqueScale,
	float OffStickDecelerationScale,
	float DiveSpeedScale,
	float CosmeticRollScale,
	float CosmeticRollMaximumBank,
	float CosmeticRollAccelerationLimit,
	float CosmeticRollVelocityLimit,
	float CosmeticRollSpringK,
	float CosmeticRollSpringC,
	float TurnDecelerationThreshold,
	float TurnDecelerationFraction )
{
	public VariableSpeedDefinition Slide => new( MaximumLeftSlide, MaximumRightSlide, SlideAcceleration, SlideDeceleration );
	// The driver's look model (roll button, auto-level); null leaves the look as the player's eyes.
	public SpaceFighterLookParams Look { get; init; }
}

// Boost parameters from the unit tag.
public readonly record struct HavokBoostParams(
	bool Enabled,
	float PeakPower,
	float RisePower,
	float PeakTime,
	float FallPower,
	float DeadTime );

// Reach's boost: a power fraction that rises and falls over fixed times toward the trigger, drains an energy pool, and refills it after a delay.
public sealed record HavokEnergyBoostParams(
	float PeakPower,
	float RiseTime,
	float FallTime,
	float PowerPerSecond,
	float RechargeRate,
	float RechargeDelay,
	bool PegsThrottle,
	byte[] TriggerFunction );

// Reach's animation-driven vehicle trick (Banshee rolls, Falcon slides): the vehicle graph's animation it plays and how it starts.
// Activation: 0 stick left, 1 right, 2 forward, 3 back. Velocity preservation: 0 none, 1 the start velocity in the trick's turning frame, 2 in world space. Flags bit 1 leaves the driver's aim alone.
public sealed record HavokTrickDefinition(
	string AnimationName,
	int ActivationType,
	int VelocityPreservation,
	int Flags,
	float CameraInterpolationTime,
	float ExitTime,
	float Cooldown )
{
	// The animation's root motion per 30 Hz frame (empty when the graph lacks it, and the trick can't start).
	public IReadOnlyList<AnimationFrameInfo> Movement { get; init; } = Array.Empty<AnimationFrameInfo>();
}

// One seat on a vehicle or child turret. Angles in radians.
public sealed record HavokSeatDefinition(
	int Index,
	HavokSeatFlags Flags,
	string Label,
	string MarkerName,
	string EntryMarkerName,
	string CameraMarkerName,
	IReadOnlyList<Vector3> CameraTrackPoints,
	float CameraPitchAutoLevel,
	float CameraPitchMin,
	float CameraPitchMax,
	float YawMin,
	float YawMax,
	float EntryRadius,
	float EntryConeAngle,
	float EntryFacingAngle,
	float MaximumRelativeVelocity,
	float TurnoverTime,
	string HudTagPath )
{
	// Reach seat-open animation ramp times (seconds) and exported object function names.
	public float OpenTime { get; init; }
	public float CloseTime { get; init; }
	public string OpenFunctionName { get; init; } = "";
	public string OpeningFunctionName { get; init; } = "";
	public string ClosingFunctionName { get; init; } = "";

	public bool IsDriver => (Flags & HavokSeatFlags.Driver) != 0;
	public bool IsGunner => (Flags & (HavokSeatFlags.Gunner | HavokSeatFlags.GunnerPlayerOnly)) != 0;
	public bool ThirdPersonCamera => (Flags & HavokSeatFlags.ThirdPersonCamera) != 0;
	public bool AllowsWeapons => (Flags & HavokSeatFlags.AllowsWeapons) != 0;
	public bool IsBoarding => (Flags & (HavokSeatFlags.BoardingSeat | HavokSeatFlags.BoardingEntersSeat)) != 0;
	public bool IsLocked => (Flags & HavokSeatFlags.Locked) != 0;
	public bool IsInvisible => (Flags & HavokSeatFlags.Invisible) != 0;
	public bool InvalidForPlayer => (Flags & HavokSeatFlags.InvalidForPlayer) != 0;
	public bool NotValidWithoutDriver => (Flags & HavokSeatFlags.NotValidWithoutDriver) != 0;
	public bool CanPlayerEnter => !IsBoarding && !IsLocked && !IsInvisible && !InvalidForPlayer;
}

// Reach per-seat open/close ramp and object function export (unoccupied seats start open at 1, close to 0 while occupied).
public static class HavokSeatOpen
{
	public static float Step( float current, float target, float openTime, float closeTime, float dt )
	{
		var diff = target - current;
		if ( diff == 0f ) return current;
		var duration = diff > 0f ? openTime : closeTime;
		if ( duration <= 0f ) return target;
		if ( dt <= 0f ) return current;
		return diff > 0f
			? MathF.Min( target, current + dt / duration )
			: MathF.Max( target, current - dt / duration );
	}

	public static float? Export( HavokSeatDefinition seat, float open, float target, string name )
	{
		if ( seat.OpenFunctionName.Length > 0 && string.Equals( seat.OpenFunctionName, name, StringComparison.OrdinalIgnoreCase ) )
			return open;
		if ( seat.OpeningFunctionName.Length > 0 && string.Equals( seat.OpeningFunctionName, name, StringComparison.OrdinalIgnoreCase ) )
			return target > open ? open : 0f;
		if ( seat.ClosingFunctionName.Length > 0 && string.Equals( seat.ClosingFunctionName, name, StringComparison.OrdinalIgnoreCase ) )
			return open < target ? 0f : 1f - open;
		return null;
	}
}

// Reach unit-level open/close ramp for dropship cargo and troop doors (Pelican, Phantom), triggered when a passenger enters or exits.
public static class HavokUnitOpen
{
	public const float HoldOpenSeconds = 2f;

	public static bool IsPassengerCargoSeat( HavokSeatDefinition seat ) =>
		!seat.IsDriver && !seat.IsGunner && !seat.IsBoarding && !seat.IsLocked && !seat.IsInvisible && seat.OpenFunctionName.Length == 0;

	public static (float Open, float Target, float Hold) Step( float current, float target, float hold, bool triggered, float openTime, float closeTime, float dt )
	{
		if ( triggered )
		{
			target = 1f;
			hold = HoldOpenSeconds;
		}
		current = HavokSeatOpen.Step( current, target, openTime, closeTime, dt );
		if ( target > 0f && current >= 1f )
		{
			hold -= MathF.Max( dt, 0f );
			if ( hold <= 0f )
			{
				hold = 0f;
				target = 0f;
			}
		}
		return (current, target, hold);
	}

	public static float? Export( float open, string name )
	{
		if ( string.Equals( name, "unit_open", StringComparison.OrdinalIgnoreCase ) )
			return open;
		if ( string.Equals( name, "unit_closed", StringComparison.OrdinalIgnoreCase ) )
			return 1f - open;
		return null;
	}
}

// A child vehicle attached via the parent hlmt's variant objects (Warthog turret, Scorpion cannon, Wraith mortar, Reach truck trailer).
public sealed record HavokChildTurretDefinition(
	string VehicleTagPath,
	string ParentMarker,
	string ChildMarker,
	Vector3 LocalPosition,
	Quaternion LocalRotation,
	string Variant = "",
	int DamageSectionIndex = -1 );

public enum HavokParentJointKind
{
	Hinge,
	LimitedHinge,
	Ragdoll,
	BallAndSocket,
}

// A Reach physical-child constraint (phmo node edge bit 0, NodeB -1) joining an articulated trailer to its parent vehicle.
// Position and Rotation are in child model space (world units): z is the hinge axis or the ragdoll twist/cone axis; angles are degrees.
public sealed record HavokParentJointDefinition(
	HavokParentJointKind Kind,
	Vector3 Position,
	Quaternion Rotation,
	float TwistMin,
	float TwistMax,
	float SwingLimit,
	float PlaneMin,
	float PlaneMax,
	float Friction );

// One sound or effect attachment declared on the object tag (engine loops, boost effects, contrails).
public sealed record HavokVehicleAttachmentDefinition(
	string TagPath,
	string Kind,
	string MarkerName,
	string PrimaryScale,
	string SecondaryScale );

// Full normalized definition of a Halo 2 or Halo 3 vehicle, engine-free so physics and tag readers test headlessly.
public sealed class HavokVehicleDefinition
{
	// The mount ident: "halo2", or a Gen3 game's ("halo3", "halo3odst", "haloreach").
	public string Game { get; init; } = "";
	public string TagPath { get; init; } = "";
	public string DisplayName { get; init; } = "";
	public string ModelPath { get; init; } = "";
	public string Variant { get; init; } = "";
	public string AnimationGraphPath { get; init; } = "";
	public HavokVehicleKind Kind { get; init; }
	public HavokUnitFlags UnitFlags { get; init; }
	public bool CausesCollisionDamage { get; init; }
	public bool NoFrictionWithDriver { get; init; }

	// The chassis rigid body from phmo, rigidly attached parts merged in (world units; mass in Halo kg).
	public float Mass { get; init; } = 1000f;
	public Vector3 CenterOfMass { get; init; }
	// Principal moments of inertia about the centre of mass, along InertiaRotation's axes in model space.
	public Vector3 InertiaDiagonal { get; init; } = new( 500f, 500f, 500f );
	public Quaternion InertiaRotation { get; init; } = Quaternion.Identity;
	public float LinearDamping { get; init; }
	public float AngularDamping { get; init; }
	// The chassis body's solid shapes, the hull Havok collides; wheels and pads are queries, not shapes.
	public IReadOnlyList<HavokHullShape> HullShapes { get; init; } = Array.Empty<HavokHullShape>();
	public float BoundingRadius { get; init; } = 2f;
	public float AccelerationScale { get; init; } = 1f;

	// Havok vehicle physics shared ground/gravity parameters (slopes as cos(angle) k0/k1 or radians converted to k).
	public float GroundFriction { get; init; }
	public float GroundDepth { get; init; }
	public float GroundDampFactor { get; init; }
	public float GroundMovingFriction { get; init; }
	// Minimum normal.z (cos of max slope 1) and maximum normal.z (cos of max slope 0).
	public float MinimumSlopeK { get; init; } = 0.5f;
	public float MaximumSlopeK { get; init; } = 0.85f;
	// Halo 3 clamps the normal force of gripping friction to this times the mass; 0 means no clamp (Halo 2).
	public float MaximumFrictionAcceleration { get; init; }
	public float AntiGravityBankLift { get; init; }
	public float SteeringBankReactionScale { get; init; }
	public float GravityScale { get; init; } = 1f;
	public float PhysicsRadius { get; init; }
	// Seconds between ground queries for a player-driven and for any other vehicle (Halo 3).
	public float MaximumUpdatePeriod { get; init; }
	public float MaximumRemoteUpdatePeriod { get; init; }
	public float MinFlipAngularVelocity { get; init; }
	public float MaxFlipAngularVelocity { get; init; }

	// Powered seat spin-up/down (seconds).
	public float DriverPowerupTime { get; init; } = 0.5f;
	public float DriverPowerdownTime { get; init; } = 0.5f;
	public float GunnerPowerupTime { get; init; } = 0.5f;
	public float GunnerPowerdownTime { get; init; } = 0.5f;
	// Reach unit-level open/close ramp times in seconds (cargo and troop doors on Pelican and Phantom).
	internal float UnitOpenTime { get; init; }
	internal float UnitCloseTime { get; init; }

	// Unit aiming limits (rad/s, rad/s^2); 0 turns the aim instantly.
	public float AimingVelocityMax { get; init; }
	public float AimingAccelerationMax { get; init; }

	// The aim animation's blend screen in radians (the Hornet's: yaw 0, pitch -5..35 degrees), which clips the unit's aiming vector; null for none.
	public VehicleAimingScreen? AimingScreen { get; init; }
	public string CameraMarkerName { get; init; } = "";
	public IReadOnlyList<Vector3> DefaultCameraTrack { get; init; } = Array.Empty<Vector3>();

	// Vehicle-type specific parameters (exactly one non-null for non-turrets).
	public HumanJeepParams Jeep { get; init; }
	public HumanTankParams Tank { get; init; }
	public AlienScoutParams Scout { get; init; }
	public AlienFighterParams Fighter { get; init; }
	public ChopperParams Chopper { get; init; }
	public VtolParams Vtol { get; init; }
	public HumanPlaneParams Plane { get; init; }
	public HavokBoostParams Boost { get; init; }
	// Reach's energy pool boost, which replaces Halo 3's boost timer; null for Halo 2 and Halo 3.
	public HavokEnergyBoostParams EnergyBoost { get; init; }
	// Whether Reach's rules apply (its function exports, graph overlays and blend screens).
	public bool IsReach { get; init; }
	// Reach's VTOL (Falcon), which replaces Halo 3's Vtol parameters.
	public ReachVtolParams ReachVtol { get; init; }
	public SpaceFighterParams SpaceFighter { get; init; }
	// Reach's seat acceleration springs (the lean screens' input) and the EMP disabled time in seconds; null and 0 elsewhere.
	public SeatAccelerationDefinition SeatAcceleration { get; init; }
	public float EmpDisabledTime { get; init; }
	public IReadOnlyList<HavokTrickDefinition> Tricks { get; init; } = Array.Empty<HavokTrickDefinition>();

	// Physics contact points, seats, weapons, child turrets, markers, attachments.
	public IReadOnlyList<HavokAntiGravityPointDefinition> AntiGravityPoints { get; init; } = Array.Empty<HavokAntiGravityPointDefinition>();
	public IReadOnlyList<HavokFrictionPointDefinition> FrictionPoints { get; init; } = Array.Empty<HavokFrictionPointDefinition>();
	public IReadOnlyList<HavokSeatDefinition> Seats { get; init; } = Array.Empty<HavokSeatDefinition>();
	public IReadOnlyList<string> WeaponPaths { get; init; } = Array.Empty<string>();
	public IReadOnlyList<HavokChildTurretDefinition> ChildTurrets { get; init; } = Array.Empty<HavokChildTurretDefinition>();
	public HavokParentJointDefinition ParentJoint { get; init; }
	public IReadOnlyList<HavokMarkerPose> Markers { get; init; } = Array.Empty<HavokMarkerPose>();
	public IReadOnlyList<HavokVehicleAttachmentDefinition> Attachments { get; init; } = Array.Empty<HavokVehicleAttachmentDefinition>();
	public IReadOnlyList<HavokSuspensionDefinition> Suspensions { get; init; } = Array.Empty<HavokSuspensionDefinition>();
	public IReadOnlyList<HavokOverlayDefinition> Overlays { get; init; } = Array.Empty<HavokOverlayDefinition>();
	public IReadOnlyList<HavokBlendScreenDefinition> BlendScreens { get; init; } = Array.Empty<HavokBlendScreenDefinition>();
	public string SuspensionSoundPath { get; init; } = "";
	public string CrashSoundPath { get; init; } = "";
	public string SpecialEffectPath { get; init; } = "";

	// Collision damage: the vehicle's own definition, the one it uses while boosting, a multiplayer biped's, and the collision damage effect's upper bound.
	public CollisionDamageDefinition CollisionDamage { get; init; }
	public CollisionDamageDefinition? BoostCollisionDamage { get; init; }
	public CollisionDamageDefinition PlayerCollisionDamage { get; init; }
	// What an object without its own definition deals, the globals' default.
	public CollisionDamageDefinition DefaultCollisionDamage { get; init; }
	// Reach's curve-driven cddf definitions (null for Halo 2, Halo 3 and ODST).
	public ReachCollisionDamageDefinition ReachCollisionDamage { get; init; }
	public ReachCollisionDamageDefinition ReachBoostCollisionDamage { get; init; }
	public ReachCollisionDamageDefinition ReachPlayerCollisionDamage { get; init; }
	public ReachCollisionDamageDefinition ReachDefaultCollisionDamage { get; init; }
	public float CollisionDamageUpperBound { get; init; } = 100f;
	// Impacts play this material effects tag's kinds 10 + sweetener size, 13 (grinding) and 14 (rolling).
	public string MaterialEffectsPath { get; init; } = "";
	public int SweetenerSize { get; init; }
	// The model's damage info: vitality, sections, responses and region states.
	public DestructiblePropDefinition DamageInfo { get; init; }
	// The render model's region names by index, which anti-gravity and friction points name their damage regions by.
	public IReadOnlyList<string> RegionNames { get; init; } = Array.Empty<string>();

	public bool HasBoost => Boost.Enabled || (UnitFlags & HavokUnitFlags.UnitHasBoost) != 0;
	public bool ControlledByParentGunner => (UnitFlags & HavokUnitFlags.ControlledByParentGunner) != 0;
	public bool ActsAsGunnerForParent => (UnitFlags & HavokUnitFlags.ActsAsGunnerForParent) != 0;

	public HavokMarkerPose? FindMarker( string name, int instance = 0 )
	{
		if ( string.IsNullOrEmpty( name ) ) return null;
		var seen = 0;
		for ( var i = 0; i < Markers.Count; i++ )
		{
			if ( string.Equals( Markers[i].Name, name, StringComparison.OrdinalIgnoreCase ) )
			{
				if ( seen == instance ) return Markers[i];
				seen++;
			}
		}
		return null;
	}

	public int CountMarkers( string name )
	{
		if ( string.IsNullOrEmpty( name ) ) return 0;
		var count = 0;
		for ( var i = 0; i < Markers.Count; i++ )
			if ( string.Equals( Markers[i].Name, name, StringComparison.OrdinalIgnoreCase ) )
				count++;
		return count;
	}
}
