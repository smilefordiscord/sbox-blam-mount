using System.Collections.Generic;

namespace Blam.Gen3.Tags;

// Where a game keeps the model (hlmt) blocks the readers use; Halo 3's by default.
public sealed record ModelOffsets
{
	// The LOD render model reference; -1 where the game has none.
	public int LodRenderModel { get; init; } = 0x54;

	// A variant: the block, the element, and its regions, objects and instance group.
	public int Variants { get; init; } = 0x64;
	public int VariantSize { get; init; } = 0x30;
	public int VariantRegions { get; init; } = 0x14;
	public int VariantObjects { get; init; } = 0x20;
	public int VariantInstanceGroup { get; init; } = 0x2C;

	// A variant region's, permutation's, permutation state's and object's element sizes.
	public int RegionSize { get; init; } = 0x14;
	public int PermutationSize { get; init; } = 0x18;
	public int PermutationStateSize { get; init; } = 0x20;
	public int ObjectSize { get; init; } = 0x1C;

	// A permutation state's looping effect and its marker; -1 where states have none (Reach puts looping effects on instant responses).
	public int PermutationStateLoopingEffect { get; init; } = 0x8;
	public int PermutationStateMarker { get; init; } = 0x18;

	public int Materials { get; init; } = 0x7C;

	// Halo 3's new damage info block (0xA4); -1 where the game keeps its damage model elsewhere (Reach's damage sections).
	public int DamageInfo { get; init; } = 0x88;

	// Reach's damage info on the hlmt itself, read by ReachModelDamage; -1 where the game has none.
	public int DamageModel { get; init; } = -1;
}

// A model (hlmt) tag: what objects point at, naming the render model, collision model, animations and physics.
public sealed class ModelTag( TagEntry tag )
{
	public TagEntry Tag { get; } = tag;
	public TagEntry RenderModel => Live( Tag.Data.Reference( 0x00 ), "mode" );
	public TagEntry CollisionModel => Live( Tag.Data.Reference( 0x10 ), "coll" );
	public TagEntry Animation => Live( Tag.Data.Reference( 0x20 ), "jmad" );
	public TagEntry PhysicsModel => Live( Tag.Data.Reference( 0x30 ), "phmo" );
	public TagEntry LodRenderModel => Tag.Cache.Game.Offsets.Model.LodRenderModel < 0 ? null : Live( Tag.Data.Reference( Tag.Cache.Game.Offsets.Model.LodRenderModel ), "mode" );
	public int VariantCount => Tag.Data.Count( Tag.Cache.Game.Offsets.Model.Variants );

	// The model's materials (0x14): material name -> global material name, which collision surfaces name.
	public Dictionary<string, string> GlobalMaterials()
	{
		var result = new Dictionary<string, string>();
		foreach ( var m in Tag.Data.Block( Tag.Cache.Game.Offsets.Model.Materials, 0x14 ) )
		{
			if ( m.StringId( 0 ) is { Length: > 0 } name )
				result.TryAdd( name, m.StringId( 0xC ) );
		}
		return result;
	}

	// The region states the first damage info's instant responses set (0xA4; damage sections +0x68, 0x2C; instant responses +0xC, 0x88: region +0x40 to state +0x44, secondary region +0x48 to state +0x4C), in tag order.
	public IEnumerable<(string Region, int State)> RegionStateResponses()
	{
		var at = Tag.Cache.Game.Offsets.Model;
		if ( at.DamageModel >= 0 )
		{
			foreach ( var state in ReachModelDamage.RegionStates( Tag ) )
				yield return state;
			yield break;
		}
		if ( at.DamageInfo < 0 )
			yield break;
		var infos = Tag.Data.Block( at.DamageInfo, 0xA4 );
		if ( infos.Count == 0 )
			yield break;
		foreach ( var section in infos[0].Block( 0x68, 0x2C ) )
		{
			foreach ( var response in section.Block( 0xC, 0x88 ) )
			{
				yield return (response.StringId( 0x40 ), response.I16( 0x44 ));
				yield return (response.StringId( 0x48 ), response.I16( 0x4C ));
			}
		}
	}

	static TagEntry Live( TagEntry tag, string group ) => tag is { Address: not 0 } && tag.Class == new TagClass( group ) ? tag : null;
}
