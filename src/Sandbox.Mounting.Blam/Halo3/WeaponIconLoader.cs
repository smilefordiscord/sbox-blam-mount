using Blam.Halo3;

namespace Sandbox.Mounting.Blam.Halo3;

// A Halo 3 weapon's inventory and kill feed icon: its HUD schematic sprite (WeaponGlyph),
// tight-cropped and framed as Sandbox's icons are (WeaponIcon, unmirrored since Halo 3's face left).
sealed class WeaponIconLoader( string map, WeaponGlyph.Source source ) : Halo3Loader
{
	protected override object Load()
	{
		var cache = Host.GetCache( map );
		if ( WeaponGlyph.Read( cache, source ) is not var (glyph, glyphWidth, glyphHeight) )
			return null;

		var (rgba, width, height) = global::Blam.WeaponIcon.Frame( glyph, glyphWidth, glyphHeight, mirror: false );
		return TextureUploads.Create( global::Blam.TextureUpload.Rgba( rgba, width, height, mips: true ), Path );
	}
}
