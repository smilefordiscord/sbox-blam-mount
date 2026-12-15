//
// Halo CE active camouflage: a cloaked unit bends the scene behind it.
//
// Halo copied the frame (at 320x240) before drawing camouflaged units, then drew each one as a
// lookup into that copy: a cube map of perturbation vectors ("active camouflage distortion" from the
// globals), looked up by the surface's normal as the camera sees it, moves the lookup off the
// pixel's own screen position by the refraction amount (in 320x240 pixels) times the camouflage,
// less with distance (the distance falloff). What it reads is tinted by the camouflage tint. While
// the camouflage fades in or out (below 1) Halo drew the unit normally underneath and blended this
// over it by the camouflage; fully cloaked, only the bent background shows.
//
// Here the background comes from s&box's frame buffer copy, which is taken after opaque things
// draw. A game draws the model a second time with this material (a second renderer, bone merged
// onto the first, with this as its material override) and sets the HaloCamo attribute to the
// camouflage (0-1) on both renderers. As in Halo, below 1 the model draws normally and this is
// blended over it by the camouflage, tested against the model's own depth so only its front
// surface takes it; the bent copy then holds the unit too, as Halo's did. At 1 the model isn't
// drawn (halo1_model.shader), so the copy holds the level behind it and this covers the unit
// completely, writing its depth so its nearer parts hide the farther ones. The bone merged second
// renderer's depth doesn't come out exactly equal to the model's, so this is drawn a hair nearer.
//

HEADER
{
	Description = "Halo CE active camouflage";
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
	ToolsShadingComplexity( "tools_shading_complexity.shader" );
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
		i = FinalizeVertex( i );

		// 0.4% of the distance nearer (reverse Z: depth is proportional to 1 / distance), so it
		// doesn't z-fight with the model it's drawn over.
		i.vPositionPs.z *= 1.004;
		return i;
	}
}

PS
{
	#include "sbox/pixel.slangh"
	#include "halo/frame_copy.slangh"

	StaticCombo( S_TRANSLUCENT_MATERIAL, F_TRANSLUCENT, Sys( ALL ) );

	RenderState( CullMode, DEFAULT );
	// Blended by the camouflage, on the model's own depth (reverse Z: nearer is greater).
	RenderState( BlendEnable, true );
	RenderState( SrcBlend, SRC_ALPHA );
	RenderState( DstBlend, INV_SRC_ALPHA );
	RenderState( BlendOp, ADD );
	RenderState( DepthWriteEnable, true );
	RenderState( DepthFunc, GREATER_EQUAL );

	SamplerState g_sClamp < Filter( Bilinear ); AddressU( CLAMP ); AddressV( CLAMP ); >;

	Texture2D g_tFrameBufferCopyTexture < Attribute( "FrameBufferCopyTexture" ); SrgbRead( false ); >;

	// The distortion cube map's bindless index; negative bends nothing.
	float g_flDistortionCube < Default( -1.0 ); >;

	// Refraction amount (320x240 pixels), distance falloff (s&box units) and tint, normal and hyper
	// stealth, from the globals.
	float2 g_vCamoRefraction < Default2( 11.0, 9.0 ); >;
	float2 g_vCamoDistanceFalloff < Default2( 2270.0, 929.0 ); >;
	float3 g_vCamoTint < Default3( 0.84, 0.84, 0.91 ); >;
	float3 g_vCamoHyperStealthTint < Default3( 1.0, 1.0, 1.0 ); >;

	// Per object: the camouflage (0-1), and Halo's "parameter" blending toward hyper stealth (0 in
	// normal play).
	float g_flHaloCamo < Attribute( "HaloCamo" ); Default( 1.0 ); >;
	float g_flHaloCamoHyperStealth < Attribute( "HaloCamoHyperStealth" ); Default( 0.0 ); >;

	// Debugging aid, set on the renderer: 1 draws flat magenta (where this draws at all), 2 reads the
	// frame copy without bending it, 3 shows the bend (red/green, 0 = mid gray) instead of the copy,
	// 4/5 read the copy a fixed 8 pixels to the right/left, 6 shows the copy coordinates (bands every
	// eighth of the screen), 7 draws green wherever the bent read comes back black.
	float g_flHaloCamoDebug < Attribute( "HaloCamoDebug" ); Default( 0.0 ); >;

	#include "halo/halo1_camouflage.slangh"

	float4 MainPs( PixelInput i ) : SV_Target0
	{
		float camo = saturate( g_flHaloCamo );
		clip( camo - 1.0 / 256 );

		float3 positionWs = i.vPositionWithOffsetWs.xyz + g_vHighPrecisionLightingOffsetWs.xyz;
		float3 normal = normalize( i.vNormalWs );

		float2 perturbation;
		float2 offset = CamouflageOffset( positionWs, normal, camo, perturbation );

		int debug = (int)round( g_flHaloCamoDebug );
		if ( debug == 1 )
			return float4( 1, 0, 1, camo );
		if ( debug == 3 )
			return float4( GammaToLinear( float3( perturbation * 0.5 + 0.5, 0 ) ), camo );
		if ( debug == 2 )
			offset = 0;
		if ( debug == 4 || debug == 5 )
			offset = float2( debug == 4 ? 8 : -8, 0 ) * g_vInvViewportSize;

		float2 screenUv = i.vPositionSs.xy * g_vInvViewportSize + offset;
		float2 copyUv = FrameCopyUv( screenUv );
		float3 behind = g_tFrameBufferCopyTexture.SampleLevel( g_sClamp, copyUv, 0 ).rgb;

		if ( debug != 7 )
			behind = UnbentWhereDarker( behind, i.vPositionSs.xy );

		if ( debug == 6 )
			return float4( frac( copyUv * 8 ), 0, camo );
		if ( debug == 7 && max( behind.r, max( behind.g, behind.b ) ) < 0.01 )
			return float4( 0, 1, 0, camo );

		// Halo tinted the copy in its gamma space frame buffer.
		return float4( behind * GammaToLinear( CamouflageTint() ), camo );
	}
}
