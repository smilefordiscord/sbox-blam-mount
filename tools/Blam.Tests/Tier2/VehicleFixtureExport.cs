using Blam.Halo3;
using Blam.Tests.Support;
using Xunit;

namespace Blam.Tests.Tier2;

// Writes the telemetry vehicles' definitions from Sandbox to Fixtures/vehicles (and BLAM_VEHTEL_FIXTURES if set). Runs only when BLAM_VEHTEL_EXPORT=1.
[Trait( "Category", "Mcc" )]
public sealed class VehicleFixtureExport
{
	[SkippableFact]
	public void ExportHalo3TelemetryVehicles()
	{
		Skip.IfNot( Environment.GetEnvironmentVariable( "BLAM_VEHTEL_EXPORT" ) == "1", "set BLAM_VEHTEL_EXPORT=1 to export" );
		var maps = Mcc.MapsDirectory( "halo3" );
		Skip.If( maps is null, "Halo 3 isn't installed" );

		using var store = new ResourceStore();
		using var map = CacheFile.Open( Path.Combine( maps, "sandbox.map" ), Gen3Game.Halo3, store );
		var outputs = new List<string> { VehicleFixtures.Directory };
		if ( Environment.GetEnvironmentVariable( "BLAM_VEHTEL_FIXTURES" ) is { Length: > 0 } extra ) outputs.Add( extra );
		foreach ( var folder in outputs ) System.IO.Directory.CreateDirectory( folder );

		foreach ( var (name, tagPath) in VehicleFixtures.Halo3Tags )
		{
			var tag = map.TagsOf( "vehi" ).First( t => string.Equals( t.Path?.Replace( ".vehi", "" ), tagPath, StringComparison.OrdinalIgnoreCase ) );
			var definition = VehicleReader.Read( tag );
			var json = VehicleFixtures.Serialize( definition );
			Assert.Equal( json, VehicleFixtures.Serialize( VehicleFixtures.Deserialize( json ) ) );
			foreach ( var folder in outputs ) File.WriteAllText( Path.Combine( folder, $"halo3_{name}.json" ), json );
		}
	}

	[SkippableFact]
	public void ExportHalo2TelemetryVehicles()
	{
		Skip.IfNot( Environment.GetEnvironmentVariable( "BLAM_VEHTEL_EXPORT" ) == "1", "set BLAM_VEHTEL_EXPORT=1 to export" );
		var maps = Mcc.MapsDirectory( "halo2" );
		Skip.If( maps is null, "Halo 2 isn't installed" );

		using var map = Blam.Halo2.CacheFile.Open( Path.Combine( maps, "shared.map" ) );
		var outputs = new List<string> { VehicleFixtures.Directory };
		if ( Environment.GetEnvironmentVariable( "BLAM_VEHTEL_FIXTURES" ) is { Length: > 0 } extra ) outputs.Add( extra );
		foreach ( var folder in outputs ) System.IO.Directory.CreateDirectory( folder );

		foreach ( var (name, tagPath) in VehicleFixtures.Halo2Tags )
		{
			var tag = map.Tags.First( t => t.Class == new Blam.TagClass( "vehi" ) && string.Equals( t.Path, tagPath, StringComparison.OrdinalIgnoreCase ) );
			var definition = Blam.Halo2.VehicleReader.Read( tag );
			var json = VehicleFixtures.Serialize( definition );
			Assert.Equal( json, VehicleFixtures.Serialize( VehicleFixtures.Deserialize( json ) ) );
			foreach ( var folder in outputs ) File.WriteAllText( Path.Combine( folder, $"halo2_{name}.json" ), json );
		}
	}
}
