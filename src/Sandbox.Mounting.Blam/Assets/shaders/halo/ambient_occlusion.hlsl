#ifndef HALO_AMBIENT_OCCLUSION_HLSL
#define HALO_AMBIENT_OCCLUSION_HLSL

#include "halo/color.hlsl"

// s&box's screen-space ambient occlusion (GTAO, Sandbox.AmbientOcclusion), linear visibility in 0..1.
// Returns 1 when AO is off, on translucent shaders (which skip the depth prepass), and in 3D skybox
// views (depthMax = 0.02, which otherwise read the main world's AO texture).
float HaloAmbientOcclusion( float4 positionSs )
{
#if S_TRANSLUCENT
	return 1.0;
#else
	if ( g_flViewportMaxZ < 0.5 )
		return 1.0;
	return ScreenSpaceAmbientOcclusion::Sample( positionSs - float4( g_vViewportOffset, 0, 0 ) );
#endif
}

// Multi-bounce diffuse occlusion for a linear albedo, matching s&box's CalculateDiffuseAmbientOcclusion
// (Jimenez et al. 2016): bright surfaces bounce some of the occluded light back instead of crushing corners.
float3 HaloDiffuseAmbientOcclusion( float ao, float3 linearAlbedo )
{
	if ( ao >= 0.9999 )
		return 1.0;

	float3 a = saturate( linearAlbedo );
	float3 cubic = 2.0404 * a - 0.3324;
	float3 square = -4.7951 * a + 0.6417;
	float3 linearTerm = 2.7552 * a + 0.6903;
	float3 bounced = ( ( ao * cubic + square ) * ao + linearTerm ) * ao;
	return max( ao.xxx, bounced );
}

// Scales a gamma-space Halo colour or light by a linear occlusion factor.
float3 HaloScaleGammaByLinear( float3 gammaColor, float3 linearScale )
{
	return LinearToGamma( GammaToLinear( gammaColor ) * linearScale );
}

#endif
