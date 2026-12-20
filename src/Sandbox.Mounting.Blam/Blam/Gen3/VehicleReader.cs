using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Blam.Gen3.TagData;
using Blam.Gen3.Tags;
using Blam.Vehicles;

namespace Blam.Gen3;

// Inside the namespace so these win over s&box's global vector types when this compiles into the mount.
using Quaternion = System.Numerics.Quaternion;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

// Reads a Halo 3 (MCC) vehicle (vehi) tag and its referenced hlmt, mode, phmo and trak tags into an engine-free HavokVehicleDefinition.
public static partial class VehicleReader
{
	static readonly TagClass VehicleClass = new( "vehi" );
	static readonly TagClass RenderModelClass = new( "mode" );
	static readonly TagClass CameraTrackClass = new( "trak" );
	static readonly TagClass GlobalsClass = new( "matg" );
	static readonly TagClass CollisionDamageClass = new( "cddf" );
	static readonly TagClass SeatAccelerationClass = new( "sadt" );

	public static HavokVehicleDefinition Read( TagEntry vehicleTag, string variant = null )
	{
		if ( vehicleTag is not { Address: not 0 } || !vehicleTag.Is( VehicleClass ) )
			return null;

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
		var (body, hull) = ReadRigidBody( hlmt, render, activeVariant );
		var childTurrets = ReadChildTurrets( activeVariant, render );
		var isReach = vehicleTag.Cache.Game.Vehicles == Gen3Vehicles.Reach;
		var u = isReach ? ReadReachUnit( vehicleTag, markers, hlmt?.Animation ) : ReadHalo3Unit( vehicleTag, markers );
		var parentJoint = isReach ? ReadReachParentJoint( hlmt, render ) : null;

		return new HavokVehicleDefinition
		{
			Game = vehicleTag.Cache.Game.Ident,
			TagPath = TagPath( vehicleTag ),
			DisplayName = FormatDisplayName( vehicleTag.Path, resolvedVariant ),
			ModelPath = TagPath( obj.Model ),
			Variant = resolvedVariant,
			AnimationGraphPath = TagPath( hlmt?.Animation ),
			AimingScreen = ReadAimingScreen( hlmt?.Animation ),
			Kind = u.Kind,
			UnitFlags = u.UnitFlags,
			CausesCollisionDamage = u.CausesCollisionDamage,
			NoFrictionWithDriver = u.NoFrictionWithDriver,
			Mass = body.Mass,
			CenterOfMass = body.Center,
			InertiaDiagonal = body.Moments,
			InertiaRotation = body.Axes,
			LinearDamping = body.LinearDamping,
			AngularDamping = body.AngularDamping,
			HullShapes = hull,
			BoundingRadius = obj.BoundingRadius > 0f ? obj.BoundingRadius : 2f,
			AccelerationScale = u.AccelerationScale > 0f ? u.AccelerationScale : 1f,
			GroundFriction = u.GroundFriction,
			GroundDepth = u.GroundDepth,
			GroundDampFactor = u.GroundDampFactor,
			GroundMovingFriction = u.GroundMovingFriction,
			MinimumSlopeK = u.MinimumSlopeK,
			MaximumSlopeK = u.MaximumSlopeK,
			MaximumFrictionAcceleration = u.MaximumFrictionAcceleration,
			MaximumUpdatePeriod = u.MaximumUpdatePeriod,
			MaximumRemoteUpdatePeriod = u.MaximumRemoteUpdatePeriod,
			AntiGravityBankLift = u.AntiGravityBankLift,
			SteeringBankReactionScale = u.SteeringBankReactionScale,
			// Reach scales gravity by the tag's value as it stands (the Pelican's 0 floats it while powered).
			GravityScale = u.GravityScale > 0f || isReach ? u.GravityScale : 1f,
			PhysicsRadius = u.PhysicsRadius,
			MinFlipAngularVelocity = u.MinFlipAngularVelocity,
			MaxFlipAngularVelocity = u.MaxFlipAngularVelocity,
			DriverPowerupTime = u.DriverPowerupTime,
			DriverPowerdownTime = u.DriverPowerdownTime,
			GunnerPowerupTime = u.GunnerPowerupTime,
			GunnerPowerdownTime = u.GunnerPowerdownTime,
			UnitOpenTime = u.UnitOpenTime,
			UnitCloseTime = u.UnitCloseTime,
			AimingVelocityMax = u.AimingVelocityMax,
			AimingAccelerationMax = u.AimingAccelerationMax,
			CameraMarkerName = u.CameraMarkerName,
			DefaultCameraTrack = u.DefaultCameraTrack,
			Jeep = u.Jeep,
			Tank = u.Tank,
			Scout = u.Scout,
			Fighter = u.Fighter,
			Chopper = u.Chopper,
			Vtol = u.Vtol,
			Plane = u.Plane,
			Boost = u.Boost,
			EnergyBoost = u.EnergyBoost,
			ReachVtol = u.ReachVtol,
			SpaceFighter = u.SpaceFighter,
			SeatAcceleration = u.SeatAcceleration,
			EmpDisabledTime = u.EmpDisabledTime,
			IsReach = isReach,
			Tricks = u.Tricks,
			AntiGravityPoints = u.AntiGravityPoints,
			FrictionPoints = u.FrictionPoints,
			Seats = u.Seats,
			WeaponPaths = u.WeaponPaths,
			ChildTurrets = childTurrets,
			ParentJoint = parentJoint,
			Markers = markers,
			Attachments = ReadAttachments( vehicleTag.Data, vehicleTag.Cache.Game.Offsets.SoundPlacements ),
			Suspensions = ReadSuspensions( render, hlmt?.Animation ),
			Overlays = isReach ? ReadOverlays( render, hlmt?.Animation ) : [],
			BlendScreens = isReach ? ReadBlendScreens( render, hlmt?.Animation ) : [],
			SuspensionSoundPath = u.SuspensionSoundPath,
			CrashSoundPath = "",
			SpecialEffectPath = u.SpecialEffectPath,
			CollisionDamage = u.Collision.Own,
			BoostCollisionDamage = u.Collision.Boost,
			PlayerCollisionDamage = u.Collision.Player,
			DefaultCollisionDamage = u.Collision.Default,
			ReachCollisionDamage = u.ReachCollision.Own,
			ReachBoostCollisionDamage = u.ReachCollision.Boost,
			ReachPlayerCollisionDamage = u.ReachCollision.Player,
			ReachDefaultCollisionDamage = u.ReachCollision.Default,
			CollisionDamageUpperBound = u.Collision.UpperBound,
			MaterialEffectsPath = u.MaterialEffectsPath,
			SweetenerSize = u.SweetenerSize,
			DamageInfo = DestructiblePropReader.ReadDamageInfo( obj.Model ),
			RegionNames = render?.Regions.Select( r => r.Name ?? "" ).ToArray() ?? Array.Empty<string>(),
		};
	}

	// The fields each game lays out its own way: unit flags, seats, weapons, boost, vehicle physics and collision damage.
	sealed class UnitFields
	{
		public HavokVehicleKind Kind;
		public HavokUnitFlags UnitFlags;
		public bool CausesCollisionDamage, NoFrictionWithDriver;
		public float AccelerationScale, GroundFriction, GroundDepth, GroundDampFactor, GroundMovingFriction, MinimumSlopeK, MaximumSlopeK, MaximumFrictionAcceleration;
		public float MaximumUpdatePeriod, MaximumRemoteUpdatePeriod, AntiGravityBankLift, SteeringBankReactionScale, GravityScale, PhysicsRadius, MinFlipAngularVelocity, MaxFlipAngularVelocity;
		public float DriverPowerupTime, DriverPowerdownTime, GunnerPowerupTime, GunnerPowerdownTime, AimingVelocityMax, AimingAccelerationMax;
		public float UnitOpenTime, UnitCloseTime;
		public string CameraMarkerName = "";
		public IReadOnlyList<Vector3> DefaultCameraTrack = Array.Empty<Vector3>();
		public HumanJeepParams Jeep;
		public HumanTankParams Tank;
		public AlienScoutParams Scout;
		public AlienFighterParams Fighter;
		public ChopperParams Chopper;
		public VtolParams Vtol;
		public HumanPlaneParams Plane;
		public HavokBoostParams Boost;
		public HavokEnergyBoostParams EnergyBoost;
		public ReachVtolParams ReachVtol;
		public SpaceFighterParams SpaceFighter;
		public SeatAccelerationDefinition SeatAcceleration;
		public float EmpDisabledTime;
		public IReadOnlyList<HavokTrickDefinition> Tricks = Array.Empty<HavokTrickDefinition>();
		public IReadOnlyList<HavokAntiGravityPointDefinition> AntiGravityPoints = Array.Empty<HavokAntiGravityPointDefinition>();
		public IReadOnlyList<HavokFrictionPointDefinition> FrictionPoints = Array.Empty<HavokFrictionPointDefinition>();
		public IReadOnlyList<HavokSeatDefinition> Seats = Array.Empty<HavokSeatDefinition>();
		public IReadOnlyList<string> WeaponPaths = Array.Empty<string>();
		public string SuspensionSoundPath = "", SpecialEffectPath = "", MaterialEffectsPath = "";
		public int SweetenerSize;
		public (CollisionDamageDefinition Own, CollisionDamageDefinition? Boost, CollisionDamageDefinition Player, CollisionDamageDefinition Default, float UpperBound) Collision;
		public (ReachCollisionDamageDefinition Own, ReachCollisionDamageDefinition Boost, ReachCollisionDamageDefinition Player, ReachCollisionDamageDefinition Default) ReachCollision;
	}

	static UnitFields ReadHalo3Unit( TagEntry vehicleTag, IReadOnlyList<HavokMarkerPose> markers )
	{
		var data = vehicleTag.Data;
		var at = vehicleTag.Cache.Game.Offsets.Object;
		var unitFlags = MapUnitFlags( data.U32( at.Unit( 0xF8 ) ) );
		var vehFlags = data.U32( at.Unit( 0x2BC ) );

		var cameraMarkerName = data.StringId( at.Unit( 0x114 ) ) ?? "";
		var defaultCameraTrack = ReadCameraTrack( data.Block( at.Unit( 0x128 ), 0x10 ) );
		var defaultHudPath = ReadFirstRefPath( data.Block( at.Unit( 0x22C ), 0x10 ) );
		var (driverUp, driverDown, gunnerUp, gunnerDown) = ReadPoweredSeats( data.Block( at.Unit( 0x240 ), 0x8 ) );

		var boostPeakPower = data.F32( at.Unit( 0x288 ) );
		var frictionPoints = ReadFrictionPoints( data, at, markers );
		var hasEBrake = frictionPoints.Any( p => (p.Flags & HavokFrictionPointFlags.AttachedToEBrake) != 0 );
		var (kind, jeep, tank, scout, fighter, chopper, vtol, plane) = ReadPhysicsType( data, at, markers, hasEBrake );
		var (minSlopeK, maxSlopeK) = ReadSlopeBounds( data.F32( at.Unit( 0x34C ) ), data.F32( at.Unit( 0x350 ) ) );

		return new UnitFields
		{
			Kind = kind,
			UnitFlags = unitFlags,
			CausesCollisionDamage = (vehFlags & (1u << 10)) != 0,
			NoFrictionWithDriver = (vehFlags & (1u << 0)) != 0,
			AccelerationScale = data.F32( 0x14 ),
			GroundFriction = data.F32( at.Unit( 0x33C ) ),
			GroundDepth = data.F32( at.Unit( 0x340 ) ),
			GroundDampFactor = data.F32( at.Unit( 0x344 ) ),
			GroundMovingFriction = data.F32( at.Unit( 0x348 ) ),
			MinimumSlopeK = minSlopeK,
			MaximumSlopeK = maxSlopeK,
			MaximumFrictionAcceleration = data.F32( at.Unit( 0x354 ) ),
			MaximumUpdatePeriod = data.F32( at.Unit( 0x36C ) ),
			MaximumRemoteUpdatePeriod = data.F32( at.Unit( 0x370 ) ),
			AntiGravityBankLift = data.F32( at.Unit( 0x358 ) ),
			SteeringBankReactionScale = data.F32( at.Unit( 0x35C ) ),
			GravityScale = data.F32( at.Unit( 0x360 ) ),
			PhysicsRadius = data.F32( at.Unit( 0x364 ) ),
			MinFlipAngularVelocity = data.F32( at.Unit( 0x39C ) ),
			MaxFlipAngularVelocity = data.F32( at.Unit( 0x3A0 ) ),
			DriverPowerupTime = driverUp,
			DriverPowerdownTime = driverDown,
			GunnerPowerupTime = gunnerUp,
			GunnerPowerdownTime = gunnerDown,
			AimingVelocityMax = data.F32( at.Unit( 0x188 ) ),
			AimingAccelerationMax = data.F32( at.Unit( 0x18C ) ),
			CameraMarkerName = cameraMarkerName,
			DefaultCameraTrack = defaultCameraTrack,
			Jeep = jeep,
			Tank = tank,
			Scout = scout,
			Fighter = fighter,
			Chopper = chopper,
			Vtol = vtol,
			Plane = plane,
			Boost = new HavokBoostParams(
				Enabled: (unitFlags & HavokUnitFlags.UnitHasBoost) != 0 || boostPeakPower > 0f,
				PeakPower: boostPeakPower,
				RisePower: data.F32( at.Unit( 0x28C ) ),
				PeakTime: data.F32( at.Unit( 0x290 ) ),
				FallPower: data.F32( at.Unit( 0x294 ) ),
				DeadTime: data.F32( at.Unit( 0x298 ) ) ),
			AntiGravityPoints = ReadAntiGravityPoints( data, at, markers ),
			FrictionPoints = frictionPoints,
			Seats = ReadSeats( data, at, cameraMarkerName, defaultCameraTrack, defaultHudPath ),
			WeaponPaths = ReadWeapons( data.Block( at.Unit( 0x24C ), 0x10 ) ),
			SuspensionSoundPath = TagPath( data.Reference( at.Unit( 0x3BC ) ) ),
			SpecialEffectPath = TagPath( data.Reference( at.Unit( 0x3CC ) ) ),
			MaterialEffectsPath = TagPath( data.Reference( 0x80 ) ),
			SweetenerSize = data.U8( 0x1A ),
			Collision = ReadCollisionDamage( vehicleTag, data ),
		};
	}

	// The object's cddf (+0x54) and boost cddf (+0x278), and the multiplayer biped's, each resolved against the globals' default cddf (+0x4FC); the globals' collision damage effect (+0x4EC) gives the upper bound. Offsets are Halo 3's.
	static (CollisionDamageDefinition Own, CollisionDamageDefinition? Boost, CollisionDamageDefinition Player, CollisionDamageDefinition Default, float UpperBound) ReadCollisionDamage( TagEntry vehicleTag, TagView data )
	{
		var matg = vehicleTag.Cache.Tags.FirstOrDefault( t => t.Address != 0 && t.Class == GlobalsClass );
		var globals = matg?.Data ?? default;
		var g = vehicleTag.Cache.Game.Offsets.Globals;
		var defaults = matg is null ? default : Cddf( globals.Reference( g.Move( 0x4FC ) ) ) ?? default;
		var effect = matg is null ? null : globals.Reference( g.Move( 0x4EC ) );
		var upper = effect is { Address: not 0 } ? MathF.Max( effect.Data.F32( 0x20 ), effect.Data.F32( 0x24 ) ) : 100f;
		var biped = matg is null ? null : globals.Block( g.Move( 0x440 ), 0x5C ).Select( r => r.Reference( 0x28 ) ).FirstOrDefault( u => u is { Address: not 0 } );
		var player = (biped is not null ? Cddf( biped.Data.Reference( 0x54 ) ) : null) ?? default;
		return ((Cddf( data.Reference( 0x54 ) ) ?? default).Resolve( defaults ), Cddf( data.Reference( vehicleTag.Cache.Game.Offsets.Object.Unit( 0x278 ) ) )?.Resolve( defaults ), player.Resolve( defaults ), defaults, upper);
	}

	static CollisionDamageDefinition? Cddf( TagEntry tag )
	{
		if ( tag is not { Address: not 0 } || tag.Class != CollisionDamageClass ) return null;
		Span<float> values = stackalloc float[10];
		for ( var i = 0; i < values.Length; i++ ) values[i] = tag.Data.F32( i * 4 );
		return CollisionDamageDefinition.FromFloats( values );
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

	// The chassis body with every body rigidly constrained to it (the Warthog's bumper), and those bodies' solid shapes, in model space.
	// The physics bodies follow the variant's permutation of each region (the Banshee's default variant flies the r_rudder "base" body, not the region's first).
	static (VehicleMass Mass, IReadOnlyList<HavokHullShape> Hull) ReadRigidBody( ObjectModel hlmt, RenderModelTag render, ObjectModel.Variant variant )
	{
		var fallback = new VehicleMass( 1000f, Vector3.Zero, new Vector3( 500f ), Quaternion.Identity, 0f, 0f, [] );
		if ( hlmt?.PhysicsModel is not { Address: not 0 } phmoTag || PhysicsModelTag.For( phmoTag ) is not { } phmo )
			return (fallback, []);
		var permutations = variant?.Regions.Where( r => r.Permutations.Count > 0 ).GroupBy( r => r.Name ).ToDictionary( g => g.Key, g => g.First().Permutations[0].Name );
		var plan = PhysicsModelPlan.For( phmo, render, permutations );
		var places = plan.Bodies.Select( b => Place( phmo, b ) ).ToList();
		var parts = new List<VehicleMassPart>();
		for ( var i = 0; i < plan.Bodies.Count; i++ )
		{
			var b = plan.Bodies[i];
			var (at, turn) = places[i];
			parts.Add( new VehicleMassPart( i, b.Motion is not (PhysicsMotion.Keyframed or PhysicsMotion.Fixed), b.Mass,
				at + Vector3.Transform( b.CenterOfMass, turn ), b.Inertia, SafeNormalize( turn * b.InertiaRotation ),
				b.LinearDamping, b.AngularDamping, b.Motion is PhysicsMotion.Box or PhysicsMotion.StabilizedBox ) );
		}
		var links = plan.Joints.Where( j => j.Rigid && j.BodyA >= 0 && j.BodyB >= 0 ).Select( j => (j.BodyA, j.BodyB) );
		if ( VehicleMassProperties.Merge( parts, links ) is not { } merged )
			return (fallback with { Mass = phmo.Mass > 0f ? phmo.Mass : 1000f }, []);

		var hull = new List<HavokHullShape>();
		foreach ( var index in merged.Parts )
		{
			var b = plan.Bodies[index];
			var (at, turn) = places[index];
			foreach ( var shape in b.Shapes )
				if ( HullShape( shape ) is { } placed ) hull.Add( placed.Placed( at, SafeNormalize( turn ) ) );
		}
		return (IsPositiveFinite( merged.Moments ) ? merged : merged with { Moments = new Vector3( 500f ) }, hull);
	}

	// Bodies on node -1 are stored in model space; the plan hangs them on node 0, whose default pose must not move them.
	static (Vector3 Position, Quaternion Rotation) Place( PhysicsModelTag phmo, PhysicsPlanBody body ) =>
		body.RigidBodies.All( i => i >= 0 && i < phmo.RigidBodies.Count && phmo.RigidBodies[i].Node < 0 )
			? (Vector3.Zero, Quaternion.Identity)
			: (body.BindPosition, body.BindRotation);

	static HavokHullShape HullShape( PhysicsSolidShape s ) => s.Kind switch
	{
		PhysicsPhantomShapeKind.Sphere => HavokHullShape.Sphere( s.Center, s.Radius, s.Friction, s.Restitution, s.Material ),
		PhysicsPhantomShapeKind.Pill => HavokHullShape.Capsule( s.Bottom, s.Top, s.Radius, s.Friction, s.Restitution, s.Material ),
		PhysicsPhantomShapeKind.Box => HavokHullShape.Box( s.Center, SafeNormalize( s.Rotation ), s.HalfExtents, s.Radius, s.Friction, s.Restitution, s.Material ),
		PhysicsPhantomShapeKind.Hull when s.Points.Count >= 4 => HavokHullShape.ConvexHull( s.Points, s.Radius, s.Friction, s.Restitution, s.Material ),
		_ => null,
	};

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
				frame.Rotation,
				childTag.Cache.Game.Vehicles == Gen3Vehicles.Reach ? attached.ChildVariant ?? "" : "",
				attached.DamageSectionIndex ) );
		}

		return result;
	}

	static (float DriverUp, float DriverDown, float GunnerUp, float GunnerDown) ReadPoweredSeats( IReadOnlyList<TagView> block )
	{
		var driverUp = block.Count > 0 ? block[0].F32( 0x0 ) : 0.5f;
		var driverDown = block.Count > 0 ? block[0].F32( 0x4 ) : 0.5f;
		var gunnerUp = block.Count > 1 ? block[1].F32( 0x0 ) : 0.5f;
		var gunnerDown = block.Count > 1 ? block[1].F32( 0x4 ) : 0.5f;
		return (driverUp, driverDown, gunnerUp, gunnerDown);
	}

	static List<string> ReadWeapons( IReadOnlyList<TagView> block )
	{
		var list = new List<string>();
		foreach ( var w in block )
		{
			var path = TagPath( w.Reference( 0x0 ) );
			if ( !string.IsNullOrEmpty( path ) )
				list.Add( path );
		}
		return list;
	}

	static List<HavokSeatDefinition> ReadSeats( TagView data, ObjectOffsets at, string unitCameraMarker, IReadOnlyList<Vector3> defaultTrack, string defaultHud )
	{
		var block = data.Block( at.Unit( 0x258 ), 0xD4 );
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
				EntryConeAngle: s.F32( 0xC0 ),
				EntryFacingAngle: s.F32( 0xC4 ),
				MaximumRelativeVelocity: s.F32( 0xC8 ),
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

	static List<HavokVehicleAttachmentDefinition> ReadAttachments( TagView data, SoundPlacementsOffsets o )
	{
		var result = new List<HavokVehicleAttachmentDefinition>();
		foreach ( var a in data.Block( o.AttachmentsBlock, o.AttachmentSize ) )
		{
			var typeTag = a.Reference( o.AttachmentType );
			if ( typeTag is not { Address: not 0 } || string.IsNullOrEmpty( typeTag.Path ) )
				continue;

			result.Add( new HavokVehicleAttachmentDefinition(
				TagPath: TagPath( typeTag ),
				Kind: typeTag.Class.ToString().TrimEnd(),
				MarkerName: a.StringId( o.AttachmentMarker ) ?? "",
				PrimaryScale: a.StringId( o.AttachmentPrimaryScale ) ?? "",
				SecondaryScale: a.StringId( o.AttachmentSecondaryScale ) ?? "" ) );
		}
		return result;
	}

	static List<HavokAntiGravityPointDefinition> ReadAntiGravityPoints( TagView data, ObjectOffsets at, IReadOnlyList<HavokMarkerPose> markers )
	{
		var block = data.Block( at.Unit( 0x374 ), 0x4C );
		var result = new List<HavokAntiGravityPointDefinition>( block.Count );
		foreach ( var p in block )
		{
			var marker = FindMarker( markers, p.StringId( 0x0 ) ?? "" );
			result.Add( new HavokAntiGravityPointDefinition(
				MarkerName: marker.Name,
				LocalPosition: marker.Position,
				LocalRotation: marker.Rotation,
				Strength: p.F32( 0x8 ),
				Offset: p.F32( 0xC ),
				Height: p.F32( 0x10 ),
				DampFactor: p.F32( 0x14 ),
				NormalK1: p.F32( 0x18 ),
				NormalK0: p.F32( 0x1C ),
				Radius: p.F32( 0x20 ),
				NodeIndex: marker.NodeIndex,
				GetsDamageFromRegion: (p.U32( 0x4 ) & 1) != 0,
				DamageRegionIndex: p.I16( 0x32 ),
				DamageStateErrors: [p.F32( 0x38 ), p.F32( 0x3C ), p.F32( 0x40 ), p.F32( 0x44 ), p.F32( 0x48 )] ) );
		}
		return result;
	}

	// Halo multiplies friction by the raw fraction of total mass (7/7/6/6 on the Warthog), so it is kept as stored.
	static List<HavokFrictionPointDefinition> ReadFrictionPoints( TagView data, ObjectOffsets at, IReadOnlyList<HavokMarkerPose> markers )
	{
		var block = data.Block( at.Unit( 0x380 ), 0x4C );
		var result = new List<HavokFrictionPointDefinition>( block.Count );
		foreach ( var p in block )
		{
			var marker = FindMarker( markers, p.StringId( 0x0 ) ?? "" );
			result.Add( new HavokFrictionPointDefinition(
				MarkerName: marker.Name,
				LocalPosition: marker.Position,
				LocalRotation: marker.Rotation,
				Flags: (HavokFrictionPointFlags)p.U32( 0x4 ),
				FractionOfTotalMass: p.F32( 0x8 ),
				Radius: p.F32( 0xC ),
				DamagedRadius: p.F32( 0x10 ),
				FrictionType: (HavokFrictionPointKind)p.U16( 0x14 ),
				MovingFrictionVelocityDiff: p.F32( 0x18 ),
				EBrakeMovingFriction: p.F32( 0x1C ),
				EBrakeFriction: p.F32( 0x20 ),
				EBrakeMovingFrictionVelocityDiff: p.F32( 0x24 ),
				CollisionMaterial: p.StringId( 0x3C ) ?? "",
				DestroyedState: p.I16( 0x42 ),
				DamageRegionIndex: p.I16( 0x48 ) ) );
		}
		return result;
	}

	static (HavokVehicleKind Kind, HumanJeepParams Jeep, HumanTankParams Tank, AlienScoutParams Scout,
		AlienFighterParams Fighter, ChopperParams Chopper, VtolParams Vtol, HumanPlaneParams Plane) ReadPhysicsType(
			TagView data, ObjectOffsets at, IReadOnlyList<HavokMarkerPose> markers, bool hasEBrake )
	{
		if ( data.Block( at.Unit( 0x2CC ), 0x40 ) is { Count: > 0 } jeepBlock )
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

		if ( data.Block( at.Unit( 0x2C0 ), 0x58 ) is { Count: > 0 } tankBlock )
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

		if ( data.Block( at.Unit( 0x2E4 ), 0x70 ) is { Count: > 0 } scoutBlock )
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
				SpecificKind: (AlienScoutSpecificKind)b.U8( 0x28 ),
				DragCoefficient: b.F32( 0x2C ),
				ConstantDeceleration: b.F32( 0x30 ),
				TurningScale: b.F32( 0x34 ),
				EngineFunctionMinimum: b.F32( 0x3C ),
				EngineFunctionMaximum: b.F32( 0x40 ),
				EngineFunctionResponse: b.F32( 0x44 ),
				EngineFunctionSpeedScale: b.F32( 0x48 ),
				ContrailFunctionMinimum: b.F32( 0x50 ),
				ContrailFunctionMaximum: b.F32( 0x54 ),
				ContrailFunctionResponse: b.F32( 0x58 ),
				ContrailFunctionSpeedScale: b.F32( 0x5C ) );
			return (HavokVehicleKind.AlienScout, null, null, scout, null, null, null, null);
		}

		if ( data.Block( at.Unit( 0x2F0 ), 0x64 ) is { Count: > 0 } fighterBlock )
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

		if ( data.Block( at.Unit( 0x320 ), 0x70 ) is { Count: > 0 } chopperBlock )
		{
			var b = chopperBlock[0];
			var chopper = new ChopperParams(
				Steering: new SteeringControlDefinition( b.F32( 0x0 ), b.F32( 0x4 ) ),
				Turning: new TurningControlDefinition( b.F32( 0x8 ), b.F32( 0xC ), b.F32( 0x10 ) ),
				Engine: ReadEngine( b, 0x14, 0x18, 0x1C, 0x28 ),
				WheelCircumference: b.F32( 0x38 ),
				RotationMarker: b.StringId( 0x3C ) ?? "",
				LateralForceScale: b.F32( 0x40 ),
				LateralAcceleration: b.F32( 0x44 ),
				MaximumLateralVelocity: b.F32( 0x48 ),
				LateralAccelerationExponent: b.F32( 0x4C ),
				LateralSlipVelocity: b.F32( 0x50 ),
				LateralSlipExponent: b.F32( 0x54 ),
				ForwardSlipVelocity: b.F32( 0x58 ),
				ForwardSlipExponent: b.F32( 0x5C ),
				MinimumRadiusScale: b.F32( 0x60 ),
				SteeringResponseRate: b.F32( 0x64 ),
				WheelAcceleration: b.F32( 0x68 ),
				Damping: b.F32( 0x6C ) );
			return (HavokVehicleKind.Chopper, null, null, null, null, chopper, null, null);
		}

		if ( data.Block( at.Unit( 0x314 ), 0x74 ) is { Count: > 0 } vtolBlock )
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
				LiftAngle: b.F32( 0x18 ),
				LiftDeadAngle: b.F32( 0x1C ),
				DropAngle: b.F32( 0x20 ),
				DropDeadAngle: b.F32( 0x24 ),
				AltitudeRange: b.F32( 0x28 ),
				ActiveAltitudeRange: b.F32( 0x2C ),
				MinimumAcceleration: b.F32( 0x30 ),
				MaximumAcceleration: b.F32( 0x34 ),
				TurnAcceleration: b.F32( 0x38 ),
				TurnScale: b.F32( 0x3C ),
				Damping: b.F32( 0x40 ),
				LateralAcceleration: b.F32( 0x44 ),
				ForwardAcceleration: b.F32( 0x48 ),
				MarkerOffset: b.F32( 0x4C ),
				Drag: b.F32( 0x50 ),
				ConstantDrag: b.F32( 0x54 ),
				UprightExponent: b.F32( 0x58 ),
				UprightScale: b.F32( 0x5C ),
				UprightAcceleration: b.F32( 0x60 ),
				MaximumLiftAngleAcceleration: b.F32( 0x64 ),
				MaximumBoostedLiftAngleAcceleration: b.F32( 0x68 ),
				MinimumRotorSpeed: b.F32( 0x6C ),
				MaximumRotorSpeed: b.F32( 0x70 ) );
			return (HavokVehicleKind.Vtol, null, null, null, null, null, vtol, null);
		}

		if ( data.Block( at.Unit( 0x2D8 ), 0x4C ) is { Count: > 0 } planeBlock )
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

	static HavokMarkerPose FindMarker( IReadOnlyList<HavokMarkerPose> markers, string name )
	{
		for ( var i = 0; i < markers.Count; i++ )
		{
			if ( !string.IsNullOrEmpty( name ) && string.Equals( markers[i].Name, name, StringComparison.OrdinalIgnoreCase ) )
				return markers[i];
		}
		return new HavokMarkerPose( name, -1, Vector3.Zero, Quaternion.Identity );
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

	// The blend screen of the graph's aim animation (<mode>:<class>:aim_still_up), the primary aiming screen the unit's aiming vector is clipped to.
	static VehicleAimingScreen? ReadAimingScreen( TagEntry graphTag )
	{
		if ( graphTag is not { Address: not 0 } || graphTag.Class != AnimationGraphTag.Class ) return null;
		var graph = new AnimationGraphTag( graphTag );
		var animation = graph.Animations.FirstOrDefault( a => a.Name.EndsWith( ":aim_still_up", StringComparison.Ordinal ) && a.BlendScreen >= 0 && a.BlendScreen < graph.BlendScreens.Count );
		if ( animation is null ) return null;
		var bounds = graph.BlendScreens[animation.BlendScreen].Bounds;
		return new VehicleAimingScreen( bounds.MinYaw, bounds.MaxYaw, bounds.MinPitch, bounds.MaxPitch );
	}

	// The graph's vehicle suspension entries with the frames of the nodes each animation moves.
	static HavokSuspensionDefinition[] ReadSuspensions( RenderModelTag render, TagEntry graphTag )
	{
		if ( render is null || graphTag is not { Address: not 0 } || graphTag.Class != AnimationGraphTag.Class ) return [];
		var set = ModelAnimationSet.For( render, new AnimationGraphTag( graphTag ) );
		var defaults = set.DefaultPose();
		var names = render.Nodes.Select( n => n.Name ?? "" ).ToArray();
		return set.Graph.VehicleSuspension.Select( e =>
		{
			var animation = set.Resolve( e.Animation );
			IReadOnlyList<HavokSuspensionTrack> tracks = [];
			try
			{
				if ( animation is not null ) tracks = VehicleSuspensionTracks.Tracks( defaults, names, animation.Animation.FrameCount, f => set.LocalPose( animation, f ) );
			}
			catch ( Exception )
			{
				// Stripped from this map's copy, or data that doesn't decode: the wheel stays in its default pose.
			}
			return new HavokSuspensionDefinition( animation?.Name ?? e.Label, e.Marker, e.Region, e.MassPointOffset, e.FullExtensionGroundDepth, e.FullCompressionGroundDepth,
				e.DestroyedMassPointOffset, e.DestroyedFullExtensionGroundDepth, e.DestroyedFullCompressionGroundDepth, tracks );
		} ).ToArray();
	}

	// The graph's object overlays, each moved node's frames as changes from the default pose; on Reach also its looping idle, skipping overlays the suspension entries already play.
	static HavokOverlayDefinition[] ReadOverlays( RenderModelTag render, TagEntry graphTag )
	{
		if ( render is null || graphTag is not { Address: not 0 } || graphTag.Class != AnimationGraphTag.Class ) return [];
		var set = ModelAnimationSet.For( render, new AnimationGraphTag( graphTag ) );
		var defaults = set.DefaultPose();
		var names = render.Nodes.Select( n => n.Name ?? "" ).ToArray();
		var suspensions = set.Graph.VehicleSuspension.Select( e => set.Resolve( e.Animation )?.Name ).Where( n => n is not null ).ToHashSet();
		var overlays = new List<HavokOverlayDefinition>();
		foreach ( var o in set.Graph.ObjectOverlays )
		{
			var animation = set.Resolve( o.Animation );
			if ( animation is null || suspensions.Contains( animation.Name ) || OverlayTracks( set, defaults, names, animation ) is not { Count: > 0 } deltas ) continue;
			overlays.Add( new HavokOverlayDefinition( o.Label, o.FunctionControls == 0 ? o.Function : "", o.PlaybackSpeedFunction ?? "",
				o.BlendWeightFunction ?? (o.FunctionControls == 1 ? o.Function : ""),
				animation.Animation.FrameCount, deltas ) );
		}
		if ( set.FindLabel( "any", "any", "any", "idle" ) is { } idle && idle.Animation.FrameCount > 1 && OverlayTracks( set, defaults, names, idle ) is { Count: > 0 } idleDeltas )
			overlays.Add( new HavokOverlayDefinition( "idle", "", "", "", idle.Animation.FrameCount, idleDeltas ) );
		return overlays.ToArray();
	}

	// Reach's blend screens (steering, throttle, aiming, acceleration) with their pose meshes and interpolation rates.
	static HavokBlendScreenDefinition[] ReadBlendScreens( RenderModelTag render, TagEntry graphTag )
	{
		if ( render is null || graphTag is not { Address: not 0 } || graphTag.Class != AnimationGraphTag.Class ) return [];
		var set = ModelAnimationSet.For( render, new AnimationGraphTag( graphTag ) );
		var defaults = set.DefaultPose();
		var names = render.Nodes.Select( n => n.Name ?? "" ).ToArray();
		var screens = new List<HavokBlendScreenDefinition>();
		foreach ( var b in set.Graph.NewBlendScreens )
		{
			var yaw = (HavokBlendSource)b.YawSource;
			var pitch = (HavokBlendSource)b.PitchSource;
			var animation = set.Resolve( b.Animation );
			if ( animation is null ) continue;
			PoseOverlayMesh mesh;
			try
			{
				mesh = animation.Animation.Decode().PoseOverlay;
			}
			catch ( Exception )
			{
				continue;
			}
			if ( mesh is not { Points.Length: > 0, Indices.Length: > 0 } || OverlayTracks( set, defaults, names, animation ) is not { Count: > 0 } deltas ) continue;
			var curve = b.WeightFunctionIndex >= 0 && b.WeightFunctionIndex < set.Graph.GraphFunctions.Count ? new Gen3Function( set.Graph.GraphFunctions[b.WeightFunctionIndex] ) : Gen3Function.Empty;
			screens.Add( new HavokBlendScreenDefinition( b.Label, yaw, pitch, b.YawFunction, b.PitchFunction, b.WeightSource, b.WeightFunction, curve,
				mesh.Type, mesh.Points, mesh.Indices, animation.Animation.FrameCount, deltas, b.InterpolationRate is >= 0f and <= 1f ? b.InterpolationRate : 0f ) );
		}
		return screens.ToArray();
	}

	// Each node an animation moves, its frames as changes from the default pose; null when it doesn't decode.
	static List<HavokSuspensionTrack> OverlayTracks( ModelAnimationSet set, Blam.Halo1.Tags.NodePose[] defaults, string[] names, RenderModelAnimation animation )
	{
		IReadOnlyList<HavokSuspensionTrack> tracks;
		try
		{
			tracks = VehicleSuspensionTracks.Tracks( defaults, names, animation.Animation.FrameCount, f => set.LocalPose( animation, f ) );
		}
		catch ( Exception )
		{
			return null;
		}
		return tracks.Select( t => new HavokSuspensionTrack( t.NodeIndex, t.NodeName,
			t.Translations.Select( v => v - defaults[t.NodeIndex].Translation ).ToArray(),
			t.Rotations.Select( r => Quaternion.Normalize( Quaternion.Inverse( defaults[t.NodeIndex].Rotation ) * r ) ).ToArray() ) ).ToList();
	}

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
