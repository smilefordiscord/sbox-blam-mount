using System.Reflection;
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

	[Sync( SyncFlags.FromHost )] public Vector3 SimVelocity { get; set; }
	// Engine angular velocity over its maximum (Halo clamps it to 0.05..1.3), without the shift dip.
	[Sync( SyncFlags.FromHost )] public float EngineRpm { get; set; }
	[Sync( SyncFlags.FromHost )] public float EngineShiftDip { get; set; } = 1;
	[Sync( SyncFlags.FromHost )] public float EngineThrottle { get; set; }
	[Sync( SyncFlags.FromHost )] public Vector2 RotorPower { get; set; }
	[Sync( SyncFlags.FromHost )] public Vector2 SpeedState { get; set; }
	[Sync( SyncFlags.FromHost )] public float GroundSpeed { get; set; }
	[Sync( SyncFlags.FromHost )] public bool BoostHeld { get; set; }
	[Sync( SyncFlags.FromHost )] public int AirborneTicks { get; set; }
	[Sync( SyncFlags.FromHost )] public float Steering { get; set; }
	[Sync( SyncFlags.FromHost )] public float NormalizedSteering { get; set; }
	[Sync( SyncFlags.FromHost )] public float WheelPosition { get; set; }
	[Sync( SyncFlags.FromHost )] public float RearWheelPosition { get; set; }
	[Sync( SyncFlags.FromHost )] public float LeftTreadPosition { get; set; }
	[Sync( SyncFlags.FromHost )] public float RightTreadPosition { get; set; }
	[Sync( SyncFlags.FromHost )] public float Hover { get; set; }
	[Sync( SyncFlags.FromHost )] public float BoostFraction { get; set; }
	[Sync( SyncFlags.FromHost )] public int TrickType { get; set; }
	[Sync( SyncFlags.FromHost )] public float TrickProgress { get; set; }
	[Sync( SyncFlags.FromHost )] public Vector2 VtolLiftLeft { get; set; }
	[Sync( SyncFlags.FromHost )] public Vector2 VtolLiftRight { get; set; }
	[Sync( SyncFlags.FromHost )] public bool Grounded { get; set; }
	[Sync( SyncFlags.FromHost )] public bool IsUpending { get; set; }
	[Sync( SyncFlags.FromHost )] public float SeatPower { get; set; }
	[Sync( SyncFlags.FromHost )] public Vector3 GunAimDirection { get; set; }
	[Sync( SyncFlags.FromHost )] public float GunHeat { get; set; }
	[Sync( SyncFlags.FromHost )] public bool GunOverheated { get; set; }
	[Sync( SyncFlags.FromHost )] public bool GunReloading { get; set; }
	[Sync( SyncFlags.FromHost )] public float SlidingFraction { get; set; }
	[Sync( SyncFlags.FromHost )] public bool Frozen { get; set; }
	[Sync( SyncFlags.FromHost )] int Gear { get; set; } = -1;
	[Sync( SyncFlags.FromHost )] ulong Suspension { get; set; }

	HavokVehicleDefinition _definition;
	HavokVehicleSimulation _sim;
	HavokVehicleWorld _world;
	float _simTime;
	SkinnedModelRenderer _renderer;
	ModelCollider _collider;
	Rigidbody _body;
	float _overturned;
	readonly List<HavokVehicle> _childTurrets = new();
	readonly List<HavokSeat> _seats = new();

	public HavokVehicleDefinition Definition => _definition ??= HavokVehicleCatalog.Get( GameIdent, VehicleTag, Variant );
	public HavokVehicle ParentVehicle { get; internal set; }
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
			var physics = $"{path}_physics.vmdl";
			if ( GameIdent == "halo2" && Sandbox.Mounting.Directory.Get( GameIdent )?.GetByPath( physics ) is not null
				&& Model.Load( physics ) is { IsError: false, Physics.Parts.Count: > 0 } hull ) model = hull;
			_collider = GetOrAddComponent<ModelCollider>();
			_collider.Model = model;
			_collider.Static = false;
			_body = GetOrAddComponent<Rigidbody>();
			_body.Gravity = false;
			_body.MotionEnabled = Networking.IsHost && def.Kind != HavokVehicleKind.Turret;
			_body.MassOverride = Math.Clamp( def.Mass, 50f, 100000f );
			_body.MassCenterOverride = def.CenterOfMass * WorldUnits.WorldScale;
			_body.OverrideMassCenter = true;
			// Halo's Havok body damps by the phmo values only where the game's rules say so; the simulation adds none of its own.
			var damped = HavokVehicleRules.For( def.Game ).BodyDamping;
			_body.LinearDamping = damped ? def.LinearDamping : 0;
			_body.AngularDamping = damped ? def.AngularDamping : 0;
			_collider.Friction = def.HullFriction;
			_collider.Elasticity = def.HullRestitution;
			if ( def.Kind != HavokVehicleKind.Turret )
			{
				_sim = new HavokVehicleSimulation( def );
				_world = new HavokVehicleWorld( Scene, GameObject );
			}
			BuildTurrets( def );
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
		// Networked turrets need their own identity for their synced gun state and RPCs.
		if ( GameObject.Network.Active && !Networking.IsHost ) return;
		foreach ( var child in def.ChildTurrets )
		{
			var go = new GameObject( GameObject, false, Path.GetFileNameWithoutExtension( child.VehicleTagPath ) );
			// The reader already composed the parent marker with the inverse child marker.
			go.LocalTransform = new Transform( child.LocalPosition * WorldUnits.WorldScale, child.LocalRotation );
			var turret = go.AddComponent<HavokVehicle>();
			turret.GameIdent = GameIdent;
			turret.VehicleTag = child.VehicleTagPath;
			turret.IsAttachedTurret = true;
			turret.ParentVehicle = this;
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

	HavokSeat PickSeat( PlayerController player )
	{
		if ( !player.IsValid() || IsFlipped || IsUpending ) return null;
		var middle = (player.WorldPosition + player.EyeTransform.Position) * 0.5f;
		var best = float.MaxValue;
		HavokSeat picked = null;
		foreach ( var seat in AllSeats() )
		{
			if ( seat.GetOccupant() == player ) return null;
			if ( !seat.CanEnter( player ) ) continue;
			var distance = middle.Distance( seat.WorldPosition );
			var entry = seat.Tag.EntryMarkerName;
			var owner = seat.Vehicle;
			// Turret entry markers can be on the hull, beside the gunner's step.
			if ( owner.Definition.FindMarker( entry ) is null && owner.ParentVehicle.IsValid() ) owner = owner.ParentVehicle;
			if ( seat.IsGunner && !seat.IsDriver && owner.Definition.FindMarker( entry ) is null ) entry = "gunner_enter";
			if ( owner.Definition.FindMarker( entry ) is not null )
				distance = Math.Min( distance, player.WorldPosition.Distance( owner.MarkerWorld( entry ).Position ) );
			if ( seat.IsDriver ) distance /= 1.5f;
			if ( distance >= best ) continue;
			picked = seat;
			best = distance;
		}
		return picked;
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

	[Rpc.Host]
	void RequestFlip( PlayerController player )
	{
		if ( !CanFlip || _sim is null || !player.IsValid() || !_body.MotionEnabled ) return;
		if ( Networking.IsActive && (player.Network.Owner ?? Connection.Host) != Rpc.Caller ) return;
		var side = Vector3.Dot( WorldRotation.Left, player.WorldPosition - Center );
		_sim.StartFlip( side > 0 );
		IsUpending = true;
		_body.Sleeping = false;
	}

	static Vector2 _testThrottle;
	static RealTimeUntil _testFor;

	[ConCmd( "halo_havok_drive" )]
	public static void TestDrive( float forward, float left, float seconds )
	{
		_testThrottle = new Vector2( forward, left );
		_testFor = seconds;
	}

	static float Axis( Connection input, string positive, string negative ) =>
		(input.Down( positive ) ? 1 : 0) - (input.Down( negative ) ? 1 : 0);

	HavokVehicleControls ReadControls()
	{
		var driver = Driver;
		var gunner = ActiveGunner;
		var controls = new HavokVehicleControls { HasGunner = gunner.IsValid() && gunner != driver };
		if ( !driver.IsValid() || (driver.Network.Owner ?? Connection.Local) is not { } input ) return controls;
		var throttle = _testFor > 0 ? _testThrottle : new Vector2( Axis( input, "Forward", "Backward" ), Axis( input, "Left", "Right" ) );
		controls.HasDriver = true;
		controls.Throttle = throttle.Length > 1 ? throttle.Normal : throttle;
		controls.DesiredFacing = driver.EyeTransform.Forward;
		controls.LocalDriver = driver.Network.Owner is null || driver.Network.Owner == Connection.Local;
		controls.Jump = input.Down( "Jump" );
		controls.Crouch = input.Down( "Duck" );
		controls.Vertical = Axis( input, "Jump", "Duck" );
		// Halo binds tricks to jump; Halo 2 also has its own e-brake and brake buttons, which jump and duck stand in for on wheeled vehicles.
		controls.Trick = controls.Jump;
		var secondaryBoost = Definition.Kind is HavokVehicleKind.AlienScout or HavokVehicleKind.Chopper;
		controls.Boost = Definition.HasBoost && (input.Down( "Run" ) || (secondaryBoost && input.Down( "attack2" )));
		controls.EBrake = IsHalo2 && controls.Jump;
		return controls;
	}

	static readonly Dictionary<Type, MethodInfo> GrabTests = new();

	bool PhysgunHolds()
	{
		foreach ( var player in Scene.GetAllComponents<PlayerController>() )
		{
			foreach ( var weapon in player.GameObject.GetComponentsInChildren<BaseCombatWeapon>() )
			{
				var type = weapon.GetType();
				if ( type.Name != "Physgun" ) continue;
				if ( !GrabTests.TryGetValue( type, out var test ) )
					GrabTests[type] = test = type.GetMethod( "IsGrabbing", BindingFlags.Instance | BindingFlags.Public, [typeof( GameObject )] );
				if ( test?.Invoke( weapon, [GameObject] ) is true ) return true;
			}
		}
		return false;
	}

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost || _sim is null || !_body.IsValid() ) return;
		Frozen = !_body.MotionEnabled;
		if ( Frozen || PhysgunHolds() )
		{
			SimVelocity = Frozen ? Vector3.Zero : _body.Velocity;
			_overturned = 0;
			return;
		}

		// Halo's vehicle code runs once per 30 Hz tick; the body keeps its velocity between ticks.
		_simTime += Time.Delta;
		var tick = 1f / WorldUnits.TicksPerSecond;
		var ran = false;
		while ( _simTime >= tick )
		{
			_simTime -= tick;
			var state = new HavokVehicleBodyState
			{
				Position = _body.WorldPosition / WorldUnits.WorldScale,
				Rotation = _body.WorldRotation,
				LinearVelocity = _body.Velocity / WorldUnits.WorldScale,
				AngularVelocity = _body.AngularVelocity
			};
			_sim.Tick( ref state, _world, ReadControls() );
			_body.Velocity = state.LinearVelocity * WorldUnits.WorldScale;
			_body.AngularVelocity = state.AngularVelocity;
			ran = true;
		}
		SimVelocity = _body.Velocity;
		if ( !ran ) return;
		PublishOutputs( _sim.Current );

		// Inverted hovercraft have no active suspension. Check the resting hull as well.
		if ( _sim.Current.UpsideDown && !Grounded )
		{
			var bounds = _collider.GetWorldBounds();
			var floor = _world.Raycast( bounds.Center / WorldUnits.WorldScale, bounds.Center.WithZ( bounds.Mins.z - 3 ) / WorldUnits.WorldScale );
			Grounded = floor.Hit && floor.Normal.Z > 0;
		}
		_overturned = _sim.Current.UpsideDown && Grounded && !IsUpending ? _overturned + Time.Delta : 0;
		if ( _overturned <= 0 ) return;
		foreach ( var seat in AllSeats() )
		{
			if ( seat.GetOccupant() is not { IsValid: true } rider || _overturned < seat.Tag.TurnoverTime ) continue;
			seat.PlaceExits( rider );
			seat.Eject( rider );
		}
	}

	void PublishOutputs( HavokVehicleOutputs output )
	{
		var maximum = output.EngineMaximumAngularVelocity;
		EngineRpm = maximum > 0 ? output.EngineAngularVelocity / maximum : 0;
		EngineShiftDip = output.EngineShiftDip;
		EngineThrottle = output.EngineThrottle;
		Gear = output.Gear;
		Steering = output.SteeringAngle;
		NormalizedSteering = output.SteeringFraction;
		WheelPosition = output.WheelTurns - MathF.Floor( output.WheelTurns );
		RearWheelPosition = output.RearWheelTurns - MathF.Floor( output.RearWheelTurns );
		var circumference = MathF.Max( output.WheelCircumference, 0.001f );
		LeftTreadPosition = output.LeftTreadDistance / circumference - MathF.Floor( output.LeftTreadDistance / circumference );
		RightTreadPosition = output.RightTreadDistance / circumference - MathF.Floor( output.RightTreadDistance / circumference );
		Hover = output.Hover;
		BoostFraction = output.BoostFraction;
		BoostHeld = output.BoostHeld;
		TrickType = output.TrickType;
		TrickProgress = output.TrickProgress;
		VtolLiftLeft = output.LeftLiftAngles;
		VtolLiftRight = output.RightLiftAngles;
		RotorPower = new Vector2( output.LeftRotorPower, output.RightRotorPower );
		SpeedState = new Vector2( output.ForwardSpeedState, output.SlideSpeedState );
		Grounded = output.Grounded;
		SeatPower = output.SeatPower;
		SlidingFraction = output.SlidingFraction;
		IsUpending = output.Upending;
		AirborneTicks = output.AirborneTicks;

		var speed = 0f;
		var grounded = 0;
		for ( var i = 0; i < output.WheelSpeed.Length; i++ )
		{
			if ( !output.WheelGrounded[i] ) continue;
			speed += MathF.Abs( output.WheelSpeed[i] );
			grounded++;
		}
		GroundSpeed = grounded > 0 ? speed / grounded : 0;

		// Four bits per contact keep suspension travel in a single synced value.
		ulong packed = 0;
		for ( var i = 0; i < Math.Min( output.WheelCompressionFraction.Length, 16 ); i++ )
			packed |= (ulong)MathF.Round( output.WheelCompressionFraction[i] * 15f ) << (4 * i);
		Suspension = packed;
	}

	protected override void OnUpdate()
	{
		if ( !_renderer.IsValid() ) return;
		if ( Networking.IsHost )
		{
			var gunner = ActiveGunner;
			if ( !gunner.IsValid() ) GunAimDirection = Vector3.Zero;
			if ( ParentVehicle.IsValid() ) SimVelocity = ParentVehicle.SimVelocity;
			if ( _sim is null )
			{
				var duration = gunner.IsValid() ? Definition.GunnerPowerupTime : Definition.GunnerPowerdownTime;
				SeatPower = Math.Clamp( SeatPower + (gunner.IsValid() ? 1 : -1) * Time.Delta / Math.Max( duration, 0.001f ), 0, 1 );
			}
			for ( var i = 0; i < HaloTick.Advanced; i++ )
			{
				var input = gunner.IsValid() ? gunner.Network.Owner ?? Connection.Local : null;
				ReadGunControls( gunner, input, gunner.IsValid() && (gunner == Driver || gunner == ParentVehicle?.Driver) );
				TickWeapon();
			}
		}
		UpdateAnimation();
		UpdateAudio();
		DrawWeaponHud();
	}

	public void PushVelocity( Vector3 deltaVelocityInchesPerSecond )
	{
		if ( !Networking.IsHost || !_body.IsValid() || !_body.MotionEnabled ) return;
		_body.Sleeping = false;
		_body.Velocity += deltaVelocityInchesPerSecond;
		SimVelocity = _body.Velocity;
	}

	public void Teleport( Vector3 position, Rotation rotation, Vector3 velocityInchesPerSecond )
	{
		if ( !Networking.IsHost || IsAttachedTurret ) return;
		WorldTransform = new Transform( position, rotation, WorldScale );
		if ( _body.IsValid() )
		{
			_body.Sleeping = false;
			_body.Velocity = velocityInchesPerSecond;
			_body.AngularVelocity = Vector3.Zero;
		}
		SimVelocity = velocityInchesPerSecond;
		_overturned = 0;
		ClearTeleportInterpolation();
		if ( Networking.IsActive )
		{
			using ( Rpc.FilterExclude( Connection.Local ) ) RemoteClearTeleportInterpolation();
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

	public void OnDamage( in DamageInfo damage )
	{
		if ( !Networking.IsHost ) return;
		if ( ParentVehicle.IsValid() )
		{
			ParentVehicle.OnDamage( damage );
			return;
		}
		var blast = damage.Tags.Has( "explosion" );
		// The normalized vehicle tags have no rider damage fraction.
		var fraction = blast ? 1f : 0.5f;
		foreach ( var seat in AllSeats() )
		{
			if ( seat.GetOccupant() is not { IsValid: true } rider ) continue;
			var passed = new DamageInfo( damage.Damage * fraction, damage.Attacker, damage.Weapon )
			{
				Position = damage.Position, Origin = damage.Origin, Tags = damage.Tags
			};
			rider.GetComponent<Component.IDamageable>()?.OnDamage( passed );
		}
		if ( blast )
		{
			var speed = Math.Clamp( damage.Damage, 0, 200 ) * 0.015f * (Definition?.AccelerationScale ?? 1);
			PushVelocity( HaloPush.Velocity( HaloPush.Tip( Center - damage.Origin, 0.45f ), speed ) );
		}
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
		var trace = Scene.Trace.Ray( start, start + look * WorldUnits.ToInches( 1000 ) )
			.IgnoreGameObjectHierarchy( (ParentVehicle ?? this).GameObject )
			.WithoutTags( "trigger", "projectile", "debris", "ragdoll", "viewmodel" );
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
		var hit = Scene.Trace.Ray( from * WorldUnits.WorldScale, to * WorldUnits.WorldScale )
			.IgnoreGameObjectHierarchy( (ParentVehicle ?? this).GameObject )
			.WithoutTags( "player", "playercontroller", "trigger", "projectile", "debris", "ragdoll", "viewmodel", Tag ).Run();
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
		if ( ParentVehicle.IsValid() ) ParentVehicle._childTurrets.Remove( this );
	}
}
