// The sRGB curve between Halo's gamma space colours and linear light, shared by every game's shaders.
#ifndef HALO_COLOR_HLSL
#define HALO_COLOR_HLSL

// The curve itself, for colours already clamped as the caller needs.
float3 SrgbCurveToLinear( float3 c )
{
	return lerp( pow( ( c + 0.055 ) / 1.055, 2.4 ), c / 12.92, step( c, 0.04045 ) );
}

float3 SrgbCurveToGamma( float3 c )
{
	return lerp( 1.055 * pow( c, 1.0 / 2.4 ) - 0.055, c * 12.92, step( c, 0.0031308 ) );
}

// Negatives go to 0 and values past 1 stay, so a round trip leaves bright pixels as they were.
float3 GammaToLinear( float3 c )
{
	return SrgbCurveToLinear( max( c, 0 ) );
}

float3 LinearToGamma( float3 c )
{
	return SrgbCurveToGamma( max( c, 0 ) );
}

// Clamped to 0-1 first.
float3 GammaToLinearSaturated( float3 c )
{
	return SrgbCurveToLinear( saturate( c ) );
}

float3 LinearToGammaSaturated( float3 c )
{
	return SrgbCurveToGamma( saturate( c ) );
}

#endif
