using System;

namespace Blam.Vehicles;

using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

// Alien scout (Ghost, Wraith, Spectre, Prowler): anti-gravity pads, a 2D target velocity, time-optimal yaw and air attitude.
public sealed partial class HavokVehicleSimulation
{
	float hover, scoutSteering, scoutEngine, scoutContrail;
	bool scoutTrick;

	bool ProwlerControl => Rules.IsHalo3 && Definition.Scout?.SpecificKind == AlienScoutSpecificKind.HoverCraft;

	void ScoutControl( ref Vector3 throttle )
	{
		var p = Definition.Scout;
		UpdateBoost( ref throttle, false );
		// Reach widens the slide stick toward its slide speed at top speed as boost power rises.
		if ( p.SlideSpeedAtTopSpeed is { } topSlide && p.MaximumLeftSlide > 0f ) throttle.Y *= 1f + BoostFraction * (topSlide / p.MaximumLeftSlide - 1f);
		scoutSteering = SteeringTarget( p.Steering, false );
		scoutTrick = input.Jump;
		// Halo 3 writes the stick turned into the hull frame to the physics instance; Halo 2 keeps the unit's throttle there (the pads bank by it) and turns it in the scout physics.
		if ( Rules.IsHalo3 )
		{
			var stick = ProwlerControl ? new Vector2( throttle.X, 0f ) : RelativeStick( new Vector2( throttle.X, throttle.Y ) );
			throttle = new Vector3( stick, throttle.Z );
		}
		Current.SteeringAngle = scoutSteering;
		Current.SteeringFraction = Math.Clamp( scoutSteering / (MathF.PI / 2f), -1f, 1f );
	}

	void ScoutPhysics( IVehiclePhysicsWorld world, Vector3 throttle )
	{
		var p = Definition.Scout;
		var mass = Definition.Mass;
		var force = Vector3.Zero;
		var torque = Vector3.Zero;
		var stick = Rules.IsHalo3 ? new Vector2( throttle.X, throttle.Y ) : RelativeStick( new Vector2( throttle.X, throttle.Y ) );
		var inertia = Physics.Inertia;
		var boost = BoostScale;

		if ( up.Z > -0.2f )
		{
			if ( hover > 0f )
			{
				var local = new Vector2( Vector3.Dot( state.LinearVelocity, forward ), Vector3.Dot( state.LinearVelocity, left ) );
				Vector2 acceleration;
				if ( ProwlerControl )
					acceleration = new Vector2( stick.X * (stick.X >= 0f ? p.SpeedAcceleration : p.SpeedDeceleration) * boost, 0f );
				else
					acceleration = ScoutAcceleration( p, stick, local, boost );
				var world3 = forward * acceleration.X + left * acceleration.Y;
				if ( Rules.IsHalo3 && (p.DragCoefficient > 0f || p.ConstantDeceleration > 0f) )
				{
					var speed = state.LinearVelocity.Length();
					if ( speed > 0f )
					{
						var drag = speed * p.DragCoefficient;
						drag *= drag;
						var extra = Math.Clamp( p.ConstantDeceleration - drag, 0f, Rules.TicksPerSecond * speed );
						world3 -= (drag + extra) * (state.LinearVelocity / speed);
					}
				}
				force += world3 * mass * hover;
			}

			torque += TurningTorque( p );
			if ( hover < 1f ) torque += AirAttitude( stick, inertia ) * (1f - hover);
			if ( scoutTrick && p.MaximumForwardSpeed > 0.001f )
			{
				var forwardFraction = Math.Clamp( Vector3.Dot( state.LinearVelocity, forward ) / p.MaximumForwardSpeed, 0f, 1f );
				var lift = Rules.IsHalo3 ? up : Vector3.UnitZ;
				var pitchInertia = Rules.IsHalo3 ? inertia.Local( 1 ) : inertia.World( state.Rotation, 1 );
				if ( forwardFraction > 0f )
				{
					torque += left * (-5.23599f * pitchInertia * forwardFraction * hover);
					force += lift * (3.6f * mass * forwardFraction * hover);
				}
				if ( airborneTicks != 0 )
				{
					var fade = Math.Clamp( 1f - airborneTicks * Dt, 0f, 1f );
					var heading = Horizontal( forward, Vector3.UnitX );
					force += heading * (1.8f * mass * fade * (1f - hover)) + lift * (0.9f * mass * fade * (1f - hover));
				}
			}
		}

		force *= seatPower;
		torque *= seatPower;
		foreach ( var point in Physics.AntiGravityPoints )
		{
			var d = point.Definition;
			point.Strength = seatPower;
			var errors = d.DamageStateErrors;
			point.Oscillation = d.GetsDamageFromRegion && d.DamageRegionIndex >= 0 && errors is { Count: > 0 }
				? errors[Math.Min( RegionState( d.DamageRegionIndex ), errors.Count - 1 )] : 0f;
		}
		Physics.Steering = scoutSteering;
		ApplyForces( world, 0f, force, torque );
		UpdateHover();

		// The engine and contrail functions only drive sound and shaders: Halo 3's throttle seeks from the stick, the speed and the hover just found.
		var stickAmount = input.Throttle.Length();
		var boosting = BoostFraction != 0f;
		var engine = p.EngineFunction;
		if ( engine.Enabled )
			scoutEngine = VehicleAudioFormulas.Seek( scoutEngine, VehicleAudioFormulas.ScoutEngineTarget( engine, stickAmount, state.LinearVelocity, hover, boosting ), engine.Response, Dt );
		var contrail = p.ContrailFunction;
		if ( contrail.Enabled )
			scoutContrail = VehicleAudioFormulas.Seek( scoutContrail, VehicleAudioFormulas.ScoutContrailTarget( contrail, stickAmount, state.LinearVelocity, state.Forward, boosting ), contrail.Response, Dt );
		Current.EngineFunction = scoutEngine;
		Current.ContrailFunction = scoutContrail;
		Current.Hover = hover;
	}

	// One 2D velocity target from the stick, removed in a tick up to a direction-blended acceleration limit.
	Vector2 ScoutAcceleration( AlienScoutParams p, Vector2 stick, Vector2 local, float boost )
	{
		var angle = MathF.Atan2( stick.Y, stick.X );
		var forwardWeight = MathF.Abs( (MathF.PI / 2f - MathF.Abs( angle )) / (MathF.PI / 2f) );
		var forwardLimit = stick.X >= 0f ? p.MaximumForwardSpeed : p.MaximumReverseSpeed;
		var sideLimit = stick.Y >= 0f ? p.MaximumLeftSlide : p.MaximumRightSlide;
		if ( p.SpecificKind == AlienScoutSpecificKind.Ghost )
		{
			var pitch = MathF.Atan2( forward.Z, new Vector2( forward.X, forward.Y ).Length() );
			var roll = MathF.Atan2( left.Z, new Vector2( left.X, left.Y ).Length() );
			forwardLimit -= SlopePenalty( pitch ) * 0.33f * forwardLimit * ((stick.X >= 0f) == (pitch > 0f) ? 1f : -1f);
			sideLimit -= SlopePenalty( roll ) * 0.33f * sideLimit * ((stick.Y >= 0f) == (roll > 0f) ? 1f : -1f);
		}
		var speed = forwardWeight * forwardLimit + (1f - forwardWeight) * sideLimit;
		if ( scoutTrick ) speed *= 0.8f;
		speed *= boost;
		var acceleration = (stick * speed - local) / Dt;
		Current.ForwardSpeedState = stick.X * speed;
		Current.SlideSpeedState = stick.Y * speed;

		// The accelerate/decelerate blend follows the stick's direction while it is held, the velocity change's reverse otherwise.
		var hasInput = stick.LengthSquared() > 0f;
		var direction = hasInput ? stick * speed : -acceleration;
		var directionAngle = MathF.Atan2( direction.Y, direction.X );
		var forwardShare = MathF.Abs( MathF.PI / 2f - MathF.Abs( directionAngle ) ) / (MathF.PI / 2f);
		var sideShare = MathF.Abs( 1f - forwardShare );
		var limit = hasInput
			? forwardShare * p.SpeedAcceleration + sideShare * p.SlideAcceleration
			: forwardShare * p.SpeedDeceleration + sideShare * p.SlideDeceleration;
		var turning = Rules.IsHalo3 ? MathF.Abs( scoutSteering ) : MathF.Abs( Vector3.Dot( state.AngularVelocity, up ) );
		if ( contactTicks != 0 && turning > MathF.PI / 4f )
			limit *= 1f - MathF.Min( 0.05f * contactTicks, 0.98f );
		limit *= boost;
		var size = acceleration.Length();
		return size > limit && size > 0f ? acceleration * (limit / size) : acceleration;
	}

	static float SlopePenalty( float angle ) => MathF.Min( (angle / 0.431969f) * (angle / 0.431969f), 1f );

	// vehicle_calculate_turning_torque: time-optimal approach to the yaw error, harder when countering a spin.
	Vector3 TurningTorque( AlienScoutParams p )
	{
		var error = scoutSteering;
		var ground = Rules.IsHalo3 ? p.SpecificKind != AlienScoutSpecificKind.None
			: p.SpecificKind is AlienScoutSpecificKind.Ghost or AlienScoutSpecificKind.Wraith or AlienScoutSpecificKind.Spectre;
		float rate, limit;
		if ( ground )
		{
			rate = (Vector3.Dot( state.AngularVelocity, up ) + state.AngularVelocity.Z) * 0.5f;
			limit = 4.712389f;
			var countering = Rules.IsHalo3 ? (rate > 0f) != (error > 0f) : MathF.Sign( rate ) != MathF.Sign( error );
			if ( countering )
				limit *= 1f + 7f * Math.Clamp( (MathF.Abs( rate ) - MathF.PI / 4f) / (3f * MathF.PI / 4f), 0f, 1f );
		}
		else
		{
			rate = Vector3.Dot( state.AngularVelocity, up );
			limit = MathF.PI;
		}
		var desired = MathF.Sign( error ) * MathF.Sqrt( 2f * limit * MathF.Abs( error ) );
		if ( MathF.Sign( error ) == MathF.Sign( desired ) && 2f * MathF.Abs( desired ) * Dt > MathF.Abs( error ) )
			desired = 0.5f * error / Dt;
		var acceleration = Math.Clamp( (desired - rate) / Dt, -limit, limit );
		if ( hover <= 0f ) return Vector3.Zero;
		var yawInertia = Rules.IsHalo3 ? Physics.Inertia.Local( 2 ) : Physics.Inertia.World( state.Rotation, 2 );
		var scale = Rules.IsHalo3 ? p.TurningScale : 1f;
		return up * (yawInertia * acceleration * scale * hover);
	}

	// In the air the stick pitches and rolls the scout, and it levels itself harder the further it tilts.
	Vector3 AirAttitude( Vector2 stick, VehicleInertia inertia )
	{
		var headingForward = Horizontal( forward, Vector3.UnitX );
		var headingLeft = Horizontal( left, Vector3.UnitY );
		Vector2 turn;
		if ( up.Z > 0f )
		{
			var tilt = new Vector2( up.X * headingForward.X + up.Y * headingForward.Y, up.X * headingLeft.X + up.Y * headingLeft.Y );
			var spinForward = state.AngularVelocity.X * headingForward.X + state.AngularVelocity.Y * headingForward.Y;
			var spinLeft = state.AngularVelocity.X * headingLeft.X + state.AngularVelocity.Y * headingLeft.Y;
			var correction = new Vector2( -tilt.X - 0.5f * spinLeft, -tilt.Y + 0.5f * spinForward );
			if ( Rules.IsHalo3 )
			{
				var response = MathF.Sign( Vector2.Dot( correction, stick ) ) * correction.Length();
				var gain = Math.Clamp( 1f + response, 0.3f, 2.5f );
				turn = 1.39626f * stick * gain + 3.49066f * correction * (1f - up.Z);
			}
			else
			{
				var pitchGain = Math.Clamp( 1f + MathF.Sign( correction.X * stick.X ) * MathF.Abs( correction.X ), 0.3f, 2.5f );
				var rollGain = Math.Clamp( 1f + MathF.Sign( correction.Y * stick.Y ) * MathF.Abs( correction.Y ), 0.3f, 2.5f );
				turn = new Vector2( stick.X * 1.39626f * pitchGain, stick.Y * 1.39626f * rollGain ) + 3.49066f * (1f - up.Z) * correction;
			}
		}
		else turn = 1.39626f * stick;

		var pitchInertia = Rules.IsHalo3 ? inertia.Local( 1 ) : inertia.World( state.Rotation, 1 );
		var rollInertia = Rules.IsHalo3 ? inertia.Local( 0 ) : inertia.World( state.Rotation, 0 );
		var pitchAxis = Rules.IsHalo3 ? left : headingLeft;
		var rollAxis = Rules.IsHalo3 ? forward : headingForward;
		return pitchAxis * (turn.X * pitchInertia) + rollAxis * (-turn.Y * rollInertia);
	}

	// Hover follows the share of pads that touch, at most 0.1 per tick, capped by seat power in Halo 3.
	void UpdateHover()
	{
		var count = Physics.AntiGravityPoints.Length;
		var fraction = count > 0 ? (float)Physics.ActiveAntiGravityCount / count : 0f;
		var target = Math.Clamp( MathF.Max( 0.4f, up.Z ) * fraction, 0f, Rules.IsHalo3 ? seatPower : 1f );
		hover += Math.Clamp( target - hover, -0.1f, 0.1f );
	}
}
