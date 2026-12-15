using Blam.Tests.Support;
using Blam.Vehicles;
using Xunit;

namespace Blam.Tests.Tier1;

public sealed class HavokVehicleEngineTests
{
	// Halo 3 tests the downshift after the upshift: the Mongoose's top gear has upshift scale 0, so an "upshift" is always allowed there and must not block the drop to gear 1 (MCC shifts down at rpm < 0.65 max after 10 ticks).
	[Fact]
	public void Halo3TopGearShiftsDownUnderLoad()
	{
		var engine = new HavokVehicleEngine( VehicleFixtures.Halo3( "mongoose" ).Jeep.Engine, HavokVehicleRules.Halo3 );
		var top = engine.Definition.Gears.Count - 1;
		for ( var t = 0; t < 600 && engine.Gear != top; t++ )
			engine.Update( 1f, engine.DesiredGear( 1f, false, true, false ), false );
		Assert.Equal( top, engine.Gear );
		var shifted = false;
		engine.LoadTorque = -2000f;
		for ( var t = 0; t < 600 && !shifted; t++ )
		{
			var desired = engine.DesiredGear( 1f, false, true, false );
			shifted = desired == top - 1;
			engine.Update( 1f, desired, false );
		}
		Assert.True( shifted, "top gear never asked for a downshift" );
		Assert.True( engine.AngularVelocity < 0.65f * engine.Definition.MaximumAngularVelocity );
	}
}
