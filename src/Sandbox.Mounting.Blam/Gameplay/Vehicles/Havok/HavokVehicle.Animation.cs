using Blam.Vehicles;
using HaloShared;

namespace HaloWeapons;

public sealed partial class HavokVehicle
{
	public float AimYaw { get; private set; }
	public float AimPitch { get; private set; }
	Vector2 _aimRate;

	enum Motion { Yaw, Pitch, Aim, Wheel, Steering, LeftLift, RightLift, Propeller, Suspension, Overlay }
	// Suspension is the vehicle suspension entry whose animation poses the bone (-1 for none), Track its frames; Overlays the object overlays and Screens the blend screens that move it.
	readonly record struct MovingBone( GameObject Object, Transform Rest, Rotation Parent, Motion Motion, int Contact, int Suspension, HavokSuspensionTrack Track,
		(int Overlay, HavokSuspensionTrack Track)[] Overlays, (int Screen, HavokSuspensionTrack Track)[] Screens );
	readonly List<MovingBone> _movingBones = new();
	float _rotorAngle;
	// Each object overlay's frame and weight this frame, the looping overlays' play position, and the frames a loop spans (its last frame repeats its first).
	float[] _overlayFrame = [], _overlayWeight = [], _overlayPlay = [];
	int[] _overlayLoop = [];
	// Each blend screen's weight and its three pose-mesh frames and their weights this frame.
	float[] _screenWeight = [], _screenBlend = [];
	int[] _screenFrames = [];
	// Each blend screen's eased yaw, pitch and weight, which move toward their sources at the screen's interpolation rate.
	float[] _screenYaw = [], _screenPitch = [], _screenEased = [];
	bool _screensStarted;
	// Reach's vtol propeller phase (gear_position), 0..1.
	float _gearPosition;
	// Reach per-seat open state and target (1 open while empty, 0 closed while occupied), plus unit-level cargo door state.
	float[] _seatOpen = [], _seatTarget = [];
	bool[] _seatOccupied = [];
	float _unitOpen, _unitOpenTarget, _unitOpenHold;

	void InitAnimation()
	{
		var bones = _renderer.Model.Bones.AllBones;
		var def = Definition;
		var turret = IsAttachedTurret || def.Kind == HavokVehicleKind.Turret;
		// Select only one yaw pivot. The Scorpion has both a turret_rotator and a turret.
		string[] pivots = [ "gun_mount_base", "turret_rotator", "rotation", "turret_seat", "turret", "rotator", "gun_mount",
			"pivot", "floater", "gun_arm", "chingun_mount", "arm", "bipod" ];
		var yaw = pivots.FirstOrDefault( name => bones.Any( b => string.Equals( b.Name, name, StringComparison.OrdinalIgnoreCase ) ) );
		if ( turret && yaw is null && bones.Any( b => b.Name == "turret_gun" ) ) yaw = "turret_base";
		var hasGun = bones.Any( b => b.Name is "gun" or "turret_pitch" or "turret_gun" or "cannon" or "left_gun" or "gun_center"
			or "turret_hull" or "chamber" or "chingun" );
		// The nodes the graph's suspension animations move, by name.
		var suspended = new Dictionary<string, (int Index, HavokSuspensionTrack Track)>( StringComparer.OrdinalIgnoreCase );
		for ( var i = 0; i < def.Suspensions.Count; i++ )
			foreach ( var track in def.Suspensions[i].Tracks )
				suspended.TryAdd( track.NodeName, (i, track) );
		var overlaid = new Dictionary<string, List<(int, HavokSuspensionTrack)>>( StringComparer.OrdinalIgnoreCase );
		for ( var i = 0; i < def.Overlays.Count; i++ )
			foreach ( var track in def.Overlays[i].Tracks )
			{
				if ( !overlaid.TryGetValue( track.NodeName, out var list ) ) overlaid[track.NodeName] = list = new();
				list.Add( (i, track) );
			}
		_overlayFrame = new float[def.Overlays.Count];
		_overlayWeight = new float[def.Overlays.Count];
		_overlayPlay = new float[def.Overlays.Count];
		_overlayLoop = def.Overlays.Select( o => Math.Max( o.FrameCount - 1, 1 ) ).ToArray();
		var screened = new Dictionary<string, List<(int, HavokSuspensionTrack)>>( StringComparer.OrdinalIgnoreCase );
		for ( var i = 0; i < def.BlendScreens.Count; i++ )
			foreach ( var track in def.BlendScreens[i].Tracks )
			{
				if ( !screened.TryGetValue( track.NodeName, out var list ) ) screened[track.NodeName] = list = new();
				list.Add( (i, track) );
			}
		_screenWeight = new float[def.BlendScreens.Count];
		_screenBlend = new float[def.BlendScreens.Count * 3];
		_screenFrames = new int[def.BlendScreens.Count * 3];
		_screenYaw = new float[def.BlendScreens.Count];
		_screenPitch = new float[def.BlendScreens.Count];
		_screenEased = new float[def.BlendScreens.Count];
		_screensStarted = false;
		if ( def.IsReach && def.Seats.Count > 0 )
		{
			_seatOpen = new float[def.Seats.Count];
			_seatTarget = new float[def.Seats.Count];
			_seatOccupied = new bool[def.Seats.Count];
			Array.Fill( _seatOpen, 1f );
			Array.Fill( _seatTarget, 1f );
		}
		foreach ( var bone in bones )
		{
			var go = _renderer.GetBoneObject( bone );
			if ( !go.IsValid() ) continue;
			var name = bone.Name.ToLowerInvariant();
			var rest = bone.LocalTransform;
			var parent = bone.Parent?.LocalTransform ?? global::Transform.Zero;
			var suspension = suspended.TryGetValue( bone.Name, out var s ) ? s : (-1, null);
			var overlays = overlaid.TryGetValue( bone.Name, out var o ) ? o.ToArray() : [];
			var screens = screened.TryGetValue( bone.Name, out var sc ) ? sc.ToArray() : [];
			var animated = _movingBones.Count;
			void Animate( Motion motion, int contact = -1 )
			{
				go.Flags |= GameObjectFlags.ProceduralBone;
				_movingBones.Add( new( go, parent.ToLocal( rest ), parent.Rotation, motion, contact, suspension.Index, suspension.Track, overlays, screens ) );
			}

			if ( def.Vtol is not null && name is "engine_l" or "engine_r" )
				Animate( name == "engine_l" ? Motion.LeftLift : Motion.RightLift );
			else if ( def.Vtol is not null && name is "rotor_l" or "rotor_r" )
				Animate( Motion.Propeller );
			else if ( name is "steering_wheel" or "steering" )
				Animate( Motion.Steering );
			else if ( name.EndsWith( "_tire" ) || name.StartsWith( "wheel_" ) || (def.Chopper is not null && name.StartsWith( "rotor_" )) )
			{
				var contact = NearestContact( rest.Position );
				if ( contact >= 0 ) Animate( Motion.Wheel, contact );
			}
			else if ( name == yaw )
				Animate( hasGun ? Motion.Yaw : Motion.Aim );
			else if ( name is "gun" or "guns" or "cannon" or "turret_pitch" or "turret_gun" or "gun_center" or "turret_hull"
				or "gun_l" or "gun_r" or "gun_left" or "gun_right" or "left_gun" or "right_gun" or "mortar" or "chamber"
				or "chingun" or "anti_air_l_pivot_arm" or "anti_air_r_pivot_arm" || (name == "barrel" && !hasGun) )
				Animate( turret && yaw is null ? Motion.Aim : Motion.Pitch );

			if ( _movingBones.Count == animated && suspension.Index >= 0 ) Animate( Motion.Suspension );
			if ( _movingBones.Count == animated && overlays.Length + screens.Length > 0 ) Animate( Motion.Overlay );
		}
	}

	// Advances each Reach seat's open/close ramp and triggers unit-level cargo doors when a passenger enters or exits.
	void UpdateSeatOpen( float dt )
	{
		if ( !Definition.IsReach || _seatOpen.Length == 0 ) return;
		var seats = Definition.Seats;
		var passengerChanged = false;
		for ( var i = 0; i < _seatOpen.Length; i++ )
		{
			var occupied = false;
			for ( var j = 0; j < _seats.Count; j++ )
			{
				var s = _seats[j];
				if ( s.IsValid() && s.Tag?.Index == i && s.GetOccupant().IsValid() )
				{
					occupied = true;
					break;
				}
			}
			if ( occupied != _seatOccupied[i] )
			{
				_seatOccupied[i] = occupied;
				if ( HavokUnitOpen.IsPassengerCargoSeat( seats[i] ) )
					passengerChanged = true;
			}
			_seatTarget[i] = occupied ? 0f : 1f;
			_seatOpen[i] = HavokSeatOpen.Step( _seatOpen[i], _seatTarget[i], seats[i].OpenTime, seats[i].CloseTime, dt );
		}
		if ( Definition.UnitOpenTime > 0f || Definition.UnitCloseTime > 0f )
			(_unitOpen, _unitOpenTarget, _unitOpenHold) = HavokUnitOpen.Step( _unitOpen, _unitOpenTarget, _unitOpenHold, passengerChanged, Definition.UnitOpenTime, Definition.UnitCloseTime, dt );
	}

	// Plays each object overlay from the vehicle's functions: a frame ratio sets the frame, otherwise it loops at its playback speed (30 frames a second at 1).
	void UpdateOverlays( float dt )
	{
		var overlays = Definition.Overlays;
		for ( var i = 0; i < overlays.Count; i++ )
		{
			var overlay = overlays[i];
			var last = Math.Max( overlay.FrameCount - 1, 0 );
			_overlayWeight[i] = overlay.WeightFunction.Length > 0 ? FunctionValue( overlay.WeightFunction ).Value : 1;
			if ( overlay.FrameFunction.Length > 0 )
			{
				_overlayFrame[i] = Math.Clamp( FunctionValue( overlay.FrameFunction ).Value, 0, 1 ) * last;
				continue;
			}
			var speed = overlay.PlaybackFunction.Length > 0 ? FunctionValue( overlay.PlaybackFunction ).Value : 1;
			_overlayPlay[i] = (_overlayPlay[i] + speed * 30f * dt) % _overlayLoop[i];
			_overlayFrame[i] = _overlayPlay[i];
		}
	}

	// Picks each Reach blend screen's frames from its yaw and pitch sources through its pose mesh, and its weight from its weight source and curve; the angles (and a spherical mesh's weight) ease at the screen's rate.
	void UpdateBlendScreens( float dt )
	{
		var screens = Definition.BlendScreens;
		for ( var i = 0; i < screens.Count; i++ )
		{
			var screen = screens[i];
			var yaw = BlendSource( screen.YawSource, screen.YawFunction );
			var pitch = BlendSource( screen.PitchSource, screen.PitchFunction );
			var weight = screen.WeightSource switch
			{
				0 => 1f,
				1 => FunctionValue( screen.WeightFunction ).Value,
				2 => SeatAccelerationFilter.Magnitude( (System.Numerics.Vector3)SeatAcceleration ),
				3 => LocalVelocity.Length,
				_ => 0f,
			};
			// Reach evaluates the weight function with its range input at 1.
			if ( !screen.WeightCurve.IsEmpty ) weight = screen.WeightCurve.Evaluate( Math.Clamp( weight, 0, 1 ), 1 );
			weight = Math.Clamp( weight, 0, 1 );
			var spherical = screen.MeshType == 2;
			if ( _screensStarted )
			{
				var share = BlendScreenEasing.Share( screen.InterpolationRate, dt, HavokVehicleRules.Reach.TicksPerSecond );
				yaw = BlendScreenEasing.Step( _screenYaw[i], yaw, share, spherical );
				pitch = BlendScreenEasing.Step( _screenPitch[i], pitch, share, false );
				if ( spherical ) weight = BlendScreenEasing.Step( _screenEased[i], weight, share, false );
			}
			_screenYaw[i] = yaw;
			_screenPitch[i] = pitch;
			_screenEased[i] = weight;
			Blam.Gen3.PoseMeshSampler.Sample( screen.MeshType, screen.MeshPoints, screen.MeshIndices, yaw, pitch,
				out _screenFrames[i * 3], out _screenFrames[i * 3 + 1], out _screenFrames[i * 3 + 2], out _screenBlend[i * 3], out _screenBlend[i * 3 + 1], out _screenBlend[i * 3 + 2] );
			_screenWeight[i] = weight;
		}
		_screensStarted = true;
	}

	// A blend screen input as Reach reads it: aim and look from the aim angles, steering only for the types that steer, velocity as local yaw and pitch, throttle from the driver's stick.
	float BlendSource( HavokBlendSource source, string function )
	{
		var velocity = LocalVelocity;
		var moving = velocity.LengthSquared >= 0.0001f * 0.0001f;
		return source switch
		{
			HavokBlendSource.ObjectFunction => FunctionValue( function ).Value,
			HavokBlendSource.AimYaw or HavokBlendSource.LookYaw => AimYaw,
			HavokBlendSource.AimPitch or HavokBlendSource.LookPitch => AimPitch,
			HavokBlendSource.Steering => Definition.Kind is HavokVehicleKind.HumanTank or HavokVehicleKind.Turret or HavokVehicleKind.Vtol ? 0 : Steering,
			HavokBlendSource.VelocityYaw => moving ? MathF.Atan2( velocity.y, velocity.x ) : 0,
			HavokBlendSource.VelocityPitch => moving ? MathF.Atan2( velocity.z, MathF.Sqrt( velocity.x * velocity.x + velocity.y * velocity.y ) ) : 0,
			HavokBlendSource.ThrottleSide => ControlThrottle.y,
			HavokBlendSource.ThrottleForward => ControlThrottle.x,
			HavokBlendSource.AccelerationYaw => SeatAccelerationFilter.Yaw( (System.Numerics.Vector3)SeatAcceleration ),
			HavokBlendSource.AccelerationPitch => SeatAccelerationFilter.Pitch( (System.Numerics.Vector3)SeatAcceleration ),
			_ => 0,
		};
	}

	// Reach's propeller phase: speed from the minimum to maximum by gear_speed, pulled toward the minimum by gear_power below 1, times flight power, wrapped to a turn.
	void UpdateGearPosition( float dt )
	{
		if ( Definition.ReachVtol is not { } p ) return;
		var speed = p.MinimumPropellerSpeed + (p.MaximumPropellerSpeed - p.MinimumPropellerSpeed) * MathF.Abs( FunctionValue( "gear_speed" ).Value );
		var power = Math.Clamp( FunctionValue( "gear_power" ).Value, 0, 1 );
		if ( MathF.Abs( power - 1 ) >= 0.0001f ) speed = power * p.MinimumPropellerSpeed + (speed - power * p.MinimumPropellerSpeed) * power;
		_gearPosition = Wrap( _gearPosition + speed * FlightPower * dt );
	}

	// A bone's pose with its overlays' changes added, each at its overlay's frame and weight.
	Transform ApplyOverlays( Transform at, (int Overlay, HavokSuspensionTrack Track)[] overlays )
	{
		foreach ( var (index, track) in overlays )
		{
			var count = track.Translations.Length;
			var weight = _overlayWeight[index];
			if ( count == 0 || weight <= 0 ) continue;
			var frame = _overlayFrame[index];
			var from = Math.Min( (int)frame, count - 1 );
			var to = Math.Min( from + 1, count - 1 );
			var t = frame - from;
			Vector3 a = track.Translations[from], b = track.Translations[to];
			Rotation ra = track.Rotations[from], rb = track.Rotations[to];
			at.Position += Vector3.Lerp( a, b, t ) * (weight * WorldUnits.WorldScale);
			at.Rotation *= Rotation.Slerp( Rotation.Identity, Rotation.Slerp( ra, rb, t ), weight );
		}
		return at;
	}

	// A bone's pose with its blend screens' changes added, each the weighted blend of its three frames at the screen's weight.
	Transform ApplyScreens( Transform at, (int Screen, HavokSuspensionTrack Track)[] screens )
	{
		foreach ( var (index, track) in screens )
		{
			var count = track.Translations.Length;
			var weight = _screenWeight[index];
			if ( count == 0 || weight <= 0 ) continue;
			var position = Vector3.Zero;
			var rotation = Rotation.Identity;
			var total = 0f;
			for ( var k = 0; k < 3; k++ )
			{
				var w = _screenBlend[index * 3 + k];
				if ( w <= 0 ) continue;
				var frame = Math.Clamp( _screenFrames[index * 3 + k], 0, count - 1 );
				total += w;
				position += (Vector3)track.Translations[frame] * w;
				rotation = Rotation.Slerp( rotation, track.Rotations[frame], w / total );
			}
			if ( total <= 0 ) continue;
			at.Position += position / total * (weight * WorldUnits.WorldScale);
			at.Rotation *= Rotation.Slerp( Rotation.Identity, rotation, weight );
		}
		return at;
	}

	// A suspension track's pose at a compression: its frames span 0 (full extension) to 1 (full compression), in s&box units.
	static Transform SuspensionPose( HavokSuspensionTrack track, float compression )
	{
		var last = track.Translations.Length - 1;
		var at = Math.Clamp( compression, 0, 1 ) * last;
		var from = Math.Min( (int)at, last );
		var to = Math.Min( from + 1, last );
		var t = at - from;
		Vector3 a = track.Translations[from], b = track.Translations[to];
		Rotation ra = track.Rotations[from], rb = track.Rotations[to];
		return new Transform( Vector3.Lerp( a, b, t ) * WorldUnits.WorldScale, Rotation.Slerp( ra, rb, t ) );
	}

	int NearestContact( Vector3 position )
	{
		var points = Definition.FrictionPoints;
		var best = float.MaxValue;
		var index = -1;
		for ( var i = 0; i < points.Count; i++ )
		{
			Vector3 point = points[i].LocalPosition * WorldUnits.WorldScale;
			var distance = (point - position).LengthSquared;
			if ( distance >= best ) continue;
			index = i;
			best = distance;
		}
		return index;
	}

	// Angles and rates stay in the tag's radians until applied to the model.
	void UpdateAim( float dt )
	{
		if ( dt <= 0 ) return;
		var look = GunAimDirection.LengthSquared > 0.001f ? WorldRotation.Inverse * GunAimDirection.Normal : Vector3.Forward;
		var yaw = MathF.Atan2( look.y, look.x );
		var pitch = MathF.Asin( Math.Clamp( look.z, -1, 1 ) );
		var error = new Vector2( MathF.IEEERemainder( yaw - AimYaw, MathF.Tau ), pitch - AimPitch );
		var acceleration = Definition.AimingAccelerationMax;
		var speed = Definition.AimingVelocityMax;
		// Halo aims instantly when either limit is zero.
		if ( acceleration <= 0 || speed <= 0 )
		{
			_aimRate = Vector2.Zero;
			AimYaw = yaw;
			AimPitch = Math.Clamp( pitch, -MathF.PI / 2, MathF.PI / 2 );
			return;
		}
		var target = error.Normal * Math.Min( speed, MathF.Sqrt( 2 * acceleration * error.Length ) );
		var change = target - _aimRate;
		_aimRate += change.Normal * Math.Min( change.Length, acceleration * dt );
		var step = _aimRate * dt;
		if ( step.Length >= error.Length && Vector2.Dot( step, error ) > 0 )
		{
			step = error;
			_aimRate = Vector2.Zero;
		}
		AimYaw = MathF.IEEERemainder( AimYaw + step.x, MathF.Tau );
		AimPitch = Math.Clamp( AimPitch + step.y, -MathF.PI / 2, MathF.PI / 2 );
	}

	void UpdateAnimation()
	{
		UpdateDrawn();
		UpdateAim( Time.Delta );
		var yaw = Rotation.FromYaw( AimYaw.RadianToDegree() );
		var pitch = Rotation.FromPitch( -AimPitch.RadianToDegree() );
		var spin = Definition.Vtol is not null ? MathF.Max( RotorPower.x, RotorPower.y ) : EngineRpm * EngineShiftDip;
		_rotorAngle = (_rotorAngle + spin * Time.Delta * 1440f) % 360f;
		UpdateSeatOpen( Time.Delta );
		UpdateOverlays( Time.Delta );
		UpdateBlendScreens( Time.Delta );
		UpdateGearPosition( Time.Delta );
		foreach ( var part in _movingBones )
		{
			if ( !part.Object.IsValid() ) continue;
			var at = part.Track is { } track ? SuspensionPose( track, SuspensionCompression( part.Suspension ) ) : part.Rest;
			if ( part.Overlays.Length > 0 ) at = ApplyOverlays( at, part.Overlays );
			if ( part.Screens.Length > 0 ) at = ApplyScreens( at, part.Screens );
			var rotation = Rotation.Identity;
			switch ( part.Motion )
			{
				case Motion.Yaw: rotation = yaw; break;
				case Motion.Pitch: rotation = pitch; break;
				case Motion.Aim: rotation = yaw * pitch; break;
				case Motion.Steering: rotation = Rotation.FromRoll( -NormalizedSteering * 90f ); break;
				case Motion.LeftLift:
				case Motion.RightLift:
					var tilt = part.Motion == Motion.LeftLift ? VtolLiftLeft : VtolLiftRight;
					rotation = Rotation.FromPitch( tilt.y.RadianToDegree() ) * Rotation.FromRoll( -tilt.x.RadianToDegree() );
					break;
				case Motion.Propeller:
					rotation = Rotation.FromYaw( _rotorAngle );
					break;
				case Motion.Wheel:
					var point = Definition.FrictionPoints[part.Contact];
					var steer = (point.Flags & HavokFrictionPointFlags.FrontTurning) != 0 ? Steering :
						(point.Flags & HavokFrictionPointFlags.RearTurning) != 0 ? -Steering : 0f;
					var turns = point.LocalPosition.X < 0 ? RearWheelPosition : WheelPosition;
					rotation = Rotation.FromYaw( steer.RadianToDegree() ) * Rotation.FromPitch( turns * 360f );
					break;
			}
			// Apply rotations about vehicle axes even when the bone's bind frame is mirrored.
			at.Rotation = part.Parent.Inverse * rotation * part.Parent * at.Rotation;
			part.Object.LocalTransform = at;
		}

		foreach ( var seat in _seats )
			if ( seat.IsValid() ) seat.LocalTransform = _renderer.WorldTransform.ToLocal( MarkerWorld( seat.Tag.MarkerName ) );

		_renderer.Attributes.Set( "HaloFunctionA", Definition.Tank is null ? Math.Clamp( EngineRpm * EngineShiftDip, 0, 1 ) : LeftTreadPosition );
		_renderer.Attributes.Set( "HaloFunctionB", Definition.Tank is null ? EngineThrottle : RightTreadPosition );
		_renderer.Attributes.Set( "HaloFunctionC", BoostFraction );
		_renderer.Attributes.Set( "HaloFunctionD", GunHeat );
	}
}
