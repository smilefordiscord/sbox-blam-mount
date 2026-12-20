using Blam.Gen3;
using Blam.Gen3.Tags;
using Blam.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace Blam.Tests.Tier2;

// Verifies Reach wetness, window_room, wrinkle, and decal parallax/interier tags and wetn BSP data across MCC Reach maps.
[Trait( "Category", "Mcc" )]
public sealed class ReachShaderOptionsReport( ITestOutputHelper output )
{
	[SkippableFact]
	public void VerifyReachShaderOptionsAndWetnessBsp()
	{
		Skip.IfNot( Environment.GetEnvironmentVariable( "BLAM_MCC_TESTS" ) == "1", "set BLAM_MCC_TESTS=1" );

		var reachDir = Mcc.MapsDirectory( "haloreach" );
		Skip.If( reachDir is null, "MCC haloreach maps not found" );

		var mapsChecked = 0;
		var windowRoomTags = 0;
		var windowRoomTemplates = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		var wrinkleTags = 0;
		var wrinklePlaced = 0;
		var ripplesTags = 0;
		var decalParallaxOrInteriorPreplaced = 0;
		var wetnBsps = 0;
		var wetnMixedBsps = 0;
		var rainMapsWithRipples = 0;

		using var store = new ResourceStore();
		foreach ( var path in Directory.EnumerateFiles( reachDir, "*.map" ).Order( StringComparer.OrdinalIgnoreCase ) )
		{
			var name = Path.GetFileNameWithoutExtension( path );
			if ( name.StartsWith( "forge_halo -", StringComparison.OrdinalIgnoreCase ) || name is "shared" or "campaign" or "mainmenu" )
				continue;

			using var cache = CacheFile.Open( path, Gen3Game.HaloReach, store );
			if ( !cache.HasTags )
				continue;
			mapsChecked++;

			var preplacedDecalCounts = new Dictionary<(uint DecsId, int DefIdx), int>();
			var modeMaterialRefs = new Dictionary<uint, List<string>>();
			var bspCount = 0;

			foreach ( var tag in cache.Tags )
			{
				if ( tag.Address == 0 )
					continue;
				var cls = tag.Class.ToString();
				if ( cls == "sbsp" )
				{
					bspCount++;
					var bsp = new StructureBspTag( tag );
					foreach ( var pd in PreplacedDecals.Read( bsp ) )
					{
						if ( pd.DecalSystem is null )
							continue;
						var key = (pd.DecalSystem.Id, pd.Definition);
						preplacedDecalCounts[key] = preplacedDecalCounts.GetValueOrDefault( key ) + 1;
					}
				}
				else if ( cls == "mode" )
				{
					var mode = new RenderModelTag( tag );
					for ( var i = 0; i < mode.Materials.Count; i++ )
					{
						var m = mode.Materials[i];
						if ( m is null )
							continue;
						if ( !modeMaterialRefs.TryGetValue( m.Id, out var list ) )
							modeMaterialRefs[m.Id] = list = [];
						list.Add( tag.Path );
					}
				}
			}

			var placedModels = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
			if ( cache.Scenario is { Address: not 0 } scnrTag )
			{
				var scnr = new ScenarioTag( scnrTag );
				foreach ( var p in scnr.Placements )
				{
					if ( p.Object is null || p.Object.Data.IsNull || p.NeverPlaced || p.Kind == PlacementKind.LightVolume )
						continue;
					var hlmt = new ObjectTag( p.Object ).Model;
					if ( hlmt is null || hlmt.Data.IsNull )
						continue;
					var mode = new ModelTag( hlmt ).RenderModel;
					if ( mode is not null )
						placedModels.Add( mode.Path );
				}

				var bsps = new ScenarioStructureBsps( cache ).Bsps;
				for ( var b = 0; b < bsps.Count; b++ )
				{
					var wetn = WetnessBspTag.ForBsp( cache, b );
					if ( wetn is null )
						continue;
					wetnBsps++;
					var bspTag = bsps[b].Bsp;
					if ( bspTag is null )
						continue;
					var bsp = new StructureBspTag( bspTag );
					int exposed = 0, sheltered = 0;
					for ( var c = 0; c < bsp.Clusters.Count && (exposed == 0 || sheltered == 0); c++ )
					{
						for ( var v = 0; v < 64; v++ )
						{
							if ( wetn.ClusterVertex( c, v ) > 0.5f )
								exposed++;
							else
								sheltered++;
						}
					}
					for ( var inst = 0; inst < bsp.Instances.Count && (exposed == 0 || sheltered == 0); inst++ )
					{
						if ( wetn.InstanceVertex( inst, 0 ) > 0.5f )
							exposed++;
						else
							sheltered++;
					}
					if ( exposed > 0 && sheltered > 0 )
						wetnMixedBsps++;
				}

				var rainTag = RainTag.DefaultFor( cache );
				if ( rainTag is not null && new RainTag( rainTag ).RippleStrength >= 0f )
					rainMapsWithRipples++;
			}

			var hasRipplesTag = false;
			foreach ( var tag in cache.Tags )
			{
				if ( tag.Address == 0 )
					continue;
				var cls = tag.Class.ToString();

				if ( cls == "decs" )
				{
					var decs = new DecalSystemTag( tag );
					for ( var i = 0; i < decs.Decals.Count; i++ )
					{
						var rm = decs.Decals[i].RenderMethod;
						if ( rm?.Definition is null )
							continue;
						var pMode = Gen3MaterialModes.ParallaxMode( rm.Option( "parallax" ) );
						var iMode = Gen3MaterialModes.DecalInteriorMode( rm.Option( "interier" ) );
						if ( pMode == 0 && iMode == 0 )
							continue;
						foreach ( var (cat, opt, match) in Gen3MaterialModes.Map( rm ) )
						{
							if ( cat is "parallax" or "interier" )
								Assert.Equal( Gen3MaterialMatch.Native, match );
						}
						decalParallaxOrInteriorPreplaced += preplacedDecalCounts.GetValueOrDefault( (tag.Id, i) );
					}
					continue;
				}

				if ( !ShaderTag.IsRenderMethod( tag ) || cls == "prt3" )
					continue;

				var shader = ShaderTag.Get( tag );
				if ( shader?.Definition is null )
					continue;

				var wet = shader.Option( "wetness" );
				if ( wet is not null )
				{
					if ( wet is "ripples" or "flood" )
					{
						ripplesTags++;
						hasRipplesTag = true;
						Assert.Equal( 2, Gen3MaterialModes.WetnessMode( shader.Kind, wet ) );
					}
					foreach ( var (cat, opt, match) in Gen3MaterialModes.Map( shader ) )
					{
						if ( cat == "wetness" )
							Assert.Equal( Gen3MaterialMatch.Native, match );
					}
				}

				if ( shader.Option( "self_illumination" ) == "window_room" )
				{
					windowRoomTags++;
					if ( shader.Template is not null )
						windowRoomTemplates.Add( shader.Template.Path );
					Assert.Equal( 0, Gen3MaterialModes.SelfIllumMode( "window_room" ) );
					foreach ( var (cat, opt, match) in Gen3MaterialModes.Map( shader ) )
					{
						if ( cat == "self_illumination" )
							Assert.Equal( Gen3MaterialMatch.Native, match );
					}
				}

				var bump = shader.Option( "bump_mapping" );
				if ( bump is "standard_wrinkle" or "detail_wrinkle" )
				{
					wrinkleTags++;
					if ( modeMaterialRefs.TryGetValue( tag.Id, out var modes ) && modes.Any( placedModels.Contains ) )
						wrinklePlaced++;
				}
			}

			if ( hasRipplesTag )
			{
				var noise = cache.Tags.FirstOrDefault( t => t.Address != 0 && t.Class.ToString() == "bitm" && string.Equals( t.Path, @"rasterizer\rain\rain_noise_boundary", StringComparison.OrdinalIgnoreCase ) );
				Assert.NotNull( noise );
			}
		}

		output.WriteLine( $"Reach maps={mapsChecked} ripples={ripplesTags} window_room={windowRoomTags} ({windowRoomTemplates.Count} templates) wrinkle={wrinkleTags} (placed={wrinklePlaced}) decal_par_int_preplaced={decalParallaxOrInteriorPreplaced} wetnBsps={wetnBsps} (mixed={wetnMixedBsps}) rainMaps={rainMapsWithRipples}" );

		Assert.Equal( 42, mapsChecked );
		Assert.Equal( 127, windowRoomTags );
		Assert.Equal( 11, windowRoomTemplates.Count );
		Assert.Equal( 26, wrinkleTags );
		Assert.Equal( 0, wrinklePlaced );
		Assert.True( ripplesTags > 250, $"expected >250 ripples shaders, got {ripplesTags}" );
		Assert.True( decalParallaxOrInteriorPreplaced > 1000, $"expected >1000 preplaced parallax/interior decals, got {decalParallaxOrInteriorPreplaced}" );
		Assert.True( wetnBsps > 0, "expected wetn BSP tags on raining Reach maps" );
		Assert.True( wetnMixedBsps > 0, "expected wetn BSP tags with both exposed and sheltered vertices" );
		Assert.Equal( 6, rainMapsWithRipples );
	}
}
