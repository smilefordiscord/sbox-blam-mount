using System;
using System.Linq;

namespace Blam;

// A weapon glyph made into a Sandbox inventory icon, drawn as Sandbox's icon tool draws its own: 512x256, the weapon centred with a tenth to spare around the longer fit, facing left, white with only alpha (the HUD tints it), with an outline around the silhouette.
// The glyph is redrawn at that size from its strokes and its silhouette, each picked out at the glyph's own resolution, so edges stay crisp and strokes stay solid when the HUD draws it small (its glow comes from solid pixels).
public static class WeaponIcon
{
	public const int Width = 512;
	public const int Height = 256;

	const float Padding = 1.1f;

	// Sandbox's highlight outline, in icon pixels.
	const float Outline = 3.5f;

	public static (byte[] Rgba, int Width, int Height) Frame( byte[] glyph, int width, int height )
	{
		// Halo's glyphs are bright strokes over a fainter fill; the fill keeps its own opacity.
		var max = 0;
		for ( var i = 3; i < glyph.Length; i += 4 )
			max = Math.Max( max, glyph[i] );
		var silhouette = new float[width * height];
		var strokes = new float[width * height];
		var fills = new int[256];
		for ( var i = 0; i < silhouette.Length; i++ )
		{
			var a = glyph[i * 4 + 3];
			silhouette[i] = a > max * 0.1f ? 1 : 0;
			strokes[i] = a > max * 0.5f ? 1 : 0;
			if ( a > max * 0.1f && a <= max * 0.5f )
				fills[a]++;
		}
		var fill = Array.IndexOf( fills, fills.Max() ) / 255f;

		var scale = Height / (Math.Max( height, width / 2f ) * Padding);
		var left = (Width - width * scale) / 2;
		var top = (Height - height * scale) / 2;

		var inside = new float[Width * Height];
		var alpha = new float[Width * Height];
		for ( var y = 0; y < Height; y++ )
		{
			for ( var x = 0; x < Width; x++ )
			{
				var u = (x + 0.5f - left) / scale - 0.5f;
				var v = (y + 0.5f - top) / scale - 0.5f;
				var i = y * Width + x;
				inside[i] = Crisp( Sample( silhouette, width, height, u, v ) );
				alpha[i] = Math.Max( Crisp( Sample( strokes, width, height, u, v ) ), inside[i] * fill );
			}
		}

		AddOutline( inside, alpha );

		// Mirrored: Halo's glyphs face right, Sandbox's icons left.
		var rgba = new byte[Width * Height * 4];
		for ( var y = 0; y < Height; y++ )
		{
			for ( var x = 0; x < Width; x++ )
			{
				var o = (y * Width + Width - 1 - x) * 4;
				rgba[o] = rgba[o + 1] = rgba[o + 2] = 255;
				rgba[o + 3] = (byte)MathF.Round( Math.Clamp( alpha[y * Width + x], 0, 1 ) * 255 );
			}
		}

		return (rgba, Width, Height);
	}

	// A ring of Outline pixels around the silhouette, antialiased by the distance to its nearest inside pixel.
	static void AddOutline( float[] inside, float[] alpha )
	{
		var reach = (int)MathF.Ceiling( Outline + 1 );
		for ( var y = 0; y < Height; y++ )
		{
			for ( var x = 0; x < Width; x++ )
			{
				var i = y * Width + x;
				if ( inside[i] >= 0.5f )
					continue;

				var nearest = float.MaxValue;
				for ( var dy = -reach; dy <= reach; dy++ )
				{
					var sy = y + dy;
					if ( sy < 0 || sy >= Height )
						continue;
					for ( var dx = -reach; dx <= reach; dx++ )
					{
						var sx = x + dx;
						if ( sx >= 0 && sx < Width && inside[sy * Width + sx] >= 0.5f )
							nearest = Math.Min( nearest, dx * dx + dy * dy );
					}
				}

				var coverage = Math.Clamp( Outline + 0.5f - MathF.Sqrt( nearest ), 0, 1 );
				alpha[i] = Math.Max( alpha[i], coverage );
			}
		}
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

	// The upscaled mask's edge, kept about a pixel wide.
	static float Crisp( float value )
	{
		var t = Math.Clamp( (value - 0.4f) / 0.2f, 0, 1 );
		return t * t * (3 - 2 * t);
	}
}
