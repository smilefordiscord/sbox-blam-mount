using System;
using System.Collections.Generic;

namespace Blam.Vehicles;

using Vector3 = System.Numerics.Vector3;

// A triangle mesh with Havok's sphere closest-point query: every triangle within reach reports its own closest point (the face normal inside the face, the direction from the edge or corner otherwise), and the caller's filter picks among them.
public sealed class VehicleTriangleMesh
{
	readonly Vector3[] vertices;
	readonly int[] indices;
	readonly Vector3[] normals;
	readonly (float Min, float Max)[] triZ;
	readonly float cell;
	readonly float minX, minY;
	readonly int columns, rows;
	readonly int[] cellStart;
	readonly int[] cellTriangles;
	readonly int[] stamp;
	int query;

	public VehicleTriangleMesh( Vector3[] vertices, int[] indices, float cellSize )
	{
		this.vertices = vertices;
		this.indices = indices;
		var count = indices.Length / 3;
		normals = new Vector3[count];
		triZ = new (float Min, float Max)[count];
		stamp = new int[count];
		var lo = new Vector3( float.MaxValue );
		var hi = new Vector3( float.MinValue );
		foreach ( var v in vertices )
		{
			lo = Vector3.Min( lo, v );
			hi = Vector3.Max( hi, v );
		}
		if ( vertices.Length == 0 ) lo = hi = Vector3.Zero;
		// At most 1024 cells a side, so a large level keeps a small grid.
		cell = MathF.Max( cellSize, MathF.Max( hi.X - lo.X, hi.Y - lo.Y ) / 1024f );
		minX = lo.X;
		minY = lo.Y;
		columns = Math.Max( 1, (int)MathF.Ceiling( (hi.X - lo.X) / cell ) + 1 );
		rows = Math.Max( 1, (int)MathF.Ceiling( (hi.Y - lo.Y) / cell ) + 1 );

		// Each triangle goes in every cell its xy bounds cover.
		var counts = new int[columns * rows + 1];
		var spans = new (int X0, int Y0, int X1, int Y1)[count];
		for ( var t = 0; t < count; t++ )
		{
			var (a, b, c) = Triangle( t );
			var n = Vector3.Cross( b - a, c - a );
			normals[t] = n.LengthSquared() > 1e-20f ? Vector3.Normalize( n ) : Vector3.Zero;
			var tlo = Vector3.Min( a, Vector3.Min( b, c ) );
			var thi = Vector3.Max( a, Vector3.Max( b, c ) );
			triZ[t] = (tlo.Z, thi.Z);
			spans[t] = (Column( tlo.X ), Row( tlo.Y ), Column( thi.X ), Row( thi.Y ));
			for ( var y = spans[t].Y0; y <= spans[t].Y1; y++ )
				for ( var x = spans[t].X0; x <= spans[t].X1; x++ )
					counts[y * columns + x + 1]++;
		}
		for ( var i = 1; i < counts.Length; i++ ) counts[i] += counts[i - 1];
		cellStart = counts;
		cellTriangles = new int[counts[^1]];
		var fill = (int[])counts.Clone();
		for ( var t = 0; t < count; t++ )
			for ( var y = spans[t].Y0; y <= spans[t].Y1; y++ )
				for ( var x = spans[t].X0; x <= spans[t].X1; x++ )
					cellTriangles[fill[y * columns + x]++] = t;
	}

	public int TriangleCount => normals.Length;

	int Column( float x ) => Math.Clamp( (int)MathF.Floor( (x - minX) / cell ), 0, columns - 1 );
	int Row( float y ) => Math.Clamp( (int)MathF.Floor( (y - minY) / cell ), 0, rows - 1 );

	public (Vector3 A, Vector3 B, Vector3 C) Triangle( int t ) => (vertices[indices[3 * t]], vertices[indices[3 * t + 1]], vertices[indices[3 * t + 2]]);

	// One triangle's closest point to a sphere centre: Distance from the centre, Normal from the surface toward the centre.
	public readonly record struct Hit( int Triangle, Vector3 Point, Vector3 Normal, float Distance );

	int NextStamp()
	{
		if ( query == int.MaxValue )
		{
			Array.Clear( stamp );
			query = 1;
		}
		else
		{
			query++;
		}
		return query;
	}

	// Havok's friction-point collector: of every triangle within radius, the closest whose normal z is above minimumNormalZ.
	public bool Closest( Vector3 center, float radius, float minimumNormalZ, out Hit hit ) =>
		Closest( center, radius, Vector3.UnitZ, minimumNormalZ, requireNormalZ: true, out hit );

	// Zero-allocation closest-point query in local space, testing normal against localUp when requireNormalZ is set.
	public bool Closest( Vector3 center, float radius, Vector3 localUp, float minimumNormalZ, bool requireNormalZ, out Hit best )
	{
		best = new Hit( -1, default, default, float.MaxValue );
		if ( radius < 0f || normals.Length == 0 ) return false;
		var q = NextStamp();
		var radiusSq = radius * radius;
		var bestDistSq = float.MaxValue;
		var hasBest = false;
		var zMin = center.Z - radius;
		var zMax = center.Z + radius;
		var x0 = Column( center.X - radius );
		var x1 = Column( center.X + radius );
		var y0 = Row( center.Y - radius );
		var y1 = Row( center.Y + radius );
		for ( var y = y0; y <= y1; y++ )
			for ( var x = x0; x <= x1; x++ )
			{
				var key = y * columns + x;
				for ( var i = cellStart[key]; i < cellStart[key + 1]; i++ )
				{
					var t = cellTriangles[i];
					if ( stamp[t] == q ) continue;
					stamp[t] = q;
					var n = normals[t];
					if ( n == Vector3.Zero ) continue;
					var z = triZ[t];
					if ( z.Max < zMin || z.Min > zMax ) continue;
					var (a, b, c) = Triangle( t );
					var point = ClosestPoint( center, a, b, c, out var inside );
					var offset = center - point;
					var distSq = offset.LengthSquared();
					if ( distSq > radiusSq || (hasBest && distSq >= bestDistSq) ) continue;
					var distance = MathF.Sqrt( distSq );
					// Inside the face the normal is the face's, the side the centre is on; off it, the way from the edge or corner to the centre.
					var normal = inside || distance < 1e-6f
						? (Vector3.Dot( offset, n ) >= 0f ? n : -n)
						: offset / distance;
					if ( requireNormalZ && Vector3.Dot( normal, localUp ) <= minimumNormalZ ) continue;
					best = new Hit( t, point, normal, distance );
					bestDistSq = distSq;
					hasBest = true;
				}
			}
		return hasBest;
	}

	// Calls found for every triangle whose closest point lies within radius of center.
	public void Query( Vector3 center, float radius, Action<Hit> found )
	{
		if ( radius < 0f || normals.Length == 0 ) return;
		var q = NextStamp();
		var radiusSq = radius * radius;
		var zMin = center.Z - radius;
		var zMax = center.Z + radius;
		var x0 = Column( center.X - radius );
		var x1 = Column( center.X + radius );
		var y0 = Row( center.Y - radius );
		var y1 = Row( center.Y + radius );
		for ( var y = y0; y <= y1; y++ )
			for ( var x = x0; x <= x1; x++ )
			{
				var key = y * columns + x;
				for ( var i = cellStart[key]; i < cellStart[key + 1]; i++ )
				{
					var t = cellTriangles[i];
					if ( stamp[t] == q ) continue;
					stamp[t] = q;
					var n = normals[t];
					if ( n == Vector3.Zero ) continue;
					var z = triZ[t];
					if ( z.Max < zMin || z.Min > zMax ) continue;
					var (a, b, c) = Triangle( t );
					var point = ClosestPoint( center, a, b, c, out var inside );
					var offset = center - point;
					var distSq = offset.LengthSquared();
					if ( distSq > radiusSq ) continue;
					var distance = MathF.Sqrt( distSq );
					// Inside the face the normal is the face's, the side the centre is on; off it, the way from the edge or corner to the centre.
					var normal = inside || distance < 1e-6f
						? (Vector3.Dot( offset, n ) >= 0f ? n : -n)
						: offset / distance;
					found( new Hit( t, point, normal, distance ) );
				}
			}
	}

	// The first triangle a segment crosses, from either side.
	public bool Raycast( Vector3 start, Vector3 end, out Hit hit )
	{
		hit = default;
		var direction = end - start;
		var length = direction.Length();
		if ( length < 1e-9f || normals.Length == 0 ) return false;
		var q = NextStamp();
		var best = float.MaxValue;
		var found = false;
		var zMin = MathF.Min( start.Z, end.Z ) - 1e-6f;
		var zMax = MathF.Max( start.Z, end.Z ) + 1e-6f;
		// Walks the cells under the segment's xy bounds; segments here are short (wheel and pad rays).
		var x0 = Column( MathF.Min( start.X, end.X ) );
		var x1 = Column( MathF.Max( start.X, end.X ) );
		var y0 = Row( MathF.Min( start.Y, end.Y ) );
		var y1 = Row( MathF.Max( start.Y, end.Y ) );
		for ( var y = y0; y <= y1; y++ )
			for ( var x = x0; x <= x1; x++ )
			{
				var key = y * columns + x;
				for ( var i = cellStart[key]; i < cellStart[key + 1]; i++ )
				{
					var t = cellTriangles[i];
					if ( stamp[t] == q ) continue;
					stamp[t] = q;
					var n = normals[t];
					if ( n == Vector3.Zero ) continue;
					var z = triZ[t];
					if ( z.Max < zMin || z.Min > zMax ) continue;
					var (a, b, c) = Triangle( t );
					if ( !Intersect( start, direction, a, b, c, out var f ) || f >= best ) continue;
					best = f;
					var normal = Vector3.Dot( direction, n ) <= 0f ? n : -n;
					hit = new Hit( t, start + direction * f, normal, f * length );
					found = true;
				}
			}
		return found;
	}

	static bool Intersect( Vector3 origin, Vector3 direction, Vector3 a, Vector3 b, Vector3 c, out float fraction )
	{
		fraction = 0f;
		var e1 = b - a;
		var e2 = c - a;
		var p = Vector3.Cross( direction, e2 );
		var det = Vector3.Dot( e1, p );
		if ( MathF.Abs( det ) < 1e-12f ) return false;
		var inv = 1f / det;
		var s = origin - a;
		var u = Vector3.Dot( s, p ) * inv;
		if ( u < 0f || u > 1f ) return false;
		var q = Vector3.Cross( s, e1 );
		var v = Vector3.Dot( direction, q ) * inv;
		if ( v < 0f || u + v > 1f ) return false;
		fraction = Vector3.Dot( e2, q ) * inv;
		return fraction >= 0f && fraction <= 1f;
	}

	// The closest point on triangle abc to p (Ericson, Real-Time Collision Detection 5.1.5); inside is true when it lies within the face.
	public static Vector3 ClosestPoint( Vector3 p, Vector3 a, Vector3 b, Vector3 c, out bool inside )
	{
		inside = false;
		var ab = b - a;
		var ac = c - a;
		var ap = p - a;
		var d1 = Vector3.Dot( ab, ap );
		var d2 = Vector3.Dot( ac, ap );
		if ( d1 <= 0f && d2 <= 0f ) return a;
		var bp = p - b;
		var d3 = Vector3.Dot( ab, bp );
		var d4 = Vector3.Dot( ac, bp );
		if ( d3 >= 0f && d4 <= d3 ) return b;
		var vc = d1 * d4 - d3 * d2;
		if ( vc <= 0f && d1 >= 0f && d3 <= 0f ) return a + ab * (d1 / (d1 - d3));
		var cp = p - c;
		var d5 = Vector3.Dot( ab, cp );
		var d6 = Vector3.Dot( ac, cp );
		if ( d6 >= 0f && d5 <= d6 ) return c;
		var vb = d5 * d2 - d1 * d6;
		if ( vb <= 0f && d2 >= 0f && d6 <= 0f ) return a + ac * (d2 / (d2 - d6));
		var va = d3 * d6 - d5 * d4;
		if ( va <= 0f && d4 - d3 >= 0f && d5 - d6 >= 0f ) return b + (c - b) * ((d4 - d3) / ((d4 - d3) + (d5 - d6)));
		var denominator = 1f / (va + vb + vc);
		inside = true;
		return a + ab * (vb * denominator) + ac * (vc * denominator);
	}
}
