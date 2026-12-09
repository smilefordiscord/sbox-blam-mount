// Halo 2's function evaluator for time curves (shader_engine.md section 5.1): texture coordinate scrolling and animated constants.
#ifndef HALO2_FUNCTIONS_HLSL
#define HALO2_FUNCTIONS_HLSL

// A shader that defines HALO2_OWN_TRANSITION_SHAPE brings its own TransitionShape.
#ifndef HALO2_OWN_TRANSITION_SHAPE
float TransitionShape( float shape, float x )
{
	if ( shape < 0.5 ) return x;
	if ( shape < 1.5 ) return sqrt( x );
	if ( shape < 2.5 ) return sqrt( sqrt( x ) );
	if ( shape < 3.5 ) return x * x;
	if ( shape < 4.5 ) return x * x * x * x;
	if ( shape < 5.5 ) return 0.5 - 0.5 * cos( 3.14159265 * x );
	return shape < 6.5 ? 1 : 0;
}
#endif

float PeriodicShape( float shape, float x )
{
	float t = frac( x );
	if ( shape < 0.5 ) return 1;
	if ( shape < 1.5 ) return 0;
	if ( shape < 3.5 ) return 0.5 + 0.5 * cos( 6.2831853 * t );
	if ( shape < 5.5 ) return 1 - abs( 2 * t - 1 );
	if ( shape < 7.5 ) return t;
	return 0.5 + 0.25 * sin( 6.2831853 * t ) + 0.25 * sin( 6.2831853 * 2.7 * t );
}

// A curve's value 0-1 at the current time: A = (type + 16 shape, period in seconds, output min, output max), B = the curve's constants; input = time / period, wrapped unless periodic.
float AnimatedFraction( float4 a, float4 b )
{
	float type = fmod( a.x, 16 );
	float shape = floor( a.x / 16 );
	float x = g_flTime / a.y;
	float f;
	if ( type < 0.5 ) f = frac( x );
	else if ( type < 2.5 ) f = lerp( b.x, b.y, TransitionShape( shape, frac( x ) ) );
	else if ( type < 3.5 ) f = lerp( b.z, b.w, PeriodicShape( shape, x * b.x + b.y ) );
	else if ( type < 4.5 ) f = frac( x ) * b.x + b.y;
	else f = lerp( b.x, b.y, pow( frac( x ), b.z ) );
	return saturate( f );
}

// A curve's output between its min and max, 0 without a curve (a period of 0).
float AnimatedValue( float4 a, float4 b )
{
	return a.y > 0 ? lerp( a.z, a.w, AnimatedFraction( a, b ) ) : 0;
}

// A texture coordinate set: u' = dot( (u, v, 1), U.xyz ), v' = dot( (u, v, 1), V.xyz ), plus each offset's curve.
float2 UvSet( float2 uv, float4 u, float4 v, float4 animUA, float4 animUB, float4 animVA, float4 animVB )
{
	return float2( dot( float3( uv, 1 ), u.xyz ) + AnimatedValue( animUA, animUB ), dot( float3( uv, 1 ), v.xyz ) + AnimatedValue( animVA, animVB ) );
}

// A constant with an animated value written into the component it targets: 0-3, or 4 for rgb.
float4 WithAnimatedComponent( float4 value, float4 v, int component )
{
	if ( component >= 4 ) value.xyz = v.xyz;
	else if ( component == 0 ) value.x = v.x;
	else if ( component == 1 ) value.y = v.x;
	else if ( component == 2 ) value.z = v.x;
	else value.w = v.x;
	return value;
}

// An animated constant applied to the pixel shader constant registers c1-c7: its curve, the values at its ends, and the target (register, component, 1 if used).
void ApplyAnimatedConstant( inout float4 c[8], float4 a, float4 b, float4 lo, float4 hi, float3 target )
{
	if ( target.z < 0.5 || a.y <= 0 )
		return;

	float4 value = lerp( lo, hi, AnimatedFraction( a, b ) );
	int r = clamp( (int)target.x, 1, 7 );
	int component = (int)target.y;
	if ( component >= 4 ) c[r].xyz = value.xyz;
	else if ( component == 0 ) c[r].x = value.x;
	else if ( component == 1 ) c[r].y = value.x;
	else if ( component == 2 ) c[r].z = value.x;
	else c[r].w = value.x;
}

#endif
