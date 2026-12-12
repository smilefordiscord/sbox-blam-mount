using Blam.Halo3;
using Blam.Halo3.Tags;
using Blam.Tests.Support;
using Xunit;

namespace Blam.Tests.Tier2;

[Trait( "Category", "Mcc" ), Collection( Tier2Settings.Collection )]
public sealed class Halo3FirstPersonTests
{
	[SkippableFact]
	public void SpartanViews()
	{
		Tier2Settings.SkipUnlessEnabled();
		Skip.If( Mcc.Game( "halo3" ) is null, "Halo 3 isn't installed" );
		var tested = 0;
		ResourceFiles.Open();
		try
		{
			foreach ( var path in Directory.EnumerateFiles( Mcc.MapsDirectory( "halo3" ), "*.map" ).Where( Tier2Settings.Includes ) )
			{
				using var cache = CacheFile.Open( path );
				if ( !cache.HasTags || cache.Type != CacheType.Multiplayer ) continue;
				CheckViews( cache );
				var firing = new EffectTag( cache.FindTag( @"objects\weapons\rifle\assault_rifle\fx\firing", "effe" ) );
				var systems = firing.Events.SelectMany( e => e.ParticleSystems ).ToList();
				Assert.Contains( systems, s => s.CameraMode == 1 && EffectTag.VisibleInCamera( s.CameraMode, true ) );
				Assert.Contains( systems, s => s.CameraMode == 2 && EffectTag.VisibleInCamera( s.CameraMode, false ) );
				Assert.DoesNotContain( systems, s => s.CameraMode == 2 && EffectTag.VisibleInCamera( s.CameraMode, true ) );
				Assert.DoesNotContain( systems, s => s.CameraMode == 1 && EffectTag.VisibleInCamera( s.CameraMode, false ) );
				tested++;
			}
		}
		finally
		{
			ResourceFiles.Close();
		}
		Skip.If( tested == 0, $"no multiplayer maps match {Tier2Settings.MapsVariable}" );
	}

	static void CheckViews( CacheFile cache )
	{
		var arms = FirstPersonWeapon.SpartanArms( cache );
		Assert.NotNull( arms );
		Assert.True( new RenderModelTag( arms ).Geometry().Load() );
		string[] magazines = [ "assault_rifle", "battle_rifle", "magnum", "automag", "smg", "smg_silenced", "shotgun",
			"covenant_carbine", "sniper_rifle", "spike_rifle", "needler", "brute_shot", "excavator", "rocket_launcher", "flak_cannon" ];
		string[] energy = [ "plasma_pistol", "plasma_rifle", "plasma_rifle_red", "spartan_laser", "beam_rifle", "sentinel_gun" ];
		string[] melee = [ "energy_blade", "gravity_hammer" ];
		foreach ( var name in magazines.Concat( energy ).Concat( melee ) )
		{
			var tag = cache.TagsOf( "weap" ).Single( t => t.Path.EndsWith( @"\" + name, StringComparison.Ordinal ) );
			var view = FirstPersonWeapon.Find( tag, arms );
			Assert.NotNull( view );
			Assert.True( view.Weapon.Geometry().Load() );
			foreach ( var clip in view.Actions.Values.Distinct() )
				Assert.Equal( view.Weapon.Nodes.Count, view.Pose( clip, clip.FrameCount - 1, arms: false ).Length );
			var labels = new List<string> { "idle", "ready", "throw_grenade", "melee_strike_1" };
			if ( magazines.Contains( name ) ) labels.AddRange( [ "fire_1", "reload_empty", "reload_full" ] );
			if ( energy.Contains( name ) ) labels.AddRange( [ "fire_1", "o_h_exit" ] );
			if ( melee.Contains( name ) ) labels.AddRange( [ "melee_lunge", "melee_lunge_airborne", "melee_lunge_unaimed", "melee_dash", "melee_dash_airborne" ] );
			if ( name == "plasma_pistol" ) labels.AddRange( [ "overcharged", "overheating", "overheated", "fire_2" ] );
			if ( name == "spartan_laser" ) labels.AddRange( [ "button_press", "fire_2" ] );
			foreach ( var action in labels )
			{
				var clip = view.Actions[action];
				var root = view.Pose( clip, 0, arms: false )[0];
				Assert.InRange( root.Rotation.Length(), 0.999f, 1.001f );
				Assert.InRange( root.Translation.Length(), 0.01f, 1f );
				Assert.Equal( view.Arms.Nodes.Count, view.Pose( clip, clip.FrameCount - 1, arms: true ).Length );
				if ( action == "idle" )
				{
					Assert.True( root.Translation.X > 0 );
					Assert.True( root.Translation.Y < 0, name );
				}
			}
			if ( name is "assault_rifle" or "battle_rifle" )
			{
				var reload = view.Actions["reload_empty"];
				Assert.Equal( 58, reload.FrameCount );
				Assert.Equal( 34, FirstPersonWeapon.EventFrame( reload, 0 ) );
				Assert.Equal( 52, FirstPersonWeapon.EventFrame( reload, 4 ) );
			}
			if ( magazines.Contains( name ) )
				foreach ( var action in new[] { "ready", "reload_empty", "melee_strike_1" } )
					Assert.StartsWith( @"sound\", FirstPersonWeapon.Sounds( view.Actions[action] ).First( s => s.Frame == 0 ).Path );
			if ( name == "energy_blade" )
				Assert.Equal( 2, FirstPersonWeapon.Sounds( view.Actions["melee_lunge"] ).Count( s => s.ForHand( left: false ) ) );
			if ( name == "shotgun" )
				Assert.Same( view.Actions["reload_continue_full"], view.Actions["reload_continue_empty"] );
			if ( name == "needler" )
			{
				Assert.Equal( 29, view.Ammunition.FrameCount );
				Assert.All( view.Weapon.Nodes.Skip( 1 ), node => Assert.Equal( 0, node.Parent ) );
				Assert.All( view.AmmunitionPose( 0 ).Skip( 1 ), p => Assert.True( p.Scale < 1 ) );
				Assert.All( view.AmmunitionPose( 28 ).Skip( 1 ), p => Assert.Equal( 1, p.Scale ) );
			}
			if ( name is "magnum" or "smg" or "spike_rifle" or "excavator" or "plasma_pistol" or "plasma_rifle" or "plasma_rifle_red" )
				CheckDual( view, name );

			// Verify Halo 3 weapon sway overlays, moving bob, pitch_and_turn blend screen, and hand offsets.
			Assert.NotNull( view.Overlays.Moving );
			Assert.NotNull( view.Overlays.Overlays );
			Assert.True( view.Overlays.Overlays.FrameCount >= 9, name );
			Assert.NotNull( view.Overlays.PitchAndTurn );
			Assert.NotNull( view.Overlays.PitchAndTurnBounds );
			var handOffset = view.WeaponHandOffset( view.Actions["idle"], 0, left: false );
			Assert.InRange( handOffset.Rotation.Length(), 0.999f, 1.001f );
			if ( name == "gravity_hammer" )
				Assert.Contains( FirstPersonWeapon.Effects( view.Actions["melee_strike_1"] ),
					e => e.Path.EndsWith( "fp_gravity_hammer_impact", StringComparison.OrdinalIgnoreCase ) );

			// Verify every weapon resolves a schematic glyph and frames cleanly into a 512x256 icon.
			var glyphSource = WeaponGlyph.Find( tag );
			Assert.NotNull( glyphSource );
			var glyph = WeaponGlyph.Read( cache, glyphSource.Value );
			Assert.NotNull( glyph );
			var (rgba, iconW, iconH) = Blam.WeaponIcon.Frame( glyph.Value.Rgba, glyph.Value.Width, glyph.Value.Height, mirror: false );
			Assert.Equal( Blam.WeaponIcon.Width, iconW );
			Assert.Equal( Blam.WeaponIcon.Height, iconH );
			Assert.True( rgba.Where( ( _, idx ) => idx % 4 == 3 ).Any( a => a > 128 ), name );
		}
		foreach ( var name in new[] { "machinegun_turret", "plasma_cannon", "flamethrower", "missile_pod" } )
		{
			var tag = cache.TagsOf( "weap" ).Single( t => t.Path.EndsWith( @"\" + name, StringComparison.Ordinal ) );
			Assert.Null( FirstPersonWeapon.Find( tag, arms ) );
			Assert.NotNull( WeaponGlyph.Find( tag ) );
		}

		// Verify Halo 3 distant fire LOD audio (sncl[15] weapon_fire_lod) preserves dont_play & attack distances.
		var classes = SoundClasses.ForCache( cache );
		var gestalt = SoundGestalt.ForCache( cache );
		Assert.NotNull( classes );
		Assert.NotNull( gestalt );
		var lodClass = classes.Get( 15 );
		Assert.NotNull( lodClass );
		Assert.True( lodClass.DontPlayDistance >= 3f );
		Assert.True( lodClass.AttackDistance > lodClass.DontPlayDistance );
		Assert.True( lodClass.MaxPerTag > 0 && lodClass.MaxPerObject > 0 );
		var arLod = cache.FindTag( @"sound\weapons\assault_rifle\assault_rifle_lod_far", "snd!" );
		Assert.NotNull( arLod );
		var (dontPlay, attack, minDist, maxDist) = new SoundTag( arLod, gestalt ).GetFullDistances( lodClass );
		Assert.True( dontPlay > 0 );
		Assert.True( attack > dontPlay );
		Assert.True( maxDist >= minDist );
	}

	static void CheckDual( FirstPersonWeapon view, string name )
	{
		Assert.Contains( "fire_1", view.DualActions.Keys );
		Assert.Contains( "ready", view.DualActions.Keys );
		Assert.Empty( view.Actions.Values.Intersect( view.DualActions.Values ) );
		foreach ( var clip in view.DualActions.Values.Distinct() )
		{
			foreach ( var left in new[] { true, false } )
			{
				var root = view.Pose( clip, 0, arms: false, dual: true, left: left )[0];
				Assert.InRange( root.Rotation.Length(), 0.999f, 1.001f );
				if ( clip == view.DualActions["idle"] )
					Assert.True( left ? root.Translation.Y > 0 : root.Translation.Y < 0, name );
				var hands = view.Pose( clip, clip.FrameCount - 1, arms: true, dual: true, left: left );
				foreach ( var node in view.Arms.Nodes.Where( node => node.Name.EndsWith( "_upperarm" ) ) )
					Assert.Equal( left == node.Name.StartsWith( "l_" ), hands[node.Index].Scale > 0.1f );
			}
		}
		if ( name == "smg" )
		{
			Assert.Equal( 50, view.Actions["reload_full"].FrameCount );
			Assert.Equal( 110, view.DualActions["reload_full"].FrameCount );
			Assert.Equal( 65, FirstPersonWeapon.EventFrame( view.DualActions["reload_full"], 0 ) );
			var sounds = FirstPersonWeapon.Sounds( view.DualActions["reload_full"] ).ToArray();
			Assert.EndsWith( "_l0", Assert.Single( sounds, s => s.ForHand( left: true ) ).Path );
			Assert.EndsWith( "_r0", Assert.Single( sounds, s => s.ForHand( left: false ) ).Path );
		}
		if ( name == "plasma_rifle" )
			Assert.All( FirstPersonWeapon.Sounds( view.DualActions["o_h_exit"] ), s => Assert.Equal( 11, s.Frame ) );
	}
}
