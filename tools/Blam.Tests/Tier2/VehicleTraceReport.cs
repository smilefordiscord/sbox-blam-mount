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

	// BLAM_VEHTEL_GAME=halo2 replays the Halo 2 recordings (vehtel/h2) into report_h2.
	static bool Halo2 => Environment.GetEnvironmentVariable( "BLAM_VEHTEL_GAME" ) == "halo2";
	static string Recordings => Environment.GetEnvironmentVariable( "BLAM_VEHTEL_DIR" ) ?? $@"C:\Users\smile4\Desktop\sbox-blam-mount\scratch\mcchost\vehtel\{(Halo2 ? "h2" : "h3")}";
	static string Output => Environment.GetEnvironmentVariable( "BLAM_VEHTEL_OUT" ) ?? $@"C:\Users\smile4\Desktop\sbox-blam-mount\scratch\vehtel_fixtures\{(Halo2 ? "report_h2" : "report")}";

	// Where each manoeuvre starts: the last of the 30 quiet ticks, or for the drop the first tick after the driver's entry transient.
	public static (int Start, int? Settle) StartOf( string manoeuvre ) => manoeuvre is "drop" or "landed_entry" ? (11, null) : (29, 150);

	[SkippableFact]
	public void ReplayAllRecordings()
	{
		Skip.IfNot( Environment.GetEnvironmentVariable( "BLAM_VEHTEL_REPORT" ) == "1", "set BLAM_VEHTEL_REPORT=1 to replay the recordings" );
		var only = Environment.GetEnvironmentVariable( "BLAM_VEHTEL_ONLY" )?.Split( ',', StringSplitOptions.RemoveEmptyEntries );
		Directory.CreateDirectory( Output );
		var summary = new StringBuilder( "| vehicle | manoeuvre | ticks | pos max (wu) | pos rms | pos out at | yaw max (deg) | vel max (wu/s) | first internal out |\n|---|---|---|---|---|---|---|---|---|\n" );
		var detail = new StringBuilder();
		foreach ( var vehicle in (Halo2 ? VehicleFixtures.Halo2Tags : VehicleFixtures.Halo3Tags).Keys )
		{
			var folder = Path.Combine( Recordings, vehicle );
			if ( !Directory.Exists( folder ) ) continue;
			var definition = Halo2 ? VehicleFixtures.Halo2( vehicle ) : VehicleFixtures.Halo3( vehicle );
			foreach ( var file in Directory.EnumerateFiles( folder, "*.csv" ).Order() )
			{
				var manoeuvre = Path.GetFileNameWithoutExtension( file );
				if ( manoeuvre == "rough" ) continue;
				if ( only is { Length: > 0 } && !only.Contains( vehicle ) && !only.Contains( $"{vehicle}/{manoeuvre}" ) ) continue;
				var trace = VehicleTrace.Load( file );
				var (start, settle) = StartOf( manoeuvre );
				var world = trace.IsHalo2 ? FlatGround.For( trace ) : new FlatGround( FlatGround.SandboxPlainAt( trace[start, "pos_x"] ) );
				var replay = new VehicleTraceReplay( definition, trace, world );
				replay.FitGroundQuerySlot( start, trace.Count, settle ?? replay.PoweredTicks( start ) );
				var stats = replay.Stats( VehicleTraceReplay.Signals( definition ) );
				File.WriteAllText( Path.Combine( Output, $"{vehicle}_{manoeuvre}.csv" ), replay.Dump() );
				VehicleTraceStats Get( string name ) => stats.FirstOrDefault( s => s.Signal == name ) ?? new( name, "", 0f, 0f, 0f, -1, 0 );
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
