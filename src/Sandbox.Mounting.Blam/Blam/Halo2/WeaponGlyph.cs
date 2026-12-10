using System.Linq;
using Blam.Halo2.TagData;

namespace Blam.Halo2;

// The weapon picture Halo 2's pickup messages draw: the fonts' weapon character (U+E112-E12B, an outlined side view) in the weapon's pickup message.
public static class WeaponGlyph
{
	const char First = '';
	const char Last = '';

	// The weapon's character, or null for weapons whose pickup message has none (vehicle guns, the juggernaut).
	public static int? CodePoint( CacheFile map, TagEntry weapon )
	{
		var id = weapon.Cache.TagData.U32( weapon.Address + TagLayouts.Item["pickup message"] );
		if ( id == 0 )
			return null;

		// Multiplayer maps hold only their own strings; the rest are shared.map's.
		foreach ( var cache in new[] { weapon.Cache, map, map.Shared }.Where( c => c is not null ).Distinct() )
		{
			foreach ( var (stringId, text) in cache.LocalizedStrings( 0 ) )
			{
				if ( stringId == id && text.FirstOrDefault( c => c is >= First and <= Last ) is var glyph and not '\0' )
					return glyph;
			}
		}

		return null;
	}
}
