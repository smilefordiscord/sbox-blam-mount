using System;

namespace Blam.Vehicles;

using Quaternion = System.Numerics.Quaternion;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

// Friction-point vehicles: jeep (Warthog, Mongoose), tank (Scorpion, Elephant) and the Halo 3 Chopper.
public sealed partial class HavokVehicleSimulation
{
	float steeringAngle, differential, lean, chopperSpin;

	void JeepControl( ref Vector3 throttle )
	{
		var p = Definition.Jeep;
		UpdateBoost( ref throttle, false );
		var target = SteeringTarget( p.Steering, Engine?.Gear == 0 );
		steeringAngle = SeekPosition( steeringAngle, target, p.Turning.TurnRate, p.Turning.MaximumLeftTurn, p.Turning.MaximumRightTurn );
		SetSteeringOutputs( p.Turning );
	}

	void JeepPhysics( IVehiclePhysicsWorld world, Vector3 throttle )
	{
		var p = Definition.Jeep;
		var t = throttle.X;
		var wheelSpeed = DriveEngine( t, locked: false, overrideGear: parentJeepGear );
		foreach ( var point in Physics.FrictionPoints )
		{
			point.WheelSpeed = wheelSpeed;
			point.Braking = braking;
		}
		Physics.SteerPoints( state, steeringAngle );
		PowerAntiGravity();
		ApplyForces( world, EffectiveStopFraction, Vector3.Zero, Vector3.Zero );
		FinishEngine();
		UpdateStopCounter( MathF.Abs( t ), braking );

		var (front, rear) = WheelSpeeds();
		Current.WheelDistance += front * Dt;
		if ( !EBrakeHeld || !p.HasEBrake ) Current.RearWheelDistance += rear * Dt;
		contactUp = ContactPlaneUp();
	}

	// The tank's differential state (wu/s of tread split); a resumed vehicle needs it.
	public float TankDifferential { get => differential; set => differential = value; }

	// Reach blends the forward arc toward the perpendicular one by the squared cosine between the flat aim and the flat hull, unclamped.
	float ReachForwardArc( float forwardArc, float perpendicularArc )
	{
		var flatAim = new Vector3( aim.X, aim.Y, 0f );
		var flatForward = new Vector3( forward.X, forward.Y, 0f );
		if ( flatAim.LengthSquared() == 0f || flatForward.LengthSquared() == 0f ) return forwardArc;
		var c = Vector3.Dot( Vector3.Normalize( flatAim ), Vector3.Normalize( flatForward ) );
		return forwardArc * c * c + perpendicularArc * (1f - c * c);
	}

	void TankControl( Vector3 throttle )
	{
		var p = Definition.Tank;
		var stick = new Vector2( throttle.X, throttle.Y );
		float angle;
		bool reverse;
		if ( Rules.IsHalo3 )
		{
			stick *= seatPower;
			var desired = Rotate( Horizontal( aim, Horizontal( forward, Vector3.UnitX ) ), MathF.Atan2( stick.Y, stick.X ) );
			angle = MathF.Atan2( Vector3.Dot( desired, left ), Vector3.Dot( desired, forward ) );
			var arc = p.PerpendicularForwardArc is { } perpendicular ? ReachForwardArc( p.ForwardArc, perpendicular ) : Math.Clamp( p.ForwardArc, 0f, MathF.PI );
			var limit = Engine?.Gear != 0 ? arc : MathF.PI - arc;
			reverse = MathF.Abs( angle ) >= limit;
			if ( reverse ) angle -= MathF.Sign( angle ) * MathF.PI;
		}
		else
		{
			// Halo 2 reverses when the stick points at least 110 degrees from hull * (1 - hull.look) + look.
			var hull = Horizontal( forward, Vector3.UnitX );
			var look = Horizontal( aim, hull );
			var world = Rotate( look, MathF.Atan2( stick.Y, stick.X ) );
			var reference = Normalized( hull * (1f - Vector3.Dot( hull, look )) + look, hull );
			reverse = stick.LengthSquared() > 0f && MathF.Acos( Math.Clamp( Vector3.Dot( world, reference ), -1f, 1f ) ) >= p.ForwardArc;
			var side = Normalized( Vector3.Cross( Vector3.UnitZ, hull ), Vector3.UnitY );
			angle = MathF.Atan2( Vector3.Dot( world, side ), Vector3.Dot( world, hull ) );
			if ( reverse ) angle += angle > 0f ? -MathF.PI : MathF.PI;
		}
		if ( stick.LengthSquared() != 0f ) Engine?.SetGear( reverse ? 0 : 1 );

		var scale = reverse ? p.ReverseTurnScale : p.ForwardTurnScale;
		var turn = Math.Clamp( scale * angle, -MathF.PI / 4f, MathF.PI / 4f ) / (MathF.PI / 4f);
		var limits = reverse
			? new VariableSpeedDefinition( p.MaxLeftReverseDifferential, p.MaxRightReverseDifferential, p.DifferentialReverseAcceleration, p.DifferentialReverseDeceleration )
			: new VariableSpeedDefinition( p.MaxLeftDifferential, p.MaxRightDifferential, p.DifferentialAcceleration, p.DifferentialDeceleration );
		var target = turn >= 0f ? limits.PositiveLimit * turn : limits.NegativeLimit * turn;
		differential = SeekSpeed( differential, target, limits );
		Current.SteeringAngle = angle;
		Current.SteeringFraction = turn;
	}

	void TankPhysics( IVehiclePhysicsWorld world, Vector3 throttle )
	{
		var p = Definition.Tank;
		var stick = new Vector2( throttle.X, throttle.Y ) * (Rules.IsHalo3 ? seatPower : 1f);
		var magnitude = MathF.Min( stick.Length(), 1f );
		var wheelSpeed = 0f;
		if ( Engine is not null )
		{
			var gear = Engine.DesiredGear( magnitude, false, input.HasDriver, locked: true );
			Engine.Update( magnitude, gear, false );
			wheelSpeed = Engine.WheelSpeed;
		}
		var limit = MathF.Max( Engine?.Gear == 0 && Rules.IsHalo3 ? p.MaxLeftReverseDifferential : p.MaxLeftDifferential, 0.001f );
		var turn = differential / limit;
		var leftSpeed = (1f - MathF.Abs( turn )) * wheelSpeed - MathF.Abs( wheelSpeed ) * turn;
		var rightSpeed = (1f - MathF.Abs( turn )) * wheelSpeed + MathF.Abs( wheelSpeed ) * turn;
		for ( var i = 0; i < Physics.FrictionPoints.Length; i++ )
			Physics.FrictionPoints[i].WheelSpeed = (i & 1) != 0 ? rightSpeed : leftSpeed;
		PowerAntiGravity();
		ApplyForces( world, StopFraction, Vector3.Zero, Vector3.Zero );
		FinishEngine();
		UpdateStopCounter( magnitude, false );
		Current.LeftTreadDistance += leftSpeed * Dt;
		Current.RightTreadDistance += rightSpeed * Dt;
	}

	void ChopperControl( ref Vector3 throttle )
	{
		var p = Definition.Chopper;
		UpdateBoost( ref throttle, false );
		var target = SteeringTarget( p.Steering, Engine?.Gear == 0 );
		steeringAngle = SeekPosition( steeringAngle, target, p.Turning.TurnRate, p.Turning.MaximumLeftTurn, p.Turning.MaximumRightTurn );
		SetSteeringOutputs( p.Turning );
	}

	void ChopperPhysics( IVehiclePhysicsWorld world, Vector3 throttle )
	{
		var p = Definition.Chopper;
		var t = throttle.X;
		var wheelSpeed = DriveEngine( t, locked: false );
		foreach ( var point in Physics.FrictionPoints )
		{
			point.WheelSpeed = wheelSpeed;
			point.Braking = braking;
		}
		Physics.SteerPoints( state, steeringAngle );

		// Anti-slip push along the rotation marker's left axis, with only its yaw torque.
		var com = state.CenterOfMass( Definition );
		var marker = Definition.FindMarker( p.RotationMarker );
		var markerPosition = state.Position + Vector3.Transform( marker?.Position ?? Definition.CenterOfMass, state.Rotation );
		var markerFrame = Quaternion.Normalize( state.Rotation * (marker?.Rotation ?? Quaternion.Identity) );
		var markerVelocity = state.LinearVelocity + Vector3.Cross( state.AngularVelocity, markerPosition - com );
		var lateral = Math.Clamp( Vector3.Dot( markerVelocity, left ), -20f, 20f );
		var delta = SeekMagnitude( lateral, p.LateralAcceleration, p.MaximumLateralVelocity, p.LateralAccelerationExponent );
		var push = Vector3.Transform( Vector3.UnitY, markerFrame ) * (p.LateralForceScale * Definition.Mass * delta);
		var twist = up * Vector3.Dot( up, Vector3.Cross( markerPosition - com, push ) );

		// Lean: shrink the friction spheres on the inside of the turn.
		var markerUp = Vector3.Transform( Vector3.UnitZ, markerFrame );
		// Halo 3 reads the turn from the body's angular velocity about the marker's up axis (its slip "velocity" is pi rad/s); Halo 2 is assumed to use the linear velocity until its code is read.
		var forwardSpeed = Vector3.Dot( markerUp, Rules.IsHalo3 ? state.AngularVelocity : state.LinearVelocity );
		var steeredLeft = Vector3.Transform( Vector3.UnitY, Quaternion.Normalize( state.Rotation * Quaternion.CreateFromAxisAngle( Vector3.UnitZ, steeringAngle ) ) );
		var lateralSpeed = -Vector3.Dot( state.LinearVelocity, steeredLeft );
		var turnRatio = 0f;
		if ( MathF.Abs( p.ForwardSlipVelocity ) > 0.001f )
		{
			var value = Math.Clamp( MathF.Sign( wheelSpeed ) * forwardSpeed, -MathF.Abs( p.ForwardSlipVelocity ), MathF.Abs( p.ForwardSlipVelocity ) ) / p.ForwardSlipVelocity;
			turnRatio = MathF.Sign( value ) * MathF.Pow( MathF.Abs( value ), p.ForwardSlipExponent );
		}
		var steerRatio = 0f;
		if ( MathF.Abs( p.LateralSlipVelocity ) > 0.001f )
		{
			var bound = MathF.Abs( p.LateralSlipVelocity );
			var value = Math.Clamp( lateralSpeed / p.LateralSlipVelocity, -bound, bound );
			steerRatio = MathF.Sign( value ) * MathF.Pow( MathF.Abs( value ), p.LateralSlipExponent );
		}
		var leanTarget = MathF.Abs( turnRatio ) > MathF.Abs( steerRatio ) ? turnRatio : steerRatio;
		lean = SeekPosition( lean, leanTarget, p.SteeringResponseRate, 1f, -1f );
		foreach ( var point in Physics.FrictionPoints )
		{
			if ( lean == 0f || MathF.Sign( point.Definition.LocalPosition.Y ) != MathF.Sign( lean ) ) continue;
			var g = Math.Clamp( MathF.Abs( lean ), 0f, 1f );
			point.CurrentRadius -= (1f - p.MinimumRadiusScale) * g * g * point.CurrentRadius;
		}
		Current.Lean = lean;

		PowerAntiGravity();
		ApplyForces( world, StopFraction, push, twist );
		FinishEngine();
		UpdateStopCounter( MathF.Abs( t ), braking );

		if ( boosting )
			state.LinearVelocity += forward * (BoostFraction * Definition.Boost.PeakPower * Dt);
		if ( Engine is { MaximumAngularVelocity: > 0.001f } )
		{
			var local = Vector3.Transform( state.AngularVelocity, Quaternion.Conjugate( state.Rotation ) );
			local.X *= 1f - MathF.Abs( Engine.AngularVelocity ) * Dt * p.Damping / Engine.MaximumAngularVelocity;
			state.AngularVelocity = Vector3.Transform( local, state.Rotation );
		}
		chopperSpin += Math.Clamp( wheelSpeed - chopperSpin, -p.WheelAcceleration * Dt, p.WheelAcceleration * Dt );
		Current.WheelDistance += chopperSpin * Dt;
		Current.RearWheelDistance = Current.WheelDistance;
	}

	// The velocity change toward zero lateral speed the Chopper's marker force asks for this tick.
	float SeekMagnitude( float value, float acceleration, float maximum, float exponent )
	{
		var size = MathF.Abs( value );
		if ( size <= 0f ) return 0f;
		var step = MathF.Pow( size, exponent ) * acceleration * Dt;
		step = MathF.Min( step, MathF.Sqrt( 2f * size * step ) );
		if ( maximum > 0f ) step = MathF.Min( step, maximum );
		return -MathF.Sign( value ) * MathF.Min( step, size );
	}

	// Gear choice and engine update for a jeep or Chopper; returns the wheel speed every point is driven at.
	float DriveEngine( float throttle, bool locked, int? overrideGear = null )
	{
		if ( Engine is null ) return 0f;
		var gear = overrideGear ?? Engine.DesiredGear( throttle, braking, input.HasDriver, locked );
		Engine.Update( MathF.Abs( throttle ), gear, braking );
		return braking ? 0f : Engine.WheelSpeed;
	}

	void FinishEngine()
	{
		if ( Engine is null ) return;
		Engine.LoadTorque = Physics.LoadTorque;
		if ( !Physics.AnyFrictionPointGrounded ) Engine.UpTicks = 0;
	}

	void PowerAntiGravity()
	{
		foreach ( var point in Physics.AntiGravityPoints )
		{
			point.Strength = seatPower;
			point.Oscillation = 0f;
		}
	}

	void SetSteeringOutputs( TurningControlDefinition turning )
	{
		Current.SteeringAngle = steeringAngle;
		var bound = steeringAngle >= 0f ? turning.MaximumLeftTurn : turning.MaximumRightTurn;
		Current.SteeringFraction = MathF.Abs( bound ) > 1e-6f ? MathF.Abs( steeringAngle / bound ) * MathF.Sign( steeringAngle ) : 0f;
	}

	// Speeds the front and rear wheels turn at: driven speed for powered points, rolling speed otherwise.
	(float Front, float Rear) WheelSpeeds()
	{
		float front = 0f, rear = 0f;
		int frontCount = 0, rearCount = 0;
		foreach ( var point in Physics.FrictionPoints )
		{
			var powered = (point.Definition.Flags & HavokFrictionPointFlags.Powered) != 0;
			var speed = point.Grounded ? point.RollingSpeed : powered ? point.WheelSpeed : 0f;
			if ( point.Definition.LocalPosition.X >= 0f ) { front += speed; frontCount++; }
			else { rear += speed; rearCount++; }
		}
		return (frontCount > 0 ? front / frontCount : 0f, rearCount > 0 ? rear / rearCount : 0f);
	}

	// Normal of the plane through the first three grounded contacts, z up; the object's up when fewer touch.
	Vector3 ContactPlaneUp()
	{
		Span<Vector3> contacts = stackalloc Vector3[3];
		var count = 0;
		foreach ( var point in Physics.FrictionPoints )
		{
			if ( !point.Grounded ) continue;
			contacts[count++] = point.ContactPosition;
			if ( count == 3 ) break;
		}
		if ( count < 3 ) return state.Up;
		var normal = Vector3.Cross( contacts[1] - contacts[0], contacts[2] - contacts[0] );
		if ( normal.LengthSquared() < 1e-10f ) return state.Up;
		normal = Vector3.Normalize( normal );
		return normal.Z < 0f ? -normal : normal;
	}

	static Vector3 Rotate( Vector3 horizontal, float angle )
	{
		var (sin, cos) = MathF.SinCos( angle );
		return new Vector3( horizontal.X * cos - horizontal.Y * sin, horizontal.X * sin + horizontal.Y * cos, 0f );
	}
}
