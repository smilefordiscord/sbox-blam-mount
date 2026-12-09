using System;
using System.Collections.Generic;

namespace Blam;

// Sprite rectangles cut out of decoded RGBA8888 pages and their mip chains, as every game's sprites, particle frames and HUD images need.
// Halo's own mips can't be cropped (sprite rectangles aren't aligned to the mip block sizes), so each smaller level is filtered from the crop, colours weighted by alpha like the tool's "alpha blend" usage so transparent texels don't darken the edges.
public static class RgbaPixels
{
	// A sprite's rectangle (texture coordinates, 0-1) in pixels of a page of the given size, at least one pixel.
	public static (int X, int Y, int Width, int Height) PixelRect( float left, float right, float top, float bottom, int width, int height )
	{
		var x0 = Math.Clamp( (int)MathF.Round( left * width ), 0, width - 1 );
		var y0 = Math.Clamp( (int)MathF.Round( top * height ), 0, height - 1 );
		var x1 = Math.Clamp( (int)MathF.Round( right * width ), x0 + 1, width );
		var y1 = Math.Clamp( (int)MathF.Round( bottom * height ), y0 + 1, height );
		return (x0, y0, x1 - x0, y1 - y0);
	}

	// The rectangle of a decoded RGBA8888 page of the given width.
	public static byte[] Cut( byte[] rgba, int pageWidth, (int X, int Y, int Width, int Height) rect )
	{
		var crop = new byte[rect.Width * rect.Height * 4];
		for ( var y = 0; y < rect.Height; y++ )
			Array.Copy( rgba, ((rect.Y + y) * pageWidth + rect.X) * 4, crop, y * rect.Width * 4, rect.Width * 4 );
		return crop;
	}

	// The full mip chain of an RGBA8888 image down to 1x1, largest first, starting with the image itself; odd sizes round down and the last row or column of an odd level is folded into its neighbor.
	public static List<byte[]> MipChain( byte[] rgba, int width, int height )
	{
		var levels = new List<byte[]> { rgba };
		while ( width > 1 || height > 1 )
		{
			var w = Math.Max( 1, width / 2 );
			var h = Math.Max( 1, height / 2 );
			var previous = levels[^1];
			var next = new byte[w * h * 4];

			for ( var y = 0; y < h; y++ )
			for ( var x = 0; x < w; x++ )
			{
				// The source texels this one covers: 2x2, or 3 wide/high at the end of an odd row/column.
				var x0 = Math.Min( x * 2, width - 1 );
				var y0 = Math.Min( y * 2, height - 1 );
				var x1 = x == w - 1 ? width - 1 : Math.Min( x0 + 1, width - 1 );
				var y1 = y == h - 1 ? height - 1 : Math.Min( y0 + 1, height - 1 );

				float r = 0, g = 0, b = 0, a = 0, plainR = 0, plainG = 0, plainB = 0;
				var count = 0;
				for ( var sy = y0; sy <= y1; sy++ )
				for ( var sx = x0; sx <= x1; sx++ )
				{
					var i = (sy * width + sx) * 4;
					var alpha = previous[i + 3];
					r += previous[i] * alpha;
					g += previous[i + 1] * alpha;
					b += previous[i + 2] * alpha;
					a += alpha;
					plainR += previous[i];
					plainG += previous[i + 1];
					plainB += previous[i + 2];
					count++;
				}

				var o = (y * w + x) * 4;
				if ( a > 0 )
				{
					next[o] = (byte)MathF.Round( r / a );
					next[o + 1] = (byte)MathF.Round( g / a );
					next[o + 2] = (byte)MathF.Round( b / a );
				}
				else
				{
					next[o] = (byte)MathF.Round( plainR / count );
					next[o + 1] = (byte)MathF.Round( plainG / count );
					next[o + 2] = (byte)MathF.Round( plainB / count );
				}
				next[o + 3] = (byte)MathF.Round( a / count );
			}

			levels.Add( next );
			width = w;
			height = h;
		}

		return levels;
	}
}
