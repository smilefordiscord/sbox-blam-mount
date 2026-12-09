// Halo's atmospheric fog from s&box's gradient fog constants, which the mount sets from the level's fog.
#ifndef HALO_FOG_HLSL
#define HALO_FOG_HLSL

#include "color.hlsl"

// How far through the gradient fog a point is, 0-1 by view depth.
float HaloFogDepth( float3 positionWs )
{
	float depth = dot( positionWs - g_vCameraPositionWs, g_vCameraDirWs );
	return saturate( g_vGradientFogBiasAndScale.x + g_vGradientFogBiasAndScale.z * depth );
}

// Halo CE's fog amount: linear in view depth from the start distance to the maximum density at the opaque distance (halo1_environment.shader has the details).
float Halo1FogAmount( float3 positionWs )
{
	if ( !g_bFogEnabled || !g_bGradientFogEnabled )
		return 0;

	return HaloFogDepth( positionWs ) * pow( saturate( g_vGradientFogColor_Opacity.w ), 1.0 / 2.2 );
}

// Halo 2's fog amount, none on the sky.
float Halo2FogAmount( float3 positionWs, bool sky )
{
	if ( !g_bFogEnabled || !g_bGradientFogEnabled || sky )
		return 0;

	float u = HaloFogDepth( positionWs );
	return smoothstep( 0, 1, saturate( ( 16 * u - 0.5 ) / 15 ) ) * saturate( g_vGradientFogColor_Opacity.w );
}

// The fog colour back in Halo's gamma space.
float3 HaloFogColor()
{
	return LinearToGamma( g_vGradientFogColor_Opacity.rgb );
}

#endif
