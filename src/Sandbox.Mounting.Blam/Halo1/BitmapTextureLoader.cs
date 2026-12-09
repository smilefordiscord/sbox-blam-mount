using Blam.Halo1;
using Blam.Halo1.Tags;

namespace Sandbox.Mounting.Blam.Halo1;

// Turns one bitmap from a Halo CE bitmap tag into a texture (see BitmapUpload).
sealed class BitmapTextureLoader( string mapPath, BitmapData bitmap ) : HaloCeLoader
{
	public static bool IsSupported( BitmapData bitmap ) => BitmapUpload.IsSupported( bitmap );

	protected override object Load() => Create( Host, mapPath, bitmap, Path );

	// Makes the texture directly, outside the resource system (see MaterialTextures.PrivateCopies).
	public static Texture Create( HaloCeMount host, string mapPath, BitmapData bitmap, string name ) =>
		TextureUploads.Create( BitmapUpload.Create( bitmap, ReadPixels( host, mapPath, bitmap ) ), name );

	// A bitmap's stored pixels (every face and level), from bitmaps.map or the map itself.
	internal static byte[] ReadPixels( HaloCeMount host, string mapPath, BitmapData bitmap ) => bitmap.IsExternal
		? host.Bitmaps.Read( bitmap.PixelDataOffset, bitmap.PixelDataSize )
		: host.ReadMap( mapPath, bitmap.PixelDataOffset, bitmap.PixelDataSize );

	// A bitmap tag's images side by side (see BitmapUpload.Strip), or null.
	public static Texture CreateStrip( HaloCeMount host, string mapPath, IReadOnlyList<BitmapData> bitmaps, string name ) =>
		TextureUploads.Create( BitmapUpload.Strip( bitmaps, b => ReadPixels( host, mapPath, b ) ), name );
}
