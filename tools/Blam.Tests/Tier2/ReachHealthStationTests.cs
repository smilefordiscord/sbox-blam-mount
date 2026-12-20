using System;
using System.IO;
using System.Linq;
using Blam.Gen3;
using Blam.Gen3.Tags;
using Blam.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace Blam.Tests.Tier2;

// Verifies Reach wall-mounted health station control tags, cooldowns, sounds, and screen effects against MCC maps.
[Trait( "Category", "Mcc" )]
public sealed class ReachHealthStationTests( ITestOutputHelper output )
{
	[SkippableFact]
	public void ReachHealthStationsReadTypeCooldownSoundAndEffect()
	{
		Skip.IfNot( Environment.GetEnvironmentVariable( "BLAM_MCC_TESTS" ) == "1", "set BLAM_MCC_TESTS=1" );
		var dir = Mcc.MapsDirectory( "haloreach" );
		Skip.If( dir is null || !Directory.Exists( dir ), "Reach maps not found" );

		using var store = new ResourceStore();

		// MP maps with explicit placement SpawnTime (15 s) and tag-default SpawnTime (0 -> 15 s).
		foreach ( var (map, expectedCount) in new[] { ("20_sword_slayer", 3), ("35_island", 5), ("70_boneyard", 6), ("ff10_prototype", 6) } )
		{
			using var cache = CacheFile.Open( Path.Combine( dir, $"{map}.map" ), Gen3Game.HaloReach, store );
			var devices = DeviceReader.Read( cache );
			var stations = devices.Controls.Where( c => c.IsHealthStation ).ToList();
			Assert.Equal( expectedCount, stations.Count );
			Assert.All( stations, s =>
			{
				Assert.Equal( DeviceControlType.Health, s.Type );
				Assert.Equal( "device_health", s.ActionString );
				Assert.Equal( 15f, s.CooldownSeconds );
				Assert.Equal( "sound/game_sfx/multiplayer/pickup_health", s.OnSound );
				Assert.Equal( "fx/fx_library/health_pickup/health_pickup", s.RechargeEffect );
			} );
			output.WriteLine( $"{map}: verified {stations.Count} health stations (cooldown=15s)" );
		}

		// Campaign m60 mixes reusable stations and single-use CanChangeOnlyOnce stations.
		using ( var m60 = CacheFile.Open( Path.Combine( dir, "m60.map" ), Gen3Game.HaloReach, store ) )
		{
			var devices = DeviceReader.Read( m60 );
			var stations = devices.Controls.Where( c => c.IsHealthStation ).ToList();
			Assert.Equal( 22, stations.Count );
			Assert.Equal( 9, stations.Count( s => s.CanChangeOnlyOnce ) );
			Assert.All( stations, s => Assert.Equal( 15f, s.CooldownSeconds ) );
			output.WriteLine( $"m60: verified {stations.Count} health stations (9 CanChangeOnlyOnce)" );
		}

		// Verify the health_pickup screen effect fires only for an attached first-person view.
		using ( var sword = CacheFile.Open( Path.Combine( dir, "20_sword_slayer.map" ), Gen3Game.HaloReach, store ) )
		{
			var sefcTag = sword.FindTag( @"fx\fx_library\health_pickup\health_pickup", "sefc" );
			Assert.NotNull( sefcTag );
			var sefc = new ScreenEffectTag( sefcTag );
			var elem = Assert.Single( sefc.Effects );
			Assert.Equal( 0x8u, elem.Flags );
			Assert.Equal( 0.5f, elem.Lifetime, 3 );

			var fp = ReachGrading.Neutral.AddElement( elem, distance: 0f, angle: 0f, age: 0.1f, attached: true, firstPerson: true );
			var tp = ReachGrading.Neutral.AddElement( elem, distance: 0f, angle: 0f, age: 0.1f, attached: true, firstPerson: false );
			var unattached = ReachGrading.Neutral.AddElement( elem, distance: 0f, angle: 0f, age: 0.1f, attached: false, firstPerson: true );
			Assert.True( fp.ExposureStops > ReachGrading.Neutral.ExposureStops );
			Assert.Equal( ReachGrading.Neutral.ExposureStops, tp.ExposureStops );
			Assert.Equal( ReachGrading.Neutral.ExposureStops, unattached.ExposureStops );
		}
	}
}
