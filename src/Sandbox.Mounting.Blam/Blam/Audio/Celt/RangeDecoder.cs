using System;
using System.Numerics;

namespace Blam.Audio.Celt;

// CELT's entropy decoder: range coded symbols come from the front of the frame, raw bits from the back.
sealed class RangeDecoder
{
	// Fractional bits of TellFrac, so allocations are in 1/8 bit.
	public const int BitRes = 3;

	const uint Top = 1u << 31;
	const uint Bottom = Top >> 8;
	// Bits of the first byte that go into the initial value: 7 for a 32 bit coder with 8 bit symbols.
	const int Extra = 7;

	byte[] _data;
	int _start;
	int _length;
	int _front;
	int _back;
	uint _backWindow;
	int _backBits;
	uint _value;
	uint _scale;
	int _carry;
	int _bitsRead;

	public uint Range { get; private set; }
	public bool Error { get; private set; }
	public int Length => _length;

	public void Reset( byte[] data, int start, int length )
	{
		_data = data;
		_start = start;
		_length = length;
		_front = 0;
		_back = 0;
		_backWindow = 0;
		_backBits = 0;
		Error = false;

		Range = 1u << Extra;
		_carry = NextFront();
		_value = Range - 1 - (uint)(_carry >> (8 - Extra));
		Renormalize();
		_bitsRead = 33;
	}

	int NextFront() => _front < _length ? _data[_start + _front++] : 0;

	int NextBack() => _back < _length ? _data[_start + _length - ++_back] : 0;

	public static int ILog( uint v ) => 32 - BitOperations.LeadingZeroCount( v );

	void Renormalize()
	{
		while ( Range <= Bottom )
		{
			_bitsRead += 8;
			Range <<= 8;
			var sym = _carry;
			_carry = NextFront();
			sym = ((sym << 8) | _carry) >> (8 - Extra);
			_value = ((_value << 8) + (255 & ~(uint)sym)) & (Top - 1);
		}
	}

	// Counts the whole frame as read, as a silent frame does.
	public void SkipToEnd() => _bitsRead += _length * 8 - Tell();

	// Whole bits used so far, rounded up.
	public int Tell() => _bitsRead - ILog( Range );

	// Bits used so far in 1/8 bits, rounded up.
	public int TellFrac()
	{
		var l = ILog( Range );
		var r = Range >> (l - 16);
		for ( var i = 0; i < BitRes; i++ )
		{
			r = (r * r) >> 15;
			var b = (int)(r >> 16);
			l = (l << 1) | b;
			r >>= b;
		}

		return (_bitsRead << BitRes) - l;
	}

	// The cumulative frequency of the next symbol out of total, to be followed by Update.
	public uint Peek( uint total )
	{
		_scale = Range / total;
		return total - Math.Min( _value / _scale + 1, total );
	}

	uint PeekPow2( int bits )
	{
		_scale = Range >> bits;
		return (1u << bits) - Math.Min( _value / _scale + 1, 1u << bits );
	}

	public void Update( uint low, uint high, uint total )
	{
		var s = _scale * (total - high);
		_value -= s;
		Range = low > 0 ? _scale * (high - low) : Range - s;
		Renormalize();
	}

	// A bit that is set with probability 1 / 2^logp.
	public bool Bit( int logp )
	{
		var s = Range >> logp;
		var set = _value < s;
		if ( set )
		{
			Range = s;
		}
		else
		{
			_value -= s;
			Range -= s;
		}

		Renormalize();
		return set;
	}

	// A symbol from an inverse cumulative table in units of 1 / 2^bits.
	public int Symbol( ReadOnlySpan<byte> icdf, int bits )
	{
		var step = Range >> bits;
		var high = Range;
		var low = step * icdf[0];
		var symbol = 0;
		while ( _value < low )
		{
			high = low;
			low = step * icdf[++symbol];
		}

		_value -= low;
		Range = high - low;
		Renormalize();
		return symbol;
	}

	// A uniform integer in [0, total), coded above 8 bits as a range coded top part and raw low bits.
	public uint Uniform( uint total )
	{
		var max = total - 1;
		var bits = ILog( max );
		if ( bits <= 8 )
		{
			var s = Peek( total );
			Update( s, s + 1, total );
			return s;
		}

		bits -= 8;
		var top = (max >> bits) + 1;
		var t = Peek( top );
		Update( t, t + 1, top );
		var value = (t << bits) | RawBits( bits );
		if ( value <= max )
			return value;

		Error = true;
		return max;
	}

	public uint RawBits( int bits )
	{
		while ( _backBits < bits )
		{
			_backWindow |= (uint)NextBack() << _backBits;
			_backBits += 8;
		}

		var value = _backWindow & ((1u << bits) - 1);
		_backWindow >>= bits;
		_backBits -= bits;
		_bitsRead += bits;
		return value;
	}

	// The Laplace-like distribution of coarse energy deltas: P(0) = zero / 32768 and each larger magnitude decays by decay / 16384.
	public int Laplace( int zero, int decay )
	{
		var f = (int)PeekPow2( 15 );
		var low = 0;
		var width = zero;
		var value = 0;
		if ( f >= zero )
		{
			value = 1;
			low = zero;
			// Every magnitude keeps a probability of at least 1, with room left for 16 of them.
			width = ((32768 - 32 - zero) * (16384 - decay) >> 15) + 1;
			while ( width > 1 && f >= low + 2 * width )
			{
				width *= 2;
				low += width;
				width = ((width - 2) * decay >> 15) + 1;
				value++;
			}

			if ( width <= 1 )
			{
				var steps = (f - low) >> 1;
				value += steps;
				low += 2 * steps;
			}

			if ( f < low + width )
				value = -value;
			else
				low += width;
		}

		Update( (uint)low, (uint)Math.Min( low + width, 32768 ), 32768 );
		return value;
	}
}
