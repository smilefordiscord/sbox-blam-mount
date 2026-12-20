using System.Collections.Generic;
using System.Linq;

namespace Blam.Halo3.Tags;

// How an instance is lit by its lightmap BSP: lightprobe texture index (per pixel when >= 0), per-vertex block, probe (-1 none).
public readonly record struct LightmapInstance( int LightprobeTexture, int PerVertex, int Probe );

// Where a game keeps the lightmap BSP (Lbsp) blocks; Halo 3's by default.
public sealed record LightmapBspOffsets
{
	// Per-vertex lighting blocks: the element, where its vertex buffer index is (i32, or i16 in Reach) and its HDR scale (a half float, Reach), -1 for none.
	public int PerVertexBuffers { get; init; } = 0x100;
	public int PerVertexBufferSize { get; init; } = 0x10;
	public int PerVertexBufferIndex { get; init; } = 0xC;
	public bool PerVertexBufferIndexIsShort { get; init; }
	public int PerVertexBufferScale { get; init; } = -1;

	// Clusters and instances: lightprobe texture (i16) and per-vertex block (i16) first, an instance's probe (i16) third.
	public int Clusters { get; init; } = 0x10C;
	public int ClusterSize { get; init; } = 4;
	public int Instances { get; init; } = 0x118;
	public int InstanceSize { get; init; } = 8;

	// Halo 3's SH probes (0x48 each), -1 where probes are another format (Reach's one-lobe probes, lighting.md §3.3).
	public int Probes { get; init; } = 0x124;
}

// A scenario_lightmap_bsp_data (Lbsp) tag: the BSP's real render geometry and how each cluster and instance is lit (lighting.md §1.2).
public sealed class LightmapBspTag
{
	public TagEntry Tag { get; }
	public int BspIndex { get; }
	public uint BspChecksum { get; }

	// Per-vertex lighting blocks: the format 6 vertex buffer each one's SH is in.
	public IReadOnlyList<int> PerVertexBuffers { get; }
	public IReadOnlyList<LightmapInstance> Clusters { get; }
	public IReadOnlyList<LightmapInstance> Instances { get; }

	public LightmapBspTag( TagEntry tag )
	{
		Tag = tag;
		var d = tag.Data;
		var at = tag.Cache.Game.Offsets.LightmapBsp;
		BspIndex = d.I16( 2 );
		BspChecksum = d.U32( 4 );

		var perVertex = new List<int>();
		foreach ( var p in d.Block( at.PerVertexBuffers, at.PerVertexBufferSize ) )
			perVertex.Add( at.PerVertexBufferIndexIsShort ? p.I16( at.PerVertexBufferIndex ) : p.I32( at.PerVertexBufferIndex ) );
		PerVertexBuffers = perVertex;

		var clusters = new List<LightmapInstance>();
		foreach ( var c in d.Block( at.Clusters, at.ClusterSize ) )
			clusters.Add( new LightmapInstance( c.I16( 0 ), c.I16( 2 ), -1 ) );
		Clusters = clusters;

		var instances = new List<LightmapInstance>();
		foreach ( var i in d.Block( at.Instances, at.InstanceSize ) )
			instances.Add( new LightmapInstance( i.I16( 0 ), i.I16( 2 ), i.I16( 4 ) ) );
		Instances = instances;
	}

	// The geometry the BSP draws: the Lbsp's, or where its resource is dead and the sbsp's own one is live (five Reach BSPs, geometry.md §2.2), the sbsp's.
	public RenderGeometry Geometry()
	{
		var cache = Tag.Cache;
		var own = new RenderGeometry( Tag.Data, cache.Game.Offsets.RenderGeometry.LightmapBspOffset );
		if ( cache.Resources.Get( own.ResourceHandle ) is not null )
			return own;

		var bsp = new ScenarioStructureBsps( cache ).Bsps.FirstOrDefault( b => b.Lightmap == Tag )?.Bsp;
		if ( bsp is null )
			return own;
		var structure = new StructureBspTag( bsp ).Geometry;
		return cache.Resources.Get( structure.ResourceHandle ) is not null ? structure : own;
	}

	// The HDR scale a per-vertex lighting block's values are multiplied by (Reach), 1 where the game has none.
	public float PerVertexScale( int index )
	{
		var at = Tag.Cache.Game.Offsets.LightmapBsp;
		var element = Tag.Data.Element( at.PerVertexBuffers, at.PerVertexBufferSize, index );
		return at.PerVertexBufferScale < 0 || element.IsNull ? 1 : (float)System.BitConverter.UInt16BitsToHalf( element.U16( at.PerVertexBufferScale ) );
	}

	// An instance probe (0x48 of half floats: direction, intensity rgb, R c0..c8, G c0..c8, B c0..c8) as per-vertex style lighting: intensity and the L1 part; null where the game's probes aren't SH.
	public VertexLighting? Probe( int index )
	{
		var at = Tag.Cache.Game.Offsets.LightmapBsp;
		if ( at.Probes < 0 )
			return null;
		var probe = Tag.Data.Element( at.Probes, 0x48, index );
		if ( probe.IsNull )
			return null;

		float H( int k ) => (float)System.BitConverter.UInt16BitsToHalf( probe.U16( 2 * k ) );
		System.Numerics.Vector3 C( int k ) => new( H( 8 + k ), H( 17 + k ), H( 26 + k ) );
		return new VertexLighting( new System.Numerics.Vector3( H( 4 ), H( 5 ), H( 6 ) ), C( 0 ), C( 1 ), C( 2 ), C( 3 ) );
	}
}
