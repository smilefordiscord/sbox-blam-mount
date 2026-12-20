using System.Numerics;
using System.Text.Json;
using Blam.Halo2;
using Blam.Halo2.TagData;
using Blam.Halo2.Tags;
using Blam.Tests.Support;
using Blam.Vehicles;
using Xunit;
using static Blam.Vehicles.HavokVehicleKind;

namespace Blam.Tests.Tier2;

[Trait( "Category", "Mcc" ), Collection( Tier2Settings.Collection )]
public sealed class Halo2VehicleTests
{
	static CacheFile OpenShared()
	{
		Tier2Settings.SkipUnlessEnabled();
		Skip.If( Mcc.Game( "halo2" ) is null, "Halo 2 isn't installed" );
		var path = Path.Combine( Mcc.MapsDirectory( "halo2" ), "shared.map" );
		Skip.IfNot( Tier2Settings.Includes( path ), $"shared.map excluded by {Tier2Settings.MapsVariable}" );
		return CacheFile.Open( path );
	}

	static string Name( string path ) => Path.GetFileNameWithoutExtension( path.Replace( '\\', '/' ) );

	static Dictionary<string, TagEntry> Vehicles( CacheFile map ) =>
		map.Tags.Where( t => t.Class == new TagClass( "vehi" ) ).ToDictionary( t => Name( t.Path ) );

	[SkippableFact]
	public void EverySharedVehicleResolvesItsBodySeatsAndContacts()
	{
		using var map = OpenShared();
		var tags = Vehicles( map );
		(string Name, HavokVehicleKind Kind, float Mass, int Seats, int Hover, int Wheels, int CameraPoints, string Weapon)[] expected =
		[
			("warthog", HumanJeep, 3855.397f, 6, 0, 4, 13, "warthog_horn"),
			("scorpion", HumanTank, 27237.09f, 8, 0, 12, 13, null),
			("ghost", AlienScout, 907.066f, 5, 3, 0, 13, "ghost_gun"),
			("spectre", AlienScout, 5718.233f, 6, 4, 0, 13, null),
			("wraith", AlienScout, 26569f, 3, 6, 0, 13, null),
			("banshee", AlienFighter, 1107.95f, 5, 0, 0, 13, "banshee_gun"),
			("c_turret_ap", Turret, 1764.37f, 1, 0, 0, 13, "big_needler"),
			("h_turret_ap", Turret, 240.218f, 1, 0, 0, 15, "h_turret_ap"),
			("h_turret_mp", Turret, 16.689f, 1, 0, 0, 15, "h_turret_ap"),
			("plasma_cannon", Turret, 30.736f, 1, 0, 0, 15, "plasma_cannon"),
			("chaingun", Turret, 307.543f, 2, 0, 0, 15, "chaingun_turret"),
			("gauss", Turret, 156f, 2, 0, 0, 15, "gauss_turret"),
			("plasma_turret", Turret, 378.582f, 2, 0, 0, 15, "plasma_turret"),
			("cannon", Turret, 1600f, 1, 0, 0, 13, "cannon_turret"),
			("cannon_mp", Turret, 1600f, 1, 0, 0, 13, "cannon_turret_mp"),
			("mortar", Turret, 4584.881f, 2, 0, 0, 13, "mortar_turret"),
			("mortar_mp", Turret, 4584.881f, 2, 0, 0, 13, "mortar_turret_mp"),
			("minigun", Turret, 22.61f, 1, 0, 0, 0, "minigun_turret"),
			("mongoose", HumanJeep, 300f, 1, 0, 4, 13, null),
			("creep_mp", AlienScout, 45325.582f, 13, 8, 0, 13, "creep_turret"),
			("falcon", AlienFighter, 10785.55f, 6, 4, 0, 13, "rpg"),
			("gravity_throne_mp", HumanPlane, 240.21f, 3, 0, 0, 13, "hunter_particle_cannon"),
		];
		Assert.Equal( expected.Select( e => e.Name ).Order(), tags.Keys.Order() );
		foreach ( var e in expected )
		{
			var tag = tags[e.Name];
			var v = VehicleReader.Read( tag );
			Assert.Equal( "halo2", v.Game );
			Assert.Equal( TagJsonWriter.TagName( tag ), v.TagPath );
			Assert.Equal( e.Kind, v.Kind );
			// The heaviest simulated body plus every body rigidly constrained to it.
			Assert.InRange( v.Mass, e.Mass - 0.01f, float.MaxValue );
			Assert.True( v.InertiaDiagonal is { X: > 0, Y: > 0, Z: > 0 } );
			Assert.Equal( 1f, v.InertiaRotation.Length(), 5 );
			Assert.Equal( 0.05f, v.AngularDamping );
			Assert.True( v.PhysicsRadius > 0 && v.BoundingRadius > 0 );
			Assert.Equal( e.Seats, v.Seats.Count );
			Assert.Equal( e.CameraPoints, v.Seats[0].CameraTrackPoints.Count );
			Assert.All( v.Seats, ( seat, i ) =>
			{
				Assert.Equal( i, seat.Index );
				Assert.NotEmpty( seat.Label );
				Assert.NotEmpty( seat.MarkerName );
				Assert.InRange( seat.CameraPitchMin, -MathF.PI, seat.CameraPitchMax );
				Assert.InRange( seat.YawMax, seat.YawMin, MathF.PI );
			} );
			if ( e.Weapon is null ) Assert.Empty( v.WeaponPaths );
			else Assert.Equal( e.Weapon, Name( Assert.Single( v.WeaponPaths ) ) );

			var model = new ModelTag( new ObjectTag( tag ).Model );
			var render = new RenderModelTag( model.RenderModel );
			Assert.Equal( TagJsonWriter.TagName( model.Tag ), v.ModelPath );
			Assert.Equal( TagJsonWriter.TagName( model.Animations ), v.AnimationGraphPath );
			Assert.Equal( render.Markers.Count, v.Markers.Count );
			Assert.Equal( e.Hover, v.AntiGravityPoints.Count );
			Assert.Equal( e.Wheels, v.FrictionPoints.Count );
			// Halo multiplies by the raw stored weight; nothing normalizes it.
			Assert.All( v.FrictionPoints, p => Assert.True( p.FractionOfTotalMass > 0f ) );
			Assert.All( v.AntiGravityPoints, p => Assert.Equal( 5, p.DamageStateErrors.Count ) );
			foreach ( var point in v.AntiGravityPoints.Select( p => (p.MarkerName, p.LocalPosition, p.LocalRotation) )
				.Concat( v.FrictionPoints.Select( p => (p.MarkerName, p.LocalPosition, p.LocalRotation) ) ) )
			{
				var marker = render.FindMarker( point.MarkerName );
				Assert.NotNull( marker );
				Assert.Equal( marker.Value.Translation, point.LocalPosition );
				Assert.Equal( marker.Value.Rotation, point.LocalRotation );
				Assert.Equal( point.LocalPosition, v.FindMarker( point.MarkerName )?.Position );
			}
		}
	}

	[SkippableFact]
	public void CameraLayoutSpansEverySharedTrack()
	{
		using var map = OpenShared();
		var tracks = map.Tags.Where( t => t.Class == new TagClass( "trak" ) ).ToArray();
		Assert.NotEmpty( tracks );
		foreach ( var tag in tracks )
		{
			var layout = TagLayouts.For( tag );
			Assert.Same( TagLayouts.CameraTrack, layout );
			var point = layout.Element( "control points" );
			var data = tag.Cache.TagData;
			var points = data.Elements( tag.Address + layout["control points"], point.Size ).ToArray();
			Assert.Equal( (long)tag.Size, layout.Size + points.Length * point.Size );
			foreach ( var p in points )
			{
				var q = p + point["orientation"];
				var w = data.F32( q + 12 );
				Assert.Equal( 1f, data.Vec3( q ).LengthSquared() + w * w, 4 );
			}
		}
	}

	[SkippableFact]
	public void VariantsPlaceTheRightTurretsAtTheirOwnMarkers()
	{
		using var map = OpenShared();
		var tags = Vehicles( map );
		void Check( string name, string variant, params string[] children )
		{
			var v = VehicleReader.Read( tags[name], variant );
			Assert.Equal( variant ?? "default", v.Variant );
			Assert.Equal( children, v.ChildTurrets.Select( t => Name( t.VehicleTagPath ) ) );
			foreach ( var child in v.ChildTurrets )
			{
				var marker = v.FindMarker( child.ParentMarker );
				Assert.NotNull( marker );
				Assert.Empty( child.ChildMarker );
				Assert.Equal( marker.Value.Position, child.LocalPosition );
				Assert.Equal( 1f, MathF.Abs( Quaternion.Dot( marker.Value.Rotation, child.LocalRotation ) ), 5 );
				var turret = VehicleReader.Read( tags[Name( child.VehicleTagPath )] );
				Assert.Equal( Turret, turret.Kind );
				Assert.Single( turret.WeaponPaths );
			}
		}

		Check( "warthog", null, "chaingun" );
		Check( "warthog", "gauss", "gauss" );
		Check( "warthog", "troop" );
		Check( "scorpion", null, "cannon" );
		Check( "scorpion", "multiplayer", "cannon_mp" );
		Check( "spectre", null, "plasma_turret" );
		Check( "wraith", null, "mortar", "minigun", "minigun" );
		Check( "wraith", "multiplayer", "mortar_mp" );
		Assert.True( VehicleReader.Read( tags["cannon_mp"] ).ControlledByParentGunner );
		Assert.True( VehicleReader.Read( tags["minigun"] ).Seats[0].IsInvisible );
	}

	[SkippableFact]
	public void SteeringEngineAndSeatAnglesUseTheSimulatorUnits()
	{
		using var map = OpenShared();
		var tags = Vehicles( map );
		var hog = VehicleReader.Read( tags["warthog"] );
		Assert.Equal( 0.23980f, hog.CenterOfMass.Z, 5 );
		Assert.Equal( 350.57788f, hog.InertiaDiagonal.X, 3 );
		Assert.Equal( 0.85f, hog.GroundFriction );
		Assert.Equal( 0.15f, hog.GroundDepth );
		Assert.Equal( 1.5f, hog.GroundDampFactor );
		Assert.Equal( 0.014f, hog.GroundMovingFriction );
		Assert.Equal( 0.642788f, hog.MinimumSlopeK, 6 );
		Assert.Equal( 0.766044f, hog.MaximumSlopeK, 6 );
		Assert.True( hog.CausesCollisionDamage && hog.Jeep.HasEBrake );
		Assert.Equal( 5f * MathF.PI / 180f, hog.Jeep.Steering.OverdampenCuspAngle, 6 );
		Assert.Equal( 50f * MathF.PI / 180f, hog.Jeep.Turning.MaximumLeftTurn, 6 );
		Assert.Equal( -hog.Jeep.Turning.MaximumLeftTurn, hog.Jeep.Turning.MaximumRightTurn );
		Assert.Equal( 2.5f * MathF.PI, hog.Jeep.Turning.TurnRate, 5 );
		Assert.Equal( 2.75f, hog.Jeep.WheelCircumference );
		var engine = hog.Jeep.Engine;
		Assert.Equal( 3000f, engine.EngineMoment );
		Assert.Equal( 7.75f, engine.MaximumAngularVelocity );
		Assert.Equal( new[] { -0.7f, 0.6f, 1f, 1.2f }, engine.Gears.Select( g => g.GearRatio ) );
		Assert.Equal( new TorqueCurveDefinition( 76500, 85500, 0.26f, 1.6f, 20250, -36000 ), engine.Gears[1].Loaded );
		Assert.Equal( new TorqueCurveDefinition( 0, -45000, 0.3f, 1.75f, -54000, -135000 ), engine.Gears[1].Cruising );
		Assert.Equal( 0.25f, hog.FrictionPoints[0].Radius );
		Assert.Equal( 14f, hog.FrictionPoints[0].FractionOfTotalMass );
		Assert.Equal( 13f, hog.FrictionPoints[2].FractionOfTotalMass );
		Assert.Equal( HavokFrictionPointKind.Forward, hog.FrictionPoints[0].FrictionType );
		Assert.Equal( 0.0075f, hog.FrictionPoints[2].EBrakeMovingFriction );
		Assert.EndsWith( "warthog_suspension.snd!", hog.SuspensionSoundPath );
		Assert.Contains( hog.Attachments, a => a.Kind == "lsnd" && a.TagPath.Length > 0 );

		var driver = hog.Seats[0];
		Assert.True( driver.IsDriver && driver.ThirdPersonCamera );
		Assert.Equal( "driver_enter", driver.EntryMarkerName );
		Assert.Equal( 1.25f, driver.EntryRadius );
		Assert.Equal( 1.22173f, driver.EntryConeAngle, 5 );
		Assert.Equal( 1.22173f, driver.EntryFacingAngle, 5 );
		Assert.Equal( 3f, driver.MaximumRelativeVelocity );
		Assert.Equal( -MathF.PI / 4f, driver.CameraPitchMin, 6 );
		Assert.Equal( MathF.PI / 4f, driver.CameraPitchMax, 6 );
		Assert.Equal( "ui/hud/warthog.nhdt", driver.HudTagPath );
		Assert.Equal( -3.048487f, driver.CameraTrackPoints[6].X, 6 );
		Assert.Equal( -0.175258f, driver.CameraTrackPoints[^1].Z, 6 );
		Assert.True( hog.Seats[1].AllowsWeapons );
		Assert.Equal( "camera_rider", hog.Seats[1].CameraMarkerName );
		Assert.Equal( MathF.PI / 2, hog.Seats[1].YawMax, 6 );
		Assert.True( hog.Seats[2].IsBoarding );

		var tank = VehicleReader.Read( tags["scorpion"] );
		Assert.Equal( 0.5f, tank.Tank.ForwardTurnScale );
		Assert.Equal( tank.Tank.ForwardTurnScale, tank.Tank.ReverseTurnScale );
		Assert.Equal( 1.91986f, tank.Tank.ForwardArc, 5 );
		Assert.Equal( 12000f, tank.Tank.Engine.EngineMoment );
		Assert.Equal( 2f, tank.Tank.Engine.MaximumAngularVelocity );
		Assert.Equal( new[] { -1.3f, 1.3f }, tank.Tank.Engine.Gears.Select( g => g.GearRatio ) );
		Assert.Equal( 0.34202f, tank.MinimumSlopeK, 5 );
		Assert.Equal( 0.5f, tank.MaximumSlopeK, 5 );
		Assert.True( tank.NoFrictionWithDriver );
		Assert.Equal( tank.DefaultCameraTrack, tank.Seats[2].CameraTrackPoints );
		Assert.NotEqual( tank.DefaultCameraTrack, tank.Seats[0].CameraTrackPoints );
	}

	[SkippableFact]
	public void HoverFlightAndBoostUseTheSharedMapValues()
	{
		using var map = OpenShared();
		var tags = Vehicles( map );
		var ghost = VehicleReader.Read( tags["ghost"] );
		Assert.Equal( AlienScoutSpecificKind.Ghost, ghost.Scout.SpecificKind );
		// Zero aim limits: Halo aims instantly.
		Assert.Equal( 0f, ghost.AimingVelocityMax );
		Assert.Equal( 0f, ghost.AimingAccelerationMax );
		Assert.Equal( 0f, ghost.Scout.EngineFunctionSpeedScale );
		Assert.Equal( 5f, ghost.Scout.MaximumForwardSpeed );
		Assert.Equal( 2.5f, ghost.Scout.MaximumReverseSpeed );
		Assert.Equal( 0.7f, ghost.AntiGravityBankLift );
		Assert.Equal( 9f, ghost.SteeringBankReactionScale );
		Assert.Equal( 3.75f, ghost.AntiGravityPoints[0].Strength );
		Assert.Equal( 0.175f, ghost.AntiGravityPoints[1].Radius );
		Assert.Equal( 0.25f, ghost.DriverPowerupTime );
		Assert.Equal( 2.5f, ghost.DriverPowerdownTime );
		Assert.Equal( new HavokBoostParams( true, 1.65f, 0.1f, 300000f, 0.2f, 0.1f ), ghost.Boost );
		Assert.Equal( ghost.Seats[0].CameraTrackPoints, ghost.DefaultCameraTrack );
		Assert.Contains( ghost.Attachments, a => a.Kind == "cont" );
		Assert.Contains( ghost.Attachments, a => a.Kind == "effe" );
		Assert.EndsWith( "antigravity_particles.effe", ghost.SpecialEffectPath );

		var spectre = VehicleReader.Read( tags["spectre"] );
		Assert.Equal( AlienScoutSpecificKind.Spectre, spectre.Scout.SpecificKind );
		Assert.Equal( 4.5f, spectre.Scout.MaximumForwardSpeed );
		Assert.Equal( 2.4f, spectre.AntiGravityPoints[0].DampFactor );
		Assert.Equal( 0.7f, spectre.AntiGravityPoints[2].Height );
		var wraith = VehicleReader.Read( tags["wraith"] );
		Assert.Equal( AlienScoutSpecificKind.Wraith, wraith.Scout.SpecificKind );
		Assert.Equal( 3.7f, wraith.Scout.MaximumForwardSpeed );
		Assert.Equal( -0.2f, wraith.AntiGravityPoints[0].NormalK1 );
		Assert.Equal( -0.25f, wraith.AntiGravityPoints[0].NormalK0 );
		Assert.Equal( new HavokBoostParams( true, 2.5f, 0.0667f, 0.5f, 0.5333f, 3f ), wraith.Boost );
		Assert.EndsWith( "wraith_crash_hard.snd!", wraith.CrashSoundPath );

		var banshee = VehicleReader.Read( tags["banshee"] );
		Assert.Equal( 0.75f, banshee.GravityScale );
		Assert.Equal( 4.5f, banshee.Fighter.MaximumForwardSpeed );
		// Halo 2 hands the stored -80 to cos/sin as radians.
		Assert.Equal( -80f, banshee.Fighter.FixedGunPitch );
		Assert.Equal( 3f * MathF.PI, banshee.Fighter.Turning.TurnRate, 5 );
		// Halo 2's Banshee globals, not Halo 3 tag values.
		Assert.Equal( 1.5f, banshee.Fighter.ZeroGravitySpeed );
		Assert.Equal( 0.5f, banshee.Fighter.FullGravitySpeed );
		Assert.Equal( 0.4f, banshee.Fighter.CruisingThrottle );
		Assert.Equal( 1.5f, banshee.Fighter.LoopTrickDuration );
		var turret = VehicleReader.Read( tags["c_turret_ap"] );
		Assert.Equal( 1.5f, turret.DriverPowerupTime );
		Assert.Equal( 1f, turret.GunnerPowerupTime );
		Assert.Equal( "camera", turret.CameraMarkerName );
		Assert.Equal( 2f, VehicleReader.Read( tags["gravity_throne_mp"] ).Plane.VelocityScale );
	}

	// A vehicle rider sees the seat's unit HUD and the HUD of the gun they fire: each is a reticle at the screen centre.
	[SkippableFact]
	public void VehicleSeatAndGunHudsAreReticles()
	{
		using var map = OpenShared();
		using var doc = JsonDocument.Parse( TagExport.Hud( map, [], [] ) );
		var huds = doc.RootElement.GetProperty( "Huds" );
		var weaponHuds = doc.RootElement.GetProperty( "WeaponHudFor" );
		var found = new Dictionary<string, string>();
		foreach ( var (name, tag) in Vehicles( map ) )
		{
			var def = VehicleReader.Read( tag );
			foreach ( var seat in def.Seats.Where( s => !string.IsNullOrEmpty( s.HudTagPath ) ) )
			{
				AssertReticle( huds, seat.HudTagPath, $"{name} seat {seat.Label}" );
				found.TryAdd( $"{name}:{seat.Label}", seat.HudTagPath );
			}
			foreach ( var weapon in def.WeaponPaths )
			{
				if ( !weaponHuds.TryGetProperty( weapon, out var nhdt ) || string.IsNullOrEmpty( nhdt.GetString() ) ) continue;
				AssertReticle( huds, nhdt.GetString(), weapon );
				found.TryAdd( $"{name}:{Name( weapon )}", nhdt.GetString() );
			}
		}

		Assert.Equal( "ui/hud/warthog.nhdt", found["warthog:warthog_d"] );
		Assert.Equal( "ui/hud/chaingun_test.nhdt", found["chaingun:chaingun_turret"] );
		Assert.Equal( "ui/hud/spectre.nhdt", found["plasma_turret:spectre_g"] );
		Assert.Equal( "ui/hud/ghost.nhdt", found["ghost:ghost_gun"] );
		Assert.Equal( "ui/hud/scorpion.nhdt", found["cannon:cannon_turret"] );
		Assert.DoesNotContain( found.Keys, k => k.StartsWith( "mongoose:" ) );
		// The Warthog driver's pointer never turns red: its flash input is zero.
		var pointer = Assert.Single( huds.GetProperty( "ui/hud/warthog.nhdt" ).GetProperty( "BitmapWidgets" ).EnumerateArray() );
		Assert.Equal( (14, "zero"), (pointer.GetProperty( "FullscreenSequenceIndex" ).GetInt32(), pointer.GetProperty( "Input1" ).GetString()) );
	}

	static void AssertReticle( JsonElement huds, string path, string owner )
	{
		Assert.True( huds.TryGetProperty( path, out var hud ), $"{owner}: {path} isn't exported" );
		Assert.True( hud.GetProperty( "BitmapWidgets" ).EnumerateArray().Any( w => w.GetProperty( "Anchor" ).GetString() == "center"
			&& w.GetProperty( "Bitmap" ).GetString() == "ui/hud/bitmaps/new_hud/crosshairs/hud_reticles.bitm"
			&& w.GetProperty( "YesUnitFlags" ).EnumerateArray().Any( f => f.GetString() == "default" ) ), $"{owner}: {path} has no reticle" );
	}
}
