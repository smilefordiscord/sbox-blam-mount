using System.Globalization;
using System.Text;
using Blam.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace Blam.Tests.Tier2;

// Replays every vehtel recording in the main checkout's scratch folder and writes error tables and per-tick dumps. Runs only when BLAM_VEHTEL_REPORT=1.
[Trait( "Category", "Mcc" )]
public sealed class VehicleTraceReport( ITestOutputHelper output )
{
	// Sandbox's outer plain as Havok's rays see it (the friction-point contacts sit one convex radius higher): the runway end (x -160) and the pad (x 131).
	public static float GroundAt( float x ) => x < 0f ? -12.7415f : -12.7425f;

	static string Recordings => Environment.GetEnvironmentVariable( "BLAM_VEHTEL_DIR" ) ?? @"C:\Users\smile4\Desktop\sbox-blam-mount\scratch\mcchost\vehtel\h3";
	static string Output => Environment.GetEnvironmentVariable( "BLAM_VEHTEL_OUT" ) ?? @"C:\Users\smile4\Desktop\sbox-blam-mount\scratch\vehtel_fixtures\report";

	// Where each manoeuvre starts: the last of the 30 quiet ticks, or for the drop the first tick after the driver's entry transient.
	public static (int Start, int Settle) StartOf( string manoeuvre ) => manoeuvre == "drop" ? (11, 0) : (29, 150);

	[SkippableFact]
	public void ReplayAllRecordings()
	{
		Skip.IfNot( Environment.GetEnvironmentVariable( "BLAM_VEHTEL_REPORT" ) == "1", "set BLAM_VEHTEL_REPORT=1 to replay the recordings" );
		var only = Environment.GetEnvironmentVariable( "BLAM_VEHTEL_ONLY" )?.Split( ',', StringSplitOptions.RemoveEmptyEntries );
		Directory.CreateDirectory( Output );
		var summary = new StringBuilder( "| vehicle | manoeuvre | ticks | pos max (wu) | pos rms | pos out at | yaw max (deg) | vel max (wu/s) | first internal out |\n|---|---|---|---|---|---|---|---|---|\n" );
		var detail = new StringBuilder();
		foreach ( var vehicle in VehicleFixtures.Halo3Tags.Keys )
		{
			var folder = Path.Combine( Recordings, vehicle );
			if ( !Directory.Exists( folder ) ) continue;
			var definition = VehicleFixtures.Halo3( vehicle );
			foreach ( var file in Directory.EnumerateFiles( folder, "*.csv" ).Order() )
			{
				var manoeuvre = Path.GetFileNameWithoutExtension( file );
				if ( manoeuvre == "rough" ) continue;
				if ( only is { Length: > 0 } && !only.Contains( vehicle ) && !only.Contains( $"{vehicle}/{manoeuvre}" ) ) continue;
				var trace = VehicleTrace.Load( file );
				var (start, settle) = StartOf( manoeuvre );
				var replay = new VehicleTraceReplay( definition, trace, GroundAt( trace[start, "pos_x"] ) ).Run( start, trace.Count, settle );
				var stats = replay.Stats( VehicleTraceReplay.Signals( definition ) );
				File.WriteAllText( Path.Combine( Output, $"{vehicle}_{manoeuvre}.csv" ), replay.Dump() );
				VehicleTraceStats Get( string name ) => stats.First( s => s.Signal == name );
				var internals = stats.Skip( 6 ).Where( s => s.FirstOut >= 0 ).OrderBy( s => s.FirstOut ).FirstOrDefault();
				var position = Get( "position" );
				summary.Append( CultureInfo.InvariantCulture, $"| {vehicle} | {manoeuvre} | {replay.Samples.Count} | {position.Max:0.###} | {position.Rms:0.###} | {(position.FirstOut < 0 ? "-" : position.FirstOut)} | {Get( "yaw" ).Max:0.##} | {Get( "velocity" ).Max:0.###} | {(internals is null ? "-" : $"{internals.Signal} @{internals.FirstOut}")} |\n" );
				detail.Append( $"\n### {vehicle} {manoeuvre}\n\n" ).Append( VehicleTraceReplay.Table( "signal", stats ) );
			}
		}
		File.WriteAllText( Path.Combine( Output, "summary.md" ), summary + detail.ToString() );
		output.WriteLine( summary.ToString() );
	}
}
