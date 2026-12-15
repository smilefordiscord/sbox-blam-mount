using System.Globalization;
using System.Text;
using Blam.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace Blam.Tests.Tier2;

// Replays real-terrain vehtel recordings over the level triangles s&box holds (scratch/vehicle_terrain/*.tri), headlessly. Runs only when BLAM_VEHTEL_TERRAIN=1.
[Trait( "Category", "Mcc" )]
public sealed class VehicleTerrainReport( ITestOutputHelper output )
{
	const string Scratch = @"C:\Users\smile4\Desktop\sbox-blam-mount\scratch";

	// Halo 3's Havok landscape: rays hit 0.0301 wu below the collision BSP s&box holds (Sandbox pad -12.7425 vs -12.712), closest points see it a 0.05 m shell higher.
	const float Halo3HavokDrop = 0.0301f;

	[SkippableFact]
	public void ReplayTerrainRecordings()
	{
		Skip.IfNot( Environment.GetEnvironmentVariable( "BLAM_VEHTEL_TERRAIN" ) == "1", "set BLAM_VEHTEL_TERRAIN=1 to replay the terrain recordings" );
		var runs = (Environment.GetEnvironmentVariable( "BLAM_VEHTEL_TERRAIN_RUNS" ) ?? "halo3:warthog:rough:h3_sandbox_rough").Split( ',', StringSplitOptions.RemoveEmptyEntries );
		var drop = Environment.GetEnvironmentVariable( "BLAM_VEHTEL_TERRAIN_DROP" ) is { } d ? float.Parse( d, CultureInfo.InvariantCulture ) : Halo3HavokDrop;
		var shell = Environment.GetEnvironmentVariable( "BLAM_VEHTEL_TERRAIN_SHELL" ) is { } s ? float.Parse( s, CultureInfo.InvariantCulture ) : FlatGround.Halo3ConvexRadius;
		var summary = new StringBuilder();
		foreach ( var run in runs )
		{
			var parts = run.Split( ':' );
			var (game, vehicle, manoeuvre, mesh) = (parts[0], parts[1], parts[2], parts[3]);
			var definition = game == "halo2" ? VehicleFixtures.Halo2( vehicle ) : VehicleFixtures.Halo3( vehicle );
			var trace = VehicleTrace.Load( Path.Combine( Scratch, "mcchost", "vehtel", game == "halo2" ? "h2" : "h3", vehicle, $"{manoeuvre}.csv" ) );
			var world = MeshGround.Load( Path.Combine( Scratch, "vehicle_terrain", $"{mesh}.tri" ), drop, shell );
			var replay = new VehicleTraceReplay( definition, trace, world ) { HullContact = false };
			replay.Run( 29, trace.Count, 150 );
			var stats = replay.Stats( VehicleTraceReplay.Signals( definition ) );
			summary.AppendLine( VehicleTraceReplay.Table( $"{game} {vehicle} {manoeuvre} on {mesh}", stats ) );
			File.WriteAllText( Path.Combine( Scratch, "vehicle_terrain", $"headless_{game}_{vehicle}_{manoeuvre}.csv" ), replay.Dump() );
		}
		output.WriteLine( summary.ToString() );
		File.WriteAllText( Path.Combine( Scratch, "vehicle_terrain", "headless_summary.md" ), summary.ToString() );
	}
}
