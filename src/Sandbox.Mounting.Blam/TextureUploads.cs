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

	// A streamed 2D upload (TextureUpload.Levels) streams its mips from streamFrom's files as draws want them; without a mount it's read whole now, for a texture that must be all there at once (a bake, a readback).
	public static Texture Create( TextureUpload upload, string name, MccMount streamFrom = null )
	{
		if ( upload is null )
			return null;

		var format = ImageFormatOf( upload.Format );
		if ( upload.Levels is { } levels && streamFrom is not null )
			return Stream( upload, levels, format, name, streamFrom );

		var data = upload.ReadAll();
		return upload.Shape switch
		{
			UploadShape.Array => Texture.CreateArray( upload.Width, upload.Height, upload.Layers, format )
				.WithName( name ).WithData( data ).WithMips( upload.LevelCount ).WithStaticUsage().Finish(),
			UploadShape.Cube => Texture.CreateCube( upload.Width, upload.Height, format )
				.WithName( name ).WithData( data ).WithMips( upload.LevelCount ).WithStaticUsage().Finish(),
			UploadShape.Volume => Texture.CreateVolume( upload.Width, upload.Height, upload.Layers, format )
				.WithName( name ).WithData( data ).WithMips( upload.LevelCount ).WithStaticUsage().Finish(),
			_ => Texture.Create( upload.Width, upload.Height, format )
				.WithName( name ).WithData( data ).WithMips( upload.LevelCount ).WithStaticUsage().Finish(),
		};
	}

	// The engine reads the smallest levels (up to 64 KiB) here and the rest on workers, maybe overlapping and after the mount is gone, so the source only reads files the mount still holds open.
	static Texture Stream( TextureUpload upload, ILevelSource levels, ImageFormat format, string name, MccMount mount )
	{
		var generation = mount.Generation;
		return Texture.Create( upload.Width, upload.Height, format ).WithName( name )
			.WithMipSource( upload.LevelCount, request =>
			{
				using var scope = mount.BeginRead( generation );
				var first = request[0].Level;
				try
				{
					using var reader = levels.Open( first, first + request.Count );
					foreach ( var mip in request.Mips )
						reader.Read( mip.Level, mip.Data );
				}
				// The engine retries IOException and InvalidDataException and stops at ObjectDisposedException; anything else is a bitmap that will never read, so it stops too.
				catch ( Exception e ) when ( e is not (ObjectDisposedException or IOException or InvalidDataException) )
				{
					mount.Logger.Warning( $"{name}: can't read its mip levels ({e.Message})" );
					throw new ObjectDisposedException( $"{name}: {e.Message}", e );
				}
			} )
			.Finish();
	}
}

// A frame of a sequence of whole bitmaps (HUD and menu images), under the frame's name: it returns the frame's bitmap texture, so nothing is decoded twice.
sealed class FrameTextureLoader( ResourceLoader bitmap ) : ResourceLoader<BaseGameMount>
{
	// Bitmap loaders are synchronous, so this normally completes inline; waiting here rather than awaiting keeps the engine from holding this loader's lock across a thread switch.
	protected override object Load() => bitmap.GetOrCreate().GetAwaiter().GetResult();
}
