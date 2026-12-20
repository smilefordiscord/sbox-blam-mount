using System;

namespace Blam.Gen3;

// Samples a Reach pose-overlay mesh (extra slot 2: type 0 polyline, 1 triangle mesh, 2 the same with yaw wrapped to [-pi, pi]): the frames whose (yaw, pitch) points surround a sample, with barycentric weights, clamped to the nearest edge outside the mesh.
public static class PoseMeshSampler
{
	// Returns how many frames it found (0 when the mesh is empty); point indices are frame indices.
	public static int Sample( int type, (float Yaw, float Pitch)[] points, int[] indices, float yaw, float pitch, out int f0, out int f1, out int f2, out float w0, out float w1, out float w2 )
	{
		f0 = f1 = f2 = 0;
		w0 = 1f;
		w1 = w2 = 0f;
		if ( points is not { Length: > 0 } || indices is not { Length: > 0 } ) return 0;

		if ( type == 2 )
		{
			while ( yaw > MathF.PI ) yaw -= MathF.PI * 2f;
			while ( yaw < -MathF.PI ) yaw += MathF.PI * 2f;
		}

		if ( type == 0 )
		{
			var bestDistSq = float.MaxValue;
			for ( var i = 0; i + 1 < indices.Length; i += 2 )
			{
				var a = indices[i];
				var b = indices[i + 1];
				if ( a < 0 || a >= points.Length || b < 0 || b >= points.Length ) continue;
				var (ax, ay) = points[a];
				var (bx, by) = points[b];
				var dx = bx - ax;
				var dy = by - ay;
				var lenSq = dx * dx + dy * dy;
				var t = lenSq > 1e-8f ? Math.Clamp( ((yaw - ax) * dx + (pitch - ay) * dy) / lenSq, 0f, 1f ) : 0f;
				var px = ax + dx * t - yaw;
				var py = ay + dy * t - pitch;
				var dSq = px * px + py * py;
				if ( dSq < bestDistSq )
				{
					bestDistSq = dSq;
					f0 = a; f1 = b;
					w0 = 1f - t; w1 = t;
				}
			}
			return bestDistSq < float.MaxValue ? 2 : 0;
		}

		var bestEdgeDistSq = float.MaxValue;
		int eb0 = 0, eb1 = 0;
		float ew0 = 1f, ew1 = 0f;

		for ( var i = 0; i + 2 < indices.Length; i += 3 )
		{
			var i0 = indices[i];
			var i1 = indices[i + 1];
			var i2 = indices[i + 2];
			if ( i0 < 0 || i0 >= points.Length || i1 < 0 || i1 >= points.Length || i2 < 0 || i2 >= points.Length ) continue;

			var (x0, y0) = points[i0];
			var (x1, y1) = points[i1];
			var (x2, y2) = points[i2];
			var v0x = x1 - x0; var v0y = y1 - y0;
			var v1x = x2 - x0; var v1y = y2 - y0;
			var denom = v0x * v1y - v1x * v0y;
			if ( MathF.Abs( denom ) > 1e-8f )
			{
				var vx = yaw - x0; var vy = pitch - y0;
				var b1 = (vx * v1y - v1x * vy) / denom;
				var b2 = (v0x * vy - vx * v0y) / denom;
				var b0 = 1f - b1 - b2;
				if ( b0 >= -1e-4f && b1 >= -1e-4f && b2 >= -1e-4f )
				{
					b0 = MathF.Max( 0f, b0 );
					b1 = MathF.Max( 0f, b1 );
					b2 = MathF.Max( 0f, b2 );
					var inv = 1f / MathF.Max( 1e-6f, b0 + b1 + b2 );
					f0 = i0; f1 = i1; f2 = i2;
					w0 = b0 * inv; w1 = b1 * inv; w2 = b2 * inv;
					return 3;
				}
			}

			CheckEdge( yaw, pitch, i0, x0, y0, i1, x1, y1, ref bestEdgeDistSq, ref eb0, ref eb1, ref ew0, ref ew1 );
			CheckEdge( yaw, pitch, i1, x1, y1, i2, x2, y2, ref bestEdgeDistSq, ref eb0, ref eb1, ref ew0, ref ew1 );
			CheckEdge( yaw, pitch, i2, x2, y2, i0, x0, y0, ref bestEdgeDistSq, ref eb0, ref eb1, ref ew0, ref ew1 );
		}

		if ( bestEdgeDistSq < float.MaxValue )
		{
			f0 = eb0; f1 = eb1; f2 = 0;
			w0 = ew0; w1 = ew1; w2 = 0f;
			return 2;
		}
		return 0;
	}

	static void CheckEdge( float x, float y, int a, float ax, float ay, int b, float bx, float by,
		ref float bestDistSq, ref int ba, ref int bb, ref float wa, ref float wb )
	{
		var dx = bx - ax;
		var dy = by - ay;
		var lenSq = dx * dx + dy * dy;
		var t = lenSq > 1e-8f ? Math.Clamp( ((x - ax) * dx + (y - ay) * dy) / lenSq, 0f, 1f ) : 0f;
		var px = ax + dx * t - x;
		var py = ay + dy * t - y;
		var dSq = px * px + py * py;
		if ( dSq < bestDistSq )
		{
			bestDistSq = dSq;
			ba = a; bb = b;
			wa = 1f - t; wb = t;
		}
	}
}
