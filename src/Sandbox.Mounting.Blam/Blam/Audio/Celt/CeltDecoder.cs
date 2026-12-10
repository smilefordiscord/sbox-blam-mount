using System;

namespace Blam.Audio.Celt;

// A CELT 0.11 decoder for one mono or stereo FMOD stream (see CeltMode). Frames must come in order: energies, the MDCT overlap and the post-filter carry over.
// CELT 0.11 has no spec apart from libcelt, which this follows for the decoding math; no packet loss concealment, since every frame is there.
public sealed class CeltDecoder
{
	public const int SampleRate = CeltMode.SampleRate;
	public const int FrameSize = CeltMode.FrameSize;

	const int BitRes = RangeDecoder.BitRes;
	const int Bands = CeltMode.Bands;
	const int N = CeltMode.FrameSize;
	const int Overlap = CeltMode.Overlap;
	// The post-filter's longest period, so how much past output it reads.
	const int History = 1024;

	static readonly byte[] TrimModel = [126, 124, 119, 109, 87, 41, 19, 9, 4, 2, 0];
	static readonly byte[] SpreadModel = [25, 23, 2, 0];
	static readonly byte[] TapsetModel = [2, 1, 0];
	static readonly byte[] SmallEnergyModel = [2, 1, 0];

	// Time-frequency resolution change per band at LM 2: long then transient frames, each for tf_select 0 and 1, and the band's flag.
	static readonly sbyte[] TfChanges = [0, -2, 0, -3, 2, 0, 1, -1];

	// Post-filter taps per tapset: the centre, then the pairs one and two samples out.
	static readonly float[][] CombTaps =
	[
		[0.3066406250f, 0.2170410156f, 0.1296386719f],
		[0.4638671875f, 0.2680664062f, 0.0f],
		[0.7998046875f, 0.1000976562f, 0.0f],
	];

	// Coarse energy prediction from the previous frame and from the band below, at LM 2.
	const float InterPrediction = 21248 / 32768f;
	const float InterBeta = 12124 / 32768f;
	const float IntraBeta = 4915 / 32768f;
	const float Preemphasis = 0.8500061035f;

	readonly int _channels;
	readonly RangeDecoder _dec = new();
	readonly CeltBands _bands;

	// Per channel: past output for the post-filter, this frame, then the next frame's MDCT overlap.
	readonly float[][] _synthesis;
	readonly float[] _deemphasis = new float[2];
	// Band energies in log2 units relative to CeltMode.MeanEnergy: this frame's, then the two before for anti-collapse.
	readonly float[] _energy;
	readonly float[] _previous1;
	readonly float[] _previous2;
	uint _seed;

	int _pitch;
	float _gain;
	int _tapset;

	// Per frame scratch.
	readonly float[] _spectrum;
	readonly float[] _fft = new float[N];
	readonly int[] _cap = new int[Bands];
	readonly int[] _boost = new int[Bands];
	readonly int[] _tf = new int[Bands];
	readonly int[] _bits = new int[Bands];
	readonly int[] _fine = new int[Bands];
	readonly int[] _finePriority = new int[Bands];
	readonly byte[] _collapse;

	public int Channels => _channels;

	public CeltDecoder( int channels )
	{
		if ( channels is < 1 or > 2 )
			throw new ArgumentOutOfRangeException( nameof( channels ) );

		_channels = channels;
		_bands = new CeltBands( channels );
		_synthesis = new float[channels][];
		for ( var c = 0; c < channels; c++ )
			_synthesis[c] = new float[History + N + Overlap];

		_energy = new float[channels * Bands];
		_previous1 = new float[channels * Bands];
		_previous2 = new float[channels * Bands];
		_spectrum = new float[channels * N];
		_collapse = new byte[channels * Bands];

		for ( var i = 0; i < Bands; i++ )
			_cap[i] = (CeltMode.Caps[channels - 1][i] + 64) * channels * (CeltMode.Width( i ) << CeltMode.LM) >> 2;
	}

	// Decodes one frame into pcm as FrameSize interleaved samples per channel in [-1, 1]; false if the frame was corrupt (the output is still written).
	public bool Decode( byte[] data, int offset, int length, Span<float> pcm )
	{
		var dec = _dec;
		var c = _channels;
		dec.Reset( data, offset, length );
		var totalBits = length * 8;

		var tell = dec.Tell();
		var silence = tell == 1 && dec.Bit( 15 );
		if ( silence )
		{
			dec.SkipToEnd();
			tell = totalBits;
		}

		// The pitch post-filter's period, gain and taps.
		var pitch = 0;
		var gain = 0f;
		var tapset = 0;
		if ( tell + 16 <= totalBits )
		{
			if ( dec.Bit( 1 ) )
			{
				var octave = (int)dec.Uniform( 6 );
				pitch = (16 << octave) + (int)dec.RawBits( 4 + octave ) - 1;
				var quantizedGain = (int)dec.RawBits( 3 );
				if ( dec.Tell() + 2 <= totalBits )
					tapset = dec.Symbol( TapsetModel, 2 );

				gain = 0.09375f * (quantizedGain + 1);
			}

			tell = dec.Tell();
		}

		var transient = false;
		if ( tell + 3 <= totalBits )
		{
			transient = dec.Bit( 3 );
			tell = dec.Tell();
		}

		var intra = tell + 3 <= totalBits && dec.Bit( 3 );
		DecodeCoarseEnergy( intra );
		DecodeTimeFrequency( transient );

		var spread = dec.Tell() + 4 <= totalBits ? dec.Symbol( SpreadModel, 5 ) : CeltBands.SpreadNormal;

		// Dynalloc: bands the encoder boosted above the allocation curve, a quantum at a time.
		var budget = totalBits << BitRes;
		var fracTell = dec.TellFrac();
		var boostCost = 6;
		for ( var i = 0; i < Bands; i++ )
		{
			var width = c * CeltMode.Width( i ) << CeltMode.LM;
			// A quantum is 6 bits, but no more than a bit per bin and no less than an eighth.
			var quantum = Math.Min( width << BitRes, Math.Max( 6 << BitRes, width ) );
			var cost = boostCost;
			var boost = 0;
			while ( fracTell + (cost << BitRes) < budget && boost < _cap[i] )
			{
				var more = dec.Bit( cost );
				fracTell = dec.TellFrac();
				if ( !more )
					break;

				boost += quantum;
				budget -= quantum;
				cost = 1;
			}

			_boost[i] = boost;
			if ( boost > 0 )
				boostCost = Math.Max( 2, boostCost - 1 );
		}

		var trim = fracTell + (6 << BitRes) <= budget ? dec.Symbol( TrimModel, 7 ) : 5;

		var bits = (length * 8 << BitRes) - dec.TellFrac() - 1;
		var antiCollapseReserve = transient && bits >= (CeltMode.LM + 2 << BitRes) ? 1 << BitRes : 0;
		bits -= antiCollapseReserve;

		var allocation = CeltAllocation.Compute( dec, c, _boost, _cap, trim, bits, _bits, _fine, _finePriority );
		DecodeFineEnergy();

		var x = _spectrum.AsSpan( 0, c * N );
		_bands.Decode( dec, x[..N], c == 2 ? x[N..] : Span<float>.Empty, _collapse, _bits, transient, spread, allocation.DualStereo, allocation.Intensity,
			_tf, length * (8 << BitRes) - antiCollapseReserve, allocation.Balance, allocation.CodedBands, ref _seed );

		var antiCollapse = antiCollapseReserve > 0 && dec.RawBits( 1 ) != 0;
		DecodeFinalEnergy( length * 8 - dec.Tell() );

		if ( antiCollapse )
			CeltBands.AntiCollapse( x, _collapse, c, _energy, _previous1, _previous2, _bits, _seed );

		if ( silence )
			_energy.AsSpan().Fill( -28f );

		Denormalize( x, silence );
		Synthesize( x, transient, pitch, gain, tapset, pcm );

		if ( transient )
		{
			for ( var i = 0; i < _energy.Length; i++ )
				_previous1[i] = MathF.Min( _previous1[i], _energy[i] );
		}
		else
		{
			_previous1.CopyTo( _previous2, 0 );
			_energy.CopyTo( _previous1, 0 );
		}

		_seed = dec.Range;
		return dec.Tell() <= totalBits && !dec.Error;
	}

	// The coarse energies: 6 dB steps predicted from the previous frame and the bands below.
	void DecodeCoarseEnergy( bool intra )
	{
		var dec = _dec;
		var model = CeltMode.EnergyModel[intra ? 1 : 0];
		var prediction = intra ? 0 : InterPrediction;
		var beta = intra ? IntraBeta : InterBeta;
		var budget = dec.Length * 8;
		Span<float> below = stackalloc float[2];

		for ( var i = 0; i < Bands; i++ )
		{
			for ( var c = 0; c < _channels; c++ )
			{
				// Fewer bits left means a cruder code: Laplace, then a three-symbol table, then one bit, then -1.
				int q;
				var left = budget - dec.Tell();
				if ( left >= 15 )
				{
					var p = 2 * Math.Min( i, 20 );
					q = dec.Laplace( model[p] << 7, model[p + 1] << 6 );
				}
				else if ( left >= 2 )
				{
					q = dec.Symbol( SmallEnergyModel, 2 );
					q = (q >> 1) ^ -(q & 1);
				}
				else
				{
					q = left >= 1 ? -(dec.Bit( 1 ) ? 1 : 0) : -1;
				}

				var k = c * Bands + i;
				var old = MathF.Max( -9f, _energy[k] );
				_energy[k] = prediction * old + below[c] + q;
				below[c] = below[c] + q - beta * q;
			}
		}
	}

	// Per band flags that change its time-frequency resolution, then which of two tables they index.
	void DecodeTimeFrequency( bool transient )
	{
		var dec = _dec;
		var budget = dec.Length * 8;
		var tell = dec.Tell();
		var cost = transient ? 2 : 4;
		var selectReserve = tell + cost + 1 <= budget ? 1 : 0;
		budget -= selectReserve;

		var flag = 0;
		var changed = 0;
		for ( var i = 0; i < Bands; i++ )
		{
			if ( tell + cost <= budget )
			{
				flag ^= dec.Bit( cost ) ? 1 : 0;
				tell = dec.Tell();
				changed |= flag;
			}

			_tf[i] = flag;
			cost = transient ? 4 : 5;
		}

		var table = transient ? 4 : 0;
		var select = 0;
		if ( selectReserve != 0 && TfChanges[table + changed] != TfChanges[table + 2 + changed] )
			select = dec.Bit( 1 ) ? 1 : 0;

		for ( var i = 0; i < Bands; i++ )
			_tf[i] = TfChanges[table + 2 * select + _tf[i]];
	}

	// Refines the energies with the fine bits the allocation gave each band.
	void DecodeFineEnergy()
	{
		for ( var i = 0; i < Bands; i++ )
		{
			var bits = _fine[i];
			if ( bits <= 0 )
				continue;

			for ( var c = 0; c < _channels; c++ )
			{
				var q = (int)_dec.RawBits( bits );
				_energy[c * Bands + i] += (q + 0.5f) * (1 << (14 - bits)) * (1f / 16384) - 0.5f;
			}
		}
	}

	// Spends the bits left at the end of the frame on one more fine energy bit per band, priority bands first.
	void DecodeFinalEnergy( int bitsLeft )
	{
		for ( var priority = 0; priority < 2; priority++ )
		{
			for ( var i = 0; i < Bands && bitsLeft >= _channels; i++ )
			{
				if ( _fine[i] >= CeltMode.MaxFineBits || _finePriority[i] != priority )
					continue;

				for ( var c = 0; c < _channels; c++ )
				{
					var q = (int)_dec.RawBits( 1 );
					_energy[c * Bands + i] += (q - 0.5f) * (1 << (14 - _fine[i] - 1)) * (1f / 16384);
					bitsLeft--;
				}
			}
		}
	}

	// Scales the unit norm band shapes by their energies.
	void Denormalize( Span<float> x, bool silence )
	{
		const int m = CeltMode.Blocks;
		for ( var c = 0; c < _channels; c++ )
		{
			var spectrum = x.Slice( c * N, N );
			for ( var i = 0; i < Bands; i++ )
			{
				var amplitude = silence ? 0f : (float)Math.Exp( 0.6931471805599453094 * (_energy[c * Bands + i] + CeltMode.MeanEnergy[i]) );
				for ( var j = m * CeltMode.Edges[i]; j < m * CeltMode.Edges[i + 1]; j++ )
					spectrum[j] *= amplitude;
			}

			spectrum[(m * CeltMode.Edges[Bands])..].Clear();
		}
	}

	// Inverse MDCTs, the pitch post-filter and de-emphasis.
	void Synthesize( Span<float> x, bool transient, int pitch, float gain, int tapset, Span<float> pcm )
	{
		const int frame = History;
		var blocks = transient ? CeltMode.Blocks : 1;
		var oldPitch = Math.Max( _pitch, 15 );

		for ( var c = 0; c < _channels; c++ )
		{
			var mem = _synthesis[c];
			// Drop the oldest frame; the last frame's overlap tail lands where this frame starts, ready to be added to.
			Array.Copy( mem, N, mem, 0, History + Overlap );

			var spectrum = x.Slice( c * N, N );
			for ( var b = 0; b < blocks; b++ )
				CeltImdct.Inverse( spectrum[b..], blocks, transient, mem.AsSpan( frame + b * CeltMode.ShortSize ), _fft );

			// The first overlap still runs the previous frame's filter, then it cross-fades to this frame's.
			CombFilter( mem, frame, Overlap, oldPitch, oldPitch, _gain, _gain, _tapset, _tapset, false );
			CombFilter( mem, frame + Overlap, N - Overlap, oldPitch, pitch, _gain, gain, _tapset, tapset, true );

			var m = _deemphasis[c];
			for ( var j = 0; j < N; j++ )
			{
				var sample = mem[frame + j] + m;
				m = Preemphasis * sample;
				pcm[j * _channels + c] = sample * (1f / 32768f);
			}

			_deemphasis[c] = m;
		}

		_pitch = pitch;
		_gain = gain;
		_tapset = tapset;
	}

	// A comb filter at the pitch period, in place over buf[at..at + n], cross-fading from the old to the new parameters over the overlap when fade is set.
	static void CombFilter( float[] buf, int at, int n, int t0, int t1, float g0, float g1, int tapset0, int tapset1, bool fade )
	{
		if ( g0 == 0 && g1 == 0 )
			return;

		var g00 = g0 * CombTaps[tapset0][0];
		var g01 = g0 * CombTaps[tapset0][1];
		var g02 = g0 * CombTaps[tapset0][2];
		var g10 = g1 * CombTaps[tapset1][0];
		var g11 = g1 * CombTaps[tapset1][1];
		var g12 = g1 * CombTaps[tapset1][2];

		var i = 0;
		if ( fade )
		{
			var window = CeltMode.Window;
			for ( ; i < Overlap; i++ )
			{
				var f = window[i] * window[i];
				var p = at + i;
				buf[p] = buf[p]
					+ (1 - f) * g00 * buf[p - t0]
					+ (1 - f) * g01 * buf[p - t0 - 1]
					+ (1 - f) * g01 * buf[p - t0 + 1]
					+ (1 - f) * g02 * buf[p - t0 - 2]
					+ (1 - f) * g02 * buf[p - t0 + 2]
					+ f * g10 * buf[p - t1]
					+ f * g11 * buf[p - t1 - 1]
					+ f * g11 * buf[p - t1 + 1]
					+ f * g12 * buf[p - t1 - 2]
					+ f * g12 * buf[p - t1 + 2];
			}
		}

		if ( g1 == 0 )
			return;

		for ( ; i < n; i++ )
		{
			var p = at + i;
			buf[p] = buf[p]
				+ g10 * buf[p - t1]
				+ g11 * buf[p - t1 - 1]
				+ g11 * buf[p - t1 + 1]
				+ g12 * buf[p - t1 - 2]
				+ g12 * buf[p - t1 + 2];
		}
	}
}
