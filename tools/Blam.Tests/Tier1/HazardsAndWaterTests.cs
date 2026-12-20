using System;
using System.Numerics;
using Blam.Gen3;
using Blam.Gen3.Tags;
using Blam.Tests.Support;
using Xunit;

namespace Blam.Tests.Tier1;

public sealed class HazardsAndWaterTests
{
	[Fact]
	public void KillVolumeBoxAxisAlignedContainsInteriorAndBoundaryOnly()
	{
		var box = KillVolumeBox.Create(
			"kill_pit",
			forward: Vector3.UnitX,
			up: Vector3.UnitZ,
			position: new Vector3( -10f, -20f, -30f ),
			extents: new Vector3( 20f, 40f, 15f ) );

		Assert.True( box.IsValid );
		Assert.True( box.Contains( new Vector3( 0f, 0f, -22f ) ) );
		Assert.True( box.Contains( new Vector3( -10f, -20f, -30f ) ) );
		Assert.True( box.Contains( new Vector3( 10f, 20f, -15f ) ) );

		Assert.False( box.Contains( new Vector3( -10.1f, 0f, -22f ) ) );
		Assert.False( box.Contains( new Vector3( 10.1f, 0f, -22f ) ) );
		Assert.False( box.Contains( new Vector3( 0f, 20.1f, -22f ) ) );
		Assert.False( box.Contains( new Vector3( 0f, 0f, -14.9f ) ) );
		Assert.False( box.Contains( new Vector3( 0f, 0f, -30.1f ) ) );
	}

	[Fact]
	public void KillVolumeBoxOrientedAndTiltedMatchesLocalBasis()
	{
		// Rotated 90 degrees yaw: Forward = +Y, Up = +Z => Left = Cross(+Z, +Y) = -X.
		var rotated = KillVolumeBox.Create(
			"kill_rotated",
			forward: Vector3.UnitY,
			up: Vector3.UnitZ,
			position: new Vector3( 5f, 10f, 0f ),
			extents: new Vector3( 8f, 4f, 6f ) );

		// Along Forward (+Y): 10..18; along Left (-X): 5..1; along Up (+Z): 0..6.
		Assert.True( rotated.Contains( new Vector3( 3f, 14f, 3f ) ) );
		Assert.False( rotated.Contains( new Vector3( 7f, 14f, 3f ) ) );
		Assert.False( rotated.Contains( new Vector3( 3f, 8f, 3f ) ) );

		// Tilted box like Construct's kill_strut0 (Forward = +X, Up = (0, 0.44, 0.9)).
		var tilted = KillVolumeBox.Create(
			"kill_strut0",
			forward: Vector3.UnitX,
			up: new Vector3( 0f, 0.44f, 0.9f ),
			position: new Vector3( 0f, 0f, 0f ),
			extents: new Vector3( 2f, 2f, 4f ) );

		var inside = tilted.Forward * 1f + tilted.Left * 1f + tilted.Up * 2f;
		var outside = tilted.Forward * 1f + tilted.Left * 1f + tilted.Up * 4.5f;
		Assert.True( tilted.Contains( inside ) );
		Assert.False( tilted.Contains( outside ) );
	}

	[Fact]
	public void KillVolumeBoxHandlesDegenerateAxesAndNegativeExtents()
	{
		var degenerate = KillVolumeBox.Create( "empty", Vector3.UnitX, Vector3.UnitZ, Vector3.Zero, new Vector3( 10f, 0f, 5f ) );
		Assert.False( degenerate.IsValid );
		Assert.False( degenerate.Contains( Vector3.Zero ) );

		// Zero axes safely default to canonical orthonormal basis.
		var fallback = KillVolumeBox.Create( "fallback", Vector3.Zero, Vector3.Zero, Vector3.Zero, new Vector3( 4f, 4f, 4f ) );
		Assert.True( fallback.IsValid );
		Assert.True( fallback.Contains( new Vector3( 2f, 2f, 2f ) ) );

		// Negative extents still cover [Position + Extent, Position].
		var negative = KillVolumeBox.Create( "neg", Vector3.UnitX, Vector3.UnitZ, new Vector3( 10f, 10f, 10f ), new Vector3( -5f, -5f, -5f ) );
		Assert.True( negative.Contains( new Vector3( 7f, 7f, 7f ) ) );
		Assert.False( negative.Contains( new Vector3( 11f, 7f, 7f ) ) );
	}

	[Fact]
	public void KillVolumesCombineTriggerBoxesAndAbyssThreshold()
	{
		var pit = KillVolumeBox.Create( "kill_bottom", Vector3.UnitX, Vector3.UnitZ, new Vector3( -10f, -10f, -5f ), new Vector3( 20f, 20f, 4f ) );
		var h1 = new Blam.Halo1.KillVolumes( [pit], abyssZ: -40f );
		var h2 = new Blam.Halo2.KillVolumes( [pit], abyssZ: -40f );
		var h3 = new Blam.Gen3.KillVolumes( [pit], [], [], abyssZ: -40f );

		var safePoint = new Vector3( 0f, 0f, 5f );
		var inPit = new Vector3( 0f, 0f, -3f );
		var belowAbyss = new Vector3( 100f, 100f, -45f );

		Assert.False( h1.IsFatal( safePoint ) );
		Assert.True( h1.IsFatal( inPit ) );
		Assert.True( h1.IsFatal( belowAbyss ) );

		Assert.False( h2.IsFatal( safePoint ) );
		Assert.True( h2.IsFatal( inPit ) );
		Assert.True( h2.IsFatal( belowAbyss ) );

		Assert.False( h3.IsFatal( safePoint ) );
		Assert.True( h3.IsFatal( inPit ) );
		Assert.True( h3.IsFatal( belowAbyss ) );
	}

	// 120_halo: disable_kill_vols turns the Warthog run volumes off at the start, trench_killer turns them back on; 'kill' is a name several volumes share, so the index decides.
	[Fact]
	public void ScriptsNameTheTriggerVolumesTheyTurnOff()
	{
		var volumes = new[] { "kill", "kill", "kill_100_01", "kill_100_02" };
		var b = new ScriptBuilder();
		b.Script( "disable_kill_vols", ScenarioScripts.ScriptType.Dormant, b.Begin(
			b.Do( "kill_volume_disable", b.NamedAt( Hs.TriggerVolume, "kill_100_01", 2 ) ),
			b.Do( "kill_volume_disable", b.NamedAt( Hs.TriggerVolume, "kill", 1 ) ),
			b.Do( "kill_volume_disable", b.Named( Hs.TriggerVolume, "kill_100_02" ) ) ) );
		b.Script( "trench_killer", ScenarioScripts.ScriptType.Dormant, b.Do( "kill_volume_enable", b.NamedAt( Hs.TriggerVolume, "kill_100_01", 2 ) ) );
		var scripts = b.Build();

		Assert.Equal( new[] { 1, 2, 3 }, scripts.TriggerVolumeArguments( "kill_volume_disable", volumes ).Order() );
		Assert.Equal( new[] { 2 }, scripts.TriggerVolumeArguments( "kill_volume_enable", volumes ) );
		Assert.Empty( scripts.TriggerVolumeArguments( "volume_test_players", volumes ) );
	}

	// 030_outskirts: BSPs 0-1, 1-2, 2-3 close seams 0, 1, 2; a seam only one scene BSP closes (120_halo's into a left-out copy) stays shut.
	[Fact]
	public void SeamsTwoSceneBspsCloseAreOpen()
	{
		var shared = StructureSeams.Shared( [[0], [0, 1, 1], [1, 2], [2, 5], [-1]] );
		Assert.Equal( new[] { 0, 1, 2 }, shared.Order() );
		Assert.Empty( StructureSeams.Shared( [[3, 3], [4]] ) );
	}

	[Theory]
	[InlineData( "kill_pit", true )]
	[InlineData( "Kill_Volume_Bottom", true )]
	[InlineData( "bsp_kill_zone_1", true )]
	[InlineData( "death_pit", true )]
	[InlineData( "bottomless_chasm", true )]
	[InlineData( "bsp_switch_0", false )]
	[InlineData( "safe_zone", false )]
	[InlineData( "", false )]
	public void Halo1KillVolumeNameFilter( string name, bool expected )
	{
		Assert.Equal( expected, Blam.Halo1.KillVolumes.IsKillVolumeName( name ) );
	}

	[Fact]
	public void ConvexPlaneBoundsExtractsExactAxisAlignedBox()
	{
		// Box x in [-2, 6], y in [1, 9], z in [-5, 3] defined by n·p <= d.
		Vector4[] planes =
		[
			new( 1f, 0f, 0f, 6f ),
			new( -1f, 0f, 0f, 2f ),
			new( 0f, 1f, 0f, 9f ),
			new( 0f, -1f, 0f, -1f ),
			new( 0f, 0f, 1f, 3f ),
			new( 0f, 0f, -1f, 5f ),
		];

		var vertices = ConvexPlaneBounds.ComputeVertices( planes );
		Assert.Equal( 8, vertices.Count );
		Assert.True( ConvexPlaneBounds.TryComputeBounds( planes, out var min, out var max ) );

		Assert.Equal( -2f, min.X, 3 );
		Assert.Equal( 1f, min.Y, 3 );
		Assert.Equal( -5f, min.Z, 3 );
		Assert.Equal( 6f, max.X, 3 );
		Assert.Equal( 9f, max.Y, 3 );
		Assert.Equal( 3f, max.Z, 3 );
	}

	[Fact]
	public void ConvexPlaneBoundsHandlesRotatedWaterChannel()
	{
		// 45-degree rotated square prism centered at origin, half-width = 1 along rotated axes, z in [-2, 0].
		// Corner reach in X and Y is sqrt(2).
		var s = MathF.Sqrt( 0.5f );
		Vector4[] planes =
		[
			new( s, s, 0f, 1f ),
			new( -s, -s, 0f, 1f ),
			new( -s, s, 0f, 1f ),
			new( s, -s, 0f, 1f ),
			new( 0f, 0f, 1f, 0f ),
			new( 0f, 0f, -1f, 2f ),
		];

		Assert.True( ConvexPlaneBounds.TryComputeBounds( planes, out var min, out var max ) );
		var reach = MathF.Sqrt( 2f );
		Assert.Equal( -reach, min.X, 3 );
		Assert.Equal( -reach, min.Y, 3 );
		Assert.Equal( -2f, min.Z, 3 );
		Assert.Equal( reach, max.X, 3 );
		Assert.Equal( reach, max.Y, 3 );
		Assert.Equal( 0f, max.Z, 3 );
	}

	[Fact]
	public void ConvexPlaneBoundsRejectsOpenOrDegeneratePlaneSets()
	{
		Vector4[] tooFew =
		[
			new( 1f, 0f, 0f, 1f ),
			new( 0f, 1f, 0f, 1f ),
			new( 0f, 0f, 1f, 1f ),
		];
		Assert.False( ConvexPlaneBounds.TryComputeBounds( tooFew, out _, out _ ) );

		// Parallel slabs without closing walls produce no finite vertices.
		Vector4[] parallel =
		[
			new( 0f, 0f, 1f, 1f ),
			new( 0f, 0f, -1f, 1f ),
			new( 0f, 0f, 1f, 2f ),
			new( 0f, 0f, -1f, 2f ),
		];
		Assert.False( ConvexPlaneBounds.TryComputeBounds( parallel, out _, out _ ) );
	}

	[Theory]
	[InlineData( "halo", "metal_thin", "halo_metal_thin_climbable" )]
	[InlineData( "halo", null, "halo_none_climbable" )]
	[InlineData( "halo2", "hard_metal_thin_hum", "halo2_hard_metal_thin_hum_climbable" )]
	[InlineData( "halo2", "", "halo2_none_climbable" )]
	public void ClimbableResourceNameFormatsMaterialAndNone( string prefix, string material, string expected )
	{
		Assert.Equal( expected, ClimbableSurfaces.ClimbableResourceName( prefix, material ) );
	}

	[Theory]
	[InlineData( "halo_metal_thin_climbable", "halo halo_metal_thin metal climbable", true )]
	[InlineData( "halo2_hard_metal_thin_climbable", "halo2 metal climbable", true )]
	[InlineData( "custom_surface", "metal CLIMBABLE", true )]
	[InlineData( "halo2_none_climbable", "", true )]
	[InlineData( "halo_metal_thin", "halo halo_metal_thin metal", false )]
	[InlineData( "halo2_hard_metal", "halo2 metal unclimbable climbable_fake", false )]
	[InlineData( "", "", false )]
	public void ClimbableSurfaceDetectionMatchesTagOrSuffix( string resourceName, string tags, bool expected )
	{
		Assert.Equal( expected, ClimbableSurfaces.IsClimbableSurface( resourceName, tags ) );
	}

	[Fact]
	public void ReachWaterInstanceFogOffsetsSkipLeadingAlpha()
	{
		Assert.Equal( -1, Gen3Game.Halo3.Offsets.Scenario.WaterInstanceFogColor );
		Assert.Equal( -1, Gen3Game.Halo3.Offsets.Scenario.WaterInstanceFogMurkiness );
		Assert.Equal( -1, Gen3Game.Halo3Odst.Offsets.Scenario.WaterInstanceFogColor );
		Assert.Equal( -1, Gen3Game.Halo3Odst.Offsets.Scenario.WaterInstanceFogMurkiness );
		Assert.Equal( 0x14, Gen3Game.HaloReach.Offsets.Scenario.WaterInstanceFogColor );
		Assert.Equal( 0x20, Gen3Game.HaloReach.Offsets.Scenario.WaterInstanceFogMurkiness );
	}

	[Fact]
	public void KillVolumesEvaluateDistinguishesHardSoftAndAbyss()
	{
		var hard = KillVolumeBox.Create( "kill_hard", Vector3.UnitX, Vector3.UnitZ, new Vector3( 0, 0, 0 ), new Vector3( 10, 10, 10 ) );
		var soft = KillVolumeBox.Create( "kill_soft", Vector3.UnitX, Vector3.UnitZ, new Vector3( 5, 0, 0 ), new Vector3( 10, 10, 10 ) ) with { IsSoftKill = true };
		var kv = new Blam.Gen3.KillVolumes( [soft, hard], [], [], abyssZ: -20f );

		Assert.True( kv.HasSoftKillRules() );
		Assert.Equal( KillHazard.None, kv.Evaluate( new Vector3( 20, 5, 5 ) ) );
		Assert.Equal( KillHazard.SoftKill, kv.Evaluate( new Vector3( 12, 5, 5 ) ) );
		// Hard kill overrides overlapping soft kill.
		Assert.Equal( KillHazard.InstantKill, kv.Evaluate( new Vector3( 7, 5, 5 ) ) );
		Assert.Equal( KillHazard.InstantKill, kv.Evaluate( new Vector3( 2, 5, 5 ) ) );
		Assert.Equal( KillHazard.InstantKill, kv.Evaluate( new Vector3( 20, 5, -25 ) ) );
	}

	[Fact]
	public void SafeZonesExemptInteriorAndApplySoftOrHardOutside()
	{
		var softSafe = KillVolumeBox.Create( "safe_soft", Vector3.UnitX, Vector3.UnitZ, new Vector3( 0, 0, 0 ), new Vector3( 20, 20, 20 ) ) with { IsSoftKill = true };
		var hardSafe = KillVolumeBox.Create( "safe_hard", Vector3.UnitX, Vector3.UnitZ, new Vector3( 15, 0, 0 ), new Vector3( 20, 20, 20 ) );
		var innerSoftKill = KillVolumeBox.Create( "kill_ledge", Vector3.UnitX, Vector3.UnitZ, new Vector3( 2, 2, 2 ), new Vector3( 4, 4, 4 ) ) with { IsSoftKill = true };
		var innerHardKill = KillVolumeBox.Create( "kill_pit", Vector3.UnitX, Vector3.UnitZ, new Vector3( 10, 2, 2 ), new Vector3( 4, 4, 4 ) );

		// Soft-safe map (e.g. Reach boneyard / forge_halo): outside safe zone starts soft-kill countdown; explicit kill triggers inside safe zone still fire.
		var softMap = new Blam.Gen3.KillVolumes( [innerSoftKill, innerHardKill], [softSafe], [], abyssZ: -50f );
		Assert.Equal( KillHazard.None, softMap.Evaluate( new Vector3( 1, 1, 1 ) ) );
		Assert.Equal( KillHazard.SoftKill, softMap.Evaluate( new Vector3( 30, 5, 5 ) ) );
		Assert.Equal( KillHazard.SoftKill, softMap.Evaluate( new Vector3( 3, 3, 3 ) ) );
		Assert.Equal( KillHazard.InstantKill, softMap.Evaluate( new Vector3( 11, 3, 3 ) ) );
		// Feet just below the safe-zone floor while chest is still inside stays safe.
		Assert.Equal( KillHazard.None, softMap.Evaluate( new Vector3( 1, 1, -0.2f ), new Vector3( 1, 1, 1f ) ) );
		// Halo 3 mode ignores safe zones completely.
		Assert.Equal( KillHazard.None, softMap.Evaluate( new Vector3( 30, 5, 5 ), checkSafeZones: false ) );

		// Hard-safe map (e.g. Reach 20_sword_slayer / 45_aftship): outside safe zone kills immediately.
		var hardMap = new Blam.Gen3.KillVolumes( [innerSoftKill], [hardSafe], [], abyssZ: -50f );
		Assert.Equal( KillHazard.None, hardMap.Evaluate( new Vector3( 25, 5, 5 ) ) );
		Assert.Equal( KillHazard.InstantKill, hardMap.Evaluate( new Vector3( -5, 5, 5 ) ) );

		// Mixed hard + soft safe zones (Reach dlc_invasion): inside either safe zone is safe; outside both is instant kill.
		var mixedMap = new Blam.Gen3.KillVolumes( [], [softSafe, hardSafe], [], abyssZ: -50f );
		Assert.Equal( KillHazard.None, mixedMap.Evaluate( new Vector3( 5, 5, 5 ) ) );
		Assert.Equal( KillHazard.None, mixedMap.Evaluate( new Vector3( 30, 5, 5 ) ) );
		Assert.Equal( KillHazard.InstantKill, mixedMap.Evaluate( new Vector3( 50, 5, 5 ) ) );
	}

	[Fact]
	public void SoftKillTimerCountsDownPausesFiveSecondsAndRecharges()
	{
		var timer = SoftKillTimer.Create();
		Assert.True( timer.IsFull );
		Assert.False( timer.IsOutOfBounds );
		Assert.Equal( 10, timer.DisplaySeconds );
		Assert.Equal( 0f, timer.EffectStrength );

		// Step out of bounds for 3.2 s: 6.8 s left, CHUD ceiling readout is 7, effect strength is 0.32.
		Assert.False( timer.Step( outOfBounds: true, 3.2f ) );
		Assert.True( timer.IsOutOfBounds );
		Assert.Equal( 6.8f, timer.Remaining, 3 );
		Assert.Equal( 7, timer.DisplaySeconds );
		Assert.Equal( 0.32f, timer.EffectStrength, 3 );

		// Leaving cancels the warning immediately and holds Remaining paused for 5 s.
		Assert.False( timer.Step( outOfBounds: false, 2f ) );
		Assert.False( timer.IsOutOfBounds );
		Assert.Equal( 0f, timer.EffectStrength );
		Assert.Equal( 6.8f, timer.Remaining, 3 );
		Assert.Equal( 3f, timer.GraceRemaining, 3 );

		// Re-entering before the 5 s grace ends resumes from 6.8 s (no reset to 10 s) and resets grace back to 5 s.
		Assert.False( timer.Step( outOfBounds: true, 1.8f ) );
		Assert.Equal( 5.0f, timer.Remaining, 3 );
		Assert.Equal( 5, timer.DisplaySeconds );
		Assert.Equal( 5f, timer.GraceRemaining, 3 );

		// Leaving for 7 s burns the 5 s pause then recharges 2 s at 1x (5.0 -> 7.0).
		Assert.False( timer.Step( outOfBounds: false, 7f ) );
		Assert.Equal( 0f, timer.GraceRemaining, 3 );
		Assert.Equal( 7.0f, timer.Remaining, 3 );
		Assert.False( timer.IsFull );

		// Another 4 s caps cleanly at 10 s.
		Assert.False( timer.Step( outOfBounds: false, 4f ) );
		Assert.Equal( 10f, timer.Remaining, 3 );
		Assert.True( timer.IsFull );

		// Full 10 s out of bounds expires and returns true.
		Assert.False( timer.Step( outOfBounds: true, 9.5f ) );
		Assert.Equal( 1, timer.DisplaySeconds );
		Assert.True( timer.Step( outOfBounds: true, 0.5f ) );
		Assert.True( timer.Expired );
		Assert.Equal( 0, timer.DisplaySeconds );

		timer.Reset();
		Assert.True( timer.IsFull );
	}

	[Fact]
	public void Gen3KillAndSafeTriggerSizesMatchEachGame()
	{
		Assert.Equal( (2, 2), (Gen3Game.Halo3.Offsets.Scenario.KillTriggerSize, Gen3Game.Halo3.Offsets.Scenario.SafeZoneTriggerSize) );
		Assert.Equal( (2, 2), (Gen3Game.Halo3Odst.Offsets.Scenario.KillTriggerSize, Gen3Game.Halo3Odst.Offsets.Scenario.SafeZoneTriggerSize) );
		Assert.Equal( (4, 4), (Gen3Game.HaloReach.Offsets.Scenario.KillTriggerSize, Gen3Game.HaloReach.Offsets.Scenario.SafeZoneTriggerSize) );
	}

	[Fact]
	public void ForgeBoundarySphereContainsInteriorAndExportsTightBounds()
	{
		var sphere = KillVolumeBox.FromBoundary(
			"soft_safe_volume",
			KillVolumeBox.BoundaryShapeSphere,
			position: new Vector3( 10f, -20f, 5f ),
			forward: Vector3.UnitY,
			up: Vector3.UnitZ,
			boundary: new Vector4( 50f, 0f, 0f, 0f ),
			scale: 2f,
			softKill: true );

		Assert.NotNull( sphere );
		Assert.True( sphere.IsValid );
		Assert.True( sphere.IsSoftKill );
		Assert.Equal( new Vector3( -90f, -120f, -95f ), sphere.Position );
		Assert.Equal( new Vector3( 200f, 200f, 200f ), sphere.Extents );

		Assert.True( sphere.Contains( new Vector3( 10f, -20f, 5f ) ) );
		Assert.True( sphere.Contains( new Vector3( 110f, -20f, 5f ) ) );
		Assert.False( sphere.Contains( new Vector3( 110.1f, -20f, 5f ) ) );
		// Corner of the bounding box is outside the sphere.
		Assert.False( sphere.Contains( new Vector3( 90f, 60f, 85f ) ) );
	}

	[Fact]
	public void ForgeBoundaryCylinderRespectsRadiusHeightsOrientationAndFixedFlag()
	{
		// Cylinder: r=3, +H=2, -H=0 (matching Breakpoint's asymmetric boundary), tilted 90 deg so Up = +X.
		var tilted = KillVolumeBox.FromBoundary(
			"soft_kill_cyl",
			KillVolumeBox.BoundaryShapeCylinder,
			position: new Vector3( 0f, 0f, 0f ),
			forward: -Vector3.UnitZ,
			up: Vector3.UnitX,
			boundary: new Vector4( 3f, 0f, 2f, 0f ),
			softKill: true );

		Assert.NotNull( tilted );
		Assert.True( tilted.Contains( new Vector3( 1f, 2f, 2f ) ) );
		Assert.False( tilted.Contains( new Vector3( -0.1f, 0f, 0f ) ) );
		Assert.False( tilted.Contains( new Vector3( 2.1f, 0f, 0f ) ) );
		// Radial distance sqrt(2.5^2 + 2.5^2) > 3.
		Assert.False( tilted.Contains( new Vector3( 1f, 2.5f, 2.5f ) ) );

		// Fixed boundary orientation ignores placement tilt and uses world Z as up.
		var fixedUp = KillVolumeBox.FromBoundary(
			"fixed_cyl",
			KillVolumeBox.BoundaryShapeCylinder,
			position: Vector3.Zero,
			forward: -Vector3.UnitZ,
			up: Vector3.UnitX,
			boundary: new Vector4( 3f, 0f, 2f, 1f ),
			fixedOrientation: true );

		Assert.NotNull( fixedUp );
		Assert.True( fixedUp.Contains( new Vector3( 0f, 0f, 1.5f ) ) );
		Assert.True( fixedUp.Contains( new Vector3( 0f, 0f, -0.5f ) ) );
		Assert.False( fixedUp.Contains( new Vector3( 0f, 0f, 2.5f ) ) );
		Assert.False( fixedUp.Contains( new Vector3( 3.1f, 0f, 0f ) ) );
	}

	[Fact]
	public void ForgeBoundaryBoxCentersWidthLengthAndAppliesAsymmetricHeights()
	{
		// Rotated 90 deg yaw: Forward = +Y, Up = +Z, Left = -X; width=4 (along +Y -> [-2,2]), length=2 (along -X -> [-1,1]), +H=3, -H=0.
		var box = KillVolumeBox.FromBoundary(
			"soft_kill_box",
			KillVolumeBox.BoundaryShapeBox,
			position: new Vector3( 10f, 20f, 5f ),
			forward: Vector3.UnitY,
			up: Vector3.UnitZ,
			boundary: new Vector4( 4f, 2f, 3f, 0f ),
			softKill: true );

		Assert.NotNull( box );
		Assert.True( box.IsValid );
		Assert.True( box.Contains( new Vector3( 10f, 20f, 5f ) ) );
		Assert.True( box.Contains( new Vector3( 9.1f, 21.9f, 7.9f ) ) );
		Assert.False( box.Contains( new Vector3( 10f, 20f, 4.9f ) ) );
		Assert.False( box.Contains( new Vector3( 10f, 22.1f, 6f ) ) );
		Assert.False( box.Contains( new Vector3( 8.9f, 20f, 6f ) ) );

		// Rejects unused shape or zero dimensions.
		Assert.Null( KillVolumeBox.FromBoundary( "none", 0, Vector3.Zero, Vector3.UnitX, Vector3.UnitZ, new Vector4( 5f, 5f, 5f, 5f ) ) );
		Assert.Null( KillVolumeBox.FromBoundary( "zero_h", KillVolumeBox.BoundaryShapeBox, Vector3.Zero, Vector3.UnitX, Vector3.UnitZ, new Vector4( 5f, 5f, 0f, 0f ) ) );
		Assert.Null( KillVolumeBox.FromBoundary( "zero_r", KillVolumeBox.BoundaryShapeSphere, Vector3.Zero, Vector3.UnitX, Vector3.UnitZ, Vector4.Zero ) );
	}

	[Fact]
	public void ForgeSafeSphereAndKillBoxComposeWithScenarioHazards()
	{
		var scenarioSafe = KillVolumeBox.Create( "safe_zone_soft", Vector3.UnitX, Vector3.UnitZ, new Vector3( 0, 0, 0 ), new Vector3( 20, 20, 20 ) ) with { IsSoftKill = true };
		var forgeSafe = KillVolumeBox.FromBoundary( "soft_safe_volume", KillVolumeBox.BoundaryShapeSphere, new Vector3( 30, 10, 10 ), Vector3.UnitX, Vector3.UnitZ, new Vector4( 12, 0, 0, 0 ), softKill: true );
		var forgeSoftKill = KillVolumeBox.FromBoundary( "soft_kill_volume", KillVolumeBox.BoundaryShapeBox, new Vector3( 5, 5, 5 ), Vector3.UnitX, Vector3.UnitZ, new Vector4( 2, 2, 2, 2 ), softKill: true );
		var forgeHardKill = KillVolumeBox.FromBoundary( "kill_volume", KillVolumeBox.BoundaryShapeCylinder, new Vector3( 15, 5, 5 ), Vector3.UnitX, Vector3.UnitZ, new Vector4( 2, 0, 2, 2 ), softKill: false );

		var kv = new Blam.Gen3.KillVolumes( [forgeSoftKill, forgeHardKill], [scenarioSafe, forgeSafe], [], abyssZ: -50f );

		// Inside scenario safe zone.
		Assert.Equal( KillHazard.None, kv.Evaluate( new Vector3( 10, 10, 10 ) ) );
		// Outside scenario safe zone, but covered by the Forge safe sphere.
		Assert.Equal( KillHazard.None, kv.Evaluate( new Vector3( 35, 10, 10 ) ) );
		// Outside both safe volumes triggers soft kill.
		Assert.Equal( KillHazard.SoftKill, kv.Evaluate( new Vector3( 50, 10, 10 ) ) );
		// Inside Forge soft kill box triggers soft kill even inside safe zone.
		Assert.Equal( KillHazard.SoftKill, kv.Evaluate( new Vector3( 5, 5, 5 ) ) );
		// Inside Forge hard kill cylinder kills immediately.
		Assert.Equal( KillHazard.InstantKill, kv.Evaluate( new Vector3( 15, 5, 5 ) ) );
	}
}
