using System;
using System.Collections.Generic;
using System.Linq;

namespace Blam;

// Inside the namespace so these win over s&box's global types when this compiles into the mount.
using Vector3 = System.Numerics.Vector3;

/// <summary>
/// A plane of a collision BSP: points p on it have dot(Normal, p) = Distance.
/// </summary>
public readonly record struct CollisionPlane( Vector3 Normal, float Distance )
{
	public float DistanceTo( Vector3 point ) => Vector3.Dot( Normal, point ) - Distance;
	public CollisionPlane Flipped => new( -Normal, -Distance );
}

// A convex polyhedron as its faces, cut down plane by plane: the solid space of a collision BSP of any Halo game.
sealed class ConvexCell
{
	const float Epsilon = 1e-5f;

	readonly List<Vector3[]> _faces;

	ConvexCell( List<Vector3[]> faces ) => _faces = faces;

	// The solid cells of a collision BSP's 3D tree (see CollisionBsp.SolidCells): nodes are [plane, back, front], children below 0 leaves, -1 solid; on or in front of a plane goes front.
	// Every Halo game's collision BSPs are built this way.
	// ConvexPieces is CollisionBsp.ConvexPieces for any of them: surfacePlanes are each surface's outward plane, null for a two-sided one.
	public static List<Vector3[]> ConvexPieces( IReadOnlyList<(CollisionPlane Plane, int Back, int Front)> nodes, IReadOnlyList<Vector3> vertices,
		IReadOnlyList<CollisionPlane?> surfacePlanes, int maximumHalfEdges, float minimumThickness = 0.0001f )
	{
		const float tolerance = 1e-4f;
		var convex = surfacePlanes.Count >= 4 && surfacePlanes.All( p => p is { } plane && vertices.All( v => plane.DistanceTo( v ) <= tolerance ) );
		return convex && 6 * vertices.Count - 12 <= maximumHalfEdges ? [vertices.ToArray()] : SolidCells( nodes, vertices, maximumHalfEdges, minimumThickness );
	}

	public static List<Vector3[]> SolidCells( IReadOnlyList<(CollisionPlane Plane, int Back, int Front)> nodes, IReadOnlyList<Vector3> vertices, int maximumHalfEdges, float minimumThickness )
	{
		var cells = new List<Vector3[]>();
		if ( nodes.Count == 0 || vertices.Count == 0 )
			return cells;

		// Cells on the outside of the tree are unbounded; the geometry's bounds close them off.
		var min = vertices.Aggregate( Vector3.Min );
		var max = vertices.Aggregate( Vector3.Max );
		var box = Box( min - new Vector3( 0.001f ), max + new Vector3( 0.001f ) );

		var stack = new Stack<(int Child, ConvexCell Cell, int Depth)>();
		stack.Push( (0, box, 0) );
		while ( stack.Count > 0 )
		{
			var (child, cell, depth) = stack.Pop();
			if ( child < 0 )
			{
				if ( child == -1 && cell.Thickness() >= minimumThickness )
					cells.AddRange( cell.Split( maximumHalfEdges ).Select( c => c.Points() ) );
				continue;
			}

			// A tree deeper than it has nodes loops; stop on bad data.
			if ( child >= nodes.Count || depth > nodes.Count )
				continue;

			var (plane, backChild, frontChild) = nodes[child];
			if ( cell.Clip( plane ) is { } front )
				stack.Push( (frontChild, front, depth + 1) );
			if ( cell.Clip( plane.Flipped ) is { } back )
				stack.Push( (backChild, back, depth + 1) );
		}

		return cells;
	}

	public static ConvexCell Box( Vector3 min, Vector3 max )
	{
		Vector3 P( int i ) => new( (i & 1) != 0 ? max.X : min.X, (i & 2) != 0 ? max.Y : min.Y, (i & 4) != 0 ? max.Z : min.Z );
		int[][] faces = [[0, 2, 3, 1], [4, 5, 7, 6], [0, 1, 5, 4], [2, 6, 7, 3], [0, 4, 6, 2], [1, 3, 7, 5]];
		return new ConvexCell( faces.Select( f => f.Select( P ).ToArray() ).ToList() );
	}

	/// <summary>
	/// The part of the cell on or in front of a plane, or null if nothing of it with any volume is.
	/// </summary>
	public ConvexCell Clip( CollisionPlane plane )
	{
		var inside = false;
		var outside = false;
		foreach ( var face in _faces )
		{
			foreach ( var p in face )
			{
				var d = plane.DistanceTo( p );
				inside |= d > Epsilon;
				outside |= d < -Epsilon;
			}
		}

		if ( !inside )
			return null;
		if ( !outside )
			return this;

		var faces = new List<Vector3[]>( _faces.Count + 1 );
		var cap = new List<Vector3>();
		var polygon = new List<Vector3>();
		foreach ( var face in _faces )
		{
			polygon.Clear();
			for ( var i = 0; i < face.Length; i++ )
			{
				var a = face[i];
				var b = face[(i + 1) % face.Length];
				var da = plane.DistanceTo( a );
				var db = plane.DistanceTo( b );

				if ( da >= -Epsilon )
				{
					polygon.Add( a );
					if ( da <= Epsilon )
						cap.Add( a );
				}

				if ( (da > Epsilon && db < -Epsilon) || (da < -Epsilon && db > Epsilon) )
				{
					var p = a + (b - a) * (da / (da - db));
					polygon.Add( p );
					cap.Add( p );
				}
			}

			if ( polygon.Count >= 3 )
				faces.Add( polygon.ToArray() );
		}

		if ( OrderAround( cap, plane.Normal ) is { Length: >= 3 } capFace )
			faces.Add( capFace );

		return faces.Count >= 4 ? new ConvexCell( faces ) : null;
	}

	/// <summary>
	/// The cell's half-edges with its faces as triangles: three per triangle.
	/// </summary>
	public int HalfEdges => _faces.Sum( f => 3 * (f.Length - 2) );

	/// <summary>
	/// The cell cut in two across the middle of its longest side, and the halves again, until no
	/// piece has more than <paramref name="maximumHalfEdges"/>. The pieces fill the cell exactly.
	/// </summary>
	public List<ConvexCell> Split( int maximumHalfEdges )
	{
		var pieces = new List<ConvexCell>();
		var stack = new Stack<(ConvexCell Cell, int Depth)>();
		stack.Push( (this, 0) );
		while ( stack.Count > 0 )
		{
			var (cell, depth) = stack.Pop();

			// Halving a cell 16 times leaves pieces a 65536th of its size; stop on bad data.
			if ( cell.HalfEdges <= maximumHalfEdges || depth >= 16 )
			{
				pieces.Add( cell );
				continue;
			}

			var corners = cell.Points();
			var min = corners.Aggregate( Vector3.Min );
			var max = corners.Aggregate( Vector3.Max );
			var size = max - min;
			var axis = size.X >= size.Y && size.X >= size.Z ? Vector3.UnitX : size.Y >= size.Z ? Vector3.UnitY : Vector3.UnitZ;
			var cut = new CollisionPlane( axis, Vector3.Dot( axis, (min + max) / 2 ) );
			if ( cell.Clip( cut ) is { } front )
				stack.Push( (front, depth + 1) );
			if ( cell.Clip( cut.Flipped ) is { } back )
				stack.Push( (back, depth + 1) );
		}

		return pieces;
	}

	/// <summary>
	/// The cell's distinct corners.
	/// </summary>
	public Vector3[] Points()
	{
		var points = new List<Vector3>();
		foreach ( var face in _faces )
		{
			foreach ( var p in face )
			{
				if ( !points.Any( q => Vector3.DistanceSquared( p, q ) < Epsilon * Epsilon ) )
					points.Add( p );
			}
		}

		return points.ToArray();
	}

	/// <summary>
	/// About how thick the cell is: three times its volume over its surface area (the radius of a
	/// sphere, half the thickness of a slab).
	/// </summary>
	public float Thickness()
	{
		var center = Vector3.Zero;
		var count = 0;
		foreach ( var face in _faces )
		{
			foreach ( var p in face )
			{
				center += p;
				count++;
			}
		}
		center /= Math.Max( count, 1 );

		float volume = 0, area = 0;
		foreach ( var face in _faces )
		{
			for ( var i = 1; i + 1 < face.Length; i++ )
			{
				var cross = Vector3.Cross( face[i] - face[0], face[i + 1] - face[0] );
				area += cross.Length() / 2;
				volume += MathF.Abs( Vector3.Dot( cross, face[0] - center ) ) / 6;
			}
		}

		return area > 0 ? 3 * volume / area : 0;
	}

	/// <summary>
	/// Points on a plane in order around their center, duplicates removed.
	/// </summary>
	static Vector3[] OrderAround( List<Vector3> points, Vector3 normal )
	{
		var unique = new List<Vector3>();
		foreach ( var p in points )
		{
			if ( !unique.Any( q => Vector3.DistanceSquared( p, q ) < Epsilon * Epsilon ) )
				unique.Add( p );
		}

		if ( unique.Count < 3 )
			return null;

		var center = unique.Aggregate( Vector3.Zero, ( s, p ) => s + p ) / unique.Count;
		var u = Vector3.Normalize( Vector3.Cross( normal, MathF.Abs( normal.X ) < 0.9f ? Vector3.UnitX : Vector3.UnitY ) );
		var v = Vector3.Cross( normal, u );
		return unique.OrderBy( p => MathF.Atan2( Vector3.Dot( p - center, v ), Vector3.Dot( p - center, u ) ) ).ToArray();
	}
}
