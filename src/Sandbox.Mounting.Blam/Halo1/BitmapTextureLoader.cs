using Blam.Halo1;
using Blam.Halo1.Tags;

namespace Sandbox.Mounting.Blam.Halo1;

// Turns one bitmap from a Halo CE bitmap tag into a texture (see BitmapUpload).
sealed class BitmapTextureLoader( string mapPath, BitmapData bitmap ) : HaloCeLoader
{
	public static bool IsSupported( BitmapData bitmap ) => BitmapUpload.IsSupported( bitmap );

	// 2D bitmaps stream their mips from the files; the rest load whole.
	protected override object Load()
	{
		var host = Host;
		var upload = BitmapUpload.Stream( bitmap, ( offset, length ) => Read( host, mapPath, bitmap, offset, length ) );
		return upload is not null ? TextureUploads.Create( upload, Path, host ) : Create( host, mapPath, bitmap, Path );
	}

	// Makes the texture directly and whole, outside the resource system (see MaterialTextures.PrivateCopies).
	public static Texture Create( HaloCeMount host, string mapPath, BitmapData bitmap, string name ) =>
		TextureUploads.Create( BitmapUpload.Create( bitmap, ReadPixels( host, mapPath, bitmap ) ), name );

	// A bitmap's stored pixels (every face and level), from bitmaps.map or the map itself.
	internal static byte[] ReadPixels( HaloCeMount host, string mapPath, BitmapData bitmap ) => Read( host, mapPath, bitmap, 0, bitmap.PixelDataSize );

	static byte[] Read( HaloCeMount host, string mapPath, BitmapData bitmap, long offset, int length ) => bitmap.IsExternal
		? host.Bitmaps.Read( bitmap.PixelDataOffset + offset, length )
		: host.ReadMap( mapPath, bitmap.PixelDataOffset + offset, length );

	// A bitmap tag's images side by side (see BitmapUpload.Strip), or null.
	public static Texture CreateStrip( HaloCeMount host, string mapPath, IReadOnlyList<BitmapData> bitmaps, string name ) =>
		TextureUploads.Create( BitmapUpload.Strip( bitmaps, b => ReadPixels( host, mapPath, b ) ), name );
}
