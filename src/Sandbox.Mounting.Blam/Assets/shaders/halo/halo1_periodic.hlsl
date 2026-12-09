// Halo 1's periodic functions for animated shaders.
#ifndef HALO1_PERIODIC_HLSL
#define HALO1_PERIODIC_HLSL

float Hash( float n )
{
	return frac( sin( n * 12.9898 ) * 43758.5453 );
}

float SmoothNoise( float t )
{
	float i = floor( t );
	float f = frac( t );
	return lerp( Hash( i ), Hash( i + 1.0 ), f * f * ( 3.0 - 2.0 * f ) );
}

// Halo's periodic functions, 0..1 over one period. The random ones (noise, jitter, wander, spark) are approximations: noise drifts smoothly, jitter flickers, wander drifts slowly, spark is mostly off with short bursts.
float Periodic( float function, float t )
{
	if ( function < 0.5 ) return 1.0;									// one
	if ( function < 1.5 ) return 0.0;									// zero
	if ( function < 3.5 ) return 0.5 + 0.5 * cos( t * 6.2831853 );		// cosine
	if ( function < 5.5 ) return 1.0 - abs( 2.0 * frac( t ) - 1.0 );	// diagonal wave
	if ( function < 7.5 ) return frac( t );								// slide
	if ( function < 8.5 ) return SmoothNoise( t * 4.0 );				// noise
	if ( function < 9.5 ) return Hash( floor( t * 16.0 ) );				// jitter
	if ( function < 10.5 ) return SmoothNoise( t );						// wander
	return Hash( floor( t * 8.0 ) ) > 0.85 ? 1.0 : 0.0;					// spark
}

#endif
