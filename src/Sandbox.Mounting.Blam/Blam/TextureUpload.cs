using System;
using System.Collections.Generic;
using System.Linq;

namespace Blam;

// The formats a bitmap goes to s&box in (mapped to ImageFormat by the mount).
public enum UploadFormat
{
	Dxt1,
	Dxt3,
	Dxt5,
	Bc7,
	Ati1n,
	Ati2n,
	Rgba16F,
	Rgba8888,
	Ia88,
}

public enum UploadShape
{
	Texture2D,
	Array,
	Cube,
	Volume,
}

// A 2D texture's levels read when they're wanted, in the upload format (texture streaming): thread-safe, as batches can overlap.
public interface ILevelSource
{
	// Reads what levels first to end - 1 need, in one go (one file read, a page, a range of an entry).
	ILevelReader Open( int first, int end );
}

public interface ILevelReader : IDisposable
{
	// Fills one opened level, exactly its upload size.
	void Read( int level, Span<byte> into );
}

// Converts one stored level to the upload format, filling all of into.
public delegate void ConvertLevel( int level, ReadOnlySpan<byte> stored, Span<byte> into );

// Levels stored back to back, largest first (CE's and Halo 2's 2D bitmaps): a batch is one read of its byte range, each level converted as it's asked for.
public sealed class StoredLevels : ILevelSource
{
	readonly long[] _offsets;
	readonly Func<long, int, byte[]> _read;
	readonly ConvertLevel _convert;

	// read takes an offset into the stored levels and a length.
	public StoredLevels( IReadOnlyList<int> sizes, Func<long, int, byte[]> read, ConvertLevel convert )
	{
		_offsets = new long[sizes.Count + 1];
		for ( var level = 0; level < sizes.Count; level++ )
			_offsets[level + 1] = _offsets[level] + sizes[level];
		_read = read;
		_convert = convert;
	}

	public ILevelReader Open( int first, int end )
	{
		var start = _offsets[first];
		return new Reader( this, start, _read( start, checked((int)(_offsets[end] - start)) ) );
	}

	sealed class Reader( StoredLevels levels, long start, byte[] data ) : ILevelReader
	{
		public void Read( int level, Span<byte> into )
		{
			var offset = (int)(levels._offsets[level] - start);
			levels._convert( level, data.AsSpan( offset, (int)(levels._offsets[level + 1] - levels._offsets[level]) ), into );
		}

		public void Dispose() { }
	}
}

// Texture data ready for s&box, for every game: levels smallest first, each level holding every layer (array slice, cube face, volume slice) in order.
// A streamed 2D upload has Levels instead of Data.
public sealed record TextureUpload( UploadShape Shape, UploadFormat Format, int Width, int Height, int Layers, int LevelCount, byte[] Data )
{
	public ILevelSource Levels { get; init; }

	// A 2D upload whose levels are read when wanted.
	public static TextureUpload Streamed( UploadFormat format, int width, int height, int levelCount, ILevelSource levels ) =>
		new( UploadShape.Texture2D, format, width, height, 1, levelCount, null ) { Levels = levels };

	// Bytes s&box wants for one level of one layer in a format.
	public static int LevelSize( UploadFormat format, int width, int height ) => format switch
	{
		UploadFormat.Dxt1 or UploadFormat.Ati1n => Math.Max( 1, (width + 3) / 4 ) * Math.Max( 1, (height + 3) / 4 ) * 8,
		UploadFormat.Dxt3 or UploadFormat.Dxt5 or UploadFormat.Bc7 or UploadFormat.Ati2n => Math.Max( 1, (width + 3) / 4 ) * Math.Max( 1, (height + 3) / 4 ) * 16,
		UploadFormat.Rgba16F => width * height * 8,
		UploadFormat.Ia88 => width * height * 2,
		_ => width * height * 4,
	};

	public int LevelSize( int level ) => LevelSize( Format, Math.Max( 1, Width >> level ), Math.Max( 1, Height >> level ) );

	// The data of a streamed upload read whole, smallest level first, for a texture that needs every level at once.
	public byte[] ReadAll()
	{
		if ( Data is not null || Levels is null )
			return Data;
		var data = new byte[Enumerable.Range( 0, LevelCount ).Sum( LevelSize )];
		using var reader = Levels.Open( 0, LevelCount );
		var offset = 0;
		for ( var level = LevelCount - 1; level >= 0; level-- )
		{
			var size = LevelSize( level );
			reader.Read( level, data.AsSpan( offset, size ) );
			offset += size;
		}
		return data;
	}

	// Every game stores cube faces +X +Y -X -Y +Z -Z; this is the stored face of each D3D face (+X -X +Y -Y +Z -Z).
	public static ReadOnlySpan<int> StoredCubeFace => [0, 2, 1, 3, 4, 5];

	// Levels a full mip chain of this size holds, so a tag claiming more can't overrun an upload.
	public static int MaxLevels( int width, int height )
	{
		var levels = 1;
		for ( var s = Math.Max( width, height ); s > 1; s >>= 1 )
			levels++;
		return levels;
	}

	// One upload's data from its parts, already in upload order.
	public static byte[] Concat( IReadOnlyCollection<byte[]> parts )
	{
		var output = new byte[parts.Sum( p => p.Length )];
		var offset = 0;
		foreach ( var part in parts )
		{
			part.CopyTo( output, offset );
			offset += part.Length;
		}
		return output;
	}

	// The data of levels stored largest first (as every game stores them), each level's layers in order.
	public static byte[] SmallestFirst( IReadOnlyList<byte[][]> levels )
	{
		var parts = new List<byte[]>();
		for ( var level = levels.Count - 1; level >= 0; level-- )
			parts.AddRange( levels[level] );
		return Concat( parts );
	}

	// One level after another, largest first, of a single layer.
	public static byte[] SmallestFirst( IReadOnlyList<byte[]> levels ) => SmallestFirst( levels.Select( l => new[] { l } ).ToList() );

	// The full mip chain of an RGBA8888 image down to 1x1, largest first, each texel the rounded average of the 2x2 above it (edges clamped).
	public static List<byte[]> BoxMipChain( byte[] rgba, int width, int height )
	{
		var levels = new List<byte[]> { rgba };
		int w = width, h = height;
		while ( w > 1 || h > 1 )
		{
			int nw = Math.Max( 1, w / 2 ), nh = Math.Max( 1, h / 2 );
			var level = levels[^1];
			var next = new byte[nw * nh * 4];
			for ( var y = 0; y < nh; y++ )
			for ( var x = 0; x < nw; x++ )
			for ( var c = 0; c < 4; c++ )
			{
				int x0 = Math.Min( x * 2, w - 1 ), x1 = Math.Min( x * 2 + 1, w - 1 );
				int y0 = Math.Min( y * 2, h - 1 ), y1 = Math.Min( y * 2 + 1, h - 1 );
				var sum = level[(y0 * w + x0) * 4 + c] + level[(y0 * w + x1) * 4 + c] + level[(y1 * w + x0) * 4 + c] + level[(y1 * w + x1) * 4 + c];
				next[(y * nw + x) * 4 + c] = (byte)((sum + 2) / 4);
			}

			levels.Add( next );
			w = nw;
			h = nh;
		}
		return levels;
	}

	// An RGBA8888 image from its levels, largest first.
	public static TextureUpload Rgba( IReadOnlyList<byte[]> levels, int width, int height ) =>
		new( UploadShape.Texture2D, UploadFormat.Rgba8888, width, height, 1, levels.Count, SmallestFirst( levels ) );

	// An RGBA8888 image (a sprite cut from its page), with a mip chain made from it when its page had mips.
	public static TextureUpload Rgba( byte[] rgba, int width, int height, bool mips )
	{
		return Rgba( mips ? RgbaPixels.MipChain( rgba, width, height ) : [rgba], width, height );
	}
}
