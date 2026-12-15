using System.Numerics;
using Blam.Tests.Support;
using Blam.Vehicles;
using Xunit;

namespace Blam.Tests.Tier1;

// Halo 3's flip on a plain with the hull stand-in: the body keeps its linear velocity, so an overturned vehicle resting on a wing or roof rights itself.
public sealed class HavokVehicleFlipTests
{
	[Theory]
	[InlineData( "banshee", 180f )]
	[InlineData( "banshee", 136f )]
	[InlineData( "warthog", 180f )]
	[InlineData( "hornet", 180f )]
	public void OverturnedVehicleRightsItself( string vehicle, float roll )
	{
		var definition = VehicleFixtures.Halo3( vehicle );
		var world = new FlatGround( FlatGround.SandboxPlainAt( 131f ) );
		var sim = new HavokVehicleSimulation( definition );
		var body = new HavokVehicleBodyState { Position = new Vector3( 131f, 0f, world.Height + 2.5f ), Rotation = Quaternion.CreateFromAxisAngle( Vector3.UnitX, roll * MathF.PI / 180f ) };
		var empty = new HavokVehicleControls { LocalDriver = true };
		void Tick()
		{
			sim.Tick( ref body, world, empty );
			HullGroundContact.Solve( ref body, definition, sim.Physics.Inertia, world.Height + world.ConvexRadius, sim.TickLength );
			HavokVehicleBodyState.Advance( ref body, definition, sim.TickLength );
		}
		for ( var t = 0; t < 400; t++ ) Tick();
		Assert.True( Vector3.Transform( Vector3.UnitZ, body.Rotation ).Z < 0f, "starts overturned" );
		sim.StartFlip( true );
		for ( var t = 0; t < 300; t++ ) Tick();
		Assert.InRange( Vector3.Transform( Vector3.UnitZ, body.Rotation ).Z, 0.9f, 1f );
	}
}
