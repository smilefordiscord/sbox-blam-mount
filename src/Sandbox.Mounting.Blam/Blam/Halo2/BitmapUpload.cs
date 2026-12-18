using System;
using System.Collections.Generic;
using System.Linq;
using Blam.Halo2.Tags;
using Halo1Decoder = Blam.Halo1.BitmapDecoder;
using Halo1Format = Blam.Halo1.Tags.BitmapFormat;

namespace Blam.Halo2;

// What the mount uploads for a Halo 2 bitmap from its pixels in textures.dat, as for Halo CE: DXT1/3/5 as they are, everything else RGBA8888, cube maps as real cube maps.
public static class BitmapUpload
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
		|| ((ushort)format <= (ushort)Halo1Format.A8R8G8B8 && Halo1Decoder.CanDecode( (Halo1Format)format ));

	public static UploadFormat FormatOf( BitmapFormat format ) => format switch
	{
		BitmapFormat.Dxt1 => UploadFormat.Dxt1,
		BitmapFormat.Dxt3 => UploadFormat.Dxt3,
		BitmapFormat.Dxt5 => UploadFormat.Dxt5,
		_ => UploadFormat.Rgba8888,
	};

	public static TextureUpload Create( BitmapData bitmap, byte[] pixels ) => bitmap.Type switch
	{
		BitmapType.CubeMap => Cube( bitmap, pixels ),
		BitmapType.Texture3D => new TextureUpload( UploadShape.Volume, UploadFormat.Rgba8888, bitmap.Width, bitmap.Height, bitmap.Depth, bitmap.LevelCount, SmallestFirst( bitmap, pixels, UploadFormat.Rgba8888 ) ),
		_ => new TextureUpload( UploadShape.Texture2D, FormatOf( bitmap.Format ), bitmap.Width, bitmap.Height, 1, bitmap.LevelCount, SmallestFirst( bitmap, pixels, FormatOf( bitmap.Format ) ) ),
	};

	// A 2D bitmap read level by level when s&box wants it (null for other types); read takes an offset into its pixel data and a length.
	public static TextureUpload Stream( BitmapData bitmap, Func<long, int, byte[]> read )
	{
		if ( bitmap.Type != BitmapType.Texture2D )
			return null;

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

	// Halo stores the full size level first; s&box wants the smallest first.
	static byte[] SmallestFirst( BitmapData bitmap, byte[] pixels, UploadFormat format )
	{
		var levels = new byte[bitmap.LevelCount][];
		var source = 0;
		for ( var level = 0; level < levels.Length; level++ )
		{
			var size = bitmap.GetLevelSize( level );
			levels[level] = Convert( bitmap, pixels.AsSpan( source, size ), level, format );
			source += size;
		}
		return TextureUpload.SmallestFirst( levels );
	}

	// Only levels whose six faces are all present in the pixel data; Halo 2 stores every face of a level before the next level.
	static TextureUpload Cube( BitmapData bitmap, byte[] pixels )
	{
		var format = FormatOf( bitmap.Format );
		var maxCount = Math.Min( bitmap.LevelCount, TextureUpload.MaxLevels( bitmap.Width, bitmap.Height ) );
		var levels = new List<byte[][]>();
		for ( var offset = 0; levels.Count < maxCount; )
		{
			var level = levels.Count;
			var size = bitmap.GetLevelSize( level );
			if ( offset + size * 6 > pixels.Length )
				break;

			var faces = new byte[6][];
			for ( var face = 0; face < 6; face++ )
				faces[face] = Convert( bitmap, pixels.AsSpan( offset + TextureUpload.StoredCubeFace[face] * size, size ), level, format );
			levels.Add( faces );
			offset += size * 6;
		}

		return new TextureUpload( UploadShape.Cube, format, bitmap.Width, bitmap.Height, 6, Math.Max( levels.Count, 1 ), TextureUpload.SmallestFirst( levels ) );
	}

	// A sequence of same sized 2D bitmaps (the emblems' images) as one RGBA8888 texture with the frames side by side, every level too (frame n's level in the n-th slot of that level), or null if they can't be.
	// Frames are power of two sized, so each level of the atlas is exactly its frames'; columns is the frames per row (frame n at column n % columns, row n / columns), 0 for one row.
	public static TextureUpload Flipbook( IReadOnlyList<BitmapData> frames, Func<BitmapData, byte[]> readPixels, int columns = 0 )
	{
		var first = frames.FirstOrDefault();
		if ( first is null || frames.Any( f => f.Type != BitmapType.Texture2D || f.Width != first.Width || f.Height != first.Height || !IsSupported( f ) )
			|| !System.Numerics.BitOperations.IsPow2( first.Width ) || !System.Numerics.BitOperations.IsPow2( first.Height ) )
			return null;

		var levelCount = frames.Min( f => f.LevelCount );
		columns = columns <= 0 ? frames.Count : Math.Min( columns, frames.Count );
		var rows = (frames.Count + columns - 1) / columns;
		var pixels = frames.Select( readPixels ).ToList();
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
				var rgba = Convert( frames[f], pixels[f].AsSpan( sources[f], size ), level, UploadFormat.Rgba8888 );
				sources[f] += size;

				for ( var row = 0; row < height; row++ )
					Array.Copy( rgba, row * rowSize, atlas, (((f / columns) * height + row) * columns + f % columns) * rowSize, rowSize );
			}

			levels[level] = atlas;
		}

		return new TextureUpload( UploadShape.Texture2D, UploadFormat.Rgba8888, first.Width * columns, first.Height * rows, 1, levelCount, TextureUpload.SmallestFirst( levels ) );
	}

	// A water bump flipbook's frames (17 played by time, or one) as one texture array (frame n in layer n), or null if they can't be.
	// V8U8 frames go up as two channel IA88 (red u, green v, biased by 128 as Convert's RGBA8888), frames sharing one block compressed format as that format, the rest as RGBA8888.
	public static TextureUpload FlipbookArray( IReadOnlyList<BitmapData> frames, Func<BitmapData, byte[]> readPixels )
	{
		var first = frames.FirstOrDefault();
		if ( first is null || frames.Any( f => f.Type != BitmapType.Texture2D || f.Width != first.Width || f.Height != first.Height || !IsSupported( f ) ) )
			return null;

		var sameFormat = frames.All( f => f.Format == first.Format );
		var format = !sameFormat ? UploadFormat.Rgba8888 : first.Format == BitmapFormat.V8U8 ? UploadFormat.Ia88 : FormatOf( first.Format );

		var levelCount = Math.Min( frames.Min( f => f.LevelCount ), TextureUpload.MaxLevels( first.Width, first.Height ) );
		var pixels = frames.Select( readPixels ).ToList();

		// Every frame of a level together.
		var levels = new byte[levelCount][][];
		for ( var level = 0; level < levelCount; level++ )
		{
			levels[level] = new byte[frames.Count][];
			for ( var f = 0; f < frames.Count; f++ )
			{
				var offset = 0;
				for ( var l = 0; l < level; l++ )
					offset += frames[f].GetLevelSize( l );
				var data = pixels[f].AsSpan( offset, frames[f].GetLevelSize( level ) );
				levels[level][f] = format == UploadFormat.Ia88 ? Biased( data ) : Convert( frames[f], data, level, format );
			}
		}

		return new TextureUpload( UploadShape.Array, format, first.Width, first.Height, frames.Count, levelCount, TextureUpload.SmallestFirst( levels ) );
	}

	// Signed V8U8 bytes biased by 128 into unsigned ones, as Convert does for RGBA8888.
	static byte[] Biased( ReadOnlySpan<byte> data )
	{
		var output = new byte[data.Length];
		for ( var i = 0; i < data.Length; i++ )
			output[i] = (byte)(data[i] ^ 0x80);
		return output;
	}

	// The full size image of a 2D bitmap as RGBA8888, from its pixels in textures.dat.
	public static byte[] TopLevelRgba( BitmapData bitmap, byte[] pixels ) => Convert( bitmap, pixels.AsSpan( 0, bitmap.GetLevelSize( 0 ) ), 0, UploadFormat.Rgba8888 );

	// One level (every slice of it, for 3D textures) in the format it's uploaded in.
	public static byte[] Convert( BitmapData bitmap, ReadOnlySpan<byte> data, int level, UploadFormat format )
	{
		if ( format != UploadFormat.Rgba8888 )
			return data.ToArray();

		var depth = bitmap.Type == BitmapType.Texture3D ? Math.Max( 1, bitmap.Depth >> level ) : 1;
		var rgba = new byte[Math.Max( 1, bitmap.Width >> level ) * Math.Max( 1, bitmap.Height >> level ) * depth * 4];
		ConvertInto( bitmap, data, level, format, rgba );
		return rgba;
	}

	// Convert into a buffer of exactly the level's upload size.
	public static void ConvertInto( BitmapData bitmap, ReadOnlySpan<byte> data, int level, UploadFormat format, Span<byte> rgba )
	{
		if ( format != UploadFormat.Rgba8888 )
		{
			data[..rgba.Length].CopyTo( rgba );
			return;
		}

		var width = Math.Max( 1, bitmap.Width >> level );
		var height = Math.Max( 1, bitmap.Height >> level );
		var depth = bitmap.Type == BitmapType.Texture3D ? Math.Max( 1, bitmap.Depth >> level ) : 1;
		var count = width * height * depth;

		switch ( bitmap.Format )
		{
			case BitmapFormat.Dxt1:
				Halo1Decoder.Dxt1ToRgba8888( data, rgba, width, height );
				break;

			case BitmapFormat.Dxt3:
				Halo1Decoder.Dxt3ToRgba8888( data, rgba, width, height );
				break;

			case BitmapFormat.Dxt5:
				Halo1Decoder.Dxt5ToRgba8888( data, rgba, width, height );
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
					rgba[i * 4] = 0;
					rgba[i * 4 + 1] = data[i * 2 + 1];
					rgba[i * 4 + 2] = data[i * 2];
					rgba[i * 4 + 3] = 255;
				}
				break;

			default:
				Halo1Decoder.ToRgba8888( (Halo1Format)bitmap.Format, data, rgba, count );
				break;
		}
	}
}
