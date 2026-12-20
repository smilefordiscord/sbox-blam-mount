using System.Text.Json;
using Blam.Halo3;
using Blam.Halo3.TagData;
using Blam.Tests.Support;
using Blam.Vehicles;
using Xunit;

namespace Blam.Tests.Tier2;

[Trait( "Category", "Mcc" ), Collection( Tier2Settings.Collection )]
public sealed class Halo3VehicleTests
{
	[Fact]
	public void Halo3VehicleAndTrackLayoutsValidate()
	{
		Assert.Empty( Gen3Game.Halo3.Layouts.Vehicle.Validate( TagFormat.Halo3 ) );
		Assert.Empty( Gen3Game.Halo3.Layouts.CameraTrack.Validate( TagFormat.Halo3 ) );
		Assert.Empty( Gen3Game.Halo3.Layouts.Unit.Validate( TagFormat.Halo3 ) );
		Assert.Empty( Gen3Game.Halo3.Layouts.Biped.Validate( TagFormat.Halo3 ) );
	}

	[SkippableFact]
	public void MultiplayerVehiclesReadAndExportCleanly()
	{
		Tier2Settings.SkipUnlessEnabled();
		Skip.If( Mcc.Game( "halo3" ) is null, "Halo 3 isn't installed" );

		var mapsDir = Mcc.MapsDirectory( "halo3" );
		var byPath = new Dictionary<string, HavokVehicleDefinition>( StringComparer.OrdinalIgnoreCase );
		var testedMaps = 0;
		var checkedGameExport = false;

		using var store = new ResourceStore();
		foreach ( var mapPath in Directory.EnumerateFiles( mapsDir, "*.map" ).Where( Tier2Settings.Includes ).Order( StringComparer.OrdinalIgnoreCase ) )
		{
			using var map = CacheFile.Open( mapPath, Gen3Game.Halo3, store );
			if ( !map.HasTags || map.Type != CacheType.Multiplayer )
				continue;

			testedMaps++;
			foreach ( var tag in map.TagsOf( "vehi" ) )
			{
				if ( tag.Address == 0 || string.IsNullOrEmpty( tag.Path ) )
					continue;

				var key = tag.Path.Replace( '\\', '/' );
				if ( byPath.ContainsKey( key ) )
					continue;

				var def = VehicleReader.Read( tag );
				Assert.NotNull( def );
				Assert.Equal( "halo3", def.Game );
				Assert.EndsWith( ".vehi", def.TagPath );
				Assert.False( string.IsNullOrWhiteSpace( def.DisplayName ) );
				Assert.True( def.Mass > 0f && float.IsFinite( def.Mass ), $"{key} invalid mass {def.Mass}" );
				Assert.True( def.InertiaDiagonal.X > 0f && def.InertiaDiagonal.Y > 0f && def.InertiaDiagonal.Z > 0f, $"{key} invalid inertia {def.InertiaDiagonal}" );
				Assert.True( def.MinimumSlopeK >= 0f && def.MinimumSlopeK <= def.MaximumSlopeK && def.MaximumSlopeK <= 1f, $"{key} invalid slopes ({def.MinimumSlopeK}, {def.MaximumSlopeK})" );

				using var vehJson = JsonDocument.Parse( TagExport.Tag( tag ) );
				Assert.True( vehJson.RootElement.TryGetProperty( "VehicleFlags", out _ ), $"{key} missing VehicleFlags in JSON" );
				Assert.True( vehJson.RootElement.TryGetProperty( "Seats", out _ ), $"{key} missing Seats in JSON" );

				byPath[key] = def;
			}

			if ( !checkedGameExport && byPath.Count > 0 )
			{
				using var gameDoc = JsonDocument.Parse( TagExport.Game( [map] ) );
				var vehiclesSection = gameDoc.RootElement.GetProperty( "Vehicles" );
				Assert.True( vehiclesSection.EnumerateObject().Any(), $"{map.Name} Vehicles section in game.json is empty" );
				checkedGameExport = true;
			}

			foreach ( var trak in map.TagsOf( "trak" ) )
			{
				if ( trak.Address == 0 || string.IsNullOrEmpty( trak.Path ) )
					continue;

				using var trakJson = JsonDocument.Parse( TagExport.Tag( trak ) );
				var pts = trakJson.RootElement.GetProperty( "ControlPoints" );
				Assert.True( pts.GetArrayLength() >= 2, $"{map.Name} {trak.Path} has {pts.GetArrayLength()} control points" );
			}
		}

		Skip.If( testedMaps == 0, $"no multiplayer maps match {Tier2Settings.MapsVariable}" );
		var requireAll = string.IsNullOrWhiteSpace( Environment.GetEnvironmentVariable( Tier2Settings.MapsVariable ) );

		// Core Halo 3 MP vehicles.
		var warthog = CheckVehicle( byPath, "objects/vehicles/warthog/warthog", HavokVehicleKind.HumanJeep, requireAll, minMass: 1000f, minSeats: 2, minFriction: 4, minChildTurrets: 1, minWeapons: 1 );
		var warthogGauss = CheckVehicle( byPath, "objects/vehicles/warthog/warthog_gauss", HavokVehicleKind.HumanJeep, requireAll, minMass: 1000f, minSeats: 2, minFriction: 4, minChildTurrets: 1, minWeapons: 1 );
		var warthogTroop = CheckVehicle( byPath, "objects/vehicles/warthog/warthog_troop", HavokVehicleKind.HumanJeep, requireAll, minMass: 1000f, minSeats: 2, minFriction: 4, minChildTurrets: 1, minWeapons: 1 );
		CheckVehicle( byPath, "objects/vehicles/mongoose/mongoose", HavokVehicleKind.HumanJeep, requireAll, minMass: 300f, minSeats: 2, minFriction: 4, minWeapons: 1 );
		var scorpion = CheckVehicle( byPath, "objects/vehicles/scorpion/scorpion", HavokVehicleKind.HumanTank, requireAll, minMass: 10000f, minSeats: 1, minFriction: 12, minChildTurrets: 2 );
		var ghost = CheckVehicle( byPath, "objects/vehicles/ghost/ghost", HavokVehicleKind.AlienScout, requireAll, minMass: 500f, minSeats: 1, minAntiGrav: 3, minWeapons: 1, expectBoost: true );
		var banshee = CheckVehicle( byPath, "objects/vehicles/banshee/banshee", HavokVehicleKind.AlienFighter, requireAll, minMass: 800f, minSeats: 1, minWeapons: 1, expectBoost: true );
		var chopper = CheckVehicle( byPath, "objects/vehicles/brute_chopper/brute_chopper", HavokVehicleKind.Chopper, requireAll, minMass: 1500f, minSeats: 1, minAntiGrav: 2, minFriction: 2, minWeapons: 1, expectBoost: true );
		var mauler = CheckVehicle( byPath, "objects/vehicles/mauler/mauler", HavokVehicleKind.AlienScout, requireAll, minMass: 3000f, minSeats: 3, minAntiGrav: 4, minChildTurrets: 1 );
		var wraith = CheckVehicle( byPath, "objects/vehicles/wraith/wraith", HavokVehicleKind.AlienScout, requireAll, minMass: 15000f, minSeats: 1, minAntiGrav: 6, minChildTurrets: 2, expectBoost: true );
		var wraithAa = CheckVehicle( byPath, "objects/vehicles/wraith/wraith_anti_air", HavokVehicleKind.AlienScout, requireAll, minMass: 15000f, minSeats: 1, minAntiGrav: 6, minChildTurrets: 2, expectBoost: true );
		var hornet = CheckVehicle( byPath, "objects/vehicles/hornet/hornet", HavokVehicleKind.Vtol, requireAll, minMass: 2000f, minSeats: 3, minWeapons: 1 );
		CheckVehicle( byPath, "objects/levels/multi/shrine/behemoth/behemoth", HavokVehicleKind.HumanTank, requireAll, minMass: 30000f, minSeats: 1, minFriction: 8, minChildTurrets: 1, minWeapons: 1 );
		CheckVehicle( byPath, "objects/vehicles/shade/shade", HavokVehicleKind.Turret, requireAll, minMass: 500f, minSeats: 1, minWeapons: 1 );

		// Child turrets.
		CheckVehicle( byPath, "objects/vehicles/warthog/turrets/chaingun/chaingun", HavokVehicleKind.Turret, requireAll, minMass: 100f, minSeats: 1, minWeapons: 1 );
		var scorpionCannon = CheckVehicle( byPath, "objects/vehicles/scorpion/turrets/cannon/cannon", HavokVehicleKind.Turret, requireAll, minMass: 500f, minSeats: 1, minWeapons: 1 );
		var wraithMortar = CheckVehicle( byPath, "objects/vehicles/wraith/turrets/mortar/mortar", HavokVehicleKind.Turret, requireAll, minMass: 1000f, minSeats: 1, minWeapons: 1 );

		// Specific structural invariants.
		if ( warthog is not null )
		{
			Assert.True( warthog.Jeep.HasEBrake );
			Assert.Contains( warthog.ChildTurrets, t => t.VehicleTagPath.Contains( "chaingun", StringComparison.OrdinalIgnoreCase ) );
			// Raw weights (7, 7, 6, 6): Halo multiplies by the stored value.
			Assert.Equal( new[] { 7f, 7f, 6f, 6f }, warthog.FrictionPoints.Select( p => p.FractionOfTotalMass ) );
			Assert.All( warthog.FrictionPoints, p => Assert.True( p.DamageRegionIndex >= 0 ) );
			Assert.InRange( warthog.MinimumSlopeK, 0.60f, 0.68f );
			Assert.InRange( warthog.MaximumSlopeK, 0.72f, 0.80f );
			var passenger = warthog.Seats[1];
			Assert.Equal( "passenger_enter", passenger.EntryMarkerName );
			Assert.Equal( 1.308997f, passenger.EntryConeAngle, 5 );
			Assert.Equal( 1.22173f, passenger.EntryFacingAngle, 5 );
			Assert.Equal( 3.5f, passenger.MaximumRelativeVelocity );
		}
		if ( warthogGauss is not null )
			Assert.Contains( warthogGauss.ChildTurrets, t => t.VehicleTagPath.Contains( "gauss", StringComparison.OrdinalIgnoreCase ) );
		if ( warthogTroop is not null )
			Assert.Contains( warthogTroop.ChildTurrets, t => t.VehicleTagPath.Contains( "troop", StringComparison.OrdinalIgnoreCase ) );
		if ( banshee is not null )
		{
			Assert.True( MathF.Abs( banshee.CenterOfMass.Y ) < 0.05f, $"banshee COM should be symmetric in Y, got {banshee.CenterOfMass}" );
			Assert.True( banshee.Fighter.MaximumForwardSpeed > 0f );
		}
		if ( chopper is not null )
		{
			Assert.True( MathF.Abs( chopper.CenterOfMass.Y ) < 0.05f, $"chopper COM should be symmetric in Y, got {chopper.CenterOfMass}" );
			Assert.Equal( "antigrav_rotation", chopper.Chopper.RotationMarker );
			Assert.True( chopper.Chopper.MinimumRadiusScale > 0f && chopper.Chopper.MinimumRadiusScale < 1f );
		}
		if ( ghost is not null )
		{
			Assert.Equal( AlienScoutSpecificKind.Ghost, ghost.Scout.SpecificKind );
			Assert.Equal( 5f, ghost.Scout.MaximumForwardSpeed );
			// +0x48 is the engine sound's speed scale, not a speed cap.
			Assert.Equal( 4f, ghost.Scout.EngineFunctionSpeedScale );
			Assert.Equal( 1.5f, ghost.Scout.TurningScale );
			Assert.All( ghost.AntiGravityPoints, p => Assert.Equal( 5, p.DamageStateErrors.Count ) );
		}
		if ( mauler is not null )
		{
			Assert.Equal( AlienScoutSpecificKind.HoverCraft, mauler.Scout.SpecificKind );
			Assert.True( mauler.Scout.SpeedAcceleration > 0f );
		}
		if ( wraith is not null )
		{
			Assert.Equal( AlienScoutSpecificKind.Wraith, wraith.Scout.SpecificKind );
			Assert.Contains( wraith.ChildTurrets, t => t.VehicleTagPath.Contains( "mortar", StringComparison.OrdinalIgnoreCase ) );
		}
		if ( wraithAa is not null )
			Assert.Contains( wraithAa.ChildTurrets, t => t.VehicleTagPath.Contains( "anti_air", StringComparison.OrdinalIgnoreCase ) );
		if ( hornet is not null )
		{
			Assert.Equal( "thrust_l", hornet.Vtol.LeftLiftMarker );
			Assert.Equal( "thrust_r", hornet.Vtol.RightLiftMarker );
			Assert.True( hornet.Vtol.LeftLiftPosition.Y > 0.5f && hornet.Vtol.RightLiftPosition.Y < -0.5f );
			Assert.True( hornet.Vtol.MaximumRotorSpeed >= hornet.Vtol.MinimumRotorSpeed );
		}
		if ( scorpion is not null )
			Assert.Contains( scorpion.ChildTurrets, t => t.VehicleTagPath.Contains( "cannon", StringComparison.OrdinalIgnoreCase ) );
		if ( scorpionCannon is not null )
			Assert.True( scorpionCannon.ControlledByParentGunner );
		if ( wraithMortar is not null )
			Assert.True( wraithMortar.ControlledByParentGunner );
	}

	static HavokVehicleDefinition CheckVehicle(
		Dictionary<string, HavokVehicleDefinition> byPath,
		string path,
		HavokVehicleKind expectedKind,
		bool required,
		float minMass = 0f,
		int minSeats = 0,
		int minAntiGrav = 0,
		int minFriction = 0,
		int minChildTurrets = 0,
		int minWeapons = 0,
		bool expectBoost = false )
	{
		if ( !byPath.TryGetValue( path, out var def ) )
		{
			Assert.False( required, $"Expected Halo 3 vehicle '{path}' was not found in any multiplayer map" );
			return null;
		}

		Assert.Equal( expectedKind, def.Kind );
		Assert.True( def.Mass >= minMass, $"{path}: expected mass >= {minMass}, got {def.Mass}" );
		Assert.True( def.Seats.Count >= minSeats, $"{path}: expected >= {minSeats} seats, got {def.Seats.Count}" );
		Assert.True( def.AntiGravityPoints.Count >= minAntiGrav, $"{path}: expected >= {minAntiGrav} anti-grav points, got {def.AntiGravityPoints.Count}" );
		Assert.True( def.FrictionPoints.Count >= minFriction, $"{path}: expected >= {minFriction} friction points, got {def.FrictionPoints.Count}" );
		Assert.True( def.ChildTurrets.Count >= minChildTurrets, $"{path}: expected >= {minChildTurrets} child turrets, got {def.ChildTurrets.Count}" );
		Assert.True( def.WeaponPaths.Count >= minWeapons, $"{path}: expected >= {minWeapons} weapons, got {def.WeaponPaths.Count}" );

		if ( expectBoost )
			Assert.True( def.HasBoost, $"{path}: expected HasBoost" );

		foreach ( var ag in def.AntiGravityPoints )
			Assert.True( def.FindMarker( ag.MarkerName ) is not null, $"{path}: unresolved anti-grav marker '{ag.MarkerName}'" );
		foreach ( var fp in def.FrictionPoints )
			Assert.True( def.FindMarker( fp.MarkerName ) is not null, $"{path}: unresolved friction marker '{fp.MarkerName}'" );

		foreach ( var seat in def.Seats )
		{
			if ( seat.CanPlayerEnter && seat.ThirdPersonCamera )
				Assert.True( seat.CameraTrackPoints.Count >= 4, $"{path} seat '{seat.Label}': expected >= 4 camera track points, got {seat.CameraTrackPoints.Count}" );
		}

		switch ( expectedKind )
		{
			case HavokVehicleKind.HumanJeep:
				Assert.NotNull( def.Jeep );
				Assert.True( def.Jeep.Engine.Gears.Count >= 2, $"{path}: expected >= 2 gears" );
				break;
			case HavokVehicleKind.HumanTank:
				Assert.NotNull( def.Tank );
				Assert.True( def.Tank.Engine.Gears.Count >= 2, $"{path}: expected >= 2 gears" );
				break;
			case HavokVehicleKind.AlienScout:
				Assert.NotNull( def.Scout );
				Assert.True( def.Scout.MaximumForwardSpeed > 0f || def.Scout.SpeedAcceleration > 0f, $"{path}: expected forward speed or acceleration" );
				break;
			case HavokVehicleKind.AlienFighter:
				Assert.NotNull( def.Fighter );
				Assert.True( def.Fighter.MaximumForwardSpeed > 0f );
				break;
			case HavokVehicleKind.Chopper:
				Assert.NotNull( def.Chopper );
				Assert.True( def.Chopper.Engine.Gears.Count >= 2 );
				break;
			case HavokVehicleKind.Vtol:
				Assert.NotNull( def.Vtol );
				Assert.NotEqual( default, def.Vtol.LeftLiftPosition );
				Assert.NotEqual( default, def.Vtol.RightLiftPosition );
				break;
		}

		return def;
	}
}
