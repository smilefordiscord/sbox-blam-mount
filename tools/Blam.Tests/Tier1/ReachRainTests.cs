using System;
using System.Collections.Generic;
using System.Numerics;
using Blam;
using Blam.Gen3;
using Blam.Gen3.Tags;
using Blam.Tests.Support;
using Xunit;
using Kind = Blam.Gen3.Tags.ScenarioScripts.ScriptType;

namespace Blam.Tests.Tier1;

public sealed class ReachRainTests
{
	[Fact]
	public void ScriptsExtractWeatherAnimateAndForceStateNames()
	{
		var b = new ScriptBuilder();
		b.Script( "rain_ctrl", Kind.Dormant, b.Begin(
			b.Do( "weather_animate_force", b.Named( 11, "off" ), b.Real( 1f ), b.Real( 0f ) ),
			b.Do( "weather_animate", b.Named( 11, "light_rain" ), b.Real( 0.5f ), b.Real( 5f ) ),
			b.Do( "weather_animate_force", b.Named( 11, "heavy_rain" ), b.Real( 1f ), b.Real( 3f ) ),
			b.Do( "sleep", b.Short( 30 ) ) ) );

		var states = b.Build().WeatherStates();
		Assert.Equal( 3, states.Count );
		Assert.Contains( "off", states );
		Assert.Contains( "light_rain", states );
		Assert.Contains( "heavy_rain", states );
	}

	[Fact]
	public void SelectDefaultPicksScriptActivatedRainAndSkipsDryStates()
	{
		var rainClass = new TagClass( "rain" );
		var light = new TagEntry( null, 0, 1, rainClass, default, default, "light_rain", 0 );
		var dry = new TagEntry( null, 1, 2, rainClass, default, default, "no_rain", 0 );
		var heavy = new TagEntry( null, 2, 3, rainClass, default, default, "heavy_rain", 0 );
		var hasDrops = ( TagEntry t ) => t.Id != dry.Id;

		// m70_bonus: palette has off, light_rain, no_rain, heavy_rain; scripts only activate no_rain and heavy_rain.
		RainPaletteEntry[] bonusPalette =
		[
			new( "off", null ),
			new( "light_rain", light ),
			new( "no_rain", dry ),
			new( "heavy_rain", heavy ),
		];
		var bonusPicked = RainTag.SelectDefault( bonusPalette, new HashSet<string>( StringComparer.OrdinalIgnoreCase ) { "no_rain", "heavy_rain", "off" }, hasDrops );
		Assert.Same( heavy, bonusPicked );

		// ff30_waterfront: palette[0] is light_rain, but startup script only forces off.
		RainPaletteEntry[] waterfrontPalette =
		[
			new( "light_rain", light ),
			new( "off", null ),
		];
		var waterfrontPicked = RainTag.SelectDefault( waterfrontPalette, new HashSet<string>( StringComparer.OrdinalIgnoreCase ) { "off" }, hasDrops );
		Assert.Null( waterfrontPicked );

		// ff10_prototype / m05: palette[0] is off (null) and scripts make no weather_animate* calls.
		var prototypePicked = RainTag.SelectDefault( bonusPalette, new HashSet<string>( StringComparer.OrdinalIgnoreCase ), hasDrops );
		Assert.Null( prototypePicked );

		// No script calls and palette[0] is a raining tag: falls back to palette[0].
		var fallbackPicked = RainTag.SelectDefault( waterfrontPalette, new HashSet<string>( StringComparer.OrdinalIgnoreCase ), hasDrops );
		Assert.Same( light, fallbackPicked );
	}

	[Fact]
	public void RainBlockersCeilingAtHandlesAxisAlignedTiltedAndTransformedMeshes()
	{
		Assert.Equal( float.NegativeInfinity, RainBlockers.Empty.CeilingAt( 0f, 0f ) );

		// Sloped roof quad in local space: x in [0, 4], y in [0, 4], z = 2 + 0.5 * x.
		Vector3[] localQuad =
		[
			new( 0, 0, 2 ), new( 4, 0, 4 ), new( 4, 4, 4 ),
			new( 0, 0, 2 ), new( 4, 4, 4 ), new( 0, 4, 2 ),
		];

		// Scaled 2x, rotated +90 deg around Z (forward=+Y, left=-X, up=+Z), translated to (10, 20, 5).
		// Local (lx, ly, lz) -> World (10 - 2*ly, 20 + 2*lx, 5 + 2*lz).
		var localToWorld = new Matrix4x4(
			0, 2, 0, 0,
			-2, 0, 0, 0,
			0, 0, 2, 0,
			10, 20, 5, 1 );
		var inst = RainBlockers.CreateInstance( "sloped_roof", localQuad, localToWorld );
		Assert.NotNull( inst );

		// Lower flat blocker at z = 6 covering the same world footprint (ensures CeilingAt returns maximum Z).
		Vector3[] lowerFlat =
		[
			new( 2, 20, 6 ), new( 10, 20, 6 ), new( 10, 28, 6 ),
			new( 2, 20, 6 ), new( 10, 28, 6 ), new( 2, 28, 6 ),
		];
		var lower = RainBlockers.CreateInstance( "lower_deck", lowerFlat, Matrix4x4.Identity );
		var blockers = new RainBlockers( [lower, inst] );

		// At local (lx=2, ly=1): world = (8, 24), local z = 3 -> world z = 5 + 2*3 = 11.
		Assert.Equal( 11f, blockers.CeilingAt( 8f, 24f ), precision: 4 );
		// At local (lx=0.5, ly=3): world = (4, 21), local z = 2.25 -> world z = 5 + 4.5 = 9.5.
		Assert.Equal( 9.5f, blockers.CeilingAt( 4f, 21f ), precision: 4 );
		// Outside the transformed XY footprint [2..10] x [20..28].
		Assert.Equal( float.NegativeInfinity, blockers.CeilingAt( 11f, 24f ) );
		Assert.Equal( float.NegativeInfinity, blockers.CeilingAt( 8f, 19f ) );
	}
}
