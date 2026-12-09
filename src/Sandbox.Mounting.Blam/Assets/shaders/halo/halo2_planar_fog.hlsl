// Halo 2's planar fog amount at a point (halo2_opaque.shader describes it); the including shader declares the planar fog attributes Halo2/PlanarFog.cs sets (g_vHaloPlanarFogPlane, g_vHaloPlanarFogColor, g_vHaloPlanarFogDepths, g_tHaloPlanarFogGradient, g_sHaloPlanarFogGradient).
#ifndef HALO2_PLANAR_FOG_HLSL
#define HALO2_PLANAR_FOG_HLSL

float Halo2PlanarFogAmount( float3 positionWs )
{
	float maxDensity = g_vHaloPlanarFogColor.w;
	if ( maxDensity <= 0 )
		return 0;

	float scale = g_vHaloPlanarFogDepths.z;
	float3 n = g_vHaloPlanarFogPlane.xyz;
	float d = g_vHaloPlanarFogPlane.w;
	float eye = saturate( ( d - dot( n, g_vCameraPositionWs / scale ) ) / g_vHaloPlanarFogDepths.y );
	if ( g_vHaloPlanarFogDepths.w > 0.5 && eye <= 0 )
		return 0;

	float below = d - dot( n, positionWs / scale );
	if ( below <= 0 && eye <= 0 )
		return 0;

	float u = saturate( dot( positionWs - g_vCameraPositionWs, g_vCameraDirWs ) / scale / g_vHaloPlanarFogDepths.x );
	float v = saturate( below / g_vHaloPlanarFogDepths.y );
	float4 h = g_tHaloPlanarFogGradient.SampleLevel( g_sHaloPlanarFogGradient, float2( u, v ), 0 );
	return saturate( h.a * ( 1 - eye ) * maxDensity + h.b * eye * maxDensity );
}

#endif
