//
// Halo: Reach shield impacts (shit): extruded oscillating shell with Fresnel edge glow, dual-scrolling plasma noise, depth fade and localized impact spot (Gen3ParticleWorld.ShieldImpacts).
//

#include "sbox/pass.slangh"

Mode( Forward );
Mode( ToolsShadingComplexity, "tools_shading_complexity.shader" );

Feature( F_TRANSLUCENT, 1..1, "Rendering" );

#define S_TRANSLUCENT 1
#define BLEND_MODE_ALREADY_SET 1
#include "sbox/shared.slangh"

#define CUSTOM_MATERIAL_INPUTS

// x extrusion (wu), y unused, z oscillation amplitude (wu), w oscillation tiling scale.
float4 g_vShieldVertexParams < Attribute( "ReachShieldVertexParams" ); Default4( 0.01, 0.0, 0.0, 1.0 ); >;
// xy oscillation texture 0 scroll, zw oscillation texture 1 scroll.
float4 g_vShieldOscOffset < Attribute( "ReachShieldOscOffset" ); Default4( 0.0, 0.0, 0.0, 0.0 ); >;
// Bindless texture indices for vertex oscillation noise (-1 none).
float g_flShieldOscTex0 < Attribute( "ReachShieldOscTex0" ); Default( -1.0 ); >;
float g_flShieldOscTex1 < Attribute( "ReachShieldOscTex1" ); Default( -1.0 ); >;
// xyz hit world position (s&box units), w hit radius (wu).
float4 g_vImpactPosRadius < Attribute( "ReachShieldImpactPosRadius" ); Default4( 0.0, 0.0, 0.0, 0.0 ); >;
float g_flShieldWorldScale < Default( 103.2258 ); >;

SamplerState g_sShieldWrap < Filter( Bilinear ); AddressU( WRAP ); AddressV( WRAP ); >;

struct VertexInput
{
	#include "sbox/common_vertex_input.slangh"
};

struct PixelInput
{
	#include "sbox/common_pixel_input.slangh"

	// x facing (N.V), y view depth (wu), z normalized distance to hit spot, w unused.
	float4 vShieldData : TEXCOORD14;
};

#include "sbox/vertex.slangh"

[shader( "vertex" )] PixelInput MainVs( VertexInput v )
{
	PixelInput i = ProcessVertex( v );

	float3 origPosWs = i.vPositionWs.xyz;
	float3 normalWs = normalize( i.vNormalWs );
	float invScale = 1.0 / max( g_flShieldWorldScale, 1e-4 );
	float3 posWu = origPosWs * invScale;

	float extrude = g_vShieldVertexParams.x;
	if ( abs( g_vShieldVertexParams.z ) > 1e-6 )
	{
		float4 oscUv = posWu.xyyz * g_vShieldVertexParams.w + g_vShieldOscOffset;
		float o0 = g_flShieldOscTex0 >= 0 ? Bindless::GetTexture2D( (int)round( g_flShieldOscTex0 ) ).SampleLevel( g_sShieldWrap, oscUv.xy, 0 ).r : 0.5;
		float o1 = g_flShieldOscTex1 >= 0 ? Bindless::GetTexture2D( (int)round( g_flShieldOscTex1 ) ).SampleLevel( g_sShieldWrap, oscUv.zw, 0 ).r : 0.5;
		extrude += ( o0 + o1 - 1.0 ) * g_vShieldVertexParams.z;
	}

	if ( abs( extrude ) > 1e-6 )
	{
		i.vPositionWs.xyz += normalWs * ( extrude * g_flShieldWorldScale );
		i.vPositionPs = Position3WsToPs( i.vPositionWs.xyz );
	}

	float facing = max( dot( normalize( g_vCameraPositionWs.xyz - i.vPositionWs.xyz ), normalWs ), 0.0 );
	float viewDepth = dot( i.vPositionWs.xyz - g_vCameraPositionWs.xyz, g_vCameraDirWs.xyz ) * invScale;
	float hitDist = g_vImpactPosRadius.w > 1e-4 ? length( ( origPosWs - g_vImpactPosRadius.xyz ) * invScale ) / g_vImpactPosRadius.w : 10.0;
	i.vShieldData = float4( facing, viewDepth, hitDist, 0.0 );

	return FinalizeVertex( i );
}

#include "sbox/pixel.slangh"
#include "sbox/classes/depth.slangh"

RenderState( CullMode, DEFAULT );
RenderState( DepthEnable, true );
RenderState( DepthWriteEnable, false );
RenderState( BlendEnable, true );
RenderState( SrcBlend, ONE );
RenderState( DstBlend, ONE );
RenderState( BlendOp, ADD );
RenderState( SrcBlendAlpha, ZERO );
RenderState( DstBlendAlpha, ONE );

Texture2D g_tPlasmaNoise0 < SrgbRead( false ); >;
Texture2D g_tPlasmaNoise1 < SrgbRead( false ); >;
float g_flHasPlasmaNoise0 < Default( 0.0 ); >;
float g_flHasPlasmaNoise1 < Default( 0.0 ); >;

float4 g_vImpactColor < Attribute( "ReachShieldImpactColor" ); Default4( 0.0, 0.0, 0.0, 0.0 ); >;
float4 g_vPlasmaOffsets < Attribute( "ReachShieldPlasmaOffsets" ); Default4( 0.0, 0.0, 0.0, 0.0 ); >;
float4 g_vEdgeGlow < Attribute( "ReachShieldEdgeGlow" ); Default4( 0.0, 0.0, 0.0, 0.0 ); >;
float4 g_vPlasmaColor < Attribute( "ReachShieldPlasmaColor" ); Default4( 0.0, 0.0, 0.0, 0.0 ); >;
float4 g_vPlasmaEdgeDelta < Attribute( "ReachShieldPlasmaEdgeDelta" ); Default4( 0.0, 0.0, 0.0, 0.0 ); >;
float4 g_vEdgeScales < Attribute( "ReachShieldEdgeScales" ); Default4( 1.0, -1.0, 1.0, -1.0 ); >;
float4 g_vEdgeOffsets < Attribute( "ReachShieldEdgeOffsets" ); Default4( 0.0, 1.0, 0.0, 1.0 ); >;
float4 g_vPlasmaScales < Attribute( "ReachShieldPlasmaScales" ); Default4( 1.0, 1.0, 0.0, 1.0 ); >;
float4 g_vDepthFadeParams < Attribute( "ReachShieldDepthFadeParams" ); Default4( 0.0, 0.0, 0.0, 0.0 ); >;

float g_flHdr < Attribute( "Halo3Hdr" ); Default( 0.0 ); >;
float g_flExposureState < Attribute( "Halo3ExposureStateIndex" ); Default( -1.0 ); >;
float g_flSceneExposureStops < Attribute( "Halo3SceneExposureStops" ); Default( 0.0 ); >;
float g_flHaloOverlay < Attribute( "HaloOverlay" ); Default( 0.0 ); >;

#include "halo/halo3_tone.slangh"
#include "halo/halo3_exposure.slangh"

float Stops()
{
	return H3LiveExposure() ? H3LiveStops() : g_flSceneExposureStops;
}

[shader( "pixel" )] float4 MainPs( PixelInput i ) : SV_Target0
{
	StaticCombo( S_TRANSLUCENT_MATERIAL, F_TRANSLUCENT, Sys( ALL ) );

	float2 uv = i.vTextureCoords.xy;
	float n0 = g_flHasPlasmaNoise0 > 0.5 ? g_tPlasmaNoise0.Sample( g_sShieldWrap, uv * g_vPlasmaScales.x + g_vPlasmaOffsets.xy ).r : 0.5;
	float n1 = g_flHasPlasmaNoise1 > 0.5 ? g_tPlasmaNoise1.Sample( g_sShieldWrap, uv * g_vPlasmaScales.y - g_vPlasmaOffsets.zw ).r : 0.5;
	float band = max( 1.0 - abs( n0 - n1 ), 0.0 );

	float2 pixel = i.vPositionSs.xy;
	float invScale = 1.0 / max( g_flShieldWorldScale, 1e-4 );
	float sceneDepth = Depth::GetNormalized( pixel ) <= 1e-5 ? 1e6 : dot( Depth::GetWorldPosition( pixel ) - g_vCameraPositionWs.xyz, g_vCameraDirWs.xyz ) * invScale;
	float deltaZ = max( sceneDepth - i.vShieldData.y, 0.0 );
	float edgeDepthFade = g_vDepthFadeParams.x > 0.0 ? saturate( deltaZ * g_vDepthFadeParams.x ) : 1.0;
	float plasmaDepthFade = g_vDepthFadeParams.y > 0.0 ? saturate( deltaZ * g_vDepthFadeParams.y ) : 1.0;

	float4 e = i.vShieldData.x * g_vEdgeScales + g_vEdgeOffsets;
	float2 mask = saturate( min( e.xz, e.yw ) );
	float edgeAlpha = edgeDepthFade * pow( mask.x, 4.0 );
	float plasmaMask = plasmaDepthFade * mask.y;

	float sharpness = max( plasmaMask * g_vPlasmaScales.z + g_vPlasmaScales.w, 1e-4 );
	float plasma = band > 1e-5 ? pow( band, sharpness ) : 0.0;
	float hit = saturate( 1.0 - i.vShieldData.z );
	float3 pColor = g_vPlasmaColor.rgb + plasmaMask * g_vPlasmaEdgeDelta.rgb + g_vImpactColor.rgb * hit;
	float3 color = plasma * pColor + edgeAlpha * g_vEdgeGlow.rgb;

	float3 x = color * exp2( Stops() ) / H3WhitePoint;
	float3 finalColor = g_flHdr > 0.5 ? min( x, 128.0 ) : saturate( x );
	if ( g_flHaloOverlay > 0.5 )
		finalColor *= 0.5;
	return float4( finalColor, 0.0 );
}
