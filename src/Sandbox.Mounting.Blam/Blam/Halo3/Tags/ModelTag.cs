using System.Collections.Generic;

namespace Blam.Halo3.Tags;

// Where a game keeps the model (hlmt) blocks the readers use; Halo 3's by default.
public sealed record ModelOffsets
{
	// A variant: the element, and its regions, objects and instance group.
	public int VariantSize { get; init; } = 0x30;
	public int VariantRegions { get; init; } = 0x14;
	public int VariantObjects { get; init; } = 0x20;
	public int VariantInstanceGroup { get; init; } = 0x2C;

	public int Materials { get; init; } = 0x7C;
	public int DamageInfo { get; init; } = 0x88;
}

// A model (hlmt) tag: what objects point at, naming the render model, collision model, animations and physics.
public sealed class ModelTag( TagEntry tag )
{
	public TagEntry Tag { get; } = tag;
	public TagEntry RenderModel => Live( Tag.Data.Reference( 0x00 ), "mode" );
	public TagEntry CollisionModel => Live( Tag.Data.Reference( 0x10 ), "coll" );
	public TagEntry Animation => Live( Tag.Data.Reference( 0x20 ), "jmad" );
	public TagEntry PhysicsModel => Live( Tag.Data.Reference( 0x30 ), "phmo" );
	public TagEntry LodRenderModel => Live( Tag.Data.Reference( 0x54 ), "mode" );
	public int VariantCount => Tag.Data.Count( 0x64 );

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
		var infos = Tag.Data.Block( Tag.Cache.Game.Offsets.Model.DamageInfo, 0xA4 );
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
