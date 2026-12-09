using System;

namespace Blam;

// Inside the namespace so this wins over s&box's global Vector3 when this compiles into the mount.
using Vector3 = System.Numerics.Vector3;

// Halo 2's and Halo 3's colour interpolation through hue, saturation and value, the hue taking the shorter way round (as MCC blends change colour bounds); CE's change colours and Halo 2's decals have their own, which differ at the edges.
public static class HsvColor
{
	public static Vector3 Lerp( Vector3 a, Vector3 b, float t )
	{
		var (h0, s0, v0) = ToHsv( a );
		var (h1, s1, v1) = ToHsv( b );
		if ( Math.Abs( h0 - h1 ) > 0.5f )
		{
			if ( h1 > h0 )
				h0 += 1;
			else
				h1 += 1;
		}

		var h = h0 * (1 - t) + h1 * t;
		if ( h > 1 )
			h -= 1;
		var s = s0 * (1 - t) + s1 * t;
		var v = v0 * (1 - t) + v1 * t;
		if ( s == 0 )
			return new Vector3( v );

		h *= 6;
		var sector = (int)MathF.Floor( h );
		var f = h - sector;
		var p = v * (1 - s);
		var q = v * (1 - s * f);
		var u = v * (1 - s * (1 - f));
		return sector switch
		{
			0 => new( v, u, p ),
			1 => new( q, v, p ),
			2 => new( p, v, u ),
			3 => new( p, q, v ),
			4 => new( u, p, v ),
			_ => new( v, p, q ),
		};
	}

	static (float H, float S, float V) ToHsv( Vector3 c )
	{
		var max = Math.Max( c.X, Math.Max( c.Y, c.Z ) );
		var min = Math.Min( c.X, Math.Min( c.Y, c.Z ) );
		var d = max - min;
		var s = max == 0 ? 0 : d / max;
		if ( s == 0 )
			return (0, 0, max);

		var h = c.X == max ? (c.Y - c.Z) / d : c.Y == max ? (c.Z - c.X) / d + 2 : (c.X - c.Y) / d + 4;
		h /= 6;
		return (h < 0 ? h + 1 : h, s, max);
	}
}
