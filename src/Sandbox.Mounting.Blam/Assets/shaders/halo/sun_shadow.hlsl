// The sun's shadow on objects and the level, shared by Halo 1 and Halo 3 (pixel shaders, after common/pixel.hlsl).
#ifndef HALO_SUN_SHADOW_HLSL
#define HALO_SUN_SHADOW_HLSL

// The sun's shadow, as DirectionalLightShadow::GetVisibility gives it, with three changes:
// - The cascade is the first whose shadow map square holds the point, not the first whose sphere does. s&box leaves out of each cascade the casters entirely inside a box at the previous one's center (they're in that one), but a point under such a caster can be outside the previous sphere: its shadow went missing whenever the camera moved that boundary across it. Under the box, the previous square always holds it. The point must be inside the cascade's depth range too, as the sphere made sure of: from high up, a near cascade's square falls on ground further along the sunlight than its far plane, where nothing on that ground is in its shadow map (a tank on the far side of another lost its shadow whenever the camera looked down on the two).
// - s&box's filter is turned by a noise fixed to the screen (for temporal antialiasing), which left a hatching on the edges; here it gets a fixed screen position, so one fixed turn.
// - Over the outer 8% of each square it blends into the next, coarser cascade (wider made shadows dip partway: two offset, differently blurred copies averaged), and the last fades out to no shadow, instead of stepping (Halo's object shadows faded out with distance too).
static const float SunCascadeBlend = 0.08;

float3 SunCascadePosition( uint c, float3 positionWs, out float edge )
{
	float3 shadowPos = mul( g_DirectionalLightWorldToShadowViewMatrices[c], float4( positionWs, 1 ) ).xyz;
	edge = max( abs( shadowPos.x - 0.5 ), abs( shadowPos.y - 0.5 ) ) * 2;
	// Reversed depth: 1 at the near plane (toward the sun), 0 at the far plane. Outside that, outside the cascade.
	if ( shadowPos.z <= 0 || shadowPos.z >= 1 )
		edge = 2;
	return shadowPos;
}

// The sun's visibility at a point (1 lit) and the cascade it came from (-1 outside them all).
float SunCascadeVisibility( float3 positionWs, float3 normalWs, out int cascade )
{
	cascade = -1;
	uint count = min( g_DirectionalLightCascadeCount, MAX_CASCADE_COUNT );

	[loop]
	for ( uint c = 0; c < count; c++ )
	{
		float edge;
		SunCascadePosition( c, positionWs, edge );
		if ( edge >= 0.97 )
			continue;

		float visibility = DirectionalLightShadow::SampleCascade( c, positionWs, normalWs, float2( 0, 0 ) );
		float blend = saturate( ( edge - ( 0.97 - SunCascadeBlend ) ) / SunCascadeBlend );
		if ( blend > 0 )
		{
			float next = 1;
			float nextEdge;
			if ( c + 1 < count )
			{
				SunCascadePosition( c + 1, positionWs, nextEdge );
				if ( nextEdge < 0.97 )
					next = DirectionalLightShadow::SampleCascade( c + 1, positionWs, normalWs, float2( 0, 0 ) );
			}
			visibility = lerp( visibility, next, blend );
		}
		cascade = c;
		return visibility;
	}

	return 1;
}

// Where the sun is blocked from a point: the mean depth of the occluding shadow map texels over the filter's footprint, taken back toward the sun.
bool SunBlocker( uint c, float3 positionWs, out float3 blocker, out float texelWorldSize )
{
	float4x4 worldToShadow = g_DirectionalLightWorldToShadowViewMatrices[c];
	float3 shadowPos = mul( worldToShadow, float4( positionWs, 1 ) ).xyz;
	Texture2D map = Bindless::GetTexture2D( g_DirectionalLightShadowMapTextureIndex[c] );
	texelWorldSize = g_DirectionalLightInverseShadowMapSize / length( worldToShadow[0].xyz );

	float sum = 0;
	float found = 0;
	[unroll]
	for ( int y = -2; y <= 2; y++ )
	{
		[unroll]
		for ( int x = -2; x <= 2; x++ )
		{
			float depth = map.SampleLevel( g_sPointClamp, shadowPos.xy + float2( x, y ) * 2 * g_DirectionalLightInverseShadowMapSize, 0 ).r;
			if ( depth > shadowPos.z )
			{
				sum += depth;
				found++;
			}
		}
	}

	blocker = positionWs;
	if ( found == 0 )
		return false;

	// Reversed depth grows toward the sun, along the matrix's third row.
	float3 zGrad = worldToShadow[2].xyz;
	blocker = positionWs + zGrad * ( sum / found - shadowPos.z ) / dot( zGrad, zGrad );
	return true;
}

#endif
