using System.Buffers.Binary;
using System.IO.Compression;
using Xunit;
using Halo1Bitmap = Blam.Halo1.Tags.BitmapData;
using Halo1Format = Blam.Halo1.Tags.BitmapFormat;
using Halo1Type = Blam.Halo1.Tags.BitmapType;
using Halo2Bitmap = Blam.Halo2.Tags.BitmapData;
using Halo2Format = Blam.Halo2.Tags.BitmapFormat;
using Halo2Type = Blam.Halo2.Tags.BitmapType;

namespace Blam.Tests.Tier1;

// Streamed 2D bitmaps read level by level give the same bytes as the whole uploads they replace, and textures.dat ranges inflate only their chunks.
public sealed class TextureStreamingTests
{
	static byte[] Noise( int length, int seed )
	{
		var data = new byte[length];
		new Random( seed ).NextBytes( data );
		return data;
	}

	static Func<long, int, byte[]> Reader( byte[] pixels ) => ( offset, length ) => pixels.AsSpan( (int)offset, length ).ToArray();

	// Each level of a batch against the same level of the whole upload (smallest first).
	static void AssertBatch( TextureUpload whole, TextureUpload streamed, int first, int end )
	{
		using var reader = streamed.Levels.Open( first, end );
		for ( var level = first; level < end; level++ )
		{
			var offset = 0;
			for ( var l = whole.LevelCount - 1; l > level; l-- )
				offset += whole.LevelSize( l );
			var into = new byte[streamed.LevelSize( level )];
			reader.Read( level, into );
			Assert.Equal( whole.Data.AsSpan( offset, into.Length ).ToArray(), into );
		}
	}

	[Theory]
	[InlineData( Halo1Format.Dxt1, 256, 128, 8 )]
	[InlineData( Halo1Format.Dxt5, 64, 64, 6 )]
	[InlineData( Halo1Format.A8R8G8B8, 64, 32, 6 )]
	[InlineData( Halo1Format.R5G6B5, 32, 32, 5 )]
	public void HaloCeLevelsMatchTheWholeUpload( Halo1Format format, int width, int height, int mipmaps )
	{
		var probe = new Halo1Bitmap( 0, width, height, 1, Halo1Type.Texture2D, format, 0, mipmaps, 0, 0 );
		var size = Enumerable.Range( 0, probe.LevelCount ).Sum( probe.GetLevelSize );
		var bitmap = probe with { PixelDataSize = size };
		var pixels = Noise( size, (int)format );

		var whole = Halo1.BitmapUpload.Create( bitmap, pixels );
		var streamed = Halo1.BitmapUpload.Stream( bitmap, Reader( pixels ) );
		Assert.NotNull( streamed );
		Assert.Equal( whole.Format, streamed.Format );
		Assert.Equal( whole.LevelCount, streamed.LevelCount );
		Assert.Equal( whole.Data, streamed.ReadAll() );
		AssertBatch( whole, streamed, 2, whole.LevelCount );
		AssertBatch( whole, streamed, 0, 1 );
	}

	[Theory]
	[InlineData( Halo2Format.Dxt1, 128, 64, 7 )]
	[InlineData( Halo2Format.Dxt5, 64, 64, 6 )]
	[InlineData( Halo2Format.G8B8, 32, 32, 5 )]
	[InlineData( Halo2Format.V8U8, 16, 16, 4 )]
	public void Halo2LevelsMatchTheWholeUpload( Halo2Format format, int width, int height, int mipmaps )
	{
		var bitmap = new Halo2Bitmap( 0, width, height, 1, Halo2Type.Texture2D, format, mipmaps, 0, 0 );
		var pixels = Noise( bitmap.PixelDataSize, (int)format );

		var whole = Halo2.BitmapUpload.Create( bitmap, pixels );
		var streamed = Halo2.BitmapUpload.Stream( bitmap, Reader( pixels ) );
		Assert.NotNull( streamed );
		Assert.Equal( whole.Data, streamed.ReadAll() );
		AssertBatch( whole, streamed, 1, 3 );
	}

	// A tag claiming more levels than its pixel data holds streams only the levels it has.
	[Fact]
	public void HaloCeStreamsOnlyStoredLevels()
	{
		var probe = new Halo1Bitmap( 0, 64, 64, 1, Halo1Type.Texture2D, Halo1Format.Dxt1, 0, 6, 0, 0 );
		var bitmap = probe with { PixelDataSize = probe.GetLevelSize( 0 ) + probe.GetLevelSize( 1 ) };
		var streamed = Halo1.BitmapUpload.Stream( bitmap, Reader( new byte[bitmap.PixelDataSize] ) );
		Assert.Equal( 2, streamed.LevelCount );
	}

	[Fact]
	public void CubeMapsDontStream()
	{
		var bitmap = new Halo1Bitmap( 0, 16, 16, 1, Halo1Type.CubeMap, Halo1Format.Dxt1, 0, 0, 0, 6 * 128 );
		Assert.Null( Halo1.BitmapUpload.Stream( bitmap, Reader( new byte[bitmap.PixelDataSize] ) ) );
	}

	// A textures.dat entry: zlib, raw and a short zlib last chunk, after some bytes of another entry.
	[Fact]
	public void TexturesDatRangesMatchTheWholeEntry()
	{
		const int chunk = Halo2.TextureFile.ChunkSize;
		var content = Noise( chunk * 2 + 12345, 7 );
		var parts = new[] { content.AsSpan( 0, chunk ).ToArray(), content.AsSpan( chunk, chunk ).ToArray(), content.AsSpan( chunk * 2 ).ToArray() };
		var stored = new[] { Deflate( parts[0] ), parts[1], Deflate( parts[2] ) };
		var sizes = new[] { stored[0].Length, -stored[1].Length, stored[2].Length };

		using var file = new MemoryStream();
		file.Write( new byte[37] );
		var header = new byte[4 + sizes.Length * 4];
		BinaryPrimitives.WriteInt32LittleEndian( header, sizes.Length );
		for ( var i = 0; i < sizes.Length; i++ )
			BinaryPrimitives.WriteInt32LittleEndian( header.AsSpan( 4 + i * 4 ), sizes[i] );
		file.Write( header );
		foreach ( var s in stored )
			file.Write( s );

		var path = Path.Combine( Path.GetTempPath(), $"blam-textures-{Guid.NewGuid():N}.dat" );
		File.WriteAllBytes( path, file.ToArray() );
		try
		{
			using var textures = new Halo2.TextureFile( path );
			Assert.Equal( content, textures.Read( 37, content.Length ) );
			foreach ( var (start, length) in new[] { (0L, 100), (chunk - 10L, 20), (chunk + 5L, chunk), (chunk * 2L, 12345), (content.Length - 1L, 1), (1000L, content.Length - 1000) } )
				Assert.Equal( content.AsSpan( (int)start, length ).ToArray(), textures.ReadRange( 37, start, length ) );
			Assert.Throws<InvalidDataException>( () => textures.ReadRange( 37, content.Length - 10, 20 ) );
		}
		finally
		{
			File.Delete( path );
		}
	}

	static byte[] Deflate( byte[] data )
	{
		using var output = new MemoryStream();
		using ( var zlib = new ZLibStream( output, CompressionLevel.Fastest ) )
			zlib.Write( data );
		return output.ToArray();
	}
}
