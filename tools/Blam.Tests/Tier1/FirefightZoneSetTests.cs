using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Blam.Halo3;
using Blam.Halo3.Tags;
using Blam.Tests.Support;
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
		var inBsp3 = new SoundSceneryPlacement( 0, null, Flags: 0, Vector3.Zero, 0, 0, [], BspMask: 1 << 3 );
		var unmasked = new SoundSceneryPlacement( 1, null, Flags: 0, Vector3.Zero, 0, 0, [], BspMask: 0 );
		var reachNotHard = new SoundSceneryPlacement( 2, null, Flags: 0x08, Vector3.Zero, 0, 0, [], NeverPlacedMask: 0x40 );
		var reachNever = new SoundSceneryPlacement( 3, null, Flags: 0x40, Vector3.Zero, 0, 0, [], NeverPlacedMask: 0x40 );
		var h3Never = new SoundSceneryPlacement( 4, null, Flags: 0x08, Vector3.Zero, 0, 0, [] );

		Assert.True( inBsp3.InAnyBsp( [3, 8] ) );
		Assert.False( inBsp3.InAnyBsp( [7, 8] ) );
		Assert.True( unmasked.InAnyBsp( [7, 8] ) );
		Assert.True( reachNotHard.IsPlaced );
		Assert.False( reachNever.IsPlaced );
		Assert.False( h3Never.IsPlaced );
	}

	[Fact]
	public void Gen3GameOffsetsConfigureEditorFoldersWithoutPublicSnapshotProperties()
	{
		Assert.Equal( 0x614, Gen3Game.Halo3.Offsets.Scenario.EditorFolders );
		Assert.Equal( 0x42, Gen3Game.Halo3.Offsets.Scenario.PlacementEditorFolder );

		Assert.Equal( 0x654, Gen3Game.Halo3Odst.Offsets.Scenario.EditorFolders );
		Assert.Equal( 0x42, Gen3Game.Halo3Odst.Offsets.Scenario.PlacementEditorFolder );

		Assert.Equal( 0x664, Gen3Game.HaloReach.Offsets.Scenario.EditorFolders );
		Assert.Equal( 0x44, Gen3Game.HaloReach.Offsets.Scenario.PlacementEditorFolder );

		// Guard against adding public properties to snapshotted tag readers.
		Assert.Null( typeof( ScenarioTag ).GetProperty( "EditorFolders" ) );
		Assert.Null( typeof( ScenarioTag ).GetProperty( "DeviceGroupNames" ) );
		Assert.Null( typeof( ScenarioPlacement ).GetProperty( "EditorFolder" ) );
		Assert.Null( typeof( ScenarioPlacement ).GetProperty( "DevicePositionGroup" ) );
		Assert.Null( typeof( ScenarioPlacement ).GetProperty( "DeviceReversed" ) );
	}

	[Fact]
	public void SurvivalDressingReplaysOdstInitHelperGlobalsAndSequentialOrder()
	{
		var b = new ScriptBuilder();
		b.Global( "folder_survival_scenery", 32, b.Named( 32, "sc_survival" ) );
		b.Global( "folder_survival_crates", 32, b.Named( 32, "cr_survival" ) );
		b.Global( "folder_survival_scenery_boons", 32, b.Named( 32, "sc_survival_boons" ) );

		b.Script( "survival_mode", ScenarioScripts.ScriptType.Dormant, b.Begin(
			b.Do( "object_create_folder_anew", b.GlobalRef( "folder_survival_scenery" ) ),
			b.Do( "object_create_folder_anew", b.GlobalRef( "folder_survival_crates" ) ),
			b.Do( "if", b.Call( "survival_mode_scenario_boons_enable", Hs.Boolean ),
				b.Do( "object_create_folder_anew", b.GlobalRef( "folder_survival_scenery_boons" ) ) ),
			b.Do( "sleep_until", b.Begin( b.Do( "object_destroy_folder", b.Named( 32, "sc_survival" ) ), b.Bool( false ) ), b.Short( 1 ) ) ) );

		// Arena A: destroys sc_bsp_050 then re-creates pod_dare (which sits inside sc_bsp_050), sets device group to 0.
		b.Script( "init_a", ScenarioScripts.ScriptType.Static, b.Begin(
			b.Do( "object_destroy_folder", b.Named( 32, "sc_bsp_050" ) ),
			b.Do( "object_create_anew", b.Named( Hs.Object, "pod_dare" ) ),
			b.Do( "device_group_set_immediate", b.Named( 32, "dg_power_door_open_07" ), b.Real( 0f ) ) ) );

		b.Script( "mode_a", ScenarioScripts.ScriptType.Dormant, b.Begin(
			b.Do( "switch_zone_set", b.Named( 32, "set_survival_a" ) ),
			b.Do( "init_a" ),
			b.Do( "wake", b.Named( 32, "survival_mode" ) ) ) );

		// Arena B: overrides globals to *_b, destroys sp_lobby_* substring, sets elevator position.
		b.Script( "mode_b", ScenarioScripts.ScriptType.Dormant, b.Begin(
			b.Do( "switch_zone_set", b.Named( 32, "set_survival_b" ) ),
			b.Do( "device_set_position_immediate", b.Named( Hs.Object, "dm_elev_01" ), b.Real( 0.31f ) ),
			b.Do( "object_destroy_containing", b.Str( "sp_lobby_" ) ),
			b.Do( "if", b.Call( "survival_mode_is_vanilla_variant", Hs.Boolean ),
				b.Begin( b.Do( "object_create", b.Named( Hs.Object, "dm_side_elev_door_01" ) ) ) ),
			b.Do( "set", b.GlobalRef( "folder_survival_scenery" ), b.Named( 32, "sc_survival_b" ) ),
			b.Do( "set", b.GlobalRef( "folder_survival_crates" ), b.Named( 32, "cr_survival_b" ) ),
			b.Do( "set", b.GlobalRef( "folder_survival_scenery_boons" ), b.Named( 32, "sc_survival_b_boons" ) ),
			b.Do( "wake", b.Named( 32, "survival_mode" ) ) ) );

		var scripts = b.Build();

		var dressingA = SurvivalDressing.FromScripts( scripts, "set_survival_a" );
		Assert.NotNull( dressingA );
		// Destroyed folder removes automatic campaign prop, but later object_create_anew revives pod_dare.
		Assert.False( dressingA.IsPlaced( false, false, "campaign_prop", f => f == "sc_bsp_050" ) );
		Assert.True( dressingA.IsPlaced( false, true, "pod_dare", f => f == "sc_bsp_050" ) );
		// Armory rack in boons folder is spawned; sleep_until destroy is ignored; NeverPlaced stays false.
		Assert.True( dressingA.IsPlaced( false, true, null, f => f == "sc_survival_boons" ) );
		Assert.True( dressingA.IsPlaced( false, true, null, f => f == "sc_survival" ) );
		Assert.False( dressingA.IsPlaced( true, true, null, f => f == "sc_survival" ) );
		Assert.Equal( 0f, dressingA.DeviceGroupPositions["dg_power_door_open_07"] );

		var dressingB = SurvivalDressing.FromScripts( scripts, "set_survival_b" );
		Assert.NotNull( dressingB );
		Assert.True( dressingB.IsPlaced( false, true, null, f => f == "sc_survival_b" ) );
		Assert.False( dressingB.IsPlaced( false, true, null, f => f == "sc_survival" ) );
		Assert.True( dressingB.IsPlaced( false, true, "dm_side_elev_door_01", _ => false ) );
		Assert.False( dressingB.IsPlaced( false, false, "sp_lobby_crate_01", _ => false ) );
		Assert.Equal( 0.31f, dressingB.DevicePositions["dm_elev_01"] );
	}

	[Fact]
	public void SurvivalDressingHandlesLargeBeginBlocksAndReachAmmoCrates()
	{
		var b = new ScriptBuilder();
		b.Global( "folder_survival_scenery", 32, b.Named( 32, "sc_survival" ) );
		b.Global( "obj_ammo_crate0", Hs.Object, b.Named( Hs.Object, "ammo_crate0" ) );

		b.Script( "survival_ammo_crate_create", ScenarioScripts.ScriptType.Dormant, b.Begin(
			b.Do( "if", b.Call( "survival_mode_ammo_crates_enable", Hs.Boolean ),
				b.Begin( b.Do( "object_create_anew", b.GlobalRef( "obj_ammo_crate0" ) ) ) ) ) );

		b.Script( "survival_mode_generator_defense", ScenarioScripts.ScriptType.Dormant, b.Begin(
			b.Do( "object_create_anew", b.Named( Hs.Object, "generator0" ) ) ) );

		b.Script( "survival_mode", ScenarioScripts.ScriptType.Dormant, b.Begin(
			b.Do( "wake", b.Named( 32, "survival_ammo_crate_create" ) ),
			b.Do( "if", b.Call( ">", Hs.Boolean, b.Call( "survival_mode_generator_count", Hs.Short ), b.Short( 0 ) ),
				b.Do( "wake", b.Named( 32, "survival_mode_generator_defense" ) ) ),
			b.Do( "object_create_folder_anew", b.GlobalRef( "folder_survival_scenery" ) ) ) );

		// Pad begin past 70 statements (mirroring l200's 99-statement start_survival_a).
		var statements = new List<uint> { b.Do( "switch_zone_set", b.Named( 32, "set_firefight" ) ) };
		for ( var i = 0; i < 70; i++ )
			statements.Add( b.Do( "sleep", b.Short( 1 ) ) );
		statements.Add( b.Do( "object_destroy_folder", b.Named( 32, "cr_survival_destroy" ) ) );
		statements.Add( b.Do( "wake", b.Named( 32, "survival_mode" ) ) );
		b.Script( "ff_main", ScenarioScripts.ScriptType.Startup, b.Begin( statements.ToArray() ) );

		var dressing = SurvivalDressing.FromScripts( b.Build(), "set_firefight" );
		Assert.NotNull( dressing );
		Assert.False( dressing.IsPlaced( false, false, null, f => f == "cr_survival_destroy" ) );
		Assert.True( dressing.IsPlaced( false, true, null, f => f == "sc_survival" ) );
		Assert.True( dressing.IsPlaced( false, true, "ammo_crate0", _ => false ) );
		// Generator defense branch must not run in standard Firefight scenes.
		Assert.False( dressing.IsPlaced( false, true, "generator0", _ => false ) );
	}
}
