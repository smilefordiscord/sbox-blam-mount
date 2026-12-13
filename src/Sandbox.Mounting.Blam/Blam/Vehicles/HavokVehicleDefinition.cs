using System;
using System.Collections.Generic;

namespace Blam.Vehicles;

// Inside the namespace so these win over s&box's global vector types when this compiles into the mount.
using Quaternion = System.Numerics.Quaternion;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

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
public sealed record HavokVehicleGearDefinition(
	TorqueCurveDefinition Loaded,
	TorqueCurveDefinition Cruising,
	float MinimumTimeToUpshift,
	float EngineUpshiftScale,
	float GearRatio,
	float MinimumTimeToDownshift,
	float EngineDownshiftScale );

// Shared engine block for jeeps, tanks and choppers.
public sealed record HavokVehicleEngineDefinition(
	float EngineMoment,
	float MaximumAngularVelocity,
	IReadOnlyList<HavokVehicleGearDefinition> Gears,
	string GearShiftSoundPath = null );

// A marker in model default pose (world units, Halo space: +X forward, +Y left, +Z up).
public readonly record struct HavokMarkerPose( string Name, int NodeIndex, Vector3 Position, Quaternion Rotation );

// One anti-gravity suspension point (Ghost, Wraith, Spectre, Prowler, Chopper).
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
	float Radius );

// One wheel/tread friction point (Warthog, Mongoose, Scorpion, Chopper, Elephant).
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
	float EBrakeMovingFrictionVelocityDiff );

// Steering overdampening parameters shared by jeeps, scouts, fighters and choppers (angles in radians).
public readonly record struct SteeringControlDefinition( float OverdampenCuspAngle, float OverdampenExponent );

// Turning bounds and rate (radians, rad/s).
public readonly record struct TurningControlDefinition( float MaximumLeftTurn, float MaximumRightTurn, float TurnRate );

// Jeep (Warthog, Mongoose).
public sealed record HumanJeepParams(
	SteeringControlDefinition Steering,
	TurningControlDefinition Turning,
	HavokVehicleEngineDefinition Engine,
	float WheelCircumference,
	float GravityAdjust,
	bool HasEBrake );

// Tank (Scorpion, Elephant/Behemoth). Angles in radians.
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
	float GravityAdjust );

// Alien scout (Ghost, Wraith, Spectre, Prowler/Mauler).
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
	float TorqueScale,
	float EngineSpeedMin,
	float EngineSpeedMax,
	float EngineSpeedAcceleration,
	float MaxVehicleSpeed );

// Alien fighter (Banshee). Angles in radians.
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
	float DiveSpeedScale );

// Brute Chopper (Halo 3). Angles in radians.
public sealed record ChopperParams(
	SteeringControlDefinition Steering,
	TurningControlDefinition Turning,
	HavokVehicleEngineDefinition Engine,
	float WheelCircumference,
	string RotationMarker,
	float MagicTurningScale,
	float MagicTurningAcceleration,
	float MagicTurningMaxVelocity,
	float MagicTurningExponent,
	float BankToSlideRatio,
	float BankSlideExponent,
	float BankToTurnRatio,
	float BankTurnExponent,
	float BankFraction,
	float BankRate,
	float WheelAcceleration,
	float GyroscopicDamping );

// VTOL (Hornet, Halo 3). Angles in radians.
public sealed record VtolParams(
	TurningControlDefinition Turning,
	string LeftLiftMarker,
	string RightLiftMarker,
	string ThrustMarker,
	Vector3 LeftLiftPosition,
	Vector3 RightLiftPosition,
	float FullLiftAngleUp,
	float LiftDeadAngleUp,
	float FullLiftAngleDown,
	float LiftDeadAngleDown,
	float RiseTargetLagIdle,
	float RiseTargetLagActive,
	float MinUpAcceleration,
	float MaxUpAcceleration,
	float MaxTurnAcceleration,
	float TurnAccelerationGain,
	float RotorDamping,
	float MaxLeftAcceleration,
	float MaxForwardAcceleration,
	float LiftArmPivotLength,
	float DragCoefficient,
	float ConstantDeceleration,
	float UprightExponent,
	float UprightScale,
	float UprightAcceleration,
	float LiftAnglesAcceleration,
	float RenderLiftAnglesAcceleration,
	float PropellerSpeedMin,
	float PropellerSpeedMax );

// Human plane fallback parameters (Falcon / Gravity Throne in Halo 2 if spawned).
public sealed record HumanPlaneParams(
	float MaximumForwardSpeed,
	float MaximumReverseSpeed,
	float SpeedAcceleration,
	float SpeedDeceleration,
	float MaximumLeftSlide,
	float MaximumRightSlide,
	float SlideAcceleration,
	float SlideDeceleration,
	float MaximumUpRise,
	float MaximumDownRise,
	float RiseAcceleration,
	float RiseDeceleration,
	float FlyingTorqueScale,
	float AirFrictionDeceleration,
	float ThrustScale,
	float MaximumRoll );

// Boost parameters from the unit tag.
public readonly record struct HavokBoostParams(
	bool Enabled,
	float PeakPower,
	float RisePower,
	float PeakTime,
	float FallPower,
	float DeadTime );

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
	float TurnoverTime,
	string HudTagPath )
{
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

// A child vehicle attached via the parent hlmt's variant objects (Warthog turret, Scorpion cannon, Wraith mortar...).
public sealed record HavokChildTurretDefinition(
	string VehicleTagPath,
	string ParentMarker,
	string ChildMarker,
	Vector3 LocalPosition,
	Quaternion LocalRotation );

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
	// "halo2" or "halo3".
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

	// Rigid body properties from phmo (world units; mass in Halo kg).
	public float Mass { get; init; } = 1000f;
	public Vector3 CenterOfMass { get; init; }
	// Principal inertia tensor diagonal in body space (or 3x3 rows if off-diagonal matters).
	public Vector3 InertiaDiagonal { get; init; } = new( 500f, 500f, 500f );
	public Quaternion InertiaRotation { get; init; } = Quaternion.Identity;
	public float LinearDamping { get; init; }
	public float AngularDamping { get; init; }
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
	public float MaximumNormalForceContribution { get; init; } = 3f;
	public float AntiGravityBankLift { get; init; }
	public float SteeringBankReactionScale { get; init; }
	public float GravityScale { get; init; } = 1f;
	public float PhysicsRadius { get; init; }
	public float MinFlipAngularVelocity { get; init; }
	public float MaxFlipAngularVelocity { get; init; }

	// Powered seat spin-up/down (seconds).
	public float DriverPowerupTime { get; init; } = 0.5f;
	public float DriverPowerdownTime { get; init; } = 0.5f;
	public float GunnerPowerupTime { get; init; } = 0.5f;
	public float GunnerPowerdownTime { get; init; } = 0.5f;

	// Unit aiming limits (rad/s, rad/s^2) and camera defaults.
	public float AimingVelocityMax { get; init; } = 3.5f;
	public float AimingAccelerationMax { get; init; } = 20f;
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

	// Physics contact points, seats, weapons, child turrets, markers, attachments.
	public IReadOnlyList<HavokAntiGravityPointDefinition> AntiGravityPoints { get; init; } = Array.Empty<HavokAntiGravityPointDefinition>();
	public IReadOnlyList<HavokFrictionPointDefinition> FrictionPoints { get; init; } = Array.Empty<HavokFrictionPointDefinition>();
	public IReadOnlyList<HavokSeatDefinition> Seats { get; init; } = Array.Empty<HavokSeatDefinition>();
	public IReadOnlyList<string> WeaponPaths { get; init; } = Array.Empty<string>();
	public IReadOnlyList<HavokChildTurretDefinition> ChildTurrets { get; init; } = Array.Empty<HavokChildTurretDefinition>();
	public IReadOnlyList<HavokMarkerPose> Markers { get; init; } = Array.Empty<HavokMarkerPose>();
	public IReadOnlyList<HavokVehicleAttachmentDefinition> Attachments { get; init; } = Array.Empty<HavokVehicleAttachmentDefinition>();
	public string SuspensionSoundPath { get; init; } = "";
	public string CrashSoundPath { get; init; } = "";
	public string SpecialEffectPath { get; init; } = "";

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
