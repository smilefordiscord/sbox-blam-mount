using System;

namespace Blam.Vehicles;

// Reach's blend screen interpolation (jmad screen +0xC): each animation tick a screen's angles move the rate's share of the way to their sources, snapping when the rate is under 0.0001 or the gap under 0.0001.
public static class BlendScreenEasing
{
	// The share of the gap closed over dt seconds of ticks at the given rate (1 snaps).
	public static float Share( float rate, float dt, float ticksPerSecond )
	{
		if ( rate < 0.0001f || rate >= 1f ) return 1f;
		return 1f - MathF.Pow( 1f - rate, MathF.Max( dt, 0f ) * ticksPerSecond );
	}

	// One step toward the target; a wrapped angle (a spherical mesh's yaw) takes the short way round and stays in [-pi, pi].
	public static float Step( float current, float target, float share, bool wrapped )
	{
		var gap = target - current;
		if ( wrapped && MathF.Abs( gap ) > MathF.PI ) gap = MathF.IEEERemainder( gap, MathF.Tau );
		if ( MathF.Abs( gap ) < 0.0001f || share >= 1f ) return target;
		var next = current + gap * share;
		return wrapped ? MathF.IEEERemainder( next, MathF.Tau ) : next;
	}
}
