using Blam.Halo2.Tags;
using Halo1Format = Blam.Halo1.Tags.BitmapFormat;

namespace Sandbox.Mounting.Blam.Halo2;

/// <summary>
/// Turns one bitmap of a Halo 2 bitmap tag into a texture, from its pixels in textures.dat.
/// </summary>
/// <remarks>
/// Works like the Halo CE loader: DXT1/5 (and DXT3 under Borealis) go to the GPU as they are, everything else becomes
/// RGBA8888, mips go smallest first, and cube maps become real cube maps under Borealis and a six face atlas before it.
/// </remarks>
sealed class BitmapTextureLoader( BitmapData bitmap ) : Halo2Loader
{
	public static bool IsSupported( BitmapData bitmap ) =>
		bitmap.Width > 0 && bitmap.Height > 0 && bitmap.ElementSize > 0 && CanConvert( bitmap.Format ) && bitmap.Type switch
		{
			BitmapType.Texture2D or BitmapType.CubeMap => true,
			BitmapType.Texture3D => bitmap.Depth > 0 && !bitmap.IsBlockCompressed,
			_ => false,
		};

	static bool CanConvert( BitmapFormat format ) => format is BitmapFormat.Dxt1 or BitmapFormat.Dxt3 or BitmapFormat.Dxt5
		or BitmapFormat.V8U8 or BitmapFormat.G8B8
		|| ((ushort)format <= (ushort)Halo1Format.A8R8G8B8 && global::Blam.Halo1.BitmapDecoder.CanDecode( (Halo1Format)format ));

	protected override object Load()
	{
		var pixels = Host.Textures.Read( bitmap.PixelDataOffset, bitmap.PixelDataSize );
		var format = UploadFormat( bitmap.Format );

		return bitmap.Type switch
		{
			BitmapType.CubeMap => LoadCubeMap( pixels, format ),
			BitmapType.Texture3D => LoadVolume( pixels ),
			_ => Load2D( pixels, format ),
		};
	}

	// Borealis uploads DXT3 natively; the old renderer shows it empty, so there it's decoded to RGBA8888.
	static ImageFormat UploadFormat( BitmapFormat format ) => format switch
	{
		BitmapFormat.Dxt1 => ImageFormat.DXT1,
		BitmapFormat.Dxt3 when Borealis.Active => ImageFormat.DXT3,
		BitmapFormat.Dxt5 => ImageFormat.DXT5,
		_ => ImageFormat.RGBA8888,
	};

	// Levels a full mip chain of this size can hold, so a tag claiming more can't overrun the upload.
	static int MaxLevels( int width, int height )
	{
		var levels = 1;
		for ( var s = Math.Max( width, height ); s > 1; s >>= 1 )
			levels++;
		return levels;
	}

	Texture Load2D( byte[] pixels, ImageFormat format )
	{
		// Block compressed mips smaller than one 4x4 block come out black on the old renderer, so there those chains stop at 4x4; Borealis uploads them down to 1x1.
		var levelCount = bitmap.LevelCount;
		if ( !Borealis.Active && format != ImageFormat.RGBA8888 )
		{
			while ( levelCount > 1 && Math.Min( bitmap.Width >> (levelCount - 1), bitmap.Height >> (levelCount - 1) ) < 4 )
				levelCount--;
		}

		return Texture.Create( bitmap.Width, bitmap.Height, format )
			.WithName( Path )
			.WithData( SmallestFirst( pixels, levelCount, format ) )
			.WithMips( levelCount )
			.WithStaticUsage()
			.Finish();
	}

	Texture LoadVolume( byte[] pixels )
	{
		return Texture.CreateVolume( bitmap.Width, bitmap.Height, bitmap.Depth, ImageFormat.RGBA8888 )
			.WithName( Path )
			.WithData( SmallestFirst( pixels, bitmap.LevelCount, ImageFormat.RGBA8888 ) )
			.WithMips( bitmap.LevelCount )
			.WithStaticUsage()
			.Finish();
	}

	/// <summary>
	/// A sequence of same sized 2D bitmaps (the water bump flipbooks: 17 frames played by time) as one RGBA8888
	/// texture with the frames side by side, every level too (frame n's level in the n-th slot of that level), or
	/// null if they can't be. Frames are power of two sized, so each level of the atlas is exactly its frames'.
	/// </summary>
	/// <param name="columns">Frames per row of the atlas, the rest in rows below (frame n at column n % columns,
	/// row n / columns); 0 for one row.</param>
	public static Texture LoadFlipbook( string name, IReadOnlyList<BitmapData> frames, int columns = 0 )
	{
		var first = frames.FirstOrDefault();
		if ( first is null || frames.Any( f => f.Type != BitmapType.Texture2D || f.Width != first.Width || f.Height != first.Height || !IsSupported( f ) )
			|| !System.Numerics.BitOperations.IsPow2( first.Width ) || !System.Numerics.BitOperations.IsPow2( first.Height ) )
			return null;

		var levelCount = frames.Min( f => f.LevelCount );
		columns = columns <= 0 ? frames.Count : Math.Min( columns, frames.Count );
		var rows = (frames.Count + columns - 1) / columns;
		var host = Halo2Mount.Current;
		var loaders = frames.Select( f => new BitmapTextureLoader( f ) ).ToList();
		var pixels = frames.Select( f => host.Textures.Read( f.PixelDataOffset, f.PixelDataSize ) ).ToList();
		var sources = new int[frames.Count];

		var levels = new byte[levelCount][];
		for ( var level = 0; level < levelCount; level++ )
		{
			var width = Math.Max( 1, first.Width >> level );
			var height = Math.Max( 1, first.Height >> level );
			var rowSize = width * 4;
			var atlas = new byte[rowSize * height * columns * rows];
			for ( var f = 0; f < frames.Count; f++ )
			{
				var size = frames[f].GetLevelSize( level );
				var rgba = loaders[f].Convert( pixels[f].AsSpan( sources[f], size ), level, ImageFormat.RGBA8888 );
				sources[f] += size;

				for ( var row = 0; row < height; row++ )
					Array.Copy( rgba, row * rowSize, atlas, (((f / columns) * height + row) * columns + f % columns) * rowSize, rowSize );
			}

			levels[level] = atlas;
		}

		var output = new byte[levels.Sum( l => l.Length )];
		var destination = 0;
		for ( var level = levels.Length - 1; level >= 0; level-- )
		{
			levels[level].CopyTo( output, destination );
			destination += levels[level].Length;
		}

		return Texture.Create( first.Width * columns, first.Height * rows, ImageFormat.RGBA8888 )
			.WithName( name )
			.WithData( output )
			.WithMips( levelCount )
			.WithStaticUsage()
			.Finish();
	}

	// A water bump flipbook's frames as one texture array (frame n in layer n) for Borealis, or null if they can't be.
	// V8U8 frames go up as two channel IA88 (red u, green v, biased by 128 as LoadFlipbook's), frames sharing one block compressed format as that format, the rest as RGBA8888.
	public static Texture LoadFlipbookArray( string name, IReadOnlyList<BitmapData> frames )
	{
		var first = frames.FirstOrDefault();
		if ( first is null || frames.Any( f => f.Type != BitmapType.Texture2D || f.Width != first.Width || f.Height != first.Height || !IsSupported( f ) ) )
			return null;

		var sameFormat = frames.All( f => f.Format == first.Format );
		var format = !sameFormat ? ImageFormat.RGBA8888 : first.Format switch
		{
			BitmapFormat.V8U8 => ImageFormat.IA88,
			BitmapFormat.Dxt1 => ImageFormat.DXT1,
			BitmapFormat.Dxt3 => ImageFormat.DXT3,
			BitmapFormat.Dxt5 => ImageFormat.DXT5,
			_ => ImageFormat.RGBA8888,
		};

		var levelCount = Math.Min( frames.Min( f => f.LevelCount ), MaxLevels( first.Width, first.Height ) );
		var host = Halo2Mount.Current;
		var loaders = frames.Select( f => new BitmapTextureLoader( f ) ).ToList();
		var pixels = frames.Select( f => host.Textures.Read( f.PixelDataOffset, f.PixelDataSize ) ).ToList();

		// Every frame of a level together, smallest level first.
		var parts = new List<byte[]>( levelCount * frames.Count );
		for ( var level = levelCount - 1; level >= 0; level-- )
		{
			for ( var f = 0; f < frames.Count; f++ )
			{
				var offset = 0;
				for ( var l = 0; l < level; l++ )
					offset += frames[f].GetLevelSize( l );
				var data = pixels[f].AsSpan( offset, frames[f].GetLevelSize( level ) );
				parts.Add( format == ImageFormat.IA88 ? Biased( data ) : loaders[f].Convert( data, level, format ) );
			}
		}

		return Texture.CreateArray( first.Width, first.Height, frames.Count, format )
			.WithName( name )
			.WithData( Concat( parts ) )
			.WithMips( levelCount )
			.WithStaticUsage()
			.Finish();
	}

	// Signed V8U8 bytes biased by 128 into unsigned ones, as Convert does for RGBA8888.
	static byte[] Biased( ReadOnlySpan<byte> data )
	{
		var output = new byte[data.Length];
		for ( var i = 0; i < data.Length; i++ )
			output[i] = (byte)(data[i] ^ 0x80);
		return output;
	}

	/// <summary>
	/// Halo stores the full size level first; s&amp;box wants the smallest first.
	/// </summary>
	byte[] SmallestFirst( byte[] pixels, int levelCount, ImageFormat format )
	{
		var levels = new byte[levelCount][];
		var source = 0;
		for ( var level = 0; level < levelCount; level++ )
		{
			var size = bitmap.GetLevelSize( level );
			levels[level] = Convert( pixels.AsSpan( source, size ), level, format );
			source += size;
		}

		var output = new byte[levels.Sum( l => l.Length )];
		var destination = 0;
		for ( var level = levels.Length - 1; level >= 0; level-- )
		{
			levels[level].CopyTo( output, destination );
			destination += levels[level].Length;
		}

		return output;
	}

	// Cube maps become a real mipmapped cube map under Borealis, or a 2D atlas of the six faces side by side (+X, -X, +Y, -Y, +Z, -Z), full size only, on the old renderer.
	// Halo 2 stores every face of a level before the next level (mip-major), faces in the order +X, +Y, -X, -Y, +Z, -Z, as Halo CE.
	Texture LoadCubeMap( byte[] pixels, ImageFormat format )
	{
		// Where each D3D face (+X, -X, +Y, -Y, +Z, -Z) is stored.
		ReadOnlySpan<int> storedFace = [0, 2, 1, 3, 4, 5];

		if ( Borealis.Active )
		{
			// Only levels whose six faces are all present in the pixel data.
			var maxCount = Math.Min( bitmap.LevelCount, MaxLevels( bitmap.Width, bitmap.Height ) );
			var levelOffsets = new int[maxCount];
			var levelCount = 0;
			for ( var offset = 0; levelCount < maxCount; levelCount++ )
			{
				var levelBytes = bitmap.GetLevelSize( levelCount ) * 6;
				if ( offset + levelBytes > pixels.Length )
					break;
				levelOffsets[levelCount] = offset;
				offset += levelBytes;
			}

			var parts = new List<byte[]>( levelCount * 6 );
			for ( var level = levelCount - 1; level >= 0; level-- )
			{
				var size = bitmap.GetLevelSize( level );
				for ( var face = 0; face < 6; face++ )
					parts.Add( Convert( pixels.AsSpan( levelOffsets[level] + storedFace[face] * size, size ), level, format ) );
			}

			return Texture.CreateCube( bitmap.Width, bitmap.Height, format )
				.WithName( Path )
				.WithData( Concat( parts ) )
				.WithMips( Math.Max( levelCount, 1 ) )
				.WithStaticUsage()
				.Finish();
		}

		var faceSize = bitmap.GetLevelSize( 0 );
		var faces = new byte[6][];
		for ( var face = 0; face < 6; face++ )
			faces[face] = Convert( pixels.AsSpan( storedFace[face] * faceSize, faceSize ), 0, format );

		// Interleave the faces row by row; for block compressed data a row is a row of 4x4 blocks.
		var rows = format != ImageFormat.RGBA8888 ? (bitmap.Height + 3) / 4 : bitmap.Height;
		var rowSize = faces[0].Length / rows;

		var atlas = new byte[faces[0].Length * 6];
		for ( var row = 0; row < rows; row++ )
		for ( var face = 0; face < 6; face++ )
			Array.Copy( faces[face], row * rowSize, atlas, (row * 6 + face) * rowSize, rowSize );

		return Texture.Create( bitmap.Width * 6, bitmap.Height, format )
			.WithName( Path )
			.WithData( atlas )
			.WithStaticUsage()
			.Finish();
	}

	static byte[] Concat( List<byte[]> parts )
	{
		var output = new byte[parts.Sum( p => p.Length )];
		var destination = 0;
		foreach ( var part in parts )
		{
			part.CopyTo( output, destination );
			destination += part.Length;
		}
		return output;
	}

	// The full size image of a 2D bitmap as RGBA8888, from its pixels in textures.dat.
	public byte[] TopLevelRgba( byte[] pixels ) => Convert( pixels.AsSpan( 0, bitmap.GetLevelSize( 0 ) ), 0, ImageFormat.RGBA8888 );

	/// <summary>
	/// Converts one level (every slice of it, for 3D textures) to the format it's uploaded in.
	/// </summary>
	byte[] Convert( ReadOnlySpan<byte> data, int level, ImageFormat format )
	{
		if ( format != ImageFormat.RGBA8888 )
			return data.ToArray();

		var width = Math.Max( 1, bitmap.Width >> level );
		var height = Math.Max( 1, bitmap.Height >> level );
		var depth = bitmap.Type == BitmapType.Texture3D ? Math.Max( 1, bitmap.Depth >> level ) : 1;
		var count = width * height * depth;
		var rgba = new byte[count * 4];

		switch ( bitmap.Format )
		{
			case BitmapFormat.Dxt1:
				global::Blam.Halo1.BitmapDecoder.Dxt1ToRgba8888( data, rgba, width, height );
				break;

			case BitmapFormat.Dxt3:
				global::Blam.Halo1.BitmapDecoder.Dxt3ToRgba8888( data, rgba, width, height );
				break;

			case BitmapFormat.Dxt5:
				global::Blam.Halo1.BitmapDecoder.Dxt5ToRgba8888( data, rgba, width, height );
				break;

			// Two signed bytes (u, v): stored biased by 128 in red and green, like an unsigned normal map.
			case BitmapFormat.V8U8:
				for ( var i = 0; i < count; i++ )
				{
					rgba[i * 4] = (byte)((sbyte)data[i * 2] + 128);
					rgba[i * 4 + 1] = (byte)((sbyte)data[i * 2 + 1] + 128);
					rgba[i * 4 + 2] = 255;
					rgba[i * 4 + 3] = 255;
				}
				break;

			// Two unsigned bytes: green in the high byte, blue in the low one (the Xbox layout; not checked in engine).
			case BitmapFormat.G8B8:
				for ( var i = 0; i < count; i++ )
				{
					rgba[i * 4 + 1] = data[i * 2 + 1];
					rgba[i * 4 + 2] = data[i * 2];
					rgba[i * 4 + 3] = 255;
				}
				break;

			default:
				global::Blam.Halo1.BitmapDecoder.ToRgba8888( (Halo1Format)bitmap.Format, data, rgba, count );
				break;
		}

		return rgba;
	}
}
