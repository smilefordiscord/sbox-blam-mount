using Blam.Halo3;
using Blam.Halo3.Tags;
using Blam.Tests.Support;
using Xunit;

namespace Blam.Tests.Tier2;

[Trait( "Category", "Mcc" ), Collection( Tier2Settings.Collection )]
public sealed class Halo3HudTests
{
	[SkippableFact]
	public void MultiplayerWidgetsResolveTheirOwnSpritePages()
	{
		Tier2Settings.SkipUnlessEnabled();
		Skip.If( Mcc.Game( "halo3" ) is null, "Halo 3 isn't installed" );
		var tested = 0;
		foreach ( var path in Directory.EnumerateFiles( Mcc.MapsDirectory( "halo3" ), "*.map" ).Where( Tier2Settings.Includes ) )
		{
			using var map = CacheFile.Open( path );
			if ( !map.HasTags || map.Type != CacheType.Multiplayer ) continue;
			var data = new WeaponHudData();
			data.Collect( map );
			Assert.Equal( 10, BitmapTag.ImagesOf( data.Digits ).Count );
			foreach ( var weapon in map.TagsOf( "weap" ).Where( w => w.Path?.StartsWith( @"objects\weapons\" ) == true ) )
			{
				var tag = weapon.Data.Reference( 0x408 );
				if ( tag is null || tag.Path.EndsWith( @"\unarmed" ) ) continue;
				var hud = data.Get( tag.Path.Replace( '\\', '/' ) + ".chdt" );
				Assert.NotNull( hud );
				Assert.True( hud.Widgets.Any( w => w.Shader == HudShader.Crosshair && w.Visible( -1, false ) ), weapon.Path );
				foreach ( var widget in hud.Widgets )
				{
					if ( widget.Sprite is not { } sprite ) continue;
					Assert.Same( map, sprite.Bitmap.Cache );
					Assert.True( sprite.Width > 0 && sprite.Height > 0 );
					Assert.True( sprite.Left >= 0 && sprite.Top >= 0 && sprite.Right <= 1 && sprite.Bottom <= 1 );
				}
			}

			var rifle = data.Get( "ui/chud/assault_rifle.chdt" );
			var sight = Assert.Single( rifle.Widgets, w => w.Shader == HudShader.Crosshair );
			Assert.Equal( (120, 118), (sight.Sprite.Width, sight.Sprite.Height) );
			Assert.False( sight.Visible( 0, false ) );
			Assert.Contains( rifle.Widgets, w => w.Shader == HudShader.Meter && w.Input == HudInput.Loaded );
			var scope = Assert.Single( data.Get( "ui/chud/sniper_rifle.chdt" ).Widgets, w => w.Extend );
			Assert.True( scope.MirrorX && scope.MirrorY );
			Assert.False( scope.Visible( -1, false ) );
			Assert.True( scope.Visible( 0, false ) && scope.Visible( 1, false ) );
			Assert.Equal( new[] { 5, 10 }, data.Get( "ui/chud/sniper_rifle.chdt" ).Widgets.Where( w => w.ZoomLabel > 0 ).Select( w => w.ZoomLabel ) );
			var sniper = data.Get( "ui/chud/sniper_rifle.chdt" ).Widgets.Where( w => w.Shader == HudShader.Crosshair ).ToArray();
			Assert.Single( sniper, w => w.Visible( 0, false ) );
			Assert.Equal( 2, sniper.Count( w => w.Visible( 0, false, HudTarget.Headshot ) ) );
			Assert.Contains( data.Get( "ui/chud/beam_rifle.chdt" ).Widgets,
				w => w.Anchor == HudAnchor.Crosshair && w.Input == HudInput.Heat && w.Visible( 1, false ) );
			var plasma = data.Get( "ui/chud/plasma_pistol.chdt" );
			foreach ( var left in new[] { false, true } )
			{
				Assert.Single( plasma.Widgets, w => w.Input == HudInput.Heat && w.Visible( -1, left ) );
				Assert.Single( plasma.Widgets, w => w.Input == HudInput.Battery && w.Visible( -1, left ) );
				var normal = Assert.Single( plasma.Widgets, w => w.Shader == HudShader.Crosshair && w.Visible( -1, left ) );
				var charged = Assert.Single( plasma.Widgets, w => w.Shader == HudShader.Crosshair && w.Visible( -1, left, HudTarget.PlasmaTrack ) );
				Assert.True( charged.ScaleX < normal.ScaleX );
			}
			var unit = data.Get( "ui/chud/spartan.chdt" );
			Assert.Equal( new[] { 0, 1, 2, 3 }, unit.Widgets.Where( w => w.Input == HudInput.GrenadeCount ).Select( w => w.Grenade ) );
			tested++;
		}
		Skip.If( tested == 0, $"no multiplayer maps match {Tier2Settings.MapsVariable}" );
	}
}
