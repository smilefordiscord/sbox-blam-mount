using System;
using Blam.Gen3.Tags;

namespace Blam.Vehicles;

using Vector3 = System.Numerics.Vector3;

// Reach's unit acceleration filter (docs/reach/vehicle-sim.md): each tick the change in the unit's local velocity pushes a sprung, damped position per axis, and that position times its scale is the acceleration the lean screens read.
public sealed class SeatAccelerationFilter
{
	readonly SeatAccelerationAxis[] axes;
	readonly Gen3Function[] springs, dampings;
	readonly float[] position = new float[3], velocity = new float[3];
	Vector3 previous;
	bool started;

	public SeatAccelerationFilter( SeatAccelerationDefinition definition )
	{
		axes = [definition?.Forward, definition?.Left, definition?.Up];
		springs = Array.ConvertAll( axes, a => a?.SpringFunction is { Length: > 0 } f ? new Gen3Function( f ) : Gen3Function.Empty );
		dampings = Array.ConvertAll( axes, a => a?.DampingFunction is { Length: > 0 } f ? new Gen3Function( f ) : Gen3Function.Empty );
	}

	// The filtered acceleration in the unit's frame (x forward, y left, z up).
	public Vector3 Output { get; private set; }

	// One tick: localVelocity is the unit's velocity in its own frame; the first tick, or a reset, starts from it so a spawn or teleport doesn't kick.
	public void Update( Vector3 localVelocity, float dt, float ticksPerSecond, bool reset = false )
	{
		if ( reset || !started ) previous = localVelocity;
		started = true;
		var raw = (localVelocity - previous) * ticksPerSecond;
		previous = localVelocity;
		var output = Output;
		for ( var i = 0; i < 3; i++ )
		{
			var axis = axes[i];
			if ( axis is null || MathF.Abs( axis.VelocityLimit ) < 0.0001f ) continue;
			var x = position[i];
			var sign = x == 0f ? 0f : x < 0f ? -1f : 1f;
			// The spring curve pulls back by how far the scaled position is out; the raw acceleration pushes the other way.
			var stretch = MathF.Min( 1f, MathF.Abs( x * axis.OutputScale ) );
			var a = -sign * springs[i].Evaluate( stretch ) - axis.InputScale * Component( raw, i );
			var v = velocity[i] + a * dt;
			var speed = Math.Clamp( MathF.Abs( v / axis.VelocityLimit ), 0f, 1f );
			v *= Math.Clamp( 1f - dampings[i].Evaluate( speed ), 0f, 1f );
			v = MathF.Min( MathF.Max( v, -axis.VelocityLimit ), axis.VelocityLimit );
			velocity[i] = v;
			var limit = MathF.Abs( axis.PositionLimit );
			x = Math.Clamp( v * dt + x, -limit, limit );
			position[i] = x;
			output = With( output, i, x * axis.OutputScale );
		}
		Output = output;
	}

	static float Component( Vector3 v, int i ) => i == 0 ? v.X : i == 1 ? v.Y : v.Z;

	static Vector3 With( Vector3 v, int i, float value )
	{
		if ( i == 0 ) v.X = value;
		else if ( i == 1 ) v.Y = value;
		else v.Z = value;
		return v;
	}

	// Blend screen sources 10 and 11 and weight source 2: components under 0.0001 count as zero, yaw and pitch of what's left, and its length (0 under 0.001).
	public static float Yaw( Vector3 a )
	{
		a = Snap( a );
		return MathF.Atan2( a.Y, a.X );
	}

	public static float Pitch( Vector3 a )
	{
		a = Snap( a );
		return MathF.Atan2( a.Z, MathF.Sqrt( a.X * a.X + a.Y * a.Y ) );
	}

	public static float Magnitude( Vector3 a )
	{
		var length = Snap( a ).Length();
		return length < 0.001f ? 0f : length;
	}

	static Vector3 Snap( Vector3 a ) => new( MathF.Abs( a.X ) < 0.0001f ? 0f : a.X, MathF.Abs( a.Y ) < 0.0001f ? 0f : a.Y, MathF.Abs( a.Z ) < 0.0001f ? 0f : a.Z );
}
