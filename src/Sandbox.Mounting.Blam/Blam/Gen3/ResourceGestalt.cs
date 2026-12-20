using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using Blam.IO;

namespace Blam.Gen3;

// Where a resource's pointers in its control data point: into the control data itself, or its primary or secondary page data.
public enum ResourcePointerKind
{
	Control = 2,
	Primary = 4,
	Secondary = 6,
}

public readonly record struct ResourceFixup( int Field, ResourcePointerKind Kind, int Offset );

public sealed record ResourceEntry( int Index, ushort Salt, uint OwnerId, string Type, int ControlOffset, int ControlSize, int SegmentIndex, int RootOffset, ResourceFixup[] Fixups )
{
	public uint Handle => (uint)Salt << 16 | (uint)Index;
}

// One resource's bytes: its control data (definition struct, pointers zeroed) and its slices of page data.
public sealed class ResourceData
{
	readonly Dictionary<int, ResourceFixup> _fixups;

	public ResourceEntry Entry { get; }
	public byte[] Control { get; }
	public ReadOnlyMemory<byte> Primary { get; }
	public ReadOnlyMemory<byte> Secondary { get; }
	public bool HasPrimary { get; }
	public bool HasSecondary { get; }
	public int Root => Entry.RootOffset;

	internal ResourceData( ResourceEntry entry, byte[] control, ReadOnlyMemory<byte>? primary, ReadOnlyMemory<byte>? secondary )
	{
		Entry = entry;
		Control = control;
		HasPrimary = primary.HasValue;
		HasSecondary = secondary.HasValue;
		Primary = primary ?? ReadOnlyMemory<byte>.Empty;
		Secondary = secondary ?? ReadOnlyMemory<byte>.Empty;
		_fixups = entry.Fixups.GroupBy( f => f.Field ).ToDictionary( g => g.Key, g => g.First() );
	}

	// Where the pointer field at a control data offset points, if anywhere.
	public ResourceFixup? Pointer( int field ) => _fixups.TryGetValue( field, out var fixup ) ? fixup : null;

	// The bytes a pointer field points at (to the end of their data).
	public ReadOnlyMemory<byte> Target( int field )
	{
		if ( Pointer( field ) is not { } fixup )
			return ReadOnlyMemory<byte>.Empty;

		var data = fixup.Kind switch
		{
			ResourcePointerKind.Control => Control,
			ResourcePointerKind.Primary => Primary,
			ResourcePointerKind.Secondary => Secondary,
			_ => ReadOnlyMemory<byte>.Empty,
		};
		return fixup.Offset <= data.Length ? data[fixup.Offset..] : ReadOnlyMemory<byte>.Empty;
	}

	public int I32( int offset ) => BitConverter.ToInt32( Control, offset );
	public uint U32( int offset ) => BitConverter.ToUInt32( Control, offset );
	public short I16( int offset ) => BitConverter.ToInt16( Control, offset );
	public ushort U16( int offset ) => BitConverter.ToUInt16( Control, offset );
	public float F32( int offset ) => BitConverter.ToSingle( Control, offset );
	public byte U8( int offset ) => Control[offset];

	// A tag block in control data (i32 count, pointer, u32): the control offsets of its elements.
	public int[] Block( int field, int elementSize )
	{
		var count = I32( field );
		if ( count <= 0 || Pointer( field + 4 ) is not { Kind: ResourcePointerKind.Control } fixup )
			return Array.Empty<int>();

		var offsets = new int[count];
		for ( var i = 0; i < count; i++ )
			offsets[i] = fixup.Offset + i * elementSize;
		return offsets;
	}

	// A data reference in control data (i32 size, 0, 0, pointer, 0): the bytes it points at.
	public ReadOnlyMemory<byte> DataReference( int field )
	{
		var size = I32( field );
		if ( size <= 0 )
			return ReadOnlyMemory<byte>.Empty;
		var target = Target( field + 12 );
		return target.Length >= size ? target[..size] : target;
	}
}

// The resource tables of a map: the zone tag (resource types, entries, control data) and the play tag (pages and where each resource's data sits in them).
public sealed class ResourceGestalt
{
	readonly record struct Page( short SharedFile, int Offset, int CompressedSize, int Size );
	readonly record struct Segment( short PrimaryPage, short SecondaryPage, int PrimaryOffset, int SecondaryOffset );

	readonly CacheFile _cache;
	readonly string[] _types;
	readonly ResourceEntry[] _entries;
	readonly Page[] _pages;
	readonly Segment[] _segments;
	readonly string[] _sharedFiles;
	readonly byte[] _control;
	volatile Dictionary<int, int[]> _sliceStarts;

	public IReadOnlyList<ResourceEntry> Entries => _entries;

	// Halo 3 marks an unused entry with salt 0xFFFF; Reach also leaves entries with no type (index -1) and salt 0.
	public static bool IsEmpty( ResourceEntry entry ) => entry.Salt == 0xFFFF || entry.Type is null;

	internal ResourceGestalt( CacheFile cache )
	{
		_cache = cache;
		var zone = cache.GetGlobal( "zone" ) ?? throw new InvalidDataException( $"'{cache.Name}' has no zone tag" );
		var play = cache.GetGlobal( "play" ) ?? throw new InvalidDataException( $"'{cache.Name}' has no play tag" );
		var z = zone.Data;
		var p = play.Data;

		_types = z.Block( 0x04, 0x1C ).Select( t => t.StringId( 0x18 ) ).ToArray();
		_control = z.Data( 0x148 ).ToArray();

		_sharedFiles = p.Block( 0x0C, 0x108 ).Select( f => Path.GetFileName( f.Cache.File.CString( f.Offset, 256 ).Replace( '\\', '/' ) ) ).ToArray();
		_pages = p.Block( 0x18, 0x58 ).Select( e => new Page( e.I16( 0x04 ), e.I32( 0x08 ), e.I32( 0x0C ), e.I32( 0x10 ) ) ).ToArray();
		_segments = p.Block( 0x3C, 0x10 ).Select( e => new Segment( e.I16( 0 ), e.I16( 2 ), e.I32( 4 ), e.I32( 8 ) ) ).ToArray();

		var resources = z.Block( 0x64, 0x40 );
		_entries = new ResourceEntry[resources.Count];
		for ( var i = 0; i < resources.Count; i++ )
		{
			var r = resources[i];
			var salt = r.U16( 0x10 );
			var typeIndex = r.U8( 0x12 );
			var fixups = r.Block( 0x28, 8 ).Select( f => new ResourceFixup( f.I32( 0 ), (ResourcePointerKind)(f.U32( 4 ) >> 28), (int)(f.U32( 4 ) & 0x0FFFFFFF) ) ).ToArray();
			_entries[i] = new ResourceEntry( i, salt, r.U32( 0x0C ), typeIndex < _types.Length ? _types[typeIndex] : null,
				r.I32( 0x14 ), r.I32( 0x18 ), r.I16( 0x22 ), (int)(r.U32( 0x24 ) & 0x0FFFFFFF), fixups );
		}
	}

	// A live resource by its handle (salt << 16 | index), or null; 0 is a zeroed field, since no live entry has salt 0.
	public ResourceEntry Get( uint handle )
	{
		var index = (int)(handle & 0xFFFF);
		if ( handle is 0 or 0xFFFFFFFF || index >= _entries.Length )
			return null;
		var entry = _entries[index];
		if ( IsEmpty( entry ) || handle > 0xFFFF && entry.Salt != handle >> 16 )
			return null;
		return entry;
	}

	public byte[] ControlData( ResourceEntry entry ) =>
		entry.ControlSize > 0 && entry.ControlOffset >= 0 && entry.ControlOffset + entry.ControlSize <= _control.Length
			? _control.AsSpan( entry.ControlOffset, entry.ControlSize ).ToArray()
			: Array.Empty<byte>();

	// A resource's data, or null if it's dead. Page slices run to the next resource's data in the page unless exact sizes are given.
	public ResourceData Read( uint handle, int primarySize = -1, int secondarySize = -1 )
	{
		if ( Get( handle ) is not { } entry )
			return null;

		var control = ControlData( entry );
		if ( entry.SegmentIndex < 0 || entry.SegmentIndex >= _segments.Length )
			return new ResourceData( entry, control, null, null );

		var segment = _segments[entry.SegmentIndex];
		return new ResourceData( entry, control, Slice( segment.PrimaryPage, segment.PrimaryOffset, primarySize ), Slice( segment.SecondaryPage, segment.SecondaryOffset, secondarySize ) );
	}

	// A resource's control data alone, without reading its pages, or null if it's dead.
	public ResourceData ReadControl( uint handle ) => Get( handle ) is { } entry ? new ResourceData( entry, ControlData( entry ), null, null ) : null;

	// One of a live resource's two page slices alone (a bitmap's smaller levels without its full size one), or null.
	public ReadOnlyMemory<byte>? ReadSlice( uint handle, bool secondary, int size )
	{
		if ( Get( handle ) is not { } entry || entry.SegmentIndex < 0 || entry.SegmentIndex >= _segments.Length )
			return null;
		var segment = _segments[entry.SegmentIndex];
		return secondary ? Slice( segment.SecondaryPage, segment.SecondaryOffset, size ) : Slice( segment.PrimaryPage, segment.PrimaryOffset, size );
	}

	ReadOnlyMemory<byte>? Slice( int page, int offset, int size )
	{
		if ( page < 0 || page >= _pages.Length )
			return null;

		if ( ReadPage( page ) is not { } data || offset < 0 || offset > data.Length )
			return null;

		var end = size >= 0 ? Math.Min( data.Length, offset + size ) : SliceEnd( page, offset, data.Length );
		return data[offset..end];
	}

	int SliceEnd( int page, int offset, int pageSize )
	{
		var sliceStarts = _sliceStarts;
		if ( sliceStarts is null )
		{
			lock ( _entries )
			{
				sliceStarts = _sliceStarts;
				if ( sliceStarts is null )
				{
					var starts = new Dictionary<int, SortedSet<int>>();
					foreach ( var entry in _entries )
					{
						if ( IsEmpty( entry ) || entry.SegmentIndex < 0 || entry.SegmentIndex >= _segments.Length )
							continue;
						var s = _segments[entry.SegmentIndex];
						if ( s.PrimaryPage >= 0 ) (starts.TryGetValue( s.PrimaryPage, out var a ) ? a : starts[s.PrimaryPage] = new()).Add( s.PrimaryOffset );
						if ( s.SecondaryPage >= 0 ) (starts.TryGetValue( s.SecondaryPage, out var b ) ? b : starts[s.SecondaryPage] = new()).Add( s.SecondaryOffset );
					}
					_sliceStarts = sliceStarts = starts.ToDictionary( kv => kv.Key, kv => kv.Value.ToArray() );
				}
			}
		}

		if ( !sliceStarts.TryGetValue( page, out var list ) )
			return pageSize;
		var index = Array.BinarySearch( list, offset + 1 );
		if ( index < 0 ) index = ~index;
		return index < list.Length ? Math.Min( pageSize, list[index] ) : pageSize;
	}

	// The inflated bytes of a page (raw deflate), from this map or a shared resource file; null if it has none.
	public ReadOnlyMemory<byte>? ReadPage( int index )
	{
		var page = _pages[index];
		if ( page.Offset < 0 || page.CompressedSize <= 0 )
			return null;

		CacheFile holder;
		if ( page.SharedFile < 0 )
			holder = _cache;
		else if ( page.SharedFile < _sharedFiles.Length )
			holder = _cache.Store.Get( Path.Combine( _cache.Directory, _sharedFiles[page.SharedFile] ), _cache.Game );
		else
			return null;

		if ( holder is null )
			return null;

		return _cache.Store.Page( holder, holder.ResourceSectionOffset + page.Offset, page.CompressedSize, page.Size );
	}
}

// A mount's shared.map and campaign.map, opened once for every map's pages in them, and the inflated pages of all its maps.
// Pages inflate into scratch memory the OS can page out instead of the managed heap, and are kept under the PageCache budget, inflating again once dropped.
// Opens and inflates hold the gate's read lock, so closing and clearing wait for them; a page's memory stays the caller's to stop using before then.
public sealed class ResourceStore : IDisposable
{
	readonly ConcurrentDictionary<string, Lazy<CacheFile>> _files = new( StringComparer.OrdinalIgnoreCase );
	readonly ConcurrentDictionary<(string Path, long Offset), PageCache.Entry> _pages = new( PageKeyComparer.Instance );
	readonly ReaderWriterLockSlim _gate = new( LockRecursionPolicy.SupportsRecursion );
	readonly PageCache _cache;
	readonly TimeSpan? _reuseDelay;
	volatile ScratchMemory _scratch;
	volatile bool _closed;

	// How long closing waits for opens and inflates in flight before leaving the files and pages to the process.
	const int CloseTimeoutMs = 10_000;

	public ResourceStore() : this( PageCache.Shared ) { }

	internal ResourceStore( PageCache cache, TimeSpan? reuseDelay = null )
	{
		_cache = cache;
		_reuseDelay = reuseDelay;
		_scratch = NewScratch();
	}

	ScratchMemory NewScratch() => _reuseDelay is { } delay ? new ScratchMemory { ReuseDelay = delay } : new ScratchMemory();

	public bool IsClosed => _closed;

	// Bytes of inflated pages still referenced, and of the temp files holding them.
	public long Bytes => _scratch.Bytes;
	public long FileBytes => _scratch.FileBytes;

	// A shared resource file of the game, or null if it isn't there.
	public CacheFile Get( string path, Gen3Game game )
	{
		_gate.EnterReadLock();
		try
		{
			ObjectDisposedException.ThrowIf( _closed, this );
			if ( !File.Exists( path ) )
				return null;

			// A failed open (the file locked by a Steam verify, say) is forgotten so the next read tries again.
			var key = Path.GetFullPath( path );
			var lazy = _files.GetOrAdd( key, p => new Lazy<CacheFile>( () => CacheFile.Open( p, game, this ) ) );
			try
			{
				return lazy.Value;
			}
			catch
			{
				_files.TryRemove( new KeyValuePair<string, Lazy<CacheFile>>( key, lazy ) );
				throw;
			}
		}
		finally
		{
			_gate.ExitReadLock();
		}
	}

	public ReadOnlyMemory<byte> Page( CacheFile holder, long offset, int compressedSize, int size ) => Page( holder.File, offset, compressedSize, size );

	public ReadOnlyMemory<byte> Page( MappedFile file, long offset, int compressedSize, int size )
	{
		_gate.EnterReadLock();
		try
		{
			ObjectDisposedException.ThrowIf( _closed, this );

			var entry = _pages.GetOrAdd( (file.Path, offset), static ( _, size ) => new PageCache.Entry( size ), size );
			if ( entry.TryGet( out var memory ) )
				return memory;

			// One inflate per page at a time; a failed one leaves nothing held, so the next read tries again.
			lock ( entry )
			{
				if ( entry.TryGet( out memory ) )
					return memory;
				if ( !entry.TryRevive( out memory ) )
				{
					memory = Inflate( _scratch, file, offset, compressedSize, entry.Size );
					entry.Hold( memory );
				}
				_cache.Add( entry );
			}
			_cache.Trim();
			return memory;
		}
		finally
		{
			_gate.ExitReadLock();
		}
	}

	static ReadOnlyMemory<byte> Inflate( ScratchMemory scratch, MappedFile file, long offset, int compressedSize, int size )
	{
		// A full or unwritable temp folder falls back to the managed heap.
		Memory<byte> data;
		try
		{
			data = scratch.Allocate( size ).Memory;
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException )
		{
			data = GC.AllocateUninitializedArray<byte>( size );
		}

		var span = data.Span;
		using var stream = new DeflateStream( file.Stream( offset, compressedSize ), CompressionMode.Decompress );
		var read = 0;
		while ( read < size )
		{
			var n = stream.Read( span[read..] );
			if ( n == 0 )
				throw new InvalidDataException( $"Page at 0x{offset:X} in '{file.Path}' inflates to {read} bytes, not {size}" );
			read += n;
		}
		return data;
	}

	// Drops every page and deletes their temp files once inflates in flight are done; nothing may still be reading the pages.
	public void ClearPages()
	{
		if ( !_gate.TryEnterWriteLock( CloseTimeoutMs ) )
			return;
		try
		{
			if ( _closed )
				return;
			_cache.Remove( _pages.Values );
			_pages.Clear();
			var old = _scratch;
			_scratch = NewScratch();
			old.Dispose();
		}
		finally
		{
			_gate.ExitWriteLock();
		}
	}

	// Closes the shared files and drops every page once opens and inflates in flight are done; nothing may still be reading them.
	public void Dispose()
	{
		_closed = true;
		if ( !_gate.TryEnterWriteLock( CloseTimeoutMs ) )
			return;
		try
		{
			foreach ( var file in _files.Values.Where( f => f.IsValueCreated ) )
				file.Value.Dispose();
			_files.Clear();
			_cache.Remove( _pages.Values );
			_pages.Clear();
			_scratch.Dispose();
		}
		finally
		{
			_gate.ExitWriteLock();
		}
	}

	// Page keys ignore the case of the path, since a map's name and its file on disk can differ in case (ODST's L200.map).
	sealed class PageKeyComparer : IEqualityComparer<(string Path, long Offset)>
	{
		public static readonly PageKeyComparer Instance = new();

		public bool Equals( (string Path, long Offset) a, (string Path, long Offset) b ) =>
			a.Offset == b.Offset && string.Equals( a.Path, b.Path, StringComparison.OrdinalIgnoreCase );

		public int GetHashCode( (string Path, long Offset) key ) =>
			HashCode.Combine( StringComparer.OrdinalIgnoreCase.GetHashCode( key.Path ), key.Offset );
	}
}
