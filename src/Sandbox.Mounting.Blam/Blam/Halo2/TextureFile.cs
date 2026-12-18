using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Runtime.ExceptionServices;
using System.Threading;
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
	const int CacheCapacity = 32;

	sealed class Entry
	{
		public long Position;
		public byte[] Data;
		public Entry Prev;
		public Entry Next;
	}

	sealed class InFlight
	{
		public byte[] Data;
		public Exception Error;
		public bool Done;
	}

	readonly RawFile _file;
	readonly object _cacheLock = new();
	readonly Dictionary<long, Entry> _byPosition = new( CacheCapacity );
	readonly Dictionary<long, InFlight> _inFlight = new();
	Entry _head;
	Entry _tail;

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
		var result = GC.AllocateUninitializedArray<byte>( expectedLength );
		var position = offset + 4 + (long)count * 4;
		var written = 0;

		if ( (long)count * ChunkSize >= expectedLength )
		{
			for ( var i = 0; i < count && written < expectedLength; i++ )
			{
				var size = BinaryPrimitives.ReadInt32LittleEndian( sizes.AsSpan( i * 4 ) );
				var stored = Math.Abs( size );
				var chunk = GetChunk( position, size );
				position += stored;

				var n = Math.Min( chunk.Length, expectedLength - written );
				chunk.AsSpan( 0, n ).CopyTo( result.AsSpan( written ) );
				written += n;
			}
		}
		else
		{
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
		var result = GC.AllocateUninitializedArray<byte>( length );
		var position = offset + 4 + (long)count * 4;
		var end = start + length;
		var written = 0;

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

			var chunk = GetChunk( position, size );
			position += stored;

			// Every chunk but the last is whole, or the range would be read from the wrong place.
			if ( chunk.Length != ChunkSize && i != count - 1 && chunkStart + chunk.Length < end )
				throw new InvalidDataException( $"Texture entry at 0x{offset:X} chunk {i} holds {chunk.Length} bytes, not 0x{ChunkSize:X}" );

			var from = (int)Math.Max( 0, start - chunkStart );
			var n = (int)Math.Min( chunk.Length - from, length - written );
			if ( n <= 0 )
				break;
			chunk.AsSpan( from, n ).CopyTo( result.AsSpan( written ) );
			written += n;
		}

		if ( written != length )
			throw new InvalidDataException( $"Texture entry at 0x{offset:X} ends before {end} bytes" );

		return result;
	}

	byte[] GetChunk( long position, int size )
	{
		if ( size == 0 )
			return [];

		InFlight existing = null;
		InFlight flight = null;

		lock ( _cacheLock )
		{
			if ( _byPosition.TryGetValue( position, out var hit ) )
			{
				MoveToHead( hit );
				return hit.Data;
			}

			if ( !_inFlight.TryGetValue( position, out existing ) )
			{
				flight = new InFlight();
				_inFlight[position] = flight;
			}
		}

		if ( existing is not null )
		{
			lock ( existing )
			{
				while ( !existing.Done )
					Monitor.Wait( existing );
			}

			if ( existing.Error is not null )
				ExceptionDispatchInfo.Capture( existing.Error ).Throw();
			return existing.Data;
		}

		byte[] chunk = null;
		Exception error = null;
		try
		{
			chunk = ReadAndInflateChunk( position, size );
		}
		catch ( Exception ex )
		{
			error = ex;
		}

		lock ( _cacheLock )
		{
			_inFlight.Remove( position );
			if ( error is null )
				PutLruLocked( position, chunk );
		}

		lock ( flight )
		{
			flight.Data = chunk;
			flight.Error = error;
			flight.Done = true;
			Monitor.PulseAll( flight );
		}

		if ( error is not null )
			ExceptionDispatchInfo.Capture( error ).Throw();
		return chunk;
	}

	byte[] ReadAndInflateChunk( long position, int size )
	{
		if ( size < 0 )
			return _file.Read( position, -size );

		var bytes = _file.Read( position, size );
		using var input = new MemoryStream( bytes );
		using var zlib = new ZLibStream( input, CompressionMode.Decompress );
		var buffer = GC.AllocateUninitializedArray<byte>( ChunkSize );
		int got = 0, read;
		while ( got < ChunkSize && (read = zlib.Read( buffer, got, ChunkSize - got )) > 0 )
			got += read;
		return got == ChunkSize ? buffer : buffer.AsSpan( 0, got ).ToArray();
	}

	void PutLruLocked( long position, byte[] data )
	{
		if ( _byPosition.TryGetValue( position, out var existing ) )
		{
			existing.Data = data;
			MoveToHead( existing );
			return;
		}

		if ( _byPosition.Count >= CacheCapacity )
		{
			var entry = _tail;
			_byPosition.Remove( entry.Position );
			entry.Position = position;
			entry.Data = data;
			_byPosition[position] = entry;
			MoveToHead( entry );
		}
		else
		{
			var entry = new Entry { Position = position, Data = data };
			_byPosition[position] = entry;
			AddToHead( entry );
		}
	}

	void MoveToHead( Entry entry )
	{
		if ( entry == _head )
			return;

		if ( entry.Prev is not null )
			entry.Prev.Next = entry.Next;
		if ( entry.Next is not null )
			entry.Next.Prev = entry.Prev;
		else
			_tail = entry.Prev;

		entry.Prev = null;
		entry.Next = _head;
		if ( _head is not null )
			_head.Prev = entry;
		else
			_tail = entry;
		_head = entry;
	}

	void AddToHead( Entry entry )
	{
		entry.Prev = null;
		entry.Next = _head;
		if ( _head is not null )
			_head.Prev = entry;
		else
			_tail = entry;
		_head = entry;
	}

	public void Dispose() => _file.Dispose();
}
