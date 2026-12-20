using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Blam.Halo3;
using Blam.Halo3.Tags;
using Xunit;

namespace Blam.Tests.Tier1;

// Tier 1 tests for ODST and Reach Firefight zone-set scenes and player start selection.
public sealed class FirefightZoneSetTests
{
	[Fact]
	public void OdstFirefightTableListsTenShippingArenasOnly()
	{
		var arenas = ZoneSetScene.Halo3OdstFirefight;
		Assert.Equal( 10, arenas.Count );
		Assert.Equal( 10, arenas.Select( a => a.SceneKey ).Distinct( StringComparer.OrdinalIgnoreCase ).Count() );
		Assert.DoesNotContain( arenas, a => a.Matches( "sc150" ) );
		Assert.Equal( 1, arenas.Count( a => a.Matches( "L200" ) ) );
		Assert.Equal( 2, arenas.Count( a => a.Matches( "h100" ) ) );
		Assert.Equal( 2, arenas.Count( a => a.Matches( "sc130" ) ) );
	}

	[Fact]
	public void Gen3GameOffsetsConfigureInsertionPointsAndSurvivalTypes()
	{
		Assert.False( Gen3Game.Halo3.Offsets.Scenario.PlayerStartingLocationIsInsertionPoint );
		Assert.False( Gen3Game.Halo3.Offsets.Scenario.PlayerStartingLocationHasSurvivalType );

		Assert.True( Gen3Game.Halo3Odst.Offsets.Scenario.PlayerStartingLocationIsInsertionPoint );
		Assert.True( Gen3Game.Halo3Odst.Offsets.Scenario.PlayerStartingLocationHasSurvivalType );

		Assert.True( Gen3Game.HaloReach.Offsets.Scenario.PlayerStartingLocationIsInsertionPoint );
		Assert.False( Gen3Game.HaloReach.Offsets.Scenario.PlayerStartingLocationHasSurvivalType );
	}

	[Fact]
	public void Halo3CampaignFiltersStartsByShownBspBit()
	{
		var starts = new List<PlayerStartingLocation>
		{
			new( new Vector3( 1, 0, 0 ), 0f, 0f, Bsp: 0, CampaignPlayerType: 0 ),
			new( new Vector3( 2, 0, 0 ), 0f, 0f, Bsp: 2, CampaignPlayerType: 0 ),
			new( new Vector3( 3, 0, 0 ), 0f, 0f, Bsp: 3, CampaignPlayerType: 1 ),
		};

		var result = ScenarioPlan.FilterPlayerStarts( starts, shownBsps: 0b0101, zoneSet: null,
			isInsertionPoint: false, hasSurvivalType: false, isSurvivalScenario: false );

		Assert.Equal( 2, result.Count );
		Assert.Equal( new Vector3( 1, 0, 0 ), result[0].Position );
		Assert.Equal( new Vector3( 2, 0, 0 ), result[1].Position );
	}

	[Fact]
	public void OdstSeparatesCampaignAndFirefightInsertionPointStarts()
	{
		// Mirrors h100: campaign starts at insertion 0 (type 0), Crater Night at 7 (type 1), Rally Night at 8 (type 1).
		var starts = new List<PlayerStartingLocation>
		{
			new( new Vector3( 10, 0, 0 ), 0f, 0f, Bsp: 0, CampaignPlayerType: 0 ),
			new( new Vector3( 20, 0, 0 ), 0f, 0f, Bsp: 7, CampaignPlayerType: 1 ),
			new( new Vector3( 30, 0, 0 ), 0f, 0f, Bsp: 8, CampaignPlayerType: 1 ),
		};

		// Whole-map campaign load keeps only campaign starts even when bits 7 and 8 are set in shownBsps.
		var campaign = ScenarioPlan.FilterPlayerStarts( starts, shownBsps: 0x07FF, zoneSet: null,
			isInsertionPoint: true, hasSurvivalType: true, isSurvivalScenario: false );
		Assert.Single( campaign );
		Assert.Equal( new Vector3( 10, 0, 0 ), campaign[0].Position );

		// Crater Night (mask 0x108 has bit 8 set and bit 7 clear) must keep slot 7, not slot 8.
		var craterNight = new ZoneSetScene( "h100", "ff_crater_night", "set_survival_a", 7 );
		var craterSpawns = ScenarioPlan.FilterPlayerStarts( starts, shownBsps: 0x0108, zoneSet: craterNight,
			isInsertionPoint: true, hasSurvivalType: true, isSurvivalScenario: false );
		Assert.Single( craterSpawns );
		Assert.Equal( new Vector3( 20, 0, 0 ), craterSpawns[0].Position );

		// Rally Night (mask 0x180) keeps only slot 8.
		var rallyNight = new ZoneSetScene( "h100", "ff_rally_point_night", "set_survival_b", 8 );
		var rallySpawns = ScenarioPlan.FilterPlayerStarts( starts, shownBsps: 0x0180, zoneSet: rallyNight,
			isInsertionPoint: true, hasSurvivalType: true, isSurvivalScenario: false );
		Assert.Single( rallySpawns );
		Assert.Equal( new Vector3( 30, 0, 0 ), rallySpawns[0].Position );
	}

	[Fact]
	public void ReachFirefightSkipsDummyOriginAndOrdersSpartansFirst()
	{
		// Mirrors ff_unearthed: start[0] is a dummy flags==0 origin start, followed by Elite (2) and Spartan (1) starts.
		var starts = new List<PlayerStartingLocation>
		{
			new( Vector3.Zero, 0f, 0f, Bsp: 0, CampaignPlayerType: 0 ),
			new( new Vector3( 5, 0, 0 ), 1f, 0f, Bsp: 0, CampaignPlayerType: 2 ),
			new( new Vector3( 9, 0, 0 ), 2f, 0f, Bsp: 0, CampaignPlayerType: 1 ),
		};

		var result = ScenarioPlan.FilterPlayerStarts( starts, shownBsps: 0x1, zoneSet: null,
			isInsertionPoint: true, hasSurvivalType: false, isSurvivalScenario: true );

		Assert.Equal( 2, result.Count );
		Assert.Equal( new Vector3( 9, 0, 0 ), result[0].Position );
		Assert.True( result[0].Initial );
		Assert.Equal( new Vector3( 5, 0, 0 ), result[1].Position );
		Assert.False( result[1].Initial );
	}

	[Fact]
	public void SoundSceneryRespectsBspMaskAndGameNeverPlacedBit()
	{
		var inBsp3 = new SoundSceneryPlacement( 0, null, Flags: 0, Vector3.Zero, 0, 0, [] ) { BspMask = 1 << 3 };
		var unmasked = new SoundSceneryPlacement( 1, null, Flags: 0, Vector3.Zero, 0, 0, [] ) { BspMask = 0 };
		var reachNotHard = new SoundSceneryPlacement( 2, null, Flags: 0x08, Vector3.Zero, 0, 0, [] ) { NeverPlacedMask = 0x40 };
		var reachNever = new SoundSceneryPlacement( 3, null, Flags: 0x40, Vector3.Zero, 0, 0, [] ) { NeverPlacedMask = 0x40 };
		var h3Never = new SoundSceneryPlacement( 4, null, Flags: 0x08, Vector3.Zero, 0, 0, [] );

		Assert.True( inBsp3.InBsps( 0x108u ) );
		Assert.False( inBsp3.InBsps( 0x180u ) );
		Assert.True( unmasked.InBsps( 0x180u ) );
		Assert.True( reachNotHard.IsPlaced );
		Assert.False( reachNever.IsPlaced );
		Assert.False( h3Never.IsPlaced );
	}
}
