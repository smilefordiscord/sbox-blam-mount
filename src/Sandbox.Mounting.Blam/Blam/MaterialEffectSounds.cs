using System;
using System.Collections.Generic;

namespace Blam;

// A material effects tag's (foot) sounds as Halo 2 and Halo 3 lay them out: for each kind of contact (a biped's 0 walk, 1 run, 3 shuffle, 4 jump, 5 land), a sound tag per global material name.
public static class MaterialEffectSounds
{
	// Each kind's sound tag paths by global material name; a material listed without a sound is left out, so it takes its parent's.
	public static List<Dictionary<string, string>> Read( TagSource data, ITagEntry foot, TagStruct layout )
	{
		var effects = layout.Field( "effects" );
		var sounds = effects.Struct.Field( "sounds" );
		var material = sounds.Struct;
		var kinds = new List<Dictionary<string, string>>();
		foreach ( var effect in data.BlockElements( data.TagAddress( foot ) + (uint)effects.Offset, effects.Struct.Size ) )
		{
			var byMaterial = new Dictionary<string, string>( StringComparer.Ordinal );
			foreach ( var entry in data.BlockElements( effect + (uint)sounds.Offset, material.Size ) )
			{
				var tag = data.Reference( entry + (uint)material.Offset( "tag" ) ) ?? data.Reference( entry + (uint)material.Offset( "secondary tag" ) );
				var name = data.StringId( entry + (uint)material.Offset( "material name" ) );
				if ( !string.IsNullOrEmpty( tag?.Path ) && !string.IsNullOrEmpty( name ) )
					byMaterial.TryAdd( name, tag.Path );
			}

			kinds.Add( byMaterial );
		}

		return kinds;
	}
}
