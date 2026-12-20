using System;
using System.IO;
using System.Linq;
using Blam.Gen3;
using Blam.Gen3.Tags;
using Blam.Tests.Support;
using Blam.Vehicles;
using Xunit;

namespace Blam.Tests.Tier2;

[Trait( "Category", "Mcc" ), Collection( Tier2Settings.Collection )]
public sealed class ReachCompassAndCargoTests
{
	static string ForgeHaloPath()
	{
		Tier2Settings.SkipUnlessEnabled();
		var dir = Mcc.MapsDirectory( "haloreach" );
		Skip.If( dir is null, "Halo: Reach isn't installed" );
		var path = Path.Combine( dir, "forge_halo.map" );
		Skip.IfNot( File.Exists( path ), "forge_halo.map not found" );
		return path;
	}

	[SkippableFact]
	public void ReachCompassWidgetsLoadWithBlendAndWrap()
	{
		var path = ForgeHaloPath();
		using var store = new ResourceStore();
		using var cache = CacheFile.Open( path, Gen3Game.HaloReach, store );
		var data = new WeaponHudData();
		data.Collect( cache );

		var spartan = data.Get( "ui/chud/spartan.chdt" );
		Assert.NotNull( spartan );
		var spartanTop = spartan.Widgets.Where( w => w.Anchor == HudAnchor.TopCenter && w.Input == HudInput.Yaw ).ToArray();
		Assert.Equal( 2, spartanTop.Length );
		Assert.Single( spartanTop, w => w.Additive && w.Wrap && w.ActiveAnim?.Texture.Length >= 2 );
		Assert.Single( spartanTop, w => !w.Additive && w.Wrap && w.ActiveAnim?.Texture.Length >= 2 );

		var spartanBinoculars = spartan.Widgets.Where( w => w.Anchor == HudAnchor.Center && w.Input == HudInput.Yaw && w.Wrap ).ToArray();
		Assert.Single( spartanBinoculars );
		Assert.False( spartanBinoculars[0].Additive );
		Assert.True( spartanBinoculars[0].ActiveAnim?.Texture.Length >= 2 );

		var elite = data.Get( "ui/chud/elite.chdt" );
		Assert.NotNull( elite );
		var eliteTop = Assert.Single( elite.Widgets, w => w.Anchor == HudAnchor.TopCenter && w.Input == HudInput.Yaw );
		Assert.True( eliteTop.Additive );
		Assert.True( eliteTop.Wrap );
		Assert.True( eliteTop.ActiveAnim?.Texture.Length >= 2 );
	}

	[SkippableFact]
	public void PelicanAndPhantomReadUnitOpenAndDoorOverlays()
	{
		var path = ForgeHaloPath();
		using var store = new ResourceStore();
		using var cache = CacheFile.Open( path, Gen3Game.HaloReach, store );

		var pelicanTag = cache.TagsOf( "vehi" ).Single( t => t.Path == @"objects\vehicles\human\pelican\pelican" );
		var pelican = VehicleReader.Read( pelicanTag );
		Assert.NotNull( pelican );
		Assert.Equal( 3f, pelican.UnitOpenTime, 3 );
		Assert.Equal( 3f, pelican.UnitCloseTime, 3 );
		Assert.Equal( 4, pelican.Seats.Count( s => s.CanPlayerEnter && HavokUnitOpen.IsPassengerCargoSeat( s ) ) );
		var pelicanFns = new ObjectFunctionSet( pelicanTag );
		Assert.Contains( pelicanFns.Functions, f => f.Export == "open_close" && f.Import == "unit_open" );
		var pelicanOverlay = Assert.Single( pelican.Overlays, o => o.FrameFunction == "open_close" );
		Assert.Equal( 30, pelicanOverlay.FrameCount );
		Assert.Contains( pelicanOverlay.Tracks, t => t.NodeName == "b_hatch_lower" );
		Assert.Contains( pelicanOverlay.Tracks, t => t.NodeName == "b_hatch_upper" );

		var phantomTag = cache.TagsOf( "vehi" ).Single( t => t.Path == @"objects\vehicles\covenant\phantom\phantom_mp" );
		var phantom = VehicleReader.Read( phantomTag );
		Assert.NotNull( phantom );
		Assert.Equal( 3f, phantom.UnitOpenTime, 3 );
		Assert.Equal( 3f, phantom.UnitCloseTime, 3 );
		Assert.True( phantom.Seats.Count( HavokUnitOpen.IsPassengerCargoSeat ) > 0 );
		var phantomFns = new ObjectFunctionSet( phantomTag );
		Assert.Contains( phantomFns.Functions, f => f.Export == "open" && f.Import == "unit_open" );
		var phantomOverlay = Assert.Single( phantom.Overlays, o => o.FrameFunction == "open" );
		Assert.Equal( 90, phantomOverlay.FrameCount );
		Assert.Contains( phantomOverlay.Tracks, t => t.NodeName == "b_troop_door_left" );
		Assert.Contains( phantomOverlay.Tracks, t => t.NodeName == "b_troop_door_right" );
	}
}
