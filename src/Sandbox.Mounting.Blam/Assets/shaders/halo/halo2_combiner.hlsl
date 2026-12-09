// Halo 2's register combiner templates (transparent, plasma). The including shader declares g_sClamp and g_sWrap first.
#ifndef HALO2_COMBINER_HLSL
#define HALO2_COMBINER_HLSL

// A stage's map, clamped or wrapping as its bitmap's addressing says, saturated as the combiners read it.
float4 SampleMap( Texture2D map, float clampAddress, float2 uv )
{
	return saturate( clampAddress > 0.5 ? map.Sample( g_sClamp, uv ) : map.Sample( g_sWrap, uv ) );
}

#endif
