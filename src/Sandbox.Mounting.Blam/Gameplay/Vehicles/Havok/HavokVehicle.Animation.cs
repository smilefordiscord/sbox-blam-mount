using Blam.Vehicles;
using HaloShared;

namespace HaloWeapons;

public sealed partial class HavokVehicle
{
	public float AimYaw { get; private set; }
	public float AimPitch { get; private set; }
	Vector2 _aimRate;

	enum Motion { Yaw, Pitch, Aim, Wheel, Steering, LeftLift, RightLift, Propeller, Suspension }
	// Suspension is the vehicle suspension entry whose animation poses the bone (-1 for none), Track its frames.
	readonly record struct MovingBone( GameObject Object, Transform Rest, Rotation Parent, Motion Motion, int Contact, int Suspension, HavokSuspensionTrack Track );
	readonly List<MovingBone> _movingBones = new();
	float _rotorAngle;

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
		foreach ( var bone in bones )
		{
			var go = _renderer.GetBoneObject( bone );
			if ( !go.IsValid() ) continue;
			var name = bone.Name.ToLowerInvariant();
			var rest = bone.LocalTransform;
			var parent = bone.Parent?.LocalTransform ?? global::Transform.Zero;
			var suspension = suspended.TryGetValue( bone.Name, out var s ) ? s : (-1, null);
			var animated = _movingBones.Count;
			void Animate( Motion motion, int contact = -1 )
			{
				go.Flags |= GameObjectFlags.ProceduralBone;
				_movingBones.Add( new( go, parent.ToLocal( rest ), parent.Rotation, motion, contact, suspension.Index, suspension.Track ) );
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
		}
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
		foreach ( var part in _movingBones )
		{
			if ( !part.Object.IsValid() ) continue;
			var at = part.Track is { } track ? SuspensionPose( track, SuspensionCompression( part.Suspension ) ) : part.Rest;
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
