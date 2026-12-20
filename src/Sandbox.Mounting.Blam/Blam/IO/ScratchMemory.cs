using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.IO.MemoryMappedFiles;

namespace Blam.IO;

// Memory off the managed heap, in memory-mapped temp files the OS writes out and drops under pressure; no file outlives the process, even if it dies (Windows deletes them on close, elsewhere they're unlinked as soon as they're open).
public sealed unsafe class ScratchMemory : IDisposable
{
	// Blocks share files of this size; a bigger block gets a file of its own.
	public const long SegmentSize = 64L << 20;
	const long Alignment = 4096;

	readonly string _directory;
	readonly List<Segment> _segments = new();
	Segment _current;
	long _bytes;
	long _fileBytes;
	bool _disposed;

	public ScratchMemory( string directory = null ) => _directory = directory ?? Path.GetTempPath();

	// Bytes handed out, and bytes of temp files holding them.
	public long Bytes { get { lock ( _segments ) return _bytes; } }
	public long FileBytes { get { lock ( _segments ) return _fileBytes; } }

	// A zeroed block, writable through its Memory, valid until this is disposed.
	public Block Allocate( int size )
	{
		ArgumentOutOfRangeException.ThrowIfNegative( size );
		var length = (size + Alignment - 1) / Alignment * Alignment;

		lock ( _segments )
		{
			ObjectDisposedException.ThrowIf( _disposed, this );

			Segment segment;
			if ( length >= SegmentSize )
				segment = Add( length );
			else
			{
				if ( _current is null || _current.Capacity - _current.Used < length )
					_current = Add( SegmentSize );
				segment = _current;
			}

			var offset = segment.Used;
			segment.Used += length;
			_bytes += size;
			return new Block( segment, offset, size );
		}
	}

	Segment Add( long capacity )
	{
		var segment = new Segment( Path.Combine( _directory, $"blam-{Environment.ProcessId}-{Guid.NewGuid():N}.tmp" ), capacity );
		_segments.Add( segment );
		_fileBytes += capacity;
		return segment;
	}

	public void Dispose()
	{
		lock ( _segments )
		{
			if ( _disposed )
				return;
			_disposed = true;
			foreach ( var segment in _segments )
				segment.Dispose();
			_segments.Clear();
			_current = null;
		}
	}

	internal sealed class Segment : IDisposable
	{
		readonly FileStream _file;
		readonly MemoryMappedFile _map;
		readonly MemoryMappedViewAccessor _view;
		volatile bool _disposed;

		public readonly byte* Pointer;
		public readonly long Capacity;
		public long Used;

		public Segment( string path, long capacity )
		{
			Capacity = capacity;
			// Unix only unlinks a DeleteOnClose file on Dispose, so a crash would leave it behind; unlinked now, it lives only as long as its handle and mapping.
			var unlink = !OperatingSystem.IsWindows();
			_file = new FileStream( path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1, unlink ? FileOptions.None : FileOptions.DeleteOnClose );
			try
			{
				if ( unlink )
					File.Delete( path );
				_file.SetLength( capacity );
				_map = MemoryMappedFile.CreateFromFile( _file, null, capacity, MemoryMappedFileAccess.ReadWrite, HandleInheritability.None, leaveOpen: true );
				_view = _map.CreateViewAccessor( 0, capacity, MemoryMappedFileAccess.ReadWrite );
				byte* pointer = null;
				_view.SafeMemoryMappedViewHandle.AcquirePointer( ref pointer );
				Pointer = pointer + _view.PointerOffset;
			}
			catch
			{
				_view?.Dispose();
				_map?.Dispose();
				_file.Dispose();
				throw;
			}
		}

		public void ThrowIfDisposed() => ObjectDisposedException.ThrowIf( _disposed, this );

		public void Dispose()
		{
			if ( _disposed )
				return;
			_disposed = true;
			_view.SafeMemoryMappedViewHandle.ReleasePointer();
			_view.Dispose();
			_map.Dispose();
			_file.Dispose();
		}
	}

	// One block of a scratch file; its spans throw once the scratch memory is disposed.
	public sealed class Block : MemoryManager<byte>
	{
		readonly Segment _segment;
		readonly long _offset;
		readonly int _length;

		internal Block( Segment segment, long offset, int length )
		{
			_segment = segment;
			_offset = offset;
			_length = length;
		}

		public override Span<byte> GetSpan()
		{
			_segment.ThrowIfDisposed();
			return new Span<byte>( _segment.Pointer + _offset, _length );
		}

		public override MemoryHandle Pin( int elementIndex = 0 )
		{
			ArgumentOutOfRangeException.ThrowIfGreaterThan( (uint)elementIndex, (uint)_length );
			_segment.ThrowIfDisposed();
			return new MemoryHandle( _segment.Pointer + _offset + elementIndex );
		}

		public override void Unpin() { }

		protected override void Dispose( bool disposing ) { }
	}
}
