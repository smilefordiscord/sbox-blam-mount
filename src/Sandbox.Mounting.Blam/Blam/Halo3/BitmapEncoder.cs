using System;

namespace Blam.Halo3;

// Re-encodes R8G8 bump maps into BC5 instead of 4-byte RGBA (biased like BitmapDecoder's output, read as tex.rg * 2 - 1).
public static class BitmapEncoder
{
	// Two-channel R8G8 (signed or unsigned) to BC5, each channel stored as BitmapDecoder writes it (x * 0.5 + 0.5).
	public static byte[] R8G8ToBc5( ReadOnlySpan<byte> source, int width, int height, bool signed )
	{
		var blocksWide = Math.Max( 1, (width + 3) / 4 );
		var blocksHigh = Math.Max( 1, (height + 3) / 4 );
		var output = new byte[blocksWide * blocksHigh * 16];
		Span<byte> x = stackalloc byte[16];
		Span<byte> y = stackalloc byte[16];
		for ( var by = 0; by < blocksHigh; by++ )
		for ( var bx = 0; bx < blocksWide; bx++ )
		{
			for ( var i = 0; i < 16; i++ )
			{
				// Texels past the edge repeat the last row or column.
				var px = Math.Min( bx * 4 + (i & 3), width - 1 );
				var py = Math.Min( by * 4 + (i >> 2), height - 1 );
				var p = (py * width + px) * 2;
				x[i] = Unsigned( source[p], signed );
				y[i] = Unsigned( source[p + 1], signed );
			}
			var target = output.AsSpan( (by * blocksWide + bx) * 16, 16 );
			Bc4( x, target[..8] );
			Bc4( y, target[8..] );
		}
		return output;
	}

	static byte Unsigned( byte value, bool signed ) => signed
		? (byte)Math.Clamp( Math.Round( (Math.Max( (sbyte)value / 127.0, -1 ) * 0.5 + 0.5) * 255 ), 0, 255 )
		: value;

	// One unsigned BC4 block: the better of eight values between the extremes, or six between the inner extremes plus 0 and 255.
	public static void Bc4( ReadOnlySpan<byte> values, Span<byte> block )
	{
		int min = 255, max = 0, innerMin = 255, innerMax = 0;
		foreach ( var v in values )
		{
			min = Math.Min( min, v );
			max = Math.Max( max, v );
			if ( v is not (0 or 255) )
			{
				innerMin = Math.Min( innerMin, v );
				innerMax = Math.Max( innerMax, v );
			}
		}

		if ( min == max )
		{
			block.Clear();
			block[0] = (byte)min;
			block[1] = (byte)min;
			return;
		}

		Span<int> palette8 = stackalloc int[8];
		Span<int> palette6 = stackalloc int[8];
		Bc4Palette( max, min, palette8 );
		var error8 = Fit( values, palette8, out var bits8 );

		var error6 = long.MaxValue;
		ulong bits6 = 0;
		if ( innerMin <= innerMax && (min == 0 || max == 255) )
		{
			Bc4Palette( innerMin, innerMax, palette6 );
			error6 = Fit( values, palette6, out bits6 );
		}

		var six = error6 < error8;
		block[0] = (byte)(six ? innerMin : max);
		block[1] = (byte)(six ? innerMax : min);
		var bits = six ? bits6 : bits8;
		for ( var j = 0; j < 6; j++ )
			block[2 + j] = (byte)(bits >> (8 * j));
	}

	// The palette a decoder builds from two endpoints (eight values if e0 > e1), rounded as BitmapDecoder rounds.
	static void Bc4Palette( int e0, int e1, Span<int> palette )
	{
		palette[0] = e0;
		palette[1] = e1;
		if ( e0 > e1 )
		{
			for ( var k = 1; k < 7; k++ )
				palette[k + 1] = (int)Math.Round( ((7 - k) * e0 + k * e1) / 7.0 );
		}
		else
		{
			for ( var k = 1; k < 5; k++ )
				palette[k + 1] = (int)Math.Round( ((5 - k) * e0 + k * e1) / 5.0 );
			palette[6] = 0;
			palette[7] = 255;
		}
	}

	static long Fit( ReadOnlySpan<byte> values, ReadOnlySpan<int> palette, out ulong bits )
	{
		bits = 0;
		long error = 0;
		for ( var i = 0; i < 16; i++ )
		{
			int best = 0, bestError = int.MaxValue;
			for ( var k = 0; k < 8; k++ )
			{
				var d = Math.Abs( values[i] - palette[k] );
				if ( d < bestError )
				{
					bestError = d;
					best = k;
				}
			}
			bits |= (ulong)best << (3 * i);
			error += bestError * bestError;
		}
		return error;
	}
}
