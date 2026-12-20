using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Blam.Gen3.Tags;
using AnimationFrameInfo = Blam.Halo1.Tags.AnimationFrameInfo;
using Blam.Vehicles;

namespace Blam.Gen3;

using Matrix4x4 = System.Numerics.Matrix4x4;
using Quaternion = System.Numerics.Quaternion;
using Vector3 = System.Numerics.Vector3;

// Which unit and vehicle layout a game's vehi tags use.
public enum Gen3Vehicles { Halo3, Reach }

// Reach's vehi: the unit block moved and grew, physics types sit in fifteen blocks from +0x4D0, gears store torque as functions and boost is an energy pool.
public static partial class VehicleReader
{
	static UnitFields ReadReachUnit( TagEntry vehicleTag, IReadOnlyList<HavokMarkerPose> markers, TagEntry graphTag )
	{
		var data = vehicleTag.Data;
		var unitFlags = MapReachUnitFlags( data.U32( 0x168 ) );
		var vehFlags = data.U32( 0x4CC );

		var cameraMarkerName = data.StringId( 0x19C ) ?? "";
		var defaultCameraTrack = ReadCameraTrack( data.Block( 0x1AC, 0x20 ) );
		var defaultHudPath = ReadFirstRefPath( data.Block( 0x400, 0x10 ) );
		var (driverUp, driverDown, gunnerUp, gunnerDown) = ReadPoweredSeats( data.Block( 0x420, 0x8 ) );

		var frictionPoints = ReadReachFrictionPoints( data, markers );
		var hasEBrake = frictionPoints.Any( p => (p.Flags & HavokFrictionPointFlags.AttachedToEBrake) != 0 );
		var (kind, jeep, tank, scout, fighter, vtol, plane, spaceFighter) = ReadReachPhysicsType( data, markers, hasEBrake );
		var (minSlopeK, maxSlopeK) = ReadSlopeBounds( data.F32( 0x598 ), data.F32( 0x59C ) );
		var energy = ReadEnergyBoost( data );

		var (legacyCollision, reachCollision) = ReadReachCollisionDamage( vehicleTag, data );
		return new UnitFields
		{
			Kind = kind,
			UnitFlags = unitFlags,
			CausesCollisionDamage = (vehFlags & (1u << 9)) == 0,
			NoFrictionWithDriver = (vehFlags & (1u << 0)) != 0,
			AccelerationScale = data.F32( 0x1C ),
			GroundFriction = data.F32( 0x588 ),
			GroundDepth = data.F32( 0x58C ),
			GroundDampFactor = data.F32( 0x590 ),
			GroundMovingFriction = data.F32( 0x594 ),
			MinimumSlopeK = minSlopeK,
			MaximumSlopeK = maxSlopeK,
			MaximumFrictionAcceleration = data.F32( 0x5A0 ),
			MaximumUpdatePeriod = UpdatePeriod( data.U16( 0x5B0 ) ),
			MaximumRemoteUpdatePeriod = UpdatePeriod( data.U16( 0x5B2 ) ),
			AntiGravityBankLift = data.F32( 0x5A4 ),
			SteeringBankReactionScale = data.F32( 0x5A8 ),
			GravityScale = data.F32( 0x5AC ),
			MinFlipAngularVelocity = data.F32( 0x5E8 ),
			MaxFlipAngularVelocity = data.F32( 0x5EC ),
			DriverPowerupTime = driverUp,
			DriverPowerdownTime = driverDown,
			GunnerPowerupTime = gunnerUp,
			GunnerPowerdownTime = gunnerDown,
			UnitOpenTime = data.F32( 0x450 ),
			UnitCloseTime = data.F32( 0x454 ),
			AimingVelocityMax = data.F32( 0x328 ),
			AimingAccelerationMax = data.F32( 0x32C ),
			CameraMarkerName = cameraMarkerName,
			DefaultCameraTrack = defaultCameraTrack,
			Jeep = jeep,
			Tank = tank,
			Scout = scout,
			Fighter = fighter,
			ReachVtol = vtol,
			Plane = plane,
			SpaceFighter = spaceFighter,
			SeatAcceleration = ReadSeatAcceleration( data.Reference( 0x2B4 ) ),
			EmpDisabledTime = data.F32( 0x458 ),
			// Every type's control boosts only with the unit's has-boost flag (the Pelican carries a peak power but no flag).
			Boost = new HavokBoostParams( Enabled: (unitFlags & HavokUnitFlags.UnitHasBoost) != 0, PeakPower: energy.PeakPower, RisePower: 0f, PeakTime: 0f, FallPower: 0f, DeadTime: 0f ),
			EnergyBoost = energy,
			Tricks = ReadTricks( data, graphTag ),
			AntiGravityPoints = ReadReachAntiGravityPoints( data, markers ),
			FrictionPoints = frictionPoints,
			Seats = ReadReachSeats( data, cameraMarkerName, defaultCameraTrack, defaultHudPath ),
			WeaponPaths = ReadWeapons( data.Block( 0x42C, 0x14 ) ),
			SuspensionSoundPath = TagPath( data.Reference( 0x608 ) ),
			SpecialEffectPath = TagPath( data.Reference( 0x618 ) ),
			MaterialEffectsPath = TagPath( data.Reference( 0xC0 ) ),
			SweetenerSize = data.U8( 0x2A ),
			Collision = legacyCollision,
			ReachCollision = reachCollision,
		};
	}

	// Reach stores the physics update period as game ticks, 0 meaning every other tick.
	static float UpdatePeriod( ushort ticks ) => (ticks == 0 ? 2 : ticks) / (float)HavokVehicleRules.Reach.TicksPerSecond;

	// Reach unit flags (+0x168) on the shared HavokUnitFlags bits; Reach dropped one flag below "acts as gunner for parent".
	static HavokUnitFlags MapReachUnitFlags( uint raw )
	{
		var flags = HavokUnitFlags.None;
		if ( (raw & (1u << 0)) != 0 ) flags |= HavokUnitFlags.CircularAiming;
		if ( (raw & (1u << 3)) != 0 ) flags |= HavokUnitFlags.FiresFromCamera;
		if ( (raw & (1u << 10)) != 0 ) flags |= HavokUnitFlags.HasNoAiming;
		if ( (raw & (1u << 24)) != 0 ) flags |= HavokUnitFlags.ActsAsGunnerForParent;
		if ( (raw & (1u << 25)) != 0 ) flags |= HavokUnitFlags.ControlledByParentGunner;
		if ( (raw & (1u << 26)) != 0 ) flags |= HavokUnitFlags.ParentsPrimaryWeapon;
		if ( (raw & (1u << 27)) != 0 ) flags |= HavokUnitFlags.UnitHasBoost;
		return flags;
	}

	// Reach seat flags on Halo 3's bits: the first eight match, the rest moved down.
	static HavokSeatFlags MapReachSeatFlags( uint raw )
	{
		var flags = (HavokSeatFlags)(raw & 0xFF);
		if ( (raw & (1u << 8)) != 0 ) flags |= HavokSeatFlags.NotValidWithoutDriver;
		if ( (raw & (1u << 10)) != 0 ) flags |= HavokSeatFlags.BoardingSeat;
		if ( (raw & (1u << 12)) != 0 ) flags |= HavokSeatFlags.BoardingEntersSeat;
		if ( (raw & (1u << 14)) != 0 ) flags |= HavokSeatFlags.InvalidForPlayer;
		if ( (raw & (1u << 15)) != 0 ) flags |= HavokSeatFlags.InvalidForNonPlayer;
		if ( (raw & (1u << 17)) != 0 ) flags |= HavokSeatFlags.GunnerPlayerOnly;
		if ( (raw & (1u << 21)) != 0 ) flags |= HavokSeatFlags.AllowsExitAndDetach;
		return flags;
	}

	// Each seat's HUD is its own (seat +0xE8, the Warthog driver's v_driver), else the unit's (+0x400).
	static List<HavokSeatDefinition> ReadReachSeats( TagView data, string unitCameraMarker, IReadOnlyList<Vector3> defaultTrack, string defaultHud )
	{
		var block = data.Block( 0x444, 0x12C );
		var seats = new List<HavokSeatDefinition>( block.Count );
		for ( var i = 0; i < block.Count; i++ )
		{
			var s = block[i];
			var camMarker = s.StringId( 0x74 ) is { Length: > 0 } marker ? marker : unitCameraMarker;
			var track = ReadCameraTrack( s.Block( 0x84, 0x20 ) );
			var hud = ReadFirstRefPath( s.Block( 0xE8, 0x10 ) );
			seats.Add( new HavokSeatDefinition(
				Index: i,
				Flags: MapReachSeatFlags( s.U32( 0x0 ) ),
				Label: s.StringId( 0x4 ) ?? "",
				MarkerName: s.StringId( 0x8 ) ?? "",
				EntryMarkerName: s.StringId( 0xC ) ?? "",
				CameraMarkerName: camMarker,
				CameraTrackPoints: track.Count > 0 ? track : defaultTrack,
				CameraPitchAutoLevel: s.F32( 0x78 ),
				CameraPitchMin: s.F32( 0x7C ),
				CameraPitchMax: s.F32( 0x80 ),
				YawMin: s.F32( 0xF8 ),
				YawMax: s.F32( 0xFC ),
				EntryRadius: s.F32( 0x100 ),
				EntryConeAngle: s.F32( 0x104 ),
				EntryFacingAngle: s.F32( 0x108 ),
				MaximumRelativeVelocity: s.F32( 0x10C ),
				TurnoverTime: s.F32( 0x24 ),
				HudTagPath: string.IsNullOrEmpty( hud ) ? defaultHud : hud )
			{
				OpenTime = s.F32( 0x110 ),
				CloseTime = s.F32( 0x114 ),
				OpenFunctionName = s.StringId( 0x118 ) ?? "",
				OpeningFunctionName = s.StringId( 0x11C ) ?? "",
				ClosingFunctionName = s.StringId( 0x120 ) ?? "",
			} );
		}
		return seats;
	}

	static HavokEnergyBoostParams ReadEnergyBoost( TagView data ) => new(
		PeakPower: data.F32( 0x480 ),
		RiseTime: data.F32( 0x484 ),
		FallTime: data.F32( 0x488 ),
		PowerPerSecond: data.F32( 0x48C ),
		RechargeRate: data.F32( 0x490 ),
		RechargeDelay: data.F32( 0x494 ),
		PegsThrottle: (data.U32( 0x47C ) & 1) != 0,
		TriggerFunction: data.Data( 0x498 ).ToArray() );

	static List<HavokTrickDefinition> ReadTricks( TagView data, TagEntry graphTag )
	{
		var graph = AnimationGraphTag.IsGraph( graphTag ) ? new AnimationGraphTag( graphTag ) : null;
		return data.Block( 0x5D8, 0x20 ).Select( t =>
		{
			var name = t.StringId( 0x0 ) ?? "";
			return new HavokTrickDefinition(
				AnimationName: name,
				ActivationType: t.U8( 0x4 ),
				VelocityPreservation: t.U8( 0x5 ),
				Flags: t.U8( 0x6 ),
				CameraInterpolationTime: t.F32( 0x8 ),
				ExitTime: t.F32( 0xC ),
				Cooldown: t.F32( 0x1C ) ) { Movement = TrickMovement( graph, name ) };
		} ).ToList();
	}

	// The root motion of the graph's animation a trick names (Reach looks it up by label, as "vehicle:roll_left" is labelled "roll_left").
	static AnimationFrameInfo[] TrickMovement( AnimationGraphTag graph, string name )
	{
		var label = graph?.Labels.FirstOrDefault( l => !l.Overlay && !l.Animation.IsNone && string.Equals( l.Label, name, StringComparison.OrdinalIgnoreCase ) );
		if ( label is null ) return [];
		var owner = graph.GraphOf( label.Animation );
		if ( owner is null || label.Animation.Animation >= owner.Animations.Count ) return [];
		try
		{
			return owner.Animations[label.Animation.Animation].Decode().Movement;
		}
		catch ( InvalidDataException )
		{
			// m05's Banshee tricks sit in a resource group the map doesn't carry.
			return [];
		}
	}

	// Reach damps compression (+0x14) and extension (+0x18) separately; flag bit 1 keeps a point on water only.
	// Every point acts on the vehicle body (node 0): the Ghost hangs its back point on the seat bone, which animation moves over the pedestal body.
	static List<HavokAntiGravityPointDefinition> ReadReachAntiGravityPoints( TagView data, IReadOnlyList<HavokMarkerPose> markers )
	{
		var block = data.Block( 0x5BC, 0x48 );
		var result = new List<HavokAntiGravityPointDefinition>( block.Count );
		foreach ( var p in block )
		{
			var marker = FindMarker( markers, p.StringId( 0x0 ) ?? "" );
			var flags = p.U32( 0x4 );
			result.Add( new HavokAntiGravityPointDefinition(
				MarkerName: marker.Name,
				LocalPosition: marker.Position,
				LocalRotation: marker.Rotation,
				Strength: p.F32( 0xC ),
				Offset: 0f,
				Height: p.F32( 0x10 ),
				DampFactor: p.F32( 0x14 ),
				NormalK1: p.F32( 0x1C ),
				NormalK0: p.F32( 0x20 ),
				Radius: p.F32( 0x24 ),
				NodeIndex: marker.NodeIndex < 0 ? -1 : 0,
				GetsDamageFromRegion: (flags & 1) != 0,
				DamageRegionIndex: p.I16( 0x2E ),
				DamageStateErrors: [p.F32( 0x34 ), p.F32( 0x38 ), p.F32( 0x3C ), p.F32( 0x40 ), p.F32( 0x44 )],
				ExtensionDampFactor: p.F32( 0x18 ),
				OnlyActiveOnWater: (flags & 2) != 0 ) );
		}
		return result;
	}

	// Reach dropped the friction type and moved "attached to e-brake" and "can be destroyed" up one bit.
	static List<HavokFrictionPointDefinition> ReadReachFrictionPoints( TagView data, IReadOnlyList<HavokMarkerPose> markers )
	{
		var block = data.Block( 0x5C8, 0x34 );
		var result = new List<HavokFrictionPointDefinition>( block.Count );
		foreach ( var p in block )
		{
			var marker = FindMarker( markers, p.StringId( 0x0 ) ?? "" );
			var raw = p.U32( 0x4 );
			var flags = (HavokFrictionPointFlags)(raw & 0xF);
			if ( (raw & (1u << 5)) != 0 ) flags |= HavokFrictionPointFlags.AttachedToEBrake;
			if ( (raw & (1u << 6)) != 0 ) flags |= HavokFrictionPointFlags.CanBeDestroyed;
			result.Add( new HavokFrictionPointDefinition(
				MarkerName: marker.Name,
				LocalPosition: marker.Position,
				LocalRotation: marker.Rotation,
				Flags: flags,
				FractionOfTotalMass: p.F32( 0x8 ),
				Radius: p.F32( 0xC ),
				DamagedRadius: p.F32( 0x10 ),
				FrictionType: HavokFrictionPointKind.Point,
				MovingFrictionVelocityDiff: p.F32( 0x14 ),
				EBrakeMovingFriction: p.F32( 0x18 ),
				EBrakeFriction: p.F32( 0x1C ),
				EBrakeMovingFrictionVelocityDiff: p.F32( 0x20 ),
				CollisionMaterial: p.StringId( 0x24 ) ?? "",
				DestroyedState: p.I16( 0x2A ),
				DamageRegionIndex: p.I32( 0x30 ) ) );
		}
		return result;
	}

	static (HavokVehicleKind Kind, HumanJeepParams Jeep, HumanTankParams Tank, AlienScoutParams Scout, AlienFighterParams Fighter, ReachVtolParams Vtol, HumanPlaneParams Plane, SpaceFighterParams SpaceFighter) ReadReachPhysicsType(
		TagView data, IReadOnlyList<HavokMarkerPose> markers, bool hasEBrake )
	{
		if ( data.Block( 0x4DC, 0x58 ) is { Count: > 0 } jeepBlock )
		{
			var b = jeepBlock[0];
			var jeep = new HumanJeepParams(
				Steering: new SteeringControlDefinition( b.F32( 0x0 ), b.F32( 0x4 ) ),
				Turning: new TurningControlDefinition( b.F32( 0x8 ), b.F32( 0xC ), b.F32( 0x10 ) ),
				Engine: ReadReachEngine( b, 0x14 ),
				WheelCircumference: b.F32( 0x50 ),
				GravityAdjust: b.F32( 0x54 ),
				HasEBrake: hasEBrake );
			return (HavokVehicleKind.HumanJeep, jeep, null, null, null, null, null, null);
		}

		if ( data.Block( 0x4D0, 0x70 ) is { Count: > 0 } tankBlock )
		{
			var b = tankBlock[0];
			var tank = new HumanTankParams(
				ForwardArc: b.F32( 0x0 ),
				ForwardTurnScale: b.F32( 0x10 ),
				ReverseTurnScale: b.F32( 0x14 ),
				MaxLeftDifferential: b.F32( 0x18 ),
				MaxRightDifferential: b.F32( 0x1C ),
				DifferentialAcceleration: b.F32( 0x20 ),
				DifferentialDeceleration: b.F32( 0x24 ),
				MaxLeftReverseDifferential: b.F32( 0x28 ),
				MaxRightReverseDifferential: b.F32( 0x2C ),
				DifferentialReverseAcceleration: b.F32( 0x30 ),
				DifferentialReverseDeceleration: b.F32( 0x34 ),
				Engine: ReadReachEngine( b, 0x38 ),
				WheelCircumference: b.F32( 0x68 ),
				GravityAdjust: b.F32( 0x6C ),
				PerpendicularForwardArc: b.F32( 0x4 ) );
			return (HavokVehicleKind.HumanTank, null, tank, null, null, null, null, null);
		}

		if ( data.Block( 0x500, 0x74 ) is { Count: > 0 } scoutBlock )
		{
			var b = scoutBlock[0];
			var scout = new AlienScoutParams(
				Steering: new SteeringControlDefinition( b.F32( 0x0 ), b.F32( 0x4 ) ),
				MaximumForwardSpeed: b.F32( 0x8 ),
				MaximumReverseSpeed: b.F32( 0xC ),
				SpeedAcceleration: b.F32( 0x10 ),
				SpeedDeceleration: b.F32( 0x14 ),
				MaximumLeftSlide: b.F32( 0x18 ),
				MaximumRightSlide: b.F32( 0x1C ),
				SlideAcceleration: b.F32( 0x20 ),
				SlideDeceleration: b.F32( 0x24 ),
				SpecificKind: (AlienScoutSpecificKind)b.U8( 0x2C ),
				DragCoefficient: b.F32( 0x30 ),
				ConstantDeceleration: b.F32( 0x34 ),
				TurningScale: b.F32( 0x38 ),
				EngineFunctionMinimum: b.F32( 0x40 ),
				EngineFunctionMaximum: b.F32( 0x44 ),
				EngineFunctionResponse: b.F32( 0x48 ),
				EngineFunctionSpeedScale: b.F32( 0x4C ),
				ContrailFunctionMinimum: b.F32( 0x54 ),
				ContrailFunctionMaximum: b.F32( 0x58 ),
				ContrailFunctionResponse: b.F32( 0x5C ),
				ContrailFunctionSpeedScale: b.F32( 0x60 ),
				SlideSpeedAtTopSpeed: b.F32( 0x28 ) );
			return (HavokVehicleKind.AlienScout, null, null, scout, null, null, null, null);
		}

		// The fighter block kept Halo 3's layout.
		if ( data.Block( 0x50C, 0x64 ) is { Count: > 0 } fighterBlock )
		{
			var b = fighterBlock[0];
			var flyingTorque = b.F32( 0x34 );
			var fighter = new AlienFighterParams(
				Steering: new SteeringControlDefinition( b.F32( 0x0 ), b.F32( 0x4 ) ),
				Turning: new TurningControlDefinition( b.F32( 0x8 ), b.F32( 0xC ), b.F32( 0x10 ) ),
				MaximumForwardSpeed: b.F32( 0x14 ),
				MaximumReverseSpeed: b.F32( 0x18 ),
				SpeedAcceleration: b.F32( 0x1C ),
				SpeedDeceleration: b.F32( 0x20 ),
				MaximumLeftSlide: b.F32( 0x24 ),
				MaximumRightSlide: b.F32( 0x28 ),
				SlideAcceleration: b.F32( 0x2C ),
				SlideDeceleration: b.F32( 0x30 ),
				FlyingTorqueScale: flyingTorque > 0f ? flyingTorque : 1f,
				FixedGunYaw: b.F32( 0x38 ),
				FixedGunPitch: b.F32( 0x3C ),
				MaximumTrickFrequency: b.F32( 0x40 ),
				LoopTrickDuration: b.F32( 0x44 ),
				RollTrickDuration: b.F32( 0x48 ),
				ZeroGravitySpeed: b.F32( 0x4C ),
				FullGravitySpeed: b.F32( 0x50 ),
				StrafeBoostScale: b.F32( 0x54 ),
				OffStickDecelerationScale: b.F32( 0x58 ),
				CruisingThrottle: b.F32( 0x5C ),
				DiveSpeedScale: b.F32( 0x60 ) );
			return (HavokVehicleKind.AlienFighter, null, null, null, fighter, null, null, null);
		}

		if ( data.Block( 0x530, 0xD0 ) is { Count: > 0 } vtolBlock )
		{
			var b = vtolBlock[0];
			var left = b.StringId( 0xC ) ?? "";
			var right = b.StringId( 0x10 ) ?? "";
			var speeds = b.Block( 0x9C, 0x20 );
			VtolSpeedParameters Speed( int i ) => speeds.Count == 0 ? default : SpeedOf( speeds[Math.Min( i, speeds.Count - 1 )] );
			var vtol = new ReachVtolParams(
				Turning: new TurningControlDefinition( b.F32( 0x0 ), b.F32( 0x4 ), b.F32( 0x8 ) ),
				LeftLiftMarker: left,
				RightLiftMarker: right,
				ThrustMarker: b.StringId( 0x14 ) ?? "",
				LeftLiftPosition: ResolveMarker( markers, left ).Position,
				RightLiftPosition: ResolveMarker( markers, right ).Position,
				TriggerToThrottleFunction: b.Data( 0x18 ).ToArray(),
				DescentToBoostFunction: b.Data( 0x2C ).ToArray(),
				MaximumDownwardSpeed: b.F32( 0x40 ),
				MaximumUpAcceleration: b.F32( 0x44 ),
				MaximumDownAcceleration: b.F32( 0x48 ),
				VerticalDecelerationTime: b.F32( 0x4C ),
				LiftArmPivotLength: b.F32( 0x50 ),
				MaximumTurnAcceleration: b.F32( 0x54 ),
				TurnAccelerationGain: b.F32( 0x58 ),
				InterpolationSpeedDomain: b.F32( 0x5C ),
				SpeedThrottleCeilingFunction: b.Data( 0x60 ).ToArray(),
				InterpolationAccelerationFunction: b.Data( 0x74 ).ToArray(),
				InterpolationFunction: b.Data( 0x88 ).ToArray(),
				Hover: Speed( 0 ),
				Cruise: Speed( 1 ),
				LiftAnglesAcceleration: b.F32( 0xA8 ),
				RenderLiftAnglesAcceleration: b.F32( 0xAC ),
				AltitudeLockOffsetCoefficient: b.F32( 0xB0 ),
				AltitudeLockVelocityCoefficient: b.F32( 0xB4 ),
				MinimumPropellerSpeed: b.F32( 0xB8 ),
				MaximumPropellerSpeed: b.F32( 0xBC ),
				LandingTime: b.F32( 0xC0 ),
				TakeoffTime: b.F32( 0xC4 ),
				LandingLinearVelocity: b.F32( 0xC8 ),
				LandingAngularVelocity: b.F32( 0xCC ) );
			return (HavokVehicleKind.Vtol, null, null, null, null, vtol, null, null);
		}

		// The plane (Pelican, Phantom) kept Halo 3's layout; the second block (+0x4F4) is the unused wolverine.
		if ( data.Block( 0x4E8, 0x4C ) is { Count: > 0 } planeBlock )
		{
			var b = planeBlock[0];
			VariableSpeedDefinition Speed( int at ) => new( b.F32( at ), b.F32( at + 4 ), b.F32( at + 8 ), b.F32( at + 0xC ) );
			var plane = new HumanPlaneParams(
				Forward: Speed( 0x0 ),
				Left: Speed( 0x10 ),
				Vertical: Speed( 0x20 ),
				AngularAcceleration: b.F32( 0x30 ),
				Drag: b.F32( 0x34 ),
				VelocityScale: b.F32( 0x38 ),
				BoostedTurnScale: b.F32( 0x3C ),
				MaximumBankAngle: b.F32( 0x40 ) );
			return (HavokVehicleKind.HumanPlane, null, null, null, null, null, plane, null);
		}

		if ( data.Block( 0x56C, 0xC4 ) is { Count: > 0 } spaceBlock )
		{
			var b = spaceBlock[0];
			var spaceFighter = new SpaceFighterParams(
				Steering: new SteeringControlDefinition( b.F32( 0x0 ), b.F32( 0x4 ) ),
				Turning: new TurningControlDefinition( b.F32( 0x8 ), b.F32( 0xC ), b.F32( 0x10 ) ),
				FullThrottleSpeed: b.F32( 0x14 ),
				NeutralThrottleSpeed: b.F32( 0x18 ),
				ReverseThrottleSpeed: b.F32( 0x1C ),
				SpeedAcceleration: b.F32( 0x20 ),
				SpeedDeceleration: b.F32( 0x24 ),
				MaximumLeftSlide: b.F32( 0x28 ),
				MaximumRightSlide: b.F32( 0x2C ),
				SlideAcceleration: b.F32( 0x30 ),
				SlideDeceleration: b.F32( 0x34 ),
				FlyingTorqueScale: b.F32( 0x38 ),
				OffStickDecelerationScale: b.F32( 0x54 ),
				DiveSpeedScale: b.F32( 0x58 ),
				CosmeticRollScale: b.F32( 0x88 ),
				CosmeticRollMaximumBank: b.F32( 0x8C ),
				CosmeticRollAccelerationLimit: b.F32( 0x90 ),
				CosmeticRollVelocityLimit: b.F32( 0x94 ),
				CosmeticRollSpringK: b.F32( 0x98 ),
				CosmeticRollSpringC: b.F32( 0x9C ),
				TurnDecelerationThreshold: b.F32( 0xA0 ),
				TurnDecelerationFraction: b.F32( 0xA4 ) )
			{
				Look = new SpaceFighterLookParams(
					RollRate: b.F32( 0x5C ),
					RollAcceleration: b.F32( 0x60 ),
					RollDeceleration: b.F32( 0x64 ),
					RollBrakeFraction: b.F32( 0x68 ),
					AutoLevelDelay: b.F32( 0x6C ),
					AutoLevelMaximumPitch: b.F32( 0x70 ),
					AutoLevelVelocityLimit: b.F32( 0x74 ),
					AutoLevelAccelerationLimit: b.F32( 0x78 ),
					AutoLevelCancelRate: b.F32( 0x7C ),
					AutoLevelSpringK: b.F32( 0x80 ),
					AutoLevelSpringC: b.F32( 0x84 ) ),
			};
			return (HavokVehicleKind.SpaceFighter, null, null, null, null, null, null, spaceFighter);
		}

		return (HavokVehicleKind.Turret, null, null, null, null, null, null, null);
	}

	static VtolSpeedParameters SpeedOf( TagView s ) => new(
		s.F32( 0x0 ), s.F32( 0x4 ), s.F32( 0x8 ), s.F32( 0xC ), s.F32( 0x10 ), s.F32( 0x14 ), s.F32( 0x18 ), s.F32( 0x1C ) );

	// Moment, top speed, gears (0x48 each, torque as loaded and cruising functions) and shift sound, in that order.
	static HavokVehicleEngineDefinition ReadReachEngine( TagView block, int at )
	{
		var gears = block.Block( at + 0x8, 0x48 ).Select( g => new HavokVehicleGearDefinition(
			Loaded: default,
			Cruising: default,
			MinimumTimeToUpshift: g.F32( 0x30 ),
			EngineUpshiftScale: g.F32( 0x34 ),
			GearRatio: g.F32( 0x38 ),
			MinimumTimeToDownshift: g.F32( 0x3C ),
			EngineDownshiftScale: g.F32( 0x40 ),
			LoadedFunction: g.Data( 0x0 ).ToArray(),
			CruisingFunction: g.Data( 0x18 ).ToArray() ) ).ToList();
		var soundPath = TagPath( block.Reference( at + 0x14 ) );
		return new HavokVehicleEngineDefinition(
			EngineMoment: block.F32( at ),
			MaximumAngularVelocity: block.F32( at + 0x4 ),
			Gears: gears,
			GearShiftSoundPath: string.IsNullOrEmpty( soundPath ) ? null : soundPath );
	}

	// Reach's matg keeps the collision damage effect at +0x588 (upper bound at +0x28) and the default cddf at +0x598; the player's cddf is its biped's (+0x84).
	static ((CollisionDamageDefinition Own, CollisionDamageDefinition? Boost, CollisionDamageDefinition Player, CollisionDamageDefinition Default, float UpperBound) Legacy,
		(ReachCollisionDamageDefinition Own, ReachCollisionDamageDefinition Boost, ReachCollisionDamageDefinition Player, ReachCollisionDamageDefinition Default) Reach) ReadReachCollisionDamage( TagEntry vehicleTag, TagView data )
	{
		var cache = vehicleTag.Cache;
		var matg = cache.Globals is { Address: not 0 } globals ? globals : null;
		var defaults = matg is null ? null : ReadReachCddf( matg.Data.Reference( 0x598 ) )?.Resolve( null );
		var effect = matg?.Data.Reference( 0x588 );
		var upper = effect is { Address: not 0 } ? MathF.Max( effect.Data.F32( 0x24 ), effect.Data.F32( 0x28 ) ) : 100f;
		var biped = PlayerRepresentation.SpartanUnit( cache );
		var own = ReadReachCddf( data.Reference( 0x84 ) ) is { } rawOwn ? rawOwn.Resolve( defaults ) : defaults;
		var boost = ReadReachCddf( data.Reference( 0x46C ) )?.Resolve( defaults );
		var player = (biped is { Address: not 0 } ? ReadReachCddf( biped.Data.Reference( 0x84 ) ) : null) is { } rawPlayer ? rawPlayer.Resolve( defaults ) : defaults;
		return (
			(ToLegacy( own ), boost is null ? null : ToLegacy( boost ), ToLegacy( player ), ToLegacy( defaults ), upper),
			(own, boost, player, defaults));
	}

	// A seat acceleration tag (sadt): 0x48-byte springs at +0, picked per local axis by the i16s at +0xC/+0xE/+0x10 (-1 none).
	static SeatAccelerationDefinition ReadSeatAcceleration( TagEntry tag )
	{
		if ( tag is not { Address: not 0 } || tag.Class != SeatAccelerationClass ) return null;
		var d = tag.Data;
		var springs = d.Block( 0x0, 0x48 );
		SeatAccelerationAxis Axis( int at )
		{
			var index = d.I16( at );
			if ( index < 0 || index >= springs.Count ) return null;
			var s = springs[index];
			return new SeatAccelerationAxis( s.F32( 0x0 ), s.F32( 0x4 ), s.F32( 0x8 ), s.F32( 0x28 ), s.Data( 0x30 ).ToArray(), s.Data( 0x10 ).ToArray() );
		}
		var (forward, left, up) = (Axis( 0xC ), Axis( 0xE ), Axis( 0x10 ));
		return forward is null && left is null && up is null ? null : new SeatAccelerationDefinition( forward, left, up );
	}

	// Reach's cddf (0x50): symmetric game (+0x00..+0x27) and absolute (+0x28..+0x4F) halves, each with apply/friendly scales, min speed, mapping function and accel bounds.
	static ReachCollisionDamageDefinition ReadReachCddf( TagEntry tag )
	{
		if ( tag is not { Address: not 0 } || tag.Class != CollisionDamageClass ) return null;
		var d = tag.Data;
		return new ReachCollisionDamageDefinition(
			ApplyDamageScale: d.F32( 0x0 ),
			FriendlyApplyDamageScale: d.F32( 0x4 ),
			MinimumVelocity: d.F32( 0x8 ),
			GameDamageFunction: d.Data( 0xC ).ToArray(),
			GameAccelerationMinimum: d.F32( 0x20 ),
			GameAccelerationMaximum: d.F32( 0x24 ),
			AbsoluteApplyDamageScale: d.F32( 0x28 ),
			AbsoluteFriendlyApplyDamageScale: d.F32( 0x2C ),
			AbsoluteMinimumVelocity: d.F32( 0x30 ),
			AbsoluteDamageFunction: d.Data( 0x34 ).ToArray(),
			AbsoluteAccelerationMinimum: d.F32( 0x48 ),
			AbsoluteAccelerationMaximum: d.F32( 0x4C ) );
	}

	static CollisionDamageDefinition ToLegacy( ReachCollisionDamageDefinition r ) => r is null ? default : new(
		ApplyDamageScale: r.ApplyDamageScale,
		ApplyRecoilDamageScale: r.FriendlyApplyDamageScale,
		GameAccelerationMinimum: r.GameAccelerationMinimum,
		GameAccelerationMaximum: r.GameAccelerationMaximum,
		GameScaleMinimum: r.EvaluateGameDamage( 0f ),
		GameScaleMaximum: r.EvaluateGameDamage( 1f ),
		AbsoluteAccelerationMinimum: r.AbsoluteAccelerationMinimum,
		AbsoluteAccelerationMaximum: r.AbsoluteAccelerationMaximum,
		AbsoluteScaleMinimum: r.EvaluateAbsoluteDamage( 0f ),
		AbsoluteScaleMaximum: r.EvaluateAbsoluteDamage( 1f ) );

	// Reach physical-child trailer hitch: a phmo node-edge constraint with flag bit 0 set and NodeB -1 joins this vehicle's body to its parent's chassis.
	static HavokParentJointDefinition ReadReachParentJoint( ObjectModel hlmt, RenderModelTag render )
	{
		if ( hlmt?.PhysicsModel is not { Address: not 0 } phmoTag || PhysicsModelTag.For( phmoTag ) is not { } phmo ) return null;
		var data = PhysicsTagReader.FromTag( phmoTag.Data );
		var o = data.Offsets;
		var physicalChildren = new HashSet<(int Kind, int Index)>();
		foreach ( var edge in data.Block( o.NodeEdges, PhysicsModelPlan.NodeEdgeSize ) )
		{
			foreach ( var c in edge.Block( PhysicsModelPlan.NodeEdgeConstraintsOffset, o.NodeEdgeConstraintSize ) )
				if ( (c.U32( 0x04 ) & 1u) != 0 ) physicalChildren.Add( (c.I16( 0x00 ), c.I16( 0x02 )) );
		}
		if ( physicalChildren.Count == 0 ) return null;

		var pose = render?.DefaultPose() ?? [];
		var renderNodes = render?.Nodes;
		var constraints = PhysicsModelPlan.ReadConstraints( data );
		var indexByKind = new Dictionary<PhysicsModelConstraintKind, int>();
		foreach ( var c in constraints )
		{
			var index = indexByKind.GetValueOrDefault( c.Kind );
			indexByKind[c.Kind] = index + 1;
			if ( c.NodeB >= 0 || !physicalChildren.Contains( ((int)c.Kind, index) ) ) continue;
			if ( c.Kind is not (PhysicsModelConstraintKind.Hinge or PhysicsModelConstraintKind.LimitedHinge or PhysicsModelConstraintKind.Ragdoll or PhysicsModelConstraintKind.BallAndSocket) )
				continue;

			var ragdoll = c.Kind is PhysicsModelConstraintKind.Ragdoll or PhysicsModelConstraintKind.BallAndSocket;
			var rotation = ParentJointRotation( c.A, ragdoll );
			var position = c.A.Position;
			if ( c.NodeA > 0 && c.NodeA < phmo.Nodes.Count && renderNodes is not null )
			{
				var name = phmo.Nodes[c.NodeA];
				for ( var r = 0; r < renderNodes.Count && r < pose.Length; r++ )
				{
					if ( !string.Equals( renderNodes[r].Name, name, StringComparison.OrdinalIgnoreCase ) ) continue;
					position = pose[r].Translation + Vector3.Transform( position, pose[r].Rotation );
					rotation = SafeNormalize( pose[r].Rotation * rotation );
					break;
				}
			}

			var kind = c.Kind switch
			{
				PhysicsModelConstraintKind.Hinge => HavokParentJointKind.Hinge,
				PhysicsModelConstraintKind.LimitedHinge => HavokParentJointKind.LimitedHinge,
				PhysicsModelConstraintKind.Ragdoll => HavokParentJointKind.Ragdoll,
				_ => HavokParentJointKind.BallAndSocket,
			};
			var (twistMin, twistMax) = (MathF.Min( c.Limit.X, c.Limit.Y ), MathF.Max( c.Limit.X, c.Limit.Y ));
			if ( kind == HavokParentJointKind.Ragdoll )
			{
				twistMin = Math.Clamp( twistMin, -90f, 0f );
				twistMax = Math.Clamp( twistMax, 0f, 90f );
			}
			var swing = kind == HavokParentJointKind.Ragdoll ? Math.Clamp( MathF.Max( MathF.Abs( c.Cone.X ), MathF.Abs( c.Cone.Y ) ), 0f, 180f ) : 0f;
			var planeMin = kind == HavokParentJointKind.Ragdoll ? Math.Clamp( MathF.Min( c.Plane.X, c.Plane.Y ), -90f, 0f ) : 0f;
			var planeMax = kind == HavokParentJointKind.Ragdoll ? Math.Clamp( MathF.Max( c.Plane.X, c.Plane.Y ), 0f, 90f ) : 0f;
			return new HavokParentJointDefinition( kind, position, rotation, twistMin, twistMax, swing, planeMin, planeMax, MathF.Max( c.Friction, 0.01f ) );
		}
		return null;
	}

	// Maps the phmo constraint frame onto s&box's joint frame (z = hinge axis for hinges, z = twist/cone axis for ragdolls).
	static Quaternion ParentJointRotation( PhysicsModelConstraintFrame frame, bool ragdoll )
	{
		var (x, y, z) = ragdoll
			? (frame.Left, Vector3.Cross( frame.Forward, frame.Left ), frame.Forward)
			: (frame.Forward, frame.Left, frame.Up);
		if ( x.LengthSquared() < 1e-8f || y.LengthSquared() < 1e-8f || z.LengthSquared() < 1e-8f ) return Quaternion.Identity;
		x = Vector3.Normalize( x );
		y = Vector3.Normalize( y );
		z = Vector3.Normalize( z );
		var basis = new Matrix4x4( x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1 );
		return SafeNormalize( Quaternion.CreateFromRotationMatrix( basis ) );
	}
}
