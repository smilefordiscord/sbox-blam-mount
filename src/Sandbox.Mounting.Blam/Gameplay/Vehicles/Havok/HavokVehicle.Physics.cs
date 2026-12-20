using Blam.Vehicles;
using HaloShared;
using Point = System.Numerics.Vector3;

namespace HaloWeapons;

// The rigid body as Havok: the engine integrates it and resolves the hull, Halo's ticks change its velocity and steer the engine's rotation step onto Havok's (HavokVehicleStepper).
public sealed partial class HavokVehicle : Component.ICollisionListener
{
	const int StillTicksToPark = 15;
	const float ParkedSpeed = 0.05f;

	HavokVehicleStepper _stepper;
	Func<HavokVehicleControls> _readControls;
	readonly List<(Collider Collider, float Friction)> _hull = new();
	BBox _hullBounds;
	bool _slick;
	bool _parked;
	int _stillTicks;

	// The hull's bounds in the vehicle's space, in inches.
	public BBox HullBounds => _hullBounds;

	void BuildBody( HavokVehicleDefinition def )
	{
		_body = GetOrAddComponent<Rigidbody>();
		BuildHull( def );
		_body.MotionEnabled = Networking.IsHost && def.Kind != HavokVehicleKind.Turret;
		// Gravity, damping and the velocity caps are part of each Halo tick; the engine adds none of its own.
		_body.Gravity = false;
		_body.LinearDamping = 0;
		_body.AngularDamping = 0;
		_body.MassOverride = def.Mass > 0 ? def.Mass : 1000;
		_body.MassCenterOverride = def.CenterOfMass * WorldUnits.WorldScale;
		_body.OverrideMassCenter = true;
		// Halo's impacts and collision damage replace the engine's (HavokVehicle.Impacts), which would pass to every rider.
		_body.EnableImpactDamage = false;
		_body.RigidbodyFlags |= RigidbodyFlags.DisableCollisionSounds;
		_body.CollisionEventsEnabled = true;
		// The level is one collider: a wall hit while the hull already touches the ground only arrives as an update.
		_body.CollisionUpdateEventsEnabled = true;
		ApplyInertia();
		if ( def.Kind == HavokVehicleKind.Turret ) return;
		_sim = new HavokVehicleSimulation( def );
		_stepper = new HavokVehicleStepper( _sim );
		_world = new HavokVehicleWorld( Scene, GameObject, _sim.Rules.LandscapeShell );
		_readControls = ReadControls;
	}

	// The chassis body's phmo shapes, each with its own friction and restitution; wheels and pads are queries, so nothing below the chassis touches the ground at rest.
	void BuildHull( HavokVehicleDefinition def )
	{
		var hull = new GameObject( GameObject, true, "hull" );
		hull.Flags |= GameObjectFlags.NotNetworked;
		var scale = WorldUnits.WorldScale;
		var bounds = new List<Vector3>();
		foreach ( var shape in def.HullShapes )
		{
			Collider collider;
			switch ( shape.Kind )
			{
				case HavokHullShapeKind.Sphere:
					var sphere = hull.AddComponent<SphereCollider>();
					sphere.Center = shape.Center * scale;
					sphere.Radius = shape.Radius * scale;
					bounds.Add( sphere.Center - shape.Radius * scale );
					bounds.Add( sphere.Center + shape.Radius * scale );
					collider = sphere;
					break;
				case HavokHullShapeKind.Capsule:
					var capsule = hull.AddComponent<CapsuleCollider>();
					capsule.Start = shape.Bottom * scale;
					capsule.End = shape.Top * scale;
					capsule.Radius = shape.Radius * scale;
					foreach ( var end in new[] { capsule.Start, capsule.End } )
					{
						bounds.Add( end - shape.Radius * scale );
						bounds.Add( end + shape.Radius * scale );
					}
					collider = capsule;
					break;
				default:
					var convex = hull.AddComponent<HullCollider>();
					convex.Type = HullCollider.PrimitiveType.Points;
					convex.Points = shape.Points.Select( p => (Vector3)p * scale ).ToList();
					bounds.AddRange( convex.Points );
					collider = convex;
					break;
			}
			collider.Static = false;
			collider.Friction = shape.Friction;
			// The tag's restitution never bounces in Halo: its Havok world's contact resting velocity is FLT_MAX, so no contact takes the restitution path.
			collider.Elasticity = 0f;
			if ( SurfaceOf( shape.Material ) is { } surface ) collider.Surface = surface;
			_hull.Add( (collider, shape.Friction) );
		}
		_hullBounds = bounds.Count > 0 ? BBox.FromPoints( bounds ) : BBox.FromPositionAndSize( Vector3.Zero, WorldUnits.ToInches( Definition.BoundingRadius ) );
		if ( _hull.Count == 0 ) Log.Warning( $"{VehicleTag} has no phmo hull shapes" );
	}

	Surface SurfaceOf( string material ) => string.IsNullOrEmpty( material ) ? null
		: !IsGen3 ? Sandbox.Mounting.Blam.Halo2.Halo2Surfaces.Get( material ) : Sandbox.Mounting.Blam.Gen3.Gen3Mount.Find( GameIdent )?.Surfaces.Get( material );

	// Halo's tensor in the engine's units, set again whenever a rebuild of the body put the collider-derived one back.
	void ApplyInertia()
	{
		if ( _body.PhysicsBody is not { } physics || Definition is not { } def ) return;
		var scale = WorldUnits.WorldScale * WorldUnits.WorldScale;
		Vector3 wanted = def.InertiaDiagonal * scale;
		Rotation axes = def.InertiaRotation;
		if ( (physics.Inertia - wanted).Length <= wanted.Length * 1e-4f && physics.InertiaRotation.Distance( axes ) < 0.05f ) return;
		physics.SetInertiaTensor( wanted, axes );
	}

	HavokVehicleBodyState BodyState() => new()
	{
		Position = _body.WorldPosition / WorldUnits.WorldScale,
		Rotation = _body.WorldRotation,
		LinearVelocity = _body.Velocity / WorldUnits.WorldScale,
		AngularVelocity = _body.AngularVelocity,
	};

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost || _sim is null || !_body.IsValid() ) return;
		Frozen = !_body.MotionEnabled;
		if ( Frozen || PhysgunGrab.Holds( Scene, GameObject ) )
		{
			SimVelocity = Frozen ? Vector3.Zero : _body.Velocity;
			_overturned = 0;
			_stillTicks = 0;
			_parked = false;
			_stepper.Reset();
			return;
		}

		// No friction with driver: the hull slides while someone drives (Halo 3's Scorpion, Chopper, Banshee).
		var slick = Definition.NoFrictionWithDriver && Driver.IsValid();
		if ( slick != _slick )
		{
			_slick = slick;
			foreach ( var (collider, friction) in _hull ) if ( collider.IsValid() ) collider.Friction = slick ? 0 : friction;
		}

		if ( _parked )
		{
			if ( !Driver.IsValid() && _body.Sleeping ) return;
			_parked = false;
			_body.Sleeping = false;
			_stepper.Reset();
		}

		// Stillness is judged on what the solver left, before a tick adds its gravity: a hull resting on the ground gains g * dt each tick.
		var settled = (_body.Velocity, _body.AngularVelocity);
		ApplyInertia();
		if ( !IsAttachedTurret && ParentVehicle.IsValid() && ParentVehicle._sim is { } parentSim
			&& Definition.Kind == HavokVehicleKind.HumanJeep && ParentVehicle.Definition?.Kind == HavokVehicleKind.HumanJeep )
			_sim.SyncParentJeep( parentSim );
		_stepper.Step( BodyState(), Time.NowDouble, Time.Delta, _world, _readControls, EngineRotation.Substeps( Time.Delta, Scene.PhysicsWorld?.SubSteps ?? 1 ) );
		ApplyStep();
		SimVelocity = _body.Velocity;
		_stepVelocity = _body.Velocity;
		PublishDrawn( Time.NowDouble + Time.Delta );
		if ( _stepper.TicksThisStep == 0 ) return;
		PublishTick( _sim.Current );
		TickSuspensionSound();
		TickImpacts();
		Park( settled.Velocity, settled.AngularVelocity );
		CheckOverturned();
	}

	void ApplyStep()
	{
		var linear = (Vector3)_stepper.LinearChange * WorldUnits.WorldScale;
		Vector3 angular = _stepper.AngularVelocity;
		if ( !linear.IsNearlyZero( 1e-6f ) || !(angular - _body.AngularVelocity).IsNearlyZero( 1e-8f ) )
		{
			// Setting a velocity doesn't wake a body the engine put to sleep, so a driven vehicle could stay frozen.
			if ( _body.Sleeping ) _body.Sleeping = false;
			_body.Velocity += linear;
			_body.AngularVelocity = angular;
		}
		foreach ( var reaction in _stepper.Reactions )
		{
			if ( reaction.Body is not Rigidbody other || !other.IsValid() || !other.MotionEnabled ) continue;
			other.ApplyImpulseAt( (Vector3)reaction.Position * WorldUnits.WorldScale, (Vector3)reaction.Impulse * WorldUnits.WorldScale );
		}
	}

	// Asleep, like Sandbox's car, once Halo's parked state has held a while and the body is still; any touch, driver or damage wakes it.
	void Park( Vector3 velocity, Vector3 angularVelocity )
	{
		if ( !IsAttachedTurret && ParentVehicle.IsValid() && !ParentVehicle._parked ) return;
		var still = _sim.Resting && !Driver.IsValid() && !IsUpending
			&& velocity.Length < WorldUnits.ToInches( ParkedSpeed ) && angularVelocity.Length < ParkedSpeed;
		_stillTicks = still ? _stillTicks + _stepper.TicksThisStep : 0;
		if ( _stillTicks < StillTicksToPark ) return;
		_body.Velocity = Vector3.Zero;
		_body.AngularVelocity = Vector3.Zero;
		_body.Sleeping = true;
		_parked = true;
		_stillTicks = 0;
		SimVelocity = Vector3.Zero;
		_stepVelocity = Vector3.Zero;
	}

	void Wake()
	{
		if ( !_body.IsValid() ) return;
		_stillTicks = 0;
		if ( _parked ) _body.Sleeping = false;
		foreach ( var (trailer, _) in _childTrailers )
			if ( trailer.IsValid() ) trailer.Wake();
	}

	void CheckOverturned()
	{
		// Inverted hovercraft have no active suspension, so the resting hull counts as grounded too.
		if ( _sim.Current.UpsideDown && !Grounded )
		{
			var bounds = _body.GetWorldBounds();
			var floor = _world.Raycast( (Point)(bounds.Center / WorldUnits.WorldScale), (Point)(bounds.Center.WithZ( bounds.Mins.z - 3 ) / WorldUnits.WorldScale) );
			Grounded = floor.Hit && floor.Normal.Z > 0;
		}
		_overturned = _sim.Current.UpsideDown && Grounded && !IsUpending ? _overturned + _stepper.TicksThisStep * WorldUnits.TickInterval : 0;
		if ( _overturned <= 0 ) return;
		foreach ( var seat in AllSeats() )
		{
			if ( seat.GetOccupant() is not { IsValid: true } rider || _overturned < seat.Tag.TurnoverTime ) continue;
			seat.PlaceExits( rider );
			seat.Eject( rider );
		}
	}

	// Only a parked body wakes on touch: a hull resting on the ground starts contacts every tick, which kept hover vehicles from ever parking.
	void Component.ICollisionListener.OnCollisionStart( Collision collision )
	{
		if ( _parked ) Wake();
		RecordContact( collision );
	}
}
