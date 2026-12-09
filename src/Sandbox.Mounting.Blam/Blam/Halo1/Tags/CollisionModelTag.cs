using System;
using System.Collections.Generic;
using System.Linq;

using Blam.Halo1.TagData;

namespace Blam.Halo1.Tags;

// Inside the namespace so these win over s&box's global types when this compiles into the mount.
using Vector3 = System.Numerics.Vector3;

/// <summary>
/// A damage material of a collision model: what a part of the object is made of, and how much
/// damage hitting it does.
/// </summary>
/// <param name="Flags">Head 1 (hits here count as headshots).</param>
/// <param name="MaterialType">Index into <see cref="MaterialTypes.Names"/>, -1 for none.</param>
public sealed record CollisionMaterial( string Name, uint Flags, int MaterialType, float ShieldLeakFraction, float ShieldDamageMultiplier, float BodyDamageMultiplier )
{
	public bool IsHead => (Flags & 1) != 0;
	public string MaterialTypeName => MaterialTypes.Name( MaterialType );
}

/// <summary>
/// A damage region of a collision model. Regions match the model's regions by index, and each
/// region's permutations pick the BSP of the collision nodes in it.
/// </summary>
/// <param name="Flags">Lives until object dies 1, forces object to die 2, dies when object dies 4,
/// dies when object is damaged 8, disappears when shield is off 0x10, inhibits melee attack 0x20,
/// inhibits weapon attack 0x40, inhibits walking 0x80, forces drop weapon 0x100, causes head-maimed
/// scream 0x200.</param>
/// <param name="DamageThreshold">The fraction of body damage the region takes before it's destroyed (0 for never).</param>
public sealed record CollisionRegion( string Name, uint Flags, float DamageThreshold, TagEntry DestroyedEffect, IReadOnlyList<string> Permutations );

/// <summary>
/// A sphere AI pathfinding steers around, on a node.
/// </summary>
public sealed record PathfindingSphere( int Node, Vector3 Center, float Radius );

/// <summary>
/// A node of a collision model: the collision geometry that moves with one of the model's nodes
/// (same index), one BSP per permutation of its region, in the node's space.
/// </summary>
/// <param name="Region">Index into <see cref="CollisionModelTag.Regions"/>, -1 for none (no collision).</param>
public sealed record CollisionNode( string Name, int Region, int Parent, int NextSibling, int FirstChild, IReadOnlyList<CollisionBsp> Bsps );

/// <summary>
/// Reader for <c>coll</c> (model collision geometry) tags: an object's damage settings and the
/// collision geometry projectiles and other objects hit.
/// </summary>
/// <remarks>
/// Offsets come from TagLayouts.CollisionModel, except a node's BSPs (<see cref="NodeBspsOffset"/>,
/// see <see cref="CollisionBsp"/>). The modifiers block (52 byte elements) is unused by Halo CE;
/// the pathfinding box is x, y and z ranges and permutations are 32 byte names.
///
/// Halo tests each node's BSP for the permutation its region shows (clamped to the BSPs there
/// are) in the space of the object's node with the same index.
/// </remarks>
public sealed class CollisionModelTag
{
	// A node's BSPs block, which the layout writes as bounds (TagLayouts.Damage's node extra) rather than as a field.
	public const uint NodeBspsOffset = 0x34;

	public TagEntry Tag { get; }
	public uint Flags { get; }
	public int IndirectDamageMaterial { get; }
	public float MaximumBodyVitality { get; }
	public float BodySystemShock { get; }
	public float FriendlyDamageResistance { get; }
	public float AreaDamageEffectThreshold { get; }
	public float BodyDamagedThreshold { get; }
	public float BodyDestroyedThreshold { get; }
	public float MaximumShieldVitality { get; }
	public int ShieldMaterialType { get; }
	public float ShieldFailureThreshold { get; }
	public float MaximumShieldFailure { get; }
	public float MinimumShieldStunDamage { get; }
	public float ShieldStunTime { get; }
	public float ShieldRechargeTime { get; }
	public float ShieldDamagedThreshold { get; }

	public TagEntry LocalizedDamageEffect { get; }
	public TagEntry AreaDamageEffect { get; }
	public TagEntry BodyDamagedEffect { get; }
	public TagEntry BodyDepletedEffect { get; }
	public TagEntry BodyDestroyedEffect { get; }
	public TagEntry ShieldDamagedEffect { get; }
	public TagEntry ShieldDepletedEffect { get; }
	public TagEntry ShieldRechargingEffect { get; }

	public IReadOnlyList<CollisionMaterial> Materials { get; }
	public IReadOnlyList<CollisionRegion> Regions { get; }
	public int ModifierCount { get; }
	public Vector3 PathfindingBoxMin { get; }
	public Vector3 PathfindingBoxMax { get; }
	public IReadOnlyList<PathfindingSphere> PathfindingSpheres { get; }
	public IReadOnlyList<CollisionNode> Nodes { get; }

	public static readonly TagClass Class = new( "coll" );

	public CollisionModelTag( CacheFile cache, TagEntry tag )
	{
		if ( tag.Class != Class )
			throw new ArgumentException( $"{tag} is not a collision model tag", nameof( tag ) );

		Tag = tag;
		var data = cache.TagData;
		var a = tag.Address;
		var l = TagLayouts.CollisionModel;

		Flags = data.U32( a + l["flags"] );
		IndirectDamageMaterial = data.I16( a + l["indirect damage material"] );
		MaximumBodyVitality = data.F32( a + l["maximum body vitality"] );
		BodySystemShock = data.F32( a + l["body system shock"] );
		FriendlyDamageResistance = data.F32( a + l["friendly damage resistance"] );
		LocalizedDamageEffect = cache.GetTagReference( data, a + l["localized damage effect"] );
		AreaDamageEffectThreshold = data.F32( a + l["area damage effect threshold"] );
		AreaDamageEffect = cache.GetTagReference( data, a + l["area damage effect"] );
		BodyDamagedThreshold = data.F32( a + l["body damaged threshold"] );
		BodyDamagedEffect = cache.GetTagReference( data, a + l["body damaged effect"] );
		BodyDepletedEffect = cache.GetTagReference( data, a + l["body depleted effect"] );
		BodyDestroyedThreshold = data.F32( a + l["body destroyed threshold"] );
		BodyDestroyedEffect = cache.GetTagReference( data, a + l["body destroyed effect"] );
		MaximumShieldVitality = data.F32( a + l["maximum shield vitality"] );
		ShieldMaterialType = data.I16( a + l["shield material type"] );
		ShieldFailureThreshold = data.F32( a + l["shield failure threshold"] );
		MaximumShieldFailure = data.F32( a + l["failing shield leak fraction"] );
		MinimumShieldStunDamage = data.F32( a + l["minimum stun damage"] );
		ShieldStunTime = data.F32( a + l["stun time"] );
		ShieldRechargeTime = data.F32( a + l["recharge time"] );
		ShieldDamagedThreshold = data.F32( a + l["shield damaged threshold"] );
		ShieldDamagedEffect = cache.GetTagReference( data, a + l["shield damaged effect"] );
		ShieldDepletedEffect = cache.GetTagReference( data, a + l["shield depleted effect"] );
		ShieldRechargingEffect = cache.GetTagReference( data, a + l["shield recharging effect"] );

		var material = l.Element( "materials" );
		Materials = data.Block( a + l["materials"], material.Size ).Select( m => new CollisionMaterial(
			data.CString( m + material["name"], 32 ), data.U32( m + material["flags"] ), data.I16( m + material["material type"] ),
			data.F32( m + material["shield leak percentage"] ), data.F32( m + material["shield damage multiplier"] ), data.F32( m + material["body damage multiplier"] ) ) ).ToList();

		var region = l.Element( "regions" );
		var permutation = region.Element( "permutations" );
		Regions = data.Block( a + l["regions"], region.Size ).Select( r => new CollisionRegion(
			data.CString( r + region["name"], 32 ), data.U32( r + region["flags"] ), data.F32( r + region["damage threshold"] ), cache.GetTagReference( data, r + region["destroyed effect"] ),
			data.Block( r + region["permutations"], permutation.Size ).Select( p => data.CString( p + permutation["name"], 32 ) ).ToList() ) ).ToList();

		ModifierCount = data.I32( a + l["modifiers"] );
		PathfindingBoxMin = new Vector3( data.F32( a + l["pathfinding box x"] ), data.F32( a + l["pathfinding box y"] ), data.F32( a + l["pathfinding box z"] ) );
		PathfindingBoxMax = new Vector3( data.F32( a + l["pathfinding box x"] + 4 ), data.F32( a + l["pathfinding box y"] + 4 ), data.F32( a + l["pathfinding box z"] + 4 ) );

		var sphere = l.Element( "pathfinding spheres" );
		PathfindingSpheres = data.Block( a + l["pathfinding spheres"], sphere.Size ).Select( s => new PathfindingSphere(
			data.I16( s + sphere["node"] ), data.Vec3( s + sphere["center"] ), data.F32( s + sphere["radius"] ) ) ).ToList();

		var node = l.Element( "nodes" );
		Nodes = data.Block( a + l["nodes"], node.Size ).Select( n => new CollisionNode(
			data.CString( n + node["name"], 32 ), data.I16( n + node["region"] ), data.I16( n + node["parent node"] ), data.I16( n + node["next sibling node"] ), data.I16( n + node["first child node"] ),
			data.Block( n + NodeBspsOffset, CollisionBsp.Size ).Select( b => new CollisionBsp( data, b ) ).ToList() ) ).ToList();
	}

	/// <summary>
	/// The BSP Halo tests for a node when its region shows a permutation (the base permutation is 0),
	/// or null if the node has none.
	/// </summary>
	public CollisionBsp NodeBsp( int node, int permutation = 0 )
	{
		var bsps = Nodes[node].Bsps;
		if ( Nodes[node].Region < 0 || bsps.Count == 0 )
			return null;

		return bsps[Math.Clamp( permutation, 0, bsps.Count - 1 )];
	}

	// The BSP Halo tests for a node of an object showing these region permutations (by region index, missing ones 0), or null for none.
	public CollisionBsp NodeBsp( int node, IReadOnlyList<int> regionPermutations ) =>
		NodeBspIndex( node, regionPermutations ) is var index and >= 0 ? Nodes[node].Bsps[index] : null;

	// The index of that BSP in the node's BSPs, -1 for none (no region, no BSPs, or a permutation of -1 as collision_models.c skips).
	public int NodeBspIndex( int node, IReadOnlyList<int> regionPermutations )
	{
		var region = Nodes[node].Region;
		var count = Nodes[node].Bsps.Count;
		if ( region < 0 || count == 0 )
			return -1;

		var permutation = regionPermutations is not null && region < regionPermutations.Count ? regionPermutations[region] : 0;
		return permutation < 0 ? -1 : Math.Clamp( permutation, 0, count - 1 );
	}

	/// <summary>
	/// The material type of a material index, -1 for none.
	/// </summary>
	public int MaterialTypeOf( int material ) =>
		material >= 0 && material < Materials.Count && MaterialTypes.IsValid( Materials[material].MaterialType ) ? Materials[material].MaterialType : -1;

	/// <summary>
	/// A node BSP as convex pieces (see <see cref="CollisionBsp.ConvexPieces"/>), each with the
	/// material type it's made of. A BSP of one material type keeps its pieces; one mixing types is
	/// split into its solid cells (even if it's convex), each given the type with the most area on
	/// its boundary (see <see cref="CollisionBsp.DominantMaterial"/>).
	/// </summary>
	/// <param name="maximumHalfEdges">The most half-edges a piece may have (see <see cref="CollisionBsp.SolidCells"/>).</param>
	public List<(int MaterialType, Vector3[] Points)> TypedPieces( CollisionBsp bsp, int maximumHalfEdges = int.MaxValue )
	{
		var types = bsp.Surfaces.Select( s => MaterialTypeOf( s.Material ) ).Distinct().ToList();
		if ( types.Count <= 1 )
		{
			var type = types.Count == 1 ? types[0] : -1;
			return bsp.ConvexPieces( maximumHalfEdges ).Select( p => (type, p) ).ToList();
		}

		var pieces = bsp.SolidCells( maximumHalfEdges );
		if ( pieces.Count == 0 )
			pieces = bsp.ConvexPieces( maximumHalfEdges );
		return pieces.Select( p => (bsp.DominantMaterial( p, MaterialTypeOf ), p) ).ToList();
	}

	/// <summary>
	/// The material of a surface, or null if it has none.
	/// </summary>
	public CollisionMaterial Material( CollisionBspSurface surface ) =>
		surface.Material >= 0 && surface.Material < Materials.Count ? Materials[surface.Material] : null;
}
