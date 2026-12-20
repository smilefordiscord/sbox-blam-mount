using System;

namespace Blam.Vehicles;

using Matrix4x4 = System.Numerics.Matrix4x4;
using Quaternion = System.Numerics.Quaternion;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

// Alien fighter (Banshee), VTOL (Hornet) and human plane (Pelican, Phantom).
public sealed partial class HavokVehicleSimulation
{
	// Halo 2 keeps the Banshee's trick, lift and dive numbers in globals instead of the tag.
	const float Halo2TrickFrequency = 1.5f, Halo2TrickDuration = 1.5f, Halo2ZeroGravitySpeed = 1.5f, Halo2FullGravitySpeed = 0.5f;
	const float Halo2StrafeBoost = 7.5f, Halo2OffStickDeceleration = 0.1f, Halo2CruisingThrottle = 0.4f, Halo2DiveScale = 0.4f;

	float fighterTurn, fighterForward, fighterSlide, fighterLift;
	// Halo 3's classic control reads the brake flag it latched last tick, then latches this tick's.
	bool fighterJumpLatched;
	int trickType, trickTicks = 254;
	float vtolAltitude;
	bool vtolAltitudeSet;
	Vector2 leftLiftAngles, rightLiftAngles;
	readonly float[] leftRotorHistory = new float[4], rightRotorHistory = new float[4];
	float planeForward, planeLeft, planeVertical;

	float TrickFrequency => Rules.IsHalo3 ? Definition.Fighter.MaximumTrickFrequency : Halo2TrickFrequency;
	float TrickDuration( int type ) => !Rules.IsHalo3 ? Halo2TrickDuration
		: type == 3 ? Definition.Fighter.LoopTrickDuration : Definition.Fighter.RollTrickDuration;
	float ZeroGravitySpeed => Rules.IsHalo3 ? Definition.Fighter.ZeroGravitySpeed : Halo2ZeroGravitySpeed;
	float FullGravitySpeed => Rules.IsHalo3 ? Definition.Fighter.FullGravitySpeed : Halo2FullGravitySpeed;
	float StrafeBoost => Rules.IsHalo3 ? Definition.Fighter.StrafeBoostScale : Halo2StrafeBoost;
	float OffStickDeceleration => Rules.IsHalo3 ? Definition.Fighter.OffStickDecelerationScale : Halo2OffStickDeceleration;
	float CruisingThrottle => Rules.IsHalo3 ? Definition.Fighter.CruisingThrottle : Halo2CruisingThrottle;
	float DiveScale => Rules.IsHalo3 ? Definition.Fighter.DiveSpeedScale : Halo2DiveScale;

	// A running trick and its eased progress: rolls ease out, the loop eases in.
	bool TrickRunning( out float progress )
	{
		progress = 0f;
		if ( trickType == 0 ) return false;
		var duration = TrickDuration( trickType );
		var elapsed = trickTicks * Dt;
		if ( duration <= 0f || elapsed >= duration ) return false;
		var x = elapsed / duration;
		progress = trickType == 3 ? x * x : 1f - (1f - x) * (1f - x);
		return true;
	}

	// Starts a trick from the stick's direction once the last one is long enough ago.
	void StartTrick( Vector3 throttle )
	{
		if ( trickTicks > MathF.Round( TrickFrequency * Rules.TicksPerSecond ) && input.Trick && !BoostHeld
			&& (MathF.Abs( throttle.X ) > 0.75f || MathF.Abs( throttle.Y ) > 0.7f) )
		{
			var a = (MathF.Atan2( throttle.Y, throttle.X ) + 4f * MathF.PI) % MathF.Tau;
			var type = a is >= 2.51327f and <= 3.76991f ? 3 : a < 0.0872665f || a > 6.19592f ? 0 : a <= 2.51327f ? 1 : 2;
			if ( type != 0 )
			{
				trickType = type;
				trickTicks = 0;
			}
		}
	}

	void FighterControl( ref Vector3 throttle )
	{
		var p = Definition.Fighter;
		// Halo 3 starts tricks in the control update; Halo 2 in the physics update, from the throttle this update leaves. Reach plays the trick block's animations instead.
		if ( Rules.AnimatedTricks ) AnimatedTrickControl();
		else if ( Rules.IsHalo3 )
		{
			trickTicks = Math.Min( trickTicks + 1, 254 );
			StartTrick( throttle );
		}

		var running = TrickRunning( out _ );
		if ( throttle.X >= 0f && throttle.X <= CruisingThrottle && (seatPower != 0f || !Rules.IsHalo3) )
			throttle.X = CruisingThrottle;
		UpdateBoost( ref throttle, running );
		if ( running && trickType is 1 or 2 )
		{
			throttle = new Vector3( 0f, trickType == 1 ? 1f : -1f, 0f );
			fighterSlide = trickType == 1 ? MathF.Abs( p.MaximumLeftSlide ) : -MathF.Abs( p.MaximumRightSlide );
		}

		var target = SteeringTarget( p.Steering, false );
		fighterTurn = SeekPosition( fighterTurn, target, p.Turning.TurnRate, p.Turning.MaximumLeftTurn, p.Turning.MaximumRightTurn );
		// The brake stops the speed and the slide; Halo 3 reads the bit it latched last tick and holds off while boost is wanted, Halo 2 while the boost fraction is up.
		var stopped = Rules.IsHalo3 ? fighterJumpLatched && !running && !boostWanted : ExplicitBrake && !running && BoostFraction <= 0f;
		fighterJumpLatched = ExplicitBrake;
		fighterForward = SeekSpeed( fighterForward, stopped ? 0f : Target( throttle.X, p.Forward ), p.Forward );
		fighterSlide = SeekSpeed( fighterSlide, stopped ? 0f : Target( throttle.Y, p.Slide ), p.Slide );
		Current.SteeringAngle = fighterTurn;
		Current.ForwardSpeedState = fighterForward;
		Current.SlideSpeedState = fighterSlide;
		var bound = fighterTurn >= 0f ? p.Turning.MaximumLeftTurn : p.Turning.MaximumRightTurn;
		Current.SteeringFraction = MathF.Abs( bound ) > 1e-6f ? fighterTurn / MathF.Abs( bound ) : 0f;
	}

	void FighterPhysics( IVehiclePhysicsWorld world, Vector3 throttle )
	{
		// Reach skips the fighter's whole update while a trick animation plays.
		if ( Rules.AnimatedTricks )
		{
			if ( AnimatedTrickPlaying )
			{
				AnimatedTrickPhysics();
				return;
			}
			EndAnimatedTrick();
		}
		var p = Definition.Fighter;
		var mass = Definition.Mass;
		var running = TrickRunning( out var progress );
		// The trick frame and the lift read the progress before the tick's timer step; Halo 2 starts tricks here and steps the timer between the two.
		var trickFrame = running;
		var frameProgress = progress;
		if ( !Rules.IsHalo3 )
		{
			StartTrick( throttle );
			trickFrame = TrickRunning( out frameProgress ) && frameProgress > 0f;
			trickTicks = Math.Min( trickTicks + 1, 254 );
			running = TrickRunning( out progress );
		}
		var rolling = running && trickType is 1 or 2;
		var velocity = state.LinearVelocity;

		var pitch = MathF.Atan2( forward.Z, new Vector2( forward.X, forward.Y ).Length() );
		var pitchScale = 1f + (pitch >= 0f ? -1f : 1f) * DiveScale * Math.Clamp( MathF.Abs( pitch ), 0f, 0.5890486f ) / 0.5890486f;
		var boost = BoostScale;
		var maximumForward = p.MaximumForwardSpeed * pitchScale * boost;
		var facing = aim;
		var referenceUp = Normalized( Vector3.UnitZ - facing * facing.Z, up );
		var referenceLeft = Normalized( Vector3.Cross( referenceUp, facing ), left );
		// Both games thrust along the hull, leaving the facing to the attitude.
		var desired = forward * (fighterForward * pitchScale * boost);

		// Boosting accelerates at the full rate unless a trick is flying or (Halo 2's brake bit, Halo 3's jump bit) the brake is held.
		var brakeBit = Rules.IsHalo3 ? input.Trick || input.Jump : ExplicitBrake;
		var accelerationScale = boosting && !trickFrame && !brakeBit ? 1f
			: fighterForward >= 0f ? fighterForward / MathF.Max( MathF.Abs( maximumForward ), 0.001f )
			: -fighterForward / MathF.Max( MathF.Abs( p.MaximumReverseSpeed ), 0.001f );
		var acceleration = FighterAcceleration( desired, velocity, referenceLeft, accelerationScale, rolling, progress, boost );

		var speed = Math.Clamp( MathF.Max( MathF.Max( MathF.Abs( fighterForward ), MathF.Abs( fighterSlide ) ), new Vector2( velocity.X, velocity.Y ).Length() ), 0f, ZeroGravitySpeed );
		var range = ZeroGravitySpeed - FullGravitySpeed;
		var lift = range != 0f ? Math.Clamp( (speed - FullGravitySpeed) / range, 0f, 1f ) : 1f;
		// Halo 3 lifts fully through a trick; Halo 2 only skips the stopped climb damping.
		if ( running && Rules.IsHalo3 ) lift = 1f;
		else if ( fighterForward == 0f && !trickFrame ) lift *= 1f - Math.Clamp( velocity.Z, 0f, 1f ) * 0.2f;
		fighterLift = lift;
		if ( Rules.FighterLiftIsForce ) acceleration.Z += lift * Gravity * Definition.GravityScale;
		else acceleration.Z *= lift;
		var force = acceleration * (mass * seatPower);

		// Dead-beat attitude: the angular velocity that closes the rotation to the target frame in pi / turn rate seconds.
		var target3 = trickFrame ? TrickFrame( facing, referenceLeft, referenceUp, frameProgress ) : Frame( facing, referenceLeft, referenceUp );
		// A driver's target frame, trick included, pitches up by the fixed gun pitch about its own left (Banshee 0.25 rad: MCC flies 14.36 degrees nose up with a level aim).
		if ( Rules.IsHalo3 && input.HasDriver && p.FixedGunPitch != 0f )
			target3 = Quaternion.Normalize( Quaternion.CreateFromAxisAngle( Vector3.Transform( Vector3.UnitY, target3 ), -p.FixedGunPitch ) * target3 );
		if ( !(trickFrame && trickType == 3) )
		{
			var bank = FighterBank( Vector3.Transform( Vector3.UnitX, target3 ), velocity, maximumForward );
			var targetForward = Vector3.Transform( Vector3.UnitX, target3 );
			target3 = Quaternion.Normalize( Quaternion.CreateFromAxisAngle( targetForward, bank ) * target3 );
		}
		var (axis, angle) = AxisAngle( Quaternion.Normalize( target3 * Quaternion.Conjugate( state.Rotation ) ) );
		var desiredOmega = axis * (angle * p.Turning.TurnRate / MathF.PI);
		var alpha = (desiredOmega - state.AngularVelocity) / Dt;
		var torque = Physics.Inertia.Times( state.Rotation, alpha ) * (p.FlyingTorqueScale * seatPower);

		foreach ( var point in Physics.AntiGravityPoints ) point.Strength = seatPower;
		ApplyForces( world, 0f, force, torque );
		Current.TrickType = running ? trickType : 0;
		Current.TrickProgress = running ? progress : 0f;
		Current.EngineFunction = Math.Clamp( MathF.Abs( fighterForward ) / MathF.Max( p.MaximumForwardSpeed * MathF.Max( Definition.Boost.PeakPower, 1f ), 0.001f ), 0f, 1f ) * seatPower;
	}

	// Both games seek the whole velocity toward the body's forward, then the slide: its rates scale with the slide's share of the forward limit, and that share of the forward seek's sideways part is dropped.
	Vector3 FighterAcceleration( Vector3 desired, Vector3 velocity, Vector3 referenceLeft, float accelerationScale, bool rolling, float progress, float boost )
	{
		var p = Definition.Fighter;
		var acceleration = TowardVelocity( desired, velocity, p.SpeedAcceleration * accelerationScale, p.SpeedDeceleration * accelerationScale );
		var lateral = Vector3.Dot( velocity, referenceLeft );
		if ( fighterForward == 0f )
		{
			var ahead = velocity - referenceLeft * lateral;
			ahead.Z = 0f;
			acceleration -= Normalized( ahead, Vector3.Zero ) * (OffStickDeceleration * MathF.Abs( p.SpeedDeceleration ));
		}
		if ( fighterForward <= 0f )
		{
			acceleration.X = Rules.IsHalo3 ? StopOvershoot( velocity.X, acceleration.X ) : Halo2StopOvershoot( velocity.X, acceleration.X );
			acceleration.Y = Rules.IsHalo3 ? StopOvershoot( velocity.Y, acceleration.Y ) : Halo2StopOvershoot( velocity.Y, acceleration.Y );
			acceleration.Z = 0f;
		}
		if ( boosting && !rolling ) return acceleration;
		var scale = rolling ? StrafeBoost * boost * (1f - progress) : 1f;
		var target = fighterSlide * scale;
		var limit = scale * p.MaximumForwardSpeed;
		var share = MathF.Abs( limit ) < 0.001f ? 0f : MathF.Abs( target / limit );
		var slide = TowardVelocity( referenceLeft * target, referenceLeft * lateral, share * p.SlideAcceleration, share * scale * p.SlideDeceleration );
		acceleration += slide - referenceLeft * (Vector3.Dot( acceleration, referenceLeft ) * share);
		if ( fighterSlide == 0f )
			acceleration -= referenceLeft * (MathF.Sign( lateral ) * MathF.Min( MathF.Abs( p.SlideDeceleration ) * OffStickDeceleration, MathF.Abs( lateral ) ));
		return acceleration;
	}

	// Both games bank by the slide and by the skid (the velocity across the facing, at least twice the turn share): bank and skid of one sign take the larger, of opposite signs they add.
	float FighterBank( Vector3 facing, Vector3 velocity, float maximumForward )
	{
		var p = Definition.Fighter;
		var upper = p.Turning.MaximumLeftTurn;
		var forwardShare = p.MaximumForwardSpeed < 0.001f ? 0f : MathF.Abs( fighterForward ) / p.MaximumForwardSpeed;
		var turnShare = upper < 0.001f ? 0f : MathF.Abs( fighterTurn / upper );
		var slideShare = p.MaximumLeftSlide < 0.001f ? 0f : fighterSlide / p.MaximumLeftSlide;
		var skid = facing.X * velocity.Y - facing.Y * velocity.X;
		skid = MathF.Abs( skid ) < 0.001f ? 0f : MathF.CopySign( MathF.Max( MathF.Abs( skid ), 2f * turnShare ), skid );
		var bank = -0.7f * slideShare * upper;
		var skidBank = MathF.Max( forwardShare, turnShare ) * upper * skid / maximumForward;
		if ( bank < 0f ) return skidBank < 0f ? MathF.Min( bank, skidBank ) : bank + skidBank;
		return skidBank >= 0f ? MathF.Max( bank, skidBank ) : bank + skidBank;
	}

	Quaternion TrickFrame( Vector3 facing, Vector3 referenceLeft, Vector3 referenceUp, float t )
	{
		var frame = Frame( facing, referenceLeft, referenceUp );
		return trickType switch
		{
			1 => Quaternion.Normalize( Quaternion.CreateFromAxisAngle( facing, -6.086836f * t + 0.19634955f ) * frame ),
			2 => Quaternion.Normalize( Quaternion.CreateFromAxisAngle( facing, 6.086836f * t - 0.19634955f ) * frame ),
			_ => Quaternion.Normalize( Quaternion.CreateFromAxisAngle( referenceLeft, -MathF.Tau * t ) * frame ),
		};
	}

	// vehicle_compute_acceleration: the limit runs from the decelerate rate to the accelerate rate by cos^2 of the angle between the correction and the desired velocity.
	Vector3 TowardVelocity( Vector3 desired, Vector3 velocity, float accelerate, float decelerate )
	{
		accelerate = MathF.Abs( accelerate );
		decelerate = MathF.Abs( decelerate );
		var acceleration = (desired - velocity) / Dt;
		var along = Vector3.Dot( acceleration, desired );
		var limit = along > 1e-4f ? decelerate + along * along / (acceleration.LengthSquared() * desired.LengthSquared()) * (accelerate - decelerate) : decelerate;
		var size = acceleration.Length();
		return size > limit && size > 0f ? acceleration * (limit / size) : acceleration;
	}

	float StopOvershoot( float velocity, float acceleration )
	{
		var next = velocity + acceleration * Dt;
		return velocity != 0f && MathF.Sign( next ) != MathF.Sign( velocity ) ? -velocity / Dt : acceleration;
	}

	// Halo 2 adds the acceleration to the velocity without dt and swaps in -velocity (per second) when the sum's sign disagrees with the acceleration's, so with no acceleration a negative component decays by 1 - dt per tick and a positive one holds.
	static float Halo2StopOvershoot( float velocity, float acceleration ) =>
		(acceleration + velocity >= 0f) != (acceleration <= 0f) ? -velocity : acceleration;

	// The VTOL's held altitude target (world z of the centre of mass); it carries over from before a driver enters, so a resumed vehicle needs it.
	public float? VtolAltitudeTarget
	{
		get => vtolAltitudeSet ? vtolAltitude : null;
		set
		{
			vtolAltitudeSet = value.HasValue;
			vtolAltitude = value ?? 0f;
		}
	}

	void VtolControl( ref Vector3 throttle )
	{
		var p = Definition.Vtol;
		throttle.Z = Math.Clamp( throttle.Z, -1f, 1f );
		var target = SteeringTarget( new SteeringControlDefinition( 0.17453292f, 1.2f ), false );
		steeringAngle = SeekPosition( steeringAngle, target, p.Turning.TurnRate, p.Turning.MaximumLeftTurn, p.Turning.MaximumRightTurn );
		SetSteeringOutputs( p.Turning );
	}

	// The player's vertical input from facing pitch, for the profile setting that flies the Hornet by look.
	public static float VtolVerticalFromPitch( VtolParams p, float pitch )
	{
		if ( pitch > p.LiftDeadAngle )
		{
			var band = p.LiftAngle - p.LiftDeadAngle;
			return MathF.Abs( band ) < 0.001f ? 1f : Math.Clamp( (pitch - p.LiftDeadAngle) / band, 0f, 1f );
		}
		if ( pitch < p.DropDeadAngle )
		{
			var band = p.DropAngle - p.DropDeadAngle;
			return MathF.Abs( band ) < 0.001f ? -1f : -Math.Clamp( MathF.Abs( (pitch - p.DropDeadAngle) / band ), 0f, 1f );
		}
		return 0f;
	}

	void VtolPhysics( IVehiclePhysicsWorld world, Vector3 throttle )
	{
		var p = Definition.Vtol;
		var mass = Definition.Mass;
		var com = state.CenterOfMass( Definition );
		if ( !vtolAltitudeSet )
		{
			vtolAltitude = com.Z;
			vtolAltitudeSet = true;
		}
		if ( MathF.Abs( throttle.Z ) >= 0.0001f )
			vtolAltitude = Math.Clamp( com.Z + throttle.Z * p.ActiveAltitudeRange, com.Z - p.ActiveAltitudeRange, com.Z + p.ActiveAltitudeRange );
		else
			vtolAltitude = Math.Clamp( vtolAltitude, com.Z - p.AltitudeRange, com.Z + p.AltitudeRange );
		var altitude = AltitudeAcceleration( state.LinearVelocity.Z, -Gravity, p.MinimumAcceleration, p.MaximumAcceleration, vtolAltitude - com.Z );

		var turn = TurnOutput( p );
		var force = Vector3.Zero;
		var torque = Vector3.Zero;
		var (leftLift, leftPosition, leftScale) = LiftVector( p, throttle, altitude, turn, p.LeftLiftMarker, p.LeftLiftPosition, com );
		var (rightLift, rightPosition, rightScale) = LiftVector( p, throttle, altitude, turn, p.RightLiftMarker, p.RightLiftPosition, com );
		foreach ( var (lift, position) in new[] { (leftLift, leftPosition), (rightLift, rightPosition) } )
		{
			var thrust = -lift * (seatPower * 0.5f * mass);
			force += thrust;
			torque += Vector3.Cross( position - com, thrust );
		}
		foreach ( var point in Physics.AntiGravityPoints ) point.Strength = seatPower;

		if ( p.Drag > 0f || p.ConstantDrag > 0f )
		{
			var speed = state.LinearVelocity.Length();
			var drag = p.Drag * speed;
			drag *= drag;
			if ( speed != 0f )
			{
				var extra = Math.Clamp( p.ConstantDrag - drag, 0f, 30f * speed );
				force += state.LinearVelocity * (-(drag + extra) * mass);
			}
		}

		var uprightAxis = Vector3.Cross( up, Vector3.UnitZ );
		if ( uprightAxis.LengthSquared() > 1e-10f )
		{
			var angle = MathF.Abs( MathF.Acos( Math.Clamp( up.Z, -1f, 1f ) ) );
			torque += Vector3.Normalize( uprightAxis ) * (p.UprightAcceleration * seatPower * MathF.Pow( p.UprightScale * angle, p.UprightExponent ) * mass);
		}

		ApplyForces( world, 0f, force, torque );

		// Rotor damping sets the velocities after the update: horizontal spin loses k per tick.
		var k = Math.Clamp( seatPower * p.Damping * (1f / 30f), 0f, 1f );
		var vertical = new Vector3( 0f, 0f, state.AngularVelocity.Z );
		state.AngularVelocity = vertical + (state.AngularVelocity - vertical) * (1f - k);

		leftLiftAngles = SeekAngles( leftLiftAngles, LiftAngles( leftLift ), p.MaximumLiftAngleAcceleration );
		rightLiftAngles = SeekAngles( rightLiftAngles, LiftAngles( rightLift ), p.MaximumLiftAngleAcceleration );
		Current.LeftLiftAngles = leftLiftAngles;
		Current.RightLiftAngles = rightLiftAngles;
		Current.LeftLift = leftScale;
		Current.RightLift = rightScale;
		var slot = GameTick & 3;
		leftRotorHistory[slot] = Math.Clamp( leftScale, 0f, 1f );
		rightRotorHistory[slot] = Math.Clamp( rightScale, 0f, 1f );
		Current.LeftRotorPower = (leftRotorHistory[0] + leftRotorHistory[1] + leftRotorHistory[2] + leftRotorHistory[3]) / 4f;
		Current.RightRotorPower = (rightRotorHistory[0] + rightRotorHistory[1] + rightRotorHistory[2] + rightRotorHistory[3]) / 4f;
		Current.EngineFunction = MathF.Max( leftScale, rightScale );
	}

	// Upward acceleration (gravity included) that reaches the target height without overshooting, clamped to the rotor limits.
	float AltitudeAcceleration( float velocity, float gravity, float minimum, float maximum, float distance )
	{
		var desired = distance / Dt - Dt * gravity;
		var brake = velocity > 0f ? gravity : gravity + maximum;
		var b = MathF.Abs( brake );
		var ticks = b < 0.0001f ? 1000f : MathF.Abs( velocity / b ) / Dt;
		var stop = MathF.Abs( Dt * ticks * velocity * 0.5f );
		if ( stop - 0.1f >= MathF.Abs( distance ) )
			desired = MathF.Sqrt( MathF.Abs( b * distance / (Dt * 0.5f) ) ) * MathF.Sign( distance ) - Dt * gravity;
		desired = MathF.Min( desired, MathF.Sqrt( b * MathF.Abs( distance ) * 2f ) );
		return Math.Clamp( (desired - velocity) / Dt, minimum, maximum );
	}

	// The yaw demand: a damped response toward the facing, scaled into rotor thrust that the two rotors' tangential rows turn into a couple.
	float TurnOutput( VtolParams p )
	{
		var facing = Horizontal( aim, Vector3.UnitX );
		var hull = Horizontal( forward, Vector3.UnitX );
		var angle = MathF.Atan2( Vector3.Cross( hull, facing ).Z, Vector3.Dot( hull, facing ) );
		var rate = state.AngularVelocity.Z;
		// Halo 3 scales both by ticks per second / 30, a 30 Hz rule kept at 60 Hz.
		var tickScale = Rules.IsHalo3 ? Rules.TicksPerSecond / 30f : 1f;
		var step = p.TurnAcceleration * Dt * tickScale;
		var velocityStep = rate * Dt * tickScale;
		float output;
		if ( step > 0.001f )
		{
			var push = MathF.Sqrt( Math.Clamp( 5f * MathF.Abs( angle ), 0f, 1f ) );
			var stop = MathF.Abs( (MathF.Abs( rate ) / step + 1f) * velocityStep * 0.5f );
			output = MathF.Abs( angle ) > stop ? MathF.Sign( angle ) * push * step + rate : -MathF.Sign( rate ) * MathF.Sqrt( 2f * MathF.Abs( angle ) * step );
		}
		else output = step + rate;
		return p.TurnScale * Math.Clamp( output - rate, -step, step );
	}

	// unit_update_aiming with no aiming velocity limit: the desired aim clipped to the aim animation's screen around the vehicle's forward and up as the tick starts.
	Vector3 AimingVector()
	{
		if ( Definition.AimingScreen is not { } screen ) return aim;
		var l = Normalized( Vector3.Cross( up, forward ), left );
		var x = Vector3.Dot( aim, forward );
		var y = Vector3.Dot( aim, l );
		var z = Vector3.Dot( aim, up );
		var yaw = MathF.Atan2( y, x );
		var pitch = MathF.Atan2( z, MathF.Sqrt( x * x + y * y ) );
		var clippedYaw = Math.Clamp( yaw, screen.MinYaw, screen.MaxYaw );
		var clippedPitch = Math.Clamp( pitch, screen.MinPitch, screen.MaxPitch );
		if ( clippedYaw == yaw && clippedPitch == pitch ) return aim;
		var c = MathF.Cos( clippedPitch );
		return forward * (c * MathF.Cos( clippedYaw )) + l * (c * MathF.Sin( clippedYaw )) + up * MathF.Sin( clippedPitch );
	}

	(Vector3 Lift, Vector3 Position, float Scale) LiftVector( VtolParams p, Vector3 throttle, float altitude, float turn, string markerName, Vector3 fallback, Vector3 com )
	{
		var marker = Definition.FindMarker( markerName );
		var position = state.Position + Vector3.Transform( marker?.Position ?? fallback, state.Rotation );
		var f = Horizontal( input.AimingVector.LengthSquared() > 1e-6f ? input.AimingVector : AimingVector(), Horizontal( forward, Vector3.UnitX ) );
		Span<Vector3> rows = stackalloc Vector3[4];
		rows[0] = -Vector3.UnitZ;
		rows[1] = f;
		rows[2] = Vector3.Cross( Vector3.UnitZ, f );
		rows[3] = Normalized( Vector3.Cross( Normalized( position - com, Vector3.UnitY ), Vector3.UnitZ ), Vector3.Zero );
		Span<float> weights = stackalloc float[4];
		weights[0] = altitude;
		weights[1] = -(p.ForwardAcceleration * throttle.X);
		weights[2] = -(throttle.Y * p.LateralAcceleration);
		weights[3] = turn;
		var lift = Vector3.Zero;
		for ( var i = 0; i < 4; i++ ) lift += rows[i] * weights[i];
		var shaped = Vector3.Zero;
		for ( var i = 0; i < 4; i++ )
		{
			var share = i < 3 ? Math.Clamp( Vector3.Dot( lift, rows[i] ) * MathF.Sign( weights[i] ), 0f, 1f ) : 1f;
			shaped += rows[i] * (share * weights[i]);
		}
		shaped *= seatPower;
		var most = MathF.Max( p.TurnAcceleration, MathF.Max( p.ForwardAcceleration, p.LateralAcceleration ) );
		var scale = most > 0f ? Math.Clamp( shaped.Length() / most, 0f, 1f ) : 0f;
		var direction = Normalized( shaped, -Vector3.UnitZ );
		var applied = position - up * p.MarkerOffset - direction * p.MarkerOffset;
		return (shaped, applied, scale);
	}

	// Rotor tilt (toward left, toward forward) that points its thrust along -lift, in the vehicle's frame.
	Vector2 LiftAngles( Vector3 lift )
	{
		var thrust = Normalized( -lift, up );
		var vertical = MathF.Max( Vector3.Dot( thrust, up ), 1e-3f );
		return new Vector2( MathF.Atan2( Vector3.Dot( thrust, left ), vertical ), MathF.Atan2( Vector3.Dot( thrust, forward ), vertical ) );
	}

	Vector2 SeekAngles( Vector2 current, Vector2 target, float rate )
	{
		if ( rate <= 0f ) return target;
		var step = rate * Dt;
		var delta = target - current;
		var size = delta.Length();
		return size > step ? current + delta * (step / size) : target;
	}

	void PlaneControl( ref Vector3 throttle )
	{
		var p = Definition.Plane;
		UpdateBoost( ref throttle, false );
		// Reach's shared control helper stops both seeks while jump is held and boost power is down.
		var stopped = Rules.PlaneBanksWithVelocity && input.Jump && BoostFraction <= 0f;
		planeForward = SeekSpeed( planeForward, stopped ? 0f : Target( throttle.X, p.Forward ), p.Forward );
		planeLeft = SeekSpeed( planeLeft, stopped ? 0f : Target( throttle.Y, p.Left ), p.Left );
		Current.ForwardSpeedState = planeForward;
		Current.SlideSpeedState = planeLeft;
	}

	void PlanePhysics( IVehiclePhysicsWorld world, Vector3 throttle )
	{
		var p = Definition.Plane;
		var mass = Definition.Mass;
		var boost = BoostScale;
		var maximum = MathF.Max( p.Forward.PositiveLimit * boost, 0.001f );
		var vertical = input.Crouch ? -1f : input.Jump ? 1f : throttle.Z;
		planeVertical = SeekSpeed( planeVertical, Target( vertical, p.Vertical ), p.Vertical );

		var f = aim;
		var referenceUp = Normalized( new Vector3( -f.X * f.Z, -f.Y * f.Z, 1f - f.Z * f.Z ), up );
		var referenceLeft = Normalized( Vector3.Cross( referenceUp, f ), left );
		Span<Vector3> axes = stackalloc Vector3[3];
		axes[0] = f;
		axes[1] = referenceLeft;
		axes[2] = referenceUp;
		Span<float> targets = stackalloc float[3];
		var sideBoost = Rules.PlaneBanksWithVelocity ? boost : 1f;
		targets[0] = planeForward * boost;
		targets[1] = planeLeft * sideBoost;
		targets[2] = planeVertical * sideBoost;
		var force = Vector3.Zero;
		for ( var i = 0; i < 3; i++ )
		{
			var share = Math.Clamp( targets[i], -maximum, maximum ) / maximum;
			share *= share * seatPower;
			var along = Vector3.Dot( state.LinearVelocity, axes[i] );
			force += axes[i] * (share * p.VelocityScale * mass * (targets[i] - along));
			if ( targets[i] == 0f )
			{
				var limits = i == 0 ? p.Forward : i == 1 ? p.Left : p.Vertical;
				var brake = -MathF.Sign( along ) * p.Drag * MathF.Abs( limits.TowardRate ) * (i == 0 ? p.VelocityScale : 1f);
				var cap = MathF.Abs( along ) * 0.1f * Rules.TicksPerSecond;
				force += axes[i] * (Math.Clamp( brake, -cap, cap ) * mass);
			}
		}

		var bank = Rules.PlaneBanksWithVelocity ? PlaneVelocityBank( p, boost, maximum, f ) : PlaneControlBank( p );
		var target = Quaternion.Normalize( Quaternion.CreateFromAxisAngle( f, bank ) * Frame( f, referenceLeft, referenceUp ) );
		var (axis, angle) = AxisAngle( Quaternion.Normalize( target * Quaternion.Conjugate( state.Rotation ) ) );
		var maximumTurn = 2.0943952f * (boosting && p.BoostedTurnScale > 0f ? p.BoostedTurnScale : 1f);
		var turnSpeed = Math.Clamp( 3f * angle / MathF.PI * maximumTurn, -maximumTurn, maximumTurn );
		var torque = (axis * turnSpeed - state.AngularVelocity) * (p.AngularAcceleration * 15f * mass);
		force *= seatPower;
		torque *= seatPower;
		foreach ( var point in Physics.AntiGravityPoints ) point.Strength = seatPower;
		ApplyForces( world, 0f, force, torque );
		Current.EngineFunction = Math.Clamp( MathF.Abs( planeForward ) / maximum, 0f, 1f ) * seatPower;
	}

	float PlaneControlBank( HumanPlaneParams p )
	{
		var leftFraction = MathF.Abs( p.Left.PositiveLimit ) > 1e-6f ? planeLeft / MathF.Abs( p.Left.PositiveLimit ) : 0f;
		var bank = -0.25f * leftFraction * p.MaximumBankAngle;
		return MathF.Abs( bank ) < 0.075f * p.MaximumBankAngle ? 0f : bank;
	}

	// Reach banks by the slide and by the velocity across the facing (scaled by the forward share left over from the slide); a slide past 7.5% of the bank wins in its own direction, otherwise the larger one.
	float PlaneVelocityBank( HumanPlaneParams p, float boost, float maximum, Vector3 facing )
	{
		var limit = p.MaximumBankAngle;
		var inverse = MathF.Abs( maximum ) < 1e-4f ? 0f : 1f / maximum;
		var leftFraction = MathF.Abs( p.Left.PositiveLimit ) < 0.001f ? 0f : planeLeft * boost / MathF.Abs( p.Left.PositiveLimit );
		var spare = MathF.Max( MathF.Abs( planeForward * boost * inverse ) - MathF.Abs( leftFraction ), 0f );
		var control = -0.25f * leftFraction * limit;
		var velocity = state.LinearVelocity;
		var skid = (facing.X * velocity.Y - facing.Y * velocity.X) * spare * limit * inverse;
		float bank;
		if ( MathF.Abs( control ) > 0.075f * limit ) bank = control < 0f ? MathF.Min( control, skid ) : MathF.Max( control, skid );
		else bank = MathF.Abs( skid ) > MathF.Abs( control ) ? skid : control;
		return Math.Clamp( bank, -limit, limit );
	}

	static Quaternion Frame( Vector3 forwardAxis, Vector3 leftAxis, Vector3 upAxis )
	{
		var basis = new Matrix4x4( forwardAxis.X, forwardAxis.Y, forwardAxis.Z, 0f, leftAxis.X, leftAxis.Y, leftAxis.Z, 0f, upAxis.X, upAxis.Y, upAxis.Z, 0f, 0f, 0f, 0f, 1f );
		return Quaternion.Normalize( Quaternion.CreateFromRotationMatrix( basis ) );
	}

	// Shortest rotation as a unit axis and an angle in [0, pi].
	static (Vector3 Axis, float Angle) AxisAngle( Quaternion rotation )
	{
		if ( rotation.W < 0f ) rotation = Quaternion.Negate( rotation );
		var vector = new Vector3( rotation.X, rotation.Y, rotation.Z );
		var sine = vector.Length();
		if ( sine < 1e-7f ) return (Vector3.UnitZ, 0f);
		return (vector / sine, 2f * MathF.Atan2( sine, rotation.W ));
	}
}
