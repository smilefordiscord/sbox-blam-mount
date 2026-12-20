using Blam.Gen3;
using Blam.Gen3.Tags;
using Blam.Tests.Support;
using Xunit;

namespace Blam.Tests.Tier2;

// Verifies Gen3 sound scenery volume/cone fields and placed-object attached looping sounds against real MCC maps.
[Trait( "Category", "Mcc" )]
public sealed class Gen3SoundVolumeAndObjectLoopTests
{
	static string MapPath( string ident, string mapName )
	{
		var dir = Mcc.MapsDirectory( ident );
		Skip.If( dir is null, $"MCC {ident} maps folder not found" );
		var path = Path.Combine( dir, $"{mapName}.map" );
		Skip.IfNot( File.Exists( path ), $"{ident}/{mapName}.map not found" );
		return path;
	}

	[SkippableFact]
	public void ReachSoundSceneryVolumesConesAndObjectLoopsReadCleanly()
	{
		Skip.IfNot( Environment.GetEnvironmentVariable( "BLAM_MCC_TESTS" ) == "1", "set BLAM_MCC_TESTS=1" );
		using var store = new ResourceStore();

		// 35_island (Spire): pill distant_river and spire_close_loop volumes.
		using ( var cache = CacheFile.Open( MapPath( "haloreach", "35_island" ), Gen3Game.HaloReach, store ) )
		{
			var scenery = SoundPlacements.ReadSoundScenery( cache.Scenario ).Where( p => p.IsPlaced ).ToList();
			var pills = scenery.Where( p => p.Volume().Type == SoundVolumeType.Pill ).ToList();
			Assert.True( pills.Count >= 10, $"Expected >=10 pill sound scenery on 35_island, found {pills.Count}" );
			Assert.Contains( pills, p => p.Object.Path.Contains( "distant_river", StringComparison.OrdinalIgnoreCase ) && p.Volume().Height >= 40f );
			Assert.Contains( pills, p => p.Object.Path.Contains( "spire_close_loop", StringComparison.OrdinalIgnoreCase ) && p.Volume().Height >= 50f );
		}

		// 50_panopticon (Boardwalk): cylinder water_fountain_oni volumes.
		using ( var cache = CacheFile.Open( MapPath( "haloreach", "50_panopticon" ), Gen3Game.HaloReach, store ) )
		{
			var scenery = SoundPlacements.ReadSoundScenery( cache.Scenario ).Where( p => p.IsPlaced ).ToList();
			var cyls = scenery.Where( p => p.Volume().Type == SoundVolumeType.Cylinder ).ToList();
			Assert.True( cyls.Count >= 2, $"Expected >=2 cylinder sound scenery on 50_panopticon, found {cyls.Count}" );
			Assert.All( cyls, p => Assert.True( p.Volume().Height > 0f ) );
		}

		// cex_hangemhigh (High Noon): pill + cone sound scenery placements.
		using ( var cache = CacheFile.Open( MapPath( "haloreach", "cex_hangemhigh" ), Gen3Game.HaloReach, store ) )
		{
			var scenery = SoundPlacements.ReadSoundScenery( cache.Scenario ).Where( p => p.IsPlaced ).ToList();
			var pillCones = scenery.Where( p => p.Volume().Type == SoundVolumeType.Pill && p.Volume().Cone.HasOverride ).ToList();
			Assert.True( pillCones.Count >= 10, $"Expected >=10 pill+cone placements on cex_hangemhigh, found {pillCones.Count}" );
		}

		// 30_settlement (Powerhouse): placed scenery/crates with active looping sounds.
		using ( var cache = CacheFile.Open( MapPath( "haloreach", "30_settlement" ), Gen3Game.HaloReach, store ) )
		{
			var scenario = new ScenarioTag( cache.Scenario );
			var plan = new ScenarioPlan( scenario, ScenarioPlan.AllBsps( scenario ) );
			var active = plan.Objects
				.Where( o => !o.Marker && o.Placement.Sky < 0 && o.Placement.Kind is PlacementKind.Scenery or PlacementKind.Machine or PlacementKind.Control or PlacementKind.Terminal or PlacementKind.Crate )
				.SelectMany( o => SoundPlacements.GetActiveObjectLoopingSounds( o.Placement.Object ).Select( a => (o.Placement, a.Attachment) ) )
				.ToList();
			Assert.Contains( active, x => x.Placement.Object.Path.Contains( "control_box", StringComparison.OrdinalIgnoreCase ) );
			Assert.Contains( active, x => x.Placement.Object.Path.Contains( "central_monitor_bank", StringComparison.OrdinalIgnoreCase ) );
			Assert.Contains( active, x => x.Placement.Object.Path.Contains( "hu_mil_radio_big", StringComparison.OrdinalIgnoreCase ) );
		}
	}

	[SkippableFact]
	public void Halo3AndOdstVolumesConesAndObjectLoopsReadCleanly()
	{
		Skip.IfNot( Environment.GetEnvironmentVariable( "BLAM_MCC_TESTS" ) == "1", "set BLAM_MCC_TESTS=1" );
		using var store = new ResourceStore();

		// Halo 3 deadlock (High Ground): cone attenuation with -15 dB outer cone gain.
		using ( var cache = CacheFile.Open( MapPath( "halo3", "deadlock" ), Gen3Game.Halo3, store ) )
		{
			var scenery = SoundPlacements.ReadSoundScenery( cache.Scenario ).Where( p => p.IsPlaced ).ToList();
			var cone = Assert.Single( scenery, p => p.Volume().Cone.OuterGainDecibels < 0f );
			Assert.InRange( cone.Volume().Cone.InnerAngle, 0.7f, 0.85f );
			Assert.InRange( cone.Volume().Cone.OuterAngle, 1.5f, 1.65f );
			Assert.Equal( -15f, cone.Volume().Cone.OuterGainDecibels, 2 );
		}

		// Halo 3 zanzibar (Last Resort): big_wheel machine attaches 3 fan blade loops at blade_1..3.
		using ( var cache = CacheFile.Open( MapPath( "halo3", "zanzibar" ), Gen3Game.Halo3, store ) )
		{
			var scenario = new ScenarioTag( cache.Scenario );
			var plan = new ScenarioPlan( scenario, ScenarioPlan.AllBsps( scenario ) );
			var wheel = plan.Objects.First( o => o.Placement.Object.Path.Contains( "big_wheel", StringComparison.OrdinalIgnoreCase ) );
			var sounds = SoundPlacements.GetActiveObjectLoopingSounds( wheel.Placement.Object );
			Assert.Equal( 3, sounds.Count );
			Assert.Equal( ["blade_1", "blade_2", "blade_3"], sounds.Select( s => s.Attachment.Marker ).Order() );
		}

		// Halo 3 020_base (Crow's Nest): cylinder elevator shafts and pill overhead pipes.
		using ( var cache = CacheFile.Open( MapPath( "halo3", "020_base" ), Gen3Game.Halo3, store ) )
		{
			var scenery = SoundPlacements.ReadSoundScenery( cache.Scenario ).Where( p => p.IsPlaced ).ToList();
			Assert.Contains( scenery, p => p.Volume().Type == SoundVolumeType.Cylinder && p.Volume().Height >= 20f );
			Assert.Contains( scenery, p => p.Volume().Type == SoundVolumeType.Pill && p.Volume().Height >= 10f );
		}

		// ODST h100 (Mombasa Streets): pill water_against_surface volumes.
		using ( var cache = CacheFile.Open( MapPath( "halo3odst", "h100" ), Gen3Game.Halo3Odst, store ) )
		{
			var scenery = SoundPlacements.ReadSoundScenery( cache.Scenario ).Where( p => p.IsPlaced ).ToList();
			var pills = scenery.Where( p => p.Volume().Type == SoundVolumeType.Pill ).ToList();
			Assert.Equal( 3, pills.Count );
			Assert.All( pills, p => Assert.True( p.Volume().Height >= 15f ) );
		}

		// ODST L200 (Data Hive): super_laser_scanner attaches 4 loops at markers while door change_in_position loops stay inactive.
		using ( var cache = CacheFile.Open( MapPath( "halo3odst", "L200" ), Gen3Game.Halo3Odst, store ) )
		{
			var scenario = new ScenarioTag( cache.Scenario );
			var plan = new ScenarioPlan( scenario, ScenarioPlan.AllBsps( scenario ) );
			var scanner = plan.Objects.First( o => o.Placement.Object.Path.Contains( "super_laser_scanner", StringComparison.OrdinalIgnoreCase ) );
			var sounds = SoundPlacements.GetActiveObjectLoopingSounds( scanner.Placement.Object );
			Assert.Equal( 4, sounds.Count );
		}
	}
}
