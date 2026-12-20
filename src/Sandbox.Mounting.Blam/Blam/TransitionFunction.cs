using System;

namespace Blam;

// Halo's transition functions: a 1024-entry byte table per shape, read with Halo's rounding and interpolation.
public static class TransitionFunction
{
	public const int Linear = 0, SquareRoot = 1, Square = 3, Fourth = 4, Cosine = 5, One = 6, Zero = 7;

	static readonly byte[][] Tables = new byte[8][];

	// Reach's tables hold trunc(255 * f(i / 1023)), checked byte for byte against haloreach.dll for every type but 2.
	static byte[] Table( int type ) => Tables[type] ??= Build( type );

	static byte[] Build( int type )
	{
		var table = new byte[1024];
		for ( var i = 0; i < 1024; i++ )
		{
			var x = i / 1023.0;
			var y = type switch
			{
				SquareRoot => Math.Sqrt( x ),
				Square => x * x,
				Fourth => x * x * x * x,
				Cosine => (1 - Math.Cos( x * Math.PI )) / 2,
				One => 1.0,
				Zero => 0.0,
				_ => throw new ArgumentOutOfRangeException( nameof( type ), type, "transition function shape not reversed" ),
			};
			table[i] = (byte)Math.Clamp( (int)(y * 255.0), 0, 255 );
		}
		return table;
	}

	// The index rounds x * 1023 - 0.1 to the nearest entry but interpolates by the fraction of x * 1023, as the game does.
	public static float Evaluate( int type, float x )
	{
		x = x < 0f ? 0f : MathF.Min( 1f, x );
		if ( type == Linear ) return x;
		var table = Table( type );
		var scaled = x * 1023f;
		var fraction = scaled - (int)scaled;
		var shifted = scaled - 0.1f;
		var index = (int)((shifted >= 0f ? 0.5f : -0.5f) + shifted);
		var value = table[index] * (1f / 255f);
		if ( index != 1023 ) value = table[index + 1] * (1f / 255f) * fraction + (1f - fraction) * value;
		return Math.Clamp( value, 0f, 1f );
	}
}
