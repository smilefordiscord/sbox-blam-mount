using System;
using System.Collections.Generic;
using Blam.Halo3;

namespace Blam;

// Inside the namespace so these win over s&box's global vector types when this compiles into the mount.
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;
using Vector4 = System.Numerics.Vector4;

// One 5-plane convex prism of an ODST or Reach Sector trigger volume (outward half-space planes: n·p - d <= 0 inside).
public readonly record struct SectorPrism( Vector4 Plane0, Vector4 Plane1, Vector4 Plane2, Vector4 Plane3, Vector4 Plane4 )
{
	const float Epsilon = 1e-4f;

	public bool Contains( Vector3 p ) =>
		Dot( Plane0, p ) <= Epsilon
		&& Dot( Plane1, p ) <= Epsilon
		&& Dot( Plane2, p ) <= Epsilon
		&& Dot( Plane3, p ) <= Epsilon
		&& Dot( Plane4, p ) <= Epsilon;

	static float Dot( Vector4 plane, Vector3 p ) => plane.X * p.X + plane.Y * p.Y + plane.Z * p.Z - plane.W;

	// Builds a 5-plane prism from ODST's 0x50 sector triangle (bottom plane n·p >= d, top plane n·p <= d, and 3 2D triangle vertices).
	public static SectorPrism FromTriangle( Vector4 bottomPlane, Vector4 topPlane, Vector2 v0, Vector2 v1, Vector2 v2 )
	{
		var cross = (v1.X - v0.X) * (v2.Y - v0.Y) - (v1.Y - v0.Y) * (v2.X - v0.X);
		var sign = cross >= 0 ? 1f : -1f;
		return new SectorPrism(
			topPlane,
			-bottomPlane,
			EdgePlane( v0, v1, sign ),
			EdgePlane( v1, v2, sign ),
			EdgePlane( v2, v0, sign ) );
	}

	static Vector4 EdgePlane( Vector2 a, Vector2 b, float sign )
	{
		var nx = (b.Y - a.Y) * sign;
		var ny = -(b.X - a.X) * sign;
		var len = MathF.Sqrt( nx * nx + ny * ny );
		if ( len > 1e-6f )
		{
			nx /= len;
			ny /= len;
		}
		return new Vector4( nx, ny, 0f, nx * a.X + ny * a.Y );
	}
}

// An ODST or Reach Sector (extruded 2D polygon) trigger volume: AABB reject, pre-triangulated 5-plane prisms, and 2D polygon fallback for prism-less volumes.
public sealed class SectorVolume
{
	public const int OdstPrismSize = 0x50;
	public const int ReachPrismSize = 0x70;

	public string Name { get; }
	public Vector3 Min { get; }
	public Vector3 Max { get; }
	public IReadOnlyList<Vector3> Points { get; }
	public IReadOnlyList<SectorPrism> Prisms { get; }

	public bool IsValid =>
		float.IsFinite( Min.X ) && float.IsFinite( Min.Y ) && float.IsFinite( Min.Z )
		&& float.IsFinite( Max.X ) && float.IsFinite( Max.Y ) && float.IsFinite( Max.Z )
		&& Min.X <= Max.X && Min.Y <= Max.Y && Min.Z <= Max.Z
		&& (Prisms.Count > 0 || Points.Count >= 3);

	public SectorVolume( string name, Vector3 min, Vector3 max, IReadOnlyList<Vector3> points, IReadOnlyList<SectorPrism> prisms )
	{
		Name = name ?? "";
		Min = min;
		Max = max;
		Points = points ?? [];
		Prisms = prisms ?? [];
	}

	public bool Contains( Vector3 point )
	{
		if ( !IsValid )
			return false;
		if ( point.X < Min.X || point.X > Max.X || point.Y < Min.Y || point.Y > Max.Y || point.Z < Min.Z || point.Z > Max.Z )
			return false;

		if ( Prisms.Count > 0 )
		{
			for ( var i = 0; i < Prisms.Count; i++ )
			{
				if ( Prisms[i].Contains( point ) )
					return true;
			}
			return false;
		}

		// Prism-less Sector volumes fall back to 2D ray-casting over the sector polygon (Z already checked against [Min.Z, Max.Z]).
		return PointInPolygon2D( point.X, point.Y, Points );
	}

	static bool PointInPolygon2D( float x, float y, IReadOnlyList<Vector3> polygon )
	{
		var inside = false;
		var n = polygon.Count;
		for ( int i = 0, j = n - 1; i < n; j = i++ )
		{
			var a = polygon[i];
			var b = polygon[j];
			if ( (a.Y > y) != (b.Y > y) && x < (b.X - a.X) * (y - a.Y) / (b.Y - a.Y) + a.X )
				inside = !inside;
		}
		return inside;
	}

	// Reads an ODST (0x50 triangle prisms) or Reach (0x70 5-plane prisms) Sector trigger volume from a 0x7C scnr trigger volume element.
	public static SectorVolume Read( TagView e, string name, int prismSize = ReachPrismSize )
	{
		var extents = e.Vec3( 0x34 );
		var zSink = e.F32( 0x40 );
		var pointBlock = e.Block( 0x44, 0x14 );
		var points = new Vector3[pointBlock.Count];
		for ( var i = 0; i < pointBlock.Count; i++ )
			points[i] = pointBlock[i].Vec3( 0x00 );

		var prismBlock = e.Block( 0x50, prismSize );
		var prisms = new SectorPrism[prismBlock.Count];
		if ( prismSize == OdstPrismSize )
		{
			for ( var i = 0; i < prismBlock.Count; i++ )
			{
				var t = prismBlock[i];
				prisms[i] = SectorPrism.FromTriangle( t.Vec4( 0x00 ), t.Vec4( 0x10 ), t.Vec2( 0x20 ), t.Vec2( 0x28 ), t.Vec2( 0x30 ) );
			}
		}
		else
		{
			for ( var i = 0; i < prismBlock.Count; i++ )
			{
				var t = prismBlock[i];
				prisms[i] = new SectorPrism( t.Vec4( 0x00 ), t.Vec4( 0x10 ), t.Vec4( 0x20 ), t.Vec4( 0x30 ), t.Vec4( 0x40 ) );
			}
		}

		var min = new Vector3( e.F32( 0x5C ), e.F32( 0x64 ), e.F32( 0x6C ) );
		var max = new Vector3( e.F32( 0x60 ), e.F32( 0x68 ), e.F32( 0x70 ) );

		// Prism-less Sector volumes leave stored bounds uninitialized (+FLT_MAX..-FLT_MAX), so derive bounds from the polygon points and extrusion.
		if ( (prisms.Length == 0 || min.X > max.X || min.Y > max.Y || min.Z > max.Z) && points.Length > 0 )
		{
			var pMin = points[0];
			var pMax = points[0];
			for ( var i = 1; i < points.Length; i++ )
			{
				pMin = Vector3.Min( pMin, points[i] );
				pMax = Vector3.Max( pMax, points[i] );
			}
			min = new Vector3( pMin.X, pMin.Y, pMin.Z - MathF.Max( 0f, zSink ) );
			max = new Vector3( pMax.X, pMax.Y, pMax.Z + MathF.Max( 0f, extents.Z ) );
		}

		return new SectorVolume( name, min, max, points, prisms );
	}
}
