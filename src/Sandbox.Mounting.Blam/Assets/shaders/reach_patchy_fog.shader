//
// Reach's patchy fog (Gen3/Gen3PatchyFog.cs): haloreach.dll's patchy_fog in one pass, a full-screen quad a world unit in front of the camera standing for 8 view-aligned noise sheets (docs/reach/exposure-patchy-fog.md).
// Its first pass: per sheet i the noise.r at its texture transform, through a slight lens warp of the screen, times its height fade saturate( 1 + ( z_i - full height ) * slope )^2 and the sheet's fade; its second: each of those squared, faded into the geometry behind ( saturate( ( z - d_i ) * depth fade ) ) and summed, transmittance T = 2^( -density * sum ), colour inner tint + T * ( tint - inner tint ), blended ( one minus source alpha, source alpha ) with alpha T and exposed like Reach's materials.
// World units throughout (Halo3PatchyFogScale converts s&box ones).
//

#include "sbox/pass.slangh"

Mode( Default );
Mode( Forward );

#define S_TRANSLUCENT 1
#define BLEND_MODE_ALREADY_SET 1
#include "sbox/shared.slangh"

#define CUSTOM_MATERIAL_INPUTS

struct VertexInput
{
	float3 vPosition : POSITION < Semantic( None ); >;
};

struct PixelInput
{
	float4 vPositionPs : SV_Position;
	float3 vPositionWs : TEXCOORD0;
};

[shader( "vertex" )] PixelInput MainVs( VertexInput v )
{
	PixelInput o = (PixelInput)0;
	o.vPositionPs = Position3WsToPs( v.vPosition );
	o.vPositionWs = v.vPosition;
	return o;
}

#include "sbox/pixel.slangh"
#include "sbox/classes/depth.slangh"

RenderState( CullMode, NONE );
// Not depth tested, as Halo 3's: each pixel fades its sheets by the scene depth behind them itself.
RenderState( DepthEnable, false );
RenderState( DepthWriteEnable, false );
RenderState( BlendEnable, true );
RenderState( SrcBlend, INV_SRC_ALPHA );
RenderState( DstBlend, SRC_ALPHA );
RenderState( SrcBlendAlpha, ZERO );
RenderState( DstBlendAlpha, ONE );
RenderState( BlendOp, ADD );

SamplerState g_sWrap < Filter( Bilinear ); AddressU( WRAP ); AddressV( WRAP ); >;

float g_flNoise < Attribute( "Halo3PatchyNoise" ); Default( -1.0 ); >;
// 1: the noise is sRGB, decoded here as an sRGB view would.
float g_flNoiseSrgb < Attribute( "Halo3PatchyNoiseSrgb" ); Default( 0.0 ); >;
float4 g_vTransform0 < Attribute( "Halo3PatchyTransform0" ); >;
float4 g_vTransform1 < Attribute( "Halo3PatchyTransform1" ); >;
float4 g_vTransform2 < Attribute( "Halo3PatchyTransform2" ); >;
float4 g_vTransform3 < Attribute( "Halo3PatchyTransform3" ); >;
float4 g_vTransform4 < Attribute( "Halo3PatchyTransform4" ); >;
float4 g_vTransform5 < Attribute( "Halo3PatchyTransform5" ); >;
float4 g_vTransform6 < Attribute( "Halo3PatchyTransform6" ); >;
float4 g_vTransform7 < Attribute( "Halo3PatchyTransform7" ); >;
float4 g_vDepths0 < Attribute( "Halo3PatchyDepths0" ); >;
float4 g_vDepths1 < Attribute( "Halo3PatchyDepths1" ); >;
float4 g_vFades0 < Attribute( "Halo3PatchyFades0" ); >;
float4 g_vFades1 < Attribute( "Halo3PatchyFades1" ); >;
float4 g_vBasis < Attribute( "Halo3PatchyBasis" ); Default4( 1.0, 0.0, 0.0, 1.0 ); >;
// Height fade slope, height fade at the eye, depth fade, sheet density.
float4 g_vFade < Attribute( "ReachPatchyFade" ); >;
float3 g_vTint < Attribute( "ReachPatchyTint" ); >;
float3 g_vInnerTint < Attribute( "ReachPatchyInnerTint" ); >;
// tan of the half field of view across and up.
float2 g_vLens < Attribute( "ReachPatchyLens" ); Default2( 1.0, 0.5625 ); >;
// x = world units per s&box unit.
float g_flScale < Attribute( "Halo3PatchyFogScale" ); Default( 1.0 ); >;

// Exposure as halo3_shader's: while the post-processing runs, x = colour * 2^E / 1.4938 with E from its state.
float g_flHdr < Attribute( "Halo3Hdr" ); Default( 0.0 ); >;
float g_flExposureState < Attribute( "Halo3ExposureStateIndex" ); Default( -1.0 ); >;
float g_flSceneExposureStops < Attribute( "Halo3SceneExposureStops" ); Default( 0.0 ); >;

#include "halo/halo3_tone.slangh"
#include "halo/halo3_exposure.slangh"

float Stops()
{
	return H3LiveExposure() ? H3LiveStops() : g_flSceneExposureStops;
}

[shader( "pixel" )] float4 MainPs( PixelInput i ) : SV_Target0
{
	if ( g_flNoise < 0 )
		discard;

	float2 pixel = i.vPositionPs.xy;
	float2 screen = ( pixel - g_vViewportOffset ) * g_vInvViewportSize;
	float2 ndc = float2( screen.x * 2 - 1, 1 - screen.y * 2 );
	float z = Depth::GetNormalized( pixel ) <= 0 ? 1e6 : dot( Depth::GetWorldPosition( pixel ) - g_vCameraPositionWs, g_vCameraDirWs ) * g_flScale;
	// The quad lies a world unit ahead, so its point is the view ray per unit of view depth.
	float rise = ( i.vPositionWs.z - g_vCameraPositionWs.z ) * g_flScale;

	float2 tangent = ndc * g_vLens;
	float r = dot( tangent, tangent );
	float2 warped = ndc * ( 1 - 0.185 * r - 0.023 * r * r );

	Texture2D noise = Bindless::GetTexture2D( (int)round( g_flNoise ) );
	float depths[8] = { g_vDepths0.x, g_vDepths0.y, g_vDepths0.z, g_vDepths0.w, g_vDepths1.x, g_vDepths1.y, g_vDepths1.z, g_vDepths1.w };
	float fades[8] = { g_vFades0.x, g_vFades0.y, g_vFades0.z, g_vFades0.w, g_vFades1.x, g_vFades1.y, g_vFades1.z, g_vFades1.w };
	float4 transforms[8] = { g_vTransform0, g_vTransform1, g_vTransform2, g_vTransform3, g_vTransform4, g_vTransform5, g_vTransform6, g_vTransform7 };

	float sum = 0;
	[unroll] for ( int k = 0; k < 8; k++ )
	{
		float4 t = transforms[k];
		float2 uv = t.xy + warped.x * t.z * g_vBasis.xy + warped.y * t.w * g_vBasis.zw;
		float n = noise.Sample( g_sWrap, uv ).r;
		if ( g_flNoiseSrgb > 0.5 )
			n = n <= 0.04045 ? n / 12.92 : pow( ( n + 0.055 ) / 1.055, 2.4 );
		float height = saturate( depths[k] * g_vFade.x * rise + g_vFade.y );
		float sheet = n * height * height * fades[k];
		sum += saturate( ( z - depths[k] ) * g_vFade.z ) * sheet * sheet;
	}

	float transmittance = exp2( -g_vFade.w * sum );
	float3 color = g_vInnerTint + transmittance * ( g_vTint - g_vInnerTint );
	float3 x = color * exp2( Stops() ) / H3WhitePoint;
	return float4( g_flHdr > 0.5 ? min( x, 128 ) : saturate( x ), transmittance );
}
