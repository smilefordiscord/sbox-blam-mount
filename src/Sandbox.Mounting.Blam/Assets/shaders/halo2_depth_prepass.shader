//
// Halo 2's z_prepass (transparent\cortana, two_add_detail_masked_prepass): the mesh's depth alone, drawn in the
// transparent layer before the template's colour passes, so they only draw on its nearest surface (Cortana's eyelids
// cover her eyes, her hair covers her head). The colour is blended away (ZERO / ONE) rather than masked off.
//

HEADER
{
	Description = "Halo 2 depth prepass";
}

FEATURES
{
	#include "sbox/common_features.slangh"

	// Borealis reads only features from a shader shipped as source: this tells it a material blends (with the static combo in PS), so it keeps the material out of its depth prepass.
	Feature( F_TRANSLUCENT, 0..1, "Rendering" );
}

MODES
{
	Forward();
}

COMMON
{
	#define S_TRANSLUCENT 1
	#define BLEND_MODE_ALREADY_SET 1
	#include "sbox/shared.slangh"

	#define CUSTOM_MATERIAL_INPUTS
}

struct VertexInput
{
	#include "sbox/common_vertex_input.slangh"
};

struct PixelInput
{
	#include "sbox/common_pixel_input.slangh"
};

VS
{
	#include "sbox/vertex.slangh"

	PixelInput MainVs( VertexInput v )
	{
		PixelInput i = ProcessVertex( v );
		return FinalizeVertex( i );
	}
}

PS
{
	#include "sbox/pixel.slangh"

	StaticCombo( S_TRANSLUCENT_MATERIAL, F_TRANSLUCENT, Sys( ALL ) );

	RenderState( DepthWriteEnable, true );
	RenderState( BlendEnable, true );
	RenderState( BlendOp, ADD );
	RenderState( SrcBlend, ZERO );
	RenderState( DstBlend, ONE );
	RenderState( SrcBlendAlpha, ZERO );
	RenderState( DstBlendAlpha, ONE );

	float4 MainPs( PixelInput i ) : SV_Target0
	{
		return 0;
	}
}
