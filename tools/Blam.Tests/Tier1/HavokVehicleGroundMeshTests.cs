using System.Numerics;
using Blam.Vehicles;
using Xunit;

namespace Blam.Tests.Tier1;

// The triangle mesh behind the host's ground query: Havok's closest-point collector, per triangle, filtered by normal z.
public sealed class HavokVehicleGroundMeshTests
{
	// A floor at z 0 (x 0..10) meeting a wall at x 10 that rises to z 5.
	static VehicleTriangleMesh Crease() => new(
		[new( 0, -5, 0 ), new( 10, -5, 0 ), new( 10, 5, 0 ), new( 0, 5, 0 ), new( 10, -5, 5 ), new( 10, 5, 5 )],
		[0, 1, 2, 0, 2, 3, 1, 4, 5, 1, 5, 2], 1f );

	[Fact]
	public void FaceInteriorGivesFaceNormal()
	{
		Assert.True( Crease().Closest( new Vector3( 3, 0, 0.2f ), 0.25f, 0.643f, out var hit ) );
		Assert.Equal( 0.2f, hit.Distance, 5 );
		Assert.Equal( Vector3.UnitZ, hit.Normal );
		Assert.True( Vector3.Distance( new Vector3( 3, 0, 0 ), hit.Point ) < 1e-5f );
	}

	[Fact]
	public void SteeperCloserWallLosesToTheFloor()
	{
		// The wall is 0.1 away and the floor 0.2: Havok's collector drops the wall's hit and keeps the floor's.
		Assert.True( Crease().Closest( new Vector3( 9.9f, 0, 0.2f ), 0.25f, 0.643f, out var hit ) );
		Assert.Equal( 0.2f, hit.Distance, 5 );
		Assert.Equal( Vector3.UnitZ, hit.Normal );
	}

	[Fact]
	public void WallAloneIsRejected()
	{
		Assert.False( Crease().Closest( new Vector3( 9.9f, 0, 2f ), 0.25f, 0.643f, out _ ) );
		Assert.True( Crease().Closest( new Vector3( 9.9f, 0, 2f ), 0.25f, float.NegativeInfinity, out var wall ) );
		Assert.Equal( 0.1f, wall.Distance, 4 );
		Assert.Equal( -Vector3.UnitX, wall.Normal );
	}

	[Fact]
	public void EdgeNormalPointsFromTheEdge()
	{
		// Past the floor's outer edge at x 0, the closest point is on the edge and the normal leans out.
		Assert.True( Crease().Closest( new Vector3( -0.1f, 0, 0.1f ), 0.25f, 0f, out var hit ) );
		Assert.True( hit.Point.Length() < 1e-5f );
		Assert.Equal( MathF.Sqrt( 0.02f ), hit.Distance, 5 );
		Assert.Equal( 0.7071f, hit.Normal.Z, 3 );
	}

	[Fact]
	public void RaycastHitsTheFloor()
	{
		Assert.True( Crease().Raycast( new Vector3( 4, 1, 1 ), new Vector3( 4, 1, -1 ), out var hit ) );
		Assert.Equal( 1f, hit.Distance, 5 );
		Assert.Equal( Vector3.UnitZ, hit.Normal );
	}
}
