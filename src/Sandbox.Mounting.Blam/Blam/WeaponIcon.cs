using System;

namespace Blam;

// A weapon glyph framed as Sandbox frames its inventory icons: centred on a 2:1 canvas with a tenth to spare around the longer fit, so Halo's glyphs sit in the weapon bar and kill feed at the size of stock icons.
public static class WeaponIcon
{
	const float Padding = 1.1f;

	public static (byte[] Rgba, int Width, int Height) Frame( byte[] glyph, int width, int height )
	{
		var canvasHeight = (int)MathF.Ceiling( Math.Max( height, width / 2f ) * Padding );
		var canvasWidth = canvasHeight * 2;
		var rgba = new byte[canvasWidth * canvasHeight * 4];

		// Transparent white everywhere, so filtering towards empty texels doesn't darken the glyph's edges.
		for ( var i = 0; i < rgba.Length; i += 4 )
			rgba[i] = rgba[i + 1] = rgba[i + 2] = 255;

		var left = (canvasWidth - width) / 2;
		var top = (canvasHeight - height) / 2;
		for ( var y = 0; y < height; y++ )
		{
			for ( var x = 0; x < width; x++ )
			{
				var source = (y * width + x) * 4;
				if ( glyph[source + 3] == 0 )
					continue;
				Array.Copy( glyph, source, rgba, ((top + y) * canvasWidth + left + x) * 4, 4 );
			}
		}

		return (rgba, canvasWidth, canvasHeight);
	}
}
