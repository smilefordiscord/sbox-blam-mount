using System;
using System.Collections.Generic;

namespace Blam.Halo3.Tags;

using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

// One decal Reach baked into a BSP: its decal system (decs) and entry, the cluster whose strip mesh holds it, its sprite rectangle, and its triangles over its own world vertices.
public sealed record PreplacedDecal( int Set, TagEntry DecalSystem, int Definition, int Cluster, Vector3 Center, Vector2 SpriteCorner, Vector2 SpriteSize, GeometryVertices Vertices, int[] Triangles );

// The decals Reach projects at build time and stores as triangle strips in the BSP (geometry.md §2.5): sets (sbsp +0x328, 0x1C: decs datum, 4 x (i8 BSP, u8 cluster), centre, i16 first ref, i16 ref count) of refs (+0x334, 0x1C: i16 index start and count, i16 vertex start and count with the indices counted from that vertex, i16 decs entry, sprite corner and size) into the preplaced decal geometry (+0x340, one mesh per cluster, world vertices, its mesh index buffer type 0 and its index buffers' strips).
// BspDecals reads none of the same decals for Reach, so this is the only path they're drawn by.
public static class PreplacedDecals
{
	public static List<PreplacedDecal> Read( StructureBspTag bsp )
	{
		var decals = new List<PreplacedDecal>();
		var at = bsp.Tag.Cache.Game.Offsets.StructureBsp;
		if ( at.PreplacedDecalSets < 0 || bsp.PreplacedDecalGeometry() is not { } geometry )
			return decals;

		var d = bsp.Tag.Data;
		var sets = d.Block( at.PreplacedDecalSets, 0x1C );
		var refs = d.Block( at.PreplacedDecalRefs, 0x1C );
		if ( sets.Count == 0 || refs.Count == 0 || !geometry.Load() )
			return decals;

		var meshes = new Dictionary<int, (GeometryVertices Vertices, int[] Indices, int Type)>();
		for ( var s = 0; s < sets.Count; s++ )
		{
			var set = sets[s];
			var system = bsp.Tag.Cache.GetTag( set.U32( 0 ) );
			var cluster = -1;
			for ( var k = 0; k < 4 && cluster < 0; k++ )
			{
				if ( set.I8( 4 + 2 * k ) >= 0 )
					cluster = set.U8( 5 + 2 * k );
			}
			if ( cluster < 0 || cluster >= geometry.Meshes.Count )
				continue;

			if ( !meshes.TryGetValue( cluster, out var mesh ) )
			{
				var m = geometry.Meshes[cluster];
				meshes[cluster] = mesh = (geometry.Vertices( m, null ), geometry.Indices32( m ), m.IndexBuffer >= 0 && m.IndexBuffer < geometry.IndexBuffers.Count ? geometry.IndexBuffers[m.IndexBuffer].Type : m.IndexBufferType);
			}
			if ( mesh.Vertices is null )
				continue;

			int first = set.I16( 0x18 ), count = set.I16( 0x1A );
			for ( var r = first; r >= 0 && r < first + count && r < refs.Count; r++ )
			{
				var e = refs[r];
				int indexStart = e.U16( 0 ), indexCount = e.U16( 2 ), vertexStart = e.U16( 4 ), vertexCount = e.U16( 6 );
				if ( vertexStart + vertexCount > mesh.Vertices.Count )
					continue;

				var triangles = new List<int>();
				foreach ( var (a, b, c) in RenderGeometry.Triangles( mesh.Indices, indexStart, indexCount, mesh.Type ) )
				{
					if ( a >= vertexCount || b >= vertexCount || c >= vertexCount )
						continue;
					triangles.Add( a );
					triangles.Add( b );
					triangles.Add( c );
				}
				if ( triangles.Count == 0 )
					continue;

				decals.Add( new PreplacedDecal( s, system, e.I16( 8 ), cluster, set.Vec3( 0xC ), e.Vec2( 0xC ), e.Vec2( 0x14 ), Slice( mesh.Vertices, vertexStart, vertexCount ), triangles.ToArray() ) );
			}
		}
		return decals;
	}

	// The decal systems (decs) a BSP's preplaced decal sets reference, without loading its decal geometry.
	public static IEnumerable<TagEntry> Systems( StructureBspTag bsp )
	{
		var offset = bsp.Tag.Cache.Game.Offsets.StructureBsp.PreplacedDecalSets;
		if ( offset < 0 )
			yield break;
		foreach ( var set in bsp.Tag.Data.Block( offset, 0x1C ) )
		{
			if ( bsp.Tag.Cache.GetTag( set.U32( 0 ) ) is { } system )
				yield return system;
		}
	}

	// Clips a preplaced decal's triangles to its 0..1 texture rectangle (Reach's baked strips sit on unclipped surface triangles and rely on pixel kill outside 0..1), then maps them into its sprite rectangle.
	public static List<DecalVertex> Clip( PreplacedDecal decal )
	{
		var result = new List<DecalVertex>();
		var v = decal.Vertices;
		if ( v?.Positions is null || v.TexCoords is null || decal.Triangles is null )
			return result;

		var hasSprite = decal.SpriteSize.X > 0 && decal.SpriteSize.Y > 0 && (decal.SpriteCorner != Vector2.Zero || decal.SpriteSize != Vector2.One);
		Span<ClipPoint> a = stackalloc ClipPoint[8];
		Span<ClipPoint> b = stackalloc ClipPoint[8];

		ClipPoint Point( int i ) => new(
			v.Positions[i],
			v.Normals is not null && i < v.Normals.Length ? v.Normals[i] : Vector3.UnitZ,
			v.Tangents is not null && i < v.Tangents.Length ? v.Tangents[i] : Vector3.UnitX,
			v.Binormals is not null && i < v.Binormals.Length ? v.Binormals[i] : Vector3.UnitY,
			v.TexCoords[i] );

		DecalVertex Emit( ClipPoint p )
		{
			var uv = hasSprite ? decal.SpriteCorner + p.TexCoord * decal.SpriteSize : p.TexCoord;
			return new DecalVertex( p.Position, SafeNormalize( p.Normal, Vector3.UnitZ ), SafeNormalize( p.Tangent, Vector3.UnitX ), SafeNormalize( p.Binormal, Vector3.UnitY ), uv, default, default );
		}

		var tris = decal.Triangles;
		for ( var i = 0; i + 2 < tris.Length; i += 3 )
		{
			var p0 = Point( tris[i] );
			var p1 = Point( tris[i + 1] );
			var p2 = Point( tris[i + 2] );

			float minU = MathF.Min( p0.TexCoord.X, MathF.Min( p1.TexCoord.X, p2.TexCoord.X ) );
			float maxU = MathF.Max( p0.TexCoord.X, MathF.Max( p1.TexCoord.X, p2.TexCoord.X ) );
			float minV = MathF.Min( p0.TexCoord.Y, MathF.Min( p1.TexCoord.Y, p2.TexCoord.Y ) );
			float maxV = MathF.Max( p0.TexCoord.Y, MathF.Max( p1.TexCoord.Y, p2.TexCoord.Y ) );
			if ( maxU <= 0 || minU >= 1 || maxV <= 0 || minV >= 1 )
				continue;

			if ( minU >= 0 && maxU <= 1 && minV >= 0 && maxV <= 1 )
			{
				result.Add( Emit( p0 ) );
				result.Add( Emit( p1 ) );
				result.Add( Emit( p2 ) );
				continue;
			}

			a[0] = p0;
			a[1] = p1;
			a[2] = p2;
			var count = 3;
			count = ClipPlane( a, count, b, 0, 0, true );
			count = ClipPlane( b, count, a, 0, 1, false );
			count = ClipPlane( a, count, b, 1, 0, true );
			count = ClipPlane( b, count, a, 1, 1, false );
			for ( var k = 1; k + 1 < count; k++ )
			{
				result.Add( Emit( a[0] ) );
				result.Add( Emit( a[k] ) );
				result.Add( Emit( a[k + 1] ) );
			}
		}

		return result;
	}

	readonly record struct ClipPoint( Vector3 Position, Vector3 Normal, Vector3 Tangent, Vector3 Binormal, Vector2 TexCoord );

	static int ClipPlane( ReadOnlySpan<ClipPoint> input, int count, Span<ClipPoint> output, int axis, float edge, bool keepGreater )
	{
		if ( count < 3 )
			return 0;
		var outCount = 0;
		var prev = input[count - 1];
		var prevVal = axis == 0 ? prev.TexCoord.X : prev.TexCoord.Y;
		var prevIn = keepGreater ? prevVal >= edge : prevVal <= edge;
		for ( var i = 0; i < count; i++ )
		{
			var curr = input[i];
			var currVal = axis == 0 ? curr.TexCoord.X : curr.TexCoord.Y;
			var currIn = keepGreater ? currVal >= edge : currVal <= edge;
			if ( currIn != prevIn )
			{
				var t = (edge - prevVal) / (currVal - prevVal);
				output[outCount++] = new ClipPoint(
					Vector3.Lerp( prev.Position, curr.Position, t ),
					Vector3.Lerp( prev.Normal, curr.Normal, t ),
					Vector3.Lerp( prev.Tangent, curr.Tangent, t ),
					Vector3.Lerp( prev.Binormal, curr.Binormal, t ),
					Vector2.Lerp( prev.TexCoord, curr.TexCoord, t ) );
			}
			if ( currIn )
				output[outCount++] = curr;
			prev = curr;
			prevVal = currVal;
			prevIn = currIn;
		}
		return outCount;
	}

	static Vector3 SafeNormalize( Vector3 v, Vector3 fallback ) => v.LengthSquared() > 1e-12f ? Vector3.Normalize( v ) : fallback;

	static GeometryVertices Slice( GeometryVertices v, int start, int count )
	{
		static T[] Part<T>( T[] a, int start, int count ) => a?.AsSpan( start, count ).ToArray();
		return new GeometryVertices
		{
			Count = count,
			Positions = Part( v.Positions, start, count ),
			TexCoords = Part( v.TexCoords, start, count ),
			Normals = Part( v.Normals, start, count ),
			Tangents = Part( v.Tangents, start, count ),
			Binormals = Part( v.Binormals, start, count ),
		};
	}
}
