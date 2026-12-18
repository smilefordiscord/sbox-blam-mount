using System;
using System.Collections.Generic;
using System.Linq;
using Blam.Halo2.TagData;
using Blam.Halo2.Tags;
using Blam.Vehicles;

namespace Blam.Halo2;

using Quaternion = System.Numerics.Quaternion;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

public static class VehicleReader
{
	static readonly TagClass Vehicle = new( "vehi" );
	static readonly TagClass CameraTrack = new( "trak" );
	static readonly TagClass Globals = new( "matg" );

	// Keep the cache with the address. A reference from a level may land in shared.map.
	readonly struct Fields( CacheFile cache, uint address, TagStruct layout )
	{
		public float Float( string name ) => cache.TagData.F32( address + layout[name] );
		public short Enum( string name ) => cache.TagData.I16( address + layout[name] );
		public uint Flags( string name ) => cache.TagData.U32( address + layout[name] );
		public string Id( string name ) => cache.GetString( cache.TagData.U32( address + layout[name] ) ) ?? "";
		public Vector2 Bounds( string name ) => cache.TagData.Vec2( address + layout[name] );
		public TagEntry Reference( string name ) => cache.GetTagReference( address + layout[name] );

		public IEnumerable<Fields> Block( string name )
		{
			var element = layout.Element( name );
			foreach ( var at in cache.TagData.Elements( address + layout[name], element.Size ) )
				yield return new Fields( cache, at, element );
		}

		// Only the flat vehicle steering and gun fields are in degrees. Unit and seat angles are radians.
		public float Radians( string name ) => Float( name ) * (MathF.PI / 180f);
	}

	public static HavokVehicleDefinition Read( TagEntry vehicleTag, string variant = null )
	{
		if ( vehicleTag is not { Address: not 0 } || vehicleTag.Class != Vehicle )
			return null;

		var v = new Fields( vehicleTag.Cache, vehicleTag.Address, TagLayouts.Vehicle );
		var obj = new ObjectTag( vehicleTag );
		var model = obj.Model is { Address: not 0 } hlmt && hlmt.Class == ModelTag.Class ? new ModelTag( hlmt ) : null;
		var render = model?.RenderModel is { Address: not 0 } mode && mode.Class == RenderModelTag.Class ? new RenderModelTag( mode ) : null;
		var selected = model?.FindVariant( variant ?? obj.DefaultVariant );
		var markers = Markers( render );
		var (body, hull) = RigidBody( model, selected );
		var kind = v.Enum( "type" ) switch
		{
			0 => HavokVehicleKind.HumanTank,
			1 => HavokVehicleKind.HumanJeep,
			3 => HavokVehicleKind.HumanPlane,
			4 => HavokVehicleKind.AlienScout,
			5 => HavokVehicleKind.AlienFighter,
			6 => HavokVehicleKind.Turret,
			var type => throw new NotSupportedException( $"Unsupported Halo 2 vehicle type {type} on {vehicleTag}." ),
		};

		var flags = v.Flags( "vehicle flags" );
		var unitFlags = (HavokUnitFlags)v.Flags( "unit flags" );
		var powered = v.Block( "powered seats" ).ToArray();
		var camera = v.Id( "camera marker name" );
		var track = Track( v );
		var hud = Hud( v, "new hud interfaces" );
		var steering = new SteeringControlDefinition( v.Radians( "overdampen cusp angle" ), v.Float( "overdampen exponent" ) );
		var turning = new TurningControlDefinition( v.Radians( "maximum left turn" ), v.Radians( "maximum right turn (negative)" ), v.Radians( "turn rate" ) );
		var gravity = v.Float( "gravity scale" );
		var aimSpeed = v.Float( "aiming velocity maximum" );
		var aimAcceleration = v.Float( "aiming acceleration maximum" );
		var collision = CollisionDamage( vehicleTag, v.Float( "apply collision damage scale" ) );

		return new HavokVehicleDefinition
		{
			Game = "halo2",
			TagPath = TagPath( vehicleTag ),
			DisplayName = DisplayName( vehicleTag.Path, selected?.Name ),
			ModelPath = TagPath( obj.Model ),
			Variant = selected?.Name ?? "",
			AnimationGraphPath = TagPath( model?.Animations ),
			Kind = kind,
			UnitFlags = unitFlags,
			CausesCollisionDamage = (flags & (1 << 7)) != 0,
			NoFrictionWithDriver = (flags & (1 << 19)) != 0,

			Mass = body.Mass,
			CenterOfMass = body.Center,
			InertiaDiagonal = body.Moments,
			InertiaRotation = body.Axes,
			LinearDamping = body.LinearDamping,
			AngularDamping = body.AngularDamping,
			HullShapes = hull,
			BoundingRadius = obj.BoundingRadius,
			AccelerationScale = v.Float( "acceleration scale" ),

			GroundFriction = v.Float( "ground friction" ),
			GroundDepth = v.Float( "ground depth" ),
			GroundDampFactor = v.Float( "ground damp factor" ),
			GroundMovingFriction = v.Float( "ground moving friction" ),
			// MCC has already converted both slope limits to normal.z.
			MinimumSlopeK = v.Float( "ground maximum slope 1" ),
			MaximumSlopeK = v.Float( "ground maximum slope 0" ),
			AntiGravityBankLift = v.Float( "anti gravity bank lift" ),
			SteeringBankReactionScale = v.Float( "steering bank reaction scale" ),
			GravityScale = gravity == 0f ? 1f : gravity,
			PhysicsRadius = v.Float( "physics radius" ),
			MinFlipAngularVelocity = v.Float( "minimum flipping angular velocity" ),
			MaxFlipAngularVelocity = v.Float( "maximum flipping angular velocity" ),

			DriverPowerupTime = powered.Length > 0 ? powered[0].Float( "driver powerup time" ) : 0.5f,
			DriverPowerdownTime = powered.Length > 0 ? powered[0].Float( "driver powerdown time" ) : 0.5f,
			GunnerPowerupTime = powered.Length > 1 ? powered[1].Float( "driver powerup time" ) : 0.5f,
			GunnerPowerdownTime = powered.Length > 1 ? powered[1].Float( "driver powerdown time" ) : 0.5f,
			// Zero (the Ghost) means Halo aims instantly.
			AimingVelocityMax = aimSpeed,
			AimingAccelerationMax = aimAcceleration,
			CameraMarkerName = camera,
			DefaultCameraTrack = track,

			Jeep = kind == HavokVehicleKind.HumanJeep ? new( steering, turning, Engine( v ), v.Float( "wheel circumference" ), GravityAdjust, (flags & (1 << 17)) != 0 ) : null,
			Tank = kind == HavokVehicleKind.HumanTank ? Tank( v ) : null,
			Scout = kind == HavokVehicleKind.AlienScout ? Scout( v, steering ) : null,
			Fighter = kind == HavokVehicleKind.AlienFighter ? Fighter( v, steering, turning ) : null,
			Plane = kind == HavokVehicleKind.HumanPlane ? Plane( v ) : null,
			Boost = new( (unitFlags & HavokUnitFlags.UnitHasBoost) != 0, v.Float( "boost peak power" ), v.Float( "boost rise power" ),
				v.Float( "boost peak time" ), v.Float( "boost fall power" ), v.Float( "boost dead time" ) ),

			AntiGravityPoints = v.Block( "anti gravity points" ).Select( p => AntiGravityPoint( p, Contact( p, markers ) ) ).ToArray(),
			FrictionPoints = FrictionPoints( v, markers ),
			Seats = v.Block( "seats" ).Select( (s, i) => Seat( s, i, camera, track, hud ) ).ToArray(),
			WeaponPaths = obj.UnitWeapons.Select( TagPath ).ToArray(),
			ChildTurrets = Turrets( vehicleTag, selected ),
			Markers = markers,
			Attachments = Attachments( v ).ToArray(),
			Suspensions = Suspensions( render, model ),
			SuspensionSoundPath = TagPath( v.Reference( "suspension sound" ) ),
			CrashSoundPath = TagPath( v.Reference( "crash sound" ) ),
			SpecialEffectPath = TagPath( v.Reference( "special effect" ) ),
			CollisionDamage = collision.Own,
			PlayerCollisionDamage = collision.Player,
			DefaultCollisionDamage = collision.Player,
			CollisionDamageUpperBound = collision.UpperBound,
			MaterialEffectsPath = TagPath( v.Reference( "material effects" ) ),
			SweetenerSize = vehicleTag.Cache.TagData.U8( vehicleTag.Address + TagLayouts.Vehicle["sweetener size"] ),
			DamageInfo = DestructiblePropReader.ReadDamageInfo( obj.Model ),
			RegionNames = render?.Regions.Select( r => r.Name ?? "" ).ToArray() ?? Array.Empty<string>(),
		};
	}

	// Halo 2 keeps one collision damage block in the globals for every object; an object's apply collision damage scale weights the impacts it deals.
	static (CollisionDamageDefinition Own, CollisionDamageDefinition Player, float UpperBound) CollisionDamage( TagEntry vehicleTag, float applyScale )
	{
		var cache = vehicleTag.Cache;
		var globals = cache.Tags.FirstOrDefault( t => t.Address != 0 && t.Class == Globals );
		if ( globals is null ) return default;
		var block = new Fields( cache, globals.Address, TagLayouts.Globals ).Block( "collision damage" ).FirstOrDefault();
		var effect = block.Reference( "collision damage" );
		var upper = effect is { Address: not 0 } ? MathF.Max( cache.TagData.F32( effect.Address + 0x20 ), cache.TagData.F32( effect.Address + 0x24 ) ) : 100f;
		CollisionDamageDefinition With( float scale ) => new( scale, scale,
			block.Float( "minimum game acceleration" ), block.Float( "maximum game acceleration" ),
			block.Float( "minimum game scale" ), block.Float( "maximum game scale" ),
			block.Float( "minimum absolute acceleration" ), block.Float( "maximum absolute acceleration" ),
			block.Float( "minimum absolute scale" ), block.Float( "maximum absolute scale" ) );
		return (With( applyScale > 0 ? applyScale : 1 ), With( 1 ), upper);
	}

	static string TagPath( TagEntry tag ) => TagJsonWriter.TagName( tag ) ?? "";

	static string DisplayName( string path, string variant )
	{
		var name = path[(path.LastIndexOf( '\\' ) + 1)..];
		return name switch
		{
			"warthog" when variant == "gauss" => "Gauss Warthog",
			"warthog" when variant == "troop" => "Troop Warthog",
			"c_turret_ap" => "Covenant Turret",
			"h_turret_ap" or "h_turret_mp" => "Human Turret",
			_ => string.Join( " ", name.Split( '_' ).Where( word => word.Length > 0 && word != "mp" )
				.Select( word => char.ToUpperInvariant( word[0] ) + word[1..] ) ),
		};
	}

	// The chassis body with every body rigidly constrained to it (the Warthog's bumper), and those bodies' solid shapes, in model space.
	static (VehicleMass Mass, IReadOnlyList<HavokHullShape> Hull) RigidBody( ModelTag model, ModelVariant variant )
	{
		var fallback = new VehicleMass( 1000f, Vector3.Zero, new Vector3( 500f ), Quaternion.Identity, 0f, 0f, [] );
		if ( model is null || PhysicsModelPlan.For( model, variant ) is not { } plan ) return (fallback, []);
		var parts = plan.Bodies.Select( ( b, i ) => new VehicleMassPart( i, b.Motion is not (PhysicsModelMotion.Fixed or PhysicsModelMotion.Keyframed), b.Mass,
			b.BindPosition + Vector3.Transform( b.CenterOfMass, b.BindRotation ), b.Inertia, Quaternion.Normalize( b.BindRotation * b.InertiaRotation ),
			b.LinearDamping, b.AngularDamping ) ).ToList();
		var links = plan.Joints.Where( j => j.Rigid && j.BodyA >= 0 && j.BodyB >= 0 ).Select( j => (j.BodyA, j.BodyB) );
		if ( VehicleMassProperties.Merge( parts, links ) is not { } merged ) return (fallback, []);

		var hull = new List<HavokHullShape>();
		foreach ( var index in merged.Parts )
		{
			var b = plan.Bodies[index];
			foreach ( var shape in b.Shapes )
				if ( HullShape( shape ) is { } placed ) hull.Add( placed.Placed( b.BindPosition, Quaternion.Normalize( b.BindRotation ) ) );
		}
		return (merged, hull);
	}

	static HavokHullShape HullShape( PhysicsModelShape s ) => s.Kind switch
	{
		PhysicsModelShapeKind.Sphere => HavokHullShape.Sphere( s.Center, s.Radius, s.Friction, s.Restitution, s.Material ),
		PhysicsModelShapeKind.Pill => HavokHullShape.Capsule( s.Bottom, s.Top, s.Radius, s.Friction, s.Restitution, s.Material ),
		PhysicsModelShapeKind.Box => HavokHullShape.Box( s.Center, Quaternion.Normalize( s.Rotation ), s.HalfExtents, s.ConvexRadius, s.Friction, s.Restitution, s.Material ),
		PhysicsModelShapeKind.Hull or PhysicsModelShapeKind.Triangle when s.Points.Count >= 3 => HavokHullShape.ConvexHull( s.Points, s.ConvexRadius, s.Friction, s.Restitution, s.Material ),
		_ => null,
	};

	// The graph's vehicle suspension entries with the frames of the nodes each animation moves.
	static HavokSuspensionDefinition[] Suspensions( RenderModelTag render, ModelTag model )
	{
		if ( render is null || ModelAnimationSet.For( render, model ) is not { } set ) return [];
		var defaults = set.Nodes.Select( n => new Halo1.Tags.NodePose( n.Rotation, n.Translation, 1 ) ).ToArray();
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

	static HavokMarkerPose[] Markers( RenderModelTag render )
	{
		if ( render is null ) return [];
		var pose = render.DefaultPose();
		return render.Markers.Select( m =>
		{
			var frame = m.Node >= 0 && m.Node < pose.Length
				? new ObjectFrame( pose[m.Node].Translation, pose[m.Node].Rotation, 1f )
				: new ObjectFrame( Vector3.Zero, Quaternion.Identity, 1f );
			var marker = frame.Then( m.Rotation, m.Translation );
			return new HavokMarkerPose( m.Name, m.Node, marker.Position, marker.Rotation );
		} ).ToArray();
	}

	static IReadOnlyList<HavokChildTurretDefinition> Turrets( TagEntry vehicle, ModelVariant variant )
	{
		if ( variant is not { Objects.Count: > 0 } ) return [];
		var attached = AttachedObjects.For( vehicle, new ObjectFrame( Vector3.Zero, Quaternion.Identity, 1f ), variant.Name );
		var turrets = new List<HavokChildTurretDefinition>();
		foreach ( var child in variant.Objects )
		{
			if ( child.Object.Class != Vehicle ) continue;
			// Consume each placement once. The Wraith uses the same tag for both miniguns.
			var index = attached.FindIndex( a => a.Object == child.Object );
			if ( index < 0 ) continue;
			var frame = attached[index].Frame;
			attached.RemoveAt( index );
			turrets.Add( new( TagPath( child.Object ), child.ParentMarker ?? "", child.ChildMarker ?? "", frame.Position, frame.Rotation ) );
		}
		return turrets;
	}

	static IEnumerable<HavokVehicleAttachmentDefinition> Attachments( Fields vehicle )
	{
		foreach ( var a in vehicle.Block( "attachments" ) )
			if ( a.Reference( "type" ) is { } tag )
				yield return new( TagPath( tag ), tag.Class.ToString(), a.Id( "marker" ), a.Id( "primary scale" ), a.Id( "secondary scale" ) );
	}

	static TagEntry Hud( Fields owner, string name ) =>
		owner.Block( name ).Select( h => h.Reference( "new unit hud interface" ) ).FirstOrDefault( h => h is not null );

	static HavokSeatDefinition Seat( Fields s, int index, string unitCamera, IReadOnlyList<Vector3> unitTrack, TagEntry unitHud )
	{
		var pitch = s.Bounds( "pitch range" );
		var yaw = s.Bounds( "yaw range" );
		var camera = s.Id( "camera marker name" );
		var track = Track( s );
		return new( index, (HavokSeatFlags)s.Flags( "flags" ), s.Id( "seat animation" ), s.Id( "seat marker name" ),
			s.Id( "entry markers name" ), camera.Length > 0 ? camera : unitCamera, track.Count > 0 ? track : unitTrack, s.Float( "pitch auto-level" ),
			pitch.X, pitch.Y, yaw.X, yaw.Y, s.Float( "entry radius" ), s.Float( "entry marker cone angle" ),
			s.Float( "entry marker facing angle" ), s.Float( "maximum relative velocity" ), s.Float( "turnover time" ), TagPath( Hud( s, "unit hud interface" ) ?? unitHud ) );
	}

	static IReadOnlyList<Vector3> Track( Fields owner )
	{
		foreach ( var reference in owner.Block( "camera tracks" ) )
		{
			if ( reference.Reference( "track" ) is not { Address: not 0 } track || track.Class != CameraTrack ) continue;
			var data = track.Cache.TagData;
			var layout = TagLayouts.CameraTrack;
			var point = layout.Element( "control points" );
			return data.Elements( track.Address + layout["control points"], point.Size ).Select( p => data.Vec3( p + point["position"] ) ).ToArray();
		}
		return [];
	}

	static HavokMarkerPose Contact( Fields p, HavokMarkerPose[] markers )
	{
		var name = p.Id( "marker name" );
		foreach ( var marker in markers )
			if ( string.Equals( marker.Name, name, StringComparison.OrdinalIgnoreCase ) ) return marker;
		return new( name, -1, Vector3.Zero, Quaternion.Identity );
	}

	static HavokAntiGravityPointDefinition AntiGravityPoint( Fields p, HavokMarkerPose marker ) =>
		new( marker.Name, marker.Position, marker.Rotation, p.Float( "antigrav strength" ), p.Float( "antigrav offset" ),
			p.Float( "antigrav height" ), p.Float( "antigrav damp factor" ), p.Float( "antigrav normal k1" ), p.Float( "antigrav normal k0" ), p.Float( "radius" ),
			NodeIndex: marker.NodeIndex, GetsDamageFromRegion: (p.Flags( "flags" ) & 1) != 0, DamageRegionIndex: p.Enum( "runtime damage source region index" ),
			DamageStateErrors: [p.Float( "default state error" ), p.Float( "minor damage error" ), p.Float( "medium damage error" ),
				p.Float( "major damage error" ), p.Float( "destroyed state error" )] );

	// Halo multiplies friction by the raw fraction of total mass (14/14/13/13 on the Warthog), so it is kept as stored.
	static HavokFrictionPointDefinition[] FrictionPoints( Fields v, HavokMarkerPose[] markers ) =>
		v.Block( "friction points" ).Select( p => FrictionPoint( p, Contact( p, markers ) ) ).ToArray();

	static HavokFrictionPointDefinition FrictionPoint( Fields p, HavokMarkerPose marker ) =>
		new( marker.Name, marker.Position, marker.Rotation, (HavokFrictionPointFlags)p.Flags( "flags" ), p.Float( "fraction of total mass" ),
			p.Float( "radius" ), p.Float( "damaged radius" ), (HavokFrictionPointKind)p.Enum( "friction type" ), p.Float( "moving friction velocity diff" ),
			p.Float( "e-brake moving friction" ), p.Float( "e-brake friction" ), p.Float( "e-brake moving friction velocity diff" ),
			CollisionMaterial: p.Id( "collision material name" ), DestroyedState: p.Enum( "model state destroyed" ), DamageRegionIndex: p.Enum( "runtime region index" ) );

	static HavokVehicleEngineDefinition Engine( Fields v )
	{
		static TorqueCurveDefinition Curve( Fields g, string prefix ) =>
			new( g.Float( prefix + " minimum torque" ), g.Float( prefix + " maximum torque" ), g.Float( prefix + " peak torque scale" ),
				g.Float( prefix + " past peak torque exponent" ), g.Float( prefix + " torque at max angular velocity" ), g.Float( prefix + " torque at 2x max angular velocity" ) );

		var gears = v.Block( "gears" ).Select( g => new HavokVehicleGearDefinition( Curve( g, "loaded" ), Curve( g, "cruising" ),
			g.Float( "minimum time to upshift" ), g.Float( "engine upshift scale" ), g.Float( "gear ratio" ),
			g.Float( "minimum time to downshift" ), g.Float( "engine downshift scale" ) ) ).ToArray();
		return new( v.Float( "engine moment" ), v.Float( "engine max angular velocity" ), gears );
	}

	static HumanTankParams Tank( Fields v )
	{
		// Halo 2 shares one set of differential controls in both directions and reverses past 110 degrees from its hull/aim reference.
		var left = v.Float( "maximum left slide" );
		var right = v.Float( "maximum right slide" );
		var acceleration = v.Float( "slide acceleration" );
		var deceleration = v.Float( "slide deceleration" );
		var scale = v.Float( "turn scale" );
		return new( 1.91986f, scale, scale, left, right, acceleration, deceleration,
			left, right, acceleration, deceleration, Engine( v ), v.Float( "wheel circumference" ), GravityAdjust );
	}

	// Halo 2's gravity hook keeps 0.45 of the along-ground gravity on a mostly grounded jeep or tank; Halo 3 moved it into the tag.
	const float GravityAdjust = 0.45f;

	static AlienScoutParams Scout( Fields v, SteeringControlDefinition steering )
	{
		// Wraith and Spectre traded enum values between games.
		var specific = v.Enum( "specific type" ) switch
		{
			1 => AlienScoutSpecificKind.Ghost,
			2 => AlienScoutSpecificKind.Wraith,
			3 => AlienScoutSpecificKind.Spectre,
			4 => AlienScoutSpecificKind.HoverCraft,
			_ => AlienScoutSpecificKind.None,
		};
		// Halo 2 has no scout drag, turning scale or engine function fields; the simulation reads none of them for Halo 2.
		return new( steering, v.Float( "maximum forward speed" ), v.Float( "maximum reverse speed" ), v.Float( "speed acceleration" ), v.Float( "speed deceleration" ),
			v.Float( "maximum left slide" ), v.Float( "maximum right slide" ), v.Float( "slide acceleration" ), v.Float( "slide deceleration" ),
			specific, DragCoefficient: 0f, ConstantDeceleration: 0f, TurningScale: 1f, EngineFunctionMinimum: 0f, EngineFunctionMaximum: 0f,
			EngineFunctionResponse: 0f, EngineFunctionSpeedScale: 0f );
	}

	static AlienFighterParams Fighter( Fields v, SteeringControlDefinition steering, TurningControlDefinition turning )
	{
		// Halo 2 keeps the trick, lift and dive numbers in engine globals; they are filled here as the simulation uses them.
		return new( steering, turning, v.Float( "maximum forward speed" ), v.Float( "maximum reverse speed" ), v.Float( "speed acceleration" ), v.Float( "speed deceleration" ),
			v.Float( "maximum left slide" ), v.Float( "maximum right slide" ), v.Float( "slide acceleration" ), v.Float( "slide deceleration" ),
			v.Float( "flying torque scale" ), v.Radians( "fixed gun yaw" ), v.Float( "fixed gun pitch" ),
			MaximumTrickFrequency: 1.5f, LoopTrickDuration: 1.5f, RollTrickDuration: 1.5f, ZeroGravitySpeed: 1.5f,
			FullGravitySpeed: 0.5f, StrafeBoostScale: 7.5f, OffStickDecelerationScale: 0.1f, CruisingThrottle: 0.4f, DiveSpeedScale: 0.4f );
	}

	// Halo 2's plane controller is undecoded and unused by shipped vehicles; its speed and slide fields fill the plane's speed blocks.
	static HumanPlaneParams Plane( Fields v )
	{
		var forward = new VariableSpeedDefinition( v.Float( "maximum forward speed" ), v.Float( "maximum reverse speed" ), v.Float( "speed acceleration" ), v.Float( "speed deceleration" ) );
		var side = new VariableSpeedDefinition( v.Float( "maximum left slide" ), v.Float( "maximum right slide" ), v.Float( "slide acceleration" ), v.Float( "slide deceleration" ) );
		return new( forward, side, side, v.Float( "flying torque scale" ), v.Float( "air friction deceleration" ), v.Float( "thrust scale" ), 1f, 0f );
	}
}
