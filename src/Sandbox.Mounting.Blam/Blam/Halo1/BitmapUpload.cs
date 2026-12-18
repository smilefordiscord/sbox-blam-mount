using System;
using System.Collections.Generic;
using System.Linq;
using Blam.Halo1.Tags;

namespace Blam.Halo1;

// What the mount uploads for a Halo CE bitmap: block compressed formats as they are, everything else decoded to RGBA8888.
public static class BitmapUpload
{
	public static bool IsSupported( BitmapData bitmap ) =>
		bitmap.Width > 0 && bitmap.Height > 0 && bitmap.Type switch
		{
			BitmapType.Texture2D or BitmapType.CubeMap => bitmap.IsBlockCompressed || BitmapDecoder.CanDecode( bitmap.Format ),

			// Every stock volume is uncompressed (A8Y8 plasma noise, AY8 light attenuation, X8R8G8B8 defaults).
			BitmapType.Texture3D => bitmap.Depth > 0 && BitmapDecoder.CanDecode( bitmap.Format ),
			_ => false,
		};

	public static UploadFormat FormatOf( BitmapFormat format ) => format switch
	{
		BitmapFormat.Dxt1 => UploadFormat.Dxt1,
		BitmapFormat.Dxt3 => UploadFormat.Dxt3,
		BitmapFormat.Dxt5 => UploadFormat.Dxt5,
		BitmapFormat.Bc7 => UploadFormat.Bc7,
		_ => UploadFormat.Rgba8888,
	};

	// A bitmap from its stored pixels (every face and level).
	public static TextureUpload Create( BitmapData bitmap, byte[] pixels ) => bitmap.Type switch
	{
		BitmapType.CubeMap => Cube( bitmap, pixels ),
		BitmapType.Texture3D => Levels( UploadShape.Volume, bitmap, pixels, UploadFormat.Rgba8888 ),
		_ => Levels( UploadShape.Texture2D, bitmap, pixels, FormatOf( bitmap.Format ) ),
	};

	// A 2D bitmap read level by level when s&box wants it (null for other types); read takes an offset into its pixel data and a length.
	public static TextureUpload Stream( BitmapData bitmap, Func<long, int, byte[]> read )
	{
		if ( bitmap.Type != BitmapType.Texture2D )
			return null;

		// Only levels a full chain has and the pixel data holds.
		var sizes = new List<int>();
		long stored = 0;
		for ( var level = 0; level < Math.Min( bitmap.LevelCount, TextureUpload.MaxLevels( bitmap.Width, bitmap.Height ) ); level++ )
		{
			stored += bitmap.GetLevelSize( level );
			if ( stored > bitmap.PixelDataSize )
				break;
			sizes.Add( bitmap.GetLevelSize( level ) );
		}
		if ( sizes.Count == 0 )
			return null;

		var format = FormatOf( bitmap.Format );
		var levels = new StoredLevels( sizes, read, ( level, data, into ) => ConvertInto( bitmap, data, level, format, into ) );
		return TextureUpload.Streamed( format, bitmap.Width, bitmap.Height, sizes.Count, levels );
	}

	// 2D textures, and 3D ones with their full mip chain: each level is stored linearly (x fastest, then y, then z slices), unswizzled, with depth halving like width and height (BlamInspect <map> volumecheck <bitmap>).
	static TextureUpload Levels( UploadShape shape, BitmapData bitmap, byte[] pixels, UploadFormat format )
	{
		var levels = new byte[bitmap.LevelCount][];
		var source = 0;
		for ( var level = 0; level < levels.Length; level++ )
		{
			var size = bitmap.GetLevelSize( level );
			levels[level] = Convert( bitmap, pixels.AsSpan( source, size ), level, format );
			source += size;
		}

		var layers = shape == UploadShape.Volume ? bitmap.Depth : 1;
		return new TextureUpload( shape, format, bitmap.Width, bitmap.Height, layers, levels.Length, TextureUpload.SmallestFirst( levels ) );
	}

	// A mipmapped cube map of the levels whose six faces are all in the pixels.
	static TextureUpload Cube( BitmapData bitmap, byte[] pixels )
	{
		var format = FormatOf( bitmap.Format );
		var maxCount = Math.Min( bitmap.LevelCount, TextureUpload.MaxLevels( bitmap.Width, bitmap.Height ) );
		var levels = new List<byte[][]>();
		var offset = 0;
		for ( var level = 0; level < maxCount; level++ )
		{
			var faceSize = bitmap.GetLevelSize( level );
			if ( offset + faceSize * 6 > pixels.Length )
				break;

			var faces = new byte[6][];
			for ( var face = 0; face < 6; face++ )
				faces[face] = Convert( bitmap, pixels.AsSpan( offset + TextureUpload.StoredCubeFace[face] * faceSize, faceSize ), level, format );
			levels.Add( faces );
			offset += faceSize * 6;
		}

		return new TextureUpload( UploadShape.Cube, format, bitmap.Width, bitmap.Height, 6, levels.Count, TextureUpload.SmallestFirst( levels ) );
	}

	// A bitmap tag's images side by side, left to right, full size level only, for a shader that picks one as it draws (numeric shaders' digits); null unless every image is a 2D texture of the same size and format.
	public static TextureUpload Strip( IReadOnlyList<BitmapData> bitmaps, Func<BitmapData, byte[]> readPixels )
	{
		var first = bitmaps.FirstOrDefault();
		if ( first is null || bitmaps.Any( b => b.Type != BitmapType.Texture2D || !IsSupported( b ) || b.Width != first.Width || b.Height != first.Height || b.Format != first.Format ) )
			return null;

		var format = FormatOf( first.Format );
		var images = bitmaps.Select( b => Convert( b, readPixels( b ).AsSpan( 0, b.GetLevelSize( 0 ) ), 0, format ) ).ToList();

		// Block compressed data is laid out in rows of 4x4 blocks, so for those a "row" is one row of blocks.
		var rows = format != UploadFormat.Rgba8888 ? (first.Height + 3) / 4 : first.Height;
		var rowSize = images[0].Length / rows;
		var strip = new byte[images[0].Length * images.Count];
		for ( var row = 0; row < rows; row++ )
		for ( var image = 0; image < images.Count; image++ )
			Array.Copy( images[image], row * rowSize, strip, (row * images.Count + image) * rowSize, rowSize );

		return new TextureUpload( UploadShape.Texture2D, format, first.Width * images.Count, first.Height, 1, 1, strip );
	}

	// One image of one mip level (every slice of it, for 3D textures) in the format it's uploaded in.
	public static byte[] Convert( BitmapData bitmap, ReadOnlySpan<byte> data, int level, UploadFormat format )
	{
		if ( format != UploadFormat.Rgba8888 )
			return data.ToArray();

		var rgba = new byte[PixelCount( bitmap, level ) * 4];
		ConvertInto( bitmap, data, level, format, rgba );
		return rgba;
	}

	// Convert into a buffer of exactly the level's upload size.
	public static void ConvertInto( BitmapData bitmap, ReadOnlySpan<byte> data, int level, UploadFormat format, Span<byte> into )
	{
		if ( format != UploadFormat.Rgba8888 )
			data[..into.Length].CopyTo( into );
		else
			BitmapDecoder.ToRgba8888( bitmap.Format, data, into, PixelCount( bitmap, level ) );
	}

	static int PixelCount( BitmapData bitmap, int level ) =>
		Math.Max( 1, bitmap.Width >> level ) * Math.Max( 1, bitmap.Height >> level ) * (bitmap.Type == BitmapType.Texture3D ? Math.Max( 1, bitmap.Depth >> level ) : 1);
}
