using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Blam.Halo3.TagData;
using Blam.Halo3.Tags;
using Blam.Vehicles;

namespace Blam.Halo3;

// Inside the namespace so these win over s&box's global vector types when this compiles into the mount.
using Quaternion = System.Numerics.Quaternion;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

// Reads a Halo 3 (MCC) vehicle (vehi) tag and its referenced hlmt, mode, phmo and trak tags into an engine-free HavokVehicleDefinition.
public static class VehicleReader
{
	static readonly TagClass VehicleClass = new( "vehi" );
	static readonly TagClass RenderModelClass = new( "mode" );
	static readonly TagClass CameraTrackClass = new( "trak" );

	public static HavokVehicleDefinition Read( TagEntry vehicleTag, string variant = null )
	{
		if ( vehicleTag is not { Address: not 0 } || !vehicleTag.Is( VehicleClass ) )
			return null;

		var data = vehicleTag.Data;
		var obj = new ObjectTag( vehicleTag );
		var resolvedVariant = string.IsNullOrEmpty( variant ) ? obj.DefaultVariant ?? "" : variant;

		var hlmt = obj.Model is { Address: not 0 } modelTag ? new ObjectModel( modelTag ) : null;
		var render = hlmt?.RenderModel is { Address: not 0 } modeTag && modeTag.Class == RenderModelClass
			? new RenderModelTag( modeTag )
			: null;
		var activeVariant = hlmt?.FindVariant( resolvedVariant );
		if ( string.IsNullOrEmpty( resolvedVariant ) && activeVariant is not null )
			resolvedVariant = activeVariant.Name ?? "";

		var markers = ReadMarkers( render, activeVariant );
		var (mass, centerOfMass, inertiaDiag, inertiaRot, linearDamping, angularDamping) = ReadRigidBody( hlmt, render );
		var childTurrets = ReadChildTurrets( activeVariant, render );

		var unitFlags = MapUnitFlags( data.U32( 0xF8 ) );
		var vehFlags = data.U32( 0x2BC );
		var noFrictionWithDriver = (vehFlags & (1u << 0)) != 0;
		var causesCollisionDamage = (vehFlags & (1u << 10)) != 0;

		var cameraMarkerName = data.StringId( 0x114 ) ?? "";
		var defaultCameraTrack = ReadCameraTrack( data.Block( 0x128, 0x10 ) );
		var defaultHudPath = ReadFirstRefPath( data.Block( 0x22C, 0x10 ) );

		var (driverUp, driverDown, gunnerUp, gunnerDown) = ReadPoweredSeats( data );
		var weapons = ReadWeapons( data );
		var seats = ReadSeats( data, cameraMarkerName, defaultCameraTrack, defaultHudPath );
		var attachments = ReadAttachments( data );

		var boostPeakPower = data.F32( 0x288 );
		var boost = new HavokBoostParams(
			Enabled: (unitFlags & HavokUnitFlags.UnitHasBoost) != 0 || boostPeakPower > 0f,
			PeakPower: boostPeakPower,
			RisePower: data.F32( 0x28C ),
			PeakTime: data.F32( 0x290 ),
			FallPower: data.F32( 0x294 ),
			DeadTime: data.F32( 0x298 ) );

		var antiGravityPoints = ReadAntiGravityPoints( data, markers );
		var frictionPoints = ReadFrictionPoints( data, markers );
		var hasEBrake = frictionPoints.Any( p => (p.Flags & HavokFrictionPointFlags.AttachedToEBrake) != 0 );

		var (kind, jeep, tank, scout, fighter, chopper, vtol, plane) = ReadPhysicsType( data, markers, hasEBrake );

		var (minSlopeK, maxSlopeK) = ReadSlopeBounds( data.F32( 0x34C ), data.F32( 0x350 ) );
		var maxNormalForce = data.F32( 0x354 );
		var gravityScale = data.F32( 0x360 );
		var accelScale = data.F32( 0x14 );
		var aimingVelMax = data.F32( 0x188 );
		var aimingAccelMax = data.F32( 0x18C );

		return new HavokVehicleDefinition
		{
			Game = "halo3",
			TagPath = TagPath( vehicleTag ),
			DisplayName = FormatDisplayName( vehicleTag.Path, resolvedVariant ),
			ModelPath = TagPath( obj.Model ),
			Variant = resolvedVariant,
			AnimationGraphPath = TagPath( hlmt?.Animation ),
			Kind = kind,
			UnitFlags = unitFlags,
			CausesCollisionDamage = causesCollisionDamage,
			NoFrictionWithDriver = noFrictionWithDriver,
			Mass = mass,
			CenterOfMass = centerOfMass,
			InertiaDiagonal = inertiaDiag,
			InertiaRotation = inertiaRot,
			LinearDamping = linearDamping,
			AngularDamping = angularDamping,
			BoundingRadius = obj.BoundingRadius > 0f ? obj.BoundingRadius : 2f,
			AccelerationScale = accelScale > 0f ? accelScale : 1f,
			GroundFriction = data.F32( 0x33C ),
			GroundDepth = data.F32( 0x340 ),
			GroundDampFactor = data.F32( 0x344 ),
			GroundMovingFriction = data.F32( 0x348 ),
			MinimumSlopeK = minSlopeK,
			MaximumSlopeK = maxSlopeK,
			MaximumNormalForceContribution = maxNormalForce > 0f ? maxNormalForce : 3f,
			AntiGravityBankLift = data.F32( 0x358 ),
			SteeringBankReactionScale = data.F32( 0x35C ),
			GravityScale = gravityScale > 0f ? gravityScale : 1f,
			PhysicsRadius = data.F32( 0x364 ),
			MinFlipAngularVelocity = data.F32( 0x39C ),
			MaxFlipAngularVelocity = data.F32( 0x3A0 ),
			DriverPowerupTime = driverUp,
			DriverPowerdownTime = driverDown,
			GunnerPowerupTime = gunnerUp,
			GunnerPowerdownTime = gunnerDown,
			AimingVelocityMax = aimingVelMax > 0f ? aimingVelMax : 3.5f,
			AimingAccelerationMax = aimingAccelMax > 0f ? aimingAccelMax : 20f,
			CameraMarkerName = cameraMarkerName,
			DefaultCameraTrack = defaultCameraTrack,
			Jeep = jeep,
			Tank = tank,
			Scout = scout,
			Fighter = fighter,
			Chopper = chopper,
			Vtol = vtol,
			Plane = plane,
			Boost = boost,
			AntiGravityPoints = antiGravityPoints,
			FrictionPoints = frictionPoints,
			Seats = seats,
			WeaponPaths = weapons,
			ChildTurrets = childTurrets,
			Markers = markers,
			Attachments = attachments,
			SuspensionSoundPath = TagPath( data.Reference( 0x3BC ) ),
			CrashSoundPath = "",
			SpecialEffectPath = TagPath( data.Reference( 0x3CC ) ),
		};
	}

	// Maps Halo 3 unit flags (+0xF8) to the shared HavokUnitFlags bit layout (which matches Halo 2's bit indices).
	static HavokUnitFlags MapUnitFlags( uint raw )
	{
		var flags = HavokUnitFlags.None;
		if ( (raw & (1u << 0)) != 0 ) flags |= HavokUnitFlags.CircularAiming;
		if ( (raw & (1u << 2)) != 0 ) flags |= HavokUnitFlags.FiresFromCamera;
		if ( (raw & (1u << 8)) != 0 ) flags |= HavokUnitFlags.HasNoAiming;
		if ( (raw & (1u << 17)) != 0 ) flags |= HavokUnitFlags.ActsAsGunnerForParent;
		if ( (raw & (1u << 18)) != 0 ) flags |= HavokUnitFlags.ControlledByParentGunner;
		if ( (raw & (1u << 19)) != 0 ) flags |= HavokUnitFlags.ParentsPrimaryWeapon;
		if ( (raw & (1u << 20)) != 0 ) flags |= HavokUnitFlags.UnitHasBoost;
		return flags;
	}

	// Converts ground maximum slope 0/1 to (MinimumSlopeK, MaximumSlopeK) = (cos(slope1), cos(slope0)).
	// Handles precomputed cosines (0..1), radians (0..pi/2), or degrees (> pi/2).
	static (float MinK, float MaxK) ReadSlopeBounds( float slope0, float slope1 )
	{
		if ( !(slope0 > 0f) && !(slope1 > 0f) )
			return (0.5f, 0.85f);

		// Halo 3 tags store ground max slope 0/1 either as cosines (slope0 > slope1, both in (0, 1]) or as angles (slope1 >= slope0).
		if ( slope0 > 0f && slope0 <= 1f && slope1 >= 0f && slope1 <= 1f && slope0 >= slope1 )
			return (slope1, slope0);

		const float DegToRad = MathF.PI / 180f;
		var rad0 = slope0 > MathF.PI * 0.5f || slope1 > MathF.PI * 0.5f ? slope0 * DegToRad : slope0;
		var rad1 = slope0 > MathF.PI * 0.5f || slope1 > MathF.PI * 0.5f ? slope1 * DegToRad : slope1;
		var k0 = Math.Clamp( MathF.Cos( rad0 ), 0f, 1f );
		var k1 = Math.Clamp( MathF.Cos( rad1 ), 0f, 1f );
		return k1 <= k0 ? (k1, k0) : (k0, k1);
	}

	static List<HavokMarkerPose> ReadMarkers( RenderModelTag render, ObjectModel.Variant variant )
	{
		if ( render is null || render.Markers.Count == 0 )
			return [];

		// Track active region -> permutation for the chosen variant so matching markers are preferred.
		Dictionary<int, int> activePerms = null;
		if ( variant is not null && variant.Regions.Count > 0 )
		{
			activePerms = new Dictionary<int, int>();
			foreach ( var r in variant.Regions )
			{
				if ( r.RenderModelRegion < 0 || r.Permutations.Count == 0 )
					continue;
				var pick = r.Permutations.FirstOrDefault( p => p.RenderModelPermutation >= 0 ) ?? r.Permutations[0];
				activePerms[r.RenderModelRegion] = pick.RenderModelPermutation;
			}
		}

		var pose = render.DefaultPose();
		var primary = new List<HavokMarkerPose>( render.Markers.Count );
		var secondary = new List<HavokMarkerPose>();

		foreach ( var m in render.Markers )
		{
			var rot = SafeNormalize( m.Rotation );
			Vector3 pos;
			if ( m.Node >= 0 && m.Node < pose.Length )
			{
				var (nt, nr) = pose[m.Node];
				pos = nt + Vector3.Transform( m.Translation, nr );
				rot = SafeNormalize( nr * rot );
			}
			else
			{
				pos = m.Translation;
			}

			var entry = new HavokMarkerPose( m.Name, m.Node, pos, rot );
			var isPrimary = m.Region < 0 && m.Permutation < 0;
			if ( !isPrimary && activePerms is not null && activePerms.TryGetValue( m.Region, out var perm ) )
				isPrimary = m.Permutation < 0 || m.Permutation == perm;
			else if ( !isPrimary && activePerms is null )
				isPrimary = m.Permutation <= 0;

			if ( isPrimary )
				primary.Add( entry );
			else
				secondary.Add( entry );
		}

		primary.AddRange( secondary );
		return primary;
	}

	static (float Mass, Vector3 CenterOfMass, Vector3 InertiaDiag, Quaternion InertiaRot, float LinearDamping, float AngularDamping) ReadRigidBody(
		ObjectModel hlmt, RenderModelTag render )
	{
		var defaultInertia = new Vector3( 500f, 500f, 500f );
		if ( hlmt?.PhysicsModel is not { Address: not 0 } phmoTag || PhysicsModelTag.For( phmoTag ) is not { } phmo )
			return (1000f, Vector3.Zero, defaultInertia, Quaternion.Identity, 0f, 0f);

		var rawBodies = phmoTag.Data.Block( PhysicsModelPlan.RigidBodiesBlockOffset, PhysicsModelPlan.RigidBodySize );
		if ( rawBodies.Count == 0 )
		{
			var fallbackMass = phmo.Mass > 0f ? phmo.Mass : 1000f;
			return (fallbackMass, Vector3.Zero, defaultInertia, Quaternion.Identity, 0f, 0f);
		}

		// Combine default-permutation rigid bodies per physics node directly from phmo (avoiding shape-decoder filtering and preserving node -1 as model space).
		var defaults = PhysicsModelPlan.ReadDefaultBodies( PhysicsTagReader.FromTag( phmoTag.Data ), phmo.RigidBodies );
		var groups = new Dictionary<int, List<RawRigidBody>>();
		for ( var i = 0; i < rawBodies.Count; i++ )
		{
			if ( defaults is not null && !defaults.Contains( i ) )
				continue;

			var r = rawBodies[i];
			var node = (int)r.I16( 0 );
			var motion = (PhysicsMotion)r.U16( 0x1A );
			var body = new RawRigidBody(
				node,
				motion is not (PhysicsMotion.Keyframed or PhysicsMotion.Fixed),
				r.F32( 0x60 ),
				r.Vec3( 0x70 ),
				r.Vec3( 0x80 ),
				r.Vec3( 0x90 ),
				r.Vec3( 0xA0 ),
				r.F32( 0x24 ),
				r.F32( 0x28 ) );
			if ( !groups.TryGetValue( node, out var list ) )
				groups[node] = list = new List<RawRigidBody>();
			list.Add( body );
		}

		if ( groups.Count == 0 )
		{
			var fallbackMass = phmo.Mass > 0f ? phmo.Mass : 1000f;
			return (fallbackMass, Vector3.Zero, defaultInertia, Quaternion.Identity, 0f, 0f);
		}

		// Pick the primary chassis node group: heaviest simulated group, falling back to heaviest any group.
		var chosen = groups
			.Where( g => g.Value.Any( b => b.Simulated ) && g.Value.Sum( b => b.Mass ) > 0f )
			.OrderByDescending( g => g.Value.Sum( b => b.Mass ) )
			.FirstOrDefault();
		if ( chosen.Value is null )
		{
			chosen = groups
				.Where( g => g.Value.Sum( b => b.Mass ) > 0f )
				.OrderByDescending( g => g.Value.Sum( b => b.Mass ) )
				.FirstOrDefault();
		}
		if ( chosen.Value is null )
		{
			var fallbackMass = phmo.Mass > 0f ? phmo.Mass : 1000f;
			return (fallbackMass, Vector3.Zero, defaultInertia, Quaternion.Identity, 0f, 0f);
		}

		var bodies = chosen.Value;
		var totalMass = bodies.Sum( b => b.Mass );
		var center = bodies.Aggregate( Vector3.Zero, ( s, b ) => s + b.CenterOfMass * b.Mass ) / totalMass;
		var ix = Vector3.Zero;
		var iy = Vector3.Zero;
		var iz = Vector3.Zero;
		foreach ( var b in bodies )
		{
			var d = b.CenterOfMass - center;
			var dd = d.LengthSquared();
			ix += b.InertiaX + b.Mass * new Vector3( dd - d.X * d.X, -d.X * d.Y, -d.X * d.Z );
			iy += b.InertiaY + b.Mass * new Vector3( -d.Y * d.X, dd - d.Y * d.Y, -d.Y * d.Z );
			iz += b.InertiaZ + b.Mass * new Vector3( -d.Z * d.X, -d.Z * d.Y, dd - d.Z * d.Z );
		}

		var (moments, axes) = PhysicsModelPlan.PrincipalInertia( ix, iy, iz );
		axes = SafeNormalize( axes );

		// Node -1 bodies are already in model space; non-negative nodes transform via their render node default pose.
		if ( chosen.Key >= 0 && render is not null && render.Nodes.Count > 0 )
		{
			var renderNode = FindRenderNode( phmo.Nodes, render, chosen.Key );
			if ( renderNode >= 0 )
			{
				var pose = render.DefaultPose();
				var (nodeT, nodeR) = pose[renderNode];
				center = nodeT + Vector3.Transform( center, nodeR );
				axes = SafeNormalize( nodeR * axes );
			}
		}

		if ( !IsPositiveFinite( moments ) )
			moments = defaultInertia;

		return (totalMass, center, moments, axes, bodies[0].LinearDamping, bodies[0].AngularDamping);
	}

	readonly record struct RawRigidBody( int Node, bool Simulated, float Mass, Vector3 CenterOfMass,
		Vector3 InertiaX, Vector3 InertiaY, Vector3 InertiaZ, float LinearDamping, float AngularDamping );

	static int FindRenderNode( IReadOnlyList<string> physicsNodes, RenderModelTag render, int physicsNode )
	{
		var name = physicsNode >= 0 && physicsNode < physicsNodes.Count ? physicsNodes[physicsNode] : null;
		if ( !string.IsNullOrEmpty( name ) )
		{
			for ( var i = 0; i < render.Nodes.Count; i++ )
			{
				if ( string.Equals( render.Nodes[i].Name, name, StringComparison.OrdinalIgnoreCase ) )
					return i;
			}
			return -1;
		}
		return physicsNode >= 0 && physicsNode < render.Nodes.Count ? physicsNode : -1;
	}

	static List<HavokChildTurretDefinition> ReadChildTurrets( ObjectModel.Variant variant, RenderModelTag parentRender )
	{
		if ( variant is null || variant.Objects.Count == 0 )
			return [];

		var result = new List<HavokChildTurretDefinition>();
		var root = new ObjectFrame( Vector3.Zero, Quaternion.Identity, 1f );

		foreach ( var attached in variant.Objects )
		{
			if ( attached.Object is not { Address: not 0 } childTag || !childTag.Is( VehicleClass ) )
				continue;

			var parentMarker = AttachedObjects.FindMarker( parentRender, attached.ParentMarker ) ?? (Quaternion.Identity, Vector3.Zero);
			var frame = root.Then( parentMarker.Rotation, parentMarker.Translation );

			if ( !string.IsNullOrEmpty( attached.ChildMarker ) )
			{
				var childRender = AttachedObjects.RenderModelOf( childTag );
				if ( AttachedObjects.FindMarker( childRender, attached.ChildMarker ) is { } childMarker )
				{
					var inverse = Quaternion.Conjugate( childMarker.Rotation );
					frame = frame.Then( inverse, -Vector3.Transform( childMarker.Translation, inverse ) );
				}
			}

			result.Add( new HavokChildTurretDefinition(
				TagPath( childTag ),
				attached.ParentMarker ?? "",
				attached.ChildMarker ?? "",
				frame.Position,
				frame.Rotation ) );
		}

		return result;
	}

	static (float DriverUp, float DriverDown, float GunnerUp, float GunnerDown) ReadPoweredSeats( TagView data )
	{
		var block = data.Block( 0x240, 0x8 );
		var driverUp = block.Count > 0 ? block[0].F32( 0x0 ) : 0.5f;
		var driverDown = block.Count > 0 ? block[0].F32( 0x4 ) : 0.5f;
		var gunnerUp = block.Count > 1 ? block[1].F32( 0x0 ) : 0.5f;
		var gunnerDown = block.Count > 1 ? block[1].F32( 0x4 ) : 0.5f;
		return (driverUp, driverDown, gunnerUp, gunnerDown);
	}

	static List<string> ReadWeapons( TagView data )
	{
		var list = new List<string>();
		foreach ( var w in data.Block( 0x24C, 0x10 ) )
		{
			var path = TagPath( w.Reference( 0x0 ) );
			if ( !string.IsNullOrEmpty( path ) )
				list.Add( path );
		}
		return list;
	}

	static List<HavokSeatDefinition> ReadSeats( TagView data, string unitCameraMarker, IReadOnlyList<Vector3> defaultTrack, string defaultHud )
	{
		var block = data.Block( 0x258, 0xD4 );
		var seats = new List<HavokSeatDefinition>( block.Count );
		for ( var i = 0; i < block.Count; i++ )
		{
			var s = block[i];
			var camMarker = s.StringId( 0x6C ) ?? "";
			if ( string.IsNullOrEmpty( camMarker ) )
				camMarker = unitCameraMarker;

			var track = ReadCameraTrack( s.Block( 0x80, 0x10 ) );
			if ( track.Count == 0 )
				track = defaultTrack;

			var hud = ReadFirstRefPath( s.Block( 0xA4, 0x10 ) );
			if ( string.IsNullOrEmpty( hud ) )
				hud = defaultHud;

			seats.Add( new HavokSeatDefinition(
				Index: i,
				Flags: (HavokSeatFlags)s.U32( 0x0 ),
				Label: s.StringId( 0x4 ) ?? "",
				MarkerName: s.StringId( 0x8 ) ?? "",
				EntryMarkerName: s.StringId( 0xC ) ?? "",
				CameraMarkerName: camMarker,
				CameraTrackPoints: track,
				CameraPitchAutoLevel: s.F32( 0x74 ),
				CameraPitchMin: s.F32( 0x78 ),
				CameraPitchMax: s.F32( 0x7C ),
				YawMin: s.F32( 0xB4 ),
				YawMax: s.F32( 0xB8 ),
				EntryRadius: s.F32( 0xBC ),
				TurnoverTime: s.F32( 0x24 ),
				HudTagPath: hud ) );
		}
		return seats;
	}

	static IReadOnlyList<Vector3> ReadCameraTrack( IReadOnlyList<TagView> trackRefs )
	{
		foreach ( var entry in trackRefs )
		{
			var trackTag = entry.Reference( 0x0 );
			if ( trackTag is not { Address: not 0 } || trackTag.Class != CameraTrackClass )
				continue;

			var points = trackTag.Data.Block( 0x4, 0x1C );
			if ( points.Count == 0 )
				continue;

			var list = new Vector3[points.Count];
			for ( var i = 0; i < points.Count; i++ )
				list[i] = points[i].Vec3( 0x0 );
			return list;
		}
		return Array.Empty<Vector3>();
	}

	static List<HavokVehicleAttachmentDefinition> ReadAttachments( TagView data )
	{
		var result = new List<HavokVehicleAttachmentDefinition>();
		foreach ( var a in data.Block( 0xBC, 0x20 ) )
		{
			var typeTag = a.Reference( 0x0 );
			if ( typeTag is not { Address: not 0 } || string.IsNullOrEmpty( typeTag.Path ) )
				continue;

			result.Add( new HavokVehicleAttachmentDefinition(
				TagPath: TagPath( typeTag ),
				Kind: typeTag.Class.ToString().TrimEnd(),
				MarkerName: a.StringId( 0x10 ) ?? "",
				PrimaryScale: a.StringId( 0x18 ) ?? "",
				SecondaryScale: a.StringId( 0x1C ) ?? "" ) );
		}
		return result;
	}

	static List<HavokAntiGravityPointDefinition> ReadAntiGravityPoints( TagView data, IReadOnlyList<HavokMarkerPose> markers )
	{
		var block = data.Block( 0x374, 0x4C );
		var result = new List<HavokAntiGravityPointDefinition>( block.Count );
		foreach ( var p in block )
		{
			var name = p.StringId( 0x0 ) ?? "";
			var (pos, rot) = ResolveMarker( markers, name );
			result.Add( new HavokAntiGravityPointDefinition(
				MarkerName: name,
				LocalPosition: pos,
				LocalRotation: rot,
				Strength: p.F32( 0x8 ),
				Offset: p.F32( 0xC ),
				Height: p.F32( 0x10 ),
				DampFactor: p.F32( 0x14 ),
				NormalK1: p.F32( 0x18 ),
				NormalK0: p.F32( 0x1C ),
				Radius: p.F32( 0x20 ) ) );
		}
		return result;
	}

	static List<HavokFrictionPointDefinition> ReadFrictionPoints( TagView data, IReadOnlyList<HavokMarkerPose> markers )
	{
		var block = data.Block( 0x380, 0x4C );
		if ( block.Count == 0 )
			return [];

		// Halo 3 tags store relative weights (e.g. 7, 7, 6, 6 on Warthog or 40x12 on Scorpion); normalize to sum to 1 when unnormalized.
		var rawFractions = new float[block.Count];
		var totalFraction = 0f;
		for ( var i = 0; i < block.Count; i++ )
		{
			rawFractions[i] = block[i].F32( 0x8 );
			if ( rawFractions[i] > 0f )
				totalFraction += rawFractions[i];
		}
		var scale = totalFraction > 1.01f ? 1f / totalFraction : 1f;

		var result = new List<HavokFrictionPointDefinition>( block.Count );
		for ( var i = 0; i < block.Count; i++ )
		{
			var p = block[i];
			var name = p.StringId( 0x0 ) ?? "";
			var (pos, rot) = ResolveMarker( markers, name );
			result.Add( new HavokFrictionPointDefinition(
				MarkerName: name,
				LocalPosition: pos,
				LocalRotation: rot,
				Flags: (HavokFrictionPointFlags)p.U32( 0x4 ),
				FractionOfTotalMass: rawFractions[i] * scale,
				Radius: p.F32( 0xC ),
				DamagedRadius: p.F32( 0x10 ),
				FrictionType: (HavokFrictionPointKind)p.U16( 0x14 ),
				MovingFrictionVelocityDiff: p.F32( 0x18 ),
				EBrakeMovingFriction: p.F32( 0x1C ),
				EBrakeFriction: p.F32( 0x20 ),
				EBrakeMovingFrictionVelocityDiff: p.F32( 0x24 ) ) );
		}
		return result;
	}

	static (HavokVehicleKind Kind, HumanJeepParams Jeep, HumanTankParams Tank, AlienScoutParams Scout,
		AlienFighterParams Fighter, ChopperParams Chopper, VtolParams Vtol, HumanPlaneParams Plane) ReadPhysicsType(
			TagView data, IReadOnlyList<HavokMarkerPose> markers, bool hasEBrake )
	{
		if ( data.Block( 0x2CC, 0x40 ) is { Count: > 0 } jeepBlock )
		{
			var b = jeepBlock[0];
			var jeep = new HumanJeepParams(
				Steering: new SteeringControlDefinition( b.F32( 0x0 ), b.F32( 0x4 ) ),
				Turning: new TurningControlDefinition( b.F32( 0x8 ), b.F32( 0xC ), b.F32( 0x10 ) ),
				Engine: ReadEngine( b, 0x14, 0x18, 0x1C, 0x28 ),
				WheelCircumference: b.F32( 0x38 ),
				GravityAdjust: b.F32( 0x3C ),
				HasEBrake: hasEBrake );
			return (HavokVehicleKind.HumanJeep, jeep, null, null, null, null, null, null);
		}

		if ( data.Block( 0x2C0, 0x58 ) is { Count: > 0 } tankBlock )
		{
			var b = tankBlock[0];
			var tank = new HumanTankParams(
				ForwardArc: b.F32( 0x0 ),
				ForwardTurnScale: b.F32( 0x4 ),
				ReverseTurnScale: b.F32( 0x8 ),
				MaxLeftDifferential: b.F32( 0xC ),
				MaxRightDifferential: b.F32( 0x10 ),
				DifferentialAcceleration: b.F32( 0x14 ),
				DifferentialDeceleration: b.F32( 0x18 ),
				MaxLeftReverseDifferential: b.F32( 0x1C ),
				MaxRightReverseDifferential: b.F32( 0x20 ),
				DifferentialReverseAcceleration: b.F32( 0x24 ),
				DifferentialReverseDeceleration: b.F32( 0x28 ),
				Engine: ReadEngine( b, 0x2C, 0x30, 0x34, 0x40 ),
				WheelCircumference: b.F32( 0x50 ),
				GravityAdjust: b.F32( 0x54 ) );
			return (HavokVehicleKind.HumanTank, null, tank, null, null, null, null, null);
		}

		if ( data.Block( 0x2E4, 0x70 ) is { Count: > 0 } scoutBlock )
		{
			var b = scoutBlock[0];
			var torqueScale = b.F32( 0x34 );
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
				SpecificKind: (AlienScoutSpecificKind)b.U8( 0x28 ),
				DragCoefficient: b.F32( 0x2C ),
				ConstantDeceleration: b.F32( 0x30 ),
				TorqueScale: torqueScale > 0f ? torqueScale : 1f,
				EngineSpeedMin: b.F32( 0x3C ),
				EngineSpeedMax: b.F32( 0x40 ),
				EngineSpeedAcceleration: b.F32( 0x44 ),
				MaxVehicleSpeed: b.F32( 0x48 ) );
			return (HavokVehicleKind.AlienScout, null, null, scout, null, null, null, null);
		}

		if ( data.Block( 0x2F0, 0x64 ) is { Count: > 0 } fighterBlock )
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

		if ( data.Block( 0x320, 0x70 ) is { Count: > 0 } chopperBlock )
		{
			var b = chopperBlock[0];
			var chopper = new ChopperParams(
				Steering: new SteeringControlDefinition( b.F32( 0x0 ), b.F32( 0x4 ) ),
				Turning: new TurningControlDefinition( b.F32( 0x8 ), b.F32( 0xC ), b.F32( 0x10 ) ),
				Engine: ReadEngine( b, 0x14, 0x18, 0x1C, 0x28 ),
				WheelCircumference: b.F32( 0x38 ),
				RotationMarker: b.StringId( 0x3C ) ?? "",
				MagicTurningScale: b.F32( 0x40 ),
				MagicTurningAcceleration: b.F32( 0x44 ),
				MagicTurningMaxVelocity: b.F32( 0x48 ),
				MagicTurningExponent: b.F32( 0x4C ),
				BankToSlideRatio: b.F32( 0x50 ),
				BankSlideExponent: b.F32( 0x54 ),
				BankToTurnRatio: b.F32( 0x58 ),
				BankTurnExponent: b.F32( 0x5C ),
				BankFraction: b.F32( 0x60 ),
				BankRate: b.F32( 0x64 ),
				WheelAcceleration: b.F32( 0x68 ),
				GyroscopicDamping: b.F32( 0x6C ) );
			return (HavokVehicleKind.Chopper, null, null, null, null, chopper, null, null);
		}

		if ( data.Block( 0x314, 0x74 ) is { Count: > 0 } vtolBlock )
		{
			var b = vtolBlock[0];
			var leftMarker = b.StringId( 0xC ) ?? "";
			var rightMarker = b.StringId( 0x10 ) ?? "";
			var thrustMarker = b.StringId( 0x14 ) ?? "";
			var (leftPos, _) = ResolveMarker( markers, leftMarker );
			var (rightPos, _) = ResolveMarker( markers, rightMarker );
			var vtol = new VtolParams(
				Turning: new TurningControlDefinition( b.F32( 0x0 ), b.F32( 0x4 ), b.F32( 0x8 ) ),
				LeftLiftMarker: leftMarker,
				RightLiftMarker: rightMarker,
				ThrustMarker: thrustMarker,
				LeftLiftPosition: leftPos,
				RightLiftPosition: rightPos,
				FullLiftAngleUp: b.F32( 0x18 ),
				LiftDeadAngleUp: b.F32( 0x1C ),
				FullLiftAngleDown: b.F32( 0x20 ),
				LiftDeadAngleDown: b.F32( 0x24 ),
				RiseTargetLagIdle: b.F32( 0x28 ),
				RiseTargetLagActive: b.F32( 0x2C ),
				MinUpAcceleration: b.F32( 0x30 ),
				MaxUpAcceleration: b.F32( 0x34 ),
				MaxTurnAcceleration: b.F32( 0x38 ),
				TurnAccelerationGain: b.F32( 0x3C ),
				RotorDamping: b.F32( 0x40 ),
				MaxLeftAcceleration: b.F32( 0x44 ),
				MaxForwardAcceleration: b.F32( 0x48 ),
				LiftArmPivotLength: b.F32( 0x4C ),
				DragCoefficient: b.F32( 0x50 ),
				ConstantDeceleration: b.F32( 0x54 ),
				UprightExponent: b.F32( 0x58 ),
				UprightScale: b.F32( 0x5C ),
				UprightAcceleration: b.F32( 0x60 ),
				LiftAnglesAcceleration: b.F32( 0x64 ),
				RenderLiftAnglesAcceleration: b.F32( 0x68 ),
				PropellerSpeedMin: b.F32( 0x6C ),
				PropellerSpeedMax: b.F32( 0x70 ) );
			return (HavokVehicleKind.Vtol, null, null, null, null, null, vtol, null);
		}

		if ( data.Block( 0x2D8, 0x4C ) is { Count: > 0 } planeBlock )
		{
			var b = planeBlock[0];
			var flyingTorque = b.F32( 0x30 );
			var thrustScale = b.F32( 0x38 );
			var maxRoll = b.F32( 0x40 );
			var plane = new HumanPlaneParams(
				MaximumForwardSpeed: b.F32( 0x0 ),
				MaximumReverseSpeed: b.F32( 0x4 ),
				SpeedAcceleration: b.F32( 0x8 ),
				SpeedDeceleration: b.F32( 0xC ),
				MaximumLeftSlide: b.F32( 0x10 ),
				MaximumRightSlide: b.F32( 0x14 ),
				SlideAcceleration: b.F32( 0x18 ),
				SlideDeceleration: b.F32( 0x1C ),
				MaximumUpRise: b.F32( 0x20 ),
				MaximumDownRise: b.F32( 0x24 ),
				RiseAcceleration: b.F32( 0x28 ),
				RiseDeceleration: b.F32( 0x2C ),
				FlyingTorqueScale: flyingTorque > 0f ? flyingTorque : 1f,
				AirFrictionDeceleration: b.F32( 0x34 ),
				ThrustScale: thrustScale > 0f ? thrustScale : 1f,
				MaximumRoll: maxRoll > 0f ? maxRoll : MathF.PI * 0.5f );
			return (HavokVehicleKind.HumanPlane, null, null, null, null, null, null, plane);
		}

		return (HavokVehicleKind.Turret, null, null, null, null, null, null, null);
	}

	static HavokVehicleEngineDefinition ReadEngine( TagView block, int momentOffset, int maxVelOffset, int gearsOffset, int shiftSoundOffset )
	{
		var gears = new List<HavokVehicleGearDefinition>();
		foreach ( var g in block.Block( gearsOffset, 0x44 ) )
		{
			var loaded = new TorqueCurveDefinition(
				g.F32( 0x0 ), g.F32( 0x4 ), g.F32( 0x8 ), g.F32( 0xC ), g.F32( 0x10 ), g.F32( 0x14 ) );
			var cruising = new TorqueCurveDefinition(
				g.F32( 0x18 ), g.F32( 0x1C ), g.F32( 0x20 ), g.F32( 0x24 ), g.F32( 0x28 ), g.F32( 0x2C ) );
			gears.Add( new HavokVehicleGearDefinition(
				Loaded: loaded,
				Cruising: cruising,
				MinimumTimeToUpshift: g.F32( 0x30 ),
				EngineUpshiftScale: g.F32( 0x34 ),
				GearRatio: g.F32( 0x38 ),
				MinimumTimeToDownshift: g.F32( 0x3C ),
				EngineDownshiftScale: g.F32( 0x40 ) ) );
		}

		var soundPath = TagPath( block.Reference( shiftSoundOffset ) );
		return new HavokVehicleEngineDefinition(
			EngineMoment: block.F32( momentOffset ),
			MaximumAngularVelocity: block.F32( maxVelOffset ),
			Gears: gears,
			GearShiftSoundPath: string.IsNullOrEmpty( soundPath ) ? null : soundPath );
	}

	static (Vector3 Position, Quaternion Rotation) ResolveMarker( IReadOnlyList<HavokMarkerPose> markers, string name )
	{
		if ( string.IsNullOrEmpty( name ) )
			return (Vector3.Zero, Quaternion.Identity);

		for ( var i = 0; i < markers.Count; i++ )
		{
			if ( string.Equals( markers[i].Name, name, StringComparison.OrdinalIgnoreCase ) )
				return (markers[i].Position, markers[i].Rotation);
		}
		return (Vector3.Zero, Quaternion.Identity);
	}

	static string ReadFirstRefPath( IReadOnlyList<TagView> block )
	{
		foreach ( var e in block )
		{
			var path = TagPath( e.Reference( 0x0 ) );
			if ( !string.IsNullOrEmpty( path ) )
				return path;
		}
		return "";
	}

	static string TagPath( TagEntry tag ) =>
		tag is { Address: not 0 } && !string.IsNullOrEmpty( tag.Path ) ? TagJsonWriter.TagName( tag ) : "";

	static Quaternion SafeNormalize( Quaternion q )
	{
		var lenSq = q.LengthSquared();
		return lenSq > 1e-12f && float.IsFinite( lenSq ) ? Quaternion.Normalize( q ) : Quaternion.Identity;
	}

	static bool IsPositiveFinite( Vector3 v ) =>
		float.IsFinite( v.X ) && float.IsFinite( v.Y ) && float.IsFinite( v.Z ) && v.X > 0f && v.Y > 0f && v.Z > 0f;

	static string FormatDisplayName( string tagPath, string variant )
	{
		var normalized = (tagPath ?? "").Replace( '\\', '/' );
		var leaf = normalized.Split( '/' ).LastOrDefault() ?? normalized;

		var baseName = leaf.ToLowerInvariant() switch
		{
			"behemoth" => "Elephant",
			"mauler" => "Prowler",
			"warthog_gauss" => "Gauss Warthog",
			"warthog_troop" => "Troop Warthog",
			"wraith_anti_air" => "Anti-Air Wraith",
			"brute_chopper" => "Brute Chopper",
			_ => TitleCaseWords( leaf ),
		};

		if ( !string.IsNullOrEmpty( variant ) && !string.Equals( variant, "default", StringComparison.OrdinalIgnoreCase ) )
		{
			var v = variant.ToLowerInvariant();
			if ( leaf.Equals( "warthog", StringComparison.OrdinalIgnoreCase ) )
			{
				return v switch
				{
					"gauss" => "Gauss Warthog",
					"troop" => "Troop Warthog",
					"chaingun" => "Warthog",
					_ => $"{TitleCaseWords( variant )} Warthog",
				};
			}
			if ( leaf.Equals( "wraith", StringComparison.OrdinalIgnoreCase ) && v.Contains( "anti_air", StringComparison.OrdinalIgnoreCase ) )
				return "Anti-Air Wraith";
		}

		return baseName;
	}

	static string TitleCaseWords( string raw )
	{
		if ( string.IsNullOrEmpty( raw ) )
			return "";
		var words = raw.Replace( '_', ' ' ).Split( ' ', StringSplitOptions.RemoveEmptyEntries );
		for ( var i = 0; i < words.Length; i++ )
			words[i] = CultureInfo.InvariantCulture.TextInfo.ToTitleCase( words[i].ToLowerInvariant() );
		return string.Join( ' ', words );
	}
}
