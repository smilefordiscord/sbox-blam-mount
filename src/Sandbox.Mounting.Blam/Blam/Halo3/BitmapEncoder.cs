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
		var lookup = signed ? SignedToUnsigned : Identity;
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
				x[i] = lookup[source[p]];
				y[i] = lookup[source[p + 1]];
			}
			var target = output.AsSpan( (by * blocksWide + bx) * 16, 16 );
			Bc4( x, target[..8] );
			Bc4( y, target[8..] );
		}
		return output;
	}

	static readonly byte[] SignedToUnsigned = ChannelLookup( true );
	static readonly byte[] Identity = ChannelLookup( false );

	static byte[] ChannelLookup( bool signed )
	{
		var result = new byte[256];
		for ( var i = 0; i < result.Length; i++ )
			result[i] = signed
				? (byte)Math.Clamp( Math.Round( (Math.Max( (sbyte)i / 127.0, -1 ) * 0.5 + 0.5) * 255 ), 0, 255 )
				: (byte)i;
		return result;
	}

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

		var error8 = Fit( values, max, Eight[max - min], false, out var bits8 );
		var error6 = int.MaxValue;
		ulong bits6 = 0;
		if ( innerMin <= innerMax && (min == 0 || max == 255) )
			error6 = Fit( values, innerMin, Six[innerMax - innerMin], true, out bits6 );

		var six = error6 < error8;
		block[0] = (byte)(six ? innerMin : max);
		block[1] = (byte)(six ? innerMax : min);
		var bits = six ? bits6 : bits8;
		for ( var j = 0; j < 6; j++ )
			block[2 + j] = (byte)(bits >> (8 * j));
	}

	// Translation and reflection preserve distances to the rounded palette (both divisors are odd).
	// Index by endpoint separation, then distance from endpoint 0. Six-value mode's extra 0 and 255
	// only win for those exact texels, since every other texel lies between the inner endpoints.
	static readonly (byte Index, byte Distance)[][] Eight = Fits( 7 );
	static readonly (byte Index, byte Distance)[][] Six = Fits( 5 );

	static (byte, byte)[][] Fits( int steps )
	{
		var rows = new (byte, byte)[256][];
		Span<int> palette = stackalloc int[8];
		for ( var range = 0; range < rows.Length; range++ )
		{
			var row = rows[range] = new (byte, byte)[range + 1];
			palette[0] = 0;
			palette[1] = range;
			for ( var k = 1; k < steps; k++ )
				palette[k + 1] = (k * range + steps / 2) / steps;

			for ( var value = 0; value <= range; value++ )
			{
				// Strict comparison in encoded index order keeps the first entry on ties.
				int best = 0, distance = value;
				for ( var k = 1; k <= steps; k++ )
				{
					var d = Math.Abs( value - palette[k] );
					if ( d < distance )
					{
						best = k;
						distance = d;
					}
				}
				row[value] = ((byte)best, (byte)distance);
			}
		}
		return rows;
	}

	static int Fit( ReadOnlySpan<byte> values, int origin, (byte Index, byte Distance)[] row, bool six, out ulong bits )
	{
		bits = 0;
		var error = 0;
		for ( var i = 0; i < 16; i++ )
		{
			var value = values[i];
			if ( six && value is 0 or 255 )
			{
				bits |= (value == 0 ? 6UL : 7UL) << (3 * i);
				continue;
			}

			var (index, distance) = row[Math.Abs( value - origin )];
			bits |= (ulong)index << (3 * i);
			error += distance * distance;
		}
		return error;
	}
}
