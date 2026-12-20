using System;
using Blam.Gen3.Tags;

namespace Blam.Vehicles;

using Quaternion = System.Numerics.Quaternion;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

// Reach's vtol (Falcon): hover/cruise parameters blended by a speed state, vertical thrust along the hull's up with an altitude lock, two rotors for travel and yaw, a landing state machine, and a reference frame the body is steered toward.
public sealed partial class HavokVehicleSimulation
{
	public enum ReachVtolLanding { Flying, Landing, Landed, TakingOff }

	const float NoAltitudeLock = -float.MaxValue;

	float reachSpeedState, reachSpeedBlend, reachClimbAcceleration, reachLockAltitude = NoAltitudeLock;
	bool reachLockLatched = true, reachVerticalHeld = true, reachGearGrounded;
	int reachLandingTimer;
	ReachVtolLanding reachLanding;
	// The frame the vtol flies by: its spin integrates into it each tick and the body is turned toward it.
	Quaternion reachFrame = Quaternion.Identity;
	Vector3 reachFrameSpin;
	int reachFrameTick = int.MinValue;
	bool reachFrameSeeded;
	Vector2 reachLeftAngles, reachLeftRenderAngles, reachRightAngles, reachRightRenderAngles;
	Vector2 reachLeftAngleSpeed, reachLeftRenderAngleSpeed, reachRightAngleSpeed, reachRightRenderAngleSpeed;
	Gen3Function reachTrigger, reachDescentBoost, reachSpeedCeiling, reachSpeedAcceleration, reachBlend;

	// The landing state and the altitude lock target (world z of the centre of mass), for hosts and tests.
	public ReachVtolLanding ReachLanding => reachLanding;
	public float? ReachAltitudeLock => reachLockAltitude == NoAltitudeLock ? null : reachLockAltitude;

	void ReachVtolControl()
	{
		var p = Definition.ReachVtol;
		var target = SteeringTarget( new SteeringControlDefinition( 0.17453292f, 1.2f ), false );
		steeringAngle = SeekPosition( steeringAngle, target, p.Turning.TurnRate, p.Turning.MaximumLeftTurn, p.Turning.MaximumRightTurn );
		SetSteeringOutputs( p.Turning );
		// An empty vtol drops its altitude lock and waits for the button and the vertical input to be let go.
		if ( !input.HasDriver )
		{
			reachLockAltitude = NoAltitudeLock;
			reachLockLatched = true;
			reachVerticalHeld = true;
		}
	}

	void ReachVtolPhysics( IVehiclePhysicsWorld world, Vector3 unitThrottle )
	{
		var p = Definition.ReachVtol;
		var mass = Definition.Mass;
		var gravity = Gravity;
		var real = state;
		var com = real.CenterOfMass( Definition );
		reachTrigger ??= new Gen3Function( p.TriggerToThrottleFunction ?? [] );
		reachDescentBoost ??= new Gen3Function( p.DescentToBoostFunction ?? [] );

		var parameters = ReachSpeedParameters( p, unitThrottle.X );
		// The vtol computes on its reference frame and, while powered, its own spin; a new vtol's frame starts at its body.
		if ( !reachFrameSeeded ) reachFrame = real.Rotation;
		reachFrameSeeded = true;
		var body = real;
		body.Rotation = reachFrame;
		if ( seatPower > 0f ) body.AngularVelocity = reachFrameSpin;
		state = body;
		Physics.Begin( state, false );
		var frameUp = state.Up;

		var throttle = unitThrottle;
		ReachLandingUpdate( p, ref throttle, real );
		var power = ReachFlightPower( p );

		reachClimbAcceleration = p.VerticalDecelerationTime > 0f ? reachClimbAcceleration - p.MaximumUpAcceleration / p.VerticalDecelerationTime * Dt : 0f;
		var velocity = real.LinearVelocity;
		var descentBoost = velocity.Z < 0f && p.MaximumDownwardSpeed > 0f ? reachDescentBoost.Evaluate( -(velocity.Z / p.MaximumDownwardSpeed) ) : 1f;

		// The altitude lock button toggles on its press: lock at the current height, or let go.
		if ( input.AltitudeLock )
		{
			if ( !reachLockLatched ) reachLockAltitude = reachLockAltitude == NoAltitudeLock ? com.Z : NoAltitudeLock;
			reachLockLatched = true;
		}
		else reachLockLatched = false;

		float vertical;
		if ( MathF.Abs( throttle.Z ) >= 0.1f )
		{
			if ( reachVerticalHeld && reachLockAltitude != NoAltitudeLock ) vertical = power;
			else
			{
				if ( throttle.Z > 0f ) throttle.Z = reachTrigger.Evaluate( throttle.Z ) * descentBoost;
				vertical = (throttle.Z >= 0f ? p.MaximumUpAcceleration : p.MaximumDownAcceleration) * throttle.Z;
				reachClimbAcceleration = vertical > 0f ? MathF.Max( vertical, reachClimbAcceleration ) : 0f;
				reachLockAltitude = NoAltitudeLock;
			}
			reachVerticalHeld = true;
		}
		else
		{
			// Let go, the climb fades out over the deceleration time and never lifts more than gravity.
			reachClimbAcceleration = MathF.Max( reachClimbAcceleration, 0f );
			vertical = MathF.Min( reachClimbAcceleration, gravity );
			reachVerticalHeld = false;
		}
		if ( reachLockAltitude != NoAltitudeLock )
		{
			vertical = frameUp.Z > 0.0001f ? (gravity - p.AltitudeLockVelocityCoefficient * velocity.Z + (reachLockAltitude - com.Z) * p.AltitudeLockOffsetCoefficient) / frameUp.Z : 0f;
			vertical *= descentBoost;
			var most = descentBoost * p.MaximumUpAcceleration;
			if ( vertical < 0f ) vertical = 0f;
			if ( vertical >= most ) vertical = most;
		}

		var force = Vector3.Zero;
		var torque = Vector3.Zero;
		float leftScale = 0f, rightScale = 0f;
		if ( seatPower != 0f )
		{
			var turn = ReachTurnWeight( p, power );
			var (leftLift, leftPosition) = ReachRotorLift( p, parameters, throttle, turn, p.LeftLiftMarker, real, com, ref leftScale, ref reachLeftAngles, ref reachLeftAngleSpeed, ref reachLeftRenderAngles, ref reachLeftRenderAngleSpeed );
			var (rightLift, rightPosition) = ReachRotorLift( p, parameters, throttle, turn, p.RightLiftMarker, real, com, ref rightScale, ref reachRightAngles, ref reachRightAngleSpeed, ref reachRightRenderAngles, ref reachRightRenderAngleSpeed );
			foreach ( var (lift, position) in new[] { (leftLift, leftPosition), (rightLift, rightPosition) } )
			{
				var thrust = -lift * (seatPower * 0.5f * mass);
				force += thrust;
				torque += Vector3.Cross( position - com, thrust );
			}
		}

		// The landing gear springs carry the vtol while it flies and lands, not once down or lifting off.
		var gearStrength = (reachLanding == ReachVtolLanding.TakingOff ? 0f : power) * seatPower;
		foreach ( var point in Physics.AntiGravityPoints ) point.Strength = gearStrength;

		if ( parameters.DragCoefficient > 0f || parameters.ConstantDeceleration > 0f )
		{
			var speed = velocity.Length();
			var drag = speed * parameters.DragCoefficient;
			drag *= drag;
			if ( speed != 0f )
			{
				var extra = MathF.Max( MathF.Min( parameters.ConstantDeceleration - drag, Rules.TicksPerSecond * speed ), 0f );
				force += velocity * (-(extra + drag) * mass);
			}
		}

		if ( reachLanding != ReachVtolLanding.Landed )
		{
			var axis = Vector3.Cross( frameUp, Vector3.UnitZ );
			var length = axis.Length();
			if ( length != 0f )
			{
				var angle = MathF.Acos( Math.Clamp( frameUp.Z, -1f, 1f ) );
				var upright = MathF.Pow( MathF.Abs( angle ) * parameters.MagicAngularAccelerationScale, parameters.MagicAngularAccelerationExponent );
				torque += axis / length * (upright * parameters.MagicAngularAccelerationK * mass * seatPower * power);
			}
		}

		force += frameUp * (vertical * mass);
		var share = vertical >= 0f ? vertical / p.MaximumUpAcceleration : -(vertical / p.MaximumDownAcceleration);
		var leftOut = MathF.Min( share + leftScale, 1f );
		var rightOut = MathF.Min( share + rightScale, 1f );
		if ( seatPower == 0f )
		{
			force = Vector3.Zero;
			torque = Vector3.Zero;
		}
		ApplyForces( world, 0f, force, torque );

		var linear = state.LinearVelocity;
		var spin = state.AngularVelocity;
		if ( reachLanding == ReachVtolLanding.Landed )
		{
			// Down, the body takes the update's velocities and the frame stops spinning.
			reachFrameSpin = Vector3.Zero;
			state = real;
			state.LinearVelocity = linear;
			state.AngularVelocity = spin;
		}
		else
		{
			// Rotor damping cuts the horizontal spin by k each tick.
			var k = Math.Clamp( parameters.RotorDamping * seatPower * Dt, 0f, 1f );
			var verticalSpin = new Vector3( 0f, 0f, spin.Z );
			spin = verticalSpin + (spin - verticalSpin) * (1f - k);
			state = real;
			if ( seatPower != 0f )
			{
				state.LinearVelocity = linear;
				state.AngularVelocity = ReachFollowFrame( spin, real.Rotation );
			}
			reachFrameSpin = spin;
		}

		var count = 0;
		foreach ( var point in Physics.AntiGravityPoints ) if ( point.Active ) count++;
		reachGearGrounded = count == Physics.AntiGravityPoints.Length;

		var slot = GameTick & 3;
		leftRotorHistory[slot] = Math.Clamp( (int)(power * leftOut * 255f), 0, 255 ) / 255f;
		rightRotorHistory[slot] = Math.Clamp( (int)(power * rightOut * 255f), 0, 255 ) / 255f;
		Current.LeftRotorPower = (leftRotorHistory[0] + leftRotorHistory[1] + leftRotorHistory[2] + leftRotorHistory[3]) / 4f;
		Current.RightRotorPower = (rightRotorHistory[0] + rightRotorHistory[1] + rightRotorHistory[2] + rightRotorHistory[3]) / 4f;
		Current.LeftLift = leftOut;
		Current.RightLift = rightOut;
		Current.LeftLiftAngles = reachLeftRenderAngles;
		Current.RightLiftAngles = reachRightRenderAngles;
		Current.EngineFunction = MathF.Max( Current.LeftRotorPower, Current.RightRotorPower );
		Current.FlightPower = power;
		Current.SpeedBlend = reachSpeedBlend;
		Current.LandingState = (int)reachLanding;
	}

	// The speed state climbs by the acceleration function of the throttle (capped by the forward speed's ceiling) and picks the hover/cruise blend.
	VtolSpeedParameters ReachSpeedParameters( ReachVtolParams p, float throttle )
	{
		reachSpeedCeiling ??= new Gen3Function( p.SpeedThrottleCeilingFunction ?? [] );
		reachSpeedAcceleration ??= new Gen3Function( p.InterpolationAccelerationFunction ?? [] );
		reachBlend ??= new Gen3Function( p.InterpolationFunction ?? [] );
		if ( reachLanding != ReachVtolLanding.Flying ) throttle = 0f;
		if ( MathF.Abs( p.InterpolationSpeedDomain ) >= 0.0001f )
		{
			var speed = MathF.Min( MathF.Max( Vector3.Dot( state.LinearVelocity, state.Forward ) / p.InterpolationSpeedDomain, 0f ), 1f );
			throttle = MathF.Min( throttle, reachSpeedCeiling.Evaluate( speed ) );
		}
		throttle = Math.Clamp( throttle, 0f, 1f );
		reachSpeedState = Math.Clamp( reachSpeedState + reachSpeedAcceleration.Evaluate( throttle ) * Dt, 0f, 1f );
		var t = reachSpeedBlend = Math.Clamp( reachBlend.Evaluate( reachSpeedState ), 0f, 1f );
		var a = p.Hover;
		var b = p.Cruise;
		float Mix( float x, float y ) => x * (1f - t) + y * t;
		return new VtolSpeedParameters( Mix( a.RotorDamping, b.RotorDamping ), Mix( a.MaximumLeftAcceleration, b.MaximumLeftAcceleration ),
			Mix( a.MaximumForwardAcceleration, b.MaximumForwardAcceleration ), Mix( a.DragCoefficient, b.DragCoefficient ),
			Mix( a.ConstantDeceleration, b.ConstantDeceleration ), Mix( a.MagicAngularAccelerationExponent, b.MagicAngularAccelerationExponent ),
			Mix( a.MagicAngularAccelerationScale, b.MagicAngularAccelerationScale ), Mix( a.MagicAngularAccelerationK, b.MagicAngularAccelerationK ) );
	}

	// 1 flying, 0 down; landing runs it down over the landing time and taking off up over the takeoff time.
	float ReachFlightPower( ReachVtolParams p ) => reachLanding switch
	{
		ReachVtolLanding.Landing => p.LandingTime > 0f ? reachLandingTimer / (Rules.TicksPerSecond * p.LandingTime) : 0f,
		ReachVtolLanding.Landed => 0f,
		ReachVtolLanding.TakingOff => p.TakeoffTime > 0f ? 1f - reachLandingTimer / (Rules.TicksPerSecond * p.TakeoffTime) : 1f,
		_ => 1f,
	};

	int SecondsToTicks( float seconds )
	{
		var ticks = Rules.TicksPerSecond * seconds;
		return (int)((ticks >= 0f ? 0.5f : -0.5f) + ticks);
	}

	// Lands when every gear point touches, the stick is centred and the body is slower than the landing velocities; lifts off on climb input.
	void ReachLandingUpdate( ReachVtolParams p, ref Vector3 throttle, in HavokVehicleBodyState real )
	{
		var before = ReachFlightPower( p );
		if ( reachLandingTimer > 0 ) reachLandingTimer--;
		var land = false;
		if ( reachLanding != ReachVtolLanding.Landed && reachGearGrounded && throttle.LengthSquared() < 0.01f )
			land = p.LandingLinearVelocity * p.LandingLinearVelocity > real.LinearVelocity.LengthSquared()
				&& p.LandingAngularVelocity * p.LandingAngularVelocity > real.AngularVelocity.LengthSquared();
		switch ( reachLanding )
		{
			case ReachVtolLanding.Flying when land:
				reachLanding = ReachVtolLanding.Landing;
				reachLandingTimer = SecondsToTicks( p.LandingTime );
				break;
			case ReachVtolLanding.Landing when !land:
				reachLanding = ReachVtolLanding.TakingOff;
				reachLandingTimer = (int)(SecondsToTicks( p.TakeoffTime ) * (1f - before));
				break;
			case ReachVtolLanding.Landing when reachLandingTimer == 0:
				reachLanding = ReachVtolLanding.Landed;
				break;
			case ReachVtolLanding.Landed when throttle.Z > 0f:
				reachLanding = ReachVtolLanding.TakingOff;
				reachLandingTimer = SecondsToTicks( p.TakeoffTime );
				reachFrameTick = int.MinValue;
				break;
			case ReachVtolLanding.TakingOff when land:
				reachLanding = ReachVtolLanding.Landing;
				reachLandingTimer = (int)(SecondsToTicks( p.LandingTime ) * before);
				break;
			case ReachVtolLanding.TakingOff when reachLandingTimer == 0:
				reachLanding = ReachVtolLanding.Flying;
				break;
		}

		var after = ReachFlightPower( p );
		switch ( reachLanding )
		{
			case ReachVtolLanding.Landing:
				throttle *= after;
				break;
			case ReachVtolLanding.Landed:
				throttle = new Vector3( 0f, 0f, MathF.Max( throttle.Z, 0f ) );
				reachClimbAcceleration = 0f;
				reachLockAltitude = NoAltitudeLock;
				reachLockLatched = true;
				reachVerticalHeld = true;
				break;
			case ReachVtolLanding.TakingOff:
				throttle = new Vector3( throttle.X * after, throttle.Y * after, throttle.Z * TransitionFunction.Evaluate( TransitionFunction.SquareRoot, after ) );
				break;
		}
	}

	// The yaw demand: a damped response from the frame's heading to the facing, eased in with flight power past 0.35.
	float ReachTurnWeight( ReachVtolParams p, float power )
	{
		var facing = Horizontal( aim, Vector3.UnitX );
		var hull = Horizontal( state.Forward, Vector3.UnitX );
		var angle = MathF.Atan2( Vector3.Cross( hull, facing ).Z, Vector3.Dot( hull, facing ) );
		var response = DampedResponse( angle, p.MaximumTurnAcceleration, state.AngularVelocity.Z, float.MaxValue );
		var ease = TransitionFunction.Evaluate( TransitionFunction.Square, Math.Clamp( (power - 0.35f) / 0.65f, 0f, 1f ) );
		return ease * (response * p.TurnAccelerationGain);
	}

	// Reach's damped response: the velocity change this tick that closes the angle without overshoot, at most acceleration * dt.
	float DampedResponse( float angle, float acceleration, float velocity, float maximumVelocity )
	{
		var size = MathF.Abs( angle );
		var step = Dt * acceleration;
		var reach = MathF.Abs( step );
		var travel = Dt * velocity;
		float output;
		if ( step > 0.001f )
		{
			var stop = MathF.Abs( (MathF.Abs( velocity ) / reach + 1f) * 0.5f * travel );
			var push = MathF.Sqrt( Math.Clamp( size / 0.2f, 0f, 1f ) );
			output = size > stop ? push * reach * MathF.Sign( angle ) + velocity : -MathF.Sign( velocity ) * MathF.Sqrt( 2f * size * reach );
			output = MathF.Min( MathF.Max( output, -float.MaxValue ), maximumVelocity );
		}
		else output = Math.Clamp( step + velocity, -maximumVelocity, float.MaxValue );
		return Math.Clamp( output - velocity, -reach, reach );
	}

	// One rotor: travel thrust along the hull's flat forward and left plus the yaw row, shaped so no row works against its demand, applied below the rotor by the lift arm.
	(Vector3 Lift, Vector3 Position) ReachRotorLift( ReachVtolParams p, VtolSpeedParameters parameters, Vector3 throttle, float turn, string markerName, in HavokVehicleBodyState real, Vector3 com,
		ref float scale, ref Vector2 angles, ref Vector2 angleSpeed, ref Vector2 renderAngles, ref Vector2 renderAngleSpeed )
	{
		if ( !UniqueMarker( markerName, out var marker ) ) return (Vector3.Zero, com);
		var position = state.Position + Vector3.Transform( marker, state.Rotation );
		var f = Horizontal( real.Forward, Vector3.UnitX );
		Span<Vector3> rows = stackalloc Vector3[4];
		rows[0] = -Vector3.UnitZ;
		rows[1] = f;
		rows[2] = Vector3.Cross( Vector3.UnitZ, f );
		rows[3] = Normalized( Vector3.Cross( Normalized( position - com, Vector3.UnitY ), Vector3.UnitZ ), Vector3.Zero );
		Span<float> weights = stackalloc float[4];
		weights[0] = 0f;
		weights[1] = -(throttle.X * parameters.MaximumForwardAcceleration);
		weights[2] = -(throttle.Y * parameters.MaximumLeftAcceleration);
		weights[3] = turn;
		var lift = Vector3.Zero;
		for ( var i = 0; i < 4; i++ ) lift += rows[i] * weights[i];

		// Rotor tilt for the animation: toward left and toward forward of the exhaust, in the frame's down/left/forward.
		var exhaust = Normalized( lift, Vector3.Zero );
		var local = new Vector3( Vector3.Dot( -state.Up, exhaust ), Vector3.Dot( state.Left, exhaust ), Vector3.Dot( state.Forward, exhaust ) );
		var target = new Vector2( MathF.Atan2( local.Y, local.X ), MathF.Atan2( local.Z, MathF.Sqrt( local.Y * local.Y + local.X * local.X ) ) ) * seatPower;
		SeekLiftAngles( ref angles, ref angleSpeed, target, p.LiftAnglesAcceleration );
		SeekLiftAngles( ref renderAngles, ref renderAngleSpeed, angles, p.RenderLiftAnglesAcceleration );

		var shaped = Vector3.Zero;
		for ( var i = 0; i < 4; i++ )
		{
			var share = i < 3 ? Math.Clamp( Vector3.Dot( rows[i], lift ) * MathF.Sign( weights[i] ), 0f, 1f ) : 1f;
			shaped += rows[i] * (share * weights[i]);
		}
		shaped *= seatPower;
		var most = MathF.Max( p.MaximumTurnAcceleration, MathF.Max( parameters.MaximumForwardAcceleration, parameters.MaximumLeftAcceleration ) );
		if ( most > 0.001f ) scale = Math.Clamp( shaped.Length() / most, 0f, 1f );
		var direction = Normalized( shaped, Vector3.Zero );
		return (shaped, position - state.Up * p.LiftArmPivotLength - direction * p.LiftArmPivotLength);
	}

	// Halo needs exactly one marker of the name.
	bool UniqueMarker( string name, out Vector3 position )
	{
		position = default;
		if ( string.IsNullOrEmpty( name ) ) return false;
		var found = 0;
		foreach ( var marker in Definition.Markers )
		{
			if ( !string.Equals( marker.Name, name, StringComparison.OrdinalIgnoreCase ) ) continue;
			position = marker.Position;
			found++;
		}
		return found == 1;
	}

	// Each angle accelerates toward the speed that stops it on the target, at most the acceleration.
	void SeekLiftAngles( ref Vector2 angles, ref Vector2 speed, Vector2 target, float acceleration )
	{
		for ( var i = 0; i < 2; i++ )
		{
			var v = speed[i];
			var distance = target[i] - angles[i];
			var brake = v > 0f ? -acceleration : acceleration;
			var desired = MathF.Sqrt( MathF.Abs( 2f * distance * brake ) ) * (distance > 0f ? 1f : -1f);
			var change = Math.Clamp( (desired - v) / Dt, -acceleration, acceleration );
			speed[i] = v + Dt * change;
			angles[i] += speed[i] * Dt;
		}
	}

	// Integrates the spin into the reference frame (re-seeded from the body after a gap), then returns the spin that turns the body toward it: the rotation's vector part times tick rate times its angle, capped at 30 degrees.
	Vector3 ReachFollowFrame( Vector3 spin, Quaternion body )
	{
		if ( reachFrameTick != GameTick - 1 ) reachFrame = body;
		var rate = spin.Length();
		if ( rate != 0f )
			reachFrame = Quaternion.Normalize( Quaternion.CreateFromAxisAngle( spin / rate, rate * Dt ) * reachFrame );
		reachFrameTick = GameTick;

		// Halo multiplies the frame by the body with its w negated, which is minus frame * conjugate(body).
		var d = Quaternion.Negate( reachFrame * Quaternion.Conjugate( body ) );
		var angle = 2f * MathF.Acos( Math.Clamp( d.W, -1f, 1f ) );
		if ( angle > MathF.PI ) angle -= MathF.Tau;
		if ( angle < -MathF.PI ) angle += MathF.Tau;
		if ( d.W >= 0.9999f ) return Vector3.Zero;
		angle = Math.Clamp( angle, -0.5235988f, 0.5235988f );
		return new Vector3( d.X, d.Y, d.Z ) * (Rules.TicksPerSecond * angle);
	}
}
