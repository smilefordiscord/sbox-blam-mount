//
// Halo 3: ODST VISR object classification mask pass (Halo3/Halo3Visr.cs).
//
// Drawn via CommandList.DrawRenderer into an RGBA8888 target cleared to 254/255 (World). Each classified object
// writes its bucket value (0/255 Item, 63/255 Ally, 127/255 Enemy, 191/255 Objective) only where its fragment matches
// the visible world surface in g_tDepthChain, so occluded pixels behind walls or closer objects are discarded.
//

#include "sbox/pass.slangh"

Mode( Forward );

#define DEPTH_STATE_ALREADY_SET 1
#define BLEND_MODE_ALREADY_SET 1
#define S_RENDER_BACKFACES 1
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
#include "sbox/classes/depth.slangh"

RenderState( DepthEnable, false );
RenderState( DepthWriteEnable, false );
RenderState( BlendEnable, false );

float g_flVisrBucket < Default( 0.996078 ); >;

[shader( "pixel" )] float4 MainPs( PixelInput i ) : SV_Target0
{
	int2 px = clamp( (int2)i.vPositionSs.xy, int2( 0, 0 ), int2( g_vViewportSize ) - 1 );
	float raw = g_tDepthChain.Load( int3( px, 0 ) ).r;
	if ( raw <= 1e-6 )
		discard;

	// Compare camera-relative linear distance against g_tDepthChain so depth-range differences cannot pass occluded geometry.
	float3 fragPosWs = i.vPositionWithOffsetWs + g_vHighPrecisionLightingOffsetWs.xyz;
	float fragDist = length( fragPosWs - g_vCameraPositionWs );
	float sceneDist = length( Depth::GetWorldPosition( i.vPositionSs.xy ) - g_vCameraPositionWs );
	if ( fragDist > sceneDist * 1.005 + 1.0 )
		discard;

	return float4( g_flVisrBucket, 0.0, 0.0, 1.0 );
}
