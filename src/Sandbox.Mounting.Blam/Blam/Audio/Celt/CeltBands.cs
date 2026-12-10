using System;

namespace Blam.Audio.Celt;

// Decodes the unit norm shape of every band: pyramid vector codebooks, recursive splits by angle, stereo, and folding of lower bands where no pulses were coded.
sealed class CeltBands
{
	const int BitRes = RangeDecoder.BitRes;
	const int M = CeltMode.Blocks;
	const int Coded = M * 116;
	// The widest band, the last, in bins.
	const int Widest = M * (116 - 90);

	public const int SpreadNone = 0;
	public const int SpreadNormal = 2;
	public const int SpreadAggressive = 3;

	// Each band's shape as decoded, scaled for folding into later bands, per channel.
	readonly float[] _folded;
	readonly float[] _scratch = new float[Widest];

	RangeDecoder _dec;
	int _spread;
	int _intensity;
	int _remaining;
	uint _seed;

	public CeltBands( int channels ) => _folded = new float[channels * Coded];

	static uint NextRandom( uint seed ) => 1664525 * seed + 1013904223;

	// Decodes the shapes into x (and y for stereo), M interleaved short blocks per bin, and each band's collapse mask of blocks that got energy.
	public void Decode( RangeDecoder dec, Span<float> x, Span<float> y, Span<byte> collapse, ReadOnlySpan<int> bits, bool shortBlocks, int spread,
		bool dualStereo, int intensity, ReadOnlySpan<int> tf, int totalBits, int balance, int codedBands, ref uint seed )
	{
		var stereo = !y.IsEmpty;
		var c = stereo ? 2 : 1;
		var blocks = shortBlocks ? M : 1;
		var norm = _folded.AsSpan( 0, Coded );
		var norm2 = stereo ? _folded.AsSpan( Coded, Coded ) : Span<float>.Empty;
		var edges = CeltMode.Edges;

		_dec = dec;
		_spread = spread;
		_intensity = intensity;
		_seed = seed;

		var foldBand = 0;
		var updateFold = true;
		for ( var i = 0; i < CeltMode.Bands; i++ )
		{
			var start = M * edges[i];
			var n = M * edges[i + 1] - start;
			var tell = dec.TellFrac();
			if ( i != 0 )
				balance -= tell;

			_remaining = totalBits - tell - 1;
			var b = 0;
			if ( i < codedBands )
			{
				var share = balance / Math.Min( 3, codedBands - i );
				b = Math.Max( 0, Math.Min( 16383, Math.Min( _remaining + 1, bits[i] + share ) ) );
			}

			if ( start - n >= 0 && (updateFold || foldBand == 0) )
				foldBand = i;

			// Fold from the bands just below this one, as wide as it is, noting which of their blocks have energy.
			var foldStart = -1;
			uint xMask, yMask;
			if ( foldBand != 0 && (spread != SpreadAggressive || blocks > 1 || tf[i] < 0) )
			{
				foldStart = Math.Max( 0, M * edges[foldBand] - n );
				var first = foldBand;
				while ( M * edges[--first] > foldStart ) { }

				var last = foldBand - 1;
				while ( M * edges[++last] < foldStart + n ) { }

				xMask = yMask = 0;
				for ( var f = first; f < last; f++ )
				{
					xMask |= collapse[f * c];
					yMask |= collapse[f * c + c - 1];
				}
			}
			else
			{
				xMask = yMask = (uint)((1 << blocks) - 1);
			}

			// Intensity stereo can't keep two folding sources, so it starts from their average.
			if ( dualStereo && i == intensity )
			{
				dualStereo = false;
				for ( var j = 0; j < start; j++ )
					norm[j] = 0.5f * (norm[j] + norm2[j]);
			}

			var xs = x.Slice( start );
			var xFold = foldStart >= 0 ? norm.Slice( foldStart ) : Span<float>.Empty;
			if ( dualStereo )
			{
				var yFold = foldStart >= 0 ? norm2.Slice( foldStart ) : Span<float>.Empty;
				xMask = MonoBand( i, xs, n, b / 2, blocks, tf[i], xFold, CeltMode.LM, norm.Slice( start ), 1f, (int)xMask );
				yMask = MonoBand( i, y.Slice( start ), n, b / 2, blocks, tf[i], yFold, CeltMode.LM, norm2.Slice( start ), 1f, (int)yMask );
			}
			else if ( stereo )
			{
				xMask = yMask = StereoBand( i, xs, y.Slice( start ), n, b, blocks, tf[i], xFold, CeltMode.LM, norm.Slice( start ), (int)(xMask | yMask) );
			}
			else
			{
				xMask = yMask = MonoBand( i, xs, n, b, blocks, tf[i], xFold, CeltMode.LM, norm.Slice( start ), 1f, (int)xMask );
			}

			collapse[i * c] = (byte)xMask;
			collapse[i * c + c - 1] = (byte)yMask;
			balance += bits[i] + tell;

			// Keep folding from the latest band only while bands get at least a bit per bin.
			updateFold = b > n << BitRes;
		}

		seed = _seed;
	}

	// A band of one channel at the top of the split tree: it can trade time for frequency resolution first, and stores its shape for folding.
	uint MonoBand( int band, Span<float> x, int n, int b, int blocks, int tfChange, Span<float> fold, int lm, Span<float> foldOut, float gain, int fill )
	{
		if ( n == 1 )
		{
			x[0] = SignBit() ? -1f : 1f;
			if ( !foldOut.IsEmpty )
				foldOut[0] = x[0];

			return 1;
		}

		var hadamard = blocks == 1;
		var perBlock = n / blocks;
		var recombine = Math.Max( tfChange, 0 );
		var timeDivide = 0;

		// The fold source is reshaped below, so work on a copy.
		if ( !fold.IsEmpty && (recombine != 0 || ((perBlock & 1) == 0 && tfChange < 0) || blocks > 1) )
		{
			fold[..n].CopyTo( _scratch );
			fold = _scratch.AsSpan( 0, n );
		}

		ReadOnlySpan<byte> spreadFill = [0, 1, 1, 1, 2, 3, 3, 3, 2, 3, 3, 3, 2, 3, 3, 3];
		for ( var k = 0; k < recombine; k++ )
		{
			if ( !fold.IsEmpty )
				Haar( fold, n >> k, 1 << k );

			fill = spreadFill[fill & 0xF] | spreadFill[fill >> 4] << 2;
		}

		blocks >>= recombine;
		perBlock <<= recombine;

		while ( (perBlock & 1) == 0 && tfChange < 0 )
		{
			if ( !fold.IsEmpty )
				Haar( fold, perBlock, blocks );

			fill |= fill << blocks;
			blocks <<= 1;
			perBlock >>= 1;
			timeDivide++;
			tfChange++;
		}

		var reshapedBlocks = blocks;
		if ( reshapedBlocks > 1 && !fold.IsEmpty )
			Deinterleave( fold, perBlock >> recombine, reshapedBlocks << recombine, hadamard );

		var mask = Partition( band, x, n, b, blocks, fold, lm, gain, fill );

		// Back to frequency order and the band's own time-frequency resolution.
		if ( reshapedBlocks > 1 )
			Interleave( x, perBlock >> recombine, reshapedBlocks << recombine, hadamard );

		blocks = reshapedBlocks;
		for ( var k = 0; k < timeDivide; k++ )
		{
			blocks >>= 1;
			perBlock <<= 1;
			mask |= mask >> blocks;
			Haar( x, perBlock, blocks );
		}

		ReadOnlySpan<byte> collapseSpread = [0x00, 0x03, 0x0C, 0x0F, 0x30, 0x33, 0x3C, 0x3F, 0xC0, 0xC3, 0xCC, 0xCF, 0xF0, 0xF3, 0xFC, 0xFF];
		for ( var k = 0; k < recombine; k++ )
		{
			mask = collapseSpread[(int)mask];
			Haar( x, n >> k, 1 << k );
		}

		blocks <<= recombine;

		if ( !foldOut.IsEmpty )
		{
			var scale = MathF.Sqrt( n );
			for ( var j = 0; j < n; j++ )
				foldOut[j] = scale * x[j];
		}

		return mask & (uint)((1 << blocks) - 1);
	}

	// A mono vector: split in two halves by a coded angle while it's too big for one codebook, else a codebook vector or a fold.
	uint Partition( int band, Span<float> x, int n, int b, int blocks, Span<float> fold, int lm, float gain, int fill )
	{
		if ( n == 1 )
		{
			x[0] = SignBit() ? -1f : 1f;
			return 1;
		}

		var origBlocks = blocks;
		var canSplit = lm != -1 && b > CeltMode.MaxLevelCost( band, lm ) + 12 && n > 2 && (lm > 0 || (n & 1) == 0);
		if ( !canSplit )
			return Vector( band, x, n, b, blocks, fold, lm, gain, fill );

		n >>= 1;
		var y = x.Slice( n );
		lm--;
		if ( blocks == 1 )
			fill = (fill & 1) | (fill << 1);

		blocks = (blocks + 1) >> 1;

		var pulseCap = CeltMode.LogWidth[band] + (lm << BitRes);
		var qn = ThetaSteps( n, b, (pulseCap >> 1) - CeltMode.ThetaOffset, pulseCap, false );
		var tell = _dec.TellFrac();
		var theta = 0;
		if ( qn != 1 )
		{
			theta = origBlocks > 1 ? (int)_dec.Uniform( (uint)(qn + 1) ) : TriangularTheta( qn );
			theta = theta * 16384 / qn;
		}

		var used = _dec.TellFrac() - tell;
		b -= used;

		var (mid, side, delta) = Angle( theta, n, ref fill, blocks );

		// Short blocks: more bits to the quieter half than its share, for pre-echo and forward masking.
		if ( origBlocks > 1 && (theta & 0x3fff) != 0 )
		{
			if ( theta > 8192 )
				delta -= delta >> (4 - lm);
			else
				delta = Math.Min( 0, delta + (n << BitRes >> (5 - lm)) );
		}

		var mbits = Math.Max( 0, Math.Min( b, (b - delta) / 2 ) );
		var sbits = b - mbits;
		_remaining -= used;

		var sideFold = fold.IsEmpty ? Span<float>.Empty : fold.Slice( n );
		var sideShift = origBlocks >> 1;
		var before = _remaining;
		uint mask;
		if ( mbits >= sbits )
		{
			mask = Partition( band, x, n, mbits, blocks, fold, lm, gain * mid, fill );
			var rebalance = mbits - (before - _remaining);
			if ( rebalance > 3 << BitRes && theta != 0 )
				sbits += rebalance - (3 << BitRes);

			mask |= Partition( band, y, n, sbits, blocks, sideFold, lm, gain * side, fill >> blocks ) << sideShift;
		}
		else
		{
			mask = Partition( band, y, n, sbits, blocks, sideFold, lm, gain * side, fill >> blocks ) << sideShift;
			var rebalance = sbits - (before - _remaining);
			if ( rebalance > 3 << BitRes && theta != 16384 )
				mbits += rebalance - (3 << BitRes);

			mask |= Partition( band, x, n, mbits, blocks, fold, lm, gain * mid, fill );
		}

		return mask;
	}

	// A stereo band: the angle between the channels' energies, then mid and side as mono bands, merged back into left and right.
	uint StereoBand( int band, Span<float> x, Span<float> y, int n, int b, int blocks, int tfChange, Span<float> fold, int lm, Span<float> foldOut, int fill )
	{
		if ( n == 1 )
		{
			x[0] = SignBit() ? -1f : 1f;
			y[0] = SignBit() ? -1f : 1f;
			if ( !foldOut.IsEmpty )
				foldOut[0] = x[0];

			return 1;
		}

		var pulseCap = CeltMode.LogWidth[band] + (lm << BitRes);
		var offset = (pulseCap >> 1) - (n == 2 ? CeltMode.ThetaOffsetTwoPhase : CeltMode.ThetaOffset);
		var qn = band >= _intensity ? 1 : ThetaSteps( n, b, offset, pulseCap, true );
		var tell = _dec.TellFrac();
		var theta = 0;
		var invert = false;
		if ( qn != 1 )
		{
			theta = n > 2 ? SteppedTheta( qn ) : (int)_dec.Uniform( (uint)(qn + 1) );
			theta = theta * 16384 / qn;
		}
		else if ( b > 2 << BitRes && _remaining > 2 << BitRes )
		{
			invert = _dec.Bit( 2 );
		}

		var used = _dec.TellFrac() - tell;
		b -= used;

		var originalFill = fill;
		var (mid, side, delta) = Angle( theta, n, ref fill, blocks );
		uint mask;
		if ( n == 2 )
		{
			// Mid and side are orthogonal here, so the side is the mid turned a quarter, with one bit for which way.
			var sbits = theta != 0 && theta != 16384 ? 1 << BitRes : 0;
			var mbits = b - sbits;
			_remaining -= used + sbits;

			var sideFirst = theta > 8192;
			var m = sideFirst ? y : x;
			var s = sideFirst ? x : y;
			var sign = sbits != 0 && _dec.RawBits( 1 ) != 0 ? -1 : 1;

			// The fill from before the angle, so the side folds too when theta is 16384.
			mask = MonoBand( band, m, n, mbits, blocks, tfChange, fold, lm, foldOut, 1f, originalFill );
			s[0] = -sign * m[1];
			s[1] = sign * m[0];

			x[0] = mid * x[0];
			x[1] = mid * x[1];
			y[0] = side * y[0];
			y[1] = side * y[1];
			var t = x[0];
			x[0] = t - y[0];
			y[0] = t + y[0];
			t = x[1];
			x[1] = t - y[1];
			y[1] = t + y[1];
		}
		else
		{
			var mbits = Math.Max( 0, Math.Min( b, (b - delta) / 2 ) );
			var sbits = b - mbits;
			_remaining -= used;

			// The mid stays unit norm, since folding needs it that way.
			var before = _remaining;
			if ( mbits >= sbits )
			{
				mask = MonoBand( band, x, n, mbits, blocks, tfChange, fold, lm, foldOut, 1f, fill );
				var rebalance = mbits - (before - _remaining);
				if ( rebalance > 3 << BitRes && theta != 0 )
					sbits += rebalance - (3 << BitRes);

				mask |= MonoBand( band, y, n, sbits, blocks, tfChange, Span<float>.Empty, lm, Span<float>.Empty, side, fill >> blocks );
			}
			else
			{
				mask = MonoBand( band, y, n, sbits, blocks, tfChange, Span<float>.Empty, lm, Span<float>.Empty, side, fill >> blocks );
				var rebalance = sbits - (before - _remaining);
				if ( rebalance > 3 << BitRes && theta != 16384 )
					mbits += rebalance - (3 << BitRes);

				mask |= MonoBand( band, x, n, mbits, blocks, tfChange, fold, lm, foldOut, 1f, fill );
			}

			MergeMidSide( x, y, mid, n );
		}

		if ( invert )
		{
			for ( var j = 0; j < n; j++ )
				y[j] = -y[j];
		}

		return mask;
	}

	bool SignBit()
	{
		if ( _remaining < 1 << BitRes )
			return false;

		_remaining -= 1 << BitRes;
		return _dec.RawBits( 1 ) != 0;
	}

	// How many steps the split angle is coded with, from the bits the band has: even, at most 256.
	static int ThetaSteps( int n, int b, int offset, int pulseCap, bool stereo )
	{
		ReadOnlySpan<short> exp2 = [16384, 17866, 19483, 21247, 23170, 25267, 27554, 30048];
		var dof = 2 * n - 1;
		if ( stereo && n == 2 )
			dof--;

		// Leaves enough for one pulse in the side of a stereo split with theta at 16384.
		var qb = Math.Min( b - pulseCap - (4 << BitRes), (b + dof * offset) / dof );
		qb = Math.Min( 8 << BitRes, qb );
		if ( qb < 1 << BitRes >> 1 )
			return 1;

		var qn = exp2[qb & 7] >> (14 - (qb >> BitRes));
		return (qn + 1) >> 1 << 1;
	}

	// The time split angle's triangular distribution, peaking at qn / 2.
	int TriangularTheta( int qn )
	{
		var half = qn >> 1;
		var total = (uint)((half + 1) * (half + 1));
		var f = (int)_dec.Peek( total );
		int theta, low, width;
		if ( f < (half * (half + 1) >> 1) )
		{
			theta = (int)(ISqrt( 8 * (uint)f + 1 ) - 1) >> 1;
			width = theta + 1;
			low = theta * (theta + 1) >> 1;
		}
		else
		{
			theta = (int)(2 * (qn + 1) - ISqrt( 8 * (uint)((int)total - f - 1) + 1 )) >> 1;
			width = qn + 1 - theta;
			low = (int)total - ((qn + 1 - theta) * (qn + 2 - theta) >> 1);
		}

		_dec.Update( (uint)low, (uint)(low + width), total );
		return theta;
	}

	// The stereo angle's distribution: the first half (up to equal energies) three times as likely as the rest.
	int SteppedTheta( int qn )
	{
		const int weight = 3;
		var half = qn / 2;
		var total = weight * (half + 1) + half;
		var f = (int)_dec.Peek( (uint)total );
		var theta = f < (half + 1) * weight ? f / weight : half + 1 + (f - (half + 1) * weight);
		var low = theta <= half ? weight * theta : theta - 1 - half + (half + 1) * weight;
		var high = theta <= half ? weight * (theta + 1) : theta - half + (half + 1) * weight;
		_dec.Update( (uint)low, (uint)high, (uint)total );
		return theta;
	}

	// The gains of the two halves for an angle in 1/16384 of a quarter turn, the fill bits each keeps, and the bit split that minimises their error.
	static (float Mid, float Side, int Delta) Angle( int theta, int n, ref int fill, int blocks )
	{
		int mid, side, delta;
		if ( theta == 0 )
		{
			mid = 32767;
			side = 0;
			fill &= (1 << blocks) - 1;
			delta = -16384;
		}
		else if ( theta == 16384 )
		{
			mid = 0;
			side = 32767;
			fill &= ((1 << blocks) - 1) << blocks;
			delta = 16384;
		}
		else
		{
			mid = Cos( theta );
			side = Cos( 16384 - theta );
			delta = MulQ15( (n - 1) << 7, Log2Tan( side, mid ) );
		}

		return ((1f / 32768) * mid, (1f / 32768) * side, delta);
	}

	// A Q15 product of the low 16 bits of each, rounded.
	static int MulQ15( int a, int b ) => (16384 + (short)a * (short)b) >> 15;

	// cos of x / 16384 quarter turns in Q15, with integer math so every platform allocates bits the same.
	static int Cos( int x )
	{
		var x2 = (short)Math.Min( 32767, (4096 + x * x) >> 13 );
		x2 = (short)((32767 - x2) + MulQ15( x2, -7651 + MulQ15( x2, 8277 + MulQ15( -626, x2 ) ) ));
		return 1 + Math.Min( (int)x2, 32766 );
	}

	// log2(sin / cos) in Q11.
	static int Log2Tan( int sin, int cos )
	{
		var ls = RangeDecoder.ILog( (uint)sin );
		var lc = RangeDecoder.ILog( (uint)cos );
		sin <<= 15 - ls;
		cos <<= 15 - lc;
		return ((ls - lc) << 11) + MulQ15( sin, MulQ15( sin, -2597 ) + 7932 ) - MulQ15( cos, MulQ15( cos, -2597 ) + 7932 );
	}

	static uint ISqrt( uint value )
	{
		uint root = 0;
		var shift = (RangeDecoder.ILog( value ) - 1) >> 1;
		var bit = 1u << shift;
		do
		{
			var t = ((root << 1) + bit) << shift;
			if ( t <= value )
			{
				root += bit;
				value -= t;
			}

			bit >>= 1;
			shift--;
		}
		while ( shift >= 0 );

		return root;
	}

	// An unsplit vector: a codebook of k pulses if the bits buy any, else the fold source or noise at the same gain, or silence.
	uint Vector( int band, Span<float> x, int n, int b, int blocks, Span<float> fold, int lm, float gain, int fill )
	{
		var level = CeltMode.LevelForBits( band, lm, b );
		var cost = CeltMode.BitsForLevel( band, lm, level );
		_remaining -= cost;
		while ( _remaining < 0 && level > 0 )
		{
			_remaining += cost;
			level--;
			cost = CeltMode.BitsForLevel( band, lm, level );
			_remaining -= cost;
		}

		if ( level != 0 )
			return Codebook( x, n, CeltMode.PulsesAt( level ), blocks, gain );

		var allBlocks = (uint)((1UL << blocks) - 1);
		fill &= (int)allBlocks;
		if ( fill == 0 )
		{
			x[..n].Clear();
			return 0;
		}

		uint mask;
		if ( fold.IsEmpty )
		{
			for ( var j = 0; j < n; j++ )
			{
				_seed = NextRandom( _seed );
				x[j] = (int)_seed >> 20;
			}

			mask = allBlocks;
		}
		else
		{
			fold[..n].CopyTo( x );
			mask = (uint)fill;
		}

		Normalize( x[..n], gain );
		return mask;
	}

	// Decodes a vector of n integers whose magnitudes sum to k, scales it to the gain and spreads its energy; returns which blocks got pulses.
	uint Codebook( Span<float> x, int n, int k, int blocks, float gain )
	{
		Span<int> pulses = stackalloc int[n];
		DecodePulses( pulses, n, k );

		float energy = 0;
		for ( var i = 0; i < n; i++ )
			energy += pulses[i] * (float)pulses[i];

		var g = gain / MathF.Sqrt( energy );
		for ( var i = 0; i < n; i++ )
			x[i] = g * pulses[i];

		Spread( x, n, blocks, k );

		if ( blocks <= 1 )
			return 1;

		var perBlock = n / blocks;
		uint mask = 0;
		for ( var i = 0; i < blocks; i++ )
		{
			for ( var j = 0; j < perBlock; j++ )
			{
				if ( pulses[i * perBlock + j] != 0 )
				{
					mask |= 1u << i;
					break;
				}
			}
		}

		return mask;
	}

	// The codeword index enumerates vectors by their first entry: negative ones after the non-negative ones, then by magnitude from the largest.
	void DecodePulses( Span<int> y, int n, int k )
	{
		if ( n == 1 )
		{
			var negative = _dec.RawBits( 1 ) != 0;
			y[0] = negative ? -k : k;
			return;
		}

		var row = n * CountColumns;
		var index = _dec.Uniform( Counts[row + k] + Counts[row + k + 1] );
		for ( var i = 0; i < n; i++ )
		{
			row = (n - i) * CountColumns;
			var negative = index >= Counts[row + k + 1];
			if ( negative )
				index -= Counts[row + k + 1];

			var left = k;
			while ( Counts[row + left] > index )
				left--;

			index -= Counts[row + left];
			y[i] = negative ? left - k : k - left;
			k = left;
		}
	}

	const int MaxPulses = 128;
	const int CountColumns = MaxPulses + 2;

	// U(n, k), how many vectors of size n with k pulses have a positive first entry; a codebook of k pulses holds U(n, k) + U(n, k + 1) vectors.
	// Bands split until their codebook fits 32 bits, so the entries that wrap are never read.
	static readonly uint[] Counts = MakeCounts();

	static uint[] MakeCounts()
	{
		var counts = new uint[(Widest + 1) * CountColumns];
		for ( var k = 1; k < CountColumns; k++ )
			counts[CountColumns + k] = 1;

		for ( var n = 2; n <= Widest; n++ )
		{
			var row = n * CountColumns;
			counts[row + 1] = 1;
			for ( var k = 2; k < CountColumns; k++ )
				counts[row + k] = counts[row - CountColumns + k] + counts[row - CountColumns + k - 1] + counts[row + k - 1];
		}

		return counts;
	}

	// Undoes the encoder's rotations that spread a sparse vector's energy across its bins, within each block.
	void Spread( Span<float> x, int n, int blocks, int k )
	{
		if ( 2 * k >= n || _spread == SpreadNone )
			return;

		ReadOnlySpan<int> factors = [5, 10, 15];
		var gain = (float)n / (n + factors[_spread - 1] * k);
		var theta = 0.5f * (gain * gain);
		var c = MathF.Cos( 0.5f * MathF.PI * theta );
		var s = MathF.Cos( 0.5f * MathF.PI * (1f - theta) );

		// A second, coarser rotation at about sqrt(n) for long enough vectors.
		var stride2 = 0;
		if ( n >= 8 * blocks )
		{
			stride2 = 1;
			while ( (stride2 * stride2 + stride2) * blocks + (blocks >> 2) < n )
				stride2++;
		}

		var len = n / blocks;
		for ( var i = 0; i < blocks; i++ )
		{
			var block = x.Slice( i * len, len );
			if ( stride2 != 0 )
				Rotate( block, stride2, s, c );

			Rotate( block, 1, c, s );
		}
	}

	// Givens rotations of each pair stride apart, forwards then backwards through the vector.
	static void Rotate( Span<float> x, int stride, float c, float s )
	{
		var len = x.Length;
		for ( var i = 0; i < len - stride; i++ )
		{
			var a = x[i];
			var b = x[i + stride];
			x[i + stride] = c * b + s * a;
			x[i] = c * a - s * b;
		}

		for ( var i = len - 2 * stride - 1; i >= 0; i-- )
		{
			var a = x[i];
			var b = x[i + stride];
			x[i + stride] = c * b + s * a;
			x[i] = c * a - s * b;
		}
	}

	static void MergeMidSide( Span<float> x, Span<float> y, float mid, int n )
	{
		float cross = 0, side = 0;
		for ( var j = 0; j < n; j++ )
		{
			cross += x[j] * y[j];
			side += y[j] * y[j];
		}

		cross *= mid;
		var left = mid * mid + side - 2 * cross;
		var right = mid * mid + side + 2 * cross;
		if ( right < 6e-4f || left < 6e-4f )
		{
			x[..n].CopyTo( y );
			return;
		}

		var leftGain = 1f / MathF.Sqrt( left );
		var rightGain = 1f / MathF.Sqrt( right );
		for ( var j = 0; j < n; j++ )
		{
			var l = mid * x[j];
			var r = y[j];
			x[j] = leftGain * (l - r);
			y[j] = rightGain * (l + r);
		}
	}

	public static void Normalize( Span<float> x, float gain )
	{
		var energy = 1e-15f;
		for ( var i = 0; i < x.Length; i++ )
			energy += x[i] * x[i];

		var g = gain / MathF.Sqrt( energy );
		for ( var i = 0; i < x.Length; i++ )
			x[i] *= g;
	}

	// One level of the Haar transform between pairs of blocks.
	static void Haar( Span<float> x, int n, int stride )
	{
		n >>= 1;
		for ( var i = 0; i < stride; i++ )
		{
			for ( var j = 0; j < n; j++ )
			{
				var a = 0.70710678f * x[stride * 2 * j + i];
				var b = 0.70710678f * x[stride * (2 * j + 1) + i];
				x[stride * 2 * j + i] = a + b;
				x[stride * (2 * j + 1) + i] = a - b;
			}
		}
	}

	// Block order for long blocks reshaped to short ones: a bit-reversed Gray code, reversed so DC comes last; rows for 2, 4, 8 and 16 blocks.
	static readonly byte[] HadamardOrder =
	[
		1, 0,
		3, 0, 2, 1,
		7, 0, 4, 3, 6, 1, 5, 2,
		15, 0, 8, 7, 12, 3, 11, 4, 14, 1, 9, 6, 13, 2, 10, 5,
	];

	// From interleaved blocks to one block after another.
	static void Deinterleave( Span<float> x, int perBlock, int blocks, bool hadamard )
	{
		Span<float> tmp = stackalloc float[perBlock * blocks];
		for ( var i = 0; i < blocks; i++ )
		{
			var to = (hadamard ? HadamardOrder[blocks - 2 + i] : i) * perBlock;
			for ( var j = 0; j < perBlock; j++ )
				tmp[to + j] = x[j * blocks + i];
		}

		tmp.CopyTo( x );
	}

	static void Interleave( Span<float> x, int perBlock, int blocks, bool hadamard )
	{
		Span<float> tmp = stackalloc float[perBlock * blocks];
		for ( var i = 0; i < blocks; i++ )
		{
			var from = (hadamard ? HadamardOrder[blocks - 2 + i] : i) * perBlock;
			for ( var j = 0; j < perBlock; j++ )
				tmp[j * blocks + i] = x[from + j];
		}

		tmp.CopyTo( x );
	}

	// Fills blocks of transient bands that got no pulses with noise near the previous frames' level, so their energy doesn't collapse.
	public static void AntiCollapse( Span<float> x, ReadOnlySpan<byte> collapse, int channels, ReadOnlySpan<float> energy, ReadOnlySpan<float> previous1,
		ReadOnlySpan<float> previous2, ReadOnlySpan<int> bits, uint seed )
	{
		const int lm = CeltMode.LM;
		for ( var i = 0; i < CeltMode.Bands; i++ )
		{
			var n0 = CeltMode.Width( i );
			// Depth in 1/8 bits.
			var depth = (1 + bits[i]) / (n0 << lm);
			var threshold = 0.5f * MathF.Exp( 0.6931471805599453094f * (-0.125f * depth) );
			var sqrt1 = 1f / MathF.Sqrt( n0 << lm );

			for ( var c = 0; c < channels; c++ )
			{
				var k = c * CeltMode.Bands + i;
				var diff = MathF.Max( 0, energy[k] - MathF.Min( previous1[k], previous2[k] ) );

				// Short blocks carry half the energy of a long one at LM 2.
				var r = 2f * MathF.Exp( 0.6931471805599453094f * -diff );
				r = MathF.Min( threshold, r );
				r *= sqrt1;

				var band = x.Slice( c * CeltMode.FrameSize + (CeltMode.Edges[i] << lm), n0 << lm );
				var refilled = false;
				for ( var block = 0; block < 1 << lm; block++ )
				{
					if ( (collapse[i * channels + c] & 1 << block) != 0 )
						continue;

					for ( var j = 0; j < n0; j++ )
					{
						seed = NextRandom( seed );
						band[(j << lm) + block] = (seed & 0x8000) != 0 ? r : -r;
					}

					refilled = true;
				}

				if ( refilled )
					Normalize( band, 1f );
			}
		}
	}
}
