//
// Halo 3: ODST VISR (vision mode) post-process (Halo3/Halo3Visr.cs).
//
// Pass 0 (outline): direct port of ODST's hud_camera_nightvision. Computes a 4-neighbour depth Laplacian on world-only
// reverse-Z depth (1 / view Z, exact zero on planes), excludes Borealis viewmodels (frame depth > 0.99), looks up the
// 5-bucket classification mask (0 item, 63 ally, 127 enemy, 191 objective, 254 world), attenuates concave/interior
// edges (lx + ly > 0), applies 8th-power distance falloff with overbrightness adaptation (< +1.5 stops compresses
// range toward 5 WU), and adds the 4th-power trailing ping pulse over the post-composite frame.
//
// Pass 1 (screen noise): port of ODST's rmss vision_mode (_2_1_4_0_0), applying animated horizontal warp and masked
// electronic film grain before the HUD.
//

#include "sbox/pass.slangh"

Mode( Default );
Mode( Forward );

#include "sbox/post/shared.slangh"

struct VertexInput
{
	float3 vPositionOs : POSITION < Semantic( PosXyz ); >;
	float2 vTexCoord : TEXCOORD0 < Semantic( LowPrecisionUv ); >;
};

struct PixelInput
{
	float2 vTexCoord : TEXCOORD0;

	float4 vPositionPs : SV_Position;
	property float4 vPositionSs { get { return vPositionPs; } }
};

[shader( "vertex" )] PixelInput MainVs( VertexInput i )
{
	PixelInput o;
	o.vPositionPs = float4( i.vPositionOs.xy, 0.0f, 1.0f );
	o.vTexCoord = i.vTexCoord;
	return o;
}

#include "sbox/post/common.slangh"
#include "sbox/classes/depth.slangh"

RenderState( DepthEnable, false );
RenderState( DepthWriteEnable, false );
RenderState( BlendEnable, false );

Texture2D g_tSource < Attribute( "Halo3VisrSource" ); SrgbRead( false ); >;
Texture2D g_tFrameDepth < Attribute( "Halo3VisrDepth" ); SrgbRead( false ); >;
Texture2D g_tVisrMask < Attribute( "Halo3VisrMask" ); SrgbRead( false ); >;
Texture2D g_tClassMask < Attribute( "Halo3VisrClassMask" ); SrgbRead( false ); >;
Texture2D g_tExposureState < Attribute( "Halo3VisrExposureState" ); SrgbRead( false ); >;
Texture2D g_tWarpMap < Attribute( "Halo3VisrWarpMap" ); SrgbRead( false ); >;
Texture2D g_tDetailMap < Attribute( "Halo3VisrDetailMap" ); SrgbRead( false ); >;
Texture2D g_tDetailMask < Attribute( "Halo3VisrDetailMask" ); SrgbRead( false ); >;
// Per-frame parameters (16x1 RGBA32F): 0..9 category base/ping colours, 10 (maxDist, pingTime, pingWidth, delayDist),
// 11 (wuPerSbox, minExposure, hasExposureState, hasClassMask), 12 (hasVisrMask, hasNoise, warpSigned, warpAmount),
// 13 warpXform, 14 detailXform, 15 (detailFadeA, detailMultA, hasDetailMask, visionWeight).
Texture2D g_tParams < Attribute( "Halo3VisrParams" ); SrgbRead( false ); >;

SamplerState g_sVisrLinearClamp < Filter( Bilinear ); AddressU( CLAMP ); AddressV( CLAMP ); >;
SamplerState g_sVisrLinearWrap < Filter( Bilinear ); AddressU( WRAP ); AddressV( WRAP ); >;

int g_nPass < Attribute( "Halo3VisrPass" ); Default( 0 ); >;
float4 g_vNoiseConfig < Attribute( "Halo3VisrNoiseConfig" ); Default4( 0.0, 0.0, 0.0, 1.0 ); >;
float4 g_vNoiseFlags < Attribute( "Halo3VisrNoiseFlags" ); Default4( 0.0, 0.0, 0.0, 0.0 ); >;
float4 g_vNoiseWarpXform < Attribute( "Halo3VisrNoiseWarpXform" ); Default4( 1.0, 1.0, 0.0, 0.0 ); >;
float4 g_vNoiseDetailXform < Attribute( "Halo3VisrNoiseDetailXform" ); Default4( 1.0, 1.0, 0.0, 0.0 ); >;

// Inverse linear view depth (proportional to infinite-far reverse-Z) from world-only g_tDepthChain; 0 for sky.
float WorldInvViewZ( int2 pixel )
{
	int2 clamped = clamp( pixel, int2( 0, 0 ), int2( g_vViewportSize ) - 1 );
	float raw = g_tDepthChain.Load( int3( clamped, 0 ) ).r;
	if ( raw <= 1e-6 )
		return 0.0;
	float z = Depth::Linearize( Depth::Normalize( raw ), float2( clamped ) + 0.5 );
	return 1.0 / max( z, 1.0 );
}

float4 OutlinePass( float2 uv, float2 pixel )
{
	float4 frame = g_tSource.SampleLevel( g_sPointClamp, uv, 0 );
	float4 p15 = g_tParams.Load( int3( 15, 0, 0 ) );
	if ( p15.w <= 1e-4 )
		return frame;

	float4 p12 = g_tParams.Load( int3( 12, 0, 0 ) );
	float mask = p12.x > 0.5 ? g_tVisrMask.SampleLevel( g_sVisrLinearClamp, uv, 0 ).r : 1.0;
	if ( mask <= 0.0 )
		return frame;

	// Borealis draws viewmodels in reverse-Z [0.99, 1.0]; never outline or bleed world lines across them.
	if ( g_tFrameDepth.SampleLevel( g_sPointClamp, uv, 0 ).r > 0.99 )
		return frame;

	int2 px = (int2)pixel;
	float d0 = WorldInvViewZ( px );
	if ( d0 <= 0.0 )
		return frame;

	float lx = WorldInvViewZ( px + int2( 1, 0 ) ) + WorldInvViewZ( px + int2( -1, 0 ) ) - 2.0 * d0;
	float ly = WorldInvViewZ( px + int2( 0, 1 ) ) + WorldInvViewZ( px + int2( 0, -1 ) ) - 2.0 * d0;
	float edge = saturate( sqrt( lx * lx + ly * ly ) / d0 );
	if ( edge <= 0.003922 )
		return frame;

	float4 p11 = g_tParams.Load( int3( 11, 0, 0 ) );
	uint stencil = 254u;
	if ( p11.w > 0.5 )
	{
		float m = g_tClassMask.SampleLevel( g_sPointClamp, uv, 0 ).r;
		stencil = (uint)clamp( floor( m * 255.0 + 0.5 ), 0.0, 255.0 );
	}
	uint idx = min( ( ( stencil + 32u ) >> 6u ) << 1u, 8u );

	float4 colBase = g_tParams.Load( int3( (int)idx, 0, 0 ) );
	float4 colPing = g_tParams.Load( int3( (int)idx + 1, 0, 0 ) );
	float edgeAdj = ( lx + ly > 0.0 ) ? ( edge * colPing.w ) : edge;

	float3 worldPos = Depth::GetWorldPosition( pixel );
	float dist = length( worldPos - g_vCameraPositionWs ) * p11.x;

	float4 p10 = g_tParams.Load( int3( 10, 0, 0 ) );
	float maxDist = p10.x;
	if ( p11.z > 0.5 )
	{
		float exposureStops = g_tExposureState.Load( int3( 0, 0, 0 ) ).y;
		if ( exposureStops < 1.5 && maxDist > 5.0 )
		{
			float denom = max( abs( p11.y - 1.5 ), 0.001 );
			float ot = saturate( ( 1.5 - exposureStops ) / denom );
			maxDist = lerp( maxDist, 5.0, ot );
		}
	}

	float pingTime = p10.y;
	float pingWidth = max( p10.z, 0.001 );
	float cycleDist = max( maxDist + pingWidth + p10.w, 0.001 );
	float waveDist = frac( pingTime ) * cycleDist;
	float sweepCeiling = pingTime >= 1.0 ? maxDist : min( pingTime * cycleDist, maxDist );
	float invWidth = -1.0 / pingWidth;

	// Distance falloff: 1 inside, 1/256 at maxDist (pow(8, 1/8) = 1.29683955).
	float t = dist * ( 1.29683955 / max( maxDist, 0.001 ) );
	float t2 = t * t;
	float t4 = t2 * t2;
	float t8 = t4 * t4;
	float vis = mask * exp2( -t8 ) * ( dist <= sweepCeiling ? 1.0 : 0.0 );

	// Trailing 4th-power ping pulse behind the wavefront.
	float p = saturate( 1.0 + invWidth * ( waveDist - dist ) );
	p *= p;
	p *= p;
	float pingWeight = ( dist <= waveDist ? 1.0 : 0.0 ) * p;

	float3 rgb = ( colBase.rgb + colPing.rgb * pingWeight ) * edgeAdj * vis;
	float a = saturate( colBase.w * vis );
	return float4( frame.rgb * ( 1.0 - a ) + rgb, frame.a );
}

float4 NoisePass( float2 uv )
{
	float2 warpSample = g_tWarpMap.SampleLevel( g_sVisrLinearWrap, uv * g_vNoiseWarpXform.xy + g_vNoiseWarpXform.zw, 0 ).xy;
	if ( g_vNoiseConfig.x > 0.5 )
		warpSample = warpSample * 2.0 - 1.0;
	float2 warp = warpSample * g_vNoiseConfig.y;

	float4 base = g_tSource.SampleLevel( g_sVisrLinearClamp, saturate( uv + warp ), 0 );

	float2 warpedUv = uv + warp;
	float4 detail = g_tDetailMap.SampleLevel( g_sVisrLinearWrap, warpedUv * g_vNoiseDetailXform.xy + g_vNoiseDetailXform.zw, 0 );
	detail.rgb *= g_vNoiseConfig.w;

	float maskA = g_vNoiseFlags.x > 0.5 ? g_tDetailMask.SampleLevel( g_sVisrLinearClamp, warpedUv, 0 ).a : 1.0;
	float fade = saturate( maskA * g_vNoiseConfig.z );
	return float4( base.rgb * lerp( float3( 1.0, 1.0, 1.0 ), detail.rgb, fade ), base.a );
}

[shader( "pixel" )] float4 MainPs( PixelInput i ) : SV_Target0
{
	if ( g_nPass == 1 )
		return NoisePass( i.vTexCoord );
	return OutlinePass( i.vTexCoord, i.vPositionSs.xy );
}
