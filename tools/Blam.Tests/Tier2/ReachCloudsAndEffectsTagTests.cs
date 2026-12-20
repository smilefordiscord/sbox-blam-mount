using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Blam.Gen3;
using Blam.Gen3.Tags;
using Blam.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace Blam.Tests.Tier2;

[Trait( "Category", "Mcc" ), Collection( Tier2Settings.Collection )]
public sealed class ReachCloudsAndEffectsTagTests( ITestOutputHelper output )
{
	static IEnumerable<string> ReachMaps()
	{
		Tier2Settings.SkipUnlessEnabled();
		var dir = Mcc.MapsDirectory( "haloreach" );
		Skip.If( dir is null, "Halo: Reach isn't installed" );
		foreach ( var path in Directory.EnumerateFiles( dir, "*.map" ).Order( StringComparer.OrdinalIgnoreCase ) )
		{
			var name = Path.GetFileNameWithoutExtension( path );
			if ( name.StartsWith( "forge_halo -", StringComparison.OrdinalIgnoreCase ) || name is "shared" or "campaign" or "mainmenu" )
				continue;
			yield return path;
		}
	}

	[SkippableFact]
	public void ReachScrollingCloudsAndEffectPartsValidateAcrossAllMaps()
	{
		var cloudMaps = new List<string>();
		var rwrdTags = 0;
		var shitTags = 0;
		var rwrdParts = 0;
		var shitParts = 0;
		var rwrdMaps = 0;
		var shitMaps = 0;

		using var store = new ResourceStore();
		foreach ( var path in ReachMaps() )
		{
			using var cache = CacheFile.Open( path, Gen3Game.HaloReach, store );
			if ( !cache.HasTags || cache.Scenario is null )
				continue;

			var mapName = Path.GetFileNameWithoutExtension( path );
			var scenario = new ScenarioTag( cache.Scenario );
			foreach ( var sky in scenario.Skies )
			{
				if ( sky.Clouds() is not { } clouds )
					continue;
				var texPath = clouds.Texture is { Address: not 0 } t ? t.Path : "(null)";
				cloudMaps.Add( $"{mapName}: scale={clouds.Scale} speed={clouds.Speed} dir={clouds.Direction} tex={texPath}" );
				Assert.True( float.IsFinite( clouds.Scale ) && clouds.Scale > 0f );
				Assert.True( float.IsFinite( clouds.Speed ) && clouds.Speed >= 0f );
				Assert.True( float.IsFinite( clouds.Direction ) );
				if ( clouds.Texture is { Address: not 0 } bmTag )
				{
					var bm = new BitmapTag( bmTag );
					Assert.NotEmpty( bm.Images );
					Assert.Equal( 512, bm.Images[0].Width );
					Assert.Equal( 512, bm.Images[0].Height );
				}
			}

			var mapRwrdTags = 0;
			foreach ( var tag in cache.TagsOf( "rwrd" ) )
			{
				var r = new WaterRippleTag( tag );
				Assert.True( float.IsFinite( r.Radius ) && r.Radius >= 0f );
				Assert.True( float.IsFinite( r.Amplitude ) && r.Amplitude >= 0f );
				Assert.True( float.IsFinite( r.SpreadSpeed ) && r.SpreadSpeed >= 0f );
				Assert.True( float.IsFinite( r.DurationMin ) && float.IsFinite( r.DurationMax ) );
				Assert.InRange( r.RiseFunction, 0, 7 );
				Assert.InRange( r.DescendFunction, 0, 7 );
				Assert.InRange( r.PatternFunction, 0, 7 );
				Assert.InRange( r.FoamFunction, 0, 7 );
				Assert.True( float.IsFinite( r.EvaluateHeight( 0.5f, MathF.Min( 2f, r.Amplitude * 10f ) ) ) );
				Assert.True( float.IsFinite( r.EvaluatePattern( 0.5f ) ) );
				Assert.True( float.IsFinite( r.EvaluateFoam( 0.5f ) ) );
				mapRwrdTags++;
			}
			rwrdTags += mapRwrdTags;

			var mapShitTags = 0;
			foreach ( var tag in cache.TagsOf( "shit" ) )
			{
				var s = new ShieldImpactTag( tag );
				Assert.True( float.IsFinite( s.TilingScale ) && float.IsFinite( s.ScrollSpeed ) );
				Assert.True( float.IsFinite( s.EdgeScales.X ) && float.IsFinite( s.EdgeOffsets.X ) );
				Assert.True( float.IsFinite( s.PlasmaScales.X ) && float.IsFinite( s.DepthFadeParams.X ) );
				Assert.True( float.IsFinite( s.EdgeGlowColor.EvaluateColor( 0.5f ).X ) );
				Assert.True( float.IsFinite( s.EdgeGlowIntensity.EvaluateScalar( 0.5f ) ) );
				Assert.True( float.IsFinite( s.PlasmaCenterColor.EvaluateColor( 0.5f ).X ) );
				Assert.True( float.IsFinite( s.PlasmaCenterIntensity.EvaluateScalar( 0.5f ) ) );
				Assert.True( float.IsFinite( s.PlasmaEdgeColor.EvaluateColor( 0.5f ).X ) );
				Assert.True( float.IsFinite( s.PlasmaEdgeIntensity.EvaluateScalar( 0.5f ) ) );
				Assert.True( float.IsFinite( s.ExtrusionAmount.EvaluateScalar( 0.5f ) ) );
				Assert.True( float.IsFinite( s.OscillationAmplitude.EvaluateScalar( 0.5f ) ) );
				Assert.True( float.IsFinite( s.HitColor.EvaluateColor( 0.5f ).X ) );
				Assert.True( float.IsFinite( s.HitRadius.EvaluateScalar( 0.5f ) ) );
				mapShitTags++;
			}
			shitTags += mapShitTags;

			var mapRwrdParts = 0;
			var mapShitParts = 0;
			foreach ( var effTag in cache.TagsOf( "effe" ) )
			{
				var eff = new EffectTag( effTag );
				foreach ( var ev in eff.Events )
				{
					foreach ( var part in ev.Parts )
					{
						if ( WaterRippleTag.IsWaterRipple( part.Type ) )
							mapRwrdParts++;
						else if ( ShieldImpactTag.IsShieldImpact( part.Type ) )
							mapShitParts++;
					}
				}
			}
			rwrdParts += mapRwrdParts;
			shitParts += mapShitParts;
			if ( mapRwrdParts > 0 ) rwrdMaps++;
			if ( mapShitParts > 0 ) shitMaps++;
		}

		output.WriteLine( $"Cloud maps ({cloudMaps.Count}):" );
		foreach ( var line in cloudMaps )
			output.WriteLine( "  " + line );
		output.WriteLine( $"rwrd: {rwrdTags} tags, {rwrdParts} effect parts across {rwrdMaps} maps" );
		output.WriteLine( $"shit: {shitTags} tags, {shitParts} effect parts across {shitMaps} maps" );

		Assert.Equal( 6, cloudMaps.Count );
		Assert.Equal( 1209, rwrdParts );
		Assert.Equal( 1088, shitParts );
	}
}
