using Blam;

namespace Sandbox.Mounting.Blam;

// The one place every mount's bitmaps become s&box textures (see TextureUpload for what each game's builder produces).
static class TextureUploads
{
	public static ImageFormat ImageFormatOf( UploadFormat format ) => format switch
	{
		UploadFormat.Dxt1 => ImageFormat.DXT1,
		UploadFormat.Dxt3 => ImageFormat.DXT3,
		UploadFormat.Dxt5 => ImageFormat.DXT5,
		UploadFormat.Bc7 => ImageFormat.BC7,
		UploadFormat.Ati1n => ImageFormat.ATI1N,
		UploadFormat.Ati2n => ImageFormat.ATI2N,
		UploadFormat.Rgba16F => ImageFormat.RGBA16161616F,
		UploadFormat.Ia88 => ImageFormat.IA88,
		_ => ImageFormat.RGBA8888,
	};

	public static Texture Create( TextureUpload upload, string name )
	{
		if ( upload is null )
			return null;

		var format = ImageFormatOf( upload.Format );
		return upload.Shape switch
		{
			UploadShape.Array => Texture.CreateArray( upload.Width, upload.Height, upload.Layers, format )
				.WithName( name ).WithData( upload.Data ).WithMips( upload.LevelCount ).WithStaticUsage().Finish(),
			UploadShape.Cube => Texture.CreateCube( upload.Width, upload.Height, format )
				.WithName( name ).WithData( upload.Data ).WithMips( upload.LevelCount ).WithStaticUsage().Finish(),
			UploadShape.Volume => Texture.CreateVolume( upload.Width, upload.Height, upload.Layers, format )
				.WithName( name ).WithData( upload.Data ).WithMips( upload.LevelCount ).WithStaticUsage().Finish(),
			_ => Texture.Create( upload.Width, upload.Height, format )
				.WithName( name ).WithData( upload.Data ).WithMips( upload.LevelCount ).WithStaticUsage().Finish(),
		};
	}
}

// A frame of a sequence of whole bitmaps (HUD and menu images), under the frame's name: it returns the frame's bitmap texture, so nothing is decoded twice.
sealed class FrameTextureLoader( ResourceLoader bitmap ) : ResourceLoader<BaseGameMount>
{
	// Bitmap loaders are synchronous, so this normally completes inline; waiting here rather than awaiting keeps the engine from holding this loader's lock across a thread switch.
	protected override object Load() => bitmap.GetOrCreate().GetAwaiter().GetResult();
}
