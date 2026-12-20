using System.Buffers;
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using Blam.Gen3;
using Blam.IO;
using Xunit;

namespace Blam.Tests.Tier1;

// Halo 3 pages inflate once into memory-mapped temp files, off the managed heap, and the files go when the scratch memory is disposed.
public sealed class PageCacheTests : IDisposable
{
	readonly string _directory = Directory.CreateTempSubdirectory( "blam-pages-test-" ).FullName;

	public void Dispose() => Directory.Delete( _directory, true );

	static byte[] Pattern( int size, int seed )
	{
		var data = new byte[size];
		var random = new Random( seed );
		for ( var i = 0; i < size; i++ )
			data[i] = (byte)(i % 251 < 200 ? i * seed >> 3 : random.Next());
		return data;
	}

	[Fact]
	public void PagesInflateOnceOffTheHeapFromManyThreads()
	{
		// Sizes around file alignment, plus one bigger than a shared segment.
		int[] sizes = [1, 4095, 4096, 4097, 100_000, 3 << 20, (int)ScratchMemory.SegmentSize + 12345, 70_000];
		var pages = sizes.Select( ( s, i ) => Pattern( s, i + 3 ) ).ToArray();

		var path = Path.Combine( _directory, "pages.bin" );
		var places = new List<(long Offset, int Compressed)>();
		using ( var file = File.Create( path ) )
		{
			file.Write( new byte[17] );
			foreach ( var page in pages )
			{
				var start = file.Position;
				using ( var deflate = new DeflateStream( file, CompressionLevel.Fastest, leaveOpen: true ) )
					deflate.Write( page );
				places.Add( (start, (int)(file.Position - start)) );
			}
		}

		using var mapped = new MappedFile( path );
		using var store = new ResourceStore();
		var seen = new MemoryManager<byte>[pages.Length];
		Parallel.For( 0, pages.Length * 8, new ParallelOptions { MaxDegreeOfParallelism = 8 }, n =>
		{
			var i = n % pages.Length;
			var memory = store.Page( mapped, places[i].Offset, places[i].Compressed, pages[i].Length );
			Assert.True( memory.Span.SequenceEqual( pages[i] ), $"page {i} differs" );
			Assert.False( MemoryMarshal.TryGetArray( memory, out _ ), $"page {i} is on the managed heap" );
			Assert.True( MemoryMarshal.TryGetMemoryManager( memory, out ScratchMemory.Block block ) );
			var first = Interlocked.CompareExchange( ref seen[i], block, null );
			Assert.True( first is null || ReferenceEquals( first, block ), $"page {i} inflated twice" );
		} );
	}

	[Fact]
	public void TruncatedPageThrowsAndIsRetried()
	{
		var page = Pattern( 50_000, 7 );
		var path = Path.Combine( _directory, "short.bin" );
		using ( var file = File.Create( path ) )
		using ( var deflate = new DeflateStream( file, CompressionLevel.Fastest ) )
			deflate.Write( page );

		using var mapped = new MappedFile( path );
		using var store = new ResourceStore();
		Assert.Throws<InvalidDataException>( () => store.Page( mapped, 0, (int)mapped.Length, page.Length + 1 ) );
		Assert.Throws<InvalidDataException>( () => store.Page( mapped, 0, (int)mapped.Length, page.Length + 1 ) );
	}

	[Fact]
	public void PagesAreKeyedWithoutCaseAndRefusedAfterDispose()
	{
		var page = Pattern( 20_000, 11 );
		var path = Path.Combine( _directory, "L200.bin" );
		using ( var file = File.Create( path ) )
		using ( var deflate = new DeflateStream( file, CompressionLevel.Fastest ) )
			deflate.Write( page );

		using var upper = new MappedFile( path );
		using var lower = new MappedFile( Path.Combine( _directory, "l200.bin" ) );
		var store = new ResourceStore();
		var a = store.Page( upper, 0, (int)upper.Length, page.Length );
		var b = store.Page( lower, 0, (int)lower.Length, page.Length );
		Assert.True( MemoryMarshal.TryGetMemoryManager( a, out ScratchMemory.Block first ) );
		Assert.True( MemoryMarshal.TryGetMemoryManager( b, out ScratchMemory.Block second ) );
		Assert.Same( first, second );

		store.Dispose();
		Assert.Throws<ObjectDisposedException>( () => store.Page( upper, 0, (int)upper.Length, page.Length ) );
		store.ClearPages();
		Assert.Throws<ObjectDisposedException>( () => store.Page( upper, 0, (int)upper.Length, page.Length ) );
	}

	[Fact]
	public void ScratchFilesGoWhenDisposed()
	{
		var scratch = new ScratchMemory( _directory );
		var small = scratch.Allocate( 1000 );
		var other = scratch.Allocate( 5000 );
		var big = scratch.Allocate( (int)ScratchMemory.SegmentSize + 1 );
		small.Memory.Span.Fill( 1 );
		other.Memory.Span.Fill( 2 );
		big.Memory.Span[^1] = 3;

		Assert.All( small.Memory.Span.ToArray(), b => Assert.Equal( 1, b ) );
		Assert.All( other.Memory.Span.ToArray(), b => Assert.Equal( 2, b ) );
		Assert.Equal( 0, big.Memory.Span[0] );
		Assert.Equal( 3, big.Memory.Span[^1] );
		// Off Windows the files are unlinked as soon as they're open, so a crash leaves none behind.
		Assert.Equal( OperatingSystem.IsWindows() ? 2 : 0, Directory.GetFiles( _directory ).Length );
		Assert.Equal( 2 * ScratchMemory.SegmentSize + 4096, scratch.FileBytes );

		scratch.Dispose();
		Assert.Empty( Directory.GetFiles( _directory ) );
		Assert.Throws<ObjectDisposedException>( () => small.Memory.Span.Length );
		Assert.Throws<ObjectDisposedException>( () => scratch.Allocate( 1 ) );
	}

	// Deflated pages in one file, and where each sits.
	(string Path, List<(long Offset, int Compressed)> Places) Deflated( string name, byte[][] pages )
	{
		var path = Path.Combine( _directory, name );
		var places = new List<(long Offset, int Compressed)>();
		using var file = File.Create( path );
		foreach ( var page in pages )
		{
			var start = file.Position;
			using ( var deflate = new DeflateStream( file, CompressionLevel.Fastest, leaveOpen: true ) )
				deflate.Write( page );
			places.Add( (start, (int)(file.Position - start)) );
		}
		return (path, places);
	}

	// Reads a page and checks it, keeping only a weak reference to its memory.
	[MethodImpl( MethodImplOptions.NoInlining )]
	static WeakReference ReadWeak( ResourceStore store, MappedFile file, (long Offset, int Compressed) place, byte[] expected )
	{
		var memory = store.Page( file, place.Offset, place.Compressed, expected.Length );
		Assert.True( memory.Span.SequenceEqual( expected ) );
		Assert.True( MemoryMarshal.TryGetMemoryManager( memory, out ScratchMemory.Block block ) );
		return new WeakReference( block );
	}

	static void Collect()
	{
		for ( var i = 0; i < 3; i++ )
		{
			GC.Collect();
			GC.WaitForPendingFinalizers();
		}
	}

	[Fact]
	public void LeastRecentlyReadPagesLeaveThePastBudgetCacheAndInflateAgain()
	{
		var pages = Enumerable.Range( 0, 4 ).Select( i => Pattern( 100_000, 20 + i ) ).ToArray();
		var (path, places) = Deflated( "lru.bin", pages );
		using var file = new MappedFile( path );
		var cache = new PageCache( 350_000 );
		using var store = new ResourceStore( cache, TimeSpan.Zero );

		var a = ReadWeak( store, file, places[0], pages[0] );
		var b = ReadWeak( store, file, places[1], pages[1] );
		var c = ReadWeak( store, file, places[2], pages[2] );
		Thread.Sleep( 1 );
		ReadWeak( store, file, places[0], pages[0] );
		Assert.Equal( 0L, cache.Evictions );

		// The fourth page passes the budget, and b is the least recently read.
		var d = ReadWeak( store, file, places[3], pages[3] );
		Assert.Equal( 1L, cache.Evictions );
		Assert.Equal( 300_000L, cache.Bytes );
		Collect();
		Assert.False( b.IsAlive, "the evicted page is still held" );
		Assert.True( a.IsAlive && c.IsAlive && d.IsAlive, "a page under the budget was dropped" );

		// Its range freed, it inflates again, now evicting c.
		Thread.Sleep( 500 );
		var again = ReadWeak( store, file, places[1], pages[1] );
		Assert.Equal( 2L, cache.Evictions );
		Assert.True( cache.Bytes <= cache.Budget );
		Collect();
		Assert.True( again.IsAlive );
		Assert.False( c.IsAlive );
	}

	[Fact]
	public void DroppedPageStillReferencedComesBackWithoutInflating()
	{
		var pages = Enumerable.Range( 0, 2 ).Select( i => Pattern( 200_000, 40 + i ) ).ToArray();
		var (path, places) = Deflated( "revive.bin", pages );
		using var file = new MappedFile( path );
		var cache = new PageCache( 250_000 );
		using var store = new ResourceStore( cache );

		var held = store.Page( file, places[0].Offset, places[0].Compressed, pages[0].Length );
		store.Page( file, places[1].Offset, places[1].Compressed, pages[1].Length );
		Assert.Equal( 1L, cache.Evictions );
		Collect();

		var back = store.Page( file, places[0].Offset, places[0].Compressed, pages[0].Length );
		Assert.True( MemoryMarshal.TryGetMemoryManager( held, out ScratchMemory.Block first ) );
		Assert.True( MemoryMarshal.TryGetMemoryManager( back, out ScratchMemory.Block second ) );
		Assert.Same( first, second );
		Assert.True( back.Span.SequenceEqual( pages[0] ) );
	}

	[Fact]
	public void StoresShareOneBudgetAndClosingOneReturnsItsShare()
	{
		var pages = Enumerable.Range( 0, 6 ).Select( i => Pattern( 64_000, 60 + i ) ).ToArray();
		var (path, places) = Deflated( "shared.bin", pages );
		using var file = new MappedFile( path );
		var cache = new PageCache( 1_000_000 );
		var first = new ResourceStore( cache );
		using var second = new ResourceStore( cache );

		for ( var i = 0; i < 3; i++ )
			first.Page( file, places[i].Offset, places[i].Compressed, pages[i].Length );
		for ( var i = 3; i < 6; i++ )
			second.Page( file, places[i].Offset, places[i].Compressed, pages[i].Length );
		Assert.Equal( 6L * 64_000, cache.Bytes );

		// A smaller budget trims across both stores, oldest first.
		cache.Budget = 200_000;
		Assert.True( cache.Bytes <= 175_000 );
		Assert.True( cache.Evictions >= 4 );

		first.Dispose();
		second.ClearPages();
		Assert.Equal( 0L, cache.Bytes );
	}

	[Fact]
	public void TinyBudgetStillReadsEveryPageCorrectlyFromManyThreads()
	{
		var pages = Enumerable.Range( 0, 12 ).Select( i => Pattern( 30_000 + i * 7_000, 80 + i ) ).ToArray();
		var (path, places) = Deflated( "tiny.bin", pages );
		using var file = new MappedFile( path );
		var cache = new PageCache( 1 );
		using var store = new ResourceStore( cache );

		Parallel.For( 0, pages.Length * 20, new ParallelOptions { MaxDegreeOfParallelism = 8 }, n =>
		{
			var i = n * 7 % pages.Length;
			var memory = store.Page( file, places[i].Offset, places[i].Compressed, pages[i].Length );
			Assert.True( memory.Span.SequenceEqual( pages[i] ), $"page {i} differs" );
			if ( n % 16 == 0 )
				GC.Collect();
		} );
		Assert.True( cache.Bytes <= pages.Max( p => p.Length ) * 8 );
		Assert.True( cache.Evictions > 0 );
	}

	// Reads a page and returns where its bytes are, keeping no reference to it.
	[MethodImpl( MethodImplOptions.NoInlining )]
	static unsafe (nint Address, WeakReference Block) ReadAddress( ResourceStore store, MappedFile file, (long Offset, int Compressed) place, byte[] expected )
	{
		var memory = store.Page( file, place.Offset, place.Compressed, expected.Length );
		Assert.True( memory.Span.SequenceEqual( expected ) );
		Assert.True( MemoryMarshal.TryGetMemoryManager( memory, out ScratchMemory.Block block ) );
		using var pin = memory.Pin();
		return ((nint)pin.Pointer, new WeakReference( block ));
	}

	[Fact]
	public void CollectedPageWithItsRangeIntactComesBackWithoutInflating()
	{
		var pages = Enumerable.Range( 0, 2 ).Select( i => Pattern( 200_000, 50 + i ) ).ToArray();
		var (path, places) = Deflated( "restore.bin", pages );
		using var file = new MappedFile( path );
		var cache = new PageCache( 250_000 );
		using var store = new ResourceStore( cache );

		var first = ReadAddress( store, file, places[0], pages[0] );
		ReadAddress( store, file, places[1], pages[1] );
		Collect();
		Assert.False( first.Block.IsAlive );
		var dropped = store.Bytes;

		// Within the reuse delay the range is still the page's, so it comes back in place without new scratch memory.
		var again = ReadAddress( store, file, places[0], pages[0] );
		Assert.Equal( first.Address, again.Address );
		Assert.Equal( dropped + pages[0].Length, store.Bytes );
		Assert.Equal( 16L << 20, store.FileBytes );
	}

	[MethodImpl( MethodImplOptions.NoInlining )]
	static void AllocateAndDrop( ScratchMemory scratch, int count, int size )
	{
		for ( var i = 0; i < count; i++ )
			scratch.Allocate( size ).Memory.Span.Fill( 0xAB );
	}

	[Fact]
	public void CollectedBlocksAreReusedZeroedAndEmptyFilesDeleted()
	{
		var scratch = new ScratchMemory( _directory ) { ReuseDelay = TimeSpan.Zero };
		AllocateAndDrop( scratch, 12, 1 << 20 );
		AllocateAndDrop( scratch, 1, (int)ScratchMemory.SegmentSize + 1 );
		Assert.Equal( 2 * ScratchMemory.SegmentSize + 4096, scratch.FileBytes );

		Collect();
		Assert.Equal( 0L, scratch.Bytes );
		scratch.Reclaim();
		Assert.Equal( 0L, scratch.FileBytes );
		Assert.Empty( Directory.GetFiles( _directory, "blam-*.tmp" ) );

		// Held blocks keep their file; collected ones between them are handed out again, zeroed.
		var held = Enumerable.Range( 0, 4 ).Select( _ => scratch.Allocate( 1 << 20 ) ).ToList();
		AllocateAndDrop( scratch, 4, 1 << 20 );
		held.AddRange( Enumerable.Range( 0, 4 ).Select( _ => scratch.Allocate( 1 << 20 ) ) );
		Collect();
		scratch.Reclaim();
		var reused = Enumerable.Range( 0, 4 ).Select( _ => scratch.Allocate( 1 << 20 ) ).ToList();
		Assert.Equal( ScratchMemory.SegmentSize, scratch.FileBytes );
		Assert.All( reused, b => Assert.True( b.Memory.Span.IndexOfAnyExcept( (byte)0 ) < 0, "a reused block isn't zeroed" ) );
		GC.KeepAlive( held );
		scratch.Dispose();
	}

	[Fact]
	public void CollectedBlocksWaitTheReuseDelay()
	{
		using var scratch = new ScratchMemory( _directory ) { ReuseDelay = TimeSpan.FromHours( 1 ) };
		AllocateAndDrop( scratch, 4, 1 << 20 );
		Collect();
		scratch.Reclaim();
		Assert.Equal( ScratchMemory.SegmentSize, scratch.FileBytes );
		scratch.Allocate( 1 << 20 );
		Assert.Equal( ScratchMemory.SegmentSize, scratch.FileBytes );
		Assert.Equal( 1L << 20, scratch.Bytes );
	}

	[Fact]
	public void OrphanedScratchFilesOfGoneProcessesAreDeleted()
	{
		// An id no running process has.
		var gone = 0x7FFFFF00;
		while ( Process.GetProcesses().Any( p => p.Id == gone ) )
			gone--;

		string Name( int pid ) => Path.Combine( _directory, $"blam-{pid}-{Guid.NewGuid():N}.tmp" );
		var orphan = Name( gone );
		var mine = Name( Environment.ProcessId );
		var held = Name( gone );
		var other = Path.Combine( _directory, "blam-tests-1234.tmp" );
		foreach ( var path in new[] { orphan, mine, held, other } )
			File.WriteAllBytes( path, new byte[5000] );

		// Open as a live process holds its scratch files, which a misread id mustn't get past.
		using ( new FileStream( held, FileMode.Open, FileAccess.ReadWrite, FileShare.None ) )
		{
			Assert.Equal( 5000L, ScratchMemory.DeleteOrphans( _directory ) );
			Assert.False( File.Exists( orphan ) );
			Assert.True( File.Exists( mine ) && File.Exists( held ) && File.Exists( other ) );
		}
		Assert.Equal( 5000L, ScratchMemory.DeleteOrphans( _directory ) );
		Assert.False( File.Exists( held ) );

		// Live scratch files of this process stay too.
		using var scratch = new ScratchMemory( _directory );
		scratch.Allocate( 10 );
		File.Delete( mine );
		Assert.Equal( 0L, ScratchMemory.DeleteOrphans( _directory ) );
		Assert.Single( Directory.GetFiles( _directory, $"blam-{Environment.ProcessId}-*.tmp" ) );
	}
}
