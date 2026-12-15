using System;

namespace Blam.Vehicles;

using Vector3 = System.Numerics.Vector3;

// An alien scout's cosmetic throttle function (engine or contrail): bounds that switch it on, a response per second and the speed that saturates it.
public readonly record struct ScoutThrottleFunction( float Minimum, float Maximum, float Response, float SpeedScale )
{
	public bool Enabled => Maximum - Minimum > 0.001f;
}

// The audio and function inputs Halo computes from vehicle state, shared by both games where they agree.
public static class VehicleAudioFormulas
{
	// Halo 3's scout throttle target: the stick, part of it swapped for the hover it lacks, weighted by speed over the function's speed scale.
	public static float ScoutThrottleTarget( in ScoutThrottleFunction function, float stick, float speed, float hover, bool boosting,
		float speedBlend, float normalBlend, float boostBlend )
	{
		if ( !function.Enabled ) return 0;
		var throttle = MathF.Min( MathF.Abs( stick ), 1 );
		var ratio = function.SpeedScale > 0.001f ? Math.Clamp( speed / function.SpeedScale, 0, 1 ) : 1;
		var blend = boosting ? boostBlend : normalBlend;
		return ((1 - blend) * throttle + (1 - hover) * blend) * (ratio * speedBlend + (1 - speedBlend));
	}

	// The Ghost's engine_power: half speed weighted, a third of the weight on the hover it lacks (a tenth while boosting), from the stick and the speed along any direction.
	public static float ScoutEngineTarget( in ScoutThrottleFunction function, float stick, Vector3 velocity, float hover, bool boosting ) =>
		ScoutThrottleTarget( function, stick, velocity.Length(), hover, boosting, 0.5f, 0.3f, 0.1f );

	// The Ghost's wingtip contrail: nine tenths speed weighted, the speed along the vehicle's forward.
	public static float ScoutContrailTarget( in ScoutThrottleFunction function, float stick, Vector3 velocity, Vector3 forward, bool boosting ) =>
		ScoutThrottleTarget( function, stick, Vector3.Dot( velocity, forward ), 1, boosting, 0.9f, 0, 0 );

	// Halo's physics_variable_speed seek: linear toward the target at the response per second.
	public static float Seek( float current, float target, float response, float dt )
	{
		var step = response * dt;
		return current < target ? MathF.Min( current + step, target ) : MathF.Max( current - step, target );
	}

	// tread_grind: half the tread differential over its top speed in this gear plus half the engine's spin over its maximum; nothing in reverse gears.
	public static float TreadGrind( int gear, float differential, float differentialMaximum, float engineSpin, float engineSpinMaximum )
	{
		if ( gear < 0 ) return 0;
		static float Ratio( float value, float maximum ) => MathF.Abs( maximum ) > 0.001f ? value / MathF.Abs( maximum ) : 0;
		return (Ratio( MathF.Abs( differential ), differentialMaximum ) + Ratio( engineSpin, engineSpinMaximum )) * 0.5f;
	}

	// horizontal_aiming_change: the turn of the level aim this tick over the unit's maximum aiming speed, stored in a byte.
	public static float HorizontalAimingChange( Vector3 previousAim, Vector3 aim, float aimingVelocityMaximum, float tickLength )
	{
		if ( !(aimingVelocityMaximum > 0) ) return 0;
		var a = Vector3.Normalize( previousAim with { Z = 0 } );
		var b = Vector3.Normalize( aim with { Z = 0 } );
		if ( !float.IsFinite( a.X ) || !float.IsFinite( b.X ) ) return 0;
		var angle = MathF.Acos( Math.Clamp( Vector3.Dot( a, b ), -1, 1 ) );
		var change = Math.Clamp( angle / (tickLength * aimingVelocityMaximum), 0, 1 );
		return (int)(change * 255) / 255f;
	}
}
