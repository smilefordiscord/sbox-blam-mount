using Blam.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace Blam.Tests.Tier1;

// Short excerpts of MCC halo3.dll recordings (scratch/mcchost/vehtel.py, cut by scratch/vehtel_fixtures/excerpt.py) replayed on Sandbox's plain with the hull stand-in; tolerances are what the sim achieves today, see docs/halo3/vehicles/trace-match.md.
public sealed class HavokVehicleTraceTests( ITestOutputHelper output )
{
	[Theory]
	[InlineData( "warthog", "turn45", 0.003f, 0.01f, 0.002f )]
	[InlineData( "ghost", "boost", 0.012f, 0.1f, 0.045f )]
	[InlineData( "ghost", "turn20", 0.012f, 0.1f, 0.045f )]
	[InlineData( "wraith", "turn20", 0.003f, 0.01f, 0.002f )]
	[InlineData( "chopper", "reverse", 0.003f, 0.01f, 0.002f )]
	[InlineData( "chopper", "turn45", 0.005f, 0.6f, 0.035f )]
	[InlineData( "banshee", "turn90", 0.003f, 0.01f, 0.003f )]
	[InlineData( "hornet", "turn90", 0.004f, 0.6f, 0.004f )]
	[InlineData( "hornet", "landed_entry", 0.016f, 0.03f, 0.25f )]
	[InlineData( "scorpion", "idle", 0.002f, 0.01f, 0.01f )]
	public void ReplayFollowsTheRecording( string vehicle, string manoeuvre, float position, float yaw, float velocity )
	{
		var definition = VehicleFixtures.Halo3( vehicle );
		var trace = VehicleTrace.Load( Path.Combine( VehicleFixtures.Directory, "traces", $"halo3_{vehicle}_{manoeuvre}.csv" ) );
		var replay = new VehicleTraceReplay( definition, trace, FlatGround.SandboxAt( trace[0, "pos_x"] ) );
		// An entry excerpt starts while the seat powers up; the others start from 30 quiet ticks.
		replay.FitGroundQuerySlot( 0, trace.Count, manoeuvre == "landed_entry" ? replay.PoweredTicks( 0 ) : 150 );
		var stats = replay.Stats( VehicleTraceReplay.Signals( definition ) );
		output.WriteLine( VehicleTraceReplay.Table( $"{vehicle} {manoeuvre}", stats ) );
		float Max( string signal ) => stats.First( s => s.Signal == signal ).Max;
		Assert.InRange( Max( "position" ), 0f, position );
		Assert.InRange( Max( "yaw" ), 0f, yaw );
		Assert.InRange( stats.FirstOrDefault( s => s.Signal == "velocity" )?.Max ?? 0f, 0f, velocity );
	}

	// The Hornet's lift frame follows the unit aiming vector, the aim clipped to its aim animation's screen (yaw 0, pitch -5..35 degrees); the sim's own clip matches the recorded one.
	[Fact]
	public void HornetClipsItsAimToTheAimingScreen()
	{
		var definition = VehicleFixtures.Halo3( "hornet" );
		Assert.NotNull( definition.AimingScreen );
		var trace = VehicleTrace.Load( Path.Combine( VehicleFixtures.Directory, "traces", "halo3_hornet_turn90.csv" ) );
		trace.WithoutAimingVector = true;
		var replay = new VehicleTraceReplay( definition, trace, FlatGround.SandboxAt( trace[0, "pos_x"] ) );
		replay.FitGroundQuerySlot( 0, trace.Count, 150 );
		var stats = replay.Stats( VehicleTraceReplay.Signals( definition ) );
		output.WriteLine( VehicleTraceReplay.Table( "hornet turn90, own aiming vector", stats ) );
		Assert.InRange( stats.First( s => s.Signal == "position" ).Max, 0f, 0.004f );
		Assert.InRange( stats.First( s => s.Signal == "yaw" ).Max, 0f, 0.6f );
	}

	// Halo 2 excerpts (halo2.dll on Gemini's floor, cut by scratch/vehtel_fixtures/excerpt_h2.py); docs/halo2/vehicles/trace-match.md. The flip leans on the hull stand-in.
	[Theory]
	[InlineData( "warthog", "accel_coast", 0.002f, 0.002f, 0.002f )]
	[InlineData( "warthog", "drop", 0.015f, 0.1f, 0.2f )]
	[InlineData( "warthog", "flip180", 0.2f, 1f, 0.8f )]
	[InlineData( "ghost", "strafe", 0.001f, 0.01f, 0.005f )]
	[InlineData( "ghost", "exit", 0.001f, 0.01f, 0.003f )]
	[InlineData( "wraith", "turn45", 0.001f, 0.001f, 0.001f )]
	[InlineData( "spectre", "turn90", 0.001f, 0.001f, 0.002f )]
	[InlineData( "scorpion", "turn20", 0.001f, 0.001f, 0.02f )]
	[InlineData( "scorpion", "reverse", 0.006f, 0.15f, 0.02f )]
	[InlineData( "banshee", "boost", 0.001f, 0.001f, 0.001f )]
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
