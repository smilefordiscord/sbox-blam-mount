using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Threading;

namespace Blam.IO;

// Memory off the managed heap, in memory-mapped temp files the OS writes out and drops under pressure; no file outlives the process, even if it dies (Windows deletes them on close, elsewhere they're unlinked as soon as they're open).
public sealed unsafe class ScratchMemory : IDisposable
{
	// Blocks share files of this size; a bigger block gets a file of its own.
	public const long SegmentSize = 16L << 20;
	const long Alignment = 4096;

	// How long a collected block's range waits before reuse or its file's deletion, since a span taken from it can outlive its last reference.
	internal TimeSpan ReuseDelay { get; init; } = TimeSpan.FromSeconds( 15 );

	static long _processFileBytes;
	static long _processPeakFileBytes;

	// Bytes of every scratch file of this process now, and the most there have been.
	internal static long ProcessFileBytes => Interlocked.Read( ref _processFileBytes );
	internal static long ProcessPeakFileBytes => Interlocked.Read( ref _processPeakFileBytes );

	readonly string _directory;
	readonly List<Segment> _segments = new();
	readonly Dictionary<long, Dead> _dead = new();
	Timer _reclaimTimer;
	long _nextId;
	long _bytes;
	long _fileBytes;
	bool _disposed;

	public ScratchMemory( string directory = null ) => _directory = directory ?? Path.GetTempPath();

	// Bytes handed out and still referenced, and bytes of temp files holding them.
	public long Bytes { get { lock ( _segments ) return _bytes; } }
	public long FileBytes { get { lock ( _segments ) return _fileBytes; } }

	// A zeroed block, writable through its Memory, valid until this is disposed or nothing references the block.
	public Block Allocate( int size )
	{
		ArgumentOutOfRangeException.ThrowIfNegative( size );
		var length = (size + Alignment - 1) / Alignment * Alignment;

		lock ( _segments )
		{
			ObjectDisposedException.ThrowIf( _disposed, this );
			ReclaimLocked();

			Segment segment = null;
			long offset = 0;
			if ( length >= SegmentSize )
			{
				segment = Add( length, dedicated: true );
				segment.Used = length;
			}
			else
			{
				foreach ( var s in _segments )
				{
					if ( !s.Dedicated && s.TryTake( length, out offset ) )
					{
						segment = s;
						break;
					}
				}
				if ( segment is null )
				{
					segment = Add( SegmentSize, dedicated: false );
					segment.TryTake( length, out offset );
				}
				// A reused range still holds its last block's bytes.
				if ( offset < segment.Zeroed )
					new Span<byte>( segment.Pointer + offset, size ).Clear();
				segment.Zeroed = Math.Max( segment.Zeroed, offset + length );
			}

			segment.Live += length;
			_bytes += size;
			return new Block( this, segment, offset, size, length, ++_nextId );
		}
	}

	Segment Add( long capacity, bool dedicated )
	{
		var segment = new Segment( Path.Combine( _directory, $"blam-{Environment.ProcessId}-{Guid.NewGuid():N}.tmp" ), capacity, dedicated );
		_segments.Add( segment );
		_fileBytes += capacity;
		var total = Interlocked.Add( ref _processFileBytes, capacity );
		for ( var peak = Interlocked.Read( ref _processPeakFileBytes ); total > peak; peak = Interlocked.Read( ref _processPeakFileBytes ) )
		{
			if ( Interlocked.CompareExchange( ref _processPeakFileBytes, total, peak ) == peak )
				break;
		}
		return segment;
	}

	readonly record struct Dead( Segment Segment, long Offset, long Length, int Size, long Freed );

	// Called once the GC finds a block unreferenced.
	void Release( Block block )
	{
		lock ( _segments )
		{
			if ( _disposed || block.Segment.IsDisposed )
				return;
			_bytes -= block.Length;
			_dead[block.Id] = new Dead( block.Segment, block.Offset, block.Reserved, block.Length, Stopwatch.GetTimestamp() );
			if ( _dead.Count == 1 )
				ScheduleReclaim( ReuseDelay );
		}
	}

	// A collected block's bytes again, as a new block over the same range, if the range hasn't been freed for reuse yet.
	internal Block TryRestore( long id )
	{
		lock ( _segments )
		{
			if ( _disposed || !_dead.Remove( id, out var dead ) )
				return null;
			_bytes += dead.Size;
			return new Block( this, dead.Segment, dead.Offset, dead.Size, dead.Length, id );
		}
	}

	void ScheduleReclaim( TimeSpan due )
	{
		_reclaimTimer ??= new Timer( static state => ((ScratchMemory)state).Reclaim(), this, Timeout.Infinite, Timeout.Infinite );
		_reclaimTimer.Change( due + TimeSpan.FromMilliseconds( 100 ), Timeout.InfiniteTimeSpan );
	}

	// Frees the ranges of blocks collected at least ReuseDelay ago, and deletes the files left with no blocks.
	public void Reclaim()
	{
		lock ( _segments )
		{
			if ( !_disposed )
				ReclaimLocked();
		}
	}

	void ReclaimLocked()
	{
		if ( _dead.Count == 0 )
			return;

		var now = Stopwatch.GetTimestamp();
		var delay = (long)(ReuseDelay.TotalSeconds * Stopwatch.Frequency);
		long wait = long.MaxValue;
		var freed = false;
		foreach ( var (id, dead) in _dead )
		{
			if ( now - dead.Freed < delay )
			{
				wait = Math.Min( wait, delay - (now - dead.Freed) );
				continue;
			}
			_dead.Remove( id );
			dead.Segment.Live -= dead.Length;
			dead.Segment.Free( dead.Offset, dead.Length );
			freed = true;
		}

		if ( freed )
		{
			for ( var i = _segments.Count - 1; i >= 0; i-- )
			{
				var segment = _segments[i];
				if ( segment.Live > 0 )
					continue;
				_segments.RemoveAt( i );
				_fileBytes -= segment.Capacity;
				Interlocked.Add( ref _processFileBytes, -segment.Capacity );
				segment.Dispose();
			}
		}

		if ( _dead.Count > 0 )
			ScheduleReclaim( TimeSpan.FromSeconds( (double)wait / Stopwatch.Frequency ) );
	}

	public void Dispose()
	{
		lock ( _segments )
		{
			if ( _disposed )
				return;
			_disposed = true;
			_reclaimTimer?.Dispose();
			foreach ( var segment in _segments )
			{
				Interlocked.Add( ref _processFileBytes, -segment.Capacity );
				segment.Dispose();
			}
			_segments.Clear();
			_dead.Clear();
		}
	}

	// Deletes scratch files in a folder (the temp folder by default) left by processes that are gone, and returns the bytes freed; a live process's files are open without delete sharing, so they stay even if its id is misread.
	public static long DeleteOrphans( string directory = null )
	{
		directory ??= Path.GetTempPath();
		IEnumerable<string> files;
		try
		{
			files = System.IO.Directory.EnumerateFiles( directory, "blam-*.tmp" );
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException )
		{
			return 0;
		}

		long freed = 0;
		var alive = new Dictionary<int, DateTime?>();
		foreach ( var path in files )
		{
			// blam-<pid>-<guid>.tmp
			var parts = Path.GetFileNameWithoutExtension( path ).Split( '-' );
			if ( parts.Length != 3 || !int.TryParse( parts[1], out var pid ) || parts[2].Length != 32 || pid == Environment.ProcessId )
				continue;

			try
			{
				if ( !alive.TryGetValue( pid, out var started ) )
					alive[pid] = started = StartTime( pid );
				// A process started after the file was made has only reused the id.
				if ( started is { } start && start <= File.GetCreationTimeUtc( path ).AddSeconds( 5 ) )
					continue;

				var length = new FileInfo( path ).Length;
				File.Delete( path );
				freed += length;
			}
			catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException )
			{
			}
		}
		return freed;
	}

	// When a running process started, null if none has the id, or DateTime.MinValue when it can't be told (so its files stay).
	static DateTime? StartTime( int pid )
	{
		try
		{
			using var process = Process.GetProcessById( pid );
			return process.StartTime.ToUniversalTime();
		}
		catch ( Exception e ) when ( e is ArgumentException or InvalidOperationException )
		{
			return null;
		}
		catch ( Exception )
		{
			return DateTime.MinValue;
		}
	}

	internal sealed class Segment : IDisposable
	{
		readonly FileStream _file;
		readonly MemoryMappedFile _map;
		readonly MemoryMappedViewAccessor _view;
		readonly List<(long Offset, long Length)> _holes = new();
		volatile bool _disposed;

		public readonly byte* Pointer;
		public readonly long Capacity;
		public readonly bool Dedicated;
		public long Used;
		public long Live;
		public long Zeroed;

		public Segment( string path, long capacity, bool dedicated )
		{
			Capacity = capacity;
			Dedicated = dedicated;
			// Unix only unlinks a DeleteOnClose file on Dispose, so a crash would leave it behind; unlinked now, it lives only as long as its handle and mapping.
			var unlink = !OperatingSystem.IsWindows();
			// Reserved up front so a full temp folder (a RAM-backed tmpfs on Linux) fails here with an IOException, not later with SIGBUS when a sparse page is first touched.
			_file = new FileStream( path, new FileStreamOptions
			{
				Mode = FileMode.CreateNew,
				Access = FileAccess.ReadWrite,
				Share = FileShare.None,
				BufferSize = 0,
				Options = unlink ? FileOptions.None : FileOptions.DeleteOnClose,
				PreallocationSize = capacity,
			} );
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

		public bool IsDisposed => _disposed;

		// The first free range that fits, among freed ranges and then the unused end.
		public bool TryTake( long length, out long offset )
		{
			for ( var i = 0; i < _holes.Count; i++ )
			{
				var hole = _holes[i];
				if ( hole.Length < length )
					continue;
				offset = hole.Offset;
				if ( hole.Length == length )
					_holes.RemoveAt( i );
				else
					_holes[i] = (hole.Offset + length, hole.Length - length);
				return true;
			}

			offset = Used;
			if ( Capacity - Used < length )
				return false;
			Used += length;
			return true;
		}

		// Returns a range, merged with free neighbours; one reaching the unused end shrinks it.
		public void Free( long offset, long length )
		{
			var i = 0;
			while ( i < _holes.Count && _holes[i].Offset < offset )
				i++;
			if ( i < _holes.Count && offset + length == _holes[i].Offset )
			{
				length += _holes[i].Length;
				_holes.RemoveAt( i );
			}
			if ( i > 0 && _holes[i - 1].Offset + _holes[i - 1].Length == offset )
			{
				offset = _holes[i - 1].Offset;
				length += _holes[i - 1].Length;
				_holes.RemoveAt( --i );
			}

			if ( offset + length == Used )
				Used = offset;
			else
				_holes.Insert( i, (offset, length) );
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

	// One block of a scratch file; its spans throw once the scratch memory is disposed, and its range goes back once the GC finds it unreferenced.
	public sealed class Block : MemoryManager<byte>
	{
		readonly Segment _segment;
		readonly long _offset;
		readonly int _length;

		internal ScratchMemory Owner { get; }
		internal long Id { get; }
		internal Segment Segment => _segment;
		internal long Offset => _offset;
		internal int Length => _length;
		internal long Reserved { get; }

		internal Block( ScratchMemory owner, Segment segment, long offset, int length, long reserved, long id )
		{
			Owner = owner;
			_segment = segment;
			_offset = offset;
			_length = length;
			Reserved = reserved;
			Id = id;
		}

		// CA2015's span outliving its block is why a collected range waits ReuseDelay before reuse.
#pragma warning disable CA2015
		~Block() => Owner.Release( this );
#pragma warning restore CA2015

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
