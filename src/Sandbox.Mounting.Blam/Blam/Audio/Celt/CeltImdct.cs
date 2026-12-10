using System;

namespace Blam.Audio.Celt;

// The inverse MDCT, long (512 bins) or short (128 bins): a quarter size complex FFT between two rotations, then windowed TDAC mirroring.
static class CeltImdct
{
	const int LongSize = 2 * CeltMode.FrameSize;
	const int Quarter = LongSize / 4;

	// cos(2 pi i / 1024) for i up to a quarter turn; the short transform takes every fourth.
	static readonly float[] Rotation = MakeTable( Quarter + 1, i => Math.Cos( 2 * Math.PI * i / LongSize ) );
	static readonly float[] TwiddleCos = MakeTable( Quarter, i => Math.Cos( 2 * Math.PI * i / Quarter ) );
	static readonly float[] TwiddleSin = MakeTable( Quarter, i => Math.Sin( 2 * Math.PI * i / Quarter ) );
	static readonly int[] LongOrder = BitReversal( Quarter );
	static readonly int[] ShortOrder = BitReversal( Quarter >> CeltMode.LM );

	static float[] MakeTable( int count, Func<int, double> f )
	{
		var table = new float[count];
		for ( var i = 0; i < count; i++ )
			table[i] = (float)f( i );

		return table;
	}

	static int[] BitReversal( int count )
	{
		var bits = RangeDecoder.ILog( (uint)count ) - 1;
		var order = new int[count];
		for ( var i = 0; i < count; i++ )
		{
			var r = 0;
			for ( var b = 0; b < bits; b++ )
				r |= ((i >> b) & 1) << (bits - 1 - b);

			order[i] = r;
		}

		return order;
	}

	// Transforms the bins at input[0], input[stride]... and overlap-adds the 2N windowed samples at output[at]: the first 128 are added, the rest written.
	// fft needs room for N complex values.
	public static void Inverse( ReadOnlySpan<float> input, int stride, bool shortBlock, Span<float> output, Span<float> fft )
	{
		var shift = shortBlock ? CeltMode.LM : 0;
		var n = LongSize >> shift;
		var n2 = n >> 1;
		var n4 = n >> 2;
		var order = shortBlock ? ShortOrder : LongOrder;
		// sin of the eighth bin offset, which is small enough to stand in for its angle.
		var sine = (float)(2 * Math.PI * 0.125 / n);

		// Pre-rotation, written straight into bit-reversed order for the FFT.
		for ( var i = 0; i < n4; i++ )
		{
			var a = input[(n2 - 1 - 2 * i) * stride];
			var b = input[2 * i * stride];
			var c = Rotation[i << shift];
			var s = Rotation[(n4 - i) << shift];
			var yr = -a * c + b * s;
			var yi = -a * s - b * c;
			var r = order[i];
			fft[2 * r] = yr - yi * sine;
			fft[2 * r + 1] = yi + yr * sine;
		}

		// Radix 2 inverse FFT, unscaled.
		for ( var size = 2; size <= n4; size <<= 1 )
		{
			var half = size >> 1;
			var step = Quarter / size;
			for ( var start = 0; start < n4; start += size )
			{
				for ( var k = 0; k < half; k++ )
				{
					var wr = TwiddleCos[k * step];
					var wi = TwiddleSin[k * step];
					var p = 2 * (start + k);
					var q = 2 * (start + k + half);
					var tr = fft[q] * wr - fft[q + 1] * wi;
					var ti = fft[q] * wi + fft[q + 1] * wr;
					fft[q] = fft[p] - tr;
					fft[q + 1] = fft[p + 1] - ti;
					fft[p] += tr;
					fft[p + 1] += ti;
				}
			}
		}

		// Post-rotation.
		for ( var i = 0; i < n4; i++ )
		{
			var re = fft[2 * i];
			var im = fft[2 * i + 1];
			var c = Rotation[i << shift];
			var s = Rotation[(n4 - i) << shift];
			var yr = re * c - im * s;
			var yi = im * c + re * s;
			fft[2 * i] = yr - yi * sine;
			fft[2 * i + 1] = yi + yr * sine;
		}

		// Unfold into the time domain, mirrored on both sides of the middle, and window the overlaps.
		var window = CeltMode.Window;
		const int overlap = CeltMode.Overlap;
		var flat = n4 - overlap / 2;
		var origin = -((n2 - overlap) >> 1);
		for ( var i = 0; i < n4; i++ )
		{
			var left = Unfolded( fft, n2, n4 - 1 - i );
			var right = Unfolded( fft, n2, n4 + i );
			if ( i < flat )
			{
				output[origin + n2 - 1 - i] = left;
				output[origin + n2 + i] = right;
				continue;
			}

			var j = i - flat;
			output[origin + flat + j] -= window[j] * left;
			output[origin + n2 - 1 - i] += window[overlap - 1 - j] * left;
			output[origin + n - 1 - flat - j] = window[j] * right;
			output[origin + n2 + i] = window[overlap - 1 - j] * right;
		}
	}

	// The post-rotated FFT output in time order: even entries negated from the front, odd ones from the back.
	static float Unfolded( Span<float> fft, int n2, int m ) => (m & 1) == 0 ? -fft[m] : fft[n2 - m];
}
