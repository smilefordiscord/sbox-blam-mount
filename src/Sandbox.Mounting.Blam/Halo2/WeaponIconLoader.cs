
namespace Sandbox.Mounting.Blam.Halo2;

// A weapon's inventory and kill feed icon: its character from Halo's pickup messages (WeaponGlyph) in the font with the largest ones, framed as Sandbox's icons are (WeaponIcon).
sealed class WeaponIconLoader( int codePoint ) : Halo2Loader
{
	protected override object Load()
	{
		if ( Host.WeaponGlyphFont?.ReadGlyph( codePoint ) is not var (glyph, glyphWidth, glyphHeight) )
			return null;

		var (rgba, width, height) = global::Blam.WeaponIcon.Frame( glyph, glyphWidth, glyphHeight );
		return TextureUploads.Create( global::Blam.TextureUpload.Rgba( rgba, width, height, mips: true ), Path );
	}
}
