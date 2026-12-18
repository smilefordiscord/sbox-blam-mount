//
// Halo 3's per-pixel motion blur (HaloMotionBlur.cs) for Halo CE and Halo 2 scenes:
// HaloMotionBlurPass picks the pass:
// 3 motion velocity, frame -> full res: per-pixel blur vector, linear depth and overlay flag.
// 0 motion tiles, velocity -> 1/16: the longest blur in each 16x16 block.
// 1 motion neighbours, 1/16 -> 1/16: the longest of a tile's 3x3 neighbours.
// 2 motion blur, frame -> frame: depth-aware gather along the neighbourhood's longest blur, camera share fading toward the crosshair.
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
#include "sbox/classes/motion.slangh"

RenderState( DepthEnable, false );
RenderState( DepthWriteEnable, false );
RenderState( BlendEnable, false );

Texture2D g_tSource < Attribute( "HaloMotionBlurSource" ); SrgbRead( false ); >;
Texture2D g_tTiles < Attribute( "HaloMotionBlurTiles" ); SrgbRead( false ); >;
Texture2D g_tVelocity < Attribute( "HaloMotionVelocity" ); SrgbRead( false ); >;
Texture2D g_tFrameDepth < Attribute( "HaloMotionBlurDepth" ); SrgbRead( false ); >;
// Per-frame parameters (HaloMotionBlurPass.Update): texel 0 = ( expected / last frame time, 1 to blur, crosshair NDC x, y ), 1 = ( max blur x, y, blur scale x, y ), 2 = ( taps, centre falloff, 0, s&box's motion blur strength ).
Texture2D g_tParams < Attribute( "HaloMotionBlurParams" ); SrgbRead( false ); >;
SamplerState g_sPoint < Filter( Point ); AddressU( CLAMP ); AddressV( CLAMP ); >;

int g_nPass < Attribute( "HaloMotionBlurPass" ); Default( 2 ); >;

#include "halo/motion_blur.slangh"

[shader( "pixel" )] float4 MainPs( PixelInput i ) : SV_Target0
{
	float4 motion = g_tParams.Load( int3( 0, 0, 0 ) );
	float4 blur = g_tParams.Load( int3( 1, 0, 0 ) );
	float4 taps = g_tParams.Load( int3( 2, 0, 0 ) );

	if ( g_nPass == 3 )
		return HaloMotionVelocity( g_tFrameDepth, i.vPositionSs.xy, motion, blur, taps, g_sPoint );
	if ( g_nPass == 0 )
		return HaloMotionTile( g_tVelocity, i.vPositionSs.xy, motion );
	if ( g_nPass == 1 )
		return HaloMotionNeighbours( g_tSource, i.vPositionSs.xy );

	float2 uv = i.vTexCoord;
	float4 frame = g_tSource.SampleLevel( g_sPoint, uv, 0 );
	if ( !HaloMotionBlurOn( motion ) )
		return frame;
	return float4( HaloPerPixelMotionBlur( g_tSource, g_sPoint, g_tTiles, g_tVelocity, uv, i.vPositionSs.xy, max( frame.rgb, 0 ), taps, false ), frame.a );
}
