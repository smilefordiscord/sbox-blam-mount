using System;
using System.Linq;
using System.Collections.Generic;

namespace Blam.Gen3.Tags;

// Inside the namespace so these win over s&box's global Vector types when this compiles into the mount.
using Vector3 = System.Numerics.Vector3;

// A baked environment cube map (its position and image in the scenario's cubemaps bitmap for the BSP, ScenarioStructureBsp.Cubemaps): what the dynamic environment_mapping option reflects.
public sealed record StructureCubemap( Vector3 Position, int Index );

// A cluster: its first cube map is the one its own geometry reflects; the rest are the ones objects in it can pick from.
public sealed record StructureCluster( int Index, int Mesh, Vector3 Min, Vector3 Max, int Sky, IReadOnlyList<StructureCubemap> Cubemaps )
{
	public bool Contains( Vector3 p ) => p.X >= Min.X && p.X <= Max.X && p.Y >= Min.Y && p.Y <= Max.Y && p.Z >= Min.Z && p.Z <= Max.Z;
}

// A placement of an instanced geometry definition: world = position + scale * (x * forward + y * left + z * up).
public sealed record StructureInstance( int Index, float Scale, Vector3 Forward, Vector3 Left, Vector3 Up, Vector3 Position, int Definition, int Flags,
	int LightmapTexCoords, string Name, int LightmappingPolicy, Vector3 BoundingCenter, float BoundingRadius, IReadOnlyList<StructureCubemap> Cubemaps )
{
	// Flags: not in lightprobes 1, render only 2, doesn't block AOE 4, collidable 8, decal spacing 0x10, not for render 0x20.
	// Reach's bits 5..9 (rain blocker, vertical rain sheet, outside map, seam colliding, mostly planar) are kept from bit 16, so none of them reads as not for render.
	public bool RenderOnly => (Flags & 2) != 0;
	// Only collidable instances get Havok shapes (bipeds and vehicles move through the rest, High Ground's bushes); shots and other collision tests still hit both.
	public bool Collidable => (Flags & 8) != 0;
	public bool NotForRender => (Flags & 0x20) != 0;
	public bool IsMirrored => Vector3.Dot( Vector3.Cross( Forward, Left ), Up ) < 0;

	public Vector3 Transform( Vector3 p ) => Position + Scale * (p.X * Forward + p.Y * Left + p.Z * Up);
	public Vector3 TransformDirection( Vector3 d ) => d.X * Forward + d.Y * Left + d.Z * Up;
}

// An instanced geometry definition (in the BSP's tag resources): its mesh in the lightmap BSP's geometry, its compression bounds, its own collision.
public sealed record InstancedGeometryDefinition( int Index, int Mesh, int Compression, Vector3 BoundingOffset, float BoundingRadius, CollisionBsp Collision );

// A structure collision material: its shader, global material and the structure seam its faces close (+0x14, -1 for none).
public sealed record StructureCollisionMaterial( TagEntry Shader, int GlobalMaterial, int Seam )
{
	// Seam faces draw nothing: every seam material on the Halo 3 and ODST maps has no shader.
	public bool ClosesSeam => Shader is null && Seam >= 0;
}

// Seams are where campaign BSPs meet: each side closes the opening with faces of a null-shader material naming the same seam.
public static class StructureSeams
{
	// The seams at least two of the given BSPs close, which Halo walks through while both BSPs are loaded.
	public static HashSet<int> Shared( IEnumerable<IEnumerable<int>> seamsPerBsp )
	{
		var seen = new HashSet<int>();
		var shared = new HashSet<int>();
		foreach ( var seams in seamsPerBsp )
		{
			foreach ( var seam in seams.Distinct() )
			{
				if ( seam >= 0 && !seen.Add( seam ) )
					shared.Add( seam );
			}
		}
		return shared;
	}
}

// Where a game keeps the structure BSP (sbsp) blocks the readers use; Halo 3's by default.
public sealed record StructureBspOffsets
{
	public int Checksum { get; init; }
	public int CollisionMaterials { get; init; } = 0x28;
	public int LeafClusters { get; init; } = 0x34;
	public int WorldBounds { get; init; } = 0x40;

	// A portal: its back and front cluster (i16 each) and its vertex block.
	public int Portals { get; init; } = 0x7C;
	public int PortalSize { get; init; } = 0x28;
	public int PortalClusters { get; init; }
	public int PortalVertices { get; init; } = 0x1C;

	// Weather polyhedra block (0x1C each), or -1 where the game removed it from sbsp (Reach uses sddt rain blockers).
	public int WeatherPolyhedra { get; init; } = 0xAC;
	public int Clusters { get; init; } = 0xC4;
	public int ClusterSize { get; init; } = 0x118;
	public int ClusterMesh { get; init; } = 0xD8;
	public int ClusterDecoratorGrids { get; init; } = 0xE8;
	public int ClusterCubemaps { get; init; } = 0x10C;

	// A cluster's atmosphere fog palette index (i8, -1 unset; Reach's fogg, fog-composite.md §1.1), -1 where the game keeps it in the scenario's cluster data.
	public int ClusterFog { get; init; } = -1;

	// A cluster cube map (0x10): its image index, and the block of reference points the first of which places it (Reach), -1 where it holds its position at +0x0.
	public int CubemapIndex { get; init; } = 0xC;
	public int CubemapReferencePoints { get; init; } = -1;

	public int Materials { get; init; } = 0xD0;
	public int MaterialSize { get; init; } = 0x24;
	// The scenario's decals in this BSP, -1 where the game bakes them into the preplaced decal geometry instead (PreplacedDecals).
	public int RuntimeDecals { get; init; } = 0x174;
	public int Instances { get; init; } = 0x1C0;

	// Reach keeps only the instance names in the tag (StringId each) and the instances in the cache file tag resources (InstancedInstances).
	public int InstanceNames { get; init; } = -1;
	public int CacheFileResources { get; init; } = -1;
	public int DecoratorSets { get; init; } = 0x1CC;

	// The structure_bsp_tag_resources handle: collision BSP and instanced geometry definitions.
	public int TagResources { get; init; } = 0x38C;

	// An instanced geometry definition in those resources: the element, and its mesh and compression indices.
	public int InstancedDefinitionSize { get; init; } = 0xC4;
	public int InstancedDefinitionMesh { get; init; } = 0xBC;
	public int InstancedDefinitionCompression { get; init; } = 0xBE;

	// Where a definition's collision BSP starts, and its bounding sphere offset and radius (-1 where the instance has it instead).
	public int InstancedDefinitionCollision { get; init; } = 0x14;
	public int InstancedDefinitionBounds { get; init; } = 0x04;

	// A cluster decorator grid's block of i16 cumulative instance counts per decorator type (Reach), -1 where each instance names its type.
	public int DecoratorGridTypeEnds { get; init; } = -1;

	// The preplaced decal sets (0x1C) and their refs (0x1C), and the baked decal strips they draw from (Reach), -1 for none.
	public int PreplacedDecalSets { get; init; } = -1;
	public int PreplacedDecalRefs { get; init; } = -1;
	public int PreplacedDecalGeometry { get; init; } = -1;
}

// Where an instanced geometry instance keeps its fields in the cache file tag resources (Reach, 0x9C each).
public static class InstancedInstances
{
	public const int Block = 0x48, Size = 0x9C;
}

// A scenario_structure_bsp (sbsp) tag (geometry.md §2). Its own render geometry resource is dead: the vertices and indices are in the matching Lbsp's.
public sealed class StructureBspTag
{
	public TagEntry Tag { get; }
	public uint Checksum { get; }
	public Vector3 WorldMin { get; }
	public Vector3 WorldMax { get; }
	public IReadOnlyList<StructureCollisionMaterial> CollisionMaterials { get; }

	// The structure seams this BSP closes (StructureSeams).
	public IEnumerable<int> Seams => CollisionMaterials.Where( m => m.ClosesSeam ).Select( m => m.Seam ).Distinct();
	public IReadOnlyList<StructureCluster> Clusters { get; }
	public IReadOnlyList<TagEntry> Materials { get; }
	public IReadOnlyList<StructureInstance> Instances { get; }

	// Each collision BSP leaf's cluster (+0x34, a signed byte each), -1 for none.
	public IReadOnlyList<int> LeafClusters { get; }

	// The openings between clusters (+0x7C, 0x28 each: back and front cluster, plane index, centroid, radius, flags, vertices at +0x1C).
	public IReadOnlyList<(int Back, int Front, Vector3[] Points)> Portals { get; }

	public StructureBspTag( TagEntry tag )
	{
		Tag = tag;
		var d = tag.Data;
		var at = tag.Cache.Game.Offsets.StructureBsp;
		Checksum = d.U32( at.Checksum );
		WorldMin = new Vector3( d.F32( at.WorldBounds ), d.F32( at.WorldBounds + 8 ), d.F32( at.WorldBounds + 0x10 ) );
		WorldMax = new Vector3( d.F32( at.WorldBounds + 4 ), d.F32( at.WorldBounds + 0xC ), d.F32( at.WorldBounds + 0x14 ) );

		var collisionMaterials = new List<StructureCollisionMaterial>();
		foreach ( var m in d.Block( at.CollisionMaterials, 0x18 ) )
			collisionMaterials.Add( new StructureCollisionMaterial( m.Reference( 0 ), m.I16( 0x10 ), m.I16( 0x14 ) ) );
		CollisionMaterials = collisionMaterials;

		var clusters = new List<StructureCluster>();
		foreach ( var c in d.Block( at.Clusters, at.ClusterSize ) )
			clusters.Add( new StructureCluster( clusters.Count, c.I16( at.ClusterMesh ), new Vector3( c.F32( 0 ), c.F32( 8 ), c.F32( 0x10 ) ), new Vector3( c.F32( 4 ), c.F32( 0xC ), c.F32( 0x14 ) ), c.U8( 0x18 ), Cubemaps( c, at ) ) );
		Clusters = clusters;

		LeafClusters = d.Block( at.LeafClusters, 1 ).Select( l => (int)l.I8( 0 ) ).ToList();
		Portals = d.Block( at.Portals, at.PortalSize ).Select( p => ((int)p.I16( at.PortalClusters ), (int)p.I16( at.PortalClusters + 2 ), p.Block( at.PortalVertices, 0xC ).Select( v => v.Vec3( 0 ) ).ToArray()) ).ToList();

		var materials = new List<TagEntry>();
		foreach ( var m in d.Block( at.Materials, at.MaterialSize ) )
			materials.Add( m.Reference( 0 ) );
		Materials = materials;

		var instances = new List<StructureInstance>();
		if ( at.CacheFileResources >= 0 )
			ReadCacheFileInstances( tag, at, clusters, instances );
		else
		{
			foreach ( var i in d.Block( at.Instances, 0x78 ) )
			{
				instances.Add( new StructureInstance( instances.Count, i.F32( 0 ), i.Vec3( 4 ), i.Vec3( 0x10 ), i.Vec3( 0x1C ), i.Vec3( 0x28 ), i.I16( 0x34 ), i.U16( 0x36 ),
					i.I16( 0x38 ), i.StringId( 0x54 ) ?? "", i.I16( 0x5A ), i.Vec3( 0x40 ), i.F32( 0x4C ), Cubemaps( i, 0x70 ) ) );
			}
		}
		Instances = instances;
	}

	// Reach's instances (geometry.md §3.2): transform, definition and flags as Halo 3's, lightmap texcoords indexed by the instance itself, names in the tag.
	// The cube map sample (+0x94: i8 BSP, u8 cluster, i16 cluster cube map, i16 reference point, i16 image) picks one of its cluster's cube maps.
	static void ReadCacheFileInstances( TagEntry tag, StructureBspOffsets at, List<StructureCluster> clusters, List<StructureInstance> instances )
	{
		var data = tag.Cache.Resources.ReadControl( tag.Data.U32( at.CacheFileResources ) );
		if ( data is null )
			return;

		var names = tag.Data.Block( at.InstanceNames, 4 );
		foreach ( var o in data.Block( data.Root + InstancedInstances.Block, InstancedInstances.Size ) )
		{
			var index = instances.Count;
			var flags = data.U16( o + 0x36 );
			var cubemaps = Array.Empty<StructureCubemap>();
			int cluster = data.U8( o + 0x95 ), clusterCubemap = data.I16( o + 0x96 ), image = data.I16( o + 0x9A );
			if ( image >= 0 )
			{
				var position = cluster < clusters.Count && clusterCubemap >= 0 && clusterCubemap < clusters[cluster].Cubemaps.Count ? clusters[cluster].Cubemaps[clusterCubemap].Position : Vec3( data, o + 0x64 );
				cubemaps = [new StructureCubemap( position, image )];
			}

			instances.Add( new StructureInstance( index, data.F32( o ), Vec3( data, o + 4 ), Vec3( data, o + 0x10 ), Vec3( data, o + 0x1C ), Vec3( data, o + 0x28 ), data.I16( o + 0x34 ), (flags & 0x1F) | (flags & ~0x1F) << 11,
				index, index < names.Count ? names[index].StringId( 0 ) ?? "" : "", (sbyte)data.U8( o + 0x7D ), Vec3( data, o + 0x64 ), data.F32( o + 0x74 ), cubemaps ) );
		}
	}

	static Vector3 Vec3( ResourceData data, int offset ) => new( data.F32( offset ), data.F32( offset + 4 ), data.F32( offset + 8 ) );

	// A cluster's cube maps by the game's layout (Reach: i16 scenario cube map, i16 image, then the block of reference points the first of which places it).
	static IReadOnlyList<StructureCubemap> Cubemaps( TagView cluster, StructureBspOffsets at )
	{
		if ( at.CubemapReferencePoints < 0 )
			return Cubemaps( cluster, at.ClusterCubemaps );
		var block = cluster.Block( at.ClusterCubemaps, 0x10 );
		if ( block.Count == 0 )
			return Array.Empty<StructureCubemap>();
		var cubemaps = new StructureCubemap[block.Count];
		for ( var i = 0; i < block.Count; i++ )
		{
			var points = block[i].Block( at.CubemapReferencePoints, 0x10 );
			cubemaps[i] = new StructureCubemap( points.Count > 0 ? points[0].Vec3( 0 ) : Vector3.Zero, block[i].I16( at.CubemapIndex ) );
		}
		return cubemaps;
	}

	// A cube map block (0x10: position, i16 image index twice).
	static IReadOnlyList<StructureCubemap> Cubemaps( TagView view, int field )
	{
		var block = view.Block( field, 0x10 );
		if ( block.Count == 0 )
			return Array.Empty<StructureCubemap>();
		var cubemaps = new StructureCubemap[block.Count];
		for ( var i = 0; i < block.Count; i++ )
			cubemaps[i] = new StructureCubemap( block[i].Vec3( 0 ), block[i].I16( 0xC ) );
		return cubemaps;
	}

	// The cluster whose bounds hold a point, if any.
	public StructureCluster ClusterAt( Vector3 p )
	{
		foreach ( var cluster in Clusters )
		{
			if ( cluster.Contains( p ) )
				return cluster;
		}
		return null;
	}

	public RenderGeometry Geometry => new( Tag.Data, Tag.Cache.Game.Offsets.RenderGeometry.StructureBspOffset );

	// The baked preplaced decal strips (Reach), or null where the game has none.
	public RenderGeometry PreplacedDecalGeometry() => Tag.Cache.Game.Offsets.StructureBsp.PreplacedDecalGeometry is >= 0 and var offset ? new( Tag.Data, offset ) : null;

	// The structure_bsp_tag_resources resource handle: collision BSP and instanced geometry definitions.
	public uint TagResourcesHandle => Tag.Data.U32( Tag.Cache.Game.Offsets.StructureBsp.TagResources );

	// Resources read once per tag: the level build, its decals, visibility and the lightmap sampler all ask for the same (immutable) collision and definitions.
	static readonly System.Runtime.CompilerServices.ConditionalWeakTable<TagEntry, Lazy<StructureBspResources>> ResourcesCache = new();

	// The collision BSP and instanced geometry definitions, from the tag resources; null when they're stripped (010_jungle's 010_bsp_intro).
	public StructureBspResources LoadResources()
	{
		var tag = Tag;
		var lazy = ResourcesCache.GetValue( tag, static t => new Lazy<StructureBspResources>( () => ReadResources( t ), System.Threading.LazyThreadSafetyMode.ExecutionAndPublication ) );
		try
		{
			return lazy.Value;
		}
		catch
		{
			// A failed read (a closing file) isn't kept: the next caller tries again.
			if ( ResourcesCache.TryGetValue( tag, out var current ) && ReferenceEquals( current, lazy ) )
				ResourcesCache.Remove( tag );
			throw;
		}
	}

	static StructureBspResources ReadResources( TagEntry tag )
	{
		var at = tag.Cache.Game.Offsets.StructureBsp;
		var data = tag.Cache.Resources.Read( tag.Data.U32( at.TagResources ) );
		if ( data is null || !data.HasPrimary )
			return null;

		// Root: collision BSPs, large collision BSPs, instanced geometry definitions, havok data.
		var root = data.Root;
		var format = CollisionBspFormat.Of( tag.Cache );
		var collision = CollisionBsp.Structure( data, format );

		var definitions = new List<InstancedGeometryDefinition>();
		foreach ( var o in data.Block( root + 0x18, at.InstancedDefinitionSize ) )
		{
			var b = at.InstancedDefinitionBounds;
			definitions.Add( new InstancedGeometryDefinition( definitions.Count, data.I16( o + at.InstancedDefinitionMesh ), data.I16( o + at.InstancedDefinitionCompression ),
				b >= 0 ? new Vector3( data.F32( o + b ), data.F32( o + b + 4 ), data.F32( o + b + 8 ) ) : Vector3.Zero, b >= 0 ? data.F32( o + b + 0xC ) : 0,
				CollisionBsp.FromResource( data, o + at.InstancedDefinitionCollision, format, false ) ) );
		}

		return new StructureBspResources( collision, definitions );
	}
}

public sealed record StructureBspResources( CollisionBsp Collision, IReadOnlyList<InstancedGeometryDefinition> Definitions );
