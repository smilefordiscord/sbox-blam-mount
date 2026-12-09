using System;
using Blam.Halo1.Tags;

namespace Blam.Halo1;

/// <summary>
/// Cuts single sprites out of Halo CE sprite pages: HUD digits, crosshairs and icons, particle
/// frames, decal variations. The page's full size image is decoded and the sprite's rectangle
/// copied out (see <see cref="RgbaPixels"/>), with a fresh mip chain if the page had mips.
/// </summary>
public static class SpriteCrop
{
	public static bool CanCrop( BitmapData page ) =>
		page.Type == BitmapType.Texture2D && page.Width > 0 && page.Height > 0 && BitmapDecoder.CanDecodeImage( page.Format );

	/// <summary>
	/// Decodes the page's full size image (the start of <paramref name="pixels"/>) and returns the
	/// rectangle as RGBA8888.
	/// </summary>
	public static byte[] Crop( BitmapData page, ReadOnlySpan<byte> pixels, (int X, int Y, int Width, int Height) rect )
	{
		var rgba = new byte[page.Width * page.Height * 4];
		BitmapDecoder.DecodeImage( page.Format, pixels[..page.GetLevelSize( 0 )], rgba, page.Width, page.Height );
		return RgbaPixels.Cut( rgba, page.Width, rect );
	}
}
