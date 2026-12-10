using System.Linq;
using Blam.Halo1.TagData;
using Blam.Halo1.Tags;

namespace Blam.Halo1;

// The weapon picture Halo CE's pickup messages draw: the weapon HUD interface's messaging sequence in the HUD globals' icon bitmap (hud_msg_icons), an outlined side view.
public static class WeaponGlyph
{
	// The icon bitmap and its sprite's page and rectangle, or null for weapons without a HUD or a picture (the flag, the ball).
	public static (BitmapTag Bitmap, BitmapData Page, (int X, int Y, int Width, int Height) Rect)? Find( CacheFile cache, TagEntry weapon )
	{
		var data = cache.TagData;
		var hud = cache.GetTagReference( data, weapon.Address + TagLayouts.Weapon["hud interface"] );
		var icons = IconBitmap( cache );
		if ( hud is null || icons is null )
			return null;

		var sequence = data.I16( hud.Address + TagLayouts.WeaponHudInterface["messaging sequence index"] );
		var bitmap = new BitmapTag( cache, icons );
		if ( sequence < 0 || sequence >= bitmap.Sequences.Count || bitmap.Sequences[sequence].Sprites is not [var sprite, ..] )
			return null;
		if ( sprite.BitmapIndex < 0 || sprite.BitmapIndex >= bitmap.Bitmaps.Count || !SpriteCrop.CanCrop( bitmap.Bitmaps[sprite.BitmapIndex] ) )
			return null;

		var page = bitmap.Bitmaps[sprite.BitmapIndex];
		return (bitmap, page, sprite.GetPixelRect( page ));
	}

	// globals > interface bitmaps > hud globals > icon bitmap.
	static TagEntry IconBitmap( CacheFile cache )
	{
		var matg = cache.Tags.FirstOrDefault( t => t.Class == new TagClass( "matg" ) );
		if ( matg is null )
			return null;

		var data = cache.TagData;
		var block = TagLayouts.Globals.Field( "interface bitmaps" );
		if ( data.I32( matg.Address + (uint)block.Offset ) <= 0 )
			return null;

		var first = data.U32( matg.Address + (uint)block.Offset + 4 );
		var hudGlobals = cache.GetTagReference( data, first + block.Struct["hud globals"] );
		return hudGlobals is null ? null : cache.GetTagReference( data, hudGlobals.Address + TagLayouts.HudGlobals["icon bitmap"] );
	}
}
