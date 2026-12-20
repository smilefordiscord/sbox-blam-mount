using System;
using Blam.Halo3.TagData;
using Blam.Halo3.Tags;

namespace Blam.Halo3;

// The outlined weapon schematic Halo 3's HUD draws: each weapon's chdt references a sequence in
// ui\chud\bitmaps\weapon_scematics (already facing left). Sprites sit in uniform 224x66 cells, so
// pistols are tight-cropped to their non-zero alpha bounds before framing to 512x256.
// Where a game keeps a chdt's widgets and their bitmap widgets (bitmap and sprite index); Reach's widgets are a different structure the weapon HUD can't parse.
public sealed record HudInterfaceOffsets
{
	public int WidgetSize { get; init; } = 0x50;
	public int BitmapWidgets { get; init; } = 0x38;
	public int BitmapWidgetSize { get; init; } = 0x54;
	public int Bitmap { get; init; } = 0x40;
	public int Sprite { get; init; } = 0x50;
	public bool WeaponHud { get; init; } = true;
}

public static class WeaponGlyph
{
	public readonly record struct Source( uint BitmapId, int Image, int Sequence, float Left, float Top, float Right, float Bottom );

	// Finds the weapon's schematic sprite in its chdt HUD interface, or null if none.
	public static Source? Find( TagEntry weapon )
	{
		if ( weapon is not { Address: not 0 } ) return null;
		var hud = weapon.Data.Reference( weapon.Cache.Layouts.Weapon.Offset( "hud interface" ) );
		if ( hud is not { Address: not 0 } ) return null;

		var at = weapon.Cache.Game.Offsets.HudInterface;
		foreach ( var group in hud.Data.Block( 0, at.WidgetSize ) )
		{
			foreach ( var bw in group.Block( at.BitmapWidgets, at.BitmapWidgetSize ) )
			{
				var bitmap = bw.Reference( at.Bitmap );
				if ( bitmap is not { Address: not 0 } || bitmap.Path is null
					|| !bitmap.Path.EndsWith( "weapon_scematics", StringComparison.OrdinalIgnoreCase ) )
					continue;

				var seq = bw.U8( at.Sprite );
				if ( HudSprite.Read( bitmap, seq ) is not { } sprite ) continue;
				return new Source( bitmap.Id, sprite.Image, seq, sprite.Left, sprite.Top, sprite.Right, sprite.Bottom );
			}
		}
		return null;
	}

	// Decodes the schematic sprite and tight-crops it to its non-zero alpha bounds (RGBA8888).
	public static (byte[] Rgba, int Width, int Height)? Read( CacheFile cache, Source source )
	{
		var tag = cache.GetTag( source.BitmapId );
		if ( tag is not { Address: not 0 } ) return null;
		var bitmap = new BitmapTag( tag );
		if ( source.Image < 0 || source.Image >= bitmap.Images.Count ) return null;

		var pixels = BitmapPixels.Read( bitmap.Images[source.Image] );
		if ( pixels is null || pixels.Width <= 0 || pixels.Height <= 0 ) return null;

		var full = BitmapDecoder.ToRgba8888( pixels.Format, pixels.Levels[0][0].Span, pixels.Width, pixels.Height );
		var x0 = Math.Clamp( (int)MathF.Floor( source.Left * pixels.Width ), 0, pixels.Width - 1 );
		var y0 = Math.Clamp( (int)MathF.Floor( source.Top * pixels.Height ), 0, pixels.Height - 1 );
		var x1 = Math.Clamp( (int)MathF.Ceiling( source.Right * pixels.Width ), x0 + 1, pixels.Width );
		var y1 = Math.Clamp( (int)MathF.Ceiling( source.Bottom * pixels.Height ), y0 + 1, pixels.Height );

		// Tight-crop inside the uniform schematic cell so pistols & compact weapons frame at full size.
		int minX = x1, minY = y1, maxX = x0 - 1, maxY = y0 - 1;
		for ( var y = y0; y < y1; y++ )
		{
			var row = y * pixels.Width;
			for ( var x = x0; x < x1; x++ )
			{
				if ( full[(row + x) * 4 + 3] <= 8 ) continue;
				if ( x < minX ) minX = x;
				if ( y < minY ) minY = y;
				if ( x > maxX ) maxX = x;
				if ( y > maxY ) maxY = y;
			}
		}
		if ( maxX < minX || maxY < minY ) return null;

		var w = maxX - minX + 1;
		var h = maxY - minY + 1;
		var cropped = new byte[w * h * 4];
		for ( var y = 0; y < h; y++ )
			Buffer.BlockCopy( full, ((minY + y) * pixels.Width + minX) * 4, cropped, y * w * 4, w * 4 );

		return (cropped, w, h);
	}
}
