//
// Halo 2's z_prepass (transparent\cortana, two_add_detail_masked_prepass): the mesh's depth alone, drawn in the
// transparent layer before the template's colour passes, so they only draw on its nearest surface (Cortana's eyelids
// cover her eyes, her hair covers her head). The colour is blended away (ZERO / ONE) rather than masked off.
//

#include "sbox/pass.slangh"

Mode( Forward );

// 1 only: S_TRANSLUCENT_MATERIAL selects no code, so a 0 would cook duplicate variants.
Feature( F_TRANSLUCENT, 1..1, "Rendering" );

#define S_TRANSLUCENT 1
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

RenderState( DepthWriteEnable, true );
RenderState( BlendEnable, true );
RenderState( BlendOp, ADD );
RenderState( SrcBlend, ZERO );
RenderState( DstBlend, ONE );
RenderState( SrcBlendAlpha, ZERO );
RenderState( DstBlendAlpha, ONE );

[shader( "pixel" )] float4 MainPs( PixelInput i ) : SV_Target0
{
	StaticCombo( S_TRANSLUCENT_MATERIAL, F_TRANSLUCENT, Sys( ALL ) );

	return 0;
}
