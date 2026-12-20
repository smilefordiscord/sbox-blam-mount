using System.Text.Json;
using Blam.Halo3;
using Blam.Halo3.TagData;
using Blam.Halo3.Tags;
using Blam.Tests.Support;
using Xunit;

namespace Blam.Tests.Tier2;

[Trait( "Category", "Mcc" ), Collection( Tier2Settings.Collection )]
public sealed class Halo3ProjectileTests
{
	[SkippableFact]
	public void MultiplayerProjectileResponsesAndEffectsResolve()
	{
		Tier2Settings.SkipUnlessEnabled();
		Skip.If( Mcc.Game( "halo3" ) is null, "Halo 3 isn't installed" );
		var tested = 0;
		using var store = new ResourceStore();
		foreach ( var path in Directory.EnumerateFiles( Mcc.MapsDirectory( "halo3" ), "*.map" ).Where( Tier2Settings.Includes ) )
		{
			using var map = CacheFile.Open( path, Gen3Game.Halo3, store );
			if ( !map.HasTags || map.Type != CacheType.Multiplayer ) continue;
			var tags = map.Tags.Where( t => t.Address != 0 && t.Path is not null )
				.ToLookup( t => t.ToString().Replace( '\\', '/' ) );
			WeaponProjectile Read( string name )
			{
				var entry = Assert.Single( map.TagsOf( "proj" ), x => x.Path?.StartsWith( @"objects\weapons\" ) == true
					&& Path.GetFileName( x.Path.Replace( '\\', '/' ) ) == name );
				var p = JsonSerializer.Deserialize<WeaponProjectile>( TagExport.Tag( entry ) );
				foreach ( var key in new[] { p.ImpactDamage, p.DetonationDamage, p.AttachedDetonationDamage,
					p.SuperDetonationDamage, p.SuperAttachedDetonationDamage, p.SuperDetonation,
					p.DetonationEffectAirborne, p.DetonationEffectGround }.Where( x => x is not null ) )
					Assert.True( tags.Contains( key ), $"{map.Name} lacks {key}" );
				return p;
			}

			var needle = Read( "needler_shard" );
			Assert.Equal( 7, needle.SuperDetonationProjectileCount );
			Assert.Equal( 0.35f, needle.SuperDetonationTime );
			Assert.NotNull( needle.SuperAttachedDetonationDamage );
			Assert.True( needle.GuidedAngularVelocityLower > 0 );
			Assert.Equal( "attach", needle.Material( null, _ => null ).Select( true, true, 11, 30, 0 ) );
			Assert.Equal( 1, needle.EffectScale( "attached", false, 1 ) );
			Assert.Equal( 0, needle.EffectScale( "attached", true, 1 ) );
			Assert.Null( needle.TrailAttachment( true ) );
			var flame = Read( "flamethrower_stream" );
			Assert.EndsWith( "projectile.effe", flame.TrailAttachment( false ).Type );
			Assert.EndsWith( "secondary_loop.effe", flame.TrailAttachment( true ).Type );
			Assert.Equal( 0.5f, flame.EffectScale( "range_remaining", false, flame.MaximumRange / 2 ) );
			var rocket = Read( "rocket" );
			Assert.Equal( "exhaust", rocket.TrailAttachment( false ).Marker );
			Assert.Equal( 0, rocket.EffectScale( "acceleration_range", false, 0 ) );
			Assert.Equal( 1, rocket.EffectScale( "acceleration_range", false, rocket.MaximumRange ) );
			var rifle = Read( "assault_rifle_bullet" );
			var trail = new EffectTag( tags[rifle.Trail].First() );
			var burst = Assert.Single( trail.Events );
			Assert.True( burst.Duration.X < 1f / 30 );
			Assert.Contains( burst.Parts, part => ContrailTag.IsContrail( part.Type ) );
			var plasma = Read( "plasma_grenade" );
			var response = plasma.Material( "energy_shield_thin", _ => null );
			Assert.Equal( "attach", response.Select( true, true, 10, 90, 0 ) );
			Assert.Equal( "bounce", response.Select( false, false, 10, 90, 0 ) );
			Assert.Equal( 0.9f, plasma.Fuse( 0, true ) );
			var frag = Read( "frag_grenade" );
			Assert.False( frag.StartsTimer( true, false, false ) );
			Assert.True( frag.StartsTimer( true, true, false ) );
			Assert.Equal( 0.5f, frag.Fuse( 0, false ) );
			foreach ( var name in new[] { "claymore_grenade", "firebomb_grenade" } )
			{
				var effect = new EffectTag( tags[Read( name ).DetonationEffectGround].First() );
				Assert.Contains( effect.Events.SelectMany( e => e.Parts ), p => p.Type?.Class.ToString() == "proj" );
			}
			Assert.Equal( 15, Assert.Single( Read( "excavator_shard" ).ConicalSpread ).Count );
			foreach ( var name in new[] { "rocket", "grenade", "flak_bolt", "spartan_laser_beam", "missile_pod_missile" } )
				Assert.NotNull( Read( name ).DetonationDamage );
			foreach ( var name in new[] { "plasma_pistol_charged_bolt", "beam_rifle_beam", "sentinel_gun_beam", "plasma_cannon_bolt", "flamethrower_stream" } )
				Assert.NotNull( Read( name ).ImpactDamage );
			tested++;
		}
		Skip.If( tested == 0, $"no multiplayer maps match {Tier2Settings.MapsVariable}" );
	}
}

