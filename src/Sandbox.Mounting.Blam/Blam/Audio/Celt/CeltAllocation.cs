using System;

namespace Blam.Audio.Celt;

// Splits a frame's bits between the bands' shapes and fine energy, the same way the encoder did, reading the few decisions it coded on the way.
static class CeltAllocation
{
	const int BitRes = RangeDecoder.BitRes;
	const int Bands = CeltMode.Bands;
	const int LM = CeltMode.LM;
	// Steps of the interpolation between two quality levels.
	const int Steps = 6;

	// log2 of 1..24 rounded up, in 1/8 bits: what coding the intensity band costs.
	static readonly byte[] IntensityCost = [0, 8, 13, 16, 19, 21, 23, 24, 26, 27, 28, 29, 30, 31, 32, 32, 33, 34, 34, 35, 36, 36, 37, 37];

	public struct Result
	{
		public int CodedBands;
		public int Balance;
		public int Intensity;
		public bool DualStereo;
	}

	// total is in 1/8 bits; fills each band's shape bits, fine energy bits and whether it's first in line for leftover bits.
	public static Result Compute( RangeDecoder dec, int channels, ReadOnlySpan<int> boost, ReadOnlySpan<int> cap, int trim, int total,
		Span<int> bits, Span<int> fine, Span<int> finePriority )
	{
		var c = channels;
		total = Math.Max( total, 0 );

		// Reserve a bit to end the skipped bands, and room for the intensity and dual stereo parameters.
		var skipReserve = total >= 1 << BitRes ? 1 << BitRes : 0;
		total -= skipReserve;
		int intensityReserve = 0, dualReserve = 0;
		if ( c == 2 )
		{
			intensityReserve = IntensityCost[Bands];
			if ( intensityReserve > total )
			{
				intensityReserve = 0;
			}
			else
			{
				total -= intensityReserve;
				dualReserve = total >= 1 << BitRes ? 1 << BitRes : 0;
				total -= dualReserve;
			}
		}

		Span<int> threshold = stackalloc int[Bands];
		Span<int> tilt = stackalloc int[Bands];
		for ( var j = 0; j < Bands; j++ )
		{
			var width = CeltMode.Width( j );
			// Below this a band gets no shape bits at all.
			threshold[j] = Math.Max( c << BitRes, (3 * width << LM << BitRes) >> 4 );
			// The trim tilts the allocation towards low or high bands.
			tilt[j] = c * width * (trim - 5 - LM) * (Bands - j - 1) << (LM + BitRes) >> 6;
			// Single bin bands do better with their bits as fine energy.
			if ( width << LM == 1 )
				tilt[j] -= c << BitRes;
		}

		// The highest quality level that fits.
		var lo = 1;
		var hi = CeltMode.AllocLevels - 1;
		do
		{
			var mid = (lo + hi) >> 1;
			var sum = 0;
			var done = false;
			for ( var j = Bands; j-- > 0; )
			{
				var b = Tilted( LevelBits( mid, j, c ), tilt[j] ) + boost[j];
				if ( b >= threshold[j] || done )
				{
					done = true;
					sum += Math.Min( b, cap[j] );
				}
				else if ( b >= c << BitRes )
				{
					sum += c << BitRes;
				}
			}

			if ( sum > total )
				hi = mid - 1;
			else
				lo = mid + 1;
		}
		while ( lo <= hi );

		hi = lo--;
		Span<int> low = stackalloc int[Bands];
		Span<int> step = stackalloc int[Bands];
		var skipStart = 0;
		for ( var j = 0; j < Bands; j++ )
		{
			low[j] = Tilted( LevelBits( lo, j, c ), tilt[j] );
			// Past the top level the cap is the target, tilted too.
			var high = Tilted( hi >= CeltMode.AllocLevels ? cap[j] : LevelBits( hi, j, c ), tilt[j] );
			if ( lo > 0 )
				low[j] += boost[j];

			high += boost[j];
			if ( boost[j] > 0 )
				skipStart = j;

			step[j] = Math.Max( 0, high - low[j] );
		}

		return Interpolate( dec, c, skipStart, low, step, threshold, cap, total, skipReserve, intensityReserve, dualReserve, bits, fine, finePriority );
	}

	static int LevelBits( int level, int band, int c ) => c * CeltMode.Width( band ) * CeltMode.Allocation[level * Bands + band] << LM >> 2;

	static int Tilted( int bits, int tilt ) => bits > 0 ? Math.Max( 0, bits + tilt ) : bits;

	static Result Interpolate( RangeDecoder dec, int c, int skipStart, ReadOnlySpan<int> low, ReadOnlySpan<int> step, ReadOnlySpan<int> threshold,
		ReadOnlySpan<int> cap, int total, int skipReserve, int intensityReserve, int dualReserve, Span<int> bits, Span<int> fine, Span<int> finePriority )
	{
		var floor = c << BitRes;
		var stereo = c > 1 ? 1 : 0;
		var edges = CeltMode.Edges;

		// The highest point between the two levels that fits, in 1/64 steps.
		var lo = 0;
		var hi = 1 << Steps;
		for ( var i = 0; i < Steps; i++ )
		{
			var mid = (lo + hi) >> 1;
			var sum = 0;
			var done = false;
			for ( var j = Bands; j-- > 0; )
			{
				var b = low[j] + (mid * step[j] >> Steps);
				if ( b >= threshold[j] || done )
				{
					done = true;
					sum += Math.Min( b, cap[j] );
				}
				else if ( b >= floor )
				{
					sum += floor;
				}
			}

			if ( sum > total )
				hi = mid;
			else
				lo = mid;
		}

		var used = 0;
		var above = false;
		for ( var j = Bands; j-- > 0; )
		{
			var b = low[j] + (lo * step[j] >> Steps);
			if ( b >= threshold[j] || above )
				above = true;
			else
				b = b >= floor ? floor : 0;

			bits[j] = Math.Min( b, cap[j] );
			used += bits[j];
		}

		// Skip bands from the top while the encoder says so; a skipped band keeps a fine energy bit per channel if it can.
		int codedBands;
		for ( codedBands = Bands; ; codedBands-- )
		{
			var j = codedBands - 1;
			// Never skip the first band, nor one that dynalloc boosted.
			if ( j <= skipStart )
			{
				total += skipReserve;
				break;
			}

			// The band's bits if it's kept, with its share of what's left over, including from the bands above already skipped.
			var left = total - used;
			var perBin = left / (edges[codedBands] - edges[0]);
			left -= (edges[codedBands] - edges[0]) * perBin;
			var rem = Math.Max( left - (edges[j] - edges[0]), 0 );
			var bandBits = bits[j] + perBin * (edges[codedBands] - edges[j]) + rem;

			// Only coded when there's enough for the band to be worth keeping; otherwise it's skipped outright.
			if ( bandBits >= Math.Max( threshold[j], floor + (1 << BitRes) ) )
			{
				if ( dec.Bit( 1 ) )
					break;

				used += 1 << BitRes;
				bandBits -= 1 << BitRes;
			}

			used -= bits[j] + intensityReserve;
			if ( intensityReserve > 0 )
				intensityReserve = IntensityCost[j];

			used += intensityReserve;
			bits[j] = bandBits >= floor ? floor : 0;
			used += bits[j];
		}

		var result = new Result { CodedBands = codedBands };
		if ( intensityReserve > 0 )
			result.Intensity = (int)dec.Uniform( (uint)(codedBands + 1) );

		if ( result.Intensity <= 0 )
		{
			total += dualReserve;
			dualReserve = 0;
		}

		result.DualStereo = dualReserve > 0 && dec.Bit( 1 );

		// Spread what's left evenly per bin over the coded bands, the remainder from the bottom up.
		var remaining = total - used;
		var share = remaining / (edges[codedBands] - edges[0]);
		remaining -= (edges[codedBands] - edges[0]) * share;
		for ( var j = 0; j < codedBands; j++ )
			bits[j] += share * CeltMode.Width( j );

		for ( var j = 0; j < codedBands; j++ )
		{
			var extra = Math.Min( remaining, CeltMode.Width( j ) );
			bits[j] += extra;
			remaining -= extra;
		}

		// Split each band's bits between fine energy and shape, passing what goes over the cap up to the next band.
		var balance = 0;
		int band;
		for ( band = 0; band < codedBands; band++ )
		{
			var n = CeltMode.Width( band ) << LM;
			bits[band] += balance;
			int excess;
			if ( n > 1 )
			{
				excess = Math.Max( bits[band] - cap[band], 0 );
				bits[band] -= excess;

				// Stereo bands have one more degree of freedom, unless they're dual or intensity coded.
				var dof = c * n + (c == 2 && n > 2 && !result.DualStereo && band < result.Intensity ? 1 : 0);
				var logDof = dof * (CeltMode.LogWidth[band] + (LM << BitRes));

				// Fine bits sit log2(N) / 2 + FineOffset below an even share of the band's bits.
				var offset = (logDof >> 1) - dof * CeltMode.FineOffset;
				if ( n == 2 )
					offset += dof << BitRes >> 2;

				// The second and third fine bits are cheaper.
				if ( bits[band] + offset < dof * 2 << BitRes )
					offset += logDof >> 2;
				else if ( bits[band] + offset < dof * 3 << BitRes )
					offset += logDof >> 3;

				fine[band] = Math.Max( 0, (bits[band] + offset + (dof << (BitRes - 1))) / (dof << BitRes) );
				if ( c * fine[band] > bits[band] >> BitRes )
					fine[band] = bits[band] >> stereo >> BitRes;

				fine[band] = Math.Min( fine[band], CeltMode.MaxFineBits );

				// Bands that were rounded down or capped get the leftover bits first.
				finePriority[band] = fine[band] * (dof << BitRes) >= bits[band] + offset ? 1 : 0;
				bits[band] -= c * fine[band] << BitRes;
			}
			else
			{
				// A single bin has only a sign; everything else is fine energy.
				excess = Math.Max( 0, bits[band] - (c << BitRes) );
				bits[band] -= excess;
				fine[band] = 0;
				finePriority[band] = 1;
			}

			// Fine energy can't take rebalanced bits later, so give it what the shape can't use now.
			if ( excess > 0 )
			{
				var extraFine = Math.Min( excess >> (stereo + BitRes), CeltMode.MaxFineBits - fine[band] );
				fine[band] += extraFine;
				var extraBits = extraFine * c << BitRes;
				finePriority[band] = extraBits >= excess - balance ? 1 : 0;
				excess -= extraBits;
			}

			balance = excess;
		}

		result.Balance = balance;

		// Skipped bands spend all their bits on fine energy.
		for ( ; band < Bands; band++ )
		{
			fine[band] = bits[band] >> stereo >> BitRes;
			bits[band] = 0;
			finePriority[band] = fine[band] < 1 ? 1 : 0;
		}

		return result;
	}
}
