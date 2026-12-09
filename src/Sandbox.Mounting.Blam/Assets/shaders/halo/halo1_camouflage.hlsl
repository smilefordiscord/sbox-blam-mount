// Halo 1's active camouflage: the frame copy read off the pixel's own position by a perturbation looked up by the surface's normal as the camera sees it.
// The including shader declares g_tFrameBufferCopyTexture, g_sClamp, g_flDistortionCube, g_vCamoRefraction, g_vCamoDistanceFalloff, g_vCamoTint, g_vCamoHyperStealthTint and g_flHaloCamoHyperStealth first.
#ifndef HALO1_CAMOUFLAGE_HLSL
#define HALO1_CAMOUFLAGE_HLSL

#include "color.hlsl"
#include "frame_copy.hlsl"

float4 SampleDistortion( float3 dir )
{
	if ( g_flDistortionCube >= 0 )
		return Bindless::GetTextureCube( (int)round( g_flDistortionCube ) ).SampleLevel( g_sClamp, dir, 0 );
	return float4( 0.5, 0.5, 1.0, 0.0 );
}

// The bend of the frame copy read as a fraction of the screen: the perturbation (-1..1, in 320x240 pixels of Halo's frame copy) times the refraction amount and the camouflage, less with distance.
float2 CamouflageOffset( float3 positionWs, float3 normal, float camo, out float2 perturbation )
{
	// The normal as the camera sees it: x right, y up, z toward the camera.
	float3 forward = g_vCameraDirWs.xyz;
	float3 right = normalize( cross( forward, g_vCameraUpDirWs.xyz ) );
	float3 up = cross( right, forward );
	float3 viewNormal = float3( dot( normal, right ), dot( normal, up ), -dot( normal, forward ) );

	float hyper = saturate( g_flHaloCamoHyperStealth );
	float refraction = lerp( g_vCamoRefraction.x, g_vCamoRefraction.y, hyper );
	float falloff = lerp( g_vCamoDistanceFalloff.x, g_vCamoDistanceFalloff.y, hyper );

	perturbation = SampleDistortion( viewNormal ).rg * 2 - 1;
	float depth = max( dot( positionWs - g_vCameraPositionWs, forward ), 1 );
	return perturbation * refraction * camo * saturate( falloff / depth ) / float2( 320, -240 );
}

// The tint, between the normal and the hyper stealth one.
float3 CamouflageTint()
{
	return lerp( g_vCamoTint, g_vCamoHyperStealthTint, saturate( g_flHaloCamoHyperStealth ) );
}

// s&box's frame copy holds a thin dark rim along a camouflaged unit's outline (most likely a screen space effect darkening the level around the unit's depth), and near the silhouette the bend stretches it into dark slivers, so a bent read far darker than the unbent one takes the unbent one instead.
float3 UnbentWhereDarker( float3 behind, float2 pixel )
{
	float3 straight = g_tFrameBufferCopyTexture.SampleLevel( g_sClamp, PixelFrameCopyUv( pixel ), 0 ).rgb;
	if ( max( behind.r, max( behind.g, behind.b ) ) < 0.1 * max( straight.r, max( straight.g, straight.b ) ) )
		behind = straight;
	return behind;
}

// The level behind a camouflaged unit, tinted in Halo's gamma space frame buffer.
float3 Camouflage( float2 positionSs, float3 positionWs, float3 normal, float camo )
{
	float2 perturbation;
	float2 screenUv = positionSs * g_vInvViewportSize + CamouflageOffset( positionWs, normal, camo, perturbation );
	float3 behind = g_tFrameBufferCopyTexture.SampleLevel( g_sClamp, FrameCopyUv( screenUv ), 0 ).rgb;
	return UnbentWhereDarker( behind, positionSs ) * GammaToLinear( CamouflageTint() );
}

#endif
