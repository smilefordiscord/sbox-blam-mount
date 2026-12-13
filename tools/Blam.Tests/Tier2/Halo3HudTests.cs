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
			Assert.NotNull( data.Palette );
			Assert.Equal( 28, data.Palette.Length );
			Assert.Equal( 0x005DA9FFu, data.ResolveColor( 16, 0, 0, 0, 0 ) );
			var binocMask = Assert.Single( unit.Widgets, w => w.Anchor == HudAnchor.Center && w.Extend );
			Assert.Equal( 0u, data.ResolveColor( binocMask.ColorInputA, binocMask.CustomColorA, binocMask.CustomColorB, binocMask.CustomColorC, binocMask.CustomColorD ) );
			Assert.Equal( 0u, data.ResolveColor( binocMask.ColorInputB, binocMask.CustomColorA, binocMask.CustomColorB, binocMask.CustomColorC, binocMask.CustomColorD ) );
			Assert.Equal( 0u, data.ResolveColor( binocMask.ColorInputC, binocMask.CustomColorA, binocMask.CustomColorB, binocMask.CustomColorC, binocMask.CustomColorD ) );
			Assert.Contains( unit.Widgets, w => w.Anchor == HudAnchor.Center && w.Input == HudInput.Yaw && w.Wrap );
			Assert.Contains( unit.Widgets, w => w.Anchor == HudAnchor.Center && w.Input == HudInput.Pitch && w.Wrap );
			tested++;
		}
		Skip.If( tested == 0, $"no multiplayer maps match {Tier2Settings.MapsVariable}" );
	}

	[SkippableFact]
	public void HighResScopesLoadFromHalo2WhenInstalled()
	{
		Tier2Settings.SkipUnlessEnabled();
		var h2 = Mcc.Game( "halo2" );
		Skip.If( h2 is null, "Halo 2 isn't installed" );
		var scopes = HighResScopes.LoadFromMcc( Path.GetDirectoryName( h2 ) );
		Assert.Equal( 6, scopes.Count );
		Assert.True( scopes.TryGet( @"ui\chud\bitmaps\scopes\battle_rifle_scope", 0, out var brMask ) );
		Assert.Equal( (246, 242), (brMask.Width, brMask.Height) );
		Assert.Equal( 0, brMask.Rgba[3] ); // center of scope is transparent
		Assert.True( brMask.Rgba[^1] > 100 ); // outer corner is vignette
		Assert.True( scopes.TryGet( @"ui\chud\bitmaps\scopes\battle_rifle_scope_elements", 0, out var brH ) );
		Assert.Equal( (194, 60), (brH.Width, brH.Height) );
		Assert.True( scopes.TryGet( @"ui\chud\bitmaps\scopes\battle_rifle_scope_elements", 1, out var brV ) );
		Assert.Equal( (42, 192), (brV.Width, brV.Height) );
		Assert.True( scopes.TryGet( @"ui\chud\bitmaps\scopes\battle_rifle_scope_elements", 2, out var brD ) );
		Assert.Equal( (162, 124), (brD.Width, brD.Height) );
		Assert.True( scopes.TryGet( @"ui\chud\bitmaps\scopes\sniper_rifle_scope", 0, out var sniper ) );
		Assert.Equal( (392, 246), (sniper.Width, sniper.Height) );
		Assert.True( scopes.TryGet( @"ui\chud\bitmaps\scopes\carbine_scope", 0, out var carbine ) );
		Assert.Equal( (388, 270), (carbine.Width, carbine.Height) );
	}
}
