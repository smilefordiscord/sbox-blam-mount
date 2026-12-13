using System;

namespace Blam.Vehicles;

using Quaternion = System.Numerics.Quaternion;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;
using Matrix4x4 = System.Numerics.Matrix4x4;

public sealed partial class HavokVehicleSimulation
{
	enum BoostPhase { Ready, Rise, Peak, Fall, Dead }
	BoostPhase boost;
	float boostTime, stopped, braking, differential, bank, wheelSpeed;
	float trickElapsed, trickCooldown;
	Vector3 trickAxis, trickHeading, trickLeft;
	float? altitude;
	float altitudeIntegral;
	Vector2 leftThrust, rightThrust;

	static float Signed( float value ) => Math.Clamp( value, -1f, 1f );
	static float Saturate( float value ) => Math.Clamp( value, 0f, 1f );
	static float Positive( float value, float fallback ) => value > 0f ? value : fallback;
	static Vector3 Horizontal( Vector3 v ) => new( v.X, v.Y, 0f );
	static Vector3 Unit( Vector3 v, Vector3 fallback ) => v.LengthSquared() > 1e-8f ? Vector3.Normalize( v ) : fallback;
	static float Power( float value, float exponent ) => MathF.CopySign( MathF.Pow( MathF.Abs( value ), Positive( exponent, 1f ) ), value );
	static float Target( float throttle, float positive, float negative ) => throttle * MathF.Abs( throttle >= 0f ? positive : negative );
	static float Seek( float value, float target, float step ) => value + Math.Clamp( target - value, -step, step );
	static float Spin( float position, float distance, float circumference )
	{
		var turns = position + distance / Positive( circumference, 1f );
		return turns - MathF.Floor( turns );
	}

	float BoostScale => float.Lerp( 1f, Math.Max( 1f, Definition.Boost.PeakPower ), Outputs.BoostFraction );
	Vector3 sideways => Vector3.Cross( Vector3.UnitZ, heading );

	void UpdateBoost()
	{
		if ( !Definition.HasBoost ) return;
		var b = Definition.Boost;
		var held = input.Boost && Outputs.TrickType == 0;
		boostTime += dt;
		if ( boost == BoostPhase.Dead && boostTime >= b.DeadTime ) boost = BoostPhase.Ready;
		if ( boost == BoostPhase.Ready && held ) boost = BoostPhase.Rise;
		if ( !held && boost is BoostPhase.Rise or BoostPhase.Peak ) boost = BoostPhase.Fall;

		switch ( boost )
		{
			case BoostPhase.Rise:
				Outputs.BoostFraction = Saturate( Outputs.BoostFraction + dt / Positive( b.RisePower, dt ) );
				if ( Outputs.BoostFraction >= 1f )
				{
					boost = BoostPhase.Peak;
					boostTime = 0f;
				}
				break;
			case BoostPhase.Peak:
				if ( b.PeakTime > 0f && boostTime >= b.PeakTime ) boost = BoostPhase.Fall;
				break;
			case BoostPhase.Fall:
				Outputs.BoostFraction = Saturate( Outputs.BoostFraction - dt / Positive( b.FallPower, dt ) );
				if ( Outputs.BoostFraction <= 0f )
				{
					boost = BoostPhase.Dead;
					boostTime = 0f;
				}
				break;
		}
	}

	void Steer( SteeringControlDefinition steering, TurningControlDefinition turning, bool reverse = false )
	{
		var cusp = Positive( steering.OverdampenCuspAngle, MathF.PI );
		var angle = cusp * Power( yawError / cusp, steering.OverdampenExponent ) * (reverse ? -1f : 1f);
		var positive = Positive( MathF.Abs( turning.MaximumLeftTurn ), MathF.PI );
		var negative = Positive( MathF.Abs( turning.MaximumRightTurn ), positive );
		var target = Math.Clamp( angle, -negative, positive );
		Outputs.Steering = Seek( Outputs.Steering, target, Positive( turning.TurnRate, 10f ) * dt );
		Outputs.NormalizedSteering = Outputs.Steering / (Outputs.Steering > 0f ? positive : negative);
		drive.Steering = Outputs.Steering;
	}

	float Motor( float throttle, float adjust )
	{
		var speed = Vector3.Dot( forward, state.LinearVelocity );
		braking = speed * throttle < -0.25f ? braking + dt : 0f;
		stopped = MathF.Abs( throttle ) < 0.01f && MathF.Abs( speed ) < 0.5f ? stopped + dt : 0f;
		drive.Stop = Saturate( stopped * 3f );
		drive.Brake = braking >= 0.05f || !input.HasDriver;
		drive.GravityAdjust = Saturate( adjust );
		Engine.Step( throttle * drive.Power, dt, drive.Brake, !Outputs.Grounded );
		Outputs.Gear = Engine.Gear;
		Outputs.EnginePower = Engine.Throttle;
		Outputs.EngineRpm = Saturate( Engine.RpmFunctionScale * Engine.Rpm / Positive( engineDefinition.MaximumAngularVelocity, 1f ) );
		return drive.Brake ? 0f : Engine.WheelGroundSpeed;
	}

	void Wheels( float speed, float circumference )
	{
		drive.LeftSpeed = drive.RightSpeed = speed;
		Outputs.WheelPosition = Spin( Outputs.WheelPosition, speed * dt, circumference );
		if ( !drive.EBrake ) Outputs.RearWheelPosition = Spin( Outputs.RearWheelPosition, speed * dt, circumference );
	}

	void Jeep( HumanJeepParams p )
	{
		var throttle = input.Throttle.X;
		Steer( p.Steering, p.Turning, throttle < 0f );
		drive.EBrake = input.Jump && p.HasEBrake;
		Wheels( Motor( throttle, p.GravityAdjust ), p.WheelCircumference );
	}

	void Tank( HumanTankParams p )
	{
		var magnitude = Saturate( input.Throttle.Length() );
		var angle = magnitude > 0f ? MathF.IEEERemainder( yawError + MathF.Atan2( input.Throttle.Y, input.Throttle.X ), MathF.Tau ) : 0f;
		var arc = Positive( p.ForwardArc, MathF.PI / 2f );
		var reverse = MathF.Abs( angle ) > (Engine.Gear == 0 ? MathF.PI - arc : arc);
		if ( reverse ) angle -= MathF.CopySign( MathF.PI, angle );
		var turn = Signed( angle * (reverse ? p.ReverseTurnScale : p.ForwardTurnScale) * 4f / MathF.PI );
		var maxLeft = reverse ? p.MaxLeftReverseDifferential : p.MaxLeftDifferential;
		var maxRight = reverse ? p.MaxRightReverseDifferential : p.MaxRightDifferential;
		var target = Target( turn, maxLeft, maxRight );
		var accelerating = MathF.Abs( target ) > MathF.Abs( differential );
		var rate = reverse ? (accelerating ? p.DifferentialReverseAcceleration : p.DifferentialReverseDeceleration) :
			(accelerating ? p.DifferentialAcceleration : p.DifferentialDeceleration);
		differential = Seek( differential, target, MathF.Abs( rate ) * dt );
		turn = Signed( differential / Positive( MathF.Abs( differential > 0f ? maxLeft : maxRight ), 1f ) );
		Outputs.Steering = angle;
		Outputs.NormalizedSteering = turn;

		var speed = Motor( reverse ? -magnitude : magnitude, p.GravityAdjust );
		var straight = speed * (1f - MathF.Abs( turn ));
		drive.LeftSpeed = straight - MathF.Abs( speed ) * turn;
		drive.RightSpeed = straight + MathF.Abs( speed ) * turn;
		Outputs.LeftTreadPosition = Spin( Outputs.LeftTreadPosition, drive.LeftSpeed * dt, p.WheelCircumference );
		Outputs.RightTreadPosition = Spin( Outputs.RightTreadPosition, drive.RightSpeed * dt, p.WheelCircumference );
	}

	float Response( float current, float target, float acceleration, float deceleration )
	{
		var rate = MathF.Abs( target ) > MathF.Abs( current ) ? acceleration : deceleration;
		return (Seek( current, target, MathF.Abs( rate ) * dt ) - current) / dt;
	}

	Vector3 Drag( Vector3 velocity, float coefficient, float minimum )
	{
		var speed = velocity.Length();
		if ( speed < 0.0001f ) return Vector3.Zero;
		var drag = coefficient * speed;
		return -velocity * Math.Min( 1f / dt, Math.Max( minimum, drag * drag ) / speed );
	}

	Vector3 Level( float strength, float damping ) =>
		Vector3.Cross( up, Vector3.UnitZ ) * strength - Horizontal( state.AngularVelocity ) * Math.Min( 1f / dt, damping );

	float Yaw( float turn, float gain, float limit )
	{
		limit = Positive( limit, 3.5f );
		return (Math.Clamp( turn * gain, -limit, limit ) - state.AngularVelocity.Z) * Math.Min( 8f, 1f / dt );
	}

	static float Slope( float z, float throttle )
	{
		var angle = MathF.Asin( Signed( z ) ) / 0.432f;
		return 1f - MathF.CopySign( 0.33f * Saturate( angle * angle ), z * throttle );
	}

	void Scout( AlienScoutParams p )
	{
		Steer( p.Steering, default );
		if ( Outputs.UpsideDown ) return;
		var t = input.Throttle;
		var x = Target( t.X, p.MaximumForwardSpeed, p.MaximumReverseSpeed );
		var y = Target( t.Y, p.MaximumLeftSlide, p.MaximumRightSlide );
		if ( p.SpecificKind == AlienScoutSpecificKind.Ghost )
		{
			x *= Slope( forward.Z, t.X );
			y *= Slope( left.Z, t.Y );
		}
		var speed = Horizontal( state.LinearVelocity );
		var scale = BoostScale;
		var target = new Vector2( x, y );
		if ( p.MaxVehicleSpeed > 0f && target.Length() > p.MaxVehicleSpeed )
			target = Vector2.Normalize( target ) * p.MaxVehicleSpeed;
		var a = Response( Vector3.Dot( speed, heading ), target.X * scale, p.SpeedAcceleration * scale, p.SpeedDeceleration );
		var b = Response( Vector3.Dot( speed, sideways ), target.Y * scale, p.SlideAcceleration * scale, p.SlideDeceleration );
		// The Prowler specifies thrust and drag instead of a target speed.
		if ( p.SpecificKind == AlienScoutSpecificKind.HoverCraft )
			a = Target( t.X, p.SpeedAcceleration, p.SpeedDeceleration ) * scale;
		var acceleration = heading * a + sideways * b + Drag( speed, p.DragCoefficient, p.ConstantDeceleration );
		var next = speed + acceleration * dt;
		if ( p.MaxVehicleSpeed > 0f && next.Length() > p.MaxVehicleSpeed * scale && next.LengthSquared() > speed.LengthSquared() )
			acceleration = (Vector3.Normalize( next ) * Math.Max( speed.Length(), p.MaxVehicleSpeed * scale ) - speed) / dt;
		drive.Force = acceleration * Definition.Mass * drive.Power;
		var yaw = Yaw( drive.Steering, Positive( p.TorqueScale, 3f ), Definition.AimingVelocityMax );
		var level = Level( 16f, 7f ) * (1f - Outputs.Hover);
		drive.Torque = Physics.Torque( level + Vector3.UnitZ * yaw * drive.Power );
		Outputs.EnginePower = Saturate( t.Length() * drive.Power );
		var rpm = float.Lerp( p.EngineSpeedMin, p.EngineSpeedMax, Outputs.EnginePower );
		Outputs.EngineRpm = Saturate( Seek( Outputs.EngineRpm, rpm * drive.Power, Positive( p.EngineSpeedAcceleration, 2f ) * dt ) );
	}

	void Chopper( ChopperParams p )
	{
		var throttle = input.Throttle.X;
		Steer( p.Steering, p.Turning, throttle < 0f );
		var target = Motor( throttle, 0f );
		wheelSpeed = Seek( wheelSpeed, target, Positive( p.WheelAcceleration, 100f ) * dt );
		Wheels( wheelSpeed, p.WheelCircumference );
		var turn = Power( Outputs.NormalizedSteering, p.MagicTurningExponent );
		var yaw = Yaw( turn, p.MagicTurningScale, MathF.Abs( p.MagicTurningMaxVelocity ) );
		var max = MathF.Abs( p.MagicTurningAcceleration );
		yaw = Math.Clamp( yaw, -max, max );
		var lean = p.BankToTurnRatio * Power( turn, p.BankTurnExponent ) +
			p.BankToSlideRatio * Power( input.Throttle.Y, p.BankSlideExponent );
		bank = Seek( bank, Signed( lean ) * p.BankFraction, MathF.Abs( p.BankRate ) * dt );
		var roll = -20f * (bank + left.Z) - (4f + Outputs.EngineRpm * p.GyroscopicDamping) * Vector3.Dot( state.AngularVelocity, forward );
		drive.Torque = Physics.Torque( (Vector3.UnitZ * yaw + forward * roll) * drive.Power );
		drive.Force = forward * (Definition.Mass * Outputs.BoostFraction * Definition.Boost.PeakPower);
	}

	Vector3 FlightAttitude( float gain, float roll )
	{
		var pitch = MathF.Asin( Signed( facing.Z ) ) - MathF.Asin( Signed( forward.Z ) );
		var error = Vector3.UnitZ * drive.Steering - sideways * pitch - forward * (left.Z + roll);
		var rate = error * Positive( gain, 3f );
		var max = Positive( Definition.AimingVelocityMax, 3f );
		if ( rate.Length() > max ) rate = Vector3.Normalize( rate ) * max;
		return (rate - state.AngularVelocity) * Math.Min( 8f, 1f / dt );
	}

	bool Trick( AlienFighterParams p )
	{
		trickCooldown -= dt;
		if ( Outputs.TrickType != 0 && Outputs.TrickProgress >= 1f )
		{
			Outputs.TrickType = 0;
			Outputs.TrickProgress = 0f;
		}
		if ( input.Jump && !jumpHeld && trickCooldown <= 0f && Outputs.TrickType == 0 )
		{
			var stick = input.Throttle;
			if ( stick.X < -0.5f && -stick.X >= MathF.Abs( stick.Y ) ) Outputs.TrickType = 3;
			else if ( MathF.Abs( stick.Y ) > 0.4f ) Outputs.TrickType = stick.Y > 0f ? 1 : 2;
			trickAxis = Outputs.TrickType == 3 ? -left : (Outputs.TrickType == 1 ? -forward : forward);
			trickHeading = forward;
			trickLeft = left;
			trickElapsed = 0f;
			if ( Outputs.TrickType != 0 ) trickCooldown = p.MaximumTrickFrequency;
		}
		if ( Outputs.TrickType == 0 ) return false;

		var duration = Positive( Outputs.TrickType == 3 ? p.LoopTrickDuration : p.RollTrickDuration, 1f );
		var previous = Outputs.TrickProgress;
		trickElapsed += dt;
		Outputs.TrickProgress = Saturate( trickElapsed / duration );
		// Advance the exact angular distance for this interval, including a partial last tick.
		static float Phase( float t ) => t * t * (3f - 2f * t);
		var rate = MathF.Tau * (Phase( Outputs.TrickProgress ) - Phase( previous )) / dt;
		drive.Torque = Physics.Torque( (trickAxis * rate - state.AngularVelocity) / dt );
		return true;
	}

	void Fighter( AlienFighterParams p )
	{
		Steer( p.Steering, p.Turning );
		var trick = Trick( p );
		var t = input.Throttle;
		var throttle = t.X < 0f ? t.X : Math.Max( t.X, p.CruisingThrottle );
		if ( trick ) throttle = 1f;
		var dive = input.Crouch ? 1f : -Signed( MathF.Asin( Signed( forward.Z ) ) / 0.589f );
		var cruise = Target( throttle, p.MaximumForwardSpeed, p.MaximumReverseSpeed );
		if ( throttle > 0f && throttle >= p.CruisingThrottle ) cruise = Math.Max( cruise, p.ZeroGravitySpeed );
		var speed = cruise * (1f + dive * p.DiveSpeedScale) * BoostScale;
		var lateral = Target( t.Y, p.MaximumLeftSlide, p.MaximumRightSlide );
		if ( Outputs.TrickType is 1 or 2 ) lateral *= 1f + p.StrafeBoostScale * (1f - Outputs.TrickProgress);
		var direction = Outputs.TrickType is 1 or 2 ? trickHeading : forward;
		var side = trick ? trickLeft : sideways;
		var velocity = state.LinearVelocity;
		var airspeed = Math.Max( MathF.Abs( Vector3.Dot( velocity, forward ) ), Horizontal( velocity ).Length() );
		var liftSpeed = Math.Max( airspeed, MathF.Abs( speed ) );
		drive.Lift = trick ? 1f : drive.Power * Saturate( (liftSpeed - p.FullGravitySpeed) / Positive( p.ZeroGravitySpeed - p.FullGravitySpeed, 0.001f ) );
		var target = direction * speed + side * lateral;
		if ( input.Crouch ) target.Z -= MathF.Abs( speed ) * 0.5f;
		var a = (target - velocity) / dt;
		var limit = velocity.Length() < target.Length() ? p.SpeedAcceleration * BoostScale : p.SpeedDeceleration;
		if ( throttle == 0f ) limit *= Positive( p.OffStickDecelerationScale, 1f );
		if ( a.Length() > limit ) a = Vector3.Normalize( a ) * limit;
		var strafe = Response( Vector3.Dot( velocity, side ), lateral, p.SlideAcceleration, p.SlideDeceleration );
		a += side * (strafe - Vector3.Dot( a, side ));
		a.Z *= drive.Lift;
		drive.Force = a * Definition.Mass * drive.Power;
		if ( !trick ) drive.Torque = Physics.Torque( FlightAttitude( p.FlyingTorqueScale, Outputs.NormalizedSteering * 0.75f ) * drive.Power );
		Outputs.EnginePower = drive.Power * Saturate( MathF.Abs( throttle ) );
		Outputs.EngineRpm = Saturate( airspeed / Positive( p.MaximumForwardSpeed, 1f ) );
	}

	float AltitudeThrust( VtolParams p )
	{
		var pitch = MathF.Asin( Signed( facing.Z ) );
		var dead = MathF.Abs( pitch > 0f ? p.LiftDeadAngleUp : p.LiftDeadAngleDown );
		var full = MathF.Abs( pitch > 0f ? p.FullLiftAngleUp : p.FullLiftAngleDown );
		var vertical = input.Vertical;
		if ( vertical == 0f && full > dead )
			vertical = MathF.CopySign( Saturate( (MathF.Abs( pitch ) - dead) / (full - dead) ), pitch );
		if ( input.Crouch ) vertical = -1f;

		var height = state.Position.Z;
		if ( !input.HasDriver )
		{
			altitude = null;
			altitudeIntegral = 0f;
			return 0f;
		}
		var lag = Positive( vertical == 0f ? p.RiseTargetLagIdle : p.RiseTargetLagActive, 1f );
		var gravity = Gravity * Definition.GravityScale;
		var maximum = Positive( p.MaxUpAcceleration, gravity * 2f );
		var rate = vertical * MathF.Sqrt( Math.Max( 0f, 2f * maximum * lag ) );
		altitude = Math.Clamp( (altitude ?? height) + rate * dt, height - lag, height + lag );
		var error = altitude.Value - height;
		altitudeIntegral = vertical == 0f ? Signed( altitudeIntegral + error * dt ) : 0f;
		var thrust = gravity + 9f * error + 6f * (rate - state.LinearVelocity.Z) + altitudeIntegral;
		return Math.Clamp( thrust, Math.Min( p.MinUpAcceleration, maximum ), maximum );
	}

	Vector2 Rotor( VtolParams p, Vector3 marker, Vector3 desired, ref Vector2 horizontal, Vector2 render )
	{
		var arm = Vector3.Transform( marker - Definition.CenterOfMass, state.Rotation );
		// Smooth thrust components so a transition through zero lift cannot amplify the horizontal force.
		var target = new Vector2( Vector3.Dot( desired, sideways ), Vector3.Dot( desired, heading ) );
		horizontal = Vector2.Lerp( horizontal, target, 1f - MathF.Exp( -Positive( p.LiftAnglesAcceleration, 12f ) * dt ) );
		var thrust = desired.Z * Vector3.UnitZ + sideways * horizontal.X + heading * horizontal.Y;
		var force = thrust * (0.5f * Definition.Mass * drive.Power);
		drive.Force += force;
		drive.Torque += Vector3.Cross( arm + up * p.LiftArmPivotLength, force );
		var tilt = new Vector2( MathF.Atan2( horizontal.X, desired.Z ), MathF.Atan2( horizontal.Y, desired.Z ) );
		return Vector2.Lerp( render, tilt, 1f - MathF.Exp( -Positive( p.RenderLiftAnglesAcceleration, 12f ) * dt ) );
	}

	void Vtol( VtolParams p )
	{
		Steer( default, p.Turning );
		var t = input.Throttle;
		var thrust = AltitudeThrust( p );
		var desired = Vector3.UnitZ * thrust + heading * (t.X * p.MaxForwardAcceleration) + sideways * (t.Y * p.MaxLeftAcceleration);
		var yaw = Yaw( drive.Steering, p.TurnAccelerationGain, Definition.AimingVelocityMax );
		var max = MathF.Abs( p.MaxTurnAcceleration );
		yaw = Math.Clamp( yaw, -max, max );
		var span = Vector3.Transform( p.LeftLiftPosition - p.RightLiftPosition, state.Rotation );
		var couple = Vector3.Cross( Vector3.UnitZ, span );
		var torque = Physics.Torque( Vector3.UnitZ * yaw );
		var differentialThrust = couple.LengthSquared() > 0.0001f ? couple * (2f * torque.Z / (Definition.Mass * couple.LengthSquared())) : Vector3.Zero;
		Outputs.VtolLiftLeft = Rotor( p, p.LeftLiftPosition, desired + differentialThrust, ref leftThrust, Outputs.VtolLiftLeft );
		Outputs.VtolLiftRight = Rotor( p, p.RightLiftPosition, desired - differentialThrust, ref rightThrust, Outputs.VtolLiftRight );
		if ( couple.LengthSquared() <= 0.0001f ) drive.Torque += torque * drive.Power;
		var drag = p.DragCoefficient * p.DragCoefficient * state.LinearVelocity.LengthSquared();
		drive.Force -= state.LinearVelocity * (Definition.Mass * Math.Min( 1f / dt, Math.Max( drag, p.ConstantDeceleration ) ));
		var angle = MathF.Acos( Signed( up.Z ) );
		var strength = Power( angle, p.UprightExponent ) * Positive( p.UprightScale, 16f ) + angle * p.UprightAcceleration;
		var level = Unit( Vector3.Cross( up, Vector3.UnitZ ), Vector3.Zero ) * strength;
		var damping = Math.Min( 1f / dt, Positive( p.RotorDamping, 5f ) );
		drive.Torque += Physics.Torque( (level - Horizontal( state.AngularVelocity ) * damping) * drive.Power );
		Outputs.EnginePower = Saturate( thrust / Positive( p.MaxUpAcceleration, Gravity ) ) * drive.Power;
		Outputs.EngineRpm = Saturate( float.Lerp( p.PropellerSpeedMin, p.PropellerSpeedMax, Outputs.EnginePower ) * drive.Power );
	}

	void Plane( HumanPlaneParams p )
	{
		Steer( default, default );
		var velocity = state.LinearVelocity;
		var t = input.Throttle;
		var x = Response( Vector3.Dot( velocity, heading ), Target( t.X, p.MaximumForwardSpeed, p.MaximumReverseSpeed ), p.SpeedAcceleration, p.SpeedDeceleration );
		var y = Response( Vector3.Dot( velocity, sideways ), Target( t.Y, p.MaximumLeftSlide, p.MaximumRightSlide ), p.SlideAcceleration, p.SlideDeceleration );
		var z = Response( velocity.Z, Target( input.Vertical, p.MaximumUpRise, p.MaximumDownRise ), p.RiseAcceleration, p.RiseDeceleration );
		var acceleration = (heading * x + sideways * y + Vector3.UnitZ * z) * Positive( p.ThrustScale, 1f );
		drive.Force = (acceleration + Drag( velocity, 0f, p.AirFrictionDeceleration )) * Definition.Mass * drive.Power;
		drive.Lift = drive.Power;
		drive.Torque = Physics.Torque( FlightAttitude( p.FlyingTorqueScale, p.MaximumRoll * Outputs.NormalizedSteering ) * drive.Power );
		Outputs.EnginePower = drive.Power * Saturate( t.Length() );
		Outputs.EngineRpm = Saturate( velocity.Length() / Positive( p.MaximumForwardSpeed, 1f ) );
	}
}
