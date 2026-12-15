using Blam.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace Blam.Tests.Tier1;

// Short excerpts of MCC halo3.dll recordings (scratch/mcchost/vehtel.py, cut by scratch/vehtel_fixtures/excerpt.py) replayed on a flat plain; tolerances are what the sim achieves today, see docs/halo3/vehicles/trace-match.md.
public sealed class HavokVehicleTraceTests( ITestOutputHelper output )
{
	[Theory]
	[InlineData( "warthog", "turn45", 0.01f, 0.1f, 0.06f )]
	[InlineData( "ghost", "boost", 0.01f, 0.05f, 0.04f )]
	[InlineData( "ghost", "turn20", 0.01f, 0.4f, 0.04f )]
	[InlineData( "wraith", "turn20", 0.02f, 0.15f, 0.01f )]
	[InlineData( "mongoose", "hard_brake", 0.01f, 0.05f, 0.07f )]
	[InlineData( "chopper", "reverse", 0.02f, 0.05f, 0.09f )]
	[InlineData( "hornet", "climb_dive", 0.01f, 0.05f, 0.12f )]
	[InlineData( "scorpion", "idle", 0.03f, 0.05f, 0.01f )]
	public void ReplayFollowsTheRecording( string vehicle, string manoeuvre, float position, float yaw, float velocity )
	{
		var definition = VehicleFixtures.Halo3( vehicle );
		var trace = VehicleTrace.Load( Path.Combine( VehicleFixtures.Directory, "traces", $"halo3_{vehicle}_{manoeuvre}.csv" ) );
		var replay = new VehicleTraceReplay( definition, trace, FlatGround.SandboxPlainAt( trace[0, "pos_x"] ) ).FitGroundQuerySlot( 0, trace.Count, 150 );
		var stats = replay.Stats( VehicleTraceReplay.Signals( definition ) );
		output.WriteLine( VehicleTraceReplay.Table( $"{vehicle} {manoeuvre}", stats ) );
		float Max( string signal ) => stats.First( s => s.Signal == signal ).Max;
		Assert.InRange( Max( "position" ), 0f, position );
		Assert.InRange( Max( "yaw" ), 0f, yaw );
		Assert.InRange( stats.FirstOrDefault( s => s.Signal == "velocity" )?.Max ?? 0f, 0f, velocity );
	}

	// Halo 2 excerpts (halo2.dll on Gemini's floor, cut by scratch/vehtel_fixtures/excerpt_h2.py); docs/halo2/vehicles/trace-match.md.
	[Theory]
	[InlineData( "warthog", "accel_coast", 0.005f, 0.01f, 0.005f )]
	[InlineData( "ghost", "strafe", 0.002f, 0.05f, 0.01f )]
	[InlineData( "ghost", "exit", 0.002f, 0.05f, 0.005f )]
	[InlineData( "wraith", "turn45", 0.002f, 0.01f, 0.002f )]
	[InlineData( "spectre", "turn90", 0.002f, 0.01f, 0.005f )]
	[InlineData( "scorpion", "turn20", 0.002f, 0.01f, 0.03f )]
	[InlineData( "banshee", "boost", 0.01f, 0.05f, 0.005f )]
	public void Halo2ReplayFollowsTheRecording( string vehicle, string manoeuvre, float position, float yaw, float velocity )
	{
		var definition = VehicleFixtures.Halo2( vehicle );
		var trace = VehicleTrace.Load( Path.Combine( VehicleFixtures.Directory, "traces", $"halo2_{vehicle}_{manoeuvre}.csv" ) );
		var replay = new VehicleTraceReplay( definition, trace, FlatGround.For( trace ) ).Run( 0, trace.Count, 150 );
		var stats = replay.Stats( VehicleTraceReplay.Signals( definition ) );
		output.WriteLine( VehicleTraceReplay.Table( $"{vehicle} {manoeuvre}", stats ) );
		float Max( string signal ) => stats.First( s => s.Signal == signal ).Max;
		Assert.InRange( Max( "position" ), 0f, position );
		Assert.InRange( Max( "yaw" ), 0f, yaw );
		Assert.InRange( stats.FirstOrDefault( s => s.Signal == "velocity" )?.Max ?? 0f, 0f, velocity );
	}
}
