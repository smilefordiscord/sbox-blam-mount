using Blam.Halo2.Tags;
using SpriteCrop = Blam.Halo1.SpriteCrop;

namespace Sandbox.Mounting.Blam.Halo2;

// One sprite of a sprite page as its own texture, cropped to its rectangle when it's first loaded, as in the Halo CE mount.
// Pages with mips get a mip chain made from the crop; HUD pages have none.
sealed class SpriteFrameLoader( BitmapData page, (int X, int Y, int Width, int Height) rect ) : Halo2Loader
{
	public static bool CanCrop( BitmapData page ) => page.Type == BitmapType.Texture2D && BitmapTextureLoader.IsSupported( page );

	protected override object Load()
	{
		var crop = SpriteCrop.Cut( BitmapTextureLoader.TopLevelRgba( page ), page.Width, rect );
		return TextureUploads.Create( global::Blam.TextureUpload.Rgba( crop, rect.Width, rect.Height, page.MipmapCount > 0 ), Path );
	}
}
