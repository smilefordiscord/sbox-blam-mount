using System;

namespace HaloShared;

// The aim assist math both games' autoaim share; which units are candidates and how they rank stays per game.
public static class AimAssist {
	// The pill axis point closest to the aim, pulled toward the aim by at most the width, with its distance and angle in degrees off the aim; false at the aim's origin.
	public static bool PillPoint( Vector3 a, Vector3 b, float width, Vector3 position, Vector3 direction, out Vector3 point, out float distance, out float angle ) {
		point = ClosestOnSegment( a, b, position, direction );
		var offset = point - position;
		var perpendicular = offset - direction * Vector3.Dot( offset, direction );
		if ( perpendicular.Length > width ) perpendicular = perpendicular.Normal * width;
		point -= perpendicular;

		var to = point - position;
		distance = to.Length;
		angle = 0;
		if ( distance <= 0 ) return false;
		angle = MathF.Acos( Math.Clamp( Vector3.Dot( to / distance, direction ), -1, 1 ) ).RadianToDegree();
		return true;
	}

	// The aim bent toward the point by the level, up to the deviation angle.
	public static Vector3 Deflect( Vector3 origin, Vector3 aim, Vector3 point, float level, float deviationAngle ) {
		var toTarget = (point - origin).Normal;
		var dir = Vector3.Lerp( aim, toTarget, level ).Normal;
		var angle = MathF.Acos( Math.Clamp( Vector3.Dot( dir, aim ), -1, 1 ) ).RadianToDegree();
		if ( angle > deviationAngle && angle > 0 )
			dir = Vector3.Lerp( aim, dir, deviationAngle / angle ).Normal;
		return dir;
	}

	// 1 up to half the maximum, then linear down to 0 at the maximum.
	public static float Atten( float value, float max ) {
		if ( max <= 0 ) return 0;
		if ( value <= max * 0.5f ) return 1;
		return Math.Clamp( 1 - (value - max * 0.5f) / (max * 0.5f), 0, 1 );
	}

	// The point on segment ab closest to the ray.
	static Vector3 ClosestOnSegment( Vector3 a, Vector3 b, Vector3 origin, Vector3 dir ) {
		var u = b - a;
		var w = a - origin;
		var aa = Vector3.Dot( u, u );
		var bb = Vector3.Dot( u, dir );
		var cc = Vector3.Dot( dir, dir );
		var dd = Vector3.Dot( u, w );
		var ee = Vector3.Dot( dir, w );
		var denom = aa * cc - bb * bb;
		var s = denom > 1e-6f ? Math.Clamp( (bb * ee - cc * dd) / denom, 0, 1 ) : 0;
		return a + u * s;
	}
}
