using System;

namespace Blam.Vehicles;

using Quaternion = System.Numerics.Quaternion;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

// Reach's space fighter (Sabre, Seraph): the fighter's thrust and slide without its lift, a three-speed throttle, a hull that turns to the facing and a sprung cosmetic roll (docs/reach/vehicle-sim.md).
public sealed partial class HavokVehicleSimulation
{
	const float SpaceFighterDiveAngle = 0.5890486f;

	float spaceSpeed, spaceSlide, spaceTurn, spaceRoll, spaceRollVelocity;

	// The cosmetic roll the hull banks by (radians, positive rolls right).
	public float SpaceFighterRoll => spaceRoll;

	void SpaceFighterControl( ref Vector3 throttle )
	{
		var p = Definition.SpaceFighter;
		// Turning faster than the threshold pulls the forward stick toward the turn deceleration fraction, fully at the turn rate (both per tick).
		var turning = Vector3.Cross( forward, state.AngularVelocity ).Length();
		var threshold = Dt * p.TurnDecelerationThreshold;
		var top = Dt * p.Turning.TurnRate;
		if ( turning > threshold && top > threshold )
		{
			var fraction = MathF.Min( MathF.Max( (turning - threshold) / (top - threshold), 0f ), 1f );
			throttle.X = MathF.Min( throttle.X, throttle.X + (p.TurnDecelerationFraction - throttle.X) * fraction );
		}

		// The stick picks a speed between neutral and full (forward) or reverse (back); an unpowered seat seeks zero.
		var target = 0f;
		UpdateBoost( ref throttle, false );
		if ( seatPower != 0f )
		{
			var x = throttle.X;
			target = MathF.Abs( x ) * ((x >= 0f ? p.FullThrottleSpeed : p.ReverseThrottleSpeed) - p.NeutralThrottleSpeed) + p.NeutralThrottleSpeed;
			// A playing trick counts as boosting.
			if ( AnimatedTrickPlaying && Definition.HasBoost ) boosting = true;
		}
		var delta = target - spaceSpeed;
		var rate = delta >= 0f ? p.SpeedAcceleration : -p.SpeedDeceleration;
		spaceSpeed = MathF.Abs( rate ) * Dt > MathF.Abs( delta ) ? target : spaceSpeed + rate * Dt;

		// The shared control helper: jump stops the slide unless a trick plays or boost power is up.
		var stopped = input.Jump && !AnimatedTrickPlaying && BoostFraction <= 0f;
		spaceSlide = SeekSpeed( spaceSlide, stopped ? 0f : Target( throttle.Y, p.Slide ), p.Slide );
		spaceTurn = SeekPosition( spaceTurn, SteeringTarget( p.Steering, false ), p.Turning.TurnRate, p.Turning.MaximumLeftTurn, p.Turning.MaximumRightTurn );
		Current.SteeringAngle = spaceTurn;
		Current.ForwardSpeedState = spaceSpeed;
		Current.SlideSpeedState = spaceSlide;
		var bound = spaceTurn >= 0f ? p.Turning.MaximumLeftTurn : p.Turning.MaximumRightTurn;
		Current.SteeringFraction = MathF.Abs( bound ) > 1e-6f ? spaceTurn / MathF.Abs( bound ) : 0f;
	}

	void SpaceFighterPhysics( IVehiclePhysicsWorld world )
	{
		// The space fighter starts tricks in its physics update, and while a trick animation plays its root motion is all that moves the body.
		AnimatedTrickControl();
		if ( AnimatedTrickPlaying )
		{
			spaceRoll = spaceRollVelocity = 0f;
			AnimatedTrickPhysics();
			return;
		}
		EndAnimatedTrick();

		var p = Definition.SpaceFighter;
		var velocity = state.LinearVelocity;
		var pitch = MathF.Atan2( forward.Z, new Vector2( forward.X, forward.Y ).Length() );
		var pitchScale = 1f + (pitch < 0f ? 1f : -1f) * p.DiveSpeedScale * Math.Clamp( MathF.Abs( pitch ), 0f, SpaceFighterDiveAngle ) / SpaceFighterDiveAngle;
		var boost = BoostScale;
		var maximumForward = pitchScale * boost * p.FullThrottleSpeed;
		var facing = aim;
		var referenceUp = Normalized( Vector3.UnitZ - facing * facing.Z, up );
		var referenceLeft = Normalized( Vector3.Cross( referenceUp, facing ), left );

		// Thrust along the hull toward the speed state, at the full rates while boosting without jump, else scaled by the speed's share.
		var desired = forward * (spaceSpeed * boost * pitchScale);
		float scale;
		if ( boosting && !input.Jump ) scale = 1f;
		else if ( spaceSpeed > 0f ) scale = MathF.Abs( maximumForward ) < 0.001f ? 0f : spaceSpeed / maximumForward;
		else scale = MathF.Abs( p.ReverseThrottleSpeed ) < 0.001f ? 0f : spaceSpeed / p.ReverseThrottleSpeed;
		var acceleration = TowardVelocity( desired, velocity, p.SpeedAcceleration * scale, p.SpeedDeceleration * scale );
		if ( spaceSpeed == 0f )
		{
			var ahead = velocity - referenceLeft * Vector3.Dot( velocity, referenceLeft );
			ahead.Z = 0f;
			acceleration -= Normalized( ahead, Vector3.Zero ) * (MathF.Abs( p.SpeedDeceleration ) * p.OffStickDecelerationScale);
		}
		if ( spaceSpeed <= 0f )
		{
			acceleration.X = Halo2StopOvershoot( velocity.X, acceleration.X );
			acceleration.Y = Halo2StopOvershoot( velocity.Y, acceleration.Y );
			acceleration.Z = 0f;
		}

		// The slide seeks along the facing's left by its share of full speed and drops that share of the thrust's sideways part.
		if ( !boosting )
		{
			var share = MathF.Abs( p.FullThrottleSpeed ) < 0.001f ? 0f : MathF.Abs( spaceSlide ) / p.FullThrottleSpeed;
			var lateral = Vector3.Dot( velocity, referenceLeft );
			var slide = TowardVelocity( referenceLeft * spaceSlide, referenceLeft * lateral, share * p.SlideAcceleration, share * p.SlideDeceleration );
			acceleration += slide - referenceLeft * (Vector3.Dot( acceleration, referenceLeft ) * share);
			if ( spaceSlide == 0f )
			{
				var brake = Math.Clamp( p.SlideDeceleration * p.OffStickDecelerationScale, -MathF.Abs( lateral ), MathF.Abs( lateral ) );
				acceleration += referenceLeft * (lateral >= 0f ? -brake : brake);
			}
		}
		var force = acceleration * (Definition.Mass * seatPower);

		// The roll springs toward the hull's yaw lag behind the facing, scaled and clamped to the maximum bank.
		var limit = MathF.Abs( p.CosmeticRollMaximumBank );
		var rollTarget = Math.Clamp( Vector3.Dot( referenceLeft, forward ) * p.CosmeticRollScale * limit, -limit, limit );
		SpringRoll( rollTarget, p );
		spaceRoll = Math.Clamp( spaceRoll, -limit, limit );

		// Dead-beat attitude toward the facing rolled by the driver's look roll plus the cosmetic roll, closing the rotation in pi / turn rate seconds.
		var target = Quaternion.Normalize( Quaternion.CreateFromAxisAngle( facing, input.LookRoll + spaceRoll ) * Frame( facing, referenceLeft, referenceUp ) );
		var (axis, angle) = AxisAngle( Quaternion.Normalize( target * Quaternion.Conjugate( state.Rotation ) ) );
		var desiredOmega = axis * (angle * p.Turning.TurnRate / MathF.PI);
		var alpha = (desiredOmega - state.AngularVelocity) / Dt;
		var torque = Physics.Inertia.Times( state.Rotation, alpha ) * (p.FlyingTorqueScale * seatPower);

		foreach ( var point in Physics.AntiGravityPoints ) point.Strength = seatPower;
		ApplyForces( world, 0f, force, torque );
		Current.EngineFunction = Math.Clamp( MathF.Abs( spaceSpeed ) / MathF.Max( MathF.Abs( p.FullThrottleSpeed ), 0.001f ), 0f, 1f ) * seatPower;
	}

	// The game's spring: acceleration k (target - roll) - c velocity within the first limit, then the roll moves by v dt + a dt^2 / 2 and the velocity within the second limit.
	void SpringRoll( float target, SpaceFighterParams p )
	{
		var accelerationLimit = MathF.Abs( p.CosmeticRollAccelerationLimit );
		var velocityLimit = MathF.Abs( p.CosmeticRollVelocityLimit );
		var a = Math.Clamp( p.CosmeticRollSpringK * (target - spaceRoll) - p.CosmeticRollSpringC * spaceRollVelocity, -accelerationLimit, accelerationLimit );
		spaceRoll += spaceRollVelocity * Dt + 0.5f * a * Dt * Dt;
		spaceRollVelocity = Math.Clamp( spaceRollVelocity + a * Dt, -velocityLimit, velocityLimit );
	}
}
