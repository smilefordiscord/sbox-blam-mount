using System;

namespace HaloShared;

// How Halo blends a node's rotation, shared by every game.
public static class HaloRotation {
	// Normalized lerp along the shorter arc, as Halo blends rotations.
	public static Rotation Nlerp( Rotation a, Rotation b, float t ) {
		var u = 1 - t;
		if ( a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w < 0 ) t = -t;
		var x = a.x * u + b.x * t;
		var y = a.y * u + b.y * t;
		var z = a.z * u + b.z * t;
		var w = a.w * u + b.w * t;
		var length = MathF.Sqrt( x * x + y * y + z * z + w * w );
		return length > 0 ? new Rotation( x / length, y / length, z / length, w / length ) : Rotation.Identity;
	}

	// MCC blends first person nodes between ticks unless they turned more than 135 degrees, which it draws at the new tick.
	public static bool SnapsBetweenTicks( Rotation a, Rotation b ) {
		var dot = a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w;
		return 2 * dot * dot - 1 < -0.70711f;
	}
}
