using System.Text.Json;
using Blam.Halo3;
using Blam.Halo3.TagData;
using Blam.Tests.Support;
using Xunit;

namespace Blam.Tests.Tier2;

[Trait( "Category", "Mcc" ), Collection( Tier2Settings.Collection )]
public sealed class Halo3WeaponTests
{
	[SkippableFact]
	public void MultiplayerWeaponsResolveThroughGameDocument()
	{
		Tier2Settings.SkipUnlessEnabled();
		Skip.If( Mcc.Game( "halo3" ) is null, "Halo 3 isn't installed" );

		var tested = 0;
		using var store = new ResourceStore();
		foreach ( var path in Directory.EnumerateFiles( Mcc.MapsDirectory( "halo3" ), "*.map" ).Where( Tier2Settings.Includes ) )
		{
			using var map = CacheFile.Open( path, Gen3Game.Halo3, store );
			if ( !map.HasTags || map.Type != CacheType.Multiplayer ) continue;
			CheckSpartan( map );

			// Check each map independently so another map can't supply a missing reference.
			using var document = JsonDocument.Parse( TagExport.Game( [map] ) );
			var game = document.RootElement;
			Check( map, game, "rifle/assault_rifle", 32, 96, "spew", 0, 80, 7.5f, false );
			Check( map, game, "rifle/battle_rifle", 36, 108, "latch-zoom", 3, 180, 6, true );
			Check( map, game, "rifle/smg", 60, 180, "spew", 0, 400, 5, false );
			Check( map, game, "rifle/smg_silenced", 48, 144, "spew", 0, 400, 5, false );
			Check( map, game, "pistol/magnum", 8, 32, "latch", 1, 180, 15, true );
			Check( map, game, "pistol/automag", 12, 36, "latch-zoom", 1, 180, 16, true );
			Check( map, game, "rifle/covenant_carbine", 18, 54, "latch-zoom", 1, 180, 10, true );
			Check( map, game, "rifle/spike_rifle", 40, 120, "spew", 0, 25, 9, false );
			Check( map, game, "rifle/sniper_rifle", 4, 12, "latch", 1, 1200, 80, true );
			Check( map, game, "rifle/shotgun", 6, 18, "latch", 1, 480, 10, false );
			tested++;
		}
		Skip.If( tested == 0, $"no multiplayer maps match {Tier2Settings.MapsVariable}" );
	}

	static void CheckSpartan( CacheFile map )
	{
		var player = PlayerDamage.Read( map );
		Assert.NotNull( player );
		Assert.Equal( 45, player.MaximumVitality );
		Assert.Equal( 70, player.MaximumShieldVitality );
		Assert.Equal( 10, player.StunTime );
		Assert.Equal( 5, player.ShieldStunTime );
		Assert.Equal( 0.2f, player.HealthRechargeVelocity );
		Assert.Equal( 0.5f, player.ShieldRechargeVelocity );
		Assert.Equal( 1, player.RechargeFraction );
		Assert.Equal( "hard_metal_thin_hum_masterchief", player.BodyMaterial );
		Assert.Equal( "energy_shield_thin_hum_masterchief", player.ShieldMaterial );
		Assert.Equal( 1, player.ShieldMultiplier( "bullet_fast", "" ) );
		Assert.Equal( 1.5f, player.ShieldMultiplier( "plasma_slow", null ) );
		Assert.Equal( 0.35f, player.BodyMultiplier( "plasma_slow", null ) );
		Assert.Equal( 0, player.BodyMultiplier( "bullet_fast", "emp" ) );
		Assert.Equal( 1, player.BodyMultiplier( null, "unknown" ) );
		var shield = player.Hit( 100, 100, 6, "bullet_fast", null, true );
		Assert.False( shield.Headshot );
		Assert.Equal( 6f * 100 / 115, shield.Damage, 4 );
		Assert.Equal( player.ShieldMaterial, shield.Material );
		var body = player.Hit( 30, 100, 6, "bullet_fast", null, true );
		Assert.True( body.Headshot );
		Assert.True( body.Damage >= 30 );
		Assert.Equal( player.BodyMaterial, body.Material );
		// The portion left after breaking the shield uses the body's multiplier.
		var crossing = player.Hit( 60, 115, 20, "plasma_slow", null, false );
		Assert.Equal( 15 + 10 * 0.35f, crossing.Damage, 4 );
		// onlyHurtsShields stops at shield depletion; skipsShields hits body directly.
		var empOnly = player.Hit( 60, 115, 100, "plasma_slow", null, false, onlyHurtsShields: true );
		Assert.Equal( 15f, empOnly.Damage, 4 );
		var bypass = player.Hit( 100, 115, 20, "bullet_fast", null, true, skipsShields: true );
		Assert.True( bypass.Headshot );
		Assert.Equal( player.BodyMaterial, bypass.Material );
	}

	static void Check( CacheFile map, JsonElement game, string folder, int capacity, int initial, string behavior, int burst, float velocity, float damage, bool headshots )
	{
		var path = $"objects/weapons/{folder}/{Path.GetFileName( folder )}.weap";
		Assert.True( game.GetProperty( "Weapons" ).TryGetProperty( path, out var weapon ), $"{map.Name} lacks {path}" );
		CheckReference( map, weapon, "Model", "hlmt" );
		var view = weapon.GetProperty( "FirstPerson" )[0];
		CheckReference( map, view, "FirstPersonModel", "mode" );
		CheckReference( map, view, "FirstPersonAnimations", "jmad" );

		var trigger = weapon.GetProperty( "NewTriggers" )[0];
		Assert.Equal( behavior, trigger.GetProperty( "Behavior" ).GetString() );
		var barrel = weapon.GetProperty( "Barrels" )[trigger.GetProperty( "PrimaryBarrel" ).GetInt32()];
		Assert.Equal( new[] { burst, burst }, barrel.GetProperty( "ShotsPerFire" ).Deserialize<int[]>() );
		Assert.True( barrel.GetProperty( "RoundsPerSecond" )[0].GetSingle() > 0 );
		CheckReference( map, barrel.GetProperty( "FiringEffects" )[0], "FiringEffect", "effe" );
		var magazine = weapon.GetProperty( "Magazines" )[barrel.GetProperty( "Magazine" ).GetInt32()];
		Assert.Equal( capacity, magazine.GetProperty( "RoundsLoadedMaximum" ).GetInt32() );
		Assert.Equal( initial, magazine.GetProperty( "RoundsTotalInitial" ).GetInt32() );
		Assert.Equal( folder == "rifle/shotgun" ? 1 : capacity, magazine.GetProperty( "RoundsReloaded" ).GetInt32() );

		var projectile = game.GetProperty( "Projectiles" ).GetProperty( barrel.GetProperty( "Projectile" ).GetString() ).Deserialize<WeaponProjectile>();
		Assert.Equal( velocity, projectile.Speed( 0 ) );
		if ( folder == "rifle/shotgun" )
		{
			Assert.True( projectile.Instant );
			var cone = Assert.Single( projectile.ConicalSpread );
			Assert.Equal( 15, cone.Count );
			Assert.Equal( 7.5f, cone.Spread );
			Assert.Equal( 0.5f, projectile.DamageScale( 3 ) );
		}
		if ( folder == "rifle/spike_rifle" )
		{
			Assert.False( projectile.Instant );
			Assert.EndsWith( "/spike_rifle/fx/projectile.effe", projectile.Trail );
			Assert.Equal( 17.5f, projectile.Speed( 6 ) );
		}
		var hit = game.GetProperty( "DamageEffects" ).GetProperty( projectile.ImpactDamage );
		Assert.Equal( new[] { damage, damage }, hit.GetProperty( "DamageUpperBound" ).Deserialize<float[]>() );
		Assert.Equal( headshots, hit.GetProperty( "Flags" ).Deserialize<string[]>().Contains( "can cause headshots" ) );
		Assert.DoesNotContain( "can cause headshots", hit.GetProperty( "EffectFlags" ).Deserialize<string[]>() );
	}

	static void CheckReference( CacheFile map, JsonElement entry, string field, string group )
	{
		var reference = entry.GetProperty( field ).GetString();
		Assert.EndsWith( "." + group, reference );
		var path = Path.ChangeExtension( reference, null ).Replace( '/', '\\' );
		Assert.True( map.FindTag( path, group ) is { Address: not 0 }, $"{map.Name} lacks {reference}" );
	}
}
