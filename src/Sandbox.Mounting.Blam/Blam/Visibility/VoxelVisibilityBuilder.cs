using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace Blam.Visibility;

// Inside the namespace so it wins over s&box's global Vector3 when this compiles into the mount.
using Vector3 = System.Numerics.Vector3;

// The clusters a box of space reaches, as visibility cluster ids (1 up; 0 is the catch-all every view sees); false when splitting the box can't separate them (they overlap everywhere in it, as BSPs that share space do).
public interface IClusterSpace
{
	bool Reach( Vector3 min, Vector3 max, ClusterSet clusters );
}

// A set of cluster ids, cleared and refilled for each box.
public sealed class ClusterSet
{
	int[] _stamps = new int[64];
	int _stamp = 1;
	public readonly List<int> Ids = new();

	public int Count => Ids.Count;

	public void Clear()
	{
		Ids.Clear();
		if ( ++_stamp == int.MaxValue )
		{
			Array.Clear( _stamps );
			_stamp = 1;
		}
	}

	public void Add( int id )
	{
		if ( id >= _stamps.Length )
			Array.Resize( ref _stamps, Math.Max( id + 1, _stamps.Length * 2 ) );
		if ( _stamps[id] == _stamp )
			return;
		_stamps[id] = _stamp;
		Ids.Add( id );
	}
}

// Builds Source 2's voxel visibility (CVoxelVisibility, a world_visibility.vvis): an octree over a cube of space whose leaves split into 4x4x4 cells, each cell owned by the clusters reaching into it, and a row of visible clusters per cluster.
// Layout as ValveResourceFormat reads it (VoxelVisibility.cs, MIT): nodes are two words (leaf bit and child or region offset; region count and enclosed cluster list), regions a 64 bit word (cluster, leaf, cell mask index).
public sealed class VoxelVisibilityBuilder
{
	// Cell bit of a point's first and second octant within a leaf, as the engine works it out (x + 4y + 16z).
	static readonly int[] Level1 = [0, 2, 8, 10, 32, 34, 40, 42];
	static readonly int[] Level2 = [0, 1, 4, 5, 16, 17, 20, 21];
	static readonly ulong[] OctantMasks =
	[
		0x00330033UL << 0,
		0x00330033UL << 2,
		0x00330033UL << 8,
		0x00330033UL << 10,
		0x00330033UL << 32,
		0x00330033UL << 34,
		0x00330033UL << 40,
		0x00330033UL << 42,
	];

	readonly IClusterSpace _space;
	readonly float _grid;
	readonly List<(uint First, uint Second)> _nodes = new();
	readonly List<ulong> _regions = new();
	readonly List<ulong> _masks = new();
	readonly Dictionary<ulong, int> _maskIds = new();
	readonly List<(int Offset, int Count)> _lists = new();
	readonly List<ushort> _listed = new();
	readonly Dictionary<int, int> _listHead = new();
	readonly List<int> _listNext = new();
	readonly Stack<ClusterSet> _sets = new();
	readonly List<(int Id, ulong Mask)> _leafCells = new();
	readonly List<int> _leafIds = new();
	int[] _cellStamps = new int[64];
	int[] _cellSlots = new int[64];
	int _cellStamp = 1;
	int _leaves;

	public int Nodes => _nodes.Count;
	public int Regions => _regions.Count;
	public int Masks => _masks.Count;

	// The id a level cluster (1 up) is stored under, past the engine's two reserved ones; 0 stays the catch-all.
	static int Stored( int id ) => id == 0 ? 0 : id + 1;

	VoxelVisibilityBuilder( IClusterSpace space, float grid )
	{
		_space = new Nearest( space );
		_grid = grid;
	}

	// Space in no cluster (solid, or outside the level) takes the clusters nearest it, found by growing the box until it reaches some, and isn't split further: an object there (past the walkable hull) is then seen with its neighbours instead of never, and a viewer inside a wall sees what they see.
	sealed class Nearest( IClusterSpace space ) : IClusterSpace
	{
		public bool Reach( Vector3 min, Vector3 max, ClusterSet clusters )
		{
			var mixed = space.Reach( min, max, clusters );
			if ( clusters.Count > 0 )
				return mixed;

			var grow = MathF.Max( max.X - min.X, MathF.Max( max.Y - min.Y, max.Z - min.Z ) );
			for ( var i = 0; i < 12 && clusters.Count == 0; i++ )
			{
				min -= new Vector3( grow );
				max += new Vector3( grow );
				grow *= 2;
				space.Reach( min, max, clusters );
			}
			return false;
		}
	}

	// Builds the resource for clusters 1..clusterCount over the space between min and max (s&box units), with each cluster's row of the clusters it sees.
	public static byte[] Build( IClusterSpace space, Vector3 min, Vector3 max, float grid, int clusterCount, Func<int, IEnumerable<int>> sees, out string stats )
	{
		// Cells as fine as Source 2's (32 units) on small levels, up to the given size on huge ones, so the octree stays a few hundred thousand nodes.
		var span = MathF.Max( max.X - min.X, MathF.Max( max.Y - min.Y, max.Z - min.Z ) );
		if ( !float.IsFinite( span ) || span <= 0 || span > 1e7f )
			throw new ArgumentException( $"The space to cover isn't a usable box ({min} to {max})" );
		grid = Math.Clamp( span / 512, 32, grid );
		var builder = new VoxelVisibilityBuilder( space, grid );

		// A cube whose edge is the leaf size (4 cells) times a power of two, a cell wider than the space all round.
		var lo = min - new Vector3( grid );
		var extent = span + grid * 2;
		var size = grid * 4;
		while ( size < extent )
			size *= 2;

		builder._nodes.Add( default );
		builder.Node( 0, lo, size, null );

		// Clusters 0 (seen from everywhere) and 1 (outside the world) are the engine's own, so the level's are stored from 2 up; the sky and sun clusters come last and count toward the base cluster count, and s&box rejects a map whose rows can't hold them.
		var total = clusterCount + 2;
		var rowBytes = (total + 2 + 31) / 32 * 4;
		var rows = new byte[(total + 2) * rowBytes];
		void Set( int row, int cluster ) => rows[row * rowBytes + (cluster >> 3)] |= (byte)(1 << (cluster & 7));
		for ( var c = 0; c < total; c++ )
		{
			Set( 0, c );
			Set( 1, c );
			Set( total, c ); // sky
			Set( total + 1, c ); // sun
		}
		for ( var id = 1; id <= clusterCount; id++ )
		{
			var c = Stored( id );
			Set( c, 0 );
			Set( c, 1 ); // what leaves the level stays visible
			Set( c, c );
			foreach ( var seen in sees( id ) )
			{
				if ( seen > 0 && seen <= clusterCount )
					Set( c, Stored( seen ) );
			}
		}

		var block = new MemoryStream();
		var w = new BinaryWriter( block );
		var data = new Kv3Object
		{
			{ "m_nBaseClusterCount", (uint)(total + 2) },
			{ "m_nPVSBytesPerCluster", (uint)rowBytes },
			{ "m_vMinBounds", new List<object> { lo.X, lo.Y, lo.Z } },
			{ "m_vMaxBounds", new List<object> { lo.X + size, lo.Y + size, lo.Z + size } },
			{ "m_flGridSize", grid },
			{ "m_nSkyVisibilityCluster", (uint)total },
			{ "m_nSunVisibilityCluster", (uint)(total + 1) },
		};

		void Put( string name, int count, Action write )
		{
			while ( block.Length % 8 != 0 )
				w.Write( (byte)0 );
			data.Add( name, new Kv3Object { { "m_nOffset", (uint)block.Length }, { "m_nElementCount", (uint)count } } );
			write();
		}

		Put( "m_NodeBlock", builder._nodes.Count, () => { foreach ( var (a, b) in builder._nodes ) { w.Write( a ); w.Write( b ); } } );
		Put( "m_RegionBlock", builder._regions.Count, () => { foreach ( var r in builder._regions ) w.Write( r ); } );
		Put( "m_EnclosedClusterListBlock", builder._lists.Count, () => { foreach ( var (o, n) in builder._lists ) { w.Write( o ); w.Write( n ); } } );
		Put( "m_EnclosedClustersBlock", builder._listed.Count, () => { foreach ( var c in builder._listed ) w.Write( c ); } );
		Put( "m_MasksBlock", builder._masks.Count, () => { foreach ( var m in builder._masks ) w.Write( m ); } );
		Put( "m_nVisBlocks", rows.Length, () => w.Write( rows ) );

		stats = $"{clusterCount} clusters, {size:0} unit cube, {grid:0} unit cells, {builder._nodes.Count} nodes, {builder._regions.Count} regions, {builder._masks.Count} masks, {builder._lists.Count} cluster lists, {block.Length / 1024} KB";
		return CompiledResource.Write( 7, ("DATA", Kv3Writer.Write( data )), ("VXVS", block.ToArray()) );
	}

	ClusterSet Rent()
	{
		var set = _sets.Count > 0 ? _sets.Pop() : new ClusterSet();
		set.Clear();
		return set;
	}

	void Return( ClusterSet set ) => _sets.Push( set );

	// Fills node index for the cube at min; adds the clusters under it into parentClusters.
	void Node( int index, Vector3 min, float size, ClusterSet parentClusters )
	{
		var reached = Rent();
		var mixed = _space.Reach( min, min + new Vector3( size ), reached );
		if ( !mixed || reached.Count <= 1 || size <= _grid * 4 * 1.001f )
		{
			try
			{
				Leaf( index, min, size, reached, mixed, parentClusters );
			}
			finally
			{
				Return( reached );
			}
			return;
		}
		Return( reached );

		var children = _nodes.Count;
		for ( var o = 0; o < 8; o++ )
			_nodes.Add( default );

		var half = size / 2;
		var under = Rent();
		try
		{
			for ( var o = 0; o < 8; o++ )
			{
				var corner = min + new Vector3( (o & 1) != 0 ? half : 0, (o & 2) != 0 ? half : 0, (o & 4) != 0 ? half : 0 );
				Node( children + o, corner, half, under );
			}

			var ids = under.Ids;
			if ( ids.Count > 1 )
				ids.Sort();
			_nodes[index] = ((uint)children << 1, (uint)(List( ids ) << 8));
			if ( parentClusters is not null )
			{
				for ( var i = 0; i < ids.Count; i++ )
					parentClusters.Add( ids[i] );
			}
		}
		finally
		{
			Return( under );
		}
	}

	void AddLeafMask( int id, ulong bit )
	{
		if ( id >= _cellStamps.Length )
		{
			var newSize = Math.Max( id + 1, _cellStamps.Length * 2 );
			Array.Resize( ref _cellStamps, newSize );
			Array.Resize( ref _cellSlots, newSize );
		}
		if ( _cellStamps[id] == _cellStamp )
		{
			var slot = _cellSlots[id];
			var entry = _leafCells[slot];
			_leafCells[slot] = (entry.Id, entry.Mask | bit);
		}
		else
		{
			_cellStamps[id] = _cellStamp;
			_cellSlots[id] = _leafCells.Count;
			_leafCells.Add( (id, bit) );
		}
	}

	void Leaf( int index, Vector3 min, float size, ClusterSet reached, bool mixed, ClusterSet parentClusters )
	{
		_leafCells.Clear();
		if ( ++_cellStamp == int.MaxValue )
		{
			Array.Clear( _cellStamps );
			_cellStamp = 1;
		}

		if ( !mixed || reached.Count == 1 )
		{
			var ids = reached.Ids;
			for ( var i = 0; i < ids.Count; i++ )
				AddLeafMask( ids[i], ulong.MaxValue );
		}
		else if ( reached.Count > 1 )
		{
			var half = size / 2;
			var quarter = size / 4;
			var octant = Rent();
			var cell = Rent();
			try
			{
				for ( var o1 = 0; o1 < 8; o1++ )
				{
					var c1 = min + new Vector3( (o1 & 1) != 0 ? half : 0, (o1 & 2) != 0 ? half : 0, (o1 & 4) != 0 ? half : 0 );
					octant.Clear();
					var octantMixed = _space.Reach( c1, c1 + new Vector3( half ), octant );
					if ( !octantMixed || octant.Count <= 1 )
					{
						var octantMask = OctantMasks[o1];
						var octantIds = octant.Ids;
						for ( var i = 0; i < octantIds.Count; i++ )
							AddLeafMask( octantIds[i], octantMask );
						continue;
					}

					var baseBit = Level1[o1];
					for ( var o2 = 0; o2 < 8; o2++ )
					{
						var bit = 1UL << (baseBit + Level2[o2]);
						var c2 = c1 + new Vector3( (o2 & 1) != 0 ? quarter : 0, (o2 & 2) != 0 ? quarter : 0, (o2 & 4) != 0 ? quarter : 0 );
						cell.Clear();
						_space.Reach( c2, c2 + new Vector3( quarter ), cell );
						var cellIds = cell.Ids;
						for ( var i = 0; i < cellIds.Count; i++ )
							AddLeafMask( cellIds[i], bit );
					}
				}
			}
			finally
			{
				Return( cell );
				Return( octant );
			}
		}

		if ( _leafCells.Count > 1 )
			_leafCells.Sort( static ( a, b ) => a.Id.CompareTo( b.Id ) );

		var leaf = ++_leaves;
		var first = _regions.Count;
		_leafIds.Clear();
		for ( var i = 0; i < _leafCells.Count; i++ )
		{
			var (cluster, mask) = _leafCells[i];
			_regions.Add( (ulong)(uint)(Stored( cluster ) & 0x7FFF) | ((ulong)(uint)(leaf & 0xFFFFFF) << 16) | ((ulong)(uint)Mask( mask ) << 40) );
			_leafIds.Add( cluster );
			parentClusters?.Add( cluster );
		}

		var listed = _leafIds.Count > 0 ? (uint)List( _leafIds ) : 0xFFFFFFu;
		_nodes[index] = (1u | ((uint)first << 1), (uint)Math.Min( _leafCells.Count, 255 ) | (listed << 8));
	}

	int Mask( ulong mask )
	{
		if ( !_maskIds.TryGetValue( mask, out var id ) )
		{
			id = _masks.Count;
			_masks.Add( mask );
			_maskIds[mask] = id;
		}
		return id;
	}

	int List( List<int> clusters )
	{
		var count = clusters.Count;
		var hash = 2166136261u;
		for ( var i = 0; i < count; i++ )
		{
			hash ^= (uint)clusters[i];
			hash *= 16777619u;
		}
		var h = (int)hash;

		var found = _listHead.TryGetValue( h, out var existing );
		if ( found )
		{
			var listed = CollectionsMarshal.AsSpan( _listed );
			for ( var id = existing; id >= 0; id = _listNext[id] )
			{
				var (offset, existingCount) = _lists[id];
				if ( existingCount != count )
					continue;

				var match = true;
				for ( var i = 0; i < count; i++ )
				{
					if ( listed[offset + i] != (ushort)Stored( clusters[i] ) )
					{
						match = false;
						break;
					}
				}
				if ( match )
					return id;
			}
		}

		var newId = _lists.Count;
		_lists.Add( (_listed.Count, count) );
		for ( var i = 0; i < count; i++ )
			_listed.Add( (ushort)Stored( clusters[i] ) );
		_listNext.Add( found ? existing : -1 );
		_listHead[h] = newId;
		return newId;
	}
}

// The files of a map that only carries visibility: an empty world, its visibility and the manifest naming them.
public static class WorldVisibilityPackage
{
	// mapName is the map's path under maps/ without extension (halo/haloce_b30 for maps/halo/haloce_b30.vpk).
	public static byte[] Build( string mapName, byte[] visibility )
	{
		var folder = $"maps/{mapName}";
		var world = new Kv3Object
		{
			{ "m_builderParams", new Kv3Object
				{
					{ "m_flMinDrawVolumeSize", 256.0 },
					{ "m_bBuildBakedLighting", false },
					{ "m_vLightmapUvScale", new List<object> { 1.0, 1.0 } },
					{ "m_nCompileTimestamp", 0L },
					{ "m_nCompileFingerprint", 0UL },
				} },
			{ "m_worldNodes", new List<object>() },
			{ "m_worldLightingInfo", new Kv3Object
				{
					{ "m_nLightmapVersionNumber", 0 },
					{ "m_nLightmapGameVersionNumber", 0 },
					{ "m_vLightmapUvScale", new List<object> { 1.0, 1.0 } },
					{ "m_bHasLightmaps", false },
					{ "m_lightMaps", new List<object>() },
				} },
			{ "m_entityLumps", new List<object>() },
		};

		return VpkWriter.Write( new Dictionary<string, byte[]>
		{
			[$"{folder}/world.vwrld_c"] = CompiledResource.Write( 1, ("DATA", Kv3Writer.Write( world )) ),
			[$"{folder}/world_visibility.vvis_c"] = visibility,
			[$"{folder}/world.vrman_c"] = CompiledResource.Manifest( [$"{folder}/world.vwrld", $"{folder}/world_visibility.vvis"] ),
		} );
	}
}
