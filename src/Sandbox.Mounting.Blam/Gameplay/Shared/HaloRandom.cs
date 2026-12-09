using System;

namespace HaloShared;

// A small deterministic random source, so every machine derives the same spread from a shot's seed.
public struct HaloRandom {
	uint _state;

	public HaloRandom( int seed ) {
		_state = (uint)seed * 2654435761u + 0x9E3779B9u;
		if ( _state == 0 ) _state = 1;
	}

	public uint NextUInt() {
		// xorshift32
		var x = _state;
		x ^= x << 13;
		x ^= x >> 17;
		x ^= x << 5;
		_state = x;
		return x;
	}

	public float Float() => (NextUInt() & 0xFFFFFF) / (float)0x1000000;
	public float Float( float min, float max ) => min + (max - min) * Float();

	// A uniformly random direction.
	public Vector3 Direction() {
		var z = Float( -1, 1 );
		var angle = Float() * MathF.PI * 2;
		var r = MathF.Sqrt( MathF.Max( 0, 1 - z * z ) );
		return new Vector3( r * MathF.Cos( angle ), r * MathF.Sin( angle ), z );
	}

	// A direction between the inner and outer cone angles in degrees around forward, the way Halo spreads a shot.
	public Vector3 InCone( Vector3 forward, float innerDegrees, float outerDegrees ) {
		if ( outerDegrees <= 0 ) return forward;

		var angle = Float( innerDegrees, MathF.Max( innerDegrees, outerDegrees ) ).DegreeToRadian();
		var spin = Float() * MathF.PI * 2;

		var right = MathF.Abs( forward.z ) < 0.99f ? Vector3.Cross( forward, Vector3.Up ).Normal : Vector3.Cross( forward, Vector3.Forward ).Normal;
		var up = Vector3.Cross( right, forward ).Normal;
		var offset = right * MathF.Cos( spin ) + up * MathF.Sin( spin );
		return (forward * MathF.Cos( angle ) + offset * MathF.Sin( angle )).Normal;
	}
}
