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
