using Blam.Gen3;
using Blam.Gen3.Tags;
using Blam.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace Blam.Tests.Tier2;

// Verifies Reach Forge boundary objects, invisible nut_blockers phmo physics, and Gen3 turret damage transfers against real MCC maps.
[Trait( "Category", "Mcc" )]
public sealed class ReachForgeAndTurretReport( ITestOutputHelper output )
{
	[SkippableFact]
	public void ReachForgeBoundaryObjectsLoadIntoKillAndSafeVolumes()
	{
		Skip.IfNot( Environment.GetEnvironmentVariable( "BLAM_MCC_TESTS" ) == "1", "set BLAM_MCC_TESTS=1" );
		var dir = Mcc.MapsDirectory( "haloreach" );
		Skip.If( dir is null || !Directory.Exists( dir ), "Reach maps not found" );

		using var store = new ResourceStore();

		// Spire (35_island): 1 default-placed soft_safe_volume sphere (r=150) extends the scenario soft safe zone.
		using ( var spire = CacheFile.Open( Path.Combine( dir, "35_island.map" ), Gen3Game.HaloReach, store ) )
		{
			var kv = KillVolumes.Read( spire );
			var forgeSafe = kv.SafeZones.Where( s => s.BoundaryShapeKind == KillVolumeBox.BoundaryShapeSphere ).ToList();
			var sphere = Assert.Single( forgeSafe );
			Assert.True( sphere.IsSoftKill );
			Assert.Equal( 150f, sphere.BoundaryRadius, 1 );
			output.WriteLine( $"35_island: safeZones={kv.SafeZones.Count} (forgeSphere r={sphere.BoundaryRadius:F1} at {sphere.BoundaryCenter})" );
		}

		// Anchor 9 (dlc_slayer): 4 default-placed soft_kill_volume boxes.
		using ( var anchor9 = CacheFile.Open( Path.Combine( dir, "dlc_slayer.map" ), Gen3Game.HaloReach, store ) )
		{
			var kv = KillVolumes.Read( anchor9 );
			var forgeKills = kv.Volumes.Where( v => v.Name.Contains( "soft_kill_volume", StringComparison.OrdinalIgnoreCase ) ).ToList();
			Assert.Equal( 4, forgeKills.Count );
			Assert.All( forgeKills, v => Assert.True( v.IsSoftKill ) );
			output.WriteLine( $"dlc_slayer: volumes={kv.Volumes.Count} (forgeSoftKill={forgeKills.Count})" );
		}

		// Breakpoint (dlc_invasion): 2 default-placed soft_kill_volume objects (1 cylinder, 1 box); Megalo-only inv_gates volumes are skipped.
		using ( var breakpoint = CacheFile.Open( Path.Combine( dir, "dlc_invasion.map" ), Gen3Game.HaloReach, store ) )
		{
			var kv = KillVolumes.Read( breakpoint );
			var forgeKills = kv.Volumes.Where( v => v.Name.Contains( "kill_volume", StringComparison.OrdinalIgnoreCase ) ).ToList();
			Assert.Equal( 2, forgeKills.Count );
			Assert.Single( forgeKills, v => v.BoundaryShapeKind == KillVolumeBox.BoundaryShapeCylinder );
			Assert.All( forgeKills, v => Assert.True( v.IsSoftKill ) );
			output.WriteLine( $"dlc_invasion: volumes={kv.Volumes.Count} (forgeSoftKill={forgeKills.Count})" );
		}

		// Tempest (dlc_medium): 11 default-placed soft_kill_volume boxes (1 Megalo-only inv_slayer volume skipped).
		using ( var tempest = CacheFile.Open( Path.Combine( dir, "dlc_medium.map" ), Gen3Game.HaloReach, store ) )
		{
			var kv = KillVolumes.Read( tempest );
			var forgeKills = kv.Volumes.Where( v => v.Name.Contains( "soft_kill_volume", StringComparison.OrdinalIgnoreCase ) ).ToList();
			Assert.Equal( 11, forgeKills.Count );
			Assert.All( forgeKills, v => Assert.True( v.IsSoftKill ) );
			output.WriteLine( $"dlc_medium: volumes={kv.Volumes.Count} (forgeSoftKill={forgeKills.Count})" );
		}
	}

	[SkippableFact]
	public void ReachInvisibleNutBlockersHavePhmoCollisionShapes()
	{
		Skip.IfNot( Environment.GetEnvironmentVariable( "BLAM_MCC_TESTS" ) == "1", "set BLAM_MCC_TESTS=1" );
		var dir = Mcc.MapsDirectory( "haloreach" );
		Skip.If( dir is null || !Directory.Exists( dir ), "Reach maps not found" );

		using var store = new ResourceStore();
		using var boneyard = CacheFile.Open( Path.Combine( dir, "70_boneyard.map" ), Gen3Game.HaloReach, store );

		var blockers = boneyard.Tags
			.Where( t => t.Address != 0 && t.Class == new TagClass( "bloc" ) && t.Path?.StartsWith( @"objects\multi\nut_blockers\", StringComparison.OrdinalIgnoreCase ) == true )
			.ToList();
		Assert.NotEmpty( blockers );

		foreach ( var tag in blockers )
		{
			var obj = new ObjectTag( tag );
			var hlmt = new ModelTag( obj.Model );
			Assert.Null( hlmt.CollisionModel );
			Assert.NotNull( hlmt.PhysicsModel );
			var plan = PhysicsModelPlan.For( hlmt );
			Assert.NotNull( plan );
			Assert.False( plan.Simulated );
			Assert.NotEmpty( plan.Bodies );
			Assert.Contains( plan.Bodies, b => b.Shapes.Count > 0 );
		}
		output.WriteLine( $"70_boneyard: verified {blockers.Count} phmo-only nut_blockers models" );
	}

	[SkippableFact]
	public void Gen3TurretDamageTransfersMatchModelTags()
	{
		Skip.IfNot( Environment.GetEnvironmentVariable( "BLAM_MCC_TESTS" ) == "1", "set BLAM_MCC_TESTS=1" );
		var reachDir = Mcc.MapsDirectory( "haloreach" );
		Skip.If( reachDir is null || !Directory.Exists( reachDir ), "Reach maps not found" );

		using var store = new ResourceStore();
		using ( var forge = CacheFile.Open( Path.Combine( reachDir, "forge_halo.map" ), Gen3Game.HaloReach, store ) )
		{
			// Warthog chaingun transfers direct damage to parent body; Warthog death caps child turret to 0.
			var warthog = VehicleReader.Read( FindVehicle( forge, @"objects\vehicles\human\warthog\warthog" ), "default" );
			Assert.NotNull( warthog );
			var chaingunAttach = Assert.Single( warthog.ChildTurrets );
			Assert.Equal( 0, chaingunAttach.DamageSectionIndex );
			Assert.Contains( warthog.DamageInfo.DamageSections[0].InstantResponses,
				r => r.ExternalTransfers?.Any( t => t.Target == BarrelDamageTransferTarget.Children && t.Function == BarrelDamageTransferFunction.Ceiling && t.Section == 0 ) == true );

			var chaingun = VehicleReader.Read( FindVehicle( forge, @"objects\vehicles\human\warthog\weapons\warthog_chaingun\warthog_chaingun" ) );
			Assert.NotNull( chaingun?.DamageInfo );
			Assert.Contains( chaingun.DamageInfo.DamageSections[0].Transfers ?? [],
				t => t.Target == BarrelDamageTransferTarget.Parent && t.Direct && t.Amount == 1f );

			// Revenant and Wraith turrets transfer direct damage to parent.
			var revenantGun = VehicleReader.Read( FindVehicle( forge, @"objects\vehicles\covenant\revenant\turrets\revenant_plasma_turret\revenant_plasma_turret" ) );
			Assert.Contains( revenantGun.DamageInfo.DamageSections[0].Transfers ?? [],
				t => t.Target == BarrelDamageTransferTarget.Parent && t.Direct && t.Amount == 1f );

			var wraithMortar = VehicleReader.Read( FindVehicle( forge, @"objects\vehicles\covenant\wraith\turrets\wraith_mortar\wraith_mortar" ) );
			Assert.Contains( wraithMortar.DamageInfo.DamageSections[0].Transfers ?? [],
				t => t.Target == BarrelDamageTransferTarget.Parent && t.Direct && t.Amount == 1f );

			// Shade plasma cannon doors transfer both direct and area damage to parent.
			var shadeGun = VehicleReader.Read( FindVehicle( forge, @"objects\vehicles\covenant\turrets\shade\weapons\shade_plasma_cannon\shade_plasma_cannon" ), "plasma_cannon" );
			Assert.Contains( shadeGun.DamageInfo.DamageSections.SelectMany( s => s.Transfers ?? [] ),
				t => t.Target == BarrelDamageTransferTarget.Parent && t.Direct && t.AreaOfEffect );

			// Pelican chin gun has no toParent transfer (independent turret).
			var pelicanGun = VehicleReader.Read( FindVehicle( forge, @"objects\vehicles\human\pelican\attachments\pelican_chin_gun\pelican_chin_gun" ) );
			Assert.DoesNotContain( pelicanGun.DamageInfo.DamageSections.SelectMany( s => s.Transfers ?? [] ),
				t => t.Target == BarrelDamageTransferTarget.Parent );
			output.WriteLine( "forge_halo: verified Warthog, Revenant, Wraith, Shade, and Pelican turret damage transfers" );
		}

		var h3Dir = Mcc.MapsDirectory( "halo3" );
		if ( h3Dir is not null && File.Exists( Path.Combine( h3Dir, "sandbox.map" ) ) )
		{
			using var sandbox = CacheFile.Open( Path.Combine( h3Dir, "sandbox.map" ), Gen3Game.Halo3, store );
			var hog = VehicleReader.Read( FindVehicle( sandbox, @"objects\vehicles\warthog\warthog" ), "default" );
			var gun = VehicleReader.Read( FindVehicle( sandbox, @"objects\vehicles\warthog\turrets\chaingun\chaingun" ) );
			Assert.False( hog.DamageInfo.TakesDamageForChildren );
			Assert.True( hog.DamageInfo.PassesAttachedDamageToRiders );
			Assert.True( gun.DamageInfo.CannotDieFromDamage );
			Assert.False( TurretDamageTransfer.PassesFlagDamageToParent( gun.DamageInfo, hog.DamageInfo ) );
			output.WriteLine( "halo3/sandbox: verified Warthog and chaingun damage-info flags" );
		}

		var odstDir = Mcc.MapsDirectory( "halo3odst" );
		if ( odstDir is not null && File.Exists( Path.Combine( odstDir, "h100.map" ) ) )
		{
			using var h100 = CacheFile.Open( Path.Combine( odstDir, "h100.map" ), Gen3Game.Halo3Odst, store );
			var hog = VehicleReader.Read( FindVehicle( h100, @"objects\vehicles\warthog\warthog" ), "default" );
			var gun = VehicleReader.Read( FindVehicle( h100, @"objects\vehicles\warthog\turrets\chaingun\chaingun" ) );
			Assert.False( hog.DamageInfo.TakesDamageForChildren );
			Assert.True( hog.DamageInfo.PassesAttachedDamageToRiders );
			Assert.True( gun.DamageInfo.CannotDieFromDamage );
			output.WriteLine( "halo3odst/h100: verified Warthog and chaingun damage-info flags" );
		}
	}

	static TagEntry FindVehicle( CacheFile cache, string path ) =>
		cache.Tags.First( t => t.Address != 0 && t.Class == new TagClass( "vehi" ) && string.Equals( t.Path, path, StringComparison.OrdinalIgnoreCase ) );
}
