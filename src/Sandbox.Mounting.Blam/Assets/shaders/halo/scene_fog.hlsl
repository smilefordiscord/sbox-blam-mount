// s&box's own fog as Halo's shaders apply it, pixel shaders only (it needs common/pixel.hlsl).
#ifndef HALO_SCENE_FOG_HLSL
#define HALO_SCENE_FOG_HLSL

// What fog leaves of light added at a point: Halo faded added light by 1 - its fog density in gamma space, while s&box's transmittance is 1 - density^2.2 (ScenarioSceneLoader.BuildFog), far too little.
float HaloAddedLightFade( float3 positionWs, float2 positionSs )
{
	return ( 1 - pow( saturate( 1 - DoAtmospherics( positionWs, positionSs, float4( 0, 0, 0, 1 ), true ).a ), 1.0 / 2.2 ) );
}

// s&box's fog at a point: rgb what it adds over black, a what it lets through (no fog: 0 and 1).
float4 HaloSceneFog( float3 positionWs, float2 positionSs )
{
	if ( !g_bFogEnabled )
		return float4( 0, 0, 0, 1 );
	return float4( Fog::Apply( positionWs, positionSs, float3( 0, 0, 0 ) ), Fog::ModulationTransmittance( positionWs, positionSs ) );
}

#endif
