using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using Blam.Halo3.Tags;

namespace Blam.Halo3;

// Builds what the mount uploads, without any engine types, so BlamInspect can run the same code over every bitmap.
// BC1 through BC5 go as they are, 2D R8G8 bump maps become BC5 (BitmapEncoder), R8G8 arrays and volumes RG8, the other plain formats RGBA8888.
// Signed BC4/BC5 are re-biased to unsigned (endpoints + 128), so a shader reads them as tex * 2 - 1 like the RGBA8888 normals.
public static class BitmapUpload
{
	public static bool IsSupported( BitmapType type, DxgiFormat format ) => BitmapLayout.IsKnown( format ) && type is BitmapType.Texture2D or BitmapType.CubeMap or BitmapType.Array or BitmapType.Texture3D;

	public static ReadOnlySpan<int> StoredCubeFace => TextureUpload.StoredCubeFace;

	public static UploadFormat FormatOf( BitmapPixels pixels ) => FormatOf( pixels.Format, pixels.Image.Type );

	public static UploadFormat FormatOf( DxgiFormat format, BitmapType type )
	{
		if ( format == DxgiFormat.R8G8Snorm )
			return type is BitmapType.Array or BitmapType.Texture3D ? UploadFormat.Ia88 : UploadFormat.Ati2n;

		return format switch
		{
			DxgiFormat.BC1Unorm or DxgiFormat.BC1UnormSrgb => UploadFormat.Dxt1,
			DxgiFormat.BC2Unorm or DxgiFormat.BC2UnormSrgb => UploadFormat.Dxt3,
			DxgiFormat.BC3Unorm or DxgiFormat.BC3UnormSrgb => UploadFormat.Dxt5,
			DxgiFormat.BC4Unorm or DxgiFormat.BC4Snorm => UploadFormat.Ati1n,
			DxgiFormat.BC5Unorm or DxgiFormat.BC5Snorm => UploadFormat.Ati2n,
			DxgiFormat.R16G16B16A16Float or DxgiFormat.R16G16B16A16Unorm or DxgiFormat.R16G16B16A16Snorm => UploadFormat.Rgba16F,
			_ => UploadFormat.Rgba8888,
		};
	}

	// 2D R8G8 bump maps (V8U8) go as BC5, as they're only ever read as tex.rg * 2 - 1 with z rebuilt; water wave slope arrays stay uncompressed (RG8), as MCC samples them (R8G8_SNORM).

	// A 2D image, or one layer of an array, read a batch of levels at a time when s&box wants them (BitmapLevels); null for other types.
	// Throws BitmapUnavailableException when the map doesn't have its pixels, as BitmapPixels.Read does.
	public static TextureUpload Stream( BitmapImage image, int layer = 0 )
	{
		var state = BitmapAvailability.For( image.Tag.Cache ).Check( image, out var interop );
		if ( state is not (BitmapState.Available or BitmapState.MissingHighRes) )
			throw new BitmapUnavailableException( image, state );
		if ( !BitmapLayout.IsKnown( interop.Format ) )
			throw new NotSupportedException( $"{image.Tag.Path} image {image.Index}: DXGI format {(uint)interop.Format}" );
		if ( interop.Type is not (BitmapType.Texture2D or BitmapType.Array) )
			return null;

		// Without its full size level the image is the stored level 1 and down.
		var lost = state == BitmapState.MissingHighRes;
		var width = Math.Max( 1, interop.Width >> (lost ? 1 : 0) );
		var height = Math.Max( 1, interop.Height >> (lost ? 1 : 0) );
		var levels = Math.Min( Math.Max( 1, interop.LevelCount ) - (lost ? 1 : 0), TextureUpload.MaxLevels( width, height ) );
		if ( levels <= 0 || layer >= (interop.Type == BitmapType.Array ? Math.Max( 1, interop.Depth ) : 1) )
			return null;

		var format = FormatOf( interop.Format, interop.Type );
		return TextureUpload.Streamed( format, width, height, levels, new BitmapLevels( image, interop, lost, layer, format ) );
	}

	public static TextureUpload Texture2D( BitmapPixels pixels, int layer = 0 )
	{
		var format = FormatOf( pixels );
		var levels = pixels.LevelCount;
		return new TextureUpload( UploadShape.Texture2D, format, pixels.Width, pixels.Height, 1, levels, SmallestFirst( pixels, format, levels, [layer] ) );
	}

	public static TextureUpload Array( BitmapPixels pixels )
	{
		var format = FormatOf( pixels );
		var levels = pixels.LevelCount;
		var layers = new int[pixels.Layers];
		for ( var i = 0; i < layers.Length; i++ )
			layers[i] = i;
		return new TextureUpload( UploadShape.Array, format, pixels.Width, pixels.Height, pixels.Layers, levels, SmallestFirst( pixels, format, levels, layers ) );
	}

	// A real cube texture, faces in D3D order with their whole mip chains.
	public static TextureUpload Cube( BitmapPixels pixels )
	{
		var format = FormatOf( pixels );
		var levels = pixels.LevelCount;
		return new TextureUpload( UploadShape.Cube, format, pixels.Width, pixels.Height, 6, levels, SmallestFirst( pixels, format, levels, StoredCubeFace ) );
	}

	public static TextureUpload Volume( BitmapPixels pixels )
	{
		var format = FormatOf( pixels );
		var levels = pixels.LevelCount;
		return new TextureUpload( UploadShape.Volume, format, pixels.Width, pixels.Height, pixels.Depth, levels, SmallestFirst( pixels, format, levels, [0] ) );
	}

	static byte[] SmallestFirst( BitmapPixels pixels, UploadFormat format, int levels, ReadOnlySpan<int> layers )
	{
		var parts = new List<byte[]>();
		for ( var level = levels - 1; level >= 0; level-- )
		{
			foreach ( var layer in layers )
				parts.Add( Convert( pixels, layer, level, format ) );
		}
		return TextureUpload.Concat( parts );
	}

	// One level of one layer in the upload format.
	public static byte[] Convert( BitmapPixels pixels, int layer, int level, UploadFormat format )
	{
		var data = pixels.Levels[layer][level].Span;
		switch ( format )
		{
			case UploadFormat.Ati1n or UploadFormat.Ati2n when pixels.Format is DxgiFormat.BC4Snorm or DxgiFormat.BC5Snorm:
				var biased = data.ToArray();
				for ( var block = 0; block + 8 <= biased.Length; block += 8 )
				{
					biased[block] ^= 0x80;
					biased[block + 1] ^= 0x80;
				}
				return biased;

			case UploadFormat.Ati2n when pixels.Format == DxgiFormat.R8G8Snorm:
				return BitmapEncoder.R8G8ToBc5( data, pixels.LevelWidth( level ), pixels.LevelHeight( level ), true );

			// Signed bytes as the RGBA8888 path writes them (x * 0.5 + 0.5), unsigned ones as they are.
			case UploadFormat.Ia88 when pixels.Format is DxgiFormat.R8G8Snorm:
				var unsigned = data.ToArray();
				for ( var i = 0; i < unsigned.Length; i++ )
					unsigned[i] = SnormToUnorm[unsigned[i]];
				return unsigned;

			case UploadFormat.Rgba16F when pixels.Format == DxgiFormat.R16G16B16A16Unorm:
				var unormHalf = new byte[data.Length];
				for ( var i = 0; i + 2 <= data.Length; i += 2 )
					BinaryPrimitives.WriteHalfLittleEndian( unormHalf.AsSpan( i ), (Half)(BinaryPrimitives.ReadUInt16LittleEndian( data[i..] ) / 65535f) );
				return unormHalf;

			case UploadFormat.Rgba16F when pixels.Format == DxgiFormat.R16G16B16A16Snorm:
				var snormHalf = new byte[data.Length];
				for ( var i = 0; i + 2 <= data.Length; i += 2 )
					BinaryPrimitives.WriteHalfLittleEndian( snormHalf.AsSpan( i ), (Half)MathF.Max( BinaryPrimitives.ReadInt16LittleEndian( data[i..] ) / 32767f, -1f ) );
				return snormHalf;

			case UploadFormat.Rgba8888:
				var width = pixels.LevelWidth( level );
				var height = pixels.LevelHeight( level ) * pixels.LevelDepth( level );
				return BitmapDecoder.ToRgba8888( pixels.Format, data, width, height );

			default:
				return data.ToArray();
		}
	}

	static readonly byte[] SnormToUnorm = Enumerable.Range( 0, 256 ).Select( b => (byte)Math.Clamp( Math.Round( (Math.Max( (sbyte)b / 127.0, -1 ) * 0.5 + 0.5) * 255 ), 0, 255 ) ).ToArray();

	public static int UploadLevelSize( UploadFormat format, int width, int height ) => TextureUpload.LevelSize( format, width, height );

	// The size the data must have: every level of every layer (volume slices halve per level).
	public static long ExpectedSize( TextureUpload upload )
	{
		long total = 0;
		for ( var level = 0; level < upload.LevelCount; level++ )
		{
			var w = Math.Max( 1, upload.Width >> level );
			var h = Math.Max( 1, upload.Height >> level );
			var layers = upload.Shape == UploadShape.Volume ? Math.Max( 1, upload.Layers >> level ) : upload.Layers;
			total += (long)UploadLevelSize( upload.Format, w, h ) * layers;
		}
		return total;
	}

	public static void CheckSize( TextureUpload upload )
	{
		var expected = ExpectedSize( upload );
		if ( upload.Data.Length != expected )
			throw new InvalidOperationException( $"{upload.Shape} {upload.Format} {upload.Width}x{upload.Height}x{upload.Layers} {upload.LevelCount} levels: {upload.Data.Length} bytes, expected {expected}" );
	}
}

// A streamed 2D image's levels: a batch reads the primary page only when it asks for a level below the full size one, and the secondary page only when it asks for that one.
sealed class BitmapLevels( BitmapImage image, BitmapInterop interop, bool lostHighRes, int layer, UploadFormat format ) : ILevelSource
{
	public ILevelReader Open( int first, int end )
	{
		var highRes = interop.HighRes && !lostHighRes;
		var pixels = BitmapPixels.ReadPages( image, interop, lostHighRes, primary: !highRes || end > 1, secondary: highRes && first == 0 );
		return new Reader( pixels, layer, format );
	}

	sealed class Reader( BitmapPixels pixels, int layer, UploadFormat format ) : ILevelReader
	{
		public void Read( int level, Span<byte> into ) => BitmapUpload.Convert( pixels, layer, level, format ).AsSpan( 0, into.Length ).CopyTo( into );

		public void Dispose() { }
	}
}
