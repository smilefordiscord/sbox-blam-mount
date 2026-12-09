using System.Collections.Generic;
using System.Linq;

using Blam.Halo2.TagData;

namespace Blam.Halo2.Tags;

// A collision BSP of a collision model's permutation, in the space of the node it moves with.
public sealed record CollisionNodeBsp( int Node, CollisionBsp Bsp );

public sealed record CollisionModelPermutation( string Name, IReadOnlyList<CollisionNodeBsp> Bsps );

public sealed record CollisionModelRegion( string Name, IReadOnlyList<CollisionModelPermutation> Permutations );

// A Halo 2 collision model (coll): what projectiles and traces hit on an object.
// Regions hold permutations, each a collision BSP per node: the node, then the BSP at +4 (TagLayouts.CollisionModel's surfaces, edges and vertices sit 4 bytes after CollisionBsp's).
public sealed class CollisionModelTag
{
	public static readonly TagClass Class = new( "coll" );

	public TagEntry Tag { get; }

	public IReadOnlyList<CollisionModelRegion> Regions { get; }
	public IReadOnlyList<string> Nodes { get; }

	public CollisionModelTag( TagEntry tag )
	{
		Tag = tag;
		var cache = tag.Cache;
		var data = cache.TagData;
		var a = tag.Address;
		var l = TagLayouts.CollisionModel;
		var node = l.Element( "nodes" );
		var region = l.Element( "regions" );
		var permutation = region.Element( "permutations" );
		var bsp = permutation.Element( "bsps" );

		Nodes = data.Elements( a + l["nodes"], node.Size ).Select( n => cache.GetString( data.U32( n + node["name"] ) ) ?? "" ).ToList();
		Regions = data.Elements( a + l["regions"], region.Size ).Select( r => new CollisionModelRegion(
			cache.GetString( data.U32( r + region["name"] ) ) ?? "",
			data.Elements( r + region["permutations"], permutation.Size ).Select( p => new CollisionModelPermutation(
				cache.GetString( data.U32( p + permutation["name"] ) ) ?? "",
				data.Elements( p + permutation["bsps"], bsp.Size ).Select( b => new CollisionNodeBsp( data.I16( b + bsp["node"] ), new CollisionBsp( data, b + 4 ) ) ).ToList() ) ).ToList() ) ).ToList();
	}

	public static bool IsCollisionModel( TagEntry tag ) => tag is { Address: not 0 } && tag.Class == Class;

	// The collision model's global material names, indexed by each BSP surface's Material.
	public IReadOnlyList<string> ReadMaterials()
	{
		var cache = Tag.Cache;
		var data = cache.TagData;
		var l = TagLayouts.CollisionModel;
		var material = l.Element( "materials" );
		return data.Elements( Tag.Address + l["materials"], material.Size ).Select( m => cache.GetString( data.U32( m + material["name"] ) ) ?? "" ).ToList();
	}
}
