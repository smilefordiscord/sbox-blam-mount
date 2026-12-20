using System;
using System.Collections.Generic;
using System.Numerics;
using Blam;
using Blam.Gen3;
using Blam.Gen3.Tags;
using Blam.HaloScript;
using Sandbox.Mounting.Blam.Gen3;
using Xunit;
using Kind = Blam.Gen3.Tags.ScenarioScripts.ScriptType;
using Node = Blam.Gen3.Tags.ScenarioScripts.Node;

namespace Blam.Tests.Tier1;

// Tier 1 tests for Reach scenario features: Sector volumes (prisms and 2D polygon fallback), dense PVS packing, Reach placement flags and Megalo labels, 0xBABA free script slots, and Reach HaloScript value types.
public sealed class ReachScenarioTests
{
	[Fact]
	public void SectorVolumePrismContainsInteriorAndRejectsExterior()
	{
		// Triangular prism over (0,0)-(4,0)-(0,4), z in [2, 6].
		var diag = MathF.Sqrt( 0.5f );
		var prism = new SectorPrism(
			new Vector4( 0, 0, 1, 6 ),
			new Vector4( 0, 0, -1, -2 ),
			new Vector4( -1, 0, 0, 0 ),
			new Vector4( 0, -1, 0, 0 ),
			new Vector4( diag, diag, 0, 4 * diag ) );

		var sector = new SectorVolume( "kill_sector", new Vector3( 0, 0, 2 ), new Vector3( 4, 4, 6 ), [], [prism] );

		Assert.True( sector.IsValid );
		Assert.True( sector.Contains( new Vector3( 1, 1, 4 ) ) );
		Assert.True( sector.Contains( new Vector3( 0, 0, 2 ) ) );
		Assert.False( sector.Contains( new Vector3( 3, 3, 4 ) ) );
		Assert.False( sector.Contains( new Vector3( 1, 1, 1.9f ) ) );
		Assert.False( sector.Contains( new Vector3( 1, 1, 6.1f ) ) );
	}

	[Fact]
	public void SectorPrismFromTriangleBuildsOdstPrismRegardlessOfWinding()
	{
		// ODST 0x50 sector triangle: tilted bottom plane z >= 2 + 0.1*x, top plane z <= 6 + 0.1*x, over triangle (0,0)-(4,0)-(0,4).
		var bottom = new Vector4( -0.1f, 0, 1, 2 );
		var top = new Vector4( -0.1f, 0, 1, 6 );
		var ccw = SectorPrism.FromTriangle( bottom, top, new Vector2( 0, 0 ), new Vector2( 4, 0 ), new Vector2( 0, 4 ) );
		var cw = SectorPrism.FromTriangle( bottom, top, new Vector2( 0, 0 ), new Vector2( 0, 4 ), new Vector2( 4, 0 ) );

		foreach ( var prism in new[] { ccw, cw } )
		{
			Assert.True( prism.Contains( new Vector3( 1, 1, 4 ) ) );
			Assert.True( prism.Contains( new Vector3( 2, 1, 2.25f ) ) );
			Assert.False( prism.Contains( new Vector3( 2, 1, 2.1f ) ) );
			Assert.False( prism.Contains( new Vector3( 2, 1, 6.3f ) ) );
			Assert.False( prism.Contains( new Vector3( 3, 3, 4 ) ) );
		}
	}

	[Fact]
	public void SectorVolumePrismLessFallbackUses2DPolygonAndZBounds()
	{
		// L-shaped concave polygon without pre-triangulated prisms (as the 5 prism-less Reach kill_soft volumes).
		Vector3[] points =
		[
			new( 0, 0, 10 ),
			new( 6, 0, 10 ),
			new( 6, 2, 10 ),
			new( 2, 2, 10 ),
			new( 2, 6, 10 ),
			new( 0, 6, 10 ),
		];
		var sector = new SectorVolume( "kill_soft", new Vector3( 0, 0, 10 ), new Vector3( 6, 6, 12 ), points, [] );

		Assert.True( sector.IsValid );
		Assert.True( sector.Contains( new Vector3( 1, 1, 11 ) ) );
		Assert.True( sector.Contains( new Vector3( 5, 1, 11 ) ) );
		Assert.True( sector.Contains( new Vector3( 1, 5, 11 ) ) );
		// Inside bounding box but inside the concave cutout of the L.
		Assert.False( sector.Contains( new Vector3( 4, 4, 11 ) ) );
		// Outside Z range.
		Assert.False( sector.Contains( new Vector3( 1, 1, 9.5f ) ) );
		Assert.False( sector.Contains( new Vector3( 1, 1, 12.5f ) ) );

		// Feeds KillVolumes and ScenarioTriggerVolume / ZoneSetSwitchEvaluator seamlessly.
		var killBox = KillVolumeBox.FromSector( sector ) with { IsSoftKill = true };
		Assert.True( killBox.IsSector );
		Assert.True( killBox.IsSoftKill );
		var kv = new Blam.Gen3.KillVolumes( [killBox], [], [], abyssZ: -100f );
		Assert.True( kv.IsFatal( new Vector3( 5, 1, 11 ) ) );
		Assert.False( kv.IsFatal( new Vector3( 4, 4, 11 ) ) );

		var tv = new ScenarioTriggerVolume( "zone_set:set_b", -1, -1, "", Vector3.UnitX, Vector3.UnitZ, Vector3.Zero, Vector3.One ) { Sector = sector };
		Assert.True( tv.IsSector );
		Assert.True( tv.Contains( new Vector3( 1, 5, 11 ) ) );
		Assert.False( tv.Contains( new Vector3( 4, 4, 11 ) ) );

		var zoneSets = new[]
		{
			new ScenarioZoneSet( 0, "set_a", 0b01u ),
			new ScenarioZoneSet( 1, "set_b", 0b10u ),
		};
		var switches = new[] { new ZoneSetSwitchVolume( 0, -1, 0, 1, tv ) };
		var evaluator = new ZoneSetSwitchEvaluator( zoneSets, switches, _ => 0b01u );
		Assert.Equal( 0b01u, evaluator.Evaluate( new Vector3( 4, 4, 11 ), 0b11u ) );
		Assert.Equal( 0b10u, evaluator.Evaluate( new Vector3( 1, 5, 11 ), 0b11u ) );
	}

	[Fact]
	public void ZoneSetVisibilityMapsDenseReachBspSlotsByIncludedBspsMask()
	{
		// BspMask = 0b101 (BSP 0 and BSP 2 present; BSP 1 is _hidden and omitted from Sees).
		// Slot 0 = BSP 0 (1 cluster, sees BSP 2 cluster 3); Slot 1 = BSP 2 (4 clusters, sees BSP 0 cluster 0).
		IReadOnlyList<IReadOnlyList<IReadOnlyList<uint[]>>> sees =
		[
			[[[0b1u], [1u << 3]]],
			[
				[[0u], [0u]],
				[[0u], [0u]],
				[[0u], [0u]],
				[[0b1u], [1u << 3]],
			],
		];

		var pvs = new ZoneSetVisibility( 0b101u, sees, denseBsps: true );
		Assert.Equal( 0, pvs.SlotOf( 0 ) );
		Assert.Equal( -1, pvs.SlotOf( 1 ) );
		Assert.Equal( 1, pvs.SlotOf( 2 ) );

		Assert.True( pvs.Visible( 0, 0, 2, 3 ) );
		Assert.False( pvs.Visible( 0, 0, 2, 2 ) );
		Assert.True( pvs.Visible( 2, 3, 0, 0 ) );
		Assert.False( pvs.Visible( 1, 0, 0, 0 ) );
		Assert.False( pvs.Visible( 0, 0, 1, 0 ) );
	}

	[Fact]
	public void ReachPlacementNeverPlacedBitAndMegaloHideFlag()
	{
		var mp = new PlacementMultiplayer( 0, GameEngines.None, 8, 0, 0, 0, 0x04, 0, 0, 0, 0, Vector4.Zero, 1f )
		{
			MegaloLabelValue = "inv_gates",
			LocationNameValue = "gate_alpha",
			HasReachFlags = true,
		};
		Assert.Equal( "inv_gates", mp.MegaloLabel() );
		Assert.Equal( "gate_alpha", mp.LocationName() );
		Assert.True( mp.HideUnlessMegaloRequired() );

		// Halo 3 / ODST MP properties with bit 2 set must not report Reach's Megalo hide flag.
		var h3Mp = new PlacementMultiplayer( 0, GameEngines.Slayer, 8, 0, 0, 0, 0x04, 0, 0, 0, 0, Vector4.Zero, 1f );
		Assert.False( h3Mp.HideUnlessMegaloRequired() );

		// Reach bit 3 (0x08) is NotOnHard, not NeverPlaced; bit 6 (0x40) is NeverPlaced.
		var reachNotHard = new ScenarioPlacement( PlacementKind.Scenery, 0, null, null, 0x08, Vector3.Zero, Vector3.Zero, 1f, 0, 0, 0, 0, null, 0, mp )
		{
			NeverPlacedMask = 0x40,
		};
		var reachNever = reachNotHard with { Flags = 0x40 };
		var h3Never = new ScenarioPlacement( PlacementKind.Scenery, 0, null, null, 0x08, Vector3.Zero, Vector3.Zero, 1f, 0, 0, 0, 0, null, 0, h3Mp );

		Assert.False( reachNotHard.NeverPlaced );
		Assert.True( reachNever.NeverPlaced );
		Assert.True( h3Never.NeverPlaced );
	}

	[Fact]
	public void ReachScriptsSkipBabaFreeSlotsAndTranslateReachTypes()
	{
		// Node 0: free slot (0xBABA), Node 1: "begin" name, Node 2: "sleep" name, Node 3: 30 short, Node 4: call sleep(30), Node 5: call begin(sleep(30)).
		var nodes = new[]
		{
			new Node( 0, 0, ScenarioScripts.FreeSlotFlags, ScenarioScripts.None, "", ScenarioScripts.None ),
			new Node( 0, 0, 0x9, 4u, "begin", 0 ),
			new Node( 0, 0, 0x9, 3u, "sleep", 0 ),
			new Node( 0, ScenarioScripts.Short, 0x9, ScenarioScripts.None, "30", 30u ),
			new Node( 0, 4, 0x8, ScenarioScripts.None, "", 2u ),
			new Node( 0, 4, 0x8, ScenarioScripts.None, "", 1u ),
		};
		// Reach global types: 28 = zone_set, 32 = object_list, 53 = game_difficulty, 71 = object.
		var globals = new List<ScenarioScripts.Global>
		{
			new( "g_zone", 28, ScenarioScripts.None ),
			new( "g_list", 32, ScenarioScripts.None ),
			new( "g_diff", 53, ScenarioScripts.None ),
			new( "g_obj", 71, ScenarioScripts.None ),
		};
		var scripts = new List<ScenarioScripts.Script>
		{
			new( "main", Kind.Startup, 4, 5u, [], [] ),
		};

		var s = new ScenarioScripts( scripts, globals, nodes, isReachTypes: true );
		Assert.Null( s.Get( 0u ) );
		Assert.NotNull( s.Get( 5u ) );
		Assert.Empty( s.AnimatedObjects() );

		var compiled = LevelScriptCompiler.For( s, "reach_test", null );
		try
		{
			Assert.Contains( "HsName g_zone;", compiled.Source );
			Assert.Contains( "HsObjectList g_list;", compiled.Source );
			Assert.Contains( "GameDifficulty g_diff;", compiled.Source );
			Assert.Contains( "HsObject g_obj;", compiled.Source );
			Assert.Contains( "yield return 30;", compiled.Source );
		}
		finally
		{
			compiled.Context.Unload();
		}
	}

	[Fact]
	public void StructureBspAndClusterAtmosphereOffsetsMatchEachGen3Game()
	{
		Assert.Equal( 0xAC, Gen3Game.Halo3.Offsets.StructureBsp.WeatherPolyhedra );
		Assert.Equal( 0xA0, Gen3Game.Halo3Odst.Offsets.StructureBsp.WeatherPolyhedra );
		Assert.Equal( -1, Gen3Game.HaloReach.Offsets.StructureBsp.WeatherPolyhedra );

		Assert.Equal( 0x0, Gen3Game.Halo3.Offsets.StructureBsp.Checksum );
		Assert.Equal( 0x0, Gen3Game.Halo3Odst.Offsets.StructureBsp.Checksum );
		Assert.Equal( 0x30, Gen3Game.HaloReach.Offsets.StructureBsp.Checksum );

		Assert.Equal( (0x40, 0xC4, 0x118), (Gen3Game.Halo3.Offsets.StructureBsp.WorldBounds, Gen3Game.Halo3.Offsets.StructureBsp.Clusters, Gen3Game.Halo3.Offsets.StructureBsp.ClusterSize) );
		Assert.Equal( (0x40, 0xB8, 0x118), (Gen3Game.Halo3Odst.Offsets.StructureBsp.WorldBounds, Gen3Game.Halo3Odst.Offsets.StructureBsp.Clusters, Gen3Game.Halo3Odst.Offsets.StructureBsp.ClusterSize) );
		Assert.Equal( (0xF0, 0x138, 0x8C), (Gen3Game.HaloReach.Offsets.StructureBsp.WorldBounds, Gen3Game.HaloReach.Offsets.StructureBsp.Clusters, Gen3Game.HaloReach.Offsets.StructureBsp.ClusterSize) );

		Assert.Equal( (0x68, 0x50, 0x5C, 0x34), (Gen3Game.Halo3.Offsets.Scenario.ClusterDataSize, Gen3Game.Halo3.Offsets.Scenario.ClusterDataAtmosphere, Gen3Game.Halo3.Offsets.Scenario.ClusterDataCameraFx, Gen3Game.Halo3.Offsets.Scenario.SkyParametersSettings) );
		Assert.Equal( (0x68, 0x50, 0x5C, 0x34), (Gen3Game.Halo3Odst.Offsets.Scenario.ClusterDataSize, Gen3Game.Halo3Odst.Offsets.Scenario.ClusterDataAtmosphere, Gen3Game.Halo3Odst.Offsets.Scenario.ClusterDataCameraFx, Gen3Game.Halo3Odst.Offsets.Scenario.SkyParametersSettings) );
		Assert.Equal( (0x54, 0x30, 0x3C, -1), (Gen3Game.HaloReach.Offsets.Scenario.ClusterDataSize, Gen3Game.HaloReach.Offsets.Scenario.ClusterDataAtmosphere, Gen3Game.HaloReach.Offsets.Scenario.ClusterDataCameraFx, Gen3Game.HaloReach.Offsets.Scenario.SkyParametersSettings) );

		Assert.Equal( (0x6C, 0x6E, 0x70, 0x74), (Gen3Game.Halo3.Offsets.Scenario.PlacementDevicePowerGroup, Gen3Game.Halo3.Offsets.Scenario.PlacementDevicePositionGroup, Gen3Game.Halo3.Offsets.Scenario.PlacementDeviceFlags, Gen3Game.Halo3.Offsets.Scenario.PlacementDeviceSpecificFlags) );
		Assert.Equal( (0x6C, 0x6E, 0x70, 0x74), (Gen3Game.Halo3Odst.Offsets.Scenario.PlacementDevicePowerGroup, Gen3Game.Halo3Odst.Offsets.Scenario.PlacementDevicePositionGroup, Gen3Game.Halo3Odst.Offsets.Scenario.PlacementDeviceFlags, Gen3Game.Halo3Odst.Offsets.Scenario.PlacementDeviceSpecificFlags) );
		Assert.Equal( (0x70, 0x72, 0x74, 0x78), (Gen3Game.HaloReach.Offsets.Scenario.PlacementDevicePowerGroup, Gen3Game.HaloReach.Offsets.Scenario.PlacementDevicePositionGroup, Gen3Game.HaloReach.Offsets.Scenario.PlacementDeviceFlags, Gen3Game.HaloReach.Offsets.Scenario.PlacementDeviceSpecificFlags) );
	}
}
