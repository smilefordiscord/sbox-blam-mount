using System;

namespace Blam;

// A weapon glyph made into a Sandbox inventory icon: centred on a 2:1 canvas with a tenth to spare around the longer fit, so it sits in the weapon bar and kill feed at the size of stock icons.
// Stock icons face left and are white with only alpha (the HUD tints them), so the glyph is mirrored and keeps only its alpha; Halo's grey fills would dull the tint.
public static class WeaponIcon
{
	const float Padding = 1.1f;

	public static (byte[] Rgba, int Width, int Height) Frame( byte[] glyph, int width, int height )
	{
		var canvasHeight = (int)MathF.Ceiling( Math.Max( height, width / 2f ) * Padding );
		var canvasWidth = canvasHeight * 2;
		var rgba = new byte[canvasWidth * canvasHeight * 4];

		for ( var i = 0; i < rgba.Length; i += 4 )
			rgba[i] = rgba[i + 1] = rgba[i + 2] = 255;

		var left = (canvasWidth - width) / 2;
		var top = (canvasHeight - height) / 2;
		for ( var y = 0; y < height; y++ )
		{
			for ( var x = 0; x < width; x++ )
				rgba[((top + y) * canvasWidth + left + width - 1 - x) * 4 + 3] = glyph[(y * width + x) * 4 + 3];
		}

		return (rgba, canvasWidth, canvasHeight);
	}
}
