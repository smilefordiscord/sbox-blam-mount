using Blam;
using Blam.Halo3;
using Blam.Halo3.Tags;

namespace Sandbox.Mounting.Blam.Halo3;

enum BitmapTextureKind
{
	// 2D and 3D textures as they are, arrays as texture arrays, cube maps as cube textures.
	Default,

	// One layer of an array as a 2D texture.
	Slice,
}

// Turns one image of a Halo 3 bitmap tag into a texture, from its interop resource's pages (see BitmapUpload for the formats).
// The tag read and pixel decode are Prepare's, so a scene's textures can prepare on workers ahead of their loads (ModelPrewarm); the texture is made on whichever thread loads it, as before.
sealed class BitmapTextureLoader( string mapPath, uint tagId, int index, BitmapTextureKind kind = BitmapTextureKind.Default, int slice = 0 ) : Halo3Loader
{
	protected override bool PreparesOffMainThread => true;

	protected override bool BuildsOnMainThread => false;

	// A streamed upload makes its texture reading mips from the mount's files as draws want them.
	sealed record Prepared( TextureUpload Upload, bool Streamed );

	protected override object Prepare()
	{
		try
		{
			var cache = Host.GetCache( mapPath );
			var tag = cache.GetTag( tagId ) ?? throw new InvalidDataException( $"No tag 0x{tagId:X8} in {cache.Name}" );
			var image = new BitmapTag( tag ).Images[index];

			// 2D images (and array layers asked for alone) stream their mips: the full size level's secondary page is read only when a draw wants it.
			if ( (image.Type, kind) is (BitmapType.Texture2D, _) or (BitmapType.Array, BitmapTextureKind.Slice) && BitmapUpload.Stream( image, image.Type == BitmapType.Array ? slice : 0 ) is { } upload )
				return new Prepared( upload, true );
			return new Prepared( Upload( BitmapPixels.Read( image ), kind, slice ), false );
		}
		catch ( Exception e )
		{
			Host.Logger.Warning( $"Couldn't load {Path}: {e.Message}" );
			return null;
		}
	}

	protected override object Build( object prepared )
	{
		var (upload, streamed) = (Prepared)prepared;
		try
		{
			return streamed ? TextureUploads.Create( upload, Path, Host ) : TextureUploads.Create( upload, Path );
		}
		catch ( Exception e )
		{
			Host.Logger.Warning( $"Couldn't load {Path}: {e.Message}" );
			return null;
		}
	}

	public static Texture Create( BitmapPixels pixels, BitmapTextureKind kind, int slice, string name ) => TextureUploads.Create( Upload( pixels, kind, slice ), name );

	static TextureUpload Upload( BitmapPixels pixels, BitmapTextureKind kind, int slice ) => (pixels.Image.Type, kind) switch
	{
		(BitmapType.CubeMap, _) => BitmapUpload.Cube( pixels ),
		(BitmapType.Array, BitmapTextureKind.Slice) => BitmapUpload.Texture2D( pixels, slice ),
		(BitmapType.Array, _) => BitmapUpload.Array( pixels ),
		(BitmapType.Texture3D, _) => BitmapUpload.Volume( pixels ),
		_ => BitmapUpload.Texture2D( pixels, 0 ),
	};
}
