using System.Buffers.Binary;
using System.Numerics;
using Blam.Halo3;
using Blam.Halo3.Tags;
using Xunit;

namespace Blam.Tests.Tier1;

// Synthetic checks for Reach render geometry and bitmap formats, plus Halo 3 compatibility.
public sealed class ReachRenderModelAndBitmapTests
{
	[Fact]
	public void ReachWorldAndRigidVerticesRebuildBinormalFromPosW()
	{
		// Format 1 (world, 36 bytes): two verts with pos.w = 1 (+1) and pos.w = 0 (-1).
		var world = new byte[2 * 36];
		WriteWorldVert( world.AsSpan( 0, 36 ), 1, 2, 3, 1f, 0.5f, 0.25f, Vector3.UnitZ, Vector3.UnitX );
		WriteWorldVert( world.AsSpan( 36, 36 ), -4, 5, 6, 0f, 1.5f, -0.5f, Vector3.UnitZ, Vector3.UnitX );

		var decoded = RenderGeometry.DecodeVertices( new VertexBuffer( 2, 1, 36, world ), GeometryCompression.Identity, reach: true );
		Assert.Equal( new Vector3( 1, 2, 3 ), decoded.Positions[0] );
		Assert.Equal( new Vector2( 0.5f, 0.25f ), decoded.TexCoords[0] );
		Assert.True( Vector3.Distance( Vector3.UnitY, decoded.Binormals[0] ) < 1e-4f );
		Assert.True( Vector3.Distance( -Vector3.UnitY, decoded.Binormals[1] ) < 1e-4f );

		// Format 2 (rigid, 36 bytes) and Format 3 (skinned, 44 bytes): positions stay in compression space [0, 1].
		var comp = new GeometryCompression( new Vector3( -10, -20, -30 ), new Vector3( 10, 20, 30 ), new Vector2( 0, 0 ), new Vector2( 2, 4 ) );
		var skinned = new byte[44];
		BinaryPrimitives.WriteSingleLittleEndian( skinned.AsSpan( 0 ), 0.5f );
		BinaryPrimitives.WriteSingleLittleEndian( skinned.AsSpan( 4 ), 0.25f );
		BinaryPrimitives.WriteSingleLittleEndian( skinned.AsSpan( 8 ), 0.75f );
		BinaryPrimitives.WriteSingleLittleEndian( skinned.AsSpan( 12 ), 0f );
		BinaryPrimitives.WriteUInt16LittleEndian( skinned.AsSpan( 16 ), 65535 );
		BinaryPrimitives.WriteUInt16LittleEndian( skinned.AsSpan( 18 ), 32768 );
		BinaryPrimitives.WriteInt16LittleEndian( skinned.AsSpan( 24 ), 32767 );
		BinaryPrimitives.WriteInt16LittleEndian( skinned.AsSpan( 28 ), 32767 );
		skinned[36] = 3;
		skinned[40] = 255;

		var sd = RenderGeometry.DecodeVertices( new VertexBuffer( 1, 3, 44, skinned ), comp, reach: true );
		Assert.True( Vector3.Distance( new Vector3( 0, -10, 15 ), sd.Positions[0] ) < 1e-4f );
		Assert.True( Vector2.Distance( new Vector2( 2, 2 ), sd.TexCoords[0] ) < 1e-3f );
		Assert.True( Vector3.Distance( -Vector3.UnitY, sd.Binormals[0] ) < 1e-4f );
		Assert.Equal( 3, sd.NodeIndices[0] );
		Assert.Equal( 255, sd.NodeWeights[0] );
	}

	[Fact]
	public void ReachSwapsDecoratorAndParticleModelFormats()
	{
		var comp = new GeometryCompression( Vector3.Zero, new Vector3( 10, 10, 10 ), Vector2.Zero, Vector2.One );

		var deco = new byte[32];
		BinaryPrimitives.WriteSingleLittleEndian( deco.AsSpan( 0 ), 0.5f );
		BinaryPrimitives.WriteSingleLittleEndian( deco.AsSpan( 12 ), 0.25f );
		BinaryPrimitives.WriteSingleLittleEndian( deco.AsSpan( 28 ), 1f );
		var decoVerts = RenderGeometry.DecodeVertices( new VertexBuffer( 1, 24, 32, deco ), comp, reach: true );
		Assert.Equal( new Vector3( 5, 0, 0 ), decoVerts.Positions[0] );
		Assert.Equal( new Vector2( 0.25f, 0 ), decoVerts.TexCoords[0] );
		Assert.Equal( Vector3.UnitZ, decoVerts.Normals[0] );

		var pmdf = new byte[20];
		BinaryPrimitives.WriteUInt16LittleEndian( pmdf.AsSpan( 0 ), 65535 );
		BinaryPrimitives.WriteUInt16LittleEndian( pmdf.AsSpan( 8 ), 65535 );
		BinaryPrimitives.WriteInt16LittleEndian( pmdf.AsSpan( 16 ), 32767 );
		var pmdfVerts = RenderGeometry.DecodeVertices( new VertexBuffer( 1, 25, 20, pmdf ), comp, reach: true );
		Assert.Equal( new Vector3( 10, 0, 0 ), pmdfVerts.Positions[0] );
		Assert.Equal( new Vector2( 1, 0 ), pmdfVerts.TexCoords[0] );
		Assert.Equal( Vector3.UnitZ, pmdfVerts.Normals[0] );
	}

	[Fact]
	public void ReachPerVertexLightingFormat6DecodesSixBytesPerVertex()
	{
		// 3 vertices -> ceil(1.5 * 3) = 5 dwords = 20 bytes (18 used).
		var raw = new byte[20];
		// Vertex 0: dir=42, vis=3 (1.0), ambient=(31, 0, 31), lobe=(255, 128, 0).
		raw[0] = (byte)(42 | 0x80);
		BinaryPrimitives.WriteUInt16LittleEndian( raw.AsSpan( 1 ), (ushort)(1 | (31 << 1) | (0 << 6) | (31 << 11)) );
		raw[3] = 255;
		raw[4] = 128;
		raw[5] = 0;
		// Vertex 1: dir=7, vis=2 (4/9), ambient=(0, 31, 0), lobe=(0, 0, 255).
		raw[6] = 7;
		BinaryPrimitives.WriteUInt16LittleEndian( raw.AsSpan( 7 ), (ushort)(1 | (31 << 6)) );
		raw[11] = 255;
		// Vertex 2: dir=91, vis=1 (1/9), ambient=(15, 15, 15), lobe=(255, 255, 255).
		raw[12] = (byte)(91 | 0x80);
		BinaryPrimitives.WriteUInt16LittleEndian( raw.AsSpan( 13 ), (ushort)((15 << 1) | (15 << 6) | (15 << 11)) );
		raw[15] = raw[16] = raw[17] = 255;

		var lit = RenderGeometry.DecodeReachVertexLighting( new VertexBuffer( 5, 6, 4, raw ) );
		Assert.Equal( 3, lit.Length );
		Assert.Equal( 42, lit[0].DirectionIndex );
		Assert.Equal( 1f, lit[0].Visibility, 4 );
		Assert.Equal( 1f, lit[0].Lobe.X, 4 );
		Assert.Equal( 1f, lit[0].Ambient.X, 4 );
		Assert.Equal( 0f, lit[0].Ambient.Y, 4 );
		Assert.Equal( 1f, lit[0].Ambient.Z, 4 );

		Assert.Equal( 7, lit[1].DirectionIndex );
		Assert.Equal( 4f / 9f, lit[1].Visibility, 4 );
		Assert.Equal( 1f, lit[1].Ambient.Y, 4 );
		Assert.Equal( 1f, lit[1].Lobe.Z, 4 );

		Assert.Equal( 91, lit[2].DirectionIndex );
		Assert.Equal( 1f / 9f, lit[2].Visibility, 4 );
	}

	[Fact]
	public void ThirtyTwoBitIndexBuffersTriangulateAboveSixtyFiveThousand()
	{
		var indices = new[] { 70000, 70001, 70002, 70003 };
		var ib = new IndexBuffer( 5, indices );
		Assert.True( ib.Is32Bit );
		Assert.Equal( 70003, ib[3] );

		var tris = RenderGeometry.Triangles( indices, 0, 4, 5 ).ToList();
		Assert.Equal( [(70000, 70001, 70002), (70001, 70003, 70002)], tris );
	}

	[Fact]
	public void ReachInteropAndNewBitmapFormatsDecodeAndUpload()
	{
		// 72-byte Reach interop control data: DXGI at +0x34, curve at +0x39.
		var ctl = new byte[72];
		BinaryPrimitives.WriteInt32LittleEndian( ctl.AsSpan( 0x00 ), 16 );
		BinaryPrimitives.WriteUInt16LittleEndian( ctl.AsSpan( 0x28 ), 2 );
		BinaryPrimitives.WriteUInt16LittleEndian( ctl.AsSpan( 0x2A ), 1 );
		ctl[0x2C] = 1;
		ctl[0x2D] = 1;
		ctl[0x2E] = (byte)BitmapType.Texture2D;
		BinaryPrimitives.WriteUInt32LittleEndian( ctl.AsSpan( 0x30 ), 2 );
		BinaryPrimitives.WriteUInt32LittleEndian( ctl.AsSpan( 0x34 ), (uint)DxgiFormat.R16G16B16A16Unorm );
		ctl[0x39] = (byte)BitmapCurve.Linear;

		var interop = BitmapInterop.Parse( ctl, Gen3Game.HaloReach.Offsets.Bitmap );
		Assert.NotNull( interop );
		Assert.Equal( DxgiFormat.R16G16B16A16Unorm, interop.Value.Format );
		Assert.Equal( BitmapCurve.Linear, interop.Value.Curve );

		// R16G16B16A16_UNORM -> RGBA8888 and Rgba16F upload.
		var u16 = new byte[8];
		BinaryPrimitives.WriteUInt16LittleEndian( u16.AsSpan( 0 ), 65535 );
		BinaryPrimitives.WriteUInt16LittleEndian( u16.AsSpan( 2 ), 32768 );
		BinaryPrimitives.WriteUInt16LittleEndian( u16.AsSpan( 4 ), 0 );
		BinaryPrimitives.WriteUInt16LittleEndian( u16.AsSpan( 6 ), 65535 );
		var rgbaU16 = BitmapDecoder.ToRgba8888( DxgiFormat.R16G16B16A16Unorm, u16, 1, 1 );
		Assert.Equal( [255, 128, 0, 255], rgbaU16 );
		Assert.Equal( UploadFormat.Rgba16F, BitmapUpload.FormatOf( DxgiFormat.R16G16B16A16Unorm, BitmapType.Texture2D ) );

		// R16G16B16A16_SNORM -> RGBA8888 and Rgba16F upload.
		var s16 = new byte[8];
		BinaryPrimitives.WriteInt16LittleEndian( s16.AsSpan( 0 ), 32767 );
		BinaryPrimitives.WriteInt16LittleEndian( s16.AsSpan( 2 ), 0 );
		BinaryPrimitives.WriteInt16LittleEndian( s16.AsSpan( 4 ), -32767 );
		BinaryPrimitives.WriteInt16LittleEndian( s16.AsSpan( 6 ), 32767 );
		var rgbaS16 = BitmapDecoder.ToRgba8888( DxgiFormat.R16G16B16A16Snorm, s16, 1, 1 );
		Assert.Equal( [255, 128, 0, 255], rgbaS16 );
		Assert.Equal( UploadFormat.Rgba16F, BitmapUpload.FormatOf( DxgiFormat.R16G16B16A16Snorm, BitmapType.Texture2D ) );

		// R8G8_UNORM (A8Y8 UI) -> (Y, Y, Y, A) and Rgba8888 upload, not normal map / Ati2n.
		var a8y8 = BitmapDecoder.ToRgba8888( DxgiFormat.R8G8Unorm, [200, 64], 1, 1 );
		Assert.Equal( [200, 200, 200, 64], a8y8 );
		Assert.Equal( UploadFormat.Rgba8888, BitmapUpload.FormatOf( DxgiFormat.R8G8Unorm, BitmapType.Texture2D ) );

		// BC5_UNORM (Reach lightmap direction) -> raw (R, G, 0, 255), not normal map; BC5_SNORM still normal map.
		var bc5 = new byte[16];
		bc5[0] = 255;
		bc5[1] = 255;
		bc5[8] = 128;
		bc5[9] = 128;
		var bc5Raw = BitmapDecoder.ToRgba8888( DxgiFormat.BC5Unorm, bc5, 1, 1 );
		Assert.Equal( [255, 128, 0, 255], bc5Raw );

		var bc5Signed = new byte[16];
		var bc5Norm = BitmapDecoder.ToRgba8888( DxgiFormat.BC5Snorm, bc5Signed, 1, 1 );
		Assert.Equal( [128, 128, 255, 255], bc5Norm );
	}

	[Fact]
	public void ReachBitmapFormatEnumMapsShiftedValues()
	{
		Assert.Equal( BitmapFormat.A8Y8, BitmapTag.MapReachFormat( 3 ) );
		Assert.Equal( BitmapFormat.A8R8G8B8, BitmapTag.MapReachFormat( 11 ) );
		Assert.Equal( BitmapFormat.Dxt5, BitmapTag.MapReachFormat( 16 ) );
		Assert.Equal( BitmapFormat.Q8W8V8U8, BitmapTag.MapReachFormat( 28 ) );
		Assert.Equal( BitmapFormat.A16B16G16R16, BitmapTag.MapReachFormat( 30 ) );
		Assert.Equal( BitmapFormat.Q16W16V16U16, BitmapTag.MapReachFormat( 34 ) );
		Assert.Equal( BitmapFormat.Dxt5A, BitmapTag.MapReachFormat( 36 ) );
		Assert.Equal( BitmapFormat.Dxn, BitmapTag.MapReachFormat( 38 ) );
		Assert.Equal( BitmapFormat.DxnMonoAlpha, BitmapTag.MapReachFormat( 44 ) );
	}

	[Fact]
	public void ReachCollisionBspGuardsNegativeSurfacePlaneAndBadSupernodeChild()
	{
		// One supernode whose 16 child slots point to corrupt 3D node index 0x3FFFFFFF, and one large surface with plane 0xFFFFFFFF (-1).
		var supernode = new byte[0x80];
		for ( var i = 0; i < 16; i++ )
			BinaryPrimitives.WriteUInt32LittleEndian( supernode.AsSpan( 0x3C + 4 * i ), 0x7FFFFFFFu );
		var surface = new byte[16];
		BinaryPrimitives.WriteUInt32LittleEndian( surface.AsSpan( 0 ), 0xFFFFFFFFu );
		var plane = new byte[16];
		BinaryPrimitives.WriteSingleLittleEndian( plane.AsSpan( 0 ), 1f );

		var bsp = new CollisionBsp( ( k, _ ) => k switch
		{
			1 => supernode,
			2 => plane,
			6 => surface,
			_ => ReadOnlyMemory<byte>.Empty,
		}, CollisionBspFormat.Reach, large: true );

		Assert.Equal( -2, bsp.Locate( Vector3.Zero ) );
		Assert.Equal( -1, bsp.Surfaces[0].Plane );
		var fallback = bsp.SurfacePlane( bsp.Surfaces[0] );
		Assert.Equal( Vector3.UnitZ, fallback.Normal );
		Assert.Equal( 0f, fallback.Distance );
	}

	static void WriteWorldVert( Span<byte> dst, float x, float y, float z, float w, float u, float v, Vector3 normal, Vector3 tangent )
	{
		BinaryPrimitives.WriteSingleLittleEndian( dst[0..], x );
		BinaryPrimitives.WriteSingleLittleEndian( dst[4..], y );
		BinaryPrimitives.WriteSingleLittleEndian( dst[8..], z );
		BinaryPrimitives.WriteSingleLittleEndian( dst[12..], w );
		BinaryPrimitives.WriteHalfLittleEndian( dst[16..], (Half)u );
		BinaryPrimitives.WriteHalfLittleEndian( dst[18..], (Half)v );
		BinaryPrimitives.WriteInt16LittleEndian( dst[20..], (short)Math.Round( normal.X * 32767 ) );
		BinaryPrimitives.WriteInt16LittleEndian( dst[22..], (short)Math.Round( normal.Y * 32767 ) );
		BinaryPrimitives.WriteInt16LittleEndian( dst[24..], (short)Math.Round( normal.Z * 32767 ) );
		BinaryPrimitives.WriteInt16LittleEndian( dst[28..], (short)Math.Round( tangent.X * 32767 ) );
		BinaryPrimitives.WriteInt16LittleEndian( dst[30..], (short)Math.Round( tangent.Y * 32767 ) );
		BinaryPrimitives.WriteInt16LittleEndian( dst[32..], (short)Math.Round( tangent.Z * 32767 ) );
	}
}
