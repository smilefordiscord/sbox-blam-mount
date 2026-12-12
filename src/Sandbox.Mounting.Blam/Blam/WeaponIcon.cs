using System;

namespace Blam;

// A weapon glyph made into a Sandbox inventory icon, drawn as Sandbox's icon tool draws its own: 512x256, the weapon centred with a tenth to spare around the longer fit, facing left, white with only alpha (the HUD tints it), Halo's strokes only (no fill: stock icons are dark inside).
// The strokes are the glyph's opacity above its fill's, scaled up bilinearly, so Halo's own antialiasing is kept.
public static class WeaponIcon
{
	public const int Width = 512;
	public const int Height = 256;

	const float Padding = 1.1f;

	public static (byte[] Rgba, int Width, int Height) Frame( byte[] glyph, int width, int height, bool mirror = true )
	{
		// Halo's glyphs are opaque strokes over one fainter fill (CE 59 of 230, Halo 2 119 of 255): the commonest opacity between a tenth and 60% of the strongest.
		var max = 0;
		var counts = new int[256];
		for ( var i = 3; i < glyph.Length; i += 4 )
		{
			max = Math.Max( max, glyph[i] );
			counts[glyph[i]]++;
		}
		var fill = 0;
		for ( var a = max / 10 + 1; a <= max * 6 / 10; a++ )
		{
			if ( counts[a] > counts[fill] || fill == 0 && counts[a] > 0 )
				fill = a;
		}
		var strokes = new float[width * height];
		for ( var i = 0; i < strokes.Length; i++ )
			strokes[i] = max > fill ? Math.Clamp( (glyph[i * 4 + 3] - fill) / (float)(max - fill), 0, 1 ) : 0;

		var scale = Height / (Math.Max( height, width / 2f ) * Padding);
		var left = (Width - width * scale) / 2;
		var top = (Height - height * scale) / 2;

		var alpha = new float[Width * Height];
		for ( var y = 0; y < Height; y++ )
		{
			for ( var x = 0; x < Width; x++ )
			{
				var u = (x + 0.5f - left) / scale - 0.5f;
				var v = (y + 0.5f - top) / scale - 0.5f;
				var i = y * Width + x;
				alpha[i] = Sample( strokes, width, height, u, v );
			}
		}

		// CE and Halo 2 glyphs face right while Sandbox's icons face left; Halo 3's already face left.
		var rgba = new byte[Width * Height * 4];
		for ( var y = 0; y < Height; y++ )
		{
			for ( var x = 0; x < Width; x++ )
			{
				var destX = mirror ? Width - 1 - x : x;
				var o = (y * Width + destX) * 4;
				rgba[o] = rgba[o + 1] = rgba[o + 2] = 255;
				rgba[o + 3] = (byte)MathF.Round( Math.Clamp( alpha[y * Width + x], 0, 1 ) * 255 );
			}
		}

		return (rgba, Width, Height);
	}

	static float Sample( float[] map, int width, int height, float u, float v )
	{
		var x0 = (int)MathF.Floor( u );
		var y0 = (int)MathF.Floor( v );
		var fx = u - x0;
		var fy = v - y0;
		float At( int x, int y ) => x < 0 || y < 0 || x >= width || y >= height ? 0 : map[y * width + x];
		return (At( x0, y0 ) * (1 - fx) + At( x0 + 1, y0 ) * fx) * (1 - fy) + (At( x0, y0 + 1 ) * (1 - fx) + At( x0 + 1, y0 + 1 ) * fx) * fy;
	}
}
