using System.Buffers;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Threading;
using Blam.Halo3;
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
}
