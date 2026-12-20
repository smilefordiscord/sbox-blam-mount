using Blam.Gen3;
using Blam.Gen3.Tags;
using Xunit;

namespace Blam.Tests.Tier1;

// Reach render-method options for wetness, window_room, wrinkle, and decal parallax/interier.
public sealed class ReachShaderOptionsTests
{
	[Fact]
	public void WindowRoomSelfIllumMapsToOff()
	{
		Assert.Equal( 0, Gen3MaterialModes.SelfIllumMode( "window_room" ) );
		Assert.Equal( 0, Gen3MaterialModes.SelfIllumMode( "off" ) );
		Assert.Equal( 0, Gen3MaterialModes.SelfIllumMode( "none" ) );
		Assert.Equal( 1, Gen3MaterialModes.SelfIllumMode( "simple" ) );
	}

	[Fact]
	public void DecalParallaxAndInteriorModesMapReachOptions()
	{
		Assert.Equal( 0, Gen3MaterialModes.ParallaxMode( null ) );
		Assert.Equal( 0, Gen3MaterialModes.ParallaxMode( "off" ) );
		Assert.Equal( 1, Gen3MaterialModes.ParallaxMode( "simple" ) );
		Assert.Equal( 1, Gen3MaterialModes.ParallaxMode( "interpolated" ) );
		Assert.Equal( 1, Gen3MaterialModes.ParallaxMode( "simple_detail" ) );
		Assert.Equal( 2, Gen3MaterialModes.ParallaxMode( "sphere" ) );

		Assert.Equal( 0, Gen3MaterialModes.DecalInteriorMode( null ) );
		Assert.Equal( 0, Gen3MaterialModes.DecalInteriorMode( "off" ) );
		Assert.Equal( 1, Gen3MaterialModes.DecalInteriorMode( "simple" ) );
		Assert.Equal( 1, Gen3MaterialModes.DecalInteriorMode( "floor" ) );
		Assert.Equal( 2, Gen3MaterialModes.DecalInteriorMode( "hole" ) );
		Assert.Equal( 3, Gen3MaterialModes.DecalInteriorMode( "box" ) );
	}

	[Fact]
	public void ReachWetnessModesSeparateDryDimmingAndRipples()
	{
		Assert.Equal( 1, Gen3MaterialModes.WetnessMode( "shader", "default" ) );
		Assert.Equal( 1, Gen3MaterialModes.WetnessMode( "terrain", "default" ) );
		Assert.Equal( 1, Gen3MaterialModes.WetnessMode( "custom", "default" ) );
		Assert.Equal( 1, Gen3MaterialModes.WetnessMode( "mux", "default" ) );
		Assert.Equal( 1, Gen3MaterialModes.WetnessMode( "foliage", "simple" ) );

		Assert.Equal( 2, Gen3MaterialModes.WetnessMode( "shader", "ripples" ) );
		Assert.Equal( 2, Gen3MaterialModes.WetnessMode( "terrain", "ripples" ) );
		Assert.Equal( 2, Gen3MaterialModes.WetnessMode( "shader", "flood" ) );
		Assert.Equal( 2, Gen3MaterialModes.WetnessMode( "glass", "flood" ) );

		Assert.Equal( 0, Gen3MaterialModes.WetnessMode( "shader", "simple" ) );
		Assert.Equal( 0, Gen3MaterialModes.WetnessMode( "glass", "simple" ) );
		Assert.Equal( 0, Gen3MaterialModes.WetnessMode( "terrain", "proof" ) );
		Assert.Equal( 0, Gen3MaterialModes.WetnessMode( "shader", "proof" ) );
		Assert.Equal( 0, Gen3MaterialModes.WetnessMode( "shader", null ) );
	}

	[Fact]
	public void WrinkleBumpMapsToStandardAndDetail()
	{
		Assert.Equal( 1, Gen3MaterialModes.BumpMode( "standard_wrinkle" ) );
		Assert.Equal( 2, Gen3MaterialModes.BumpMode( "detail_wrinkle" ) );
	}

	[Fact]
	public void WetnessBspTagUnpacksFourBitsPerByteAndSingleBitInstances()
	{
		// Byte 0 = 0b0101 (bits 0 and 2 wet), Byte 1 = 0b1010 (bits 1 and 3 wet).
		byte[] bitmap = [0b0101, 0b1010];
		uint[] singleBits = [0b100u];
		int[] clusterOffsets = [0, 4];
		(int Offset, int SingleBit)[] instances = [(2, 1), (0, 1), (4, 0)];

		var wet = new WetnessBspTag( bitmap, singleBits, clusterOffsets, instances );

		Assert.Equal( 1f, wet.ClusterVertex( 0, 0 ) );
		Assert.Equal( 0f, wet.ClusterVertex( 0, 1 ) );
		Assert.Equal( 1f, wet.ClusterVertex( 0, 2 ) );
		Assert.Equal( 0f, wet.ClusterVertex( 0, 3 ) );
		Assert.Equal( 0f, wet.ClusterVertex( 1, 0 ) );
		Assert.Equal( 1f, wet.ClusterVertex( 1, 1 ) );
		Assert.Equal( 0f, wet.ClusterVertex( 1, 2 ) );
		Assert.Equal( 1f, wet.ClusterVertex( 1, 3 ) );

		// Single-bit instances read bit offset from singleBits; multi-vertex instances read bitmap.
		Assert.Equal( 1f, wet.InstanceVertex( 0, 0 ) );
		Assert.Equal( 0f, wet.InstanceVertex( 1, 0 ) );
		Assert.Equal( 0f, wet.InstanceVertex( 2, 0 ) );
		Assert.Equal( 1f, wet.InstanceVertex( 2, 1 ) );

		// Out-of-range indices default to exposed (wet).
		Assert.Equal( 1f, wet.ClusterVertex( 99, 0 ) );
		Assert.Equal( 1f, wet.InstanceVertex( 99, 0 ) );
	}
}
