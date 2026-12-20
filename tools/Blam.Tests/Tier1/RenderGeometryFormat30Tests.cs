using System.Buffers.Binary;
using System.IO;
using System.Numerics;
using Blam.Halo3;
using Xunit;

namespace Blam.Tests.Tier1;

// Synthetic checks for ODST's PDA tiny-position vertex format (format 30, stride 8).
public sealed class RenderGeometryFormat30Tests
{
	[Fact]
	public void Format30DecodesCompressedPositionsWithFlatNormalsAndZeroUvs()
	{
		var compression = new GeometryCompression( new Vector3( -100, 50, 2 ), new Vector3( 20, 250, 22 ), new Vector2( 0, 0 ), new Vector2( 4, 4 ) );
		var data = new byte[2 * 8];
		// Vertex 0: (0, 65535, 32767, 0).
		BinaryPrimitives.WriteUInt16LittleEndian( data.AsSpan( 0 ), 0 );
		BinaryPrimitives.WriteUInt16LittleEndian( data.AsSpan( 2 ), 65535 );
		BinaryPrimitives.WriteUInt16LittleEndian( data.AsSpan( 4 ), 32767 );
		BinaryPrimitives.WriteUInt16LittleEndian( data.AsSpan( 6 ), 0 );
		// Vertex 1: (65535, 0, 65535, 0).
		BinaryPrimitives.WriteUInt16LittleEndian( data.AsSpan( 8 ), 65535 );
		BinaryPrimitives.WriteUInt16LittleEndian( data.AsSpan( 10 ), 0 );
		BinaryPrimitives.WriteUInt16LittleEndian( data.AsSpan( 12 ), 65535 );
		BinaryPrimitives.WriteUInt16LittleEndian( data.AsSpan( 14 ), 0 );

		var decoded = RenderGeometry.DecodeVertices( new VertexBuffer( 2, 30, 8, data ), compression );
		Assert.Equal( 2, decoded.Count );
		Assert.True( Vector3.Distance( new Vector3( -100, 250, 12 ), decoded.Positions[0] ) < 1e-3f );
		Assert.True( Vector3.Distance( new Vector3( 20, 50, 22 ), decoded.Positions[1] ) < 1e-3f );
		Assert.Equal( Vector3.UnitZ, decoded.Normals[0] );
		Assert.Equal( Vector3.UnitZ, decoded.Normals[1] );
		Assert.Equal( Vector2.Zero, decoded.TexCoords[0] );
		Assert.Equal( Vector2.Zero, decoded.TexCoords[1] );
		Assert.Null( decoded.Tangents );
		Assert.Null( decoded.Binormals );
		Assert.Null( decoded.NodeIndices );
		Assert.Null( decoded.NodeWeights );
	}

	[Fact]
	public void Format30RejectsWrongStrideAndRemainsUnsupportedOnReach()
	{
		Assert.Throws<InvalidDataException>( () => RenderGeometry.DecodeVertices( new VertexBuffer( 1, 30, 12, new byte[12] ), GeometryCompression.Identity ) );
		Assert.Throws<NotSupportedException>( () => RenderGeometry.DecodeVertices( new VertexBuffer( 1, 30, 8, new byte[8] ), GeometryCompression.Identity, reach: true ) );
	}
}
