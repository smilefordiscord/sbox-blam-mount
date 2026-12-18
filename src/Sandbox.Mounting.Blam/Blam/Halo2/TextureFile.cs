using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using Blam.IO;

namespace Blam.Halo2;

/// <summary>
/// <c>textures.dat</c>, which holds the pixels of every bitmap in every Halo 2 map.
/// </summary>
/// <remarks>
/// A bitmap's pixel offset points at an entry: <c>i32 n</c>, <c>i32 size[n]</c>, then the n chunks back to back.
/// A positive size is a zlib stream, a negative one that many bytes stored raw. Every chunk but the last inflates
/// to 0x40000 bytes, and together they are the bitmap's whole mip chain (every face of a level before the next level).
/// </remarks>
public sealed class TextureFile : IDisposable
{
	readonly RawFile _file;

	public string FilePath => _file.Path;

	public TextureFile( string path )
	{
		_file = new RawFile( path );
	}

	/// <summary>
	/// Inflates the entry at <paramref name="offset"/>. <paramref name="expectedLength"/> is the pixel data size
	/// the bitmap's description works out to.
	/// </summary>
	public byte[] Read( uint offset, int expectedLength )
	{
		var count = BinaryPrimitives.ReadInt32LittleEndian( _file.Read( offset, 4 ) );
		if ( count <= 0 || count > 4096 )
			throw new InvalidDataException( $"Bad chunk count {count} at 0x{offset:X} in '{_file.Path}'" );

		var sizes = _file.Read( offset + 4, count * 4 );
		var result = new byte[expectedLength];
		var position = offset + 4 + (long)count * 4;
		var written = 0;

		for ( var i = 0; i < count; i++ )
		{
			var size = BinaryPrimitives.ReadInt32LittleEndian( sizes.AsSpan( i * 4 ) );
			var stored = _file.Read( position, Math.Abs( size ) );
			position += Math.Abs( size );

			if ( size < 0 )
			{
				var n = Math.Min( stored.Length, result.Length - written );
				stored.AsSpan( 0, n ).CopyTo( result.AsSpan( written ) );
				written += n;
				continue;
			}

			using var input = new MemoryStream( stored );
			using var zlib = new ZLibStream( input, CompressionMode.Decompress );
			int read;
			while ( written < result.Length && (read = zlib.Read( result, written, result.Length - written )) > 0 )
				written += read;
		}

		if ( written != expectedLength )
			throw new InvalidDataException( $"Texture entry at 0x{offset:X} inflated to {written} bytes, expected {expectedLength}" );

		return result;
	}

	// Bytes every chunk but the last inflates to.
	public const int ChunkSize = 0x40000;

	// length bytes from start of the entry at offset, inflating only the chunks they're in.
	public byte[] ReadRange( uint offset, long start, int length )
	{
		var count = BinaryPrimitives.ReadInt32LittleEndian( _file.Read( offset, 4 ) );
		if ( count <= 0 || count > 4096 )
			throw new InvalidDataException( $"Bad chunk count {count} at 0x{offset:X} in '{_file.Path}'" );

		var sizes = _file.Read( offset + 4, count * 4 );
		var result = new byte[length];
		var position = offset + 4 + (long)count * 4;
		var end = start + length;
		var written = 0;
		byte[] inflated = null;

		for ( var i = 0; i < count && written < length; i++ )
		{
			var size = BinaryPrimitives.ReadInt32LittleEndian( sizes.AsSpan( i * 4 ) );
			var chunkStart = (long)i * ChunkSize;
			var stored = Math.Abs( size );
			if ( chunkStart + ChunkSize <= start )
			{
				position += stored;
				continue;
			}

			var bytes = _file.Read( position, stored );
			position += stored;
			ReadOnlySpan<byte> chunk = bytes;
			if ( size > 0 )
			{
				inflated ??= new byte[ChunkSize];
				using var input = new MemoryStream( bytes );
				using var zlib = new ZLibStream( input, CompressionMode.Decompress );
				int got = 0, read;
				while ( got < ChunkSize && (read = zlib.Read( inflated, got, ChunkSize - got )) > 0 )
					got += read;
				chunk = inflated.AsSpan( 0, got );
			}

			// Every chunk but the last is whole, or the range would be read from the wrong place.
			if ( chunk.Length != ChunkSize && i != count - 1 && chunkStart + chunk.Length < end )
				throw new InvalidDataException( $"Texture entry at 0x{offset:X} chunk {i} holds {chunk.Length} bytes, not 0x{ChunkSize:X}" );

			var from = (int)Math.Max( 0, start - chunkStart );
			var n = (int)Math.Min( chunk.Length - from, length - written );
			if ( n <= 0 )
				break;
			chunk.Slice( from, n ).CopyTo( result.AsSpan( written ) );
			written += n;
		}

		if ( written != length )
			throw new InvalidDataException( $"Texture entry at 0x{offset:X} ends before {end} bytes" );

		return result;
	}

	public void Dispose() => _file.Dispose();
}
