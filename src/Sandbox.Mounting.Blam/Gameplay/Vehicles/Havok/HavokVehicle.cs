using Blam.Vehicles;
using Halo.Vehicles;
using HaloShared;

namespace HaloWeapons;

[Title( "Halo Havok Vehicle" ), Icon( "directions_car" )]
public sealed partial class HavokVehicle : Component, Component.IPressable, Component.IDamageable, ICameraModifier
{
	public const string Tag = "halo_havok_vehicle";
	const float FlipUpThreshold = 0.70710677f;

	[Property] public string GameIdent { get; set; } = "halo3";
	[Property] public string VehicleTag { get; set; } = "";
	[Property] public string Variant { get; set; } = "";
	[Property] public bool IsAttachedTurret { get; set; }

	// The body's velocity in inches per second, interpolated on clients like the hull.
	[Sync( SyncFlags.FromHost | SyncFlags.Interpolate )] public Vector3 SimVelocity { get; set; }
	[Sync( SyncFlags.FromHost | SyncFlags.Interpolate )] public float SeatPower { get; set; }
	[Sync( SyncFlags.FromHost )] public bool BoostHeld { get; set; }
	[Sync( SyncFlags.FromHost )] public int AirborneTicks { get; set; }
	[Sync( SyncFlags.FromHost )] public int TrickType { get; set; }
	// Where a Reach trick turns the driver's look, zero when it doesn't (the driver's machine applies it).
	[Sync( SyncFlags.FromHost )] public Vector3 TrickDriverFacing { get; set; }
	// Reach's filtered seat acceleration (wu/s^2 in the vehicle's frame), which the acceleration blend screens lean by.
	[Sync( SyncFlags.FromHost | SyncFlags.Interpolate )] public Vector3 SeatAcceleration { get; set; }
	[Sync( SyncFlags.FromHost )] public bool Grounded { get; set; }
	[Sync( SyncFlags.FromHost )] public bool IsUpending { get; set; }
	[Sync( SyncFlags.FromHost )] public Vector3 GunAimDirection { get; set; }
	[Sync( SyncFlags.FromHost )] public float GunHeat { get; set; }
	[Sync( SyncFlags.FromHost )] public bool GunOverheated { get; set; }
	[Sync( SyncFlags.FromHost )] public bool GunReloading { get; set; }
	[Sync( SyncFlags.FromHost )] public bool Frozen { get; set; }
	[Sync( SyncFlags.FromHost )] int Gear { get; set; } = -1;

	HavokVehicleDefinition _definition;
	HavokVehicleSimulation _sim;
	HavokVehicleWorld _world;
	SkinnedModelRenderer _renderer;
	Rigidbody _body;
	float _overturned;
	readonly List<HavokVehicle> _childTurrets = new();
	readonly List<(HavokVehicle Vehicle, HavokChildTurretDefinition Attachment)> _childTrailers = new();
	readonly List<HavokSeat> _seats = new();
	HavokChildTurretDefinition _trailerAttachment;
	SeatAccelerationFilter _turretAcceleration;
	float _turretEmpTime, _lookRoll, _sentLookRoll;

	public HavokVehicleDefinition Definition => _definition ??= HavokVehicleCatalog.Get( GameIdent, VehicleTag, Variant );
	public HavokVehicle ParentVehicle { get; internal set; }
	internal int AttachmentDamageSection { get; set; } = -1;
	public IReadOnlyList<HavokVehicle> ChildTurrets => _childTurrets;
	public IReadOnlyList<HavokSeat> Seats => _seats;
	public SkinnedModelRenderer Renderer => _renderer;
	public Rigidbody Body => _body;
	public HavokVehicleSimulation Simulation => _sim;
	public Vector3 Center => WorldTransform.PointToWorld( (Definition?.CenterOfMass ?? default) * WorldUnits.WorldScale );
	public bool IsFlipped => !IsAttachedTurret && WorldRotation.Up.z <= FlipUpThreshold;
	public bool CanFlip => IsFlipped && !Frozen && !IsUpending && !Driver.IsValid() && Definition is { Kind: not HavokVehicleKind.Turret };

	public PlayerController Driver => _seats.FirstOrDefault( s => s.IsValid() && s.IsDriver )?.GetOccupant();

	bool ParentControlsGun => ParentVehicle.IsValid() && Definition is { ControlledByParentGunner: true } or { ActsAsGunnerForParent: true };

	public bool DriverControlsGun => Definition is { } def && _seats.Any( s => s.IsDriver ) &&
		(def.WeaponPaths.Count > 0 && (_seats.Any( s => s.IsDriver && s.IsGunner ) || !_seats.Any( s => s.IsGunner ))
			|| _childTurrets.Any( t => t.IsValid() && t.ParentControlsGun ));

	public PlayerController ActiveGunner
	{
		get
		{
			foreach ( var seat in _seats )
				if ( seat.IsValid() && seat.IsGunner && seat.GetOccupant() is { IsValid: true } gunner ) return gunner;
			if ( ParentControlsGun ) return ParentVehicle.Driver;
			return DriverControlsGun ? Driver : null;
		}
	}

	public HavokSeat SeatOf( PlayerController player ) =>
		player.IsValid() ? _seats.FirstOrDefault( s => s.IsValid() && s.GetOccupant() == player ) : null;

	partial void InitWeapon();
	partial void ReadGunControls( PlayerController gunner, Connection input, bool isDriver );
	partial void TickWeapon();
	partial void DrawWeaponHud();
	partial void CleanupWeapon();

	protected override void OnStart()
	{
		GameObject.Tags.Add( Tag );
		if ( IsAttachedTurret )
		{
			ParentVehicle ??= GameObject.Parent?.GetComponentInParent<HavokVehicle>();
			if ( ParentVehicle.IsValid() && !ParentVehicle._childTurrets.Contains( this ) )
				ParentVehicle._childTurrets.Add( this );
		}
		Build();
	}

	void Build()
	{
		var def = Definition;
		if ( def is null || string.IsNullOrEmpty( def.ModelPath ) )
		{
			Log.Warning( $"Missing {GameIdent} vehicle definition for {VehicleTag}" );
			return;
		}

		var stem = HaloPaths.WithoutExtension( def.ModelPath );
		var path = $"mount://{GameIdent}/{stem}";
		var model = Model.Load( $"{path}.vmdl" );
		if ( model is null || model.IsError )
		{
			Log.Warning( $"Missing vehicle model {path}.vmdl" );
			return;
		}

		var visual = new GameObject( GameObject, true, "model" );
		visual.Flags |= GameObjectFlags.NotNetworked;
		_renderer = visual.AddComponent<SkinnedModelRenderer>();
		_renderer.UseAnimGraph = false;
		_renderer.CreateBoneObjects = true;
		_renderer.CreateAttachments = true;
		_renderer.Model = model;
		if ( !string.IsNullOrEmpty( def.Variant ) )
		{
			foreach ( var part in model.Parts.All )
			{
				for ( var i = 0; i < part.Choices.Count; i++ )
					if ( string.Equals( part.Choices[i].Name, def.Variant, StringComparison.OrdinalIgnoreCase ) )
						MountResources<Halo3Game>.SetBodyGroup( _renderer, part.Name, i );
			}
			if ( model.GetMaterialGroupIndex( def.Variant ) >= 0 ) _renderer.MaterialGroup = def.Variant;
		}
		InitAnimation();

		if ( !IsAttachedTurret )
		{
			BuildBody( def );
			BuildTurrets( def );
			AttachTrailerJoint( def );
		}
		else
		{
			BuildTurretCollider( visual, model, def );
		}

		for ( var i = 0; i < def.Seats.Count; i++ )
		{
			var tag = def.Seats[i];
			if ( !tag.CanPlayerEnter ) continue;
			var go = new GameObject( visual, true, $"seat {i} {tag.Label}" );
			// Every peer builds its own chairs. Parent changes and BaseChair RPCs need matching IDs.
			if ( GameObject.Network.Active )
				go.Deserialize( new() { ["__guid"] = $"{GameObject.Id}.seat.{i}".ToGuid(), ["Enabled"] = true } );
			go.Flags |= GameObjectFlags.NotNetworked;
			go.WorldTransform = MarkerWorld( tag.MarkerName );
			var seat = go.AddComponent<HavokSeat>();
			if ( GameObject.Network.Active )
				seat.DeserializeImmediately( new() { ["__guid"] = $"{go.Id}.chair".ToGuid() } );
			seat.Index = i;
			seat.AllowWeapons = tag.AllowsWeapons;
			seat.TooltipTitle = tag.IsDriver ? "Drive" : tag.IsGunner ? "Gunner" : "Ride";
			if ( tag.CameraPitchMax > tag.CameraPitchMin )
				seat.PitchRange = new Vector2( -tag.CameraPitchMax.RadianToDegree(), -tag.CameraPitchMin.RadianToDegree() );
			seat.SeatPosition = go;
			var eye = new GameObject( go, true, "eye" );
			eye.LocalPosition = Vector3.Up * 28;
			seat.EyePosition = eye;
			_seats.Add( seat );
		}

		InitWeapon();
		InitAudio();
	}

	void BuildTurrets( HavokVehicleDefinition def )
	{
		// Networked turrets and trailers need their own identity for their synced state and RPCs.
		if ( GameObject.Network.Active && !Networking.IsHost ) return;
		foreach ( var child in def.ChildTurrets )
		{
			if ( GameIdent == "haloreach" && HavokVehicleCatalog.Get( GameIdent, child.VehicleTagPath, child.Variant )?.ParentJoint is not null )
			{
				SpawnTrailer( child );
				continue;
			}
			var go = new GameObject( GameObject, false, Path.GetFileNameWithoutExtension( child.VehicleTagPath ) );
			// The reader already composed the parent marker with the inverse child marker.
			go.LocalTransform = new Transform( child.LocalPosition * WorldUnits.WorldScale, child.LocalRotation );
			var turret = go.AddComponent<HavokVehicle>();
			turret.GameIdent = GameIdent;
			turret.VehicleTag = child.VehicleTagPath;
			turret.Variant = child.Variant;
			turret.IsAttachedTurret = true;
			turret.ParentVehicle = this;
			turret.AttachmentDamageSection = child.DamageSectionIndex;
			_childTurrets.Add( turret );
			if ( GameObject.Network.Active )
			{
				go.NetworkMode = NetworkMode.Object;
				go.NetworkSpawn( true, null );
			}
			else
			{
				go.Flags |= GameObjectFlags.NotNetworked;
				go.Enabled = true;
			}
		}
	}

	// Spawns an articulated Reach trailer as an independent rigid body sibling so the physics solver moves it on its hitch joint.
	void SpawnTrailer( HavokChildTurretDefinition child )
	{
		var go = new GameObject( GameObject.Parent, false, Path.GetFileNameWithoutExtension( child.VehicleTagPath ) );
		go.WorldTransform = WorldTransform.ToWorld( new Transform( child.LocalPosition * WorldUnits.WorldScale, child.LocalRotation ) );
		var trailer = go.AddComponent<HavokVehicle>();
		trailer.GameIdent = GameIdent;
		trailer.VehicleTag = child.VehicleTagPath;
		trailer.Variant = child.Variant;
		trailer.IsAttachedTurret = false;
		trailer.ParentVehicle = this;
		trailer._trailerAttachment = child;
		_childTrailers.Add( (trailer, child) );
		if ( GameObject.Network.Active )
		{
			go.NetworkMode = NetworkMode.Object;
			go.NetworkSpawn( true, null );
		}
		else
		{
			go.Flags |= GameObjectFlags.NotNetworked;
			go.Enabled = true;
		}
	}

	// Attached turrets carry collision welded onto the parent body so shots strike the turret and route through its damage info.
	void BuildTurretCollider( GameObject visual, Model model, HavokVehicleDefinition def )
	{
		if ( model.Physics is { Parts.Count: > 0 } )
		{
			var collider = visual.AddComponent<ModelCollider>();
			collider.Model = model;
			collider.Static = false;
			return;
		}

		if ( def.HullShapes.Count > 0 )
			BuildHull( def );
	}

	// Joins a Reach physical-child trailer to its parent cab using the phmo hitch constraint (ragdoll ball joint on bed_long, limited hinge on bed_small).
	void AttachTrailerJoint( HavokVehicleDefinition def )
	{
		if ( !Networking.IsHost || IsAttachedTurret || !ParentVehicle.IsValid() || def.ParentJoint is not { } j || _trailerAttachment is null ) return;
		_world?.Ignore( ParentVehicle.GameObject );
		ParentVehicle._world?.Ignore( GameObject );

		var frameA = new Transform( (Vector3)j.Position * WorldUnits.WorldScale, (Rotation)j.Rotation );
		var childInParent = new Transform( _trailerAttachment.LocalPosition * WorldUnits.WorldScale, _trailerAttachment.LocalRotation );
		var frameB = childInParent.ToWorld( frameA );

		Joint joint;
		if ( j.Kind is HavokParentJointKind.Hinge or HavokParentJointKind.LimitedHinge )
		{
			var hinge = GameObject.AddComponent<HingeJoint>( false );
			hinge.LimitEnabled = j.Kind == HavokParentJointKind.LimitedHinge && j.TwistMin != j.TwistMax;
			hinge.MinAngle = j.TwistMin;
			hinge.MaxAngle = j.TwistMax;
			hinge.Friction = j.Friction;
			joint = hinge;
		}
		else
		{
			var ball = GameObject.AddComponent<BallJoint>( false );
			ball.SwingLimitEnabled = j.SwingLimit > 0;
			ball.SwingLimit = new Vector2( 0, j.SwingLimit );
			ball.TwistLimitEnabled = j.TwistMin != j.TwistMax;
			ball.TwistLimit = new Vector2( j.TwistMin, j.TwistMax );
			ball.Friction = j.Friction;
			joint = ball;
		}

		joint.Body = ParentVehicle.GameObject;
		joint.EnableCollision = false;
		joint.Attachment = Joint.AttachmentMode.LocalFrames;
		joint.LocalFrame1 = Joint.GetBodyLocalFrame( GameObject, WorldTransform.ToWorld( frameA ) );
		joint.LocalFrame2 = Joint.GetBodyLocalFrame( ParentVehicle.GameObject, ParentVehicle.WorldTransform.ToWorld( frameB ) );
		joint.Enabled = true;
	}

	public Transform MarkerWorld( string name, int instance = 0 )
	{
		var root = _renderer.IsValid() ? _renderer.WorldTransform : WorldTransform;
		if ( string.IsNullOrEmpty( name ) ) return root;
		if ( Definition?.FindMarker( name, instance ) is { } marker )
		{
			var at = new Transform( marker.Position * WorldUnits.WorldScale, marker.Rotation );
			if ( _renderer.IsValid() && _renderer.Model is { } model && marker.NodeIndex >= 0 && marker.NodeIndex < model.Bones.AllBones.Count
				&& _renderer.GetBoneObject( marker.NodeIndex ) is { IsValid: true } bone )
			{
				var bind = model.Bones.AllBones[marker.NodeIndex].LocalTransform;
				return bone.WorldTransform.ToWorld( bind.ToLocal( at ) );
			}
			return root.ToWorld( at );
		}
		if ( instance == 0 && _renderer.IsValid() && _renderer.GetAttachmentObject( name ) is { IsValid: true } attachment )
			return attachment.WorldTransform;
		return root;
	}

	IEnumerable<HavokSeat> AllSeats()
	{
		foreach ( var seat in _seats ) if ( seat.IsValid() ) yield return seat;
		foreach ( var child in _childTurrets )
			if ( child.IsValid() )
				foreach ( var seat in child._seats ) if ( seat.IsValid() ) yield return seat;
	}

	// Halo's seat choice (VehicleSeatEntry), in world units: one of the seat's entry markers on its own object must pass the entry test, then the nearest seat wins.
	HavokSeat PickSeat( PlayerController player )
	{
		if ( !player.IsValid() || IsFlipped || IsUpending ) return null;
		var camera = (System.Numerics.Vector3)(player.EyePosition / WorldUnits.WorldScale);
		var aim = (System.Numerics.Vector3)player.EyeTransform.Forward;
		// Halo measures from the unit's centre; the player's is halfway between feet and eyes.
		var centre = (player.WorldPosition + player.EyePosition) * 0.5f;
		var choice = new VehicleSeatChoice<HavokSeat>();
		foreach ( var seat in AllSeats() )
		{
			if ( seat.GetOccupant() == player ) return null;
			if ( !seat.CanEnter( player ) ) continue;
			var tag = seat.Tag;
			var owner = seat.Vehicle;
			var relative = (System.Numerics.Vector3)((player.Velocity - owner.SimVelocity) / WorldUnits.WorldScale);
			// Halo also measures to where the seat's enter animation starts; the passing entry marker stands in for it.
			var distance = centre.Distance( seat.WorldPosition );
			var passed = false;
			for ( var i = 0; owner.Definition.FindMarker( tag.EntryMarkerName, i ) is not null; i++ )
			{
				var marker = owner.MarkerWorld( tag.EntryMarkerName, i );
				if ( !VehicleSeatEntry.PassesEntryTest( tag, marker.Position / WorldUnits.WorldScale, marker.Rotation.Forward, camera, aim, relative ) ) continue;
				passed = true;
				distance = MathF.Min( distance, centre.Distance( marker.Position ) );
			}
			if ( passed ) choice.Offer( seat, seat.IsDriver, distance );
		}
		return choice.Best;
	}

	public bool CanPress( IPressable.Event e ) => e.Source is PlayerController player && (CanFlip || PickSeat( player ) is not null);

	public bool Press( IPressable.Event e )
	{
		if ( e.Source is not PlayerController player ) return false;
		if ( !CanFlip ) return PickSeat( player )?.Press( e ) ?? false;
		RequestFlip( player );
		return true;
	}

	public IPressable.Tooltip? GetTooltip( IPressable.Event e )
	{
		if ( e.Source is not PlayerController player ) return null;
		var name = Definition?.DisplayName ?? "vehicle";
		if ( CanFlip ) return new IPressable.Tooltip( $"Flip {name}", "sync", "" );
		var seat = PickSeat( player );
		if ( seat is null ) return null;
		var action = seat.IsDriver ? $"Drive {name}" : seat.IsGunner ? $"Enter {name} gunner" : $"Ride in {name}";
		return new IPressable.Tooltip( action, "directions_car", "" );
	}

	// A turret without its own simulation runs Reach's acceleration filter on the parent's velocity in its own frame, at the Halo tick.
	void TickTurretAcceleration()
	{
		if ( Definition.SeatAcceleration is not { } seat ) return;
		_turretAcceleration ??= new SeatAccelerationFilter( seat );
		var v = LocalVelocity;
		_turretAcceleration.Update( new System.Numerics.Vector3( v.x, v.y, v.z ), WorldUnits.TickInterval, WorldUnits.TicksPerSecond );
		SeatAcceleration = (Vector3)_turretAcceleration.Output;
	}

	// The driver's machine sends its space fighter look roll (radians) when it changes; the host sets it straight.
	internal void SetLookRoll( float roll )
	{
		if ( MathF.Abs( roll - _sentLookRoll ) < 0.0005f ) return;
		_sentLookRoll = roll;
		if ( Networking.IsHost ) _lookRoll = roll;
		else SendLookRoll( roll );
	}

	[Rpc.Host]
	void SendLookRoll( float roll )
	{
		var driver = Driver;
		if ( !driver.IsValid() || (Networking.IsActive && (driver.Network.Owner ?? Connection.Host) != Rpc.Caller) ) return;
		_lookRoll = float.IsFinite( roll ) ? roll : 0f;
	}

	[Rpc.Host]
	void RequestFlip( PlayerController player )
	{
		if ( !CanFlip || _sim is null || !player.IsValid() || !_body.MotionEnabled ) return;
		if ( Networking.IsActive && (player.Network.Owner ?? Connection.Host) != Rpc.Caller ) return;
		var side = Vector3.Dot( WorldRotation.Left, player.WorldPosition - Center );
		_sim.StartFlip( side > 0 );
		IsUpending = true;
		Wake();
	}

	// Host, after each tick: the discrete outputs.
	void PublishTick( HavokVehicleOutputs output )
	{
		Gear = output.Gear;
		BoostHeld = output.BoostHeld;
		TrickType = output.TrickType;
		TrickDriverFacing = (Vector3)output.TrickDriverFacing;
		SeatAcceleration = (Vector3)output.SeatAcceleration;
		Grounded = output.Grounded;
		IsUpending = output.Upending;
		AirborneTicks = output.AirborneTicks;
		SeatPower = output.SeatPower;
	}

	protected override void OnUpdate()
	{
		if ( !_renderer.IsValid() ) return;
		if ( Networking.IsHost )
		{
			var gunner = ActiveGunner;
			if ( !gunner.IsValid() ) GunAimDirection = Vector3.Zero;
			if ( IsAttachedTurret && ParentVehicle.IsValid() ) SimVelocity = ParentVehicle.SimVelocity;
			if ( _sim is null )
			{
				var powered = gunner.IsValid() && _turretEmpTime <= 0;
				var duration = powered ? Definition.GunnerPowerupTime : Definition.GunnerPowerdownTime;
				SeatPower = Math.Clamp( SeatPower + (powered ? 1 : -1) * Time.Delta / Math.Max( duration, 0.001f ), 0, 1 );
				_turretEmpTime = Math.Max( _turretEmpTime - Time.Delta, 0 );
			}
			for ( var i = 0; i < HaloTick.Advanced; i++ )
			{
				if ( _sim is null ) TickTurretAcceleration();
				var input = gunner.IsValid() ? gunner.Network.Owner ?? Connection.Local : null;
				ReadGunControls( gunner, input, gunner.IsValid() && (gunner == Driver || gunner == ParentVehicle?.Driver) );
				TickWeapon();
			}
		}
		UpdateAnimation();
		UpdateAudio();
		UpdateImpactLoop();
		TickDamage();
		DrawWeaponHud();
	}

	public void PushVelocity( Vector3 deltaVelocityInchesPerSecond )
	{
		if ( !Networking.IsHost || !_body.IsValid() || !_body.MotionEnabled ) return;
		Wake();
		_body.Velocity += deltaVelocityInchesPerSecond;
		SimVelocity = _body.Velocity;
	}

	public void Teleport( Vector3 position, Rotation rotation, Vector3 velocityInchesPerSecond )
	{
		if ( !Networking.IsHost || IsAttachedTurret ) return;
		WorldTransform = new Transform( position, rotation, WorldScale );
		if ( _body.IsValid() )
		{
			Wake();
			_body.Velocity = velocityInchesPerSecond;
			_body.AngularVelocity = Vector3.Zero;
		}
		_stepper?.Reset();
		SimVelocity = velocityInchesPerSecond;
		_overturned = 0;
		ClearTeleportInterpolation();
		if ( Networking.IsActive )
		{
			using ( Rpc.FilterExclude( Connection.Local ) ) RemoteClearTeleportInterpolation();
		}
		foreach ( var (trailer, attachment) in _childTrailers )
		{
			if ( !trailer.IsValid() ) continue;
			var target = WorldTransform.ToWorld( new Transform( attachment.LocalPosition * WorldUnits.WorldScale, attachment.LocalRotation ) );
			trailer.Teleport( target.Position, target.Rotation, velocityInchesPerSecond );
		}
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	void RemoteClearTeleportInterpolation() => ClearTeleportInterpolation();

	void ClearTeleportInterpolation()
	{
		Transform.ClearInterpolation();
		if ( _renderer.IsValid() ) _renderer.Transform.ClearInterpolation();
		_observer.Clear();
		foreach ( var seat in _seats )
			if ( seat.IsValid() && seat.GetOccupant() is { IsValid: true } rider ) rider.Transform.ClearInterpolation();
		foreach ( var child in _childTurrets )
			if ( child.IsValid() ) child.ClearTeleportInterpolation();
	}

	public void OnDamage( in DamageInfo damage ) => OnDamage( damage, globalMaterial: null );

	internal void OnDamage( in DamageInfo damage, string globalMaterial )
	{
		if ( !Networking.IsHost ) return;
		if ( ParentVehicle.IsValid() )
		{
			TakeChildDamage( damage, globalMaterial );
			return;
		}
		Wake();
		TakeDamage( damage, globalMaterial );
		var blast = damage.Tags.Has( "explosion" );
		DamageRiders( AllSeats(), damage, blast );
		if ( blast )
			PushBlast( damage );
	}

	void DamageRiders( IEnumerable<HavokSeat> seats, in DamageInfo damage, bool blast )
	{
		// The normalized vehicle tags have no rider damage fraction.
		var fraction = blast ? 1f : 0.5f;
		foreach ( var seat in seats )
		{
			if ( seat.GetOccupant() is not { IsValid: true } rider ) continue;
			var passed = new DamageInfo( damage.Damage * fraction, damage.Attacker, damage.Weapon )
			{
				Position = damage.Position, Origin = damage.Origin, Tags = damage.Tags
			};
			rider.GetComponent<Component.IDamageable>()?.OnDamage( passed );
		}
	}

	void PushBlast( in DamageInfo damage )
	{
		var speed = Math.Clamp( damage.Damage, 0, 200 ) * 0.015f * (Definition?.AccelerationScale ?? 1);
		PushVelocity( HaloPush.Velocity( HaloPush.Tip( Center - damage.Origin, 0.45f ), speed ) );
	}

	int ICameraModifier.CameraOrder => 150;
	readonly HaloObserver _observer = new();
	readonly HaloObserver.Command _pending = new();
	PlayerController _forcedThirdPerson;
	HavokSeat _cameraSeat;

	static Vector3 CameraPoint( HavokSeat seat )
	{
		var vehicle = seat.Vehicle;
		var marker = seat.Tag?.CameraMarkerName;
		if ( string.IsNullOrEmpty( marker ) ) marker = vehicle.Definition.CameraMarkerName;
		if ( string.IsNullOrEmpty( marker ) && seat.IsDriver ) marker = "camera_driver";
		if ( vehicle.Definition.FindMarker( marker ) is not null ) return vehicle.MarkerWorld( marker ).Position;
		// The Wraith's driver camera belongs to its attached mortar.
		foreach ( var turret in vehicle._childTurrets )
			if ( turret.IsValid() && turret.Definition?.FindMarker( marker ) is not null ) return turret.MarkerWorld( marker ).Position;
		return vehicle.Center;
	}

	public Vector3 AimPoint( HavokSeat seat, Vector3 look )
	{
		var start = seat.IsValid() ? CameraPoint( seat ) : Center;
		if ( seat?.Tag?.ThirdPersonCamera == true )
		{
			var heading = Rotation.FromYaw( MathF.Atan2( look.y, look.x ).RadianToDegree() );
			var track = CameraTracks.Splut( seat.CameraTrack, MathF.Asin( Math.Clamp( look.z, -1, 1 ) ) );
			var offset = heading * (track * WorldUnits.WorldScale);
			start += offset - look * Vector3.Dot( offset, look );
		}
		var root = ParentVehicle ?? this;
		var trace = Scene.Trace.Ray( start, start + look * WorldUnits.ToInches( 1000 ) )
			.IgnoreGameObjectHierarchy( root.GameObject )
			.WithoutTags( "trigger", "projectile", "debris", "ragdoll", "viewmodel" );
		foreach ( var (trailer, _) in root._childTrailers )
			if ( trailer.IsValid() ) trace = trace.IgnoreGameObjectHierarchy( trailer.GameObject );
		if ( seat?.GetOccupant() is { IsValid: true } rider ) trace = trace.IgnoreGameObjectHierarchy( rider.GameObject );
		var hit = trace.Run();
		return hit.Hit ? hit.HitPosition : hit.EndPosition;
	}

	void ResetCamera()
	{
		if ( _forcedThirdPerson.IsValid() ) _forcedThirdPerson.ThirdPerson = false;
		_forcedThirdPerson = null;
		_cameraSeat = null;
		_observer.Clear();
	}

	void ICameraModifier.ModifyCamera( CameraComponent camera, ref CameraView view )
	{
		// Each turret handles its own seat, including the turret's camera marker.
		var player = PlayerController.FindLocalPlayer()?.Controller;
		var seat = SeatOf( player );
		if ( _cameraSeat != seat && _cameraSeat is not null ) ResetCamera();
		if ( seat?.Tag?.ThirdPersonCamera != true ) return;
		_cameraSeat = seat;
		if ( !player.ThirdPerson )
		{
			_forcedThirdPerson = player;
			player.ThirdPerson = true;
		}

		var eyes = player.EyeAngles.WithRoll( 0 ).ToRotation();
		var pitch = MathF.Asin( Math.Clamp( eyes.Forward.z, -1, 1 ) );
		var track = CameraTracks.Splut( seat.CameraTrack, pitch );
		var depth = track.Length;
		_pending.Clear();
		_pending.Valid = true;
		_pending.FocusPosition = CameraPoint( seat ) / WorldUnits.WorldScale;
		_pending.Forward = eyes.Forward;
		_pending.Up = eyes.Up;
		_pending.FocusOffset = new Vector3( depth * MathF.Cos( pitch ) + track.x, -track.y, depth * MathF.Sin( pitch ) + track.z );
		_pending.FocusDistance = MathF.Max( depth, 0.6f );
		_pending.FocusVelocity = SimVelocity / (WorldUnits.WorldScale * WorldUnits.TicksPerSecond);
		_pending.Fov = view.FieldOfView.DegreeToRadian();
		_observer.Update( _pending, Time.Delta, LevelTest );
		view.Position = _observer.Position * WorldUnits.WorldScale;
		view.Rotation = Rotation.LookAt( _observer.ResultForward, _observer.ResultUp );
		camera.WorldPosition = view.Position;
		camera.WorldRotation = view.Rotation;
	}

	void ICameraModifier.PostCameraSetup( CameraComponent camera, in CameraView view ) { }

	bool LevelTest( Vector3 from, Vector3 to, out float t )
	{
		var root = ParentVehicle ?? this;
		var trace = Scene.Trace.Ray( from * WorldUnits.WorldScale, to * WorldUnits.WorldScale )
			.IgnoreGameObjectHierarchy( root.GameObject )
			.WithoutTags( "player", "playercontroller", "trigger", "projectile", "debris", "ragdoll", "viewmodel", Tag );
		foreach ( var (trailer, _) in root._childTrailers )
			if ( trailer.IsValid() ) trace = trace.IgnoreGameObjectHierarchy( trailer.GameObject );
		var hit = trace.Run();
		t = hit.Fraction;
		return hit.Hit && !hit.StartedSolid;
	}

	protected override void OnDisabled()
	{
		ResetCamera();
		CleanupAudio();
		CleanupWeapon();
	}

	protected override void OnDestroy()
	{
		CleanupAudio();
		if ( ParentVehicle.IsValid() )
		{
			ParentVehicle._childTurrets.Remove( this );
			ParentVehicle._childTrailers.RemoveAll( t => t.Vehicle == this );
		}
		if ( Networking.IsHost )
		{
			foreach ( var (trailer, _) in _childTrailers.ToArray() )
				if ( trailer.IsValid() ) trailer.GameObject.Destroy();
		}
		_childTrailers.Clear();
	}
}
