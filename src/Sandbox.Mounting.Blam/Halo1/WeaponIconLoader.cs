using Blam.Halo1;
using Blam.Halo1.Tags;

namespace Sandbox.Mounting.Blam.Halo1;

// A weapon's inventory and kill feed icon: its picture from Halo's pickup messages (WeaponGlyph), framed as Sandbox's icons are (WeaponIcon).
sealed class WeaponIconLoader( string mapPath, BitmapData page, (int X, int Y, int Width, int Height) rect ) : HaloCeLoader
{
	protected override object Load()
	{
		var glyph = SpriteCrop.Crop( page, BitmapTextureLoader.ReadPixels( Host, mapPath, page ), rect );
		var (rgba, width, height) = global::Blam.WeaponIcon.Frame( glyph, rect.Width, rect.Height );
		return TextureUploads.Create( global::Blam.TextureUpload.Rgba( rgba, width, height, mips: true ), Path );
	}
}
