using System.Numerics;
using Blam.Halo2.Tags;
using Xunit;

namespace Blam.Tests.Tier1;

// Which BSP fog plane a Halo 2 cluster's geometry is fogged by, from its +0x70/+0x71 bytes (06b_floodzone's sentinelhq_3 layout).
public sealed class Halo2PlanarFogTests
{
	// Plane 0 is fog_of_black (palette 3), planes 1-3 fog_of_evil (palette 0).
	static readonly (int Palette, int Material, Vector3 Normal, float Distance)[] Planes =
	[
		(3, -1, Vector3.UnitZ, -200.62f),
		(0, -1, Vector3.UnitZ, -202.47f),
		(0, -1, Vector3.UnitZ, -202.47f),
		(0, -1, Vector3.UnitZ, -202.47f),
	];

	[Theory]
	[InlineData( 0xFF, 0xFF, -1 )] // No fog.
	[InlineData( 0xFF, 0x00, -1 )] // Sees a plane but isn't in its fog (Lockout's clusters above the abyss).
	[InlineData( 0x80, 0x00, 0 )] // In or under plane 0.
	[InlineData( 0x82, 0x02, 2 )]
	[InlineData( 0x83, 0x00, 3 )] // Membership wins over the plane it sees.
	[InlineData( 0x84, 0x00, -1 )] // No such plane.
	[InlineData( 0x03, 0x00, 0 )] // Fog zone of palette 3, seeing plane 0 of the same fog.
	[InlineData( 0x00, 0x02, 2 )] // Fog zone of palette 0, seeing plane 2.
	[InlineData( 0x00, 0x00, 1 )] // Fog zone of palette 0 seeing another fog's plane: the first plane of its own.
	[InlineData( 0x01, 0x00, -1 )] // Fog zone of a palette no plane has.
	public void ClusterFogPlane( int membership, int seen, int expected ) =>
		Assert.Equal( expected, StructureBspTag.ClusterFogPlane( (byte)membership, (byte)seen, Planes ) );
}
