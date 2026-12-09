using Blam.Halo1;
using Blam.Halo1.Tags;

namespace Sandbox.Mounting.Blam.Halo1;

/// <summary>
/// One sprite of a sprite page as its own texture, cropped to its rectangle when it's first loaded.
/// Registered as <c>&lt;tag path&gt;/&lt;sequence&gt;_&lt;sprite&gt;</c> (see <see cref="MccMount.FrameTextureName"/>).
/// </summary>
/// <remarks>
/// Decoded to RGBA8888, so DXT pages don't need sprites on 4x4 block boundaries. Pages with mips get
/// a mip chain made from the crop (particles and decals are drawn small); HUD pages have none.
/// </remarks>
sealed class SpriteTextureLoader( string mapPath, BitmapData page, (int X, int Y, int Width, int Height) rect ) : HaloCeLoader
{
	protected override object Load()
	{
		var crop = SpriteCrop.Crop( page, BitmapTextureLoader.ReadPixels( Host, mapPath, page ), rect );
		return TextureUploads.Create( global::Blam.TextureUpload.Rgba( crop, rect.Width, rect.Height, page.MipmapCount > 0 ), Path );
	}
}
