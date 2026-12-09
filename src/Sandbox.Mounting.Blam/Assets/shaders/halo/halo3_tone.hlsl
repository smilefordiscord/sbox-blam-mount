// Halo 3's tone curve (final_composite's tone_curve_constants, as MCC sets them).
#ifndef HALO3_TONE_HLSL
#define HALO3_TONE_HLSL

// The tone curve's white point: Halo 3 materials write x = colour * 2^stops / H3WhitePoint.
static const float H3WhitePoint = 1.4938016;

// The curve on x: min( x, a ) * ( b + c x + d x^2 ).
float3 H3ToneCurve( float3 x, float4 curve )
{
	x = min( x, curve.x );
	return x * ( curve.y + x * ( curve.z + x * curve.w ) );
}

#endif
