// halo2_depth_prepass: a standalone module, the whole shader for Borealis.Vulkan (docs/reference/borealis-standalone-modules.md).
//
// Halo 2's z_prepass (transparent\cortana, two_add_detail_masked_prepass): the mesh's depth alone, drawn in the
// transparent layer before the template's colour passes, so they only draw on its nearest surface (Cortana's eyelids
// cover her eyes, her hair covers her head). The colour is blended away (ZERO / ONE) rather than masked off.
//

// HEADER: Description = "Halo 2 depth prepass";

#include "sbox/pass.slangh"

Mode( Forward );
#include "common/features.hlsl"

#define S_TRANSLUCENT 1
#define BLEND_MODE_ALREADY_SET 1
#include "common/shared.hlsl"

#define CUSTOM_MATERIAL_INPUTS

struct VertexInput
{
	#include "common/vertexinput.hlsl"
};

struct PixelInput
{
	#include "common/pixelinput.hlsl"
};

#if ( PROGRAM == VFX_PROGRAM_VS )
#include "common/vertex.hlsl"

[shader( "vertex" )] PixelInput MainVs( VertexInput v )
{
	PixelInput i = ProcessVertex( v );
	return FinalizeVertex( i );
}

#endif // VS

#if ( PROGRAM == VFX_PROGRAM_PS )
#include "common/pixel.hlsl"

RenderState( DepthWriteEnable, true );
RenderState( BlendEnable, true );
RenderState( BlendOp, ADD );
RenderState( SrcBlend, ZERO );
RenderState( DstBlend, ONE );
RenderState( SrcBlendAlpha, ZERO );
RenderState( DstBlendAlpha, ONE );

[shader( "pixel" )] float4 MainPs( PixelInput i ) : SV_Target0
{
	return 0;
}

#endif // PS

