using System;
using Halo;
using Halo.Combat;
using Halo.Data;
using Halo.Vehicles;

using HaloShared;

namespace HaloWeapons;

// A Halo CE vehicle in Sandbox, driven by Halo's own vehicle physics: the host runs halo1sbox's VehicleSimulation
// (mass points, Halo's per-type driving: the Warthog's four wheel steering toward the driver's view, the Ghost's hover,
// the Banshee's flight, the Scorpion's treads) at Halo's 30 Hz against the level (SandboxVehicleWorld), and moves the object.
// Its seats are Sandbox chairs on Halo's seat markers (HaloSeat); Use enters the nearest free one and Use again gets out.
// Riders see Halo's following camera on the seat's camera track. Like Halo CE's multiplayer vehicles it can't be destroyed:
// shots pass through to its riders, and blasts push it.
[Title( "Halo Vehicle" ), Icon( "directions_car" )]
public sealed partial class HaloVehicle : Component, Component.IPressable, IHaloUnit, Component.IDamageable, ICameraModifier {
	public const string Tag = "halo_vehicle";

	// The vehicle tag, e.g. "vehicles/warthog/mp_warthog.vehi".
	[Property] public string VehicleTag { get; set; } = "vehicles/warthog/mp_warthog.vehi";

	public VehicleDefinition Definition => VehicleDefinition.Get( VehicleTag );

	// The host's vehicle variables, which every machine draws from.
	[Sync( SyncFlags.FromHost )] public Vector3 SimVelocity { get; set; }
	[Sync( SyncFlags.FromHost )] public float Speed { get; set; }
	[Sync( SyncFlags.FromHost )] public float Turn { get; set; }
	[Sync( SyncFlags.FromHost )] public float Wheel { get; set; }
	[Sync( SyncFlags.FromHost )] public float LeftTread { get; set; }
	[Sync( SyncFlags.FromHost )] public float RightTread { get; set; }
	[Sync( SyncFlags.FromHost )] public float Power { get; set; }
	[Sync( SyncFlags.FromHost )] public bool IsUpending { get; set; }

	VehicleSimulation _sim;
	SandboxVehicleWorld _world;
	VehicleControls _controls;

	// Whether a driver, and a gunner of their own, sat in the vehicle at the last Halo tick.
	bool Driven;
	bool Gunned;
	Transform _previous, _current;

	GameObject _model;
	SkinnedModelRenderer _renderer;
	GameObject[] _bones = Array.Empty<GameObject>();
	readonly List<HaloSeat> _seats = new();
	// Each seat's marker, which it follows as its node moves (the Warthog gunner's turns with the gun), and its ground-level enter marker if the model has one.
	readonly List<ModelMarkerTag> _seatMarkers = new();
	readonly List<ModelMarkerTag> _seatEnterMarkers = new();

	public SkinnedModelRenderer Renderer => _renderer;
	public IReadOnlyList<HaloSeat> Seats => _seats;

	protected override void OnStart() {
		GameObject.Tags.Add( Tag );
		Build();
	}

	void Build() {
		var def = Definition;
		if ( def is null ) {
			Log.Warning( $"No Halo vehicle {VehicleTag}: is Halo: Combat Evolved mounted?" );
			return;
		}

		// The model is drawn on a child that's eased between Halo's ticks; the seats ride on it.
		var model = HaloResources.LoadModel( def.Tag.Model );
		_model = new GameObject( GameObject, true, "model" );
		_model.Flags |= GameObjectFlags.NotNetworked;
		_renderer = _model.AddComponent<SkinnedModelRenderer>();
		_renderer.UseAnimGraph = false;
		_renderer.CreateBoneObjects = true;
		if ( model is null || HaloResources.SetModelWithGlass( _renderer, def.Tag.Model ) is null ) _renderer.Model = model;

		_bones = new GameObject[def.NodeCount];
		for ( var i = 0; i < _bones.Length; i++ ) {
			var bone = _renderer.Model is not null ? _renderer.GetBoneObject( def.NodeName( i ) ) : null;
			if ( bone is null ) continue;
			bone.Flags |= GameObjectFlags.ProceduralBone;
			_bones[i] = bone;
		}

		// The hull: the model's Halo collision, keyframed, so players stand on it, shots hit it and it shoves props.
		if ( model is not null ) {
			var collider = AddComponent<ModelCollider>();
			collider.Model = model;
			var body = AddComponent<Rigidbody>();
			body.MotionEnabled = false;
		}

		BuildSeats( def );
		_previous = _current = WorldTransform;
	}

	// A chair per Halo seat at its marker, the eyes at its camera marker, getting out to the side it's on.
	void BuildSeats( VehicleDefinition def ) {
		var pose = def.Pose();
		for ( var i = 0; i < def.SeatCount; i++ ) {
			var tag = def.Seat( i );
			var marker = def.Marker( tag.MarkerName );
			var at = marker is null ? global::Transform.Zero : VehicleDefinition.MarkerTransform( marker, pose );

			var go = new GameObject( _model, true, $"seat {i} {tag.Label}" );
			go.Flags |= GameObjectFlags.NotNetworked;
			go.LocalTransform = new Transform( at.Position, at.Rotation );
			var seat = go.AddComponent<HaloSeat>();
			seat.Index = i;
			seat.AllowWeapons = tag.HasFlag( "allows weapons" );
			seat.TooltipTitle = tag.IsDriver ? "Drive" : tag.IsGunner ? "Gunner" : "Ride";

			var eye = new GameObject( go, true, "eye" );
			eye.LocalPosition = Vector3.Up * 28;
			seat.EyePosition = eye;
			seat.SeatPosition = go;
			_seats.Add( seat );
			_seatMarkers.Add( marker );
			_seatEnterMarkers.Add( string.IsNullOrEmpty( tag.MarkerName ) ? null : def.Marker( $"{tag.MarkerName} enter" ) );
		}
	}

	public HaloSeat SeatOf( PlayerController player ) => player is null ? null : _seats.FirstOrDefault( s => s.IsValid() && s.GetOccupant() == player );

	public PlayerController Driver => _seats.FirstOrDefault( s => s.IsValid() && s.IsDriver )?.GetOccupant();

	// Halo's riders, as units for the damage that passes through to them.
	IEnumerable<IHaloUnit> Riders => _seats.Where( s => s.IsValid() ).Select( s => s.GetOccupant() ).Where( p => p.IsValid() )
		.Select( p => HaloUnitDirectory.Of( p.GameObject ) ).Where( u => u is not null && u != (IHaloUnit)this );

	// entering and flipping

	// Halo's player_control minimum_angle_for_vehicle_flipping (45 degrees in globals.matg):
	// when up.z <= cos(pi/2 - angle) = sin(angle), riders can't enter and an empty vehicle can be flipped back over.
	static float FlipUpThreshold {
		get {
			var angle = HaloDataStore.Game?.Globals?.PlayerControl?.FirstOrDefault()?.MinimumAngleForVehicleFlipping ?? 45f;
			if ( angle <= 0 || angle >= 90 ) angle = 45f;
			return MathF.Sin( angle.DegreeToRadian() );
		}
	}

	public bool IsFlipped => WorldRotation.Up.z <= FlipUpThreshold;

	public bool CanFlip => IsFlipped && !IsUpending && !Frozen && Driver is null && (Definition?.Tag.MaximumFlippingAngularVelocity ?? 0) > 0;

	public bool CanPress( IPressable.Event e ) {
		if ( e.Source is not PlayerController player || SeatOf( player ) is not null ) return false;
		if ( IsFlipped ) return CanFlip;
		return PickSeat( player ) is not null;
	}

	// Halo puts you in the free seat nearest to where you stand (measured to either its enter marker on the ground or the seat itself),
	// giving the driver's seat a 1.5x distance preference when it's free, as Halo's unit_find_nearby_seat does.
	HaloSeat PickSeat( PlayerController player ) {
		if ( player is null || IsFlipped ) return null;
		var feet = player.WorldPosition;
		var center = (feet + player.EyeTransform.Position) * 0.5f;
		var root = _renderer.IsValid() ? _renderer.WorldTransform : WorldTransform;
		var pose = CurrentPose;

		HaloSeat best = null;
		var bestDistance = float.MaxValue;
		var bestIsDriver = false;

		for ( var i = 0; i < _seats.Count; i++ ) {
			var seat = _seats[i];
			if ( !seat.IsValid() || !seat.CanEnter( player ) ) continue;

			var distance = center.Distance( seat.WorldPosition );
			if ( i < _seatEnterMarkers.Count && _seatEnterMarkers[i] is { } enter ) {
				var enterPosition = root.PointToWorld( VehicleDefinition.MarkerTransform( enter, pose ).Position );
				distance = MathF.Min( distance, feet.Distance( enterPosition ) );
			}

			var isDriver = seat.IsDriver;
			var better = best is null
				|| (bestIsDriver && !isDriver ? distance * 1.5f < bestDistance
				: isDriver && !bestIsDriver ? distance < bestDistance * 1.5f
				: distance < bestDistance);
			if ( better ) {
				best = seat;
				bestDistance = distance;
				bestIsDriver = isDriver;
			}
		}

		return best;
	}

	public bool Press( IPressable.Event e ) {
		if ( e.Source is not PlayerController player || SeatOf( player ) is not null ) return false;
		if ( IsFlipped ) {
			if ( !CanFlip ) return false;
			RequestFlip( player.WorldPosition );
			return true;
		}
		var seat = PickSeat( player );
		return seat is not null && seat.Press( e );
	}

	public IPressable.Tooltip? GetTooltip( IPressable.Event e ) {
		if ( e.Source is not PlayerController player || SeatOf( player ) is not null ) return null;
		var name = Definition?.DisplayName ?? "vehicle";
		if ( IsFlipped ) return CanFlip ? new IPressable.Tooltip( $"Flip {name}", "sync", "" ) : null;
		var seat = PickSeat( player );
		if ( seat is null ) return null;
		if ( _seats.Count == 1 ) return new IPressable.Tooltip( $"Enter {name}", "directions_car", "" );
		var action = seat.IsDriver ? $"Drive {name}" : seat.IsGunner ? $"Enter {name} gunner" : $"Ride in {name}";
		return new IPressable.Tooltip( action, "directions_car", "" );
	}

	// Host: flips an overturned vehicle back over away from the player (or pitches it off its nose/tail), as Halo's _player_action_result_flip_vehicle does.
	[Rpc.Host]
	void RequestFlip( Vector3 playerPosition ) {
		if ( !CanFlip || _sim is null ) return;

		var forward = _sim.Body.Forward;
		int approachType;
		if ( MathF.Abs( forward.z ) > 0.70710677f ) {
			approachType = (forward.z < 0f ? 1 : 0) + 3;
		}
		else {
			var delta = WorldPosition - playerPosition;
			var cross = Vector3.Cross( Vector3.Up, delta );
			var dot = Vector3.Dot( cross, forward );
			approachType = (dot > 0f ? 1 : 0) + 1;
		}

		_sim.StartUpending( approachType );
		IsUpending = true;
	}

	// Host: ejects every rider when the vehicle lands upside down, as Halo's biped_update does (up.z < 0 && on_ground).
	void EjectRiders() {
		foreach ( var seat in _seats ) {
			if ( !seat.IsValid() || seat.GetOccupant() is not { IsValid: true } rider ) continue;
			seat.PlaceExits( rider );
			seat.Eject( rider );
		}
	}

	// driving: the host reads each rider's keys off their connection each Halo tick, as Sandbox's control system does for its seats

	static Vector2 _testThrottle;
	static RealTimeUntil _testFor;

	// Drives as if the driver held the movement keys (forward and left, -1 to 1), for testing without a keyboard.
	[ConCmd( "halo_drive" )]
	public static void TestDrive( float forward, float left, float seconds ) {
		_testThrottle = new Vector2( forward, left );
		_testFor = seconds;
	}

	// The rider's machine: its own input, or the host's copy of a client's.
	static Connection InputOf( PlayerController rider ) => rider.Network.Owner ?? Connection.Local;

	static float Axis( Connection input, string positive, string negative ) => (input.Down( positive ) ? 1 : 0) - (input.Down( negative ) ? 1 : 0);

	// Host, each Halo tick.
	void ReadControls() {
		Driven = Gunned = false;
		_gunButtons = 0;
		foreach ( var seat in _seats ) {
			if ( !seat.IsValid() || seat.GetOccupant() is not { } rider || !rider.IsValid() ) continue;
			var input = InputOf( rider );
			if ( input is null ) continue;

			if ( seat.IsDriver ) {
				var throttle = new Vector2( Axis( input, "Forward", "Backward" ), Axis( input, "Left", "Right" ) );
				if ( _testFor > 0 ) throttle = _testThrottle;
				if ( throttle.Length > 1 ) throttle = throttle.Normal;
				_controls.Throttle = throttle;
				_controls.Jump = input.Down( "Jump" );
				_controls.Crouch = input.Down( "Duck" );
				_controls.DesiredFacing = rider.EyeTransform.Forward;
				Driven = true;
			}
			if ( seat.IsGunner ) {
				ControlGun( rider, input );
				if ( !seat.IsDriver ) Gunned = true;
			}
		}
	}

	// One Halo tick of the vehicle per tick on the frame clock (HaloTick), drawn between its last two: the host's physics,
	// then everyone's animation variables, both before this frame poses it so the frame never draws a new tick's fraction with the old tick's values.
	void TickVehicle() {
		var def = Definition;
		var waiting = Networking.IsHost && UpdatePhysgun();
		for ( var i = 0; i < HaloTick.Advanced; i++ ) {
			if ( Networking.IsHost && !waiting && def?.MassPoints is not null ) Step( def );
			TickObject();
		}
	}

	void Step( VehicleDefinition def ) {
		if ( _sim is null ) {
			_sim = new VehicleSimulation( def.Motion, def.MassPoints );
			var rotation = WorldRotation;
			_sim.Body.SetOrigin( WorldPosition / HaloUnits.WorldScale, rotation.Forward, rotation.Up );
			_world = new SandboxVehicleWorld( Scene, GameObject );
		}

		ReadControls();
		var controls = Driven ? _controls : new VehicleControls { DesiredFacing = WorldRotation.Forward };
		controls.HasDriver = Driven;
		controls.HasGunner = Gunned;

		_world.Begin( _sim.Body );
		_sim.Tick( _world, controls );
		Collide( def, _sim.Body );

		_previous = _current;
		_current = new Transform( _sim.Body.Origin * HaloUnits.WorldScale, Rotation.LookAt( _sim.Body.Forward, _sim.Body.Up ) );
		WorldTransform = _current;

		SimVelocity = _sim.Body.Velocity * (HaloUnits.WorldScale * HaloUnits.TicksPerSecond);
		Speed = _sim.Speed;
		Turn = _sim.Turn;
		Wheel = _sim.Wheel;
		LeftTread = _sim.LeftTread;
		RightTread = _sim.RightTread;
		Power = _sim.SeatPower0;
		IsUpending = _sim.Upending;
		if ( _sim.Body.Up.z < 0f && _sim.Body.OnGround ) EjectRiders();
		TickGun();
	}

	// vehicles against vehicles

	MassPointBody _massPointPose;

	// Our mass points for other vehicles to push against: the simulated state, else the drawn pose.
	MassPointBody MassPointPose() {
		var model = Definition?.MassPoints;
		if ( model is null ) return null;
		if ( _massPointPose is null || _massPointPose.Model != model ) _massPointPose = new MassPointBody( model );
		if ( _sim is not null ) {
			_massPointPose.SetOrigin( _sim.Body.Origin, _sim.Body.Forward, _sim.Body.Up );
			return _massPointPose;
		}
		var rotation = WorldRotation;
		_massPointPose.SetOrigin( WorldPosition / HaloUnits.WorldScale, rotation.Forward, rotation.Up );
		return _massPointPose;
	}

	// Halo's vehicle collisions: overlapping mass points of another vehicle push this one on the next tick, and wake it.
	void Collide( VehicleDefinition def, MassPointBody body ) {
		foreach ( var other in Scene.GetAllComponents<HaloVehicle>() ) {
			if ( other == this || !other.Active || other.Definition is not { } otherDef ) continue;
			if ( other.Center.Distance( Center ) > def.Radius + otherDef.Radius ) continue;
			if ( other.MassPointPose() is { } pose && body.AddVehicleCollision( pose ) ) body.AtRest = false;
		}
	}

	// Host: a change of velocity in world units a tick, as an explosion's push; it wakes the vehicle.
	public void Accelerate( Vector3 acceleration ) => _sim?.Body.Accelerate( acceleration );

	// Host: teleports the vehicle, resetting its simulation state and clearing interpolation on every machine.
	public void Teleport( Vector3 position, Rotation rotation, Vector3 velocityInchesPerSecond ) {
		if ( !Networking.IsHost ) return;
		var target = new Transform( position, rotation, WorldScale );
		_previous = _current = target;
		WorldTransform = target;
		if ( _sim is not null ) {
			_sim.Body.SetOrigin( position / HaloUnits.WorldScale, rotation.Forward, rotation.Up );
			_sim.Body.Velocity = velocityInchesPerSecond / (HaloUnits.WorldScale * HaloUnits.TicksPerSecond);
			_sim.Body.AtRest = false;
		}
		SimVelocity = velocityInchesPerSecond;
		ClearTeleportInterpolation();
		if ( Networking.IsActive ) {
			using ( Rpc.FilterExclude( Connection.Local ) ) RemoteClearTeleportInterpolation();
		}
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	void RemoteClearTeleportInterpolation() => ClearTeleportInterpolation();

	void ClearTeleportInterpolation() {
		Transform.ClearInterpolation();
		if ( _model.IsValid() ) {
			if ( Networking.IsHost ) _model.WorldTransform = _current;
			else _model.LocalTransform = global::Transform.Zero;
			_model.Transform.ClearInterpolation();
		}
		_observer.Clear();
		foreach ( var seat in _seats ) {
			if ( seat.IsValid() && seat.GetOccupant() is { IsValid: true } rider )
				rider.Transform.ClearInterpolation();
		}
	}

	// drawing

	protected override void OnUpdate() {
		TickVehicle();
		if ( !_model.IsValid() ) return;

		// The host eases the model between its 30 Hz ticks; everyone else gets the network's interpolated transform.
		if ( Networking.IsHost && _sim is not null ) {
			var t = HaloTick.Fraction;
			_model.WorldTransform = new Transform( _previous.Position.LerpTo( _current.Position, t ), Rotation.Slerp( _previous.Rotation, _current.Rotation, t ) );
		}
		else _model.LocalTransform = global::Transform.Zero;

		Pose();
		DrawGunHud();
	}

	// The default pose, with the wheels turned by how far they've rolled.
	void Pose() {
		var def = Definition;
		if ( def is null || !_renderer.IsValid() ) return;
		var pose = CurrentPose;
		var root = _renderer.WorldTransform;
		for ( var i = 0; i < _bones.Length && i < pose.Length; i++ ) {
			if ( _bones[i] is { } bone && bone.IsValid() ) bone.WorldTransform = root.ToWorld( pose[i] );
		}
		for ( var i = 0; i < _seats.Count; i++ ) {
			if ( !_seats[i].IsValid() || _seatMarkers[i] is not { } marker ) continue;
			var at = VehicleDefinition.MarkerTransform( marker, pose );
			_seats[i].LocalTransform = new Transform( at.Position, at.Rotation );
		}
		DrawObject();
	}

	// the camera

	int ICameraModifier.CameraOrder => 150;

	readonly HaloObserver _observer = new();
	PlayerController _forcedThirdPerson;
	readonly HaloObserver.Command _pending = new();
	float _lastCamera = -1;

	// A rider in a third person seat sees Halo's following camera: on the seat's camera track for their pitch, along their look.
	void ICameraModifier.ModifyCamera( CameraComponent camera, ref CameraView view ) {
		var local = PlayerController.FindLocalPlayer();
		var seat = SeatOf( local?.Controller );
		if ( seat is null || !(seat.Tag?.HasFlag( "third person camera" ) ?? false) ) {
			_lastCamera = -1;
			if ( _forcedThirdPerson.IsValid() ) _forcedThirdPerson.ThirdPerson = false;
			_forcedThirdPerson = null;
			return;
		}

		// Sandbox only draws your own body in third person.
		if ( !local.Controller.ThirdPerson ) {
			local.Controller.ThirdPerson = true;
			_forcedThirdPerson = local.Controller;
		}

		var dt = Time.Delta;
		if ( _lastCamera < 0 || Time.Now - _lastCamera > 0.5f ) _observer.Clear();
		_lastCamera = Time.Now;

		var eyes = local.Controller.EyeAngles;
		_pending.Clear();
		_pending.Valid = true;
		_pending.FocusPosition = CameraPoint( seat ) / HaloUnits.WorldScale;

		var yaw = eyes.yaw.DegreeToRadian();
		var pitch = Math.Clamp( -eyes.pitch.DegreeToRadian(), -MathF.PI / 2, MathF.PI / 2 );
		var forward = new Vector3( MathF.Cos( yaw ) * MathF.Cos( pitch ), MathF.Sin( yaw ) * MathF.Cos( pitch ), MathF.Sin( pitch ) );
		_pending.Forward = forward;
		var right = new Vector3( forward.y, -forward.x, 0 );
		right = right.Length > 0 ? right.Normal : new Vector3( 1, 0, 0 );
		_pending.Up = Vector3.Cross( right, forward );

		var track = CameraTracks.Splut( CameraTracks.ForSeat( seat.Tag ), pitch );
		var depth = track.Length;
		_pending.FocusOffset = new Vector3( depth * MathF.Cos( pitch ) + track.x, -track.y, depth * MathF.Sin( pitch ) + track.z );
		_pending.FocusDistance = MathF.Max( depth, 0.6f );
		_pending.FocusVelocity = HaloUnits.ToWorldUnits( 1 ) / HaloUnits.TicksPerSecond * SimVelocity;
		_pending.Fov = view.FieldOfView.DegreeToRadian();

		_observer.Update( _pending, dt, LevelTest );
		view.Position = HaloUnits.ToInches( 1 ) * _observer.Position;
		view.Rotation = Rotation.LookAt( _observer.ResultForward, _observer.ResultUp );

		// Halo hears from the camera it draws, but s&box's listener follows the camera's own transform, which Sandbox's third person boom left behind the seat.
		camera.WorldPosition = view.Position;
		camera.WorldRotation = view.Rotation;
	}

	void ICameraModifier.PostCameraSetup( CameraComponent camera, in CameraView view ) { }

	// The seat's camera marker, or the vehicle's center of mass, as Halo's object position.
	Vector3 CameraPoint( HaloSeat seat ) {
		var def = Definition;
		var root = _renderer.IsValid() ? _renderer.WorldTransform : WorldTransform;
		var marker = def?.Marker( seat.Tag?.CameraMarkerName );
		if ( marker is not null ) return root.PointToWorld( VehicleDefinition.MarkerTransform( marker, def.Pose() ).Position );
		return root.PointToWorld( VehicleDefinition.Point( def?.Physics?.CenterOfMass ) );
	}

	// The camera stops at front faces of the level, not at units, vehicles or props.
	bool LevelTest( Vector3 from, Vector3 to, out float t ) {
		t = 1;
		var a = HaloUnits.ToInches( 1 ) * from;
		var b = HaloUnits.ToInches( 1 ) * to;
		var length = (b - a).Length;
		if ( length < 0.01f ) return false;
		var tr = Scene.Trace.Ray( a, b ).IgnoreGameObjectHierarchy( GameObject )
			.WithoutTags( "player", "playercontroller", "trigger", "projectile", "debris", "ragdoll", "viewmodel", Tag ).Run();
		if ( !tr.Hit || tr.StartedSolid ) return false;
		t = Math.Clamp( tr.Distance / length, 0, 1 );
		return true;
	}

	// damage

	bool IHaloUnit.IsAlive => true;
	Transform IHaloUnit.Root => WorldTransform;
	public Vector3 Center => WorldTransform.PointToWorld( VehicleDefinition.Point( Definition?.Physics?.CenterOfMass ) );
	Vector3 IHaloUnit.Head => Center;
	SkinnedModelRenderer IHaloUnit.Corpse => null;
	int IHaloUnit.HitMaterial( in UnitHit hit ) => HaloMaterials.MetalThick;

	// Host. A direct hit passes to the riders, scaled by (1 - the damage's vehicle passthrough penalty) x the vehicle's rider damage fraction.
	// Every hit pushes the vehicle: along the blow tipped up 0.45, by the damage's instantaneous acceleration and the vehicle's acceleration scale.
	public DamageResult TakeDamage( Halo.Combat.DamageEvent e ) {
		var def = Definition;
		var tag = HaloDataStore.Game?.DamageEffect( e.DamageEffect );
		if ( def is null || tag is null ) return default;

		if ( !e.AreaOfEffect ) {
			var fraction = (1 - tag.DamageVehiclePassthroughPenalty) * def.Tag.RiderDamageFraction;
			if ( fraction > 0 ) {
				foreach ( var rider in Riders.ToList() ) {
					var passed = e;
					passed.Multiplier = fraction * (e.Multiplier > 0 ? e.Multiplier : 1);
					passed.MaterialName = null;
					rider.TakeDamage( passed );
				}
			}
		}
		else {
			foreach ( var rider in Riders.ToList() ) rider.TakeDamage( e );
		}

		var scale = def.Tag.AccelerationScale;
		var acceleration = tag.DamageInstantaneousAcceleration is { Length: > 0 } a ? a[0] : 0;
		if ( scale > 0.0001f && acceleration > 0.0001f && e.Direction.LengthSquared > 0.0001f ) {
			var direction = e.Direction.Normal;
			direction.z += 0.45f;
			var push = direction.Normal * (acceleration * scale * 0.033333335f);
			if ( tag.HasFlag( "detonates explosives" ) ) push *= 2;
			Accelerate( push );
		}

		return new DamageResult { Dealt = true };
	}

	// Sandbox's own guns and blasts: their damage reaches the riders the same way, and blasts push.
	public void OnDamage( in DamageInfo damage ) {
		if ( !Networking.IsHost ) return;
		var fraction = Definition?.Tag.RiderDamageFraction ?? 0;
		foreach ( var rider in _seats.Where( s => s.IsValid() ).Select( s => s.GetOccupant() ).Where( p => p.IsValid() ).ToList() ) {
			var passed = new DamageInfo( damage.Damage * (damage.Tags.Has( "explosion" ) ? 1 : fraction), damage.Attacker, damage.Weapon ) { Position = damage.Position, Origin = damage.Origin };
			rider.GetComponentInParent<Component.IDamageable>()?.OnDamage( passed );
		}
		if ( damage.Tags.Has( "explosion" ) )
			Accelerate( (WorldPosition - damage.Origin).Normal.WithZ( 0.45f ).Normal * MathF.Min( damage.Damage, 200 ) * 0.0005f * (Definition?.Tag.AccelerationScale ?? 1) );
	}
}
