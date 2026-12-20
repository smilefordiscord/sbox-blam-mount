// Reach fur stencil pre-pass (rmfs): clips by alpha_test_map and marks stencil bit 0x10 without writing colour or depth so rmfu draws only inside the ragged hair silhouette.

#include "sbox/pass.slangh"

Mode( Forward );

#define DEPTH_STATE_ALREADY_SET 1
#define BLEND_MODE_ALREADY_SET 1
#include "sbox/shared.slangh"

#define CUSTOM_MATERIAL_INPUTS

struct VertexInput
{
	#include "sbox/common_vertex_input.slangh"
};

struct PixelInput
{
	#include "sbox/common_pixel_input.slangh"
};

#include "sbox/vertex.slangh"

[shader( "vertex" )] PixelInput MainVs( VertexInput v )
{
	PixelInput i = ProcessVertex( v );
	return FinalizeVertex( i );
}

#include "sbox/pixel.slangh"

BoolAttribute( NeedsLightProbe, false );

RenderState( CullMode, BACK );
RenderState( DepthEnable, true );
RenderState( DepthFunc, GREATER_EQUAL );
RenderState( DepthWriteEnable, false );
RenderState( ColorWriteEnable0, false );
RenderState( BlendEnable, false );
RenderState( StencilEnable, true );
RenderState( StencilRef, 16 );
RenderState( StencilReadMask, 0 );
RenderState( StencilWriteMask, 16 );
RenderState( StencilFunc, ALWAYS );
RenderState( StencilPassOp, REPLACE );
RenderState( StencilDepthFailOp, KEEP );
RenderState( StencilFailOp, KEEP );
RenderState( BackStencilFunc, ALWAYS );
RenderState( BackStencilPassOp, REPLACE );
RenderState( BackStencilDepthFailOp, KEEP );
RenderState( BackStencilFailOp, KEEP );

Texture2D g_tAlphaTestMap < SrgbRead( false ); >;
SamplerState g_sAlphaTest < Filter( Trilinear ); AddressU( WRAP ); AddressV( WRAP ); >;
float4 g_vAlphaTestMapXform < Default4( 1.0, 1.0, 0.0, 0.0 ); >;
float g_flAlphaTest < Default( 1.0 ); >;

[shader( "pixel" )] float4 MainPs( PixelInput i ) : SV_Target0
{
	if ( g_flAlphaTest > 0.5 )
	{
		float2 uv = i.vTextureCoords.xy * g_vAlphaTestMapXform.xy + g_vAlphaTestMapXform.zw;
		clip( g_tAlphaTestMap.Sample( g_sAlphaTest, uv ).a - 0.5 );
	}
	return float4( 0.0, 0.0, 0.0, 0.0 );
}
