using Blam.Halo2;
using Blam.Halo2.Tags;

namespace Sandbox.Mounting.Blam.Halo2;

// Turns one bitmap of a Halo 2 bitmap tag into a texture, from its pixels in textures.dat (see BitmapUpload).
sealed class BitmapTextureLoader( BitmapData bitmap ) : Halo2Loader
{
	public static bool IsSupported( BitmapData bitmap ) => BitmapUpload.IsSupported( bitmap );

	// 2D bitmaps stream their mips from textures.dat, inflating only the chunks a batch of levels is in; the rest load whole.
	protected override object Load()
	{
		var host = Host;
		var textures = host.Textures;
		var upload = BitmapUpload.Stream( bitmap, ( offset, length ) => textures.ReadRange( bitmap.PixelDataOffset, offset, length ) );
		return TextureUploads.Create( upload ?? BitmapUpload.Create( bitmap, textures.Read( bitmap.PixelDataOffset, bitmap.PixelDataSize ) ), Path, host );
	}

	// A bitmap's pixels from textures.dat, read as a load so shutdown waits for it before closing the file.
	internal static byte[] ReadPixels( Halo2Mount mount, BitmapData bitmap ) =>
		mount.Read( () => (mount.Textures ?? throw new ObjectDisposedException( nameof( Halo2Mount ) )).Read( bitmap.PixelDataOffset, bitmap.PixelDataSize ) );

	// Same sized 2D bitmaps (the emblems' images, Emblems) as one atlas (see BitmapUpload.Flipbook), or null.
	public static Texture LoadFlipbook( Halo2Mount mount, string name, IReadOnlyList<BitmapData> frames, int columns = 0 ) =>
		TextureUploads.Create( BitmapUpload.Flipbook( frames, b => ReadPixels( mount, b ), columns ), name );

	// A water bump flipbook's frames as one texture array (see BitmapUpload.FlipbookArray), or null.
	public static Texture LoadFlipbookArray( Halo2Mount mount, string name, IReadOnlyList<BitmapData> frames ) =>
		TextureUploads.Create( BitmapUpload.FlipbookArray( frames, b => ReadPixels( mount, b ) ), name );

	// The full size image of a 2D bitmap as RGBA8888.
	public static byte[] TopLevelRgba( Halo2Mount mount, BitmapData bitmap ) => BitmapUpload.TopLevelRgba( bitmap, ReadPixels( mount, bitmap ) );
}
