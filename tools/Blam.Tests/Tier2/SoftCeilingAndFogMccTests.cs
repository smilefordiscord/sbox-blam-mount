using Blam.Gen3;
using Blam.Gen3.Tags;
using Blam.Tests.Support;
using Xunit;

namespace Blam.Tests.Tier2;

// Verifies real Halo 3, ODST, and Reach sddt soft ceilings (accel/slip), globals parameters, atmosphere dumplings, and cluster fog blending.
[Trait( "Category", "Mcc" )]
public sealed class SoftCeilingAndFogMccTests
{
	[SkippableFact]
	public void ReadsSoftCeilingsAndFogBlendingAcrossGen3Games()
	{
		Skip.IfNot( Environment.GetEnvironmentVariable( "BLAM_MCC_TESTS" ) == "1", "set BLAM_MCC_TESTS=1" );
		using var store = new ResourceStore();

		// Halo 3: Guardian has acceleration + slip ceilings; Sidewinder has multi-setting skya portal blend.
		var h3Dir = Mcc.MapsDirectory( "halo3" );
		if ( h3Dir is not null )
		{
			var guardianPath = Path.Combine( h3Dir, "guardian.map" );
			if ( File.Exists( guardianPath ) )
			{
				using var cache = CacheFile.Open( guardianPath, Gen3Game.Halo3, store );
				var sc = SoftCeilings.Read( cache );
				Assert.True( sc.HasAcceleration );
				Assert.True( sc.HasSlip );
				Assert.Equal( SoftCeilingParameters.Halo3Defaults, sc.Parameters );
			}

			var sidewinderPath = Path.Combine( h3Dir, "sidewinder.map" );
			if ( File.Exists( sidewinderPath ) )
			{
				using var cache = CacheFile.Open( sidewinderPath, Gen3Game.Halo3, store );
				var blend = SkyAtmosphereBlend.Read( cache );
				Assert.True( blend.MaxDistance > blend.MinDistance );
				var atmos = new ClusterAtmospherics( cache );
				var graph = new ClusterPortalGraph( cache, atmos );
				var weights = new float[atmos.Settings.Count];
				Assert.True( graph.ComputeWeights( atmos.Clusters[0], (atmos.Clusters[0].Min + atmos.Clusters[0].Max) * 0.5f, blend, c => atmos.SettingOf( c )?.Index ?? -1, weights ) );
			}
		}

		// Halo 3: ODST: sc110 has accel + slip ceilings and camera-only flags filtered out; h100 has multi-setting skya.
		var odstDir = Mcc.MapsDirectory( "halo3odst" );
		if ( odstDir is not null )
		{
			var sc110Path = Path.Combine( odstDir, "sc110.map" );
			if ( File.Exists( sc110Path ) )
			{
				using var cache = CacheFile.Open( sc110Path, Gen3Game.Halo3Odst, store );
				var sc = SoftCeilings.Read( cache );
				Assert.True( sc.HasAcceleration );
				Assert.True( sc.HasSlip );
				Assert.DoesNotContain( sc.AccelerationTriangles, t => (t.Flags & (SoftCeilingFlags.IgnoreBipeds | SoftCeilingFlags.IgnoreVehicles)) == (SoftCeilingFlags.IgnoreBipeds | SoftCeilingFlags.IgnoreVehicles) );
			}

			var h100Path = Path.Combine( odstDir, "h100.map" );
			if ( File.Exists( h100Path ) )
			{
				using var cache = CacheFile.Open( h100Path, Gen3Game.Halo3Odst, store );
				var blend = SkyAtmosphereBlend.Read( cache );
				Assert.Equal( 10f, blend.MaxDistance );
				Assert.Equal( 8f, blend.MinDistance );
				Assert.Equal( 5f, blend.Falloff );
			}
		}

		// Halo: Reach: matg +0x450 soft-ceiling globals, 20_sword_slayer accel+slip, ff30_waterfront dumplings, dlc_slayer multi-fogg.
		var reachDir = Mcc.MapsDirectory( "haloreach" );
		if ( reachDir is not null )
		{
			var swordPath = Path.Combine( reachDir, "20_sword_slayer.map" );
			if ( File.Exists( swordPath ) )
			{
				using var cache = CacheFile.Open( swordPath, Gen3Game.HaloReach, store );
				var sc = SoftCeilings.Read( cache );
				Assert.Equal( 45f, sc.Parameters.BipedAcceleration );
				Assert.Equal( 10f, sc.Parameters.BipedNormalDamping );
				Assert.Equal( 2f, sc.Parameters.BipedTangentDamping );
				Assert.Equal( 4f, sc.Parameters.BipedMinTangentVelocity );
				Assert.Equal( 20f, sc.Parameters.VehicleAcceleration );
				Assert.Equal( 13f, sc.Parameters.VehicleNormalDamping );
				Assert.Equal( 1f, sc.Parameters.VehicleTangentDamping );
				Assert.True( sc.HasAcceleration );
				Assert.True( sc.HasSlip );
			}

			var waterfrontPath = Path.Combine( reachDir, "ff30_waterfront.map" );
			if ( File.Exists( waterfrontPath ) )
			{
				using var cache = CacheFile.Open( waterfrontPath, Gen3Game.HaloReach, store );
				var dumplings = AtmosphereDumpling.ReadAll( cache );
				Assert.Equal( 2, dumplings.Length );
				var fogs = AtmosphereFogTag.Palette( cache );
				var weights = new float[fogs.Length];
				FogBlending.CombineReachWeights( dumplings, dumplings[0].SphereCenter, [1f, 0f, 0f], 0, weights );
				var blended = FogBlending.BlendReachFog( fogs, weights );
				Assert.NotNull( blended );
			}

			var dlcSlayerPath = Path.Combine( reachDir, "dlc_slayer.map" );
			if ( File.Exists( dlcSlayerPath ) )
			{
				using var cache = CacheFile.Open( dlcSlayerPath, Gen3Game.HaloReach, store );
				var fogs = AtmosphereFogTag.Palette( cache );
				Assert.Equal( 2, fogs.Length );
				var blended = FogBlending.BlendReachFog( fogs, [0.5f, 0.5f] );
				Assert.NotNull( blended );
			}
		}
	}
}
