//
// Halo 3's render methods (shaders\shader and its siblings: terrain, foliage, halogram, custom, cortana, decal), as one forward pass.
//
// MCC draws an opaque material in two passes: an albedo pass into a G-buffer, then a lighting entry point (static_per_pixel for lightmapped BSP surfaces, static_per_vertex, static_sh / static_prt_* for objects) reading it back. Here both happen in one pass: albedo, normal and lighting inline.
//
// Reach's glass (rmgl), fur (rmfu) and mux (rmmx) definitions draw here too, through modes of their own (docs/reach/shader-groups.md).
//
// Each render method category is a mode number the mount sets from the tag's chosen option (Halo3/Halo3Materials.cs), so one shader covers the option combinations: g_flAlbedoMode, g_flBumpMode, g_flSpecularMaskMode, g_flMaterialModel, g_flEnvMode, g_flSelfIllumMode, g_flParallaxMode. Only what changes pipeline state is a variant: halo3_shader_transparent.shader (HALO3_TRANSPARENT, the blend's pipeline as F_BLEND_MODE, the blend itself as g_flBlendMode, see H3_SHARED_BLEND) and halo3_terrain.shader (HALO3_TERRAIN, up to four materials by blend map), both made by tools/write-shader-variants.ps1.
//
// Static lighting (g_flLightingMode): 1 the BSP's L1 SH lightmap (two DXT5 texture arrays, bindless, with the Lbsp's five decode scales), 2 L1 SH per vertex (Halo3Vertex.Sh0..Sh3), 3 an L2 SH probe per object (render attributes Halo3ProbeSh0..8; a neutral ambient until set), 0 a neutral ambient. Lighting is linear HDR radiance; the result goes through exposure and a tone curve to land near MCC's frame (see FinishColor).
// Reach's dual-vMF light takes modes 6 per vertex, 7 per object probe and 8 per pixel, carried in the same vertex streams and probe attributes (Blam/Halo3/ReachVmf.cs) and shaded by H3VmfShade.
//
// Atmosphere fog: one skya setting's Rayleigh/Mie scattering per pixel (H3Atmosphere), set per map by Halo3Materials; Reach's materials take its fogg height fog instead (halo/reach_fog.slangh).
//
// Objects' shadows: the scene's sun (Halo3SunLight) casts only objects into its shadow map; H3SunVisibility reads it for the level (inside a caster's volume) and for objects (themselves and each other), and H3SunShadowFactor darkens the lit colour there by how much of its light the sun was.
// The editor's view modes and wireframe (H3ToolsVis): the surface as s&box's material, with Halo's static lighting standing in for s&box's.
// Not here: animated parameters (overlays), dynamic lights, the dynamic environment cube maps (approximated from the SH), PRT, bloom.
//

#include "sbox/pass.slangh"

#ifndef HALO3_FUR
#define HALO3_FUR 0
#endif

Mode( Forward );
#if !HALO3_FUR
Mode( Depth, S_MODE_DEPTH );
#endif
Mode( ToolsShadingComplexity, "tools_shading_complexity.shader" );

// halo3_water.shader (HALO3_WATER): Halo 3's water (rmw), transparent, reading a copy of the frame for its refraction.
#ifndef HALO3_WATER
#define HALO3_WATER 0
#endif
#if HALO3_WATER
#define HALO3_TRANSPARENT 1
// Water draws both sides and keeps the one on the camera's side of the surface (MainPs).
#define S_RENDER_BACKFACES 1
#endif

#ifndef HALO3_TRANSPARENT
#define HALO3_TRANSPARENT 0
#endif
#ifndef HALO3_TERRAIN
#define HALO3_TERRAIN 0
#endif

// Each variant declares only the feature values Halo3Materials sets on its materials, as every declared combination is cooked.
#if !HALO3_TRANSPARENT && !HALO3_TERRAIN && !HALO3_FUR
// Decorators (and anything else seen from both sides): no back face culling.
Feature( F_TWO_SIDED, 0..1, "Rendering" );
#endif
#if !HALO3_TERRAIN && !HALO3_WATER && !HALO3_FUR
Feature( F_ALPHA_TEST, 0..1, "Rendering" );
#endif
#if HALO3_TRANSPARENT
Feature( F_TRANSLUCENT, 1..1, "Rendering" );
#endif
#if HALO3_WATER
Feature( F_BLEND_MODE, 4..4( 4="Premultiplied Alpha" ), "Blending" );
#elif HALO3_TRANSPARENT
// The blend's pipeline state: Halo3Materials.SetBlendMode puts every blend in 4 or 2, and decals whose composite isn't premultiplied use 1.
Feature( F_BLEND_MODE, 1..4( 1="Alpha Blend", 2="Multiply", 3="Double Multiply", 4="Premultiplied Alpha" ), "Blending" );
#endif

#if HALO3_TRANSPARENT
#define S_TRANSLUCENT 1
#define BLEND_MODE_ALREADY_SET 1
#elif HALO3_FUR
// Draws in the translucent pass after the opaque fur stencil pre-pass, writing opaque colour and depth where stencil bit 0x10 is set.
#define S_TRANSLUCENT 1
#define DEPTH_STATE_ALREADY_SET 1
#define BLEND_MODE_ALREADY_SET 1
#endif

// Alpha test is a pixel combo (F_ALPHA_TEST): only cut-outs clip or turn on alpha to coverage, so every other material keeps early depth.
#ifndef S_ALPHA_TEST
#define S_ALPHA_TEST 0
#endif
#ifndef S_TRANSLUCENT
#define S_TRANSLUCENT 0
#endif

#include "sbox/shared.slangh"
// Every per-material parameter below is a slot of the material's row in a float4 parameter texture page that up to 256 materials share (Halo3MaterialParams), which the material reaches by g_flHalo3Params, the page's bindless index (x) and its row (y): Borealis's GPU-driven passes load a material's whole constant buffer and texture table for every pixel, so the material holds only this.
// Halo3MaterialParams reads its layout and defaults from this file's H3Param and H3Texture defines: H3Param( slot, its value while the material has no parameter texture ) and a swizzle, H3Texture( slot, the colour of the 1x1 texture an empty slot holds ).
float2 g_flHalo3Params < Default2( -1.0, 0.0 ); >;

#include "halo/param_table.slangh"
#define H3Param( slot, fallback ) HaloParam( g_flHalo3Params, slot, fallback )

// A texture slot's texture: its bindless index is the slot's x (Unsigned z); an sRGB texture's x is its sRGB view's index where its format has one (Halo3MaterialParams.SetSrgbTexture), else Srgb y is 1 and GammaToLinearSaturated decodes it.
#define H3Texture( slot, empty ) HaloParamTexture( g_flHalo3Params, slot )
// Decals: the fraction of the way to the camera their vertices move along the view (0 off), for their depth only.
#define g_flDecalPull H3Param( 0, float4( 0.0, 0.0, 0.0, 0.0 ) ).x

#define S_UV2 1
#define CUSTOM_MATERIAL_INPUTS

// Decorators (StructureBspBuilder.AddDecorators, set on the set's material): the distances the set fades over, as MCC's DecoratorsVS: fade = saturate( (end - d) / (end - start) ) by the instance's distance (its position in TEXCOORD1) from the camera, horizontally; its alpha is multiplied by the fade and the instance isn't drawn once the fade is at or below g_flDecoratorCutoff (0.3 Halo 3, 0.5 Reach). 0: off.
#define g_vDecoratorFade H3Param( 1, float4( 0.0, 0.0, 0.3, 0.0 ) ).xy
#define g_flDecoratorCutoff H3Param( 1, float4( 0.0, 0.0, 0.3, 0.0 ) ).z

// Scroll: time-driven translation overlays (Halo3Materials), per second (xy) over the offset range they repeat in (zw; 0 = none).
float2 H3Scrolled( float4 xform, float4 scroll )
{
	float2 offset = xform.zw;
	if ( scroll.z != 0 ) offset.x += frac( g_flTime * scroll.x / scroll.z ) * scroll.z;
	if ( scroll.w != 0 ) offset.y += frac( g_flTime * scroll.y / scroll.w ) * scroll.w;
	return offset;
}

// Time-driven overlay waves (ShaderOverlay.TimeWave): a wave is (period, frequency, phase, kind = function type * 16 + shape, + 256 when the function clamps, which its users apply to the mapped value), evaluated at frac( time / period ) as Halo3Function does: periodic shapes 0 one, 1 zero, 2/3 cosine, 4/5 triangle, 6/7 slide, 8 noise, 9 jitter, 10 wander, 11 spark; transition shapes 0 linear, 1 square root, 2 fourth root, 3 square, 4 fourth power, 5 cosine, 6 one, 7 zero.
float H3PeriodicShape( int shape, float t )
{
	if ( shape == 0 ) return 1;
	if ( shape == 1 ) return 0;
	if ( shape <= 3 ) return ( cos( 2 * 3.14159265 * t ) + 1 ) * 0.5;
	if ( shape <= 5 ) return t < 0.5 ? 2 * t : 2 - 2 * t;
	if ( shape == 8 ) return frac( pow( 2, t ) * 10000 );
	if ( shape == 9 || shape == 10 )
	{
		float a = cos( t * 3.14159265 / 2 ) * sin( 3.14159265 * t );
		float b = cos( 8 * 3.14159265 * t ) * cos( 0.897598 * t );
		float c = sin( t * 3.14159265 / 2 ) * cos( 14 * 3.14159265 * t );
		// Halo's tables (halo2.dll's) hold these at half: 0-1 around 0.5.
		if ( shape == 9 ) return ( a + b + c ) * 0.25 + 0.5;
		float d = sin( 3.14159265 * t ) * cos( 2 * 3.14159265 * t );
		return ( d + b * 0.5 + c * 0.5 ) * 0.25 + 0.5;
	}
	return t;
}

float H3TransitionShape( int shape, float x )
{
	if ( shape == 1 ) return sqrt( x );
	if ( shape == 2 ) return sqrt( sqrt( x ) );
	if ( shape == 3 ) return x * x;
	if ( shape == 4 ) return x * x * x * x;
	if ( shape == 5 ) return cos( 2 * 3.14159265 * ( x + 1 ) );
	if ( shape == 6 ) return 1;
	if ( shape == 7 ) return 0;
	return x;
}

float H3Wave( float4 wave )
{
	int kind = (int)round( wave.w ) & 255;
	int type = kind >> 4, shape = kind & 15;
	float x = frac( g_flTime / max( wave.x, 0.001 ) );
	float v = x;
	if ( type == 3 ) v = H3PeriodicShape( shape, frac( x * wave.y + wave.z ) );
	else if ( type == 2 ) v = H3TransitionShape( shape, x );
	else if ( type == 1 ) v = 0;
	return v;
}

#include "halo/color.slangh"

#if HALO3_WATER
// Water (rmw, Halo3Materials.Water), as MCC's water shaders: the wave slope array (bindless index, -1 none) with its transform and scroll; slope ranges x/y, layer count, time warp period; detail slope scale x/y, strength (steepness), aux time warp period; colour (pure, or the texture in BaseMap) and murkiness; fresnel coefficient, reflection scale, bank alpha depth (water units, 0 none).
#define g_flWaveSlopeArray H3Param( 2, float4( -1.0, 0.0, 0.0, 0.0 ) ).x
#define g_vWaveSlopeXform H3Param( 3, float4( 1.0, 1.0, 0.0, 0.0 ) )
#define g_vWaveSlopeScroll H3Param( 4, float4( 0.0, 0.0, 0.0, 0.0 ) )
#define g_vWaterWave H3Param( 5, float4( 0.5, 0.5, 1.0, 1.0 ) )
#define g_vWaterDetail H3Param( 6, float4( 4.0, 4.0, 0.5, 1.0 ) )
// wave_displacement_array's transform (MCC's main wave layer reads the slope array at it) and wave_height, wave_height_aux, detail_slope_scale_z (how much faster the detail layer runs), 1 if waveshape is default (else MCC's main and aux slopes weigh nothing).
#define g_vWaveDisplacementXform H3Param( 7, float4( 1.0, 1.0, 0.0, 0.0 ) )
#define g_vWaterHeights H3Param( 8, float4( 0.5, 0.5, 1.0, 0.0 ) )
// The global shape: x 0 none (1), 1 painted in global_shape_texture (a bindless index, -1 none), 2 the water depth over y (globalshape_infuence_depth).
#define g_vGlobalShape H3Param( 9, float4( 0.0, 1.0, 0.0, 0.0 ) ).xy
#define g_flGlobalShapeTexture H3Param( 10, float4( -1.0, 0.0, 0.0, 0.0 ) ).x
#define g_flGlobalShapeSrgb H3Param( 11, float4( 0.0, 0.0, 0.0, 0.0 ) ).x
// wave_visual_damping_distance (world units): past it MCC's water divides its wave slopes by distance / damping, so far water lies flat.
#define g_flWaterDamping H3Param( 12, float4( 8.0, 0.0, 0.0, 0.0 ) ).x
// refraction_depth_dominant_ratio (how much the depth seen through is the vertical depth rather than the distance) and refraction_extinct_distance (world units: the bed fades out by then).
#define g_vWaterRefraction H3Param( 13, float4( 0.95, 1000.0, 0.0, 0.0 ) ).xy
// water_diffuse (rgb, added on top, lit and by the normal's facing up) and watercolor_coefficient (w).
#define g_vWaterDiffuse H3Param( 14, float4( 0.0, 0.0, 0.0, 1.0 ) )
#define g_vWaterColor H3Param( 15, float4( 0.03, 0.06, 0.07, 3.0 ) )
#define g_vWaterFresnel H3Param( 16, float4( 0.1, 1.0, 0.0, 1.0 ) )
// Water reflection (MCC's water PS): x sunspot_cut, y shadow_intensity_mark.
#define g_vWaterReflection H3Param( 17, float4( 1.0, 0.0, 0.0, 0.0 ) ).xy
#define g_flWaterColorTexture H3Param( 18, float4( 0.0, 0.0, 0.0, 0.0 ) ).x
// 1 for bankalpha paint: the banks are painted in watercolor_texture's alpha (in BaseMap).
#define g_flWaterBankPaint H3Param( 19, float4( 0.0, 0.0, 0.0, 0.0 ) ).x
#define g_flWorldScale H3Param( 20, float4( 103.2258, 0.0, 0.0, 0.0 ) ).x
// MCC's water displacement (its vertex shader, waveshape default): the displacement array (bindless, -1 none), displacement_range x y z, choppiness forward, backward, side.
#define g_flWaveDisplacementArray H3Param( 21, float4( -1.0, 0.0, 0.0, 0.0 ) ).x
#define g_vDisplacementRange H3Param( 22, float4( 0.0, 0.0, 0.0, 0.0 ) )
#define g_vChoppiness H3Param( 23, float4( 1.0, 1.0, 1.0, 0.0 ) )
// Foam (foam_texture in DetailMap, foam_texture_detail in DetailMap2): foam_height, foam_pow, and where it comes from: 1 the wave height (auto), 2 painted in the global shape texture's blue (paint), 3 both, 0 none.
#define g_vWaterFoam H3Param( 24, float4( 0.5, 1.0, 0.0, 0.0 ) )
// Refraction: refraction_texcoord_shift, minimal_wave_disturbance, 1 if dynamic (the waves bend the frame behind, read from a copy of the frame).
#define g_vWaterRefract H3Param( 25, float4( 0.0, 1.0, 0.0, 0.0 ) )
// Scroll on wave_displacement_array (Reach water rivers and oceans).
#define g_vWaveDisplacementScroll H3Param( 249, float4( 0.0, 0.0, 0.0, 0.0 ) )
// Reach water (rmw): x 1 on Reach, y slope_scaler, z reflection mode (0 none, 1 static, 2 dynamic), w foam_coefficient.
#define g_vWaterReach H3Param( 250, float4( 0.0, 1.0, 1.0, 1.0 ) )
// Reach water fresnel and reflection normal attenuation: x fresnel_dark_spot, y normal_variation_tweak.
#define g_vWaterReachFresnel H3Param( 251, float4( 1.0, 1.0, 0.0, 0.0 ) ).xyz
// The camera under water (Halo3SceneUpkeep.KeepUnderwater): x 1 when it's inside a water volume (the surfaces are seen from below), y 1 to fog them, z the murkiness; the fog colour (exposed, as the frame).
float4 g_vCameraUnderwater < Attribute( "Halo3CameraUnderwater" ); Default4( 0.0, 0.0, 0.0, 0.0 ); >;
float3 g_vUnderwaterFogColor < Attribute( "Halo3UnderwaterFog" ); Default3( 0.0, 0.0, 0.0 ); >;
// Active Reach water ripples (Gen3ParticleWorld.WaterRipples): count, RGBA32F ripple table (32x3), and 2D array pattern texture.
float g_flWaterRippleCount < Attribute( "Halo3WaterRippleCount" ); Default( 0.0 ); >;
float g_flWaterRippleTable < Attribute( "Halo3WaterRippleTable" ); Default( -1.0 ); >;
float g_flWaterRipplePattern < Attribute( "Halo3WaterRipplePattern" ); Default( -1.0 ); >;

// The global shape at a water vertex's parameters (x depth, yz global texture coordinate) as MCC's water vertex shader reads it, at a mip level: x scales the waves, y their choppiness.
float2 H3GlobalShape( float4 water, float lod )
{
	if ( g_vGlobalShape.x > 1.5 )
		return float2( saturate( water.x / max( g_vGlobalShape.y, 1e-3 ) ), 1 );
	if ( g_vGlobalShape.x > 0.5 && g_flGlobalShapeTexture >= 0 )
	{
		float2 shape = Bindless::GetTexture2D( (int)round( g_flGlobalShapeTexture ) ).SampleLevel( g_sTrilinearClamp, water.yz, lod ).rg;
		return g_flGlobalShapeSrgb > 0.5 ? GammaToLinearSaturated( float3( shape, 0 ) ).xy : shape;
	}
	return 1;
}

// One layer pair of the displacement array at a time warp (0..1 over its period), as MCC interpolates its frames.
float3 H3DisplacementLayer( Texture2DArray t, float2 uv, float warp, float layers, float lod )
{
	float f = frac( warp ) * layers;
	float l0 = floor( f );
	float l1 = l0 + 1 >= layers ? 0 : l0 + 1;
	return lerp( t.SampleLevel( g_sTrilinearWrap, float3( uv, l0 ), lod ).xyz, t.SampleLevel( g_sTrilinearWrap, float3( uv, l1 ), lod ).xyz, f - l0 );
}

// MCC's water vertex shader (waveshape default): the displacement array's main layer (its own transform, time_warp) and aux layer (the slope array's transform, time_warp_aux), each texel x displacement_range less half of it, times wave_height / wave_height_aux, over sqrt(transform x * y); sideways by the global shape's green times choppiness (forward when x < 0, else backward; side), all times the vertex's displacement scale (water.w), up by the shape's red; both textures at mip max(distance / damping, 1). Water units along tangent, -binormal and normal; foam gets MCC's foam heights (x 10): this vertex's rise and the highest a wave can rise.
float3 H3WaterDisplacement( float2 uv, float4 water, float far, out float2 foam )
{
	if ( g_vWaterReach.x > 0.5 )
	{
		float lod = max( far / max( g_flWaterDamping, 1e-3 ), 0 );
		float2 shape = H3GlobalShape( water, lod );
		Texture2DArray t = Bindless::GetTexture2DArray( (int)round( g_flWaveDisplacementArray ) );
		float width, height, layers;
		t.GetDimensions( width, height, layers );
		float2 mainUv = uv * g_vWaveDisplacementXform.xy + H3Scrolled( g_vWaveDisplacementXform, g_vWaveDisplacementScroll );
		float2 auxUv = uv * g_vWaveSlopeXform.xy + H3Scrolled( g_vWaveSlopeXform, g_vWaveSlopeScroll );
		// Reach's displacement bitmaps are UNORM centered at 0.5 (Xbox 360 signed-bias fetch); subtracting 0.5 keeps the water at its authored Z.
		float3 main = H3DisplacementLayer( t, mainUv, g_flTime / max( g_vWaterWave.w, 0.01 ), layers, lod ) - 0.5;
		float3 aux = H3DisplacementLayer( t, auxUv, g_flTime / max( g_vWaterDetail.w, 0.01 ), layers, lod ) - 0.5;
		float3 d = main * g_vWaterHeights.x + aux * g_vWaterHeights.y;
		d.x *= shape.y * ( d.x < 0 ? g_vChoppiness.x : g_vChoppiness.y );
		d.y *= shape.y * g_vChoppiness.z;
		d.z *= shape.x;
		foam = float2( 0, 10 );
		return d;
	}

	float lod = max( far / max( g_flWaterDamping, 1e-3 ), 1 );
	float2 shape = H3GlobalShape( water, lod );

	Texture2DArray t = Bindless::GetTexture2DArray( (int)round( g_flWaveDisplacementArray ) );
	float width, height, layers;
	t.GetDimensions( width, height, layers );
	float3 range = g_vDisplacementRange.xyz;
	float3 main = H3DisplacementLayer( t, uv * g_vWaveDisplacementXform.xy + g_vWaveDisplacementXform.zw, g_flTime / max( g_vWaterWave.w, 0.01 ), layers, lod ) * range - range * 0.5;
	float3 aux = H3DisplacementLayer( t, uv * g_vWaveSlopeXform.xy + H3Scrolled( g_vWaveSlopeXform, g_vWaveSlopeScroll ), g_flTime / max( g_vWaterDetail.w, 0.01 ), layers, lod ) * range - range * 0.5;
	float scale = sqrt( max( g_vWaveDisplacementXform.x * g_vWaveDisplacementXform.y, 1e-6 ) );
	float3 d = ( main * g_vWaterHeights.x + aux * g_vWaterHeights.y ) / scale;
	d.x *= shape.y * ( d.x < 0 ? g_vChoppiness.x : g_vChoppiness.y );
	d.y *= shape.y * g_vChoppiness.z;
	d *= water.w;
	d.z *= shape.x;
	foam = 10 * float2( d.z, water.w * range.z * 0.5 * ( g_vWaterHeights.x + g_vWaterHeights.y ) / scale );
	return d;
}
#endif

struct VertexInput
{
	// Per-vertex SH (Halo3Vertex.Sh0..Sh3): L1 coefficients c0..c3 in xyz (RGB), the dominant light intensity's r, g, b in Sh0.w, Sh1.w, Sh2.w.
	float4 vSh0 : TEXCOORD4 < Semantic( None ); >;
	float4 vSh1 : TEXCOORD5 < Semantic( None ); >;
	float4 vSh2 : TEXCOORD6 < Semantic( None ); >;
	float4 vSh3 : TEXCOORD7 < Semantic( None ); >;
	// Not in skinned draws: compute skinning adds three inputs of its own, and with these the draw passed s&box's input limit and wasn't drawn (Zanzibar's wheel, every vehicle); skinned models never carry decals.
	#if !( D_CS_VERTEX_ANIMATION )
	float4 vDecalTexCoords : TEXCOORD8 < Semantic( None ); >;
	float2 vDecalTexCoord2 : TEXCOORD9 < Semantic( None ); >;
	#endif
	#include "sbox/common_vertex_input.slangh"
};

struct PixelInput
{
	float4 vSh0 : TEXCOORD8;
	float4 vSh1 : TEXCOORD9;
	float4 vSh2 : TEXCOORD10;
	float4 vSh3 : TEXCOORD12;
	float4 vDecalTexCoords : TEXCOORD13;
	float2 vDecalTexCoord2 : TEXCOORD14;
	#if HALO3_WATER
	// MCC's foam heights (H3WaterDisplacement), interpolated as its vertex shader's.
	float2 vWaterFoam : TEXCOORD5;
	#endif
	#include "sbox/common_pixel_input.slangh"
};

#include "sbox/vertex.slangh"

// 1 on first-person viewmodel renderers: Borealis draws translucent parts of an Overlay renderer in both Game (g_flViewportMinZ=0) and Overlay (g_flViewportMinZ=0.99); cull the Game draw so they draw once over the world.
#if HALO3_TRANSPARENT
float g_flHaloOverlayOnly < Attribute( "HaloOverlayOnly" ); Default( 0.0 ); >;
#endif

[shader( "vertex" )] PixelInput MainVs( VertexInput v )
{
	// Only water's vertices differ in depth passes, so every other material's depth and forward positions come from one compile and match exactly (cut-outs test EQUAL in forward).
	#if HALO3_WATER
	StaticCombo( S_MODE_DEPTH, 0..1, Sys( ALL ) );
	#endif

	PixelInput i = ProcessVertex( v );
	i.vSh0 = v.vSh0;
	i.vSh1 = v.vSh1;
	i.vSh2 = v.vSh2;
	i.vSh3 = v.vSh3;
	#if ( D_CS_VERTEX_ANIMATION )
	i.vDecalTexCoords = 0;
	i.vDecalTexCoord2 = 0;
	#else
	i.vDecalTexCoords = v.vDecalTexCoords;
	i.vDecalTexCoord2 = v.vDecalTexCoord2;
	#endif

	// Water with its per-vertex parameters (Sh3.w its displacement scale) moves as MCC's water vertex shader moves it; without them its foam heights are MCC's (0, 10).
	#if HALO3_WATER
	i.vWaterFoam = float2( 0, 10 );
	if ( g_flWaveDisplacementArray >= 0 && v.vSh3.w > 0 )
	{
		float far = length( g_vCameraPositionWs - i.vPositionWs ) / g_flWorldScale;
		float3 d = H3WaterDisplacement( i.vTextureCoords.xy, v.vSh3, far, i.vWaterFoam );
		i.vPositionWs += ( normalize( i.vTangentUWs ) * d.x - normalize( i.vTangentVWs ) * d.y + normalize( i.vNormalWs ) * d.z ) * g_flWorldScale;
		i.vPositionPs = Position3WsToPs( i.vPositionWs );
	}
	#endif

	// Decals lie on the surface under them; like MCC's depth bias they're pulled toward the camera along the view ray, which changes their depth and not where they draw (a lift along the normal showed as a layer floating over the surface).
	if ( g_flDecalPull > 0 )
	{
		i.vPositionWs += ( g_vCameraPositionWs - i.vPositionWs ) * g_flDecalPull;
		i.vPositionPs = Position3WsToPs( i.vPositionWs );
	}

	PixelInput o = FinalizeVertex( i );

	#if HALO3_TRANSPARENT
	if ( g_flHaloOverlayOnly > 0.5 && g_flViewportMinZ <= 0.5 )
	{
		o.vPositionPs = float4( 2, 2, 2, 1 );
		return o;
	}
	#endif

	// Halo's decorator distance fade, carried to the pixel shader in Sh3.w (decorators have no L1 c3): every vertex of a faded-out instance goes to the same point, so its triangles are empty.
	if ( g_vDecoratorFade.y > g_vDecoratorFade.x )
	{
		float fade = saturate( ( g_vDecoratorFade.y - distance( v.vTexCoord2.xy, g_vCameraPositionWs.xy ) ) / ( g_vDecoratorFade.y - g_vDecoratorFade.x ) );
		o.vSh3.w = fade;
		if ( fade <= g_flDecoratorCutoff )
			o.vPositionPs = float4( 0, 0, 0, 1 );
	}

	// Water draws no depth in depth passes (shadows, prepasses), as its pixel shader discards there.
	#if HALO3_WATER && S_MODE_DEPTH
		o.vPositionPs = float4( 0, 0, 0, 1 );
	#endif

	return o;
}

// Opaque cut-outs shade in forward only where the depth prepass kept them (EQUAL, no write, no clip), so overlapping foliage keeps early depth instead of running the lit shader per layer; alpha to coverage is off as both passes output alpha 1.
#if !HALO3_TRANSPARENT && !HALO3_FUR
	#define BLEND_MODE_ALREADY_SET 1
	#if S_ALPHA_TEST && !S_MODE_DEPTH
		#define DEPTH_STATE_ALREADY_SET 1
		#define H3_FORWARD_EQUAL 1
		RenderState( DepthEnable, true );
		RenderState( DepthFunc, EQUAL );
		RenderState( DepthWriteEnable, false );
	#endif
#endif
#ifndef H3_FORWARD_EQUAL
	#define H3_FORWARD_EQUAL 0
#endif
#include "sbox/pixel.slangh"

#if HALO3_WATER
	RenderState( CullMode, NONE );
#elif HALO3_TRANSPARENT || HALO3_TERRAIN || HALO3_FUR
	RenderState( CullMode, DEFAULT );
#else
	RenderState( CullMode, S_TWO_SIDED ? NONE : DEFAULT );
#endif

#if HALO3_FUR
	RenderState( DepthEnable, true );
	RenderState( DepthFunc, GREATER_EQUAL );
	RenderState( DepthWriteEnable, true );
	RenderState( BlendEnable, false );
	RenderState( StencilEnable, true );
	RenderState( StencilRef, 16 );
	RenderState( StencilReadMask, 16 );
	RenderState( StencilWriteMask, 0 );
	RenderState( StencilFunc, EQUAL );
	RenderState( StencilPassOp, KEEP );
	RenderState( StencilDepthFailOp, KEEP );
	RenderState( StencilFailOp, KEEP );
	RenderState( BackStencilFunc, EQUAL );
	RenderState( BackStencilPassOp, KEEP );
	RenderState( BackStencilDepthFailOp, KEEP );
	RenderState( BackStencilFailOp, KEEP );
#endif

#if HALO3_TRANSPARENT
	RenderState( DepthWriteEnable, false );
	RenderState( BlendEnable, true );
	RenderState( BlendOp, ADD );
	RenderState( SrcBlendAlpha, ZERO );
	RenderState( DstBlendAlpha, ONE );
	#if S_BLEND_MODE == 0
		RenderState( SrcBlend, ONE );
		RenderState( DstBlend, ONE );
	#elif S_BLEND_MODE == 1
		RenderState( SrcBlend, SRC_ALPHA );
		RenderState( DstBlend, INV_SRC_ALPHA );
	#elif S_BLEND_MODE == 2
		RenderState( SrcBlend, DEST_COLOR );
		RenderState( DstBlend, ZERO );
	#elif S_BLEND_MODE == 3
		RenderState( SrcBlend, DEST_COLOR );
		RenderState( DstBlend, SRC_COLOR );
	#elif S_BLEND_MODE == 4
		RenderState( SrcBlend, ONE );
		RenderState( DstBlend, INV_SRC_ALPHA );
	#else
		RenderState( SrcBlend, INV_SRC_ALPHA );
		RenderState( DstBlend, SRC_ALPHA );
	#endif
	#define HALO3_BLEND S_BLEND_MODE
#else
	#define HALO3_BLEND -1
#endif

// Halo's blend mode (Halo3Materials.SetBlendMode): 0 additive, 1 alpha blend, 4 premultiplied alpha, 5 inverse alpha blend share pipeline 4, whose shader premultiplies its colour for them (H3SharedBlend), so neighbouring transparents of different blends share a pipeline.
#define g_flBlendMode H3Param( 240, float4( 4.0, 0.0, 0.0, 0.0 ) ).x
#define H3_SHARED_BLEND 0
#if HALO3_TRANSPARENT && !HALO3_WATER
	#if S_BLEND_MODE == 4
		#undef H3_SHARED_BLEND
		#define H3_SHARED_BLEND 1
	#endif
#endif

SamplerState g_sWrap < Filter( Anisotropic ); AddressU( WRAP ); AddressV( WRAP ); >;
SamplerState g_sLightmap < Filter( Bilinear ); AddressU( CLAMP ); AddressV( CLAMP ); >;

// The render method's textures (Halo3Materials.cs maps each Halo parameter to one), each with its scale/offset transform (the real named like it) and whether the shader decodes it from sRGB (only when its format has no sRGB view to read).
// Unset slots keep neutral defaults: base and detail maps MCC's 50% grey in linear (0.2176, which the detail multiplier takes to 1), flat bump maps, no self-illumination.
#if HALO3_TERRAIN
	#define g_tBlendMap H3Texture( 26, float4( 1.0, 0.0, 0.0, 0.0 ) )
	#define g_vBlendMapXform H3Param( 27, float4( 1.0, 1.0, 0.0, 0.0 ) )
	#define g_vBlendMapScroll H3Param( 28, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_flBlendMapSrgb H3Param( 26, float4( -1.0, 0.0, 0.0, 0.0 ) ).y
	#define g_tBaseMap0 H3Texture( 29, float4( 0.2176, 0.2176, 0.2176, 1.0 ) )
	#define g_vBaseMap0Xform H3Param( 30, float4( 1.0, 1.0, 0.0, 0.0 ) )
	#define g_vBaseMap0Scroll H3Param( 31, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_flBaseMap0Srgb H3Param( 29, float4( -1.0, 0.0, 0.0, 0.0 ) ).y
	#define g_tDetailMap0 H3Texture( 32, float4( 0.2176, 0.2176, 0.2176, 1.0 ) )
	#define g_vDetailMap0Xform H3Param( 33, float4( 1.0, 1.0, 0.0, 0.0 ) )
	#define g_vDetailMap0Scroll H3Param( 34, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_flDetailMap0Srgb H3Param( 32, float4( -1.0, 0.0, 0.0, 0.0 ) ).y
	#define g_tBumpMap0 H3Texture( 35, float4( 0.5, 0.5, 1.0, 1.0 ) )
	#define g_vBumpMap0Xform H3Param( 36, float4( 1.0, 1.0, 0.0, 0.0 ) )
	#define g_vBumpMap0Scroll H3Param( 37, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_flBumpMap0Srgb H3Param( 35, float4( -1.0, 0.0, 0.0, 0.0 ) ).y
	#define g_flBumpMap0Unsigned H3Param( 35, float4( -1.0, 0.0, 0.0, 0.0 ) ).z
	#define g_tDetailBump0 H3Texture( 38, float4( 0.5, 0.5, 1.0, 1.0 ) )
	#define g_vDetailBump0Xform H3Param( 39, float4( 1.0, 1.0, 0.0, 0.0 ) )
	#define g_vDetailBump0Scroll H3Param( 40, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_flDetailBump0Srgb H3Param( 38, float4( -1.0, 0.0, 0.0, 0.0 ) ).y
	#define g_flDetailBump0Unsigned H3Param( 38, float4( -1.0, 0.0, 0.0, 0.0 ) ).z
	#define g_tBaseMap1 H3Texture( 41, float4( 0.2176, 0.2176, 0.2176, 1.0 ) )
	#define g_vBaseMap1Xform H3Param( 42, float4( 1.0, 1.0, 0.0, 0.0 ) )
	#define g_vBaseMap1Scroll H3Param( 43, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_flBaseMap1Srgb H3Param( 41, float4( -1.0, 0.0, 0.0, 0.0 ) ).y
	#define g_tDetailMap1 H3Texture( 44, float4( 0.2176, 0.2176, 0.2176, 1.0 ) )
	#define g_vDetailMap1Xform H3Param( 45, float4( 1.0, 1.0, 0.0, 0.0 ) )
	#define g_vDetailMap1Scroll H3Param( 46, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_flDetailMap1Srgb H3Param( 44, float4( -1.0, 0.0, 0.0, 0.0 ) ).y
	#define g_tBumpMap1 H3Texture( 47, float4( 0.5, 0.5, 1.0, 1.0 ) )
	#define g_vBumpMap1Xform H3Param( 48, float4( 1.0, 1.0, 0.0, 0.0 ) )
	#define g_vBumpMap1Scroll H3Param( 49, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_flBumpMap1Srgb H3Param( 47, float4( -1.0, 0.0, 0.0, 0.0 ) ).y
	#define g_flBumpMap1Unsigned H3Param( 47, float4( -1.0, 0.0, 0.0, 0.0 ) ).z
	#define g_tDetailBump1 H3Texture( 50, float4( 0.5, 0.5, 1.0, 1.0 ) )
	#define g_vDetailBump1Xform H3Param( 51, float4( 1.0, 1.0, 0.0, 0.0 ) )
	#define g_vDetailBump1Scroll H3Param( 52, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_flDetailBump1Srgb H3Param( 50, float4( -1.0, 0.0, 0.0, 0.0 ) ).y
	#define g_flDetailBump1Unsigned H3Param( 50, float4( -1.0, 0.0, 0.0, 0.0 ) ).z
	#define g_tBaseMap2 H3Texture( 53, float4( 0.2176, 0.2176, 0.2176, 1.0 ) )
	#define g_vBaseMap2Xform H3Param( 54, float4( 1.0, 1.0, 0.0, 0.0 ) )
	#define g_vBaseMap2Scroll H3Param( 55, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_flBaseMap2Srgb H3Param( 53, float4( -1.0, 0.0, 0.0, 0.0 ) ).y
	#define g_tDetailMap2 H3Texture( 56, float4( 0.2176, 0.2176, 0.2176, 1.0 ) )
	#define g_vDetailMap2Xform H3Param( 57, float4( 1.0, 1.0, 0.0, 0.0 ) )
	#define g_vDetailMap2Scroll H3Param( 58, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_flDetailMap2Srgb H3Param( 56, float4( -1.0, 0.0, 0.0, 0.0 ) ).y
	#define g_tBumpMap2 H3Texture( 59, float4( 0.5, 0.5, 1.0, 1.0 ) )
	#define g_vBumpMap2Xform H3Param( 60, float4( 1.0, 1.0, 0.0, 0.0 ) )
	#define g_vBumpMap2Scroll H3Param( 61, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_flBumpMap2Srgb H3Param( 59, float4( -1.0, 0.0, 0.0, 0.0 ) ).y
	#define g_flBumpMap2Unsigned H3Param( 59, float4( -1.0, 0.0, 0.0, 0.0 ) ).z
	#define g_tDetailBump2 H3Texture( 62, float4( 0.5, 0.5, 1.0, 1.0 ) )
	#define g_vDetailBump2Xform H3Param( 63, float4( 1.0, 1.0, 0.0, 0.0 ) )
	#define g_vDetailBump2Scroll H3Param( 64, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_flDetailBump2Srgb H3Param( 62, float4( -1.0, 0.0, 0.0, 0.0 ) ).y
	#define g_flDetailBump2Unsigned H3Param( 62, float4( -1.0, 0.0, 0.0, 0.0 ) ).z
	#define g_tBaseMap3 H3Texture( 65, float4( 0.2176, 0.2176, 0.2176, 1.0 ) )
	#define g_vBaseMap3Xform H3Param( 66, float4( 1.0, 1.0, 0.0, 0.0 ) )
	#define g_vBaseMap3Scroll H3Param( 67, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_flBaseMap3Srgb H3Param( 65, float4( -1.0, 0.0, 0.0, 0.0 ) ).y
	#define g_tDetailMap3 H3Texture( 68, float4( 0.2176, 0.2176, 0.2176, 1.0 ) )
	#define g_vDetailMap3Xform H3Param( 69, float4( 1.0, 1.0, 0.0, 0.0 ) )
	#define g_vDetailMap3Scroll H3Param( 70, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_flDetailMap3Srgb H3Param( 68, float4( -1.0, 0.0, 0.0, 0.0 ) ).y
	#define g_tBumpMap3 H3Texture( 71, float4( 0.5, 0.5, 1.0, 1.0 ) )
	#define g_vBumpMap3Xform H3Param( 72, float4( 1.0, 1.0, 0.0, 0.0 ) )
	#define g_vBumpMap3Scroll H3Param( 73, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_flBumpMap3Srgb H3Param( 71, float4( -1.0, 0.0, 0.0, 0.0 ) ).y
	#define g_flBumpMap3Unsigned H3Param( 71, float4( -1.0, 0.0, 0.0, 0.0 ) ).z
	#define g_tDetailBump3 H3Texture( 74, float4( 0.5, 0.5, 1.0, 1.0 ) )
	#define g_vDetailBump3Xform H3Param( 75, float4( 1.0, 1.0, 0.0, 0.0 ) )
	#define g_vDetailBump3Scroll H3Param( 76, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_flDetailBump3Srgb H3Param( 74, float4( -1.0, 0.0, 0.0, 0.0 ) ).y
	#define g_flDetailBump3Unsigned H3Param( 74, float4( -1.0, 0.0, 0.0, 0.0 ) ).z
	#define g_tSelfIllumMap H3Texture( 77, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_vSelfIllumMapXform H3Param( 78, float4( 1.0, 1.0, 0.0, 0.0 ) )
	#define g_vSelfIllumMapScroll H3Param( 79, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_flSelfIllumMapSrgb H3Param( 77, float4( -1.0, 0.0, 0.0, 0.0 ) ).y
	#define g_tSelfIllumDetailMap H3Texture( 80, float4( 0.2176, 0.2176, 0.2176, 1.0 ) )
	#define g_vSelfIllumDetailMapXform H3Param( 81, float4( 1.0, 1.0, 0.0, 0.0 ) )
	#define g_vSelfIllumDetailMapScroll H3Param( 82, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_flSelfIllumDetailMapSrgb H3Param( 80, float4( -1.0, 0.0, 0.0, 0.0 ) ).y

	// Per material: 0 off, 1 diffuse only, 2 diffuse plus specular, 3 diffuse plus specular plus self-illumination (material 1 only in MCC's maps).
	#define g_vTerrainMaterials H3Param( 83, float4( 1.0, 0.0, 0.0, 0.0 ) )

	// Per material (x..w): diffuse coefficient, specular coefficient, specular power, analytical specular contribution, area specular contribution, albedo specular tint blend, fresnel curve steepness.
	#define g_vTerrainDiffuse H3Param( 84, float4( 1.0, 1.0, 1.0, 1.0 ) )
	#define g_vTerrainSpecular H3Param( 85, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_vTerrainPower H3Param( 86, float4( 10.0, 10.0, 10.0, 10.0 ) )
	#define g_vTerrainAnalytical H3Param( 87, float4( 0.5, 0.5, 0.5, 0.5 ) )
	#define g_vTerrainArea H3Param( 88, float4( 0.5, 0.5, 0.5, 0.5 ) )
	#define g_vTerrainTintBlend H3Param( 89, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_vTerrainFresnel H3Param( 90, float4( 5.0, 5.0, 5.0, 5.0 ) )
	#define g_vTerrainEnv H3Param( 91, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_vTerrainTint0 H3Param( 92, float4( 1.0, 1.0, 1.0, 0.0 ) ).xyz
	#define g_vTerrainTint1 H3Param( 93, float4( 1.0, 1.0, 1.0, 0.0 ) ).xyz
	#define g_vTerrainTint2 H3Param( 94, float4( 1.0, 1.0, 1.0, 0.0 ) ).xyz
	#define g_vTerrainTint3 H3Param( 95, float4( 1.0, 1.0, 1.0, 0.0 ) ).xyz
	#define g_vGlobalAlbedoTint H3Param( 96, float4( 1.0, 1.0, 1.0, 0.0 ) ).xyz
#else
	#define g_tBaseMap H3Texture( 97, float4( 0.2176, 0.2176, 0.2176, 1.0 ) )
	#define g_vBaseMapXform H3Param( 98, float4( 1.0, 1.0, 0.0, 0.0 ) )
	#define g_vBaseMapScroll H3Param( 99, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_flBaseMapSrgb H3Param( 97, float4( -1.0, 0.0, 0.0, 0.0 ) ).y
	#define g_tDetailMap H3Texture( 100, float4( 0.2176, 0.2176, 0.2176, 1.0 ) )
	#define g_vDetailMapXform H3Param( 101, float4( 1.0, 1.0, 0.0, 0.0 ) )
	#define g_vDetailMapScroll H3Param( 102, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_flDetailMapSrgb H3Param( 100, float4( -1.0, 0.0, 0.0, 0.0 ) ).y
	#define g_flDetailMapClamp H3Param( 100, float4( -1.0, 0.0, 0.0, 0.0 ) ).w
	#define g_tDetailMap2 H3Texture( 56, float4( 0.2176, 0.2176, 0.2176, 1.0 ) )
	#define g_vDetailMap2Xform H3Param( 57, float4( 1.0, 1.0, 0.0, 0.0 ) )
	#define g_vDetailMap2Scroll H3Param( 58, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_flDetailMap2Srgb H3Param( 56, float4( -1.0, 0.0, 0.0, 0.0 ) ).y
	#define g_tDetailMap3 H3Texture( 68, float4( 0.2176, 0.2176, 0.2176, 1.0 ) )
	#define g_vDetailMap3Xform H3Param( 69, float4( 1.0, 1.0, 0.0, 0.0 ) )
	#define g_vDetailMap3Scroll H3Param( 70, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_flDetailMap3Srgb H3Param( 68, float4( -1.0, 0.0, 0.0, 0.0 ) ).y
	#define g_tDetailMapOverlay H3Texture( 103, float4( 0.2176, 0.2176, 0.2176, 1.0 ) )
	#define g_vDetailMapOverlayXform H3Param( 104, float4( 1.0, 1.0, 0.0, 0.0 ) )
	#define g_vDetailMapOverlayScroll H3Param( 105, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_flDetailMapOverlaySrgb H3Param( 103, float4( -1.0, 0.0, 0.0, 0.0 ) ).y
	#define g_tChangeColorMap H3Texture( 106, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_vChangeColorMapXform H3Param( 107, float4( 1.0, 1.0, 0.0, 0.0 ) )
	#define g_vChangeColorMapScroll H3Param( 108, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_flChangeColorMapSrgb H3Param( 106, float4( -1.0, 0.0, 0.0, 0.0 ) ).y
	#define g_tBumpMap H3Texture( 109, float4( 0.5, 0.5, 1.0, 1.0 ) )
	#define g_vBumpMapXform H3Param( 110, float4( 1.0, 1.0, 0.0, 0.0 ) )
	#define g_vBumpMapScroll H3Param( 111, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_flBumpMapSrgb H3Param( 109, float4( -1.0, 0.0, 0.0, 0.0 ) ).y
	#define g_flBumpMapUnsigned H3Param( 109, float4( -1.0, 0.0, 0.0, 0.0 ) ).z
	#define g_tBumpDetailMap H3Texture( 112, float4( 0.5, 0.5, 1.0, 1.0 ) )
	#define g_vBumpDetailMapXform H3Param( 113, float4( 1.0, 1.0, 0.0, 0.0 ) )
	#define g_vBumpDetailMapScroll H3Param( 114, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_flBumpDetailMapSrgb H3Param( 112, float4( -1.0, 0.0, 0.0, 0.0 ) ).y
	#define g_flBumpDetailMapUnsigned H3Param( 112, float4( -1.0, 0.0, 0.0, 0.0 ) ).z
	// Reach's second and third bump detail maps (detail_blend, three_detail_blend), in terrain-only slots.
	#define g_tBumpDetailMap2 H3Texture( 50, float4( 0.5, 0.5, 1.0, 1.0 ) )
	#define g_vBumpDetailMap2Xform H3Param( 51, float4( 1.0, 1.0, 0.0, 0.0 ) )
	#define g_vBumpDetailMap2Scroll H3Param( 52, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_flBumpDetailMap2Srgb H3Param( 50, float4( -1.0, 0.0, 0.0, 0.0 ) ).y
	#define g_flBumpDetailMap2Unsigned H3Param( 50, float4( -1.0, 0.0, 0.0, 0.0 ) ).z
	#define g_tBumpDetailMap3 H3Texture( 62, float4( 0.5, 0.5, 1.0, 1.0 ) )
	#define g_vBumpDetailMap3Xform H3Param( 63, float4( 1.0, 1.0, 0.0, 0.0 ) )
	#define g_vBumpDetailMap3Scroll H3Param( 64, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_flBumpDetailMap3Srgb H3Param( 62, float4( -1.0, 0.0, 0.0, 0.0 ) ).y
	#define g_flBumpDetailMap3Unsigned H3Param( 62, float4( -1.0, 0.0, 0.0, 0.0 ) ).z
	#define g_tBumpDetailMaskMap H3Texture( 115, float4( 1.0, 1.0, 1.0, 1.0 ) )
	#define g_vBumpDetailMaskMapXform H3Param( 116, float4( 1.0, 1.0, 0.0, 0.0 ) )
	#define g_vBumpDetailMaskMapScroll H3Param( 117, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_flBumpDetailMaskMapSrgb H3Param( 115, float4( -1.0, 0.0, 0.0, 0.0 ) ).y
	#define g_tAlphaTestMap H3Texture( 118, float4( 1.0, 1.0, 1.0, 1.0 ) )
	#define g_vAlphaTestMapXform H3Param( 119, float4( 1.0, 1.0, 0.0, 0.0 ) )
	#define g_vAlphaTestMapScroll H3Param( 120, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_flAlphaTestMapSrgb H3Param( 118, float4( -1.0, 0.0, 0.0, 0.0 ) ).y
	#define g_tSpecularMaskTexture H3Texture( 121, float4( 1.0, 1.0, 1.0, 1.0 ) )
	#define g_vSpecularMaskTextureXform H3Param( 122, float4( 1.0, 1.0, 0.0, 0.0 ) )
	#define g_vSpecularMaskTextureScroll H3Param( 123, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_flSpecularMaskTextureSrgb H3Param( 121, float4( -1.0, 0.0, 0.0, 0.0 ) ).y
	#define g_tMaterialTexture H3Texture( 124, float4( 1.0, 1.0, 1.0, 1.0 ) )
	#define g_vMaterialTextureXform H3Param( 125, float4( 1.0, 1.0, 0.0, 0.0 ) )
	#define g_vMaterialTextureScroll H3Param( 126, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_flMaterialTextureSrgb H3Param( 124, float4( -1.0, 0.0, 0.0, 0.0 ) ).y
	#define g_tSelfIllumMap H3Texture( 77, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_vSelfIllumMapXform H3Param( 78, float4( 1.0, 1.0, 0.0, 0.0 ) )
	#define g_vSelfIllumMapScroll H3Param( 79, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_flSelfIllumMapSrgb H3Param( 77, float4( -1.0, 0.0, 0.0, 0.0 ) ).y
	#define g_tSelfIllumDetailMap H3Texture( 80, float4( 0.2176, 0.2176, 0.2176, 1.0 ) )
	#define g_vSelfIllumDetailMapXform H3Param( 81, float4( 1.0, 1.0, 0.0, 0.0 ) )
	#define g_vSelfIllumDetailMapScroll H3Param( 82, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_flSelfIllumDetailMapSrgb H3Param( 80, float4( -1.0, 0.0, 0.0, 0.0 ) ).y
	#define g_tAlphaMaskMap H3Texture( 127, float4( 1.0, 1.0, 1.0, 1.0 ) )
	#define g_vAlphaMaskMapXform H3Param( 128, float4( 1.0, 1.0, 0.0, 0.0 ) )
	#define g_vAlphaMaskMapScroll H3Param( 129, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_flAlphaMaskMapSrgb H3Param( 127, float4( -1.0, 0.0, 0.0, 0.0 ) ).y
	#define g_tHeightMap H3Texture( 130, float4( 0.5, 0.5, 0.5, 0.5 ) )
	#define g_vHeightMapXform H3Param( 131, float4( 1.0, 1.0, 0.0, 0.0 ) )
	#define g_vHeightMapScroll H3Param( 132, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_flHeightMapSrgb H3Param( 130, float4( -1.0, 0.0, 0.0, 0.0 ) ).y
	#define g_tOverlayMap H3Texture( 133, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_vOverlayMapXform H3Param( 134, float4( 1.0, 1.0, 0.0, 0.0 ) )
	#define g_vOverlayMapScroll H3Param( 135, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_flOverlayMapSrgb H3Param( 133, float4( -1.0, 0.0, 0.0, 0.0 ) ).y
	#define g_tOverlayDetailMap H3Texture( 136, float4( 0.2176, 0.2176, 0.2176, 1.0 ) )
	#define g_vOverlayDetailMapXform H3Param( 137, float4( 1.0, 1.0, 0.0, 0.0 ) )
	#define g_vOverlayDetailMapScroll H3Param( 138, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_flOverlayDetailMapSrgb H3Param( 136, float4( -1.0, 0.0, 0.0, 0.0 ) ).y
	// Reach glass's opacity_texture, fur's warp_map and mux's material_map.
	#define g_tOpacityTexture H3Texture( 260, float4( 1.0, 1.0, 1.0, 1.0 ) )
	#define g_vOpacityTextureXform H3Param( 261, float4( 1.0, 1.0, 0.0, 0.0 ) )
	#define g_vOpacityTextureScroll H3Param( 262, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_flOpacityTextureSrgb H3Param( 260, float4( -1.0, 0.0, 0.0, 0.0 ) ).y
	#define g_tWarpMap H3Texture( 263, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_vWarpMapXform H3Param( 264, float4( 1.0, 1.0, 0.0, 0.0 ) )
	#define g_vWarpMapScroll H3Param( 265, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_flWarpMapSrgb H3Param( 263, float4( -1.0, 0.0, 0.0, 0.0 ) ).y
	#define g_tMaterialMap H3Texture( 266, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_vMaterialMapXform H3Param( 267, float4( 1.0, 1.0, 0.0, 0.0 ) )
	#define g_vMaterialMapScroll H3Param( 268, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_flMaterialMapSrgb H3Param( 266, float4( -1.0, 0.0, 0.0, 0.0 ) ).y
	// Reach decal parallax (sphere) and interior mapping (floor, hole, box).
	#define g_flSphereRadius H3Param( 272, float4( 0.5, 0.0, 0.0, 0.0 ) ).x
	#define g_flSphereHeight H3Param( 272, float4( 0.5, 0.0, 0.0, 0.0 ) ).y
	#define g_flDecalInteriorMode H3Param( 272, float4( 0.5, 0.0, 0.0, 0.0 ) ).z
	#define g_flDecalAlphaMask H3Param( 272, float4( 0.5, 0.0, 0.0, 0.0 ) ).w
	#define g_flInteriorMaskThreshold H3Param( 273, float4( 0.5, 0.1, 0.28, 0.0 ) ).x
	#define g_flThinShellHeight H3Param( 273, float4( 0.5, 0.1, 0.28, 0.0 ) ).y
	#define g_flInteriorExtent H3Param( 273, float4( 0.5, 0.1, 0.28, 0.0 ) ).z
	#define g_flInteriorFogFactor H3Param( 273, float4( 0.5, 0.1, 0.28, 0.0 ) ).w
	#define g_vInteriorFogTop H3Param( 274, float4( 1.0, 1.0, 1.0, 0.0 ) ).xyz
	#define g_vInteriorFogBottom H3Param( 275, float4( 0.0, 0.0, 0.0, 0.0 ) ).xyz
	#define g_tInteriorMap H3Texture( 276, float4( 0.0, 0.0, 0.0, 1.0 ) )
	#define g_vInteriorMapXform H3Param( 277, float4( 1.0, 1.0, 0.0, 0.0 ) )
	#define g_vInteriorMapScroll H3Param( 278, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_flInteriorMapSrgb H3Param( 276, float4( -1.0, 0.0, 0.0, 0.0 ) ).y
	#define g_tWallMap H3Texture( 279, float4( 0.0, 0.0, 0.0, 1.0 ) )
	#define g_vWallMapXform H3Param( 280, float4( 1.0, 1.0, 0.0, 0.0 ) )
	#define g_vWallMapScroll H3Param( 281, float4( 0.0, 0.0, 0.0, 0.0 ) )
	#define g_flWallMapSrgb H3Param( 279, float4( -1.0, 0.0, 0.0, 0.0 ) ).y

	// Water's refraction reads the frame behind from a copy (as MCC's water reads scene_ldr_texture).
	#if HALO3_WATER
	Texture2D g_tFrameBufferCopyTexture < Attribute( "FrameBufferCopyTexture" ); SrgbRead( false ); >;
	#endif

#endif

// The env map slot Halo3Materials fills (only ever with a cube map), read as a cube through g_tEnvMapCube.
#define g_tEnvMap H3Texture( 139, float4( 0.0, 0.0, 0.0, 1.0 ) )
#define g_flEnvMapSrgb H3Param( 139, float4( -1.0, 0.0, 0.0, 0.0 ) ).y
#define g_tEnvMapCube Bindless::GetTextureCube( max( (int)round( H3Param( 139, float4( -1.0, 0.0, 0.0, 0.0 ) ).x ), 0 ) )
#define g_flHasEnvMap H3Param( 140, float4( 0.0, 0.0, 0.0, 0.0 ) ).x

// A placed object's cube map (Halo3ObjectLighting.SetCubemap: the BSP's baked cube at the scenario cube map point nearest the object, as MCC's dynamic_environment_map_0), read when the material has none of its own.
// Read by its bindless index (Halo3EnvMapIndex), from the object's record or its attributes (H3LoadObject).
float g_flObjectEnvMapIndexAttr < Attribute( "Halo3EnvMapIndex" ); Default( -1.0 ); >;
float g_flObjectEnvMapSrgbAttr < Attribute( "Halo3EnvMapSrgb" ); Default( 0.0 ); >;
float g_flHasObjectEnvMapAttr < Attribute( "Halo3HasEnvMap" ); Default( 0.0 ); >;
#define g_nObjectEnvMap max( (int)round( H3ObjectValue( 12, g_flObjectEnvMapIndexAttr ).x ), 0 )
#define g_flObjectEnvMapSrgb H3ObjectValue( 12, g_flObjectEnvMapSrgbAttr ).w
#define g_flHasObjectEnvMap H3ObjectHasEnvMap()
#define g_tObjectEnvMapCube Bindless::GetTextureCube( g_nObjectEnvMap )

// Category modes, from the render method's options (Halo3Materials.cs has the numbering).
#define g_flAlbedoMode H3Param( 141, float4( 0.0, 0.0, 0.0, 0.0 ) ).x
#define g_flBumpMode H3Param( 142, float4( 0.0, 0.0, 0.0, 0.0 ) ).x
// blend_alpha (Reach): scales the base map's alpha that blends the detail maps (albedo and bump detail_blend, three_detail_blend).
#define g_flBlendAlpha H3Param( 142, float4( 0.0, 1.0, 0.0, 0.0 ) ).y
#define g_flAlphaTest H3Param( 143, float4( 0.0, 0.0, 0.0, 0.0 ) ).x
#define g_flSpecularMaskMode H3Param( 144, float4( 0.0, 0.0, 0.0, 0.0 ) ).x
#define g_flMaterialModel H3Param( 145, float4( 0.0, 0.0, 0.0, 0.0 ) ).x
#define g_flEnvMode H3Param( 146, float4( 0.0, 0.0, 0.0, 0.0 ) ).x
#define g_flSelfIllumMode H3Param( 147, float4( 0.0, 0.0, 0.0, 0.0 ) ).x
#define g_flParallaxMode H3Param( 148, float4( 0.0, 0.0, 0.0, 0.0 ) ).x
#define g_flOverlayMode H3Param( 149, float4( 0.0, 0.0, 0.0, 0.0 ) ).x
#define g_flEdgeFade H3Param( 150, float4( 0.0, 0.0, 0.0, 0.0 ) ).x

// Albedo parameters.
#define g_vAlbedoColor H3Param( 151, float4( 1.0, 1.0, 1.0, 1.0 ) )
#define g_vAlbedoColor2 H3Param( 152, float4( 1.0, 1.0, 1.0, 1.0 ) )
#define g_vAlbedoColor3 H3Param( 153, float4( 1.0, 1.0, 1.0, 1.0 ) )
#define g_vNeutralGray H3Param( 154, float4( 0.5, 0.5, 0.5, 1.0 ) )
#define g_flBumpDetailCoefficient H3Param( 155, float4( 1.0, 0.0, 0.0, 0.0 ) ).x
#define g_flHeightScale H3Param( 156, float4( 0.0, 0.0, 0.0, 0.0 ) ).x

// Material model parameters (cook_torrance and the phong lobes share these where the names match).
#define g_flDiffuseCoefficient H3Param( 157, float4( 1.0, 0.0, 0.0, 0.0 ) ).x
#define g_flSpecularCoefficient H3Param( 158, float4( 0.0, 0.0, 0.0, 0.0 ) ).x
#define g_flRoughness H3Param( 159, float4( 0.4, 0.0, 0.0, 0.0 ) ).x
#define g_flAlbedoBlend H3Param( 160, float4( 0.0, 0.0, 0.0, 0.0 ) ).x
#define g_vFresnelColor H3Param( 161, float4( 0.04, 0.04, 0.04, 0.0 ) ).xyz
#define g_vSpecularTint H3Param( 162, float4( 1.0, 1.0, 1.0, 0.0 ) ).xyz
#define g_flAnalyticalSpecular H3Param( 163, float4( 0.5, 0.0, 0.0, 0.0 ) ).x
#define g_flAreaSpecular H3Param( 164, float4( 0.5, 0.0, 0.0, 0.0 ) ).x
#define g_flAntiShadowControl H3Param( 165, float4( 0.0, 0.0, 0.0, 0.0 ) ).x
#define g_flUseMaterialTexture H3Param( 166, float4( 0.0, 0.0, 0.0, 0.0 ) ).x
#define g_flNormalSpecularPower H3Param( 167, float4( 10.0, 0.0, 0.0, 0.0 ) ).x
#define g_vNormalSpecularTint H3Param( 168, float4( 1.0, 1.0, 1.0, 0.0 ) ).xyz
#define g_flGlancingSpecularPower H3Param( 169, float4( 10.0, 0.0, 0.0, 0.0 ) ).x
#define g_vGlancingSpecularTint H3Param( 170, float4( 1.0, 1.0, 1.0, 0.0 ) ).xyz
#define g_flFresnelCurveSteepness H3Param( 171, float4( 5.0, 0.0, 0.0, 0.0 ) ).x
#define g_flAlbedoSpecularTintBlend H3Param( 172, float4( 0.0, 0.0, 0.0, 0.0 ) ).x
#define g_flRimFresnelCoefficient H3Param( 173, float4( 0.0, 0.0, 0.0, 0.0 ) ).x
#define g_vRimFresnelColor H3Param( 174, float4( 1.0, 1.0, 1.0, 0.0 ) ).xyz
#define g_flRimFresnelPower H3Param( 175, float4( 2.0, 0.0, 0.0, 0.0 ) ).x

// Environment map: tint, contribution (environment_map_specular_contribution).
#define g_vEnvTint H3Param( 176, float4( 1.0, 1.0, 1.0, 0.0 ) ).xyz
#define g_flEnvContribution H3Param( 177, float4( 0.0, 0.0, 0.0, 0.0 ) ).x
// Dynamic environment maps pick their cube level by the roughness times this (env_roughness_scale).
#define g_flEnvRoughnessScale H3Param( 178, float4( 0.0, 0.0, 0.0, 0.0 ) ).x

// Glass (material_model glass): the fresnel curve weighting the environment and joining the opacity: fresnel_coefficient, fresnel_curve_steepness (shared above), fresnel_curve_bias.
#define g_flFresnelCoefficient H3Param( 179, float4( 0.1, 0.0, 0.0, 0.0 ) ).x
#define g_flFresnelCurveBias H3Param( 180, float4( 0.0, 0.0, 0.0, 0.0 ) ).x

// Self-illumination: colour, intensity, the 3 channel colours (channel_a..c), meter colours and value, plasma colours (alpha scales each band).
#define g_vSelfIllumColor H3Param( 181, float4( 1.0, 1.0, 1.0, 0.0 ) ).xyz
#define g_flSelfIllumIntensity H3Param( 182, float4( 1.0, 0.0, 0.0, 0.0 ) ).x
// Time-driven pulses (Halo3Materials.SetSelfIllumWaves; H3Wave's waves, period 0 = none): intensity = pulse.x + pulse.y * wave held within pulse.zw; colour = the gradient of (curve.z) stops at curve.x + curve.y * wave.
#define g_vSelfIllumPulse H3Param( 183, float4( 0.0, 0.0, 0.0, 0.0 ) )
#define g_vSelfIllumPulseWave H3Param( 184, float4( 0.0, 0.0, 0.0, 0.0 ) )
#define g_vSelfIllumColorCurve H3Param( 185, float4( 0.0, 0.0, 0.0, 0.0 ) )
#define g_vSelfIllumColorWave H3Param( 186, float4( 0.0, 0.0, 0.0, 0.0 ) )
#define g_vSelfIllumColorStop0 H3Param( 187, float4( 1.0, 1.0, 1.0, 1.0 ) )
#define g_vSelfIllumColorStop1 H3Param( 188, float4( 1.0, 1.0, 1.0, 1.0 ) )
#define g_vSelfIllumColorStop2 H3Param( 189, float4( 1.0, 1.0, 1.0, 1.0 ) )
#define g_vSelfIllumColorStop3 H3Param( 190, float4( 1.0, 1.0, 1.0, 1.0 ) )
#define g_vChannelA H3Param( 191, float4( 1.0, 0.0, 0.0, 1.0 ) )
#define g_vChannelB H3Param( 192, float4( 0.0, 1.0, 0.0, 1.0 ) )
#define g_vChannelC H3Param( 193, float4( 0.0, 0.0, 1.0, 1.0 ) )
#define g_vMeterColorOn H3Param( 194, float4( 1.0, 1.0, 1.0, 0.0 ) ).xyz
#define g_vMeterColorOff H3Param( 195, float4( 0.0, 0.0, 0.0, 0.0 ) ).xyz
#define g_flMeterValue H3Param( 196, float4( 0.5, 0.0, 0.0, 0.0 ) ).x
#define g_vPlasmaColorMedium H3Param( 197, float4( 0.0, 0.0, 0.0, 1.0 ) )
#define g_vPlasmaColorWide H3Param( 198, float4( 0.0, 0.0, 0.0, 1.0 ) )
#define g_vPlasmaColorSharp H3Param( 199, float4( 0.0, 0.0, 0.0, 1.0 ) )
#define g_vPlasmaThinness H3Param( 200, float4( 1.0, 1.0, 1.0, 0.0 ) ).xyz
#define g_flLayerDepth H3Param( 201, float4( 0.0, 0.0, 0.0, 0.0 ) ).x
#define g_flLayerContrast H3Param( 202, float4( 1.0, 0.0, 0.0, 0.0 ) ).x
#define g_flTexcoordAspectRatio H3Param( 203, float4( 1.0, 0.0, 0.0, 0.0 ) ).x
#define g_flDepthDarken H3Param( 204, float4( 1.0, 0.0, 0.0, 0.0 ) ).x
#define g_flLayersOf4 H3Param( 205, float4( 1.0, 0.0, 0.0, 0.0 ) ).x

// Halogram: overlay tint and intensity, edge fade tints and power.
#define g_vOverlayTint H3Param( 206, float4( 1.0, 1.0, 1.0, 0.0 ) ).xyz
#define g_flOverlayIntensity H3Param( 207, float4( 1.0, 0.0, 0.0, 0.0 ) ).x
#define g_vEdgeFadeCenterTint H3Param( 208, float4( 1.0, 1.0, 1.0, 0.0 ) ).xyz
#define g_vEdgeFadeEdgeTint H3Param( 209, float4( 0.0, 0.0, 0.0, 0.0 ) ).xyz
#define g_flEdgeFadePower H3Param( 210, float4( 1.0, 0.0, 0.0, 0.0 ) ).x

// Decals' tint (tint_color, intensity) and the level's static lighting.
#define g_vTint H3Param( 211, float4( 1.0, 1.0, 1.0, 1.0 ) )

// Static lighting (Halo3Lighting): 0 neutral, 1 per pixel, 2 per vertex, 3 probe, 4 vertex colour (Sh0.rgb, diffuse only: the sky's static_per_vertex_color), 5 flat (the neutral ambient plus the s&box sun, for a game whose baked light the mount doesn't read yet), 6 Reach vMF per vertex, 7 Reach vMF probe, 8 Reach vMF lightmap.
#define g_flLightingMode H3Param( 212, float4( 0.0, 0.0, 0.0, 0.0 ) ).x

// The BSP's lightmap arrays as bindless indices (Texture.Index; -1 for none) and their five decode scales (Lbsp +0x08, +0x20, +0x38, +0x50, +0x68).
#define g_flLightprobeArray H3Param( 213, float4( -1.0, 0.0, 0.0, 0.0 ) ).x
#define g_flIntensityArray H3Param( 214, float4( -1.0, 0.0, 0.0, 0.0 ) ).x
#define g_vLightmapScales H3Param( 215, float4( 1.0, 1.0, 1.0, 1.0 ) )
#define g_flLightmapScale4 H3Param( 216, float4( 1.0, 0.0, 0.0, 0.0 ) ).x

// Reach's material terms the vMF shading reads: cook_torrance's analytical roughness and the material texture's black roughness and specular multiplier, two_lobe_phong's analytical power.
#define g_flAnalyticalRoughness H3Param( 241, float4( 0.5, 0.0, 0.0, 0.0 ) ).x
#define g_flMaterialTextureBlackRoughness H3Param( 242, float4( 0.0, 0.0, 0.0, 0.0 ) ).x
#define g_flMaterialTextureBlackSpecular H3Param( 243, float4( 1.0, 0.0, 0.0, 0.0 ) ).x
#define g_flAnalyticalPower H3Param( 244, float4( 25.0, 0.0, 0.0, 0.0 ) ).x

// The analytic light of Reach's per-vertex and per-pixel vMF light: the sky's sun (direction toward it, w = 1 when there is one) and its intensity.
#define g_vVmfSun H3Param( 245, float4( 0.0, 0.0, 1.0, 0.0 ) )
#define g_vVmfSunColor H3Param( 246, float4( 0.0, 0.0, 0.0, 0.0 ) ).xyz

// rasterizer\diffuse_power_specular\diffuse_power (64x64x4) as a bindless index, Reach's area specular table; -1 without it.
#define g_flVmfDiffusePower H3Param( 247, float4( -1.0, 0.0, 0.0, 0.0 ) ).x

// 1 on Reach's materials (Gen3Look.Reach): fogged by ReachFog, finished with Reach's gamma 2 curve.
#define g_flReachLook H3Param( 248, float4( 0.0, 0.0, 0.0, 0.0 ) ).x

// Reach glass (rmgl): opacity_fresnel_coefficient, opacity_fresnel_curve_steepness, opacity_fresnel_curve_bias, and its alpha blend source (Gen3MaterialModes.AlphaBlendSource; 0 for every other definition).
#define g_flOpacityFresnelCoefficient H3Param( 252, float4( 1.0, 3.0, 0.0, 0.0 ) ).x
#define g_flOpacityFresnelSteepness H3Param( 252, float4( 1.0, 3.0, 0.0, 0.0 ) ).y
#define g_flOpacityFresnelBias H3Param( 252, float4( 1.0, 3.0, 0.0, 0.0 ) ).z
#define g_flAlphaBlendSource H3Param( 252, float4( 1.0, 3.0, 0.0, 0.0 ) ).w
// Reach glass's env_roughness_offset, and mux's blend_material_scale and blend_material_offset.
#define g_flEnvRoughnessOffset H3Param( 253, float4( 0.5, 1.0, 0.0, 0.0 ) ).x
#define g_flMuxBlendScale H3Param( 253, float4( 0.5, 1.0, 0.0, 0.0 ) ).y
#define g_flMuxBlendOffset H3Param( 253, float4( 0.5, 1.0, 0.0, 0.0 ) ).z
// Reach fur (rmfu): fur_deep_color and fur_intensity, fur_tint_color and fur_alpha_scale, fur_shear_x, fur_shear_y and fur_fix, warp_amount_x and warp_amount_y.
#define g_vFurDeepColor H3Param( 254, float4( 0.0, 0.0, 0.0, 1.0 ) ).xyz
#define g_flFurIntensity H3Param( 254, float4( 0.0, 0.0, 0.0, 1.0 ) ).w
#define g_vFurTintColor H3Param( 255, float4( 1.0, 1.0, 1.0, 0.0 ) ).xyz
#define g_flFurAlphaScale H3Param( 255, float4( 1.0, 1.0, 1.0, 0.0 ) ).w
#define g_flFurShearX H3Param( 256, float4( 0.0, 0.0, 0.0, 0.0 ) ).x
#define g_flFurShearY H3Param( 256, float4( 0.0, 0.0, 0.0, 0.0 ) ).y
#define g_flFurFix H3Param( 256, float4( 0.0, 0.0, 0.0, 0.0 ) ).z
#define g_flWarpAmountX H3Param( 257, float4( 0.0, 0.0, 0.0, 0.0 ) ).x
#define g_flWarpAmountY H3Param( 257, float4( 0.0, 0.0, 0.0, 0.0 ) ).y
// Reach mux (rmmx): its base, detail and bump texture arrays as bindless indices (-1: the slot's 2D texture instead) with their sRGB flags, and the bump array's unsigned flag.
#define g_flMuxBaseArray H3Param( 258, float4( -1.0, 0.0, -1.0, 0.0 ) ).x
#define g_flMuxBaseArraySrgb H3Param( 258, float4( -1.0, 0.0, -1.0, 0.0 ) ).y
#define g_flMuxDetailArray H3Param( 258, float4( -1.0, 0.0, -1.0, 0.0 ) ).z
#define g_flMuxDetailArraySrgb H3Param( 258, float4( -1.0, 0.0, -1.0, 0.0 ) ).w
#define g_flMuxBumpArray H3Param( 259, float4( -1.0, 0.0, 0.0, 0.0 ) ).x
#define g_flMuxBumpArrayUnsigned H3Param( 259, float4( -1.0, 0.0, 0.0, 0.0 ) ).y
// Reach wetness: mode (0 off, 1 dimming, 2 ripples), dim coeff, sheen contribution, sheen thickness, tints and tweaks.
#define g_flWetnessMode H3Param( 269, float4( 0.0, 1.0, 0.0, 0.0 ) ).x
#define g_flWetDimCoeff H3Param( 269, float4( 0.0, 1.0, 0.0, 0.0 ) ).y
#define g_flWetSheenContrib H3Param( 269, float4( 0.0, 1.0, 0.0, 0.0 ) ).z
#define g_flWetSheenThickness H3Param( 269, float4( 0.0, 1.0, 0.0, 0.0 ) ).w
#define g_vWetDimTint H3Param( 270, float4( 0.847, 0.847, 0.922, 0.0 ) ).xyz
#define g_flWetSpecMaskTweak H3Param( 270, float4( 0.847, 0.847, 0.922, 0.0 ) ).w
#define g_vWetSheenTint H3Param( 271, float4( 1.0, 1.0, 1.0, 0.0 ) ).xyz
#define g_flWetSurfaceTilt H3Param( 271, float4( 1.0, 1.0, 1.0, 0.0 ) ).w

// An object's L2 SH probe (Halo3Lightmap.SetProbe): RGB per coefficient, D3DX order; Halo3HasProbe 1 once set.
float4 g_vProbeSh0Attr < Attribute( "Halo3ProbeSh0" ); Default4( 0.0, 0.0, 0.0, 0.0 ); >;
float4 g_vProbeSh1Attr < Attribute( "Halo3ProbeSh1" ); Default4( 0.0, 0.0, 0.0, 0.0 ); >;
float4 g_vProbeSh2Attr < Attribute( "Halo3ProbeSh2" ); Default4( 0.0, 0.0, 0.0, 0.0 ); >;
float4 g_vProbeSh3Attr < Attribute( "Halo3ProbeSh3" ); Default4( 0.0, 0.0, 0.0, 0.0 ); >;
float4 g_vProbeSh4Attr < Attribute( "Halo3ProbeSh4" ); Default4( 0.0, 0.0, 0.0, 0.0 ); >;
float4 g_vProbeSh5Attr < Attribute( "Halo3ProbeSh5" ); Default4( 0.0, 0.0, 0.0, 0.0 ); >;
float4 g_vProbeSh6Attr < Attribute( "Halo3ProbeSh6" ); Default4( 0.0, 0.0, 0.0, 0.0 ); >;
float4 g_vProbeSh7Attr < Attribute( "Halo3ProbeSh7" ); Default4( 0.0, 0.0, 0.0, 0.0 ); >;
float4 g_vProbeSh8Attr < Attribute( "Halo3ProbeSh8" ); Default4( 0.0, 0.0, 0.0, 0.0 ); >;
float g_flHasProbeAttr < Attribute( "Halo3HasProbe" ); Default( 0.0 ); >;

// The object's dominant light (Halo3Lightmap.SetProbe): its probe's or lightmap sample's direction toward the light (xyz, w = 1 once set) and intensity. The analytic light of the material models' specular (MCC's k_ps_dominant_light_direction/intensity), and what the sun's shadow takes away.
float4 g_vProbeSunAttr < Attribute( "Halo3ProbeSun" ); Default4( 0.0, 0.0, 1.0, 0.0 ); >;
float4 g_vProbeSunColorAttr < Attribute( "Halo3ProbeSunColor" ); Default4( 0.0, 0.0, 0.0, 0.0 ); >;

// The probe the pixel shader lights with, from the object's record or its attributes (H3LoadObject).
#define g_vProbeSh0 H3ObjectValue( 0, g_vProbeSh0Attr )
#define g_vProbeSh1 H3ObjectValue( 1, g_vProbeSh1Attr )
#define g_vProbeSh2 H3ObjectValue( 2, g_vProbeSh2Attr )
#define g_vProbeSh3 H3ObjectValue( 3, g_vProbeSh3Attr )
#define g_vProbeSh4 H3ObjectValue( 4, g_vProbeSh4Attr )
#define g_vProbeSh5 H3ObjectValue( 5, g_vProbeSh5Attr )
#define g_vProbeSh6 H3ObjectValue( 6, g_vProbeSh6Attr )
#define g_vProbeSh7 H3ObjectValue( 7, g_vProbeSh7Attr )
#define g_vProbeSh8 H3ObjectValue( 8, g_vProbeSh8Attr )
#define g_flHasProbe H3ObjectValue( 11, g_flHasProbeAttr ).x
#define g_vProbeSun H3ObjectValue( 9, g_vProbeSunAttr )
#define g_vProbeSunColor H3ObjectValue( 10, g_vProbeSunColorAttr )

// Objects' shadows from the sun's shadow map (Halo3SunLight; only objects cast into it, the level's shadows are baked): 0 turns them off for a renderer.
float g_flHaloSunShadows < Attribute( "HaloSunShadows" ); Default( 1.0 ); >;

// The casters' bounding spheres (Halo3SceneUpkeep): a shadow on the level only counts near the object casting it, as MCC clips each object's shadow to its bounds.
StructuredBuffer<float4> g_HaloShadowCasters < Attribute( "HaloShadowCasters" ); >;
// Their bounds' half extents (xyz), same order: a flat object's sphere (Zanzibar's wheel, 12.7 units) holds things that aren't it.
StructuredBuffer<float4> g_Halo3ShadowCasterExtents < Attribute( "Halo3ShadowCasterExtents" ); >;
int g_nHaloShadowCasterCount < Attribute( "HaloShadowCasterCount" ); Default( -1 ); >;
float g_flShadowDebug < Attribute( "Halo3ShadowDebug" ); Default( 0.0 ); >;

// MCC's cook_torrance area specular tables (Halo3SceneUpkeep: the rasterizer cc0236 and dd0236 bitmaps, 32x32 RGBA16F), H3CookTorrance.
Texture2D g_tCookTorranceCc < Attribute( "Halo3CookTorranceCc" ); >;
Texture2D g_tCookTorranceDd < Attribute( "Halo3CookTorranceDd" ); >;
float g_flHasCookTorranceTables < Attribute( "Halo3HasCookTorranceTables" ); Default( 0.0 ); >;

// The ambient radiance standing in for missing lighting (unlit geometry, objects before their probe is set): sky-ish above, darker below.
#define g_vNeutralAbove H3Param( 217, float4( 0.22, 0.23, 0.25, 0.0 ) ).xyz
#define g_vNeutralBelow H3Param( 218, float4( 0.08, 0.08, 0.08, 0.0 ) ).xyz

// An object's change colours (primary..quaternary, linear); white until a game sets them.
float4 g_vChangeColor0Attr < Attribute( "Halo3ChangeColor0" ); Default4( 1.0, 1.0, 1.0, 1.0 ); >;
float4 g_vChangeColor1Attr < Attribute( "Halo3ChangeColor1" ); Default4( 1.0, 1.0, 1.0, 1.0 ); >;
float4 g_vChangeColor2Attr < Attribute( "Halo3ChangeColor2" ); Default4( 1.0, 1.0, 1.0, 1.0 ); >;
float4 g_vChangeColor3Attr < Attribute( "Halo3ChangeColor3" ); Default4( 1.0, 1.0, 1.0, 1.0 ); >;

// 1 once a game set the change colours (Halo3Lightmap.SetChangeColors): an unset attribute reads 0, not its default, so without this they're white.
float g_flHasChangeColorsAttr < Attribute( "Halo3HasChangeColors" ); Default( 0.0 ); >;

#define g_vChangeColor0 H3ObjectValue( 13, g_vChangeColor0Attr )
#define g_vChangeColor1 H3ObjectValue( 14, g_vChangeColor1Attr )
#define g_vChangeColor2 H3ObjectValue( 15, g_vChangeColor2Attr )
#define g_vChangeColor3 H3ObjectValue( 16, g_vChangeColor3Attr )
#define g_flHasChangeColors H3ObjectValue( 11, g_flHasChangeColorsAttr ).y

// Placed objects' records (Halo3ObjectRecords): a float4 texture with a row per object, reached by its bindless index. GPU-resident draws carry no render attributes, so an object names its row by its tint: red and green the row, blue H3RecordMarker (white for none).
float g_flObjectRecords < Attribute( "Halo3ObjectRecords" ); Default( -1.0 ); >;
static const int H3RecordMarker = 0x5A;

// 1 to take the scene's fog and exposure (Halo3SceneLook, below) over the material's.
float g_flSceneLookAttr < Attribute( "Halo3SceneLook" ); Default( 0.0 ); >;
#define g_flSceneLook H3ObjectValue( 11, g_flSceneLookAttr ).z

// The pixel's record row (H3LoadObject), -1 for none: only the row stays live, each value loads where it's read.
static int g_nObjectRow = -1;

// The row's tint: red and green the row, blue H3RecordMarker. Call before anything reads the probe, object env map, change colours or scene look.
void H3LoadObject( float4 tint )
{
	int3 c = (int3)round( saturate( tint.rgb ) * 255 );
	g_nObjectRow = g_flObjectRecords >= 0 && c.b == H3RecordMarker ? c.r * 256 + c.g : -1;
}

// The records texture; its index is the same for every pixel of a scene.
Texture2D H3ObjectRecords() { return Bindless::GetTexture2D( asDynamicUniform( UniformIndex( (int)round( g_flObjectRecords ) ) ) ); }

// One texel of the pixel's record (H3ObjectRecords has the layout), or the attribute it replaces when there's no row; the flags texel takes the attribute in x, y or z.
float4 H3ObjectValue( int texel, float4 attribute )
{
	[branch] if ( g_nObjectRow >= 0 )
		return H3ObjectRecords().Load( int3( texel, g_nObjectRow, 0 ) );
	return attribute;
}

float4 H3ObjectValue( int texel, float attribute )
{
	[branch] if ( g_nObjectRow >= 0 )
		return H3ObjectRecords().Load( int3( texel, g_nObjectRow, 0 ) );
	return attribute;
}

float H3ObjectHasEnvMap()
{
	[branch] if ( g_nObjectRow >= 0 )
	{
		float4 env = H3ObjectRecords().Load( int3( 12, g_nObjectRow, 0 ) );
		return env.x >= 0 ? env.y : 0;
	}
	return g_flObjectEnvMapIndexAttr >= 0 ? g_flHasObjectEnvMapAttr : 0;
}

float3 H3ChangeColor( int k )
{
	if ( g_flHasChangeColors < 0.5 )
		return 1;
	return k == 0 ? g_vChangeColor0.rgb : k == 1 ? g_vChangeColor1.rgb : k == 2 ? g_vChangeColor2.rgb : g_vChangeColor3.rgb;
}

// Exposure (stops) and tone curve (H3FinishColor). The material's value (from the map's camera fx) unless a scene sets Halo3ExposureOverride (x = stops, y = 1 to use it).
#define g_flExposureStops H3Param( 219, float4( 1.0, 0.0, 0.0, 0.0 ) ).x
float2 g_vExposureOverride < Attribute( "Halo3ExposureOverride" ); Default2( 0.0, 0.0 ); >;

// Tone curve on x = sqrt( exposed colour ) (final_composite's tone_curve_constants, as MCC sets them): min( x, a ) * ( b + c x + d x^2 ).
float4 g_vToneCurve < Attribute( "Halo3ToneCurve" ); Default4( 1.0, 1.5, 0.0, -0.5 ); >;
// 1 while Halo 3's post-processing runs on the view (Halo3PostFx): H3FinishColor writes x and leaves the tone curve to the composite, and the exposure (stops, texel 0's x) is its auto exposure's.
float g_flHdr < Attribute( "Halo3Hdr" ); Default( 0.0 ); >;
// The exposure state as a bindless index (Texture.Index, -1 none). The 3D skybox's draws only see their renderers' attributes, which Halo3SceneUpkeep sets to the scene's.
float g_flExposureState < Attribute( "Halo3ExposureStateIndex" ); Default( -1.0 ); >;
#include "halo/halo3_tone.slangh"
#include "halo/halo3_exposure.slangh"
// Self-illumination exposure from the camera fx (self illum preferred exposure, exposure change): MCC exposes self-illumination by 2^(preferred + change * (stops - preferred)) instead of 2^stops (g_alt_exposure; Valhalla's capture: 0.28 of the scene's exposure). (0, 1) = the scene's exposure.
float2 g_vSelfIllumExposure < Attribute( "Halo3SelfIllumExposure" ); Default2( 0.0, 1.0 ); >;

// Atmosphere fog (skya setting, H3Atmosphere), in Halo world units: sun direction and distance bias, sun colour x intensity and max fog thickness, Mie beta and phase g, Rayleigh beta and sea level, Rayleigh theta prefix and height scale, Mie theta prefix and height scale. g_vFogScale: x = 1 / s&box units per world unit, y = 1 to fog.
#define g_vFogSun H3Param( 220, float4( 0.0, 0.0, 1.0, 0.0 ) )
#define g_vFogSunColor H3Param( 221, float4( 1.0, 1.0, 1.0, 65536.0 ) )
#define g_vFogMie H3Param( 222, float4( 0.0, 0.0, 0.0, 0.0 ) )
#define g_vFogRayleigh H3Param( 223, float4( 0.0, 0.0, 0.0, 0.0 ) )
#define g_vFogRayleighTheta H3Param( 224, float4( 0.0, 0.0, 0.0, 1.0 ) )
#define g_vFogMieTheta H3Param( 225, float4( 0.0, 0.0, 0.0, 1.0 ) )
#define g_vFogScale H3Param( 226, float4( 1.0, 0.0, 0.0, 0.0 ) ).xy

// 1 on render methods that don't fog (render method flag 1).
#define g_flNoFog H3Param( 227, float4( 0.0, 0.0, 0.0, 0.0 ) ).x

// 1 on render methods fogged with the sky's atmosphere setting (render method flag 2, the sky's shaders): the material's own fog, never the scene's.
#define g_flSkyFog H3Param( 228, float4( 0.0, 0.0, 0.0, 0.0 ) ).x

// The scene's fog and exposure, set on its live renderers (Halo3Materials.SetSceneLook) when Halo3SceneLook is 1: shared models' materials were made from whichever map first had the tag, so their own fog and exposure can be another map's.
// g_flSceneLook (H3LoadObject: the object's record or its Halo3SceneLook attribute) picks these over the material's.
float g_flSceneExposureStops < Attribute( "Halo3SceneExposureStops" ); Default( 0.0 ); >;
float4 g_vSceneFogSun < Attribute( "Halo3FogSun" ); Default4( 0.0, 0.0, 1.0, 0.0 ); >;
float4 g_vSceneFogSunColor < Attribute( "Halo3FogSunColor" ); Default4( 1.0, 1.0, 1.0, 65536.0 ); >;
float4 g_vSceneFogMie < Attribute( "Halo3FogMie" ); Default4( 0.0, 0.0, 0.0, 0.0 ); >;
float4 g_vSceneFogRayleigh < Attribute( "Halo3FogRayleigh" ); Default4( 0.0, 0.0, 0.0, 0.0 ); >;
float4 g_vSceneFogRayleighTheta < Attribute( "Halo3FogRayleighTheta" ); Default4( 0.0, 0.0, 0.0, 1.0 ); >;
float4 g_vSceneFogMieTheta < Attribute( "Halo3FogMieTheta" ); Default4( 0.0, 0.0, 0.0, 1.0 ); >;
float2 g_vSceneFogScale < Attribute( "Halo3FogScale" ); Default2( 1.0, 0.0 ); >;

static const float DetailMultiplier = 4.59479;
static const float HaloPi = 3.14159265;
#define LumaWeights float3( 0.212656, 0.715158, 0.072186 )

// Pre-lighting multiply decals on this surface (Halo3DecalBuilder draws the surface again with up to three, where they overlap): each base map multiplies the albedo before lighting in turn, as MCC's albedo buffer pass (the raw texel, its trilinear clamped sampler), so the surface's specular stays. g_flDecalAlbedoN: 0 none, 1 multiply, 2 double multiply.
SamplerState g_sDecalClamp < Filter( TRILINEAR ); AddressU( CLAMP ); AddressV( CLAMP ); >;
// 1: the decal layers' uv is the second uv set (multiply decals on render models: their own uv there, the surface's in the first, as objects light by probe and have no lightmap uv).
#define g_flDecalAlbedoUv1 H3Param( 229, float4( 0.0, 0.0, 0.0, 0.0 ) ).x
// 1: a render model's decal, whose pixels outside its 0..1 uv are killed, as MCC's decal pixel shaders do with pixel_kill_enabled (Sandtrap's Behemoth stains reach past it, and a clamped sample smeared their dark edge over the hull).
#define g_flDecalKill H3Param( 230, float4( 0.0, 0.0, 0.0, 0.0 ) ).x
#define g_flDecalAlbedo0 H3Param( 231, float4( 0.0, 0.0, 0.0, 0.0 ) ).x
#define g_flDecalAlbedo1 H3Param( 232, float4( 0.0, 0.0, 0.0, 0.0 ) ).x
#define g_flDecalAlbedo2 H3Param( 233, float4( 0.0, 0.0, 0.0, 0.0 ) ).x
#define g_tDecalAlbedoMap0 H3Texture( 234, float4( 1.0, 1.0, 1.0, 1.0 ) )
#define g_tDecalAlbedoMap1 H3Texture( 235, float4( 1.0, 1.0, 1.0, 1.0 ) )
#define g_tDecalAlbedoMap2 H3Texture( 236, float4( 1.0, 1.0, 1.0, 1.0 ) )
#define g_vDecalAlbedoMap0Xform H3Param( 237, float4( 1.0, 1.0, 0.0, 0.0 ) )
#define g_vDecalAlbedoMap1Xform H3Param( 238, float4( 1.0, 1.0, 0.0, 0.0 ) )
#define g_vDecalAlbedoMap2Xform H3Param( 239, float4( 1.0, 1.0, 0.0, 0.0 ) )
#define g_flDecalAlbedoMap0Srgb H3Param( 234, float4( -1.0, 0.0, 0.0, 0.0 ) ).y
#define g_flDecalAlbedoMap1Srgb H3Param( 235, float4( -1.0, 0.0, 0.0, 0.0 ) ).y
#define g_flDecalAlbedoMap2Srgb H3Param( 236, float4( -1.0, 0.0, 0.0, 0.0 ) ).y

float3 H3DecalLayer( Texture2D map, float4 xform, float srgb, float scale, float2 uv )
{
	if ( scale <= 0 || ( g_flDecalKill > 0.5 && ( any( uv < 0 ) || any( uv > 1 ) ) ) )
		return 1;
	float3 t = map.Sample( g_sDecalClamp, uv * xform.xy + xform.zw ).rgb;
	if ( srgb > 0.5 )
		t = GammaToLinearSaturated( t );
	return t * scale;
}

// A layer that's off (scale 0, most surfaces' every layer) multiplies by 1, so its map, transform and sRGB flag aren't read at all; the product is the same, in the same order.
float3 H3DecalAlbedo( float4 uv01, float2 uv2 )
{
	float3 decal = 1;
	float scale0 = g_flDecalAlbedo0;
	if ( scale0 > 0 )
		decal *= H3DecalLayer( g_tDecalAlbedoMap0, g_vDecalAlbedoMap0Xform, g_flDecalAlbedoMap0Srgb, scale0, uv01.xy );
	float scale1 = g_flDecalAlbedo1;
	if ( scale1 > 0 )
		decal *= H3DecalLayer( g_tDecalAlbedoMap1, g_vDecalAlbedoMap1Xform, g_flDecalAlbedoMap1Srgb, scale1, uv01.zw );
	float scale2 = g_flDecalAlbedo2;
	if ( scale2 > 0 )
		decal *= H3DecalLayer( g_tDecalAlbedoMap2, g_vDecalAlbedoMap2Xform, g_flDecalAlbedoMap2Srgb, scale2, uv2 );
	return decal;
}

float4 H3Read( Texture2D t, float4 xform, float4 scroll, float srgb, float2 uv )
{
	float4 c = t.Sample( g_sWrap, uv * xform.xy + H3Scrolled( xform, scroll ) );
	if ( srgb > 0.5 )
		c.rgb = GammaToLinearSaturated( c.rgb );
	return c;
}

float4 H3ReadClamp( Texture2D t, float4 xform, float4 scroll, float srgb, float2 uv )
{
	float4 c = t.Sample( g_sDecalClamp, uv * xform.xy + H3Scrolled( xform, scroll ) );
	if ( srgb > 0.5 )
		c.rgb = GammaToLinearSaturated( c.rgb );
	return c;
}

#define SAMPLE( name, uv ) H3Read( g_t##name, g_v##name##Xform, g_v##name##Scroll, g_fl##name##Srgb, uv )

// SAMPLE with the uv's screen derivatives given (gx = ddx( uv ), gy = ddy( uv ), taken where every pixel of the quad runs): the transform scales them as it does the uv and the scroll is the same offset everywhere, so the mip and anisotropy are SAMPLE's, inside branches that differ across the quad.
float4 H3ReadGrad( Texture2D t, float4 xform, float4 scroll, float srgb, float2 uv, float2 gx, float2 gy )
{
	float4 c = t.SampleGrad( g_sWrap, uv * xform.xy + H3Scrolled( xform, scroll ), gx * xform.xy, gy * xform.xy );
	if ( srgb > 0.5 )
		c.rgb = GammaToLinearSaturated( c.rgb );
	return c;
}

#define SAMPLE_GRAD( name, uv, gx, gy ) H3ReadGrad( g_t##name, g_v##name##Xform, g_v##name##Scroll, g_fl##name##Srgb, uv, gx, gy )

// A tangent space normal from a bump map's first two channels, z rebuilt. MCC samples every bump map as its texture format reads: signed formats (DXN, V8U8; re-biased by the loader, so x 2 - 1 here) give both signs, while an unsigned one (unsignedXy: DXT5 like the Wraith's, whose red and green are mostly 0) is used as it comes, so most of it is flat and the rest tilts toward +x +y (riverworld's Wraith, MCC albedo pass: BC3_UNORM bump, bump.xy straight into the normal).
float3 H3BumpNormal( float4 c, float unsignedXy = 0 )
{
	float2 xy = unsignedXy > 0.5 ? c.xy : c.xy * 2 - 1;
	return float3( xy, sqrt( saturate( 1 - dot( xy, xy ) ) ) );
}

// ---- Static lighting: what every lighting path hands the material model.
struct Halo3Light
{
	// The L1 SH with the dominant light's own projection removed: sh0 (RGB) and the per-channel L1 vectors (x, y, z) as dot(n, L1) wants them.
	float3 C0;
	float3 L1r;
	float3 L1g;
	float3 L1b;

	// The dominant light: direction and intensity (0 for probes, whose SH keeps everything).
	float3 Direction;
	float3 Intensity;

	// The dominant light as the material models' analytic light and the sun's shadow see it: the same for lightmaps, the probe's own for objects (whose diffuse keeps it inside the SH: SunInSh 1).
	float3 SunDirection;
	float3 SunIntensity;
	float SunInSh;

	// L2 terms for probes (zero otherwise): per-channel xy, yz, 3z^2-1, xz, x^2-y^2 coefficients.
	float3 C4;
	float3 C5;
	float3 C6;
	float3 C7;
	float3 C8;

	// Reach's dual-vMF bundle (Vmf 1, the SH terms zero): the lobe's direction, bandwidth and colour, the ambient, and the analytic light's visibility; SunIntensity is the analytic light times that visibility, what Reach's highlights take.
	float Vmf;
	float3 VmfDirection;
	float VmfBandwidth;
	float3 VmfLobe;
	float3 VmfAmbient;
	float VmfVisibility;

	// Reach's bounce light on an object lit from the lightmap under it (static_sh's k_ps_bounce_light): direction toward it and intensity, zero otherwise.
	float3 VmfBounceDirection;
	float3 VmfBounceIntensity;
};

// Splits an L1 SH (D3DX order, sh1 ~ -y, sh2 ~ z, sh3 ~ -x) and its dominant light intensity into the residual SH and the analytic light.
Halo3Light H3FromL1( float3 sh0, float3 sh1, float3 sh2, float3 sh3, float3 intensity )
{
	Halo3Light l = (Halo3Light)0;
	float3 v = float3( dot( LumaWeights, sh3 ), dot( LumaWeights, sh1 ), dot( LumaWeights, sh2 ) );
	float3 d = float3( -v.x, -v.y, v.z );
	float len = length( d );
	l.Direction = len > 1e-6 ? d / len : float3( 0, 0, 1 );
	l.Intensity = max( intensity, 0 );
	l.SunDirection = l.Direction;
	l.SunIntensity = l.Intensity;
	l.C0 = sh0 - 0.282095 * l.Intensity;
	l.L1r = float3( sh3.r, sh1.r, -sh2.r ) + 0.488602 * l.Direction * l.Intensity.r;
	l.L1g = float3( sh3.g, sh1.g, -sh2.g ) + 0.488602 * l.Direction * l.Intensity.g;
	l.L1b = float3( sh3.b, sh1.b, -sh2.b ) + 0.488602 * l.Direction * l.Intensity.b;
	return l;
}

// One DXT5 pair of the lightprobe arrays as a signed HDR RGB: ((a + b) * 2 - 2) * a.a * b.a * scale.
float3 H3DecodePair( Texture2DArray t, float2 uv, float layer, float scale )
{
	float4 a = t.SampleLevel( g_sLightmap, float3( uv, layer ), 0 );
	float4 b = t.SampleLevel( g_sLightmap, float3( uv, layer + 1 ), 0 );
	return ( ( a.rgb + b.rgb ) * 2 - 2 ) * ( a.a * b.a * scale );
}

// A Reach vMF bundle and its analytic light (direction toward it, intensity, 0 for none).
Halo3Light H3VmfLight( float3 direction, float bandwidth, float3 lobe, float3 ambient, float visibility, float3 sunDirection, float3 sunIntensity )
{
	Halo3Light l = (Halo3Light)0;
	l.Vmf = 1;
	float len = length( direction );
	l.VmfDirection = len > 1e-6 ? direction / len : float3( 0, 0, 1 );
	l.VmfBandwidth = bandwidth;
	l.VmfLobe = lobe;
	l.VmfAmbient = ambient;
	l.VmfVisibility = saturate( visibility );
	l.Direction = length( sunDirection ) > 1e-6 ? normalize( sunDirection ) : float3( 0, 0, 1 );
	l.SunDirection = l.Direction;
	l.SunIntensity = max( sunIntensity, 0 ) * l.VmfVisibility;
	return l;
}

// Reach's lightmap texel (lighting-vmf.md §3.1): the direction texture's HDR exponent and analytic visibility, the intensity array's three slices holding the lobe (two, the second a signed residual), the ambient and the direction in their alphas; analytic false for a surface without the sky's sun.
Halo3Light H3VmfLightmap( float2 uv, bool analytic )
{
	float2 d = Bindless::GetTexture2D( (int)round( g_flIntensityArray ) ).SampleLevel( g_sLightmap, uv, 0 ).xy;
	Texture2DArray t = Bindless::GetTexture2DArray( (int)round( g_flLightprobeArray ) );
	float4 s0 = t.SampleLevel( g_sLightmap, float3( uv, 0 ), 0 );
	float4 s1 = t.SampleLevel( g_sLightmap, float3( uv, 1 ), 0 );
	float4 s2 = t.SampleLevel( g_sLightmap, float3( uv, 2 ), 0 );
	float3 direction = float3( s0.a, s1.a, s2.a ) * 2 - 1;
	float scale = g_vLightmapScales.x * exp2( -9.000001 * d.x );
	return H3VmfLight( direction, length( direction ), ( s0.rgb + 2 * s1.rgb - 1 ) * scale, s2.rgb * scale, analytic ? d.y : 0, g_vVmfSun.xyz, analytic && g_vVmfSun.w > 0.5 ? g_vVmfSunColor : 0 );
}

// The lighting of a shading normal's surroundings when nothing better exists.
Halo3Light H3NeutralLight()
{
	// A constant SH with a vertical gradient: g_vNeutralAbove facing +z, g_vNeutralBelow facing -z (as irradiance / pi).
	float3 mean = ( g_vNeutralAbove + g_vNeutralBelow ) * 0.5;
	float3 diff = ( g_vNeutralAbove - g_vNeutralBelow ) * 0.5;
	Halo3Light l = (Halo3Light)0;
	l.C0 = mean * HaloPi / 0.886227;
	float3 z = -diff * HaloPi / 1.023328;
	l.L1r = float3( 0, 0, z.r );
	l.L1g = float3( 0, 0, z.g );
	l.L1b = float3( 0, 0, z.b );
	l.Direction = float3( 0, 0, 1 );
	l.SunDirection = l.Direction;
	return l;
}

// Flat lighting: the neutral ambient, and the s&box sun as the dominant light in Halo's units (its colour times H3WhitePoint less the exposure, as H3DynamicLights brings s&box lights in) so the exposure after it gives what a stock material shows.
Halo3Light H3FlatLight()
{
	Halo3Light l = H3NeutralLight();
	if ( g_DirectionalLightEnabled )
	{
		l.Direction = -normalize( g_DirectionalLightDirection.xyz );
		l.SunDirection = l.Direction;
		l.Intensity = max( g_DirectionalLightColor.rgb, 0 ) * H3WhitePoint * exp2( -H3Stops() ) / 0.281;
		l.SunIntensity = l.Intensity;
	}
	return l;
}

// Reach scrolling cloud shadow gel (scnr sky +0x10..0x2B), projected from the sky sun onto z = 0 in Halo world units.
float g_flReachCloudTexture < Attribute( "Halo3ReachCloudTexture" ); Default( -1.0 ); >;
float g_flReachCloudSrgb < Attribute( "Halo3ReachCloudSrgb" ); Default( 0.0 ); >;
float4 g_vReachCloudXform0 < Attribute( "Halo3ReachCloudXform0" ); Default4( 0.0, 0.0, 0.0, 0.0 ); >;
float4 g_vReachCloudXform1 < Attribute( "Halo3ReachCloudXform1" ); Default4( 0.0, 0.0, 0.0, 0.0 ); >;
float4 g_vReachCloudSun < Attribute( "Halo3ReachCloudSun" ); Default4( 0.0, 0.0, 1.0, 0.0 ); >;
// Reach surface wetness (Gen3SceneUpkeep): wetness 0..1, ripple strength, 1 / world scale, active flag, and rain_noise_boundary bindless index.
float4 g_vReachWetness < Attribute( "Halo3ReachWetness" ); Default4( 0.0, 0.0, 0.0, 0.0 ); >;
float g_flReachWetNoise < Attribute( "Halo3ReachWetNoise" ); Default( -1.0 ); >;

float3 H3ReachCloudGel( float3 positionWs )
{
	float4 p = float4( positionWs * g_vReachCloudSun.w, 1 );
	float2 uv = float2( dot( p, g_vReachCloudXform0 ), dot( p, g_vReachCloudXform1 ) );
	float3 c = Bindless::GetTexture2D( (int)round( g_flReachCloudTexture ) ).Sample( g_sWrap, uv ).rgb;
	return g_flReachCloudSrgb > 0.5 ? GammaToLinearSaturated( c ) : c;
}

Halo3Light H3ApplyReachClouds( PixelInput i, Halo3Light l )
{
	if ( l.Vmf > 0.5 && g_flReachCloudTexture >= 0 && dot( l.SunDirection, g_vReachCloudSun.xyz ) > 0.99 )
		l.SunIntensity *= H3ReachCloudGel( i.vPositionWithOffsetWs.xyz + g_vHighPrecisionLightingOffsetWs.xyz );
	return l;
}

Halo3Light H3StaticLight( PixelInput i )
{
	int mode = (int)round( g_flLightingMode );
	if ( mode == 5 )
		return H3FlatLight();
	if ( mode == 1 && g_flLightprobeArray >= 0 )
	{
		float2 uv = i.vTextureCoords.zw;
		Texture2DArray lp = Bindless::GetTexture2DArray( (int)round( g_flLightprobeArray ) );
		float3 sh0 = H3DecodePair( lp, uv, 0, g_vLightmapScales.x );
		float3 sh1 = H3DecodePair( lp, uv, 2, g_vLightmapScales.y );
		float3 sh2 = H3DecodePair( lp, uv, 4, g_vLightmapScales.z );
		float3 sh3 = H3DecodePair( lp, uv, 6, g_vLightmapScales.w );
		float3 intensity = 0;
		if ( g_flIntensityArray >= 0 )
			intensity = H3DecodePair( Bindless::GetTexture2DArray( (int)round( g_flIntensityArray ) ), uv, 0, g_flLightmapScale4 );
		return H3FromL1( sh0, sh1, sh2, sh3, intensity );
	}
	if ( mode == 2 )
	{
		float3 sh0 = i.vSh0.xyz;
		if ( g_vDecoratorFade.y > g_vDecoratorFade.x && g_flReachCloudTexture >= 0 && i.vDecalTexCoords.w > 0.5 )
		{
			float cloud = H3ReachCloudGel( i.vPositionWithOffsetWs.xyz + g_vHighPrecisionLightingOffsetWs.xyz ).r;
			sh0 *= lerp( 1.0, cloud, i.vDecalTexCoords.rgb );
		}
		return H3FromL1( sh0, i.vSh1.xyz, i.vSh2.xyz, i.vSh3.xyz, float3( i.vSh0.w, i.vSh1.w, i.vSh2.w ) );
	}
	if ( mode == 6 )
		return H3ApplyReachClouds( i, H3VmfLight( i.vSh0.xyz, i.vSh3.y, i.vSh1.xyz, i.vSh2.xyz, i.vSh3.x, g_vVmfSun.xyz, g_vVmfSun.w > 0.5 ? g_vVmfSunColor : 0 ) );
	if ( mode == 7 && g_flHasProbe > 0.5 )
	{
		Halo3Light l = H3VmfLight( g_vProbeSh0.xyz, g_vProbeSh3.y, g_vProbeSh1.xyz, g_vProbeSh2.xyz, g_vProbeSh3.x, g_vProbeSun.xyz, g_vProbeSun.w > 0.5 ? g_vProbeSunColor.rgb : 0 );
		// A sampled object's probe carries its bounce light in Sh4 (direction) and Sh5 (intensity); baked probes leave them zero.
		l.VmfBounceDirection = g_vProbeSh4.xyz;
		l.VmfBounceIntensity = g_vProbeSh5.xyz;
		return H3ApplyReachClouds( i, l );
	}
	if ( mode == 8 && g_flLightprobeArray >= 0 && g_flIntensityArray >= 0 )
		return H3ApplyReachClouds( i, H3VmfLightmap( i.vTextureCoords.zw, i.vSh0.w < 0.5 ) );
	if ( mode == 3 && g_flHasProbe > 0.5 )
	{
		// An L2 probe: no separate dominant light; its direction (for highlights) from the luminance-weighted L1.
		Halo3Light l = (Halo3Light)0;
		float3 sh1 = g_vProbeSh1.rgb, sh2 = g_vProbeSh2.rgb, sh3 = g_vProbeSh3.rgb;
		l.C0 = g_vProbeSh0.rgb;
		l.L1r = float3( sh3.r, sh1.r, -sh2.r );
		l.L1g = float3( sh3.g, sh1.g, -sh2.g );
		l.L1b = float3( sh3.b, sh1.b, -sh2.b );
		float3 d = -float3( dot( LumaWeights, sh3 ), dot( LumaWeights, sh1 ), -dot( LumaWeights, sh2 ) );
		l.Direction = length( d ) > 1e-6 ? normalize( d ) : float3( 0, 0, 1 );
		if ( g_vProbeSun.w > 0.5 )
		{
			l.Direction = normalize( g_vProbeSun.xyz );
			l.SunIntensity = max( g_vProbeSunColor.rgb, 0 );
			l.SunInSh = 1;
		}
		l.SunDirection = l.Direction;
		l.C4 = g_vProbeSh4.rgb;
		l.C5 = g_vProbeSh5.rgb;
		l.C6 = g_vProbeSh6.rgb;
		l.C7 = g_vProbeSh7.rgb;
		l.C8 = g_vProbeSh8.rgb;
		return l;
	}
	return H3NeutralLight();
}

// Reach's diffusetable (a unit vMF lobe convolved with the clamped cosine, 128x128) in closed form at c = dot( lobe, n ) and the lobe's bandwidth, within 0.0043 of every texel (lighting-luts.md §2.1).
float H3VmfTable( float c, float v )
{
	float k = 1.29365 * pow( max( 1e-4, 1.01781 - v ), -0.93514 ) - 0.81552;
	float L = 1.0 / tanh( k ) - 1.0 / k;
	float g1 = 1.0 - tanh( 0.5 * k ) / k;
	float g0 = rsqrt( 4.0 + 1.5707963 * k - 1.81800 * k / ( 1.0 + 0.54662 * k ) );
	float invDen = 1.27234 * L / ( 1.7724539 * g0 );
	float z = c * invDen;
	float z1 = invDen;
	float erfcZ = tanh( 1.12837917 * z * ( 1.0 + 0.044715 * z * z ) );
	float erfcZ1 = tanh( 1.12837917 * z1 * ( 1.0 + 0.044715 * z1 * z1 ) );
	float hc = g0 * exp( -z * z ) + L * c * erfcZ;
	float h1 = g0 * exp( -z1 * z1 ) + L * erfcZ1;
	float g = g0 + ( g1 - g0 ) * ( hc - g0 ) / max( 1e-6, h1 - g0 );
	return 0.5 * ( L * c + g );
}

// A vMF bundle's lobe through the diffuse table toward a direction, plus a quarter of its ambient: Reach's irradiance before / pi (lighting-vmf.md §4.1).
float3 H3VmfIrradiance( Halo3Light l, float3 n )
{
	return H3VmfTable( clamp( dot( l.VmfDirection, n ), -1, 1 ), saturate( l.VmfBandwidth ) ) * l.VmfLobe + 0.25 * l.VmfAmbient;
}

// The analytic light's diffuse share in Reach: N.L times its intensity and its visibility squared, / pi.
float3 H3VmfSunDiffuse( Halo3Light l, float3 n )
{
	return saturate( dot( l.SunDirection, n ) ) * l.SunIntensity * l.VmfVisibility / HaloPi;
}

// Reach's bounce light on a probe-lit object: N.L toward it times its intensity, / pi.
float3 H3VmfBounce( Halo3Light l, float3 n )
{
	return saturate( dot( l.VmfBounceDirection, n ) ) * l.VmfBounceIntensity / HaloPi;
}

// Irradiance / pi of the residual SH toward n (L1 and, for probes, L2), D3DX basis with the cosine lobe folded in; a vMF bundle's lobe and ambient (and an object's bounce light) for Reach.
float3 H3ShIrradiance( Halo3Light l, float3 n )
{
	if ( l.Vmf > 0.5 )
		return H3VmfIrradiance( l, n ) / HaloPi + H3VmfBounce( l, n );
	float3 e = 0.886227 * l.C0 - 1.023328 * float3( dot( n, l.L1r ), dot( n, l.L1g ), dot( n, l.L1b ) );
	e += 0.858086 * n.x * n.y * l.C4 - 0.858086 * n.y * n.z * l.C5 + 0.247708 * ( 3 * n.z * n.z - 1 ) * l.C6
		- 0.858086 * n.x * n.z * l.C7 + 0.429043 * ( n.x * n.x - n.y * n.y ) * l.C8;
	return max( e, 0 ) / HaloPi;
}

// Diffuse light: the residual SH plus the dominant light's lambert term (0.281 I N.L, as the static_per_pixel shader).
float3 H3DiffuseLight( Halo3Light l, float3 n )
{
	if ( l.Vmf > 0.5 )
		return H3ShIrradiance( l, n ) + H3VmfSunDiffuse( l, n );
	return H3ShIrradiance( l, n ) + 0.281 * l.Intensity * saturate( dot( l.Direction, n ) );
}

// Irradiance / pi toward n of a directional light's L2 SH projection (unclamped): what the sun is inside a probe-lit object's SH.
float3 H3SunShIrradiance( float3 d, float3 i, float3 n )
{
	float e = 0.886227 * 0.282095 + 1.023328 * 0.488603 * dot( n, d )
		+ 0.858086 * 1.092548 * ( n.x * n.y * d.x * d.y + n.y * n.z * d.y * d.z + n.x * n.z * d.x * d.z )
		+ 0.247708 * 0.315392 * ( 3 * n.z * n.z - 1 ) * ( 3 * d.z * d.z - 1 )
		+ 0.429043 * 0.546274 * ( n.x * n.x - n.y * n.y ) * ( d.x * d.x - d.y * d.y );
	return i * e / HaloPi;
}

// Diffuse light split into the sun's part (what its shadow takes away) and the rest: lightmapped surfaces have the sun as their analytic term, probe-lit objects have it inside their SH.
void H3DiffuseSplit( Halo3Light l, float3 n, out float3 ambient, out float3 sun )
{
	float3 total = H3DiffuseLight( l, n );
	if ( l.Vmf > 0.5 )
	{
		sun = H3VmfSunDiffuse( l, n );
		ambient = total - sun;
	}
	else if ( l.SunInSh > 0.5 )
	{
		sun = min( max( H3SunShIrradiance( l.SunDirection, l.SunIntensity, n ), 0 ), total );
		ambient = total - sun;
	}
	else
	{
		sun = 0.281 * l.Intensity * saturate( dot( l.Direction, n ) );
		ambient = total - sun;
	}
}

// ---- Objects' shadows: the sun's shadow map (Halo3SunLight), which only objects cast into; the level's own shadows are in its lightmaps.
#include "halo/sun_shadow.slangh"
#include "halo/ambient_occlusion.slangh"

// How much of a shadow on the level counts here: only inside a caster's volume, its bounding sphere's depth along the sun (the caster's sphere holding the blocker), fading over the far half as MCC's shadow_apply fades its projection (1 - (2d - 1)^4, d across the object's bounds, where it draws its volume). The CE reach of four radii past it let Standoff's roof pallet shadow the room below.
float H3ShadowReach( float3 positionWs, int cascade )
{
	if ( g_nHaloShadowCasterCount < 0 )
		return 1;

	float3 blocker;
	float texelWorldSize;
	if ( cascade < 0 || !SunBlocker( cascade, positionWs, blocker, texelWorldSize ) )
		return 0;

	float3 travel = normalize( g_DirectionalLightDirection.xyz );
	float reach = 0;

	[loop]
	for ( int i = 0; i < g_nHaloShadowCasterCount; i++ )
	{
		float4 caster = g_HaloShadowCasters[i];
		float radius = caster.w;
		float3 toBlocker = blocker - caster.xyz;
		float tolerance = radius + 5 * texelWorldSize;
		if ( dot( toBlocker, toBlocker ) > tolerance * tolerance )
			continue;
		if ( any( abs( toBlocker ) > g_Halo3ShadowCasterExtents[i].xyz + 5 * texelWorldSize ) )
			continue;

		float along = dot( positionWs - caster.xyz, travel );
		if ( abs( along ) > radius )
			continue;

		float f = saturate( along / radius );
		reach = max( reach, 1 - f * f * f * f );
	}

	return reach;
}

// The sun's visibility at a point (1 lit, 0 in an object's shadow), for the light it gives: where the surface's dominant light isn't the sun (indoors, under lamps) nothing is shadowed; on the level, only inside a caster's volume (H3ShadowReach).
float H3SunVisibility( float3 positionWs, float3 normalWs, Halo3Light l, bool level )
{
	if ( g_flHaloSunShadows < 0.5 || !g_DirectionalLightEnabled )
		return 1;

	// MCC's shadow_apply darkens the opaque G-buffer before transparents draw, so glass and other blended surfaces are never in an object's shadow (only what's behind them).
	#if HALO3_TRANSPARENT
		return 1;
	#endif

	float sunward = smoothstep( 0.25, 0.75, dot( l.SunDirection, -normalize( g_DirectionalLightDirection.xyz ) ) );
	if ( sunward <= 0 )
		return 1;

	int cascade;
	float visibility = SunCascadeVisibility( positionWs, normalWs, cascade );
	if ( visibility >= 1 )
		return 1;

	float reach = level ? H3ShadowReach( positionWs, cascade ) : 1;
	return lerp( 1, visibility, sunward * reach );
}

// What's left of the lit colour (diffuse, specular and reflections alike, as MCC's shadow_apply darkens the frame) in an object's shadow: HaloShadowCore of it where the sun is HaloShadowSunShare or more of the diffuse light (MCC's shadow core on the Banshee pad measures 0.14 of the sunlit pad, compare/riverworld-valhalla/22_banshee_pad_mcc.png), less where the sun was less of it, nothing in baked shade: a shadow blends into the level's own instead of darkening it again as MCC's does.
static const float HaloShadowCore = 0.14;
static const float HaloShadowSunShare = 0.85;

float H3SunShadowFactor( Halo3Light l, float3 n, float visibility )
{
	if ( visibility >= 1 )
		return 1;
	float3 ambient, sun;
	H3DiffuseSplit( l, n, ambient, sun );
	float share = dot( LumaWeights, sun ) / max( dot( LumaWeights, ambient + sun ), 1e-5 );
	float dark = saturate( share / HaloShadowSunShare ) * ( 1 - HaloShadowCore );
	return 1 - ( 1 - visibility ) * dark;
}

// Trilinear, as MCC's cube samplers: water reads the cube at the level its waves pick, and Valhalla's sky alpha (1..3 / 255) only evens out between levels.
SamplerState g_sEnv < Filter( Trilinear ); AddressU( CLAMP ); AddressV( CLAMP ); >;

bool H3EnvIsObject() { return g_flHasEnvMap < 0.5 && g_flHasObjectEnvMap > 0.5; }

float4 H3EnvDecode( float4 c )
{
	bool srgb = ( H3EnvIsObject() ? g_flObjectEnvMapSrgb : g_flEnvMapSrgb ) > 0.5;
	return float4( srgb ? GammaToLinearSaturated( c.rgb ) : c.rgb, c.a );
}

// A direction's texel of the env cube at a level: linear colour and alpha (the intensity the other env paths scale by; water reads it as its sunspot mask).
float4 H3SampleEnvRaw( float3 dir, float lod = 0 )
{
	return H3EnvDecode( H3EnvIsObject() ? g_tObjectEnvMapCube.SampleLevel( g_sEnv, dir, lod ) : g_tEnvMapCube.SampleLevel( g_sEnv, dir, lod ) );
}

// The cube's colour times its intensity, linear.
float3 H3SampleEnv( float3 dir, float lod )
{
	float4 c = H3SampleEnvRaw( dir, lod );
	return c.rgb * c.a;
}

// The cube at the level its sampler picks.
float4 H3SampleEnvRawAuto( float3 dir )
{
	return H3EnvDecode( H3EnvIsObject() ? g_tObjectEnvMapCube.Sample( g_sEnv, dir ) : g_tEnvMapCube.Sample( g_sEnv, dir ) );
}

float3 H3SampleEnvAuto( float3 dir )
{
	float4 c = H3SampleEnvRawAuto( dir );
	return c.rgb * c.a;
}

// The static light's radiance toward a direction as MCC's environment map term reads it (static_per_pixel, per_pixel env): the full SH (dominant light put back) at L0 plus the L1 band softened by the roughness.
float3 H3ShRadiance( Halo3Light l, float3 r, float roughness )
{
	float3 c0 = l.C0 + 0.282095 * l.Intensity;
	float3 shift = 0.488602 * l.Direction;
	float3 l1 = float3( dot( r, l.L1r - shift * l.Intensity.r ), dot( r, l.L1g - shift * l.Intensity.g ), dot( r, l.L1b - shift * l.Intensity.b ) );
	float k = -0.6 * ( 0.512895 - 0.140737 * roughness - 0.00266 * roughness * roughness );
	return max( 0.282095 * c0 + k * l1, 0.001 );
}

// ---- Material models (material_model category).
struct H3Surface
{
	float3 Albedo;
	float Alpha;
	float SpecularMask;
	float3 Normal;
	float3 VertexNormal;
	float3 View;
	float2 Uv;

	// The sun's visibility here (H3SunVisibility): 1 lit.
	float SunVisibility;

	// An object's ambient PRT (1 - vSh1.w, set by RenderModelBuilder.AmbientPrt): MCC scales its probe's diffuse, specular and environment light by it; 1 elsewhere.
	float Prt;
};

// Exact dielectric fresnel from f0, as the lifted cook_torrance.
float3 H3Fresnel( float3 f0, float vh )
{
	float3 e = sqrt( min( f0, 0.999 ) );
	float3 eta = ( 1 + e ) / ( 1 - e );
	float3 g = sqrt( max( eta * eta + vh * vh - 1, 0 ) );
	float3 a = g - vh, b = g + vh;
	float3 c = ( vh * b - 1 ) / ( vh * a + 1 );
	return 0.5 * a * a / ( b * b + 1e-5 ) * ( 1 + c * c );
}

float3 H3SchlickFresnel( float3 f0, float nv )
{
	float k = pow( 1 - saturate( nv ), 5 );
	return f0 + ( 1 - f0 ) * k;
}

// MCC's analytical anti-shadow (every static_per_pixel / per_vertex / sh template alike): the dominant light's highlight times (1 - min(residual / full, 1))^(100 control), from the green channel's L0 and L1 energy of the static light without and with the dominant light's projection, so it fades where the baked light isn't the sun's (shade, and the edge of a baked shadow, where the dominant direction swings).
float H3AntiShadow( Halo3Light l )
{
	if ( g_flAntiShadowControl <= 0 || l.Vmf > 0.5 )
		return 1;
	float residualC0, fullC0;
	float3 residualL1, fullL1;
	if ( l.SunInSh > 0.5 )
	{
		fullC0 = l.C0.g;
		fullL1 = l.L1g;
		residualC0 = fullC0 - 0.282095 * l.SunIntensity.g;
		residualL1 = fullL1 + 0.488602 * l.SunDirection * l.SunIntensity.g;
	}
	else
	{
		residualC0 = l.C0.g;
		residualL1 = l.L1g;
		fullC0 = residualC0 + 0.282095 * l.Intensity.g;
		fullL1 = residualL1 - 0.488602 * l.Direction * l.Intensity.g;
	}
	float residual = residualC0 * residualC0 + dot( residualL1, residualL1 );
	float full = fullC0 * fullC0 + dot( fullL1, fullL1 );
	float ratio = residual > 0 ? min( residual / max( full, 1e-10 ), 1 ) : 0;
	return pow( 1 - ratio, 100 * g_flAntiShadowControl );
}

// The lifted cook_torrance: Beckmann D, exact fresnel, Cook-Torrance G for the dominant light; area specular from the SH toward the reflection (the engine's two lookup tables approximated by Schlick fresnel times the SH there).
float3 H3CookTorrance( H3Surface s, Halo3Light l, float3 f0, float roughness, out float3 area )
{
	float3 n = s.Normal, v = s.View, ld = l.Direction;
	float nv = dot( v, n );
	float3 r = 2 * nv * n - v;
	float3 h = normalize( v + ld );
	float nh = dot( n, h ), vh = dot( v, h ), nl = dot( ld, n );
	float g = saturate( 2 * nh * min( nv, nl ) / ( saturate( vh ) + 1e-5 ) );
	float3 f = H3Fresnel( f0, saturate( vh ) );
	float m2 = max( roughness, 0.05 );
	m2 *= m2;
	float nh2 = nh * nh;
	float d = exp( ( nh2 - 1 ) / ( m2 * nh2 + 1e-6 ) ) / ( m2 * nh2 * nh2 + 1e-5 );
	float3 dominant = f * min( d * g / ( HaloPi * nv + 1e-5 ), 1 + dot( s.VertexNormal, ld ) );
	dominant = min( nv, nl ) > 0 ? l.SunIntensity * dominant : 0;

	dominant *= H3AntiShadow( l );

	if ( g_flHasCookTorranceTables > 0.5 )
	{
		// MCC's area specular (lifted static_sh / static_per_pixel): the two tables at u = sin of the view angle + 1/64, v = max(roughness, 0.05) weight the full SH's L0, -N.L1 and T'.L1 (T' the view's direction in the tangent plane) per channel, the L1 terms scaled by 0.35 + 0.65 max(Ld.R, 0); the fresnel colour blends the cc table's result against the dd table's at 1/100.
		float3 tangentView = v - n * nv;
		float tangentLength = length( tangentView );
		tangentView = tangentLength > 1e-5 ? tangentView / tangentLength : float3( 0, 0, 0 );
		float2 tableUv = float2( dot( v, tangentView ) + 0.015625, max( roughness, 0.05 ) );
		float3 tableA = g_tCookTorranceCc.SampleLevel( g_sLightmap, tableUv, 0 ).rgb;
		float3 tableB = g_tCookTorranceDd.SampleLevel( g_sLightmap, tableUv, 0 ).rgb;
		float towardSun = 0.35 + 0.65 * max( dot( l.SunDirection, r ), 0 );
		float3 shDc = l.C0 + 0.282095 * l.Intensity;
		float3 shRed = l.L1r - l.Direction * ( 0.488602 * l.Intensity.x );
		float3 shGreen = l.L1g - l.Direction * ( 0.488602 * l.Intensity.y );
		float3 shBlue = l.L1b - l.Direction * ( 0.488602 * l.Intensity.z );
		float3 basisRed = float3( shDc.x, -dot( n, shRed ) * towardSun, dot( tangentView, shRed ) * towardSun );
		float3 basisGreen = float3( shDc.y, -dot( n, shGreen ) * towardSun, dot( tangentView, shGreen ) * towardSun );
		float3 basisBlue = float3( shDc.z, -dot( n, shBlue ) * towardSun, dot( tangentView, shBlue ) * towardSun );
		float3 areaA = float3( dot( tableA, basisRed ), dot( tableA, basisGreen ), dot( tableA, basisBlue ) );
		float3 areaB = float3( dot( tableB, basisRed ), dot( tableB, basisGreen ), dot( tableB, basisBlue ) );
		area = max( lerp( areaB * 0.01, areaA, f0 ), 0 );
	}
	else
		area = H3SchlickFresnel( f0, nv ) * H3ShIrradiance( l, r ) * lerp( 1, 0.5, saturate( roughness ) );
	return dominant;
}

// The full SH's (dominant light inside) radiance toward r as MCC's two_lobe_phong reads it (static_sh of _0_2_0_1_2_2_1_0_0_0_0_0_0, lifted): 0.423142 L0 - 0.380524 dot(r, L1) per channel, where the compiled shader takes the red L0 for all three channels (r10 = p_lighting_constant_0.x * 0.423142 in every lobe), kept for its colour: Valhalla's warm sun makes the blue lobe stronger than its own L0 would.
float3 H3PhongAreaRadiance( Halo3Light l, float3 r )
{
	float3 c0 = ( l.C0 + 0.282095 * l.Intensity ).rrr;
	float3 l1 = float3(
		dot( r, l.L1r - l.Direction * ( 0.488602 * l.Intensity.r ) ),
		dot( r, l.L1g - l.Direction * ( 0.488602 * l.Intensity.g ) ),
		dot( r, l.L1b - l.Direction * ( 0.488602 * l.Intensity.b ) ) );
	return 0.423142 * c0 - 0.380524 * l1;
}

// A phong lobe for the dominant light: I (R.L)^power, plus the SH toward R as its area part.
float3 H3PhongLobe( H3Surface s, Halo3Light l, float power, out float3 area )
{
	float3 n = s.Normal, v = s.View;
	float3 r = 2 * dot( v, n ) * n - v;
	float rl = saturate( dot( r, l.Direction ) );
	area = H3ShIrradiance( l, r );
	return l.SunIntensity * pow( rl, max( power, 1 ) ) * saturate( 4 * dot( n, l.Direction ) );
}

// Glass's fresnel curve (static_per_pixel of a glass template): (1 - coefficient) (1 - N.V)^steepness + coefficient + bias.
float H3GlassFresnel( float nv )
{
	return ( 1 - g_flFresnelCoefficient ) * pow( 1 - saturate( nv ), g_flFresnelCurveSteepness ) + g_flFresnelCoefficient + g_flFresnelCurveBias;
}

// The last H3Shade's specular and environment terms and the roughness its environment map level comes from, for the debug views.
static float3 g_vDebugSpecular = 0;
static float3 g_vDebugEnv = 0;
static float g_flDebugRoughness = 1;

// The environment map's colour toward the reflection r (a mid grey without a cube): per_pixel's cube at the hardware's level, dynamic's baked cube as rgb x a x 256 at the level the roughness (x env_roughness_scale) or the reflection's screen footprint picks.
float3 H3EnvCube( float3 r, float envRoughness )
{
	float3 cube = 0.5;
	#if !HALO3_TERRAIN
		if ( g_flHasEnvMap > 0.5 || g_flHasObjectEnvMap > 0.5 )
		{
			if ( g_flEnvMode < 1.5 )
			{
				// MCC's per_pixel reads its cube with a plain sample: the hardware's level, so bumpy glass reflects blurred.
				cube = H3SampleEnvAuto( float3( r.x, -r.y, r.z ) );
			}
			else
			{
				float footprint = max( length( ddx( r ) ), length( ddy( r ) ) );
				float lod = max( sqrt( footprint ) * 6 - 0.6, envRoughness * g_flEnvRoughnessScale * 4 );
				// MCC's shader templates read their cubes at (x, -y, z) (static_per_pixel, per_pixel and dynamic alike: sample r7.xwzx with w = -y; water doesn't); matched against the editor's own views from Valhalla's cube point 0 (0.75 correlation, the identity 0.16).
				float4 raw = H3SampleEnvRaw( float3( r.x, -r.y, r.z ), lod );
				cube = raw.rgb * raw.a * 256;
			}
		}
	#endif
	return cube;
}

// Reach's area specular table toward r: diffuse_power at u = dot( lobe, r ), v = the bandwidth, between its four slices by the roughness, times 3; without it, twice the diffuse table (its second slice is two thirds of it).
float H3VmfAreaTable( Halo3Light l, float3 r, float roughness )
{
	float c = clamp( dot( l.VmfDirection, r ), -1, 1 );
	float v = saturate( l.VmfBandwidth );
	if ( g_flVmfDiffusePower < 0 )
		return 2 * H3VmfTable( c, v );
	Texture2DArray t = Bindless::GetTexture2DArray( (int)round( g_flVmfDiffusePower ) );
	// Slices by saturate( roughness ) * 3, floored and blended: MCC's port wraps at a roughness of 1 and rounds the slice to the nearest, both glitches of its array lookup (lighting-vmf.md §4.2).
	float slice = saturate( roughness ) * 3;
	float first = floor( slice );
	float2 uv = float2( c * 0.5 + 0.5, v );
	float a = t.SampleLevel( g_sLightmap, float3( uv, first ), 0 ).r;
	float b = t.SampleLevel( g_sLightmap, float3( uv, min( first + 1, 3 ) ), 0 ).r;
	return lerp( a, b, slice - first ) * 3;
}

// Reach glass's opacity fresnel (rmgl's alpha blend sources with a fresnel): coefficient (1 - Ng.V)^steepness + bias off the geometric normal, 0 where the surface faces away.
float H3GlassOpacityFresnel( H3Surface s )
{
	float nv = dot( s.VertexNormal, s.View );
	if ( g_flAlphaBlendSource < 1.5 || nv <= 0 )
		return 0;
	return saturate( g_flOpacityFresnelCoefficient * pow( max( 1 - saturate( nv ), 1e-6 ), g_flOpacityFresnelSteepness ) + g_flOpacityFresnelBias );
}

// Reach glass's environment map toward r (a mid grey without a cube): per_pixel's own cube at level (env_roughness_offset - 0.5) x 8, dynamic's baked cube at ((env_roughness_offset - 0.5) x 2 + analytical_roughness) x 4.
float3 H3ReachGlassEnv( float3 r )
{
	float3 cube = 0.5;
	#if !HALO3_TERRAIN
		if ( g_flHasEnvMap > 0.5 || g_flHasObjectEnvMap > 0.5 )
		{
			float3 dir = float3( r.x, -r.y, r.z );
			if ( g_flEnvMode < 1.5 )
				cube = H3SampleEnv( dir, max( 0, ( g_flEnvRoughnessOffset - 0.5 ) * 8 ) );
			else
			{
				float4 raw = H3SampleEnvRaw( dir, max( 0, ( ( g_flEnvRoughnessOffset - 0.5 ) * 2 + g_flAnalyticalRoughness ) * 4 ) );
				cube = raw.rgb * raw.a * 256;
			}
		}
	#endif
	return cube;
}

// Lit colour of Reach glass (rmgl, docs/reach/shader-groups.md): N.L diffuse from the analytic light only, a (p + 1) (R.L)^p highlight and the environment map lit by the ambient plus a wrapped analytic light, both tinted from the normal tint to the glancing tint and raised by the opacity fresnel.
float3 H3ReachGlassShade( H3Surface s, float3 sunDirection, float3 sunIntensity, float3 ambient )
{
	float3 n = s.Normal, v = s.View;
	float nv = dot( v, n );
	float nl = dot( sunDirection, n );
	float3 r = 2 * nv * n - v;
	float fresnel = pow( max( 1 - saturate( nv ), 1e-6 ), g_flFresnelCurveSteepness );
	float3 tint = lerp( g_vNormalSpecularTint * ( 1 - g_flAlbedoSpecularTintBlend ), g_vGlancingSpecularTint, fresnel );
	float power = max( g_flAnalyticalPower, 1e-3 );
	float3 specular = max( tint * pow( saturate( dot( r, sunDirection ) ), power ) * ( power + 1 ) * sunIntensity, 0 ) * g_flAnalyticalSpecular;
	float3 diffuse = saturate( nl ) * sunIntensity / HaloPi * g_flDiffuseCoefficient;
	float raise = 1 + H3GlassOpacityFresnel( s );
	float3 color = specular * raise * s.Prt + diffuse * s.Albedo;
	g_vDebugSpecular = specular * raise;
	g_flDebugRoughness = saturate( g_flEnvRoughnessOffset );
	if ( g_flEnvMode > 0.5 )
	{
		float3 envLight = ambient + saturate( nl * 0.45 + 0.55 ) * sunIntensity * 0.25 * tint;
		float3 env = H3ReachGlassEnv( r ) * max( envLight, 0 ) * g_vEnvTint * g_flEnvContribution * raise * s.Prt;
		color += env;
		g_vDebugEnv = env;
	}
	return color;
}

// Lit colour of an opaque surface under Reach's vMF light (lighting-vmf.md §4): the lobe through the diffuse table, a quarter of the ambient and the analytic light (visibility squared) as diffuse; the area table's lobe plus a quarter of the ambient as area specular; Reach's Beckmann cook_torrance or two_lobe_phong for the analytic light; the environment map scaled by that local light.
float3 H3VmfShade( H3Surface s, Halo3Light l, float ao )
{
	int model = (int)round( g_flMaterialModel );
	g_flDebugRoughness = g_flRoughness;
	if ( model == 5 )
		return 0;
	if ( model == 8 )
	{
		// Reach fur: diffuse only, off the geometric normal, the analytic light wrapped as ((N.L + 1) / 2)^4.
		float3 ng = s.VertexNormal;
		float wrap = saturate( dot( l.SunDirection, ng ) * 0.5 + 0.5 );
		wrap *= wrap;
		float3 fur = ( H3VmfIrradiance( l, ng ) + wrap * wrap * l.SunIntensity * l.VmfVisibility ) / HaloPi * s.Prt;
		return fur * HaloDiffuseAmbientOcclusion( ao, s.Albedo ) * s.Albedo * g_flDiffuseCoefficient * H3SunShadowFactor( l, ng, s.SunVisibility );
	}
	if ( model == 9 )
		return H3ReachGlassShade( s, l.SunDirection, l.SunIntensity, 0.25 * ( l.VmfLobe + l.VmfAmbient ) ) * H3SunShadowFactor( l, s.Normal, s.SunVisibility );

	float3 n = s.Normal, v = s.View, ld = l.SunDirection;
	float nv = dot( v, n );
	float nl = dot( ld, n );
	float3 r = 2 * nv * n - v;

	// Foliage's analytic light wraps around the leaf.
	float sunTerm = model == 4 ? ( 0.466392 * nl + 0.326475 ) * nl + 0.207133 : saturate( nl );
	float3 diffuse = ( ( H3VmfIrradiance( l, n ) + sunTerm * l.SunIntensity * l.VmfVisibility ) / HaloPi + H3VmfBounce( l, n ) ) * s.Prt;
	float shadow = H3SunShadowFactor( l, n, s.SunVisibility );
	float diffuseScale = g_flDiffuseCoefficient;
	float fresnel = pow( 1 - saturate( nv ), g_flFresnelCurveSteepness );

	float3 specular = 0;
	float3 envLight = 0;
	float envSpecular = 0;
	float envRoughness = g_flRoughness;
	if ( model == 2 )
	{
		// two_lobe_phong: (p + 1) (R.L)^p for the analytic light, the area table toward R, both tinted from the normal tint (toward the albedo) to the glancing tint.
		float3 f = lerp( lerp( g_vNormalSpecularTint, s.Albedo, g_flAlbedoSpecularTintBlend ), g_vGlancingSpecularTint, fresnel );
		float3 areaLight = H3VmfAreaTable( l, r, g_flRoughness ) * l.VmfLobe + 0.25 * l.VmfAmbient;
		float3 analytic = max( l.SunIntensity * f * pow( saturate( dot( r, ld ) ), max( g_flAnalyticalPower, 1e-3 ) ) * ( g_flAnalyticalPower + 1 ), 0 );
		specular = ( max( areaLight * f * g_flAreaSpecular, 0 ) + analytic * g_flAnalyticalSpecular ) * ( g_flSpecularCoefficient * s.SpecularMask );
		envLight = max( areaLight * f, 0.001 );
		envSpecular = g_flSpecularCoefficient * s.SpecularMask;
		envRoughness = max( 1.01 - 0.005 * g_flAnalyticalPower, 0.01 );
	}
	else if ( model != 4 && model != 0 )
	{
		// cook_torrance (organism, glass and single_lobe_phong as their closest): Beckmann D at the analytical roughness, Cook-Torrance G, the fresnel tint from the specular tint (toward the albedo) to the fresnel colour; the material texture's alpha takes the roughness and coefficient toward their black values.
		float m = max( 1e-5, g_flAnalyticalRoughness );
		float coefficient = g_flSpecularCoefficient;
		#if !HALO3_TERRAIN
		if ( g_flUseMaterialTexture > 0.5 )
		{
			float a = SAMPLE( MaterialTexture, s.Uv ).a;
			m = lerp( g_flMaterialTextureBlackRoughness, m, a );
			coefficient *= lerp( g_flMaterialTextureBlackSpecular, 1, a );
		}
		#endif
		float3 f = lerp( lerp( g_vSpecularTint, s.Albedo, g_flAlbedoBlend ), g_vFresnelColor, fresnel );
		float3 areaLight = H3VmfAreaTable( l, r, g_flRoughness ) * l.VmfLobe + 0.25 * l.VmfAmbient;
		float3 h = normalize( v + ld );
		float nh = dot( n, h ), vh = max( dot( v, h ), 1e-5 );
		float m2 = saturate( m );
		m2 *= m2;
		float nh2 = nh * nh;
		float d = exp( -( 1 - nh2 ) / max( nh2 * m2, 1e-10 ) ) / ( m2 * nh2 * nh2 + 1e-5 );
		float g = saturate( min( 2 * nh * nv / vh, 2 * nh * nl / vh ) );
		float3 analytic = abs( nv ) > 1e-5 ? max( l.SunIntensity * f * ( d * g / nv ) / HaloPi, 0 ) : 0;
		specular = ( max( areaLight * f, 0 ) * g_flAreaSpecular + analytic * g_flAnalyticalSpecular ) * ( coefficient * s.SpecularMask );
		envLight = max( ( areaLight + saturate( nl * 0.45 + 0.55 ) * l.SunIntensity * 0.25 ) * f, 0.001 );
		envSpecular = coefficient * s.SpecularMask;
		envRoughness = m;
		if ( model == 6 )
			diffuseScale *= s.Alpha;
	}

	float3 color = diffuse * HaloDiffuseAmbientOcclusion( ao, s.Albedo ) * s.Albedo * diffuseScale + specular * s.Prt * ao;
	g_vDebugSpecular = specular;
	g_flDebugRoughness = envRoughness;
	if ( g_flEnvMode > 0.5 && envSpecular > 0 )
	{
		float3 env = H3EnvCube( r, envRoughness ) * envLight * g_vEnvTint * ( envSpecular * g_flEnvContribution ) * s.Prt * ao;
		color += env;
		g_vDebugEnv = env;
	}
	return color * shadow;
}

// Lit colour of an opaque surface: diffuse * albedo + specular (+ environment), all HDR.
float3 H3Shade( H3Surface s, Halo3Light l, float ao = 1.0 )
{
	if ( l.Vmf > 0.5 )
		return H3VmfShade( s, l, ao );
	int model = (int)round( g_flMaterialModel );
	float3 diffuse = H3DiffuseLight( l, s.Normal ) * s.Prt;
	float shadow = H3SunShadowFactor( l, s.Normal, s.SunVisibility );
	float nv = saturate( dot( s.View, s.Normal ) );

	// The roughness a dynamic environment map's level comes from: cook_torrance's and glass's roughness, the phong lobes' from their power.
	float envRoughness = g_flRoughness;

	// none: no lighting (only self-illumination shows).
	g_flDebugRoughness = envRoughness;
	if ( model == 5 )
		return 0;

	// Reach's glass under a light without the vMF bundle: the SH toward the reflection as its ambient.
	if ( model == 9 )
		return H3ReachGlassShade( s, l.SunDirection, l.SunIntensity, H3ShRadiance( l, 2 * dot( s.View, s.Normal ) * s.Normal - s.View, 1 ) ) * shadow;

	float3 specular = 0;
	float diffuseScale = g_flDiffuseCoefficient;

	// What the environment map is scaled by where a material model has its own (cook_torrance's and two_lobe_phong's tinted area terms); below 0 the SH radiance toward the reflection.
	float3 envArea = -1;

	// The specular coefficient the environment map is scaled by: per pixel where the material texture gives one (Standoff's sky river reflects in its channels only, not over its whole bed).
	float envSpecular = g_flSpecularCoefficient;

	if ( model == 1 )
	{
		// cook_torrance and its variants.
		float specularCoefficient = g_flSpecularCoefficient, albedoBlend = g_flAlbedoBlend, roughness = g_flRoughness;
		#if !HALO3_TERRAIN
		if ( g_flUseMaterialTexture > 0.5 )
		{
			float4 m = SAMPLE( MaterialTexture, s.Uv );
			specularCoefficient = m.x;
			envSpecular = specularCoefficient;
			albedoBlend = m.y;
			roughness = m.a;
			diffuseScale = 1 - specularCoefficient;
		}
		#endif
		envRoughness = roughness;
		float3 f0 = lerp( g_vFresnelColor, s.Albedo, albedoBlend );
		float3 area;
		float3 dominant = H3CookTorrance( s, l, f0, roughness, area );
		specular = ( area * g_flAreaSpecular + dominant * g_flAnalyticalSpecular ) * g_vSpecularTint * ( s.SpecularMask * specularCoefficient );
		// MCC's cook_torrance scales its environment map by the area specular times the specular tint, not the SH radiance toward the reflection: that made the far sea a warm grey.
		envArea = max( area * g_vSpecularTint, 0.001 );
		if ( g_flRimFresnelCoefficient > 0 )
			specular += g_vRimFresnelColor * g_flRimFresnelCoefficient * pow( 1 - nv, g_flRimFresnelPower ) * diffuse;
	}
	else if ( model == 2 )
	{
		// two_lobe_phong, as MCC's static_sh template: the lobe's power and tint go from the normal pair to the glancing pair by (1 - N.V)^steepness, the tint toward the albedo; the analytic lobe is (p + 1) / (2 pi) (R.L)^p times the dominant light, the area lobe the full SH's radiance toward R (H3PhongAreaRadiance), both tinted; the environment map is scaled by that tinted area term.
		float blend = pow( 1 - nv, g_flFresnelCurveSteepness );
		float power = lerp( g_flNormalSpecularPower, g_flGlancingSpecularPower, blend );
		envRoughness = max( 1.01 - 0.005 * power, 0.01 );
		float3 tint = lerp( g_vNormalSpecularTint, g_vGlancingSpecularTint, blend );
		tint = lerp( tint, s.Albedo, g_flAlbedoSpecularTintBlend );
		float3 r = 2 * dot( s.View, s.Normal ) * s.Normal - s.View;
		float rl = dot( r, l.SunDirection );
		float3 analytic = rl > 0 ? tint * pow( rl, max( power, 1e-3 ) ) * ( power + 1 ) * 0.159155 * l.SunIntensity * H3AntiShadow( l ) : 0;
		float3 area = tint * H3PhongAreaRadiance( l, r );
		specular = s.SpecularMask * g_flSpecularCoefficient * ( max( analytic, 0 ) * g_flAnalyticalSpecular + max( area * g_flAreaSpecular, 0 ) );
		envArea = max( area, 0.001 );
	}
	else if ( model == 3 )
	{
		// single_lobe_phong: the exponent from the roughness as MCC's simple lights (0.27291 r^-2.1973), normalised by it.
		float power = 0.27291 * pow( max( g_flRoughness, 0.02 ), -2.1973 );
		float3 area;
		float3 dominant = H3PhongLobe( s, l, power, area ) * power / ( 2 * HaloPi );
		specular = ( area * g_flAreaSpecular + dominant * g_flAnalyticalSpecular ) * g_vSpecularTint * ( s.SpecularMask * g_flSpecularCoefficient );
	}
	else if ( model == 4 )
	{
		// foliage: diffuse with light through the leaf (the back side's lambert, dimmer).
		diffuse += 0.281 * l.Intensity * saturate( -dot( l.Direction, s.Normal ) ) * 0.5;
	}
	else if ( model == 7 )
	{
		// organism: diffuse plus a rim.
		specular = g_vRimFresnelColor * g_flRimFresnelCoefficient * pow( 1 - nv, max( g_flRimFresnelPower, 1 ) ) * diffuse;
	}
	else if ( model == 6 )
	{
		// glass, as MCC's static_per_pixel glass template: the dominant light's lobe about the reflection, pi m^2 c^3 e^(-tan^2/m^2) for c = L.R and m the roughness, plus the area specular from the SH toward the reflection, times the specular coefficient and mask; the diffuse scaled by the albedo's alpha; the fresnel curve weights the environment and joins the opacity (MainPs).
		float3 r = 2 * dot( s.View, s.Normal ) * s.Normal - s.View;
		float c = saturate( dot( l.Direction, r ) );
		float m2 = g_flRoughness * g_flRoughness;
		float c2 = max( c * c, 1e-6 );
		float lobe = m2 > 0 ? HaloPi * m2 * c * c2 * exp( -( 1 - c2 ) / c2 / m2 ) : 0;
		float3 area = H3ShRadiance( l, r, g_flRoughness );
		specular = ( l.SunIntensity * lobe * g_flAnalyticalSpecular + area * g_flAreaSpecular ) * g_flSpecularCoefficient * s.SpecularMask;
		diffuseScale *= s.Alpha;
	}

	float3 diffuseAo = HaloDiffuseAmbientOcclusion( ao, s.Albedo );
	specular *= s.Prt * ao;
	float3 color = diffuse * diffuseAo * s.Albedo * diffuseScale + specular;
	g_vDebugSpecular = specular;
	g_flDebugRoughness = envRoughness;

	// Environment map, as MCC's per_pixel and dynamic options (lifted from static_per_pixel): the cube map's colour (x its alpha) times the static light's radiance toward the reflection, env tint, specular mask, specular coefficient and env contribution. The cube is a colour, the SH sets the brightness.
	// Dynamic: the BSP's baked cube map for the cluster (Halo3Materials.SetDynamicCubemap), rgb x alpha x 256, read at the level the roughness (x env_roughness_scale) or the reflection's screen footprint picks. Glass scales it by its fresnel, specular coefficient and mask against the SH's L0 instead. Missing cubes are a mid grey.
	if ( g_flEnvMode > 0.5 )
	{
		float3 r = 2 * dot( s.View, s.Normal ) * s.Normal - s.View;
		float3 cube = H3EnvCube( r, envRoughness );
		float3 scale = ( envArea.x >= 0 ? envArea : H3ShRadiance( l, r, g_flRoughness ) ) * s.SpecularMask * envSpecular * g_flEnvContribution;
		if ( model == 6 )
			scale = max( l.C0 + 0.282095 * l.Intensity, 0.001 ) * H3GlassFresnel( nv ) * g_flSpecularCoefficient * s.SpecularMask;
		color += cube * scale * g_vEnvTint * s.Prt * ao;
		g_vDebugEnv = cube * scale * g_vEnvTint * s.Prt * ao;
	}
	return color * shadow;
}

// The self-illumination intensity and colour, pulsing when their overlays say so.
float H3SelfIllumIntensity()
{
	if ( g_vSelfIllumPulseWave.x <= 0 )
		return g_flSelfIllumIntensity;
	return clamp( g_vSelfIllumPulse.x + g_vSelfIllumPulse.y * H3Wave( g_vSelfIllumPulseWave ), g_vSelfIllumPulse.z, g_vSelfIllumPulse.w );
}

float3 H3SelfIllumColor()
{
	int stops = (int)round( g_vSelfIllumColorCurve.z );
	if ( g_vSelfIllumColorWave.x <= 0 || stops <= 0 )
		return g_vSelfIllumColor;
	float f = saturate( g_vSelfIllumColorCurve.x + g_vSelfIllumColorCurve.y * H3Wave( g_vSelfIllumColorWave ) ) * ( stops - 1 );
	int segment = min( (int)f, max( stops - 2, 0 ) );
	float t = saturate( f - segment );
	float3 a = segment == 0 ? g_vSelfIllumColorStop0.rgb : segment == 1 ? g_vSelfIllumColorStop1.rgb : g_vSelfIllumColorStop2.rgb;
	float3 b = segment == 0 ? g_vSelfIllumColorStop1.rgb : segment == 1 ? g_vSelfIllumColorStop2.rgb : g_vSelfIllumColorStop3.rgb;
	return stops == 1 ? g_vSelfIllumColorStop0.rgb : lerp( a, b, t );
}

// ---- Self-illumination (self_illumination category), HDR before exposure.
float3 H3SelfIllumination( float2 uv, float3 albedo, float2 viewTs = 0, float exposureScale = -1 )
{
	int mode = (int)round( g_flSelfIllumMode );
	if ( mode == 0 )
		return 0;

	float intensity = H3SelfIllumIntensity() * ( exposureScale >= 0 ? exposureScale : H3SelfIllumExposure() );
	float3 c = H3SelfIllumColor() * intensity;
	#if HALO3_TERRAIN
		float4 map = SAMPLE( SelfIllumMap, uv );
		float4 detail = SAMPLE( SelfIllumDetailMap, uv );
		return map.rgb * detail.rgb * DetailMultiplier * c;
	#else
		float4 map = SAMPLE( SelfIllumMap, uv );
		switch ( mode )
		{
			case 2: // 3_channel_self_illum
				return ( map.r * g_vChannelA.rgb + map.g * g_vChannelB.rgb + map.b * g_vChannelC.rgb ) * intensity;
			case 3: // plasma: the noise maps' red channels' difference makes three nested bands, each colour only where the thinner one isn't, as MCC's (Sandtrap's steam vents)
			{
				float a = SAMPLE( SelfIllumMap, uv ).r;
				float b = SAMPLE( SelfIllumDetailMap, uv ).r;
				float mask = SAMPLE( AlphaMaskMap, uv ).a;
				float x = saturate( 1 - abs( a - b ) );
				float medium = pow( x, g_vPlasmaThinness.x );
				float wide = pow( x, g_vPlasmaThinness.y );
				float sharp = pow( x, g_vPlasmaThinness.z );
				float3 p = g_vPlasmaColorMedium.rgb * g_vPlasmaColorMedium.a * ( medium - sharp )
					+ g_vPlasmaColorWide.rgb * g_vPlasmaColorWide.a * ( wide - medium )
					+ g_vPlasmaColorSharp.rgb * g_vPlasmaColorSharp.a * sharp;
				return p * mask * intensity;
			}
			case 4: // from_diffuse
				return albedo * c;
			case 5: // illum_detail
				return map.rgb * SAMPLE( SelfIllumDetailMap, uv ).rgb * DetailMultiplier * c;
			case 6: // meter: on below the meter value, off above
			{
				float4 m = map;
				return m.g > 0.5 ? ( m.r <= g_flMeterValue ? g_vMeterColorOn : g_vMeterColorOff ) : 0;
			}
			case 7: // self_illum_times_diffuse
				return map.rgb * albedo * c;
			case 8: // simple_with_alpha_mask
				return map.rgb * map.a * c;
			case 9: // illum_change_color: the primary change colour
				return map.rgb * H3ChangeColor( 0 ) * intensity;
			case 10: // multilayer_additive as MCC's halograms: 4 x layers_of_4 samples stepped away from the eye across the tangent plane, each depth_darken dimmer, averaged, then to the power layer_contrast (Orbital's ad screens)
			{
				float4 xf = g_vSelfIllumMapXform;
				float2 st = uv * xf.xy + H3Scrolled( xf, g_vSelfIllumMapScroll );
				float n = 4 * max( g_flLayersOf4, 0.25 );
				float2 delta = viewTs * xf.xy * float2( g_flTexcoordAspectRatio, 1 ) * g_flLayerDepth / n;
				float2 gx = ddx( st ), gy = ddy( st );
				float3 sum = 0;
				float w = 1;
				int count = min( (int)ceil( n ), 64 );
				for ( int k = 0; k < count; k++ )
				{
					float3 t = g_tSelfIllumMap.SampleGrad( g_sWrap, st, gx, gy ).rgb;
					sum += w * ( g_flSelfIllumMapSrgb > 0.5 ? GammaToLinearSaturated( t ) : t );
					st -= delta;
					w *= g_flDepthDarken;
				}
				return pow( max( sum / n, 0 ), g_flLayerContrast ) * c;
			}
			default: // simple and the other halogram layers (scope_blur, holograms) for now
				return map.rgb * c;
		}
	#endif
}

#if !HALO3_TERRAIN
// Reach fur (rmfu's fur_multilayer albedo, docs/reach/shader-groups.md): the hair map stepped 4 x layers_of_4 times along the sheared view, each sample depth_darken dimmer, averaged; tinted and lifted by the deep colour, times the tint map at the warped uv.
float4 H3FurAlbedo( float2 uv, float3 viewTs )
{
	float2 warped = uv + SAMPLE( WarpMap, uv ).rg * float2( g_flWarpAmountX, g_flWarpAmountY );
	float4 tint = SAMPLE( DetailMap, warped );
	float4 xf = g_vBaseMapXform;
	float2 st = warped * xf.xy + H3Scrolled( xf, g_vBaseMapScroll );
	float2 gx = ddx( st ), gy = ddy( st );
	float n = 4 * max( g_flLayersOf4, 0.25 );
	float2 dir = normalize( float3( viewTs.xy - viewTs.z * float2( g_flFurShearX, g_flFurShearY ), viewTs.z ) ).xy;
	float2 delta = dir * xf.xy * float2( g_flTexcoordAspectRatio, 1 ) * g_flLayerDepth / n;
	st += delta * g_flFurFix * n;
	float4 sum = 0;
	float w = 1;
	int count = min( (int)ceil( n ), 64 );
	for ( int k = 0; k < count; k++ )
	{
		float4 t = g_tBaseMap.SampleGrad( g_sWrap, st, gx, gy );
		if ( g_flBaseMapSrgb > 0.5 )
			t.rgb = GammaToLinearSaturated( t.rgb );
		sum += w * t;
		st -= delta;
		w *= g_flDepthDarken;
	}
	sum /= n;
	return float4( ( sum.rgb * g_vFurTintColor + g_vFurDeepColor ) * tint.rgb * g_flFurIntensity, saturate( sum.a * g_flFurAlphaScale ) );
}

// Reach mux (rmmx): the material map's alpha, scaled, offset and wrapped, picks the layer of its base, detail and bump arrays.
float H3MuxSelect( float2 uv )
{
	return frac( SAMPLE( MaterialMap, uv ).a * g_flMuxBlendScale + g_flMuxBlendOffset );
}

// A mux array's texel at the chosen layer, rounded and clamped as an array sample takes it.
float4 H3MuxRead( float index, float srgb, float4 xform, float4 scroll, float2 uv, float select )
{
	Texture2DArray t = Bindless::GetTexture2DArray( (int)round( index ) );
	uint width, height, layers;
	t.GetDimensions( width, height, layers );
	float layer = min( floor( select * layers + 0.5 ), max( layers, 1u ) - 1.0 );
	float4 c = t.Sample( g_sWrap, float3( uv * xform.xy + H3Scrolled( xform, scroll ), layer ) );
	if ( srgb > 0.5 )
		c.rgb = GammaToLinearSaturated( c.rgb );
	return c;
}

// Mux's albedo: the chosen base and detail layers times the detail multiplier, alpha 0 as Reach's; a slot without an array reads its 2D texture.
float4 H3MuxAlbedo( float2 uv )
{
	float select = H3MuxSelect( uv );
	float4 base = g_flMuxBaseArray >= 0 ? H3MuxRead( g_flMuxBaseArray, g_flMuxBaseArraySrgb, g_vBaseMapXform, g_vBaseMapScroll, uv, select ) : SAMPLE( BaseMap, uv );
	float4 detail = g_flMuxDetailArray >= 0 ? H3MuxRead( g_flMuxDetailArray, g_flMuxDetailArraySrgb, g_vDetailMapXform, g_vDetailMapScroll, uv, select ) : SAMPLE( DetailMap, uv );
	return float4( base.rgb * detail.rgb * DetailMultiplier, 0 );
}

// Mux's tangent normal from the chosen bump layer.
float3 H3MuxBump( float2 uv )
{
	if ( g_flMuxBumpArray < 0 )
		return H3BumpNormal( SAMPLE( BumpMap, uv ), g_flBumpMapUnsigned );
	return H3BumpNormal( H3MuxRead( g_flMuxBumpArray, 0, g_vBumpMapXform, g_vBumpMapScroll, uv, H3MuxSelect( uv ) ), g_flMuxBumpArrayUnsigned );
}

	// Reach glass's opacity by its alpha blend source: the albedo's or the opacity texture's alpha, the opacity fresnel added as 1 - (1 - a)(1 - fresnel) for the sources with one.
float H3ReachGlassOpacity( H3Surface s, float2 uv )
{
	int source = (int)round( g_flAlphaBlendSource );
	float a = s.Alpha;
	if ( source >= 3 )
	{
		float4 o = SAMPLE( OpacityTexture, uv );
		// opacity_map_rgb and opacity_map_alpha_and_albedo_alpha aren't used by any shipped map; their reading here is a guess.
		a = source == 4 ? dot( o.rgb, LumaWeights ) : source == 5 ? o.a * s.Alpha : o.a;
	}
	return saturate( 1 - ( 1 - a ) * ( 1 - H3GlassOpacityFresnel( s ) ) );
}

// Parallax UV shift: 1 height-map parallax (scaled by viewTs.z for decals), 2 Reach decal sphere parallax.
float2 H3ParallaxUv( float2 uv, float3 viewTs )
{
	if ( g_flParallaxMode > 1.5 )
	{
		float3 toCenter = float3( 0.5 - uv.x, 0.5 - uv.y, g_flSphereHeight );
		float d2 = dot( toCenter, toCenter );
		float d = sqrt( d2 );
		if ( d <= g_flSphereRadius && d > 1e-5 )
		{
			float3 dir = toCenter / d;
			float b = dot( dir, viewTs );
			float disc = b * b * d2 + ( g_flSphereRadius * g_flSphereRadius - d2 );
			float t = b * d - sqrt( max( disc, 0.0 ) );
			return uv + viewTs.xy * t;
		}
		return uv;
	}
	float h = ( SAMPLE( HeightMap, uv ).g - 0.5 ) * g_flHeightScale;
	if ( g_flDecalKill > 0.5 )
		return uv + viewTs.xy * ( h / max( viewTs.z, 0.25 ) ) / max( abs( g_vHeightMapXform.xy ), 1e-4 );
	return uv + viewTs.xy * h;
}

// Reach decal interior mapping (floor, cylindrical hole, rectangular box) driven by base/alpha mask > mask_threshold.
void H3DecalInterior( float2 rawUv, float3 viewTs, float maskAlpha, inout float3 albedoRgb, inout float3 nt )
{
	if ( maskAlpha * 2.0 - 1.0 <= g_flInteriorMaskThreshold )
		return;
	int mode = (int)round( g_flDecalInteriorMode );
	if ( mode == 1 )
	{
		float2 floorUv = rawUv - viewTs.xy * ( g_flThinShellHeight / max( viewTs.z, 1e-4 ) );
		albedoRgb = SAMPLE( InteriorMap, floorUv ).rgb;
		nt = float3( 0, 0, 1 );
		return;
	}
	float2 p = rawUv - 0.5;
	if ( mode == 2 )
	{
		float r2 = g_flInteriorExtent * g_flInteriorExtent;
		if ( dot( p, p ) > r2 )
			return;
		float v2 = dot( viewTs.xy, viewTs.xy );
		float pv = dot( p, viewTs.xy );
		float disc = r2 * v2 - p.x * p.x * viewTs.y * viewTs.y - p.y * p.y * viewTs.x * viewTs.x + 2.0 * p.x * p.y * viewTs.x * viewTs.y;
		float t = ( v2 > 1e-7 && disc >= 0.0 ) ? ( -pv - sqrt( disc ) ) / v2 : -1e6;
		float z = t * viewTs.z;
		if ( z >= 0.0 )
			return;
		if ( z > -g_flThinShellHeight )
		{
			float2 hit = p + t * viewTs.xy;
			float2 wallUv = float2( z, atan2( hit.y, hit.x ) * g_flInteriorExtent );
			float fog = exp2( z * g_flInteriorFogFactor );
			albedoRgb = SAMPLE( WallMap, wallUv ).rgb * lerp( g_vInteriorFogBottom, g_vInteriorFogTop, fog );
			nt = normalize( float3( -hit.x, -hit.y, 0.0 ) );
		}
		else
		{
			float2 floorUv = rawUv - viewTs.xy * ( g_flThinShellHeight / max( viewTs.z, 1e-4 ) );
			float fog = exp2( -g_flThinShellHeight * g_flInteriorFogFactor );
			albedoRgb = SAMPLE( InteriorMap, floorUv ).rgb * lerp( g_vInteriorFogBottom, g_vInteriorFogTop, fog );
			nt = float3( 0, 0, 1 );
		}
		return;
	}
	if ( mode == 3 )
	{
		float halfSize = g_flInteriorExtent;
		if ( abs( p.x ) > halfSize || abs( p.y ) > halfSize )
			return;
		float sx = viewTs.x < 0.0 ? 1.0 : -1.0;
		float sy = viewTs.y < 0.0 ? 1.0 : -1.0;
		float tx = abs( viewTs.x ) > 1e-6 ? ( sx * halfSize - p.x ) / viewTs.x : -1e6;
		float ty = abs( viewTs.y ) > 1e-6 ? ( sy * halfSize - p.y ) / viewTs.y : -1e6;
		float zx = tx * viewTs.z;
		float zy = ty * viewTs.z;
		bool hitY = zx < zy;
		float z = hitY ? zy : zx;
		if ( z >= 0.0 )
			return;
		if ( z > -g_flThinShellHeight )
		{
			float v = hitY ? ( p.x + ty * viewTs.x + sy * halfSize ) : ( p.y + tx * viewTs.y + sx * halfSize );
			float fog = exp2( z * g_flInteriorFogFactor );
			albedoRgb = SAMPLE( WallMap, float2( z, v ) ).rgb * lerp( g_vInteriorFogBottom, g_vInteriorFogTop, fog );
			nt = hitY ? float3( 0, -sy, 0 ) : float3( -sx, 0, 0 );
		}
		else
		{
			float2 floorUv = rawUv - viewTs.xy * ( g_flThinShellHeight / max( viewTs.z, 1e-4 ) );
			float fog = exp2( -g_flThinShellHeight * g_flInteriorFogFactor );
			albedoRgb = SAMPLE( InteriorMap, floorUv ).rgb * lerp( g_vInteriorFogBottom, g_vInteriorFogTop, fog );
			nt = float3( 0, 0, 1 );
		}
	}
}
#endif

// Procedural expanding raindrop rings in world XY for Reach wetness ripples.
float2 H3RainRippleSlope( float2 worldXY, float t )
{
	float2 slope = 0;
	[unroll]
	for ( int layer = 0; layer < 2; layer++ )
	{
		float2 p = worldXY * ( layer == 0 ? 1.8 : 2.9 ) + float2( layer * 17.3, layer * 31.7 );
		float2 cell = floor( p );
		float2 f = frac( p );
		float h = frac( sin( dot( cell, float2( 127.1, 311.7 ) ) ) * 43758.5453 );
		float2 center = 0.2 + 0.6 * frac( float2( h * 13.7, h * 29.3 ) );
		float phase = frac( t * ( 0.9 + 0.4 * h ) + h );
		float2 d = f - center;
		float r = length( d );
		float ring = r - phase * 0.45;
		float env = exp( -ring * ring * 180.0 ) * ( 1.0 - phase ) * saturate( 1.0 - r * 2.2 );
		slope += d / max( r, 1e-3 ) * ( cos( ring * 45.0 ) * env );
	}
	return slope;
}

// Applies Reach rain wetness darkening (mode 1) and puddle ripples plus sheen reflection (mode 2).
float3 H3ApplyReachWetness( float3 color, H3Surface s, Halo3Light light, float3 positionWs, float dryness )
{
	if ( g_flWetnessMode < 0.5 || g_vReachWetness.w < 0.5 )
		return color;
	float perVertexWet = saturate( 1.0 - dryness );
	float3 toCam = g_vCameraPositionWs - positionWs;
	float distWuSq = dot( toCam, toCam ) * ( g_vReachWetness.z * g_vReachWetness.z );
	if ( g_flWetnessMode < 1.5 )
	{
		float w = saturate( 2.0 - 0.0004 * sqrt( distWuSq ) ) * g_vReachWetness.x * perVertexWet;
		return w > 0.01 ? color * lerp( 1.0, g_vWetDimTint * g_flWetDimCoeff, w ) : color;
	}
	float wDist = saturate( 2.0 - 0.0004 * distWuSq ) * g_vReachWetness.x;
	if ( wDist * perVertexWet <= 0.01 )
		return color;
	float2 worldXY = positionWs.xy * g_vReachWetness.z;
	float baseMask = saturate( perVertexWet - saturate( g_flWetSurfaceTilt - s.VertexNormal.z ) );
	float nBias = 0;
	if ( g_flReachWetNoise >= 0 )
	{
		float3 noise = Bindless::GetTexture2D( (int)round( g_flReachWetNoise ) ).Sample( g_sWrap, worldXY * float2( 0.742825, 0.778425 ) ).rgb;
		nBias = dot( noise.rbg, float3( 0.2, 0.2, -0.4 ) );
	}
	float edgeAmp = min( 2.5 - abs( 0.5 - baseMask ) * 5.0, 1.0 );
	float puddle = saturate( baseMask + nBias * edgeAmp );
	float wDim = wDist * max( puddle * 2.0 - 1.0, 0.0 );
	float wSheen = wDist * max( puddle * 3.0 - 2.0, 0.0 );
	float3 wetN = lerp( s.Normal, s.VertexNormal, g_flWetSheenThickness );
	float upMask = saturate( ( s.VertexNormal.z - 0.6 ) * 5.0 );
	float2 ripple = H3RainRippleSlope( worldXY, g_flTime ) * g_vReachWetness.y;
	wetN.xy += ripple * upMask;
	wetN = normalize( wetN );
	float rippleBoost = 1.0 + ( abs( ripple.x ) + abs( ripple.y ) ) * 2.0;
	float f = saturate( 1.0 - dot( wetN, s.View ) );
	float fresnel = f * f * 0.8 + 0.2;
	float3 dimMul = lerp( 1.0, saturate( ( 2.0 - fresnel ) * g_flWetDimCoeff * g_vWetDimTint ), wDim );
	float specTweak = 1.0 + g_flWetSpecMaskTweak * ( s.SpecularMask - 1.0 );
	float sheenWeight = wSheen * rippleBoost * g_flWetSheenContrib * fresnel * specTweak;
	float3 reflDir = reflect( -s.View, wetN );
	float3 envSample = 0;
	if ( g_flHasEnvMap > 0.5 || g_flHasObjectEnvMap > 0.5 )
	{
		float4 raw = H3SampleEnvRaw( float3( reflDir.x, -reflDir.y, reflDir.z ), 0 );
		envSample = raw.rgb * raw.rgb * raw.a * 64.0;
	}
	else if ( light.Vmf > 0.5 )
		envSample = H3VmfIrradiance( light, reflDir );
	float3 sheenLight = light.Vmf > 0.5
		? ( light.VmfAmbient + light.VmfLobe + saturate( dot( light.SunDirection, s.VertexNormal ) * 0.7 + 0.3 ) * light.SunIntensity ) * ( 0.05 + 0.15 * light.VmfVisibility )
		: float3( 0.2, 0.2, 0.2 );
	return color * dimMul + envSample * sheenLight * g_vWetSheenTint * sheenWeight;
}

// ---- Albedo (albedo category). Returns linear albedo, alpha = the specular mask from diffuse / opacity.
#if !HALO3_TERRAIN
float4 H3Albedo( float2 uv, float3 viewWs, float3 normalWs )
{
	int mode = (int)round( g_flAlbedoMode );
	if ( mode == 2 )
		return g_vAlbedoColor;
	if ( mode == 13 )
		return H3MuxAlbedo( uv );

	float4 base = SAMPLE( BaseMap, uv );
	float4 detail = g_flDetailMapClamp > 0.5
		? H3ReadClamp( g_tDetailMap, g_vDetailMapXform, g_vDetailMapScroll, g_flDetailMapSrgb, uv )
		: SAMPLE( DetailMap, uv );
	float4 a;
	switch ( mode )
	{
		case 1: // detail_blend
		{
			float4 blended = lerp( detail, SAMPLE( DetailMap2, uv ), saturate( base.a * g_flBlendAlpha ) );
			a = float4( base.rgb * blended.rgb * DetailMultiplier, blended.a );
			break;
		}
		case 3: // two_change_color
		case 4: // four_change_color
		{
			a = base * detail * float4( DetailMultiplier.xxx, 1 ) * g_vAlbedoColor;
			float4 m = SAMPLE( ChangeColorMap, uv );
			float3 cc = lerp( 1, H3ChangeColor( 0 ), m.x ) * lerp( 1, H3ChangeColor( 1 ), m.y );
			if ( mode == 4 )
				cc *= lerp( 1, H3ChangeColor( 2 ), m.z ) * lerp( 1, H3ChangeColor( 3 ), m.w );
			a.rgb *= cc;
			break;
		}
		case 5: // three_detail_blend
		{
			float blend = saturate( base.a * g_flBlendAlpha );
			float b1 = saturate( 2 * blend ), b2 = saturate( 2 * blend - 1 );
			float4 first = lerp( detail, SAMPLE( DetailMap2, uv ), b1 );
			float4 blended = lerp( first, SAMPLE( DetailMap3, uv ), b2 );
			a = float4( base.rgb * blended.rgb * DetailMultiplier, blended.a );
			break;
		}
		case 6: // two_detail_overlay
		{
			float4 blended = lerp( detail, SAMPLE( DetailMap2, uv ), base.a );
			float4 overlay = SAMPLE( DetailMapOverlay, uv );
			a = float4( base.rgb * blended.rgb * overlay.rgb * DetailMultiplier * DetailMultiplier, blended.a * overlay.a );
			break;
		}
		case 7: // two_detail
		{
			float4 d2 = SAMPLE( DetailMap2, uv );
			a = float4( base.rgb * detail.rgb * d2.rgb * DetailMultiplier * DetailMultiplier, base.a * detail.a * d2.a );
			break;
		}
		case 8: // color_mask: up to three colours by the mask's channels, neutral grey elsewhere
		{
			a = base * detail * float4( DetailMultiplier.xxx, 1 );
			float4 m = SAMPLE( ChangeColorMap, uv );
			float rest = saturate( 1 - m.r - m.g - m.b );
			a.rgb *= ( g_vAlbedoColor.rgb * m.r + g_vAlbedoColor2.rgb * m.g + g_vAlbedoColor3.rgb * m.b + g_vNeutralGray.rgb * rest ) / max( g_vNeutralGray.rgb, 0.01 );
			break;
		}
		case 9: // two_detail_black_point: the base alpha is the black point for the details' alpha (MCC's PS: ramps to (base.a + 1) / 2 at the midpoint, then on to 1)
		{
			float4 d2 = SAMPLE( DetailMap2, uv );
			float d = detail.a * d2.a;
			float mid = ( base.a + 1 ) * 0.5;
			float alpha = mid * saturate( ( d - base.a ) / ( mid - base.a ) ) + saturate( d - mid );
			a = float4( base.rgb * detail.rgb * d2.rgb * DetailMultiplier * DetailMultiplier, alpha );
			break;
		}
		case 10: // two_color: albedo colour and second colour by the blend map
		{
			float t = SAMPLE( ChangeColorMap, uv ).r;
			a = base * lerp( g_vAlbedoColor, g_vAlbedoColor2, t );
			break;
		}
		case 11: // chameleon: colours by view angle (first two of the four)
		{
			float f = pow( saturate( dot( viewWs, normalWs ) ), max( g_vAlbedoColor3.w, 0.1 ) );
			a = base * detail * float4( DetailMultiplier.xxx, 1 ) * float4( lerp( g_vAlbedoColor2.rgb, g_vAlbedoColor.rgb, f ), 1 );
			break;
		}
		default: // default, custom_cube, texture_from_misc
			a = base * detail * float4( DetailMultiplier.xxx, 1 ) * g_vAlbedoColor;
			break;
	}
	return a;
}
#endif

// The exposure in stops: the scene's override, the scene's own (Halo3SceneLook), else the material's map's.
float H3Stops()
{
	if ( g_vExposureOverride.y > 0.5 )
		return g_vExposureOverride.x;
	if ( H3LiveExposure() )
		return H3LiveStops();
	return g_flSceneLook > 0.5 ? g_flSceneExposureStops : g_flExposureStops;
}

// The self-illumination exposure (stops) at a scene exposure: preferred + change * (stops - preferred).
float H3SelfIllumStops( float stops )
{
	return g_vSelfIllumExposure.x + g_vSelfIllumExposure.y * ( stops - g_vSelfIllumExposure.x );
}

// What self-illumination is scaled by relative to the scene's exposure (g_vSelfIllumExposure).
float H3SelfIllumExposure()
{
	float stops = H3Stops();
	return exp2( g_vSelfIllumExposure.x + g_vSelfIllumExposure.y * ( stops - g_vSelfIllumExposure.x ) - stops );
}

// ---- Exposure and tone curve: MCC writes x = colour * g_exposure.x, g_exposure.x = 2^stops / 1.4938 (the tone curve's white point), into its LDR target (as min( x, 1 )) and HDR target (as x / 128), both sRGB targets blending linear x; its final composite shows curve( min( x, 1 ) + bloom ) * 15/16 as linear light.
// While Halo 3's post-processing runs (Halo3Hdr, Halo3PostFx) the frame gets x and the composite does the rest; otherwise the curve is applied here, without bloom.
float3 H3FinishColor( float3 c )
{
	float3 x = max( c * exp2( H3Stops() ) / H3WhitePoint, 0 );
	// Halo3ShadowDebug 13: what the exposure sees, red = Halo3Hdr, green = ( stops + 8 ) / 16.
	if ( g_flShadowDebug > 12.5 && g_flShadowDebug < 13.5 )
		return float3( saturate( g_flHdr ), saturate( ( H3Stops() + 8 ) / 16 ), 0 );
	if ( g_flHdr > 0.5 )
		return min( x, 128 );
	// Reach's composite without its grading: the exposed colour to the power of 0.5 shown as it is (fog-composite.md §4.2).
	if ( g_flReachLook > 0.5 )
		return GammaToLinear( saturate( sqrt( x * H3WhitePoint ) ) );
	// MCC's identity colour grading LUT holds trunc( 255 i / 16 ) but is read as if it held i / 15: white lands at 15/16.
	return H3ToneCurve( saturate( x ), g_vToneCurve ) * ( 15.0 / 16.0 );
}

// A Halo 3 effect light's (Halo3ParticleWorld.Lights) share of its colour at a point: Halo's simple light falloff D (R^2 - d^2) / (R^2 (d^2 + D)), its diffusion D the inverse of the quadratic falloff, times a projective light's cone sat( pow( max( (cos - cos(fov/2)) k, 1e-4 ), smoothness ) + spherical ), k = (1 - spherical)^(1/smoothness) / (1 - cos(fov/2)); the light's negative linear falloff holds its smoothness and spherical.
float H3HaloLightMask( BinnedLight data, float distSq, float3 l )
{
	float diffusion = 1 / max( data.QuadraticFalloff, 1e-30 );
	float falloff = saturate( diffusion * ( data.RadiusSquared - distSq ) / ( data.RadiusSquared * ( distSq + diffusion ) ) );
	if ( !data.IsSpotLight() )
		return falloff;

	uint code = (uint)round( -data.LinearFalloff * 1e13 ) - 1u;
	float spherical = (float)( code % 101u ) / 100.0;
	float smoothness = (float)max( code / 101u, 1u ) / 16.0;
	float edge = data.SpotLightInnerOuterConeCosines.y;
	float k = pow( 1 - spherical, 1 / smoothness ) / max( 1 - edge, 1e-4 );
	float cone = saturate( pow( max( ( dot( l, -data.GetDirection() ) - edge ) * k, 1e-4 ), smoothness ) + spherical );
	return falloff * cone;
}

// How a material's highlight takes a light, as MCC's dynamic_light entry point has it: Model 0 none (diffuse_only, single_lobe_phong, foliage, glass, organism), 1 cook_torrance, 2 a phong lobe about the reflection (two_lobe_phong, terrain).
struct H3LightSpecular
{
	int Model;
	float3 Scale;
	float3 F0;
	float Roughness;
	float Power;
	bool FrontOnly;
};

// Cook-Torrance's exact dielectric fresnel from the reflectance at normal incidence, as MCC's cook_torrance computes it.
float3 H3FresnelFromF0( float3 f0, float c )
{
	float3 sf = sqrt( clamp( f0, 0, 0.999 ) );
	float3 n = ( 1 + sf ) / ( 1 - sf );
	float3 g = sqrt( n * n + c * c - 1 );
	float3 b = ( c * ( g + c ) - 1 ) / ( c * ( g - c ) + 1 );
	return 0.5 * ( g - c ) * ( g - c ) / ( ( g + c ) * ( g + c ) + 1e-5 ) * ( 1 + b * b );
}

// A light's highlight per unit of its radiance, as MCC's dynamic_light: cook_torrance's Beckmann lobe, geometry and fresnel over pi N.V, capped at 2; the phong lobe (p + 1) / (2 pi) (R.L)^p.
float3 H3LightHighlight( H3Surface s, float3 l, H3LightSpecular spec )
{
	float nl = dot( s.Normal, l );
	float nv = dot( s.Normal, s.View );
	if ( spec.Model == 1 )
	{
		if ( min( nl, nv ) <= 0 )
			return 0;
		float3 h = normalize( l + s.View );
		float nh = dot( s.Normal, h );
		float vh = dot( s.View, h );
		float m2 = spec.Roughness * spec.Roughness;
		float nh2 = nh * nh;
		float g = saturate( 2 * nh * min( nl, nv ) / ( saturate( vh ) + 1e-5 ) );
		float d = exp( ( nh2 - 1 ) / max( nh2 * m2, 1e-8 ) ) / ( m2 * nh2 * nh2 + 1e-5 );
		float k = g * d / ( HaloPi * nv + 1e-5 );
		return min( H3FresnelFromF0( spec.F0, vh ) * k, 2 ) * spec.Scale;
	}
	float rl = dot( 2 * nv * s.Normal - s.View, l );
	if ( rl <= 0 || ( spec.FrontOnly && ( nv <= 0 || nl <= 0 ) ) )
		return 0;
	return pow( rl, spec.Power ) * ( spec.Power + 1 ) * 0.159155 * spec.Scale;
}

// The opaque shader's highlight for a light from its material model, as MCC's dynamic_light: cook_torrance's roughness and albedo blend from the material texture when it has one, its specular coefficient always the scalar; two_lobe_phong's power and tint by N.V as the static path's.
H3LightSpecular H3MaterialLightSpecular( H3Surface s )
{
	H3LightSpecular spec = (H3LightSpecular)0;
	int model = (int)round( g_flMaterialModel );
	float scale = s.SpecularMask * g_flSpecularCoefficient * g_flAnalyticalSpecular;
	if ( model == 1 )
	{
		float albedoBlend = g_flAlbedoBlend, roughness = g_flRoughness;
		#if !HALO3_TERRAIN
		if ( g_flUseMaterialTexture > 0.5 )
		{
			float4 m = SAMPLE( MaterialTexture, s.Uv );
			albedoBlend = m.y;
			roughness = m.a;
		}
		#endif
		spec.Model = 1;
		spec.Scale = g_vSpecularTint * scale;
		spec.F0 = lerp( g_vFresnelColor, s.Albedo, albedoBlend );
		spec.Roughness = max( roughness, 0.05 );
	}
	else if ( model == 2 )
	{
		float blend = pow( 1 - saturate( dot( s.View, s.Normal ) ), g_flFresnelCurveSteepness );
		float3 tint = lerp( g_vNormalSpecularTint, g_vGlancingSpecularTint, blend );
		spec.Model = 2;
		spec.Scale = lerp( tint, s.Albedo, g_flAlbedoSpecularTintBlend ) * scale;
		spec.Power = max( lerp( g_flNormalSpecularPower, g_flGlancingSpecularPower, blend ), 1e-3 );
	}
	else if ( model == 9 )
	{
		// Reach glass: (p + 1) (R.L)^p at normal_specular_power, tinted as its analytic highlight and raised by the opacity fresnel (H3LightHighlight's 1 / 2 pi taken back out).
		float blend = pow( max( 1 - saturate( dot( s.View, s.Normal ) ), 1e-6 ), g_flFresnelCurveSteepness );
		float3 tint = lerp( g_vNormalSpecularTint * ( 1 - g_flAlbedoSpecularTintBlend ), g_vGlancingSpecularTint, blend );
		spec.Model = 2;
		spec.Scale = tint * g_flAnalyticalSpecular * ( 1 + H3GlassOpacityFresnel( s ) ) * 2 * HaloPi;
		spec.Power = max( g_flNormalSpecularPower, 1e-3 );
	}
	return spec;
}

// s&box's point and spot lights placed in a scene (a Halo 3 level bakes its own): N.L diffuse times the albedo and the material's own highlight (H3LightHighlight) as MCC lights a dynamic light, in Halo's units so the exposure and tone curve after it give what a stock material shows. The sun stays Halo's (Halo3SunLight).
// Halo 3's effect lights (a negative linear falloff) are lit as Halo lights them instead: H3HaloLightMask, diffuse down to N.L 0.05, at the self-illumination exposure as MCC scales them (g_alt_exposure.x), their colour's fixed one taken back out so the live exposure applies.
float3 H3DynamicLights( H3Surface s, float3 positionWs, float4 positionSs, float diffuseScale, H3LightSpecular spec )
{
	ClusterRange range = Cluster::Query( ClusterItemType_Light, positionSs );
	if ( range.Count == 0 )
		return 0;

	float haloExposure = exp2( H3SelfIllumStops( H3Stops() ) - H3SelfIllumStops( g_flSceneExposureStops ) );
	float3 diffuse = 0;
	float3 specular = 0;
	[loop]
	for ( uint n = 0; n < range.Count; n++ )
	{
		BinnedLight data = DynamicLightConstantByIndex( Cluster::LoadItem( range, n ) );
		if ( data.Type == LightType::LightTypeDirectional )
			continue;
		float3 ray = data.GetPosition() - positionWs;
		float distSq = dot( ray, ray );
		if ( distSq > data.RadiusSquared )
			continue;
		float3 l = ray * rsqrt( max( distSq, 1e-8 ) );
		bool halo = data.LinearFalloff < 0;
		float nl = saturate( dot( s.Normal, l ) );
		float diffuseNl = nl;
		float mask;
		if ( halo )
		{
			diffuseNl = max( dot( s.Normal, l ), 0.05 );
			mask = H3HaloLightMask( data, distSq, l );
		}
		else
		{
			mask = ( dot( l, -data.GetDirection() ) - data.SpotLightInnerOuterConeCosines.y ) * data.SpotLightInnerOuterConeCosines.z;
		}
		if ( diffuseNl <= 0 || mask <= 0 )
			continue;
		float visibility = LightShadow::Visibility( data, positionWs, s.VertexNormal, positionSs.xy, 1, true );
		if ( visibility <= 0 )
			continue;

		float3 color = data.Color;
		if ( data.HasLightCookie() )
		{
			float4 cookie = data.SampleLightCookie( data.GetCookieUV( positionWs ) );
			color *= cookie.rgb * cookie.a;
			if ( !halo )
				mask = 1;
		}
		if ( halo )
			color *= mask * haloExposure * visibility;
		else
			color *= CalculateDistanceFalloff( distSq, data.LinearFalloff, data.QuadraticFalloff, data.FalloffBias, 1.0 ) * mask * visibility;

		if ( data.IsDiffuseEnabled() )
			diffuse += color * diffuseNl;
		if ( data.IsSpecularEnabled() && spec.Model > 0 )
			specular += color * H3LightHighlight( s, l, spec );
	}
	float3 lit = s.Albedo * diffuse * diffuseScale + specular;
	return lit * H3WhitePoint * exp2( -H3Stops() );
}

#if !HALO3_TERRAIN
// Shades a probe-lit Halo 3 object with s&box's scene lighting (directional sun, dynamic lights, light probes and envmaps)
// when rendered outside a Halo 3 map (no Halo 3 probe, no Halo 3 scene look, no Halo 3 HDR postfx).
float3 H3SceneLighting( PixelInput i, H3Surface s, float3 tangentNormal, float3 tangentWs, float3 binormalWs )
{
	int model = (int)round( g_flMaterialModel );
	if ( model == 5 )
		return 0;

	float diffuseScale = g_flDiffuseCoefficient;
	float roughness = 0.85;
	float metalness = 0.0;
	float3 specScale = 0.0;
	float nv = saturate( dot( s.View, s.Normal ) );

	if ( model == 1 )
	{
		float specularCoefficient = g_flSpecularCoefficient, albedoBlend = g_flAlbedoBlend;
		roughness = g_flRoughness;
		if ( g_flUseMaterialTexture > 0.5 )
		{
			float4 mt = SAMPLE( MaterialTexture, s.Uv );
			specularCoefficient = mt.x;
			albedoBlend = mt.y;
			roughness = mt.a;
			diffuseScale = 1 - specularCoefficient;
			metalness = saturate( albedoBlend );
		}
		else
		{
			metalness = saturate( albedoBlend * s.SpecularMask * specularCoefficient );
		}
		roughness = clamp( roughness, 0.05, 1.0 );
		specScale = saturate( s.SpecularMask * specularCoefficient ) * g_vSpecularTint;
	}
	else if ( model == 2 )
	{
		float blend = pow( 1 - nv, g_flFresnelCurveSteepness );
		float power = lerp( g_flNormalSpecularPower, g_flGlancingSpecularPower, blend );
		roughness = clamp( 1.01 - 0.005 * power, 0.08, 1.0 );
		float3 tint = lerp( g_vNormalSpecularTint, g_vGlancingSpecularTint, blend );
		metalness = saturate( g_flAlbedoSpecularTintBlend * s.SpecularMask * g_flSpecularCoefficient );
		specScale = saturate( s.SpecularMask * g_flSpecularCoefficient ) * lerp( tint, 1.0, g_flAlbedoSpecularTintBlend );
	}
	else if ( model == 3 )
	{
		roughness = clamp( g_flRoughness, 0.08, 1.0 );
		specScale = saturate( s.SpecularMask * g_flSpecularCoefficient ) * g_vSpecularTint;
	}
	else if ( model == 6 )
	{
		roughness = clamp( g_flRoughness, 0.04, 1.0 );
		diffuseScale *= s.Alpha;
		specScale = saturate( s.SpecularMask * g_flSpecularCoefficient ).xxx;
	}
	else if ( model == 9 )
	{
		// Reach glass: its env roughness offset as the roughness, its fresnel tint as the specular colour.
		roughness = clamp( g_flEnvRoughnessOffset, 0.04, 1.0 );
		specScale = lerp( g_vNormalSpecularTint * ( 1 - g_flAlbedoSpecularTintBlend ), g_vGlancingSpecularTint, pow( max( 1 - nv, 1e-6 ), g_flFresnelCurveSteepness ) ) * ( 1 + H3GlassOpacityFresnel( s ) );
	}

	Material m = Material::Init( i.vPositionWithOffsetWs.xyz, i.vPositionSs );
	m.Albedo = max( s.Albedo * diffuseScale, 0 );
	m.Normal = s.Normal;
	m.TangentNormal = tangentNormal;
	m.GeometricNormal = s.VertexNormal;
	m.WorldTangentU = tangentWs;
	m.WorldTangentV = binormalWs;
	m.Roughness = roughness;
	m.Metalness = metalness;
	m.AmbientOcclusion = saturate( s.Prt );
	m.Opacity = 1;
	m.Emission = 0;
	m.Transmission = 0;
	m.TextureCoords = s.Uv;

	LightingTerms_t lightingTerms = InitLightingTerms();
	CombinerInput combinerInput = ShadingModelStandard::MaterialToCombinerInput( m );

	ComputeDirectLighting( lightingTerms, combinerInput );
	CalculateIndirectLighting( lightingTerms, combinerInput );

	float3 vDiffuseAO = CalculateDiffuseAmbientOcclusion( combinerInput, lightingTerms );
	lightingTerms.vIndirectDiffuse.rgb *= vDiffuseAO.rgb;
	lightingTerms.vDiffuse.rgb *= lerp( float3( 1.0, 1.0, 1.0 ), vDiffuseAO.rgb, combinerInput.flAmbientOcclusionDirectDiffuse );

	float3 vSpecularAO = CalculateSpecularAmbientOcclusion( combinerInput, lightingTerms );
	lightingTerms.vIndirectSpecular.rgb *= vSpecularAO.rgb;
	lightingTerms.vSpecular.rgb *= lerp( float3( 1.0, 1.0, 1.0 ), vSpecularAO.rgb, combinerInput.flAmbientOcclusionDirectSpecular );

	float3 vDiffuse = ( lightingTerms.vDiffuse.rgb + lightingTerms.vIndirectDiffuse.rgb ) * combinerInput.vDiffuseColor.rgb;
	float3 vSpecular = ( lightingTerms.vSpecular.rgb + lightingTerms.vIndirectSpecular.rgb ) * specScale;
	if ( ( model == 1 || model == 7 ) && g_flRimFresnelCoefficient > 0 )
		vSpecular += g_vRimFresnelColor * g_flRimFresnelCoefficient * pow( 1 - nv, max( g_flRimFresnelPower, 1 ) ) * ( lightingTerms.vDiffuse.rgb + lightingTerms.vIndirectDiffuse.rgb ) * saturate( s.Prt );

	g_vDebugSpecular = vSpecular;
	g_flDebugRoughness = roughness;
	return vDiffuse + vSpecular;
}
#endif

// The editor's view modes (ToolsVis) and wireframe: the surface as s&box's material, Halo's static lighting (exposed and tone mapped, as the lit colour is) standing in for s&box's direct diffuse and specular; the UV views over the base map.
float4 H3ToolsVis( PixelInput i, H3Surface s, float3 tangentNormal, float3 diffuse, float3 specular, float roughness, float opacity, Texture2D uvMap, float ao = 1.0 )
{
	if ( g_bWireframeMode )
		return g_vWireframeColor;

	Material m = Material::Init( i.vPositionWithOffsetWs.xyz, i.vPositionSs );
	m.Albedo = s.Albedo;
	m.Normal = s.Normal;
	m.TangentNormal = tangentNormal;
	m.GeometricNormal = s.VertexNormal;
	m.WorldTangentU = normalize( i.vTangentUWs );
	m.WorldTangentV = normalize( i.vTangentVWs );
	m.Roughness = saturate( roughness );
	m.Opacity = opacity;
	m.TextureCoords = s.Uv;

	// DoToolsVis shows half the diffuse.
	LightingTerms_t terms = InitLightingTerms();
	terms.vDiffuse = 2 * H3FinishColor( diffuse );
	terms.vSpecular = H3FinishColor( specular );
	terms.flDynamicAmbientOcclusion = ao;
	float4 color = float4( 0, 0, 0, opacity );
	color = ShadingModelStandard::DoToolsVis( color, m, terms );

	// The UV and mip views read a texture DoToolsVis only knows as g_tColor.
	float4 scratch = 0;
	ToolsVis uvVis = ToolsVis::Init( scratch, (float3)0, (float3)0, (float3)0, (float3)0, (float3)0 );
	uvVis.ShowUVs( color, m.Albedo, uvMap, s.Uv );
	uvVis.ShowMipUtilization( color, m.Albedo, uvMap, s.Uv );
	color.rgb = saturate( color.rgb );
	return color;
}

#include "halo/halo3_atmosphere.slangh"
#include "halo/reach_fog.slangh"

// Rayleigh + Mie single scattering between the camera and a point (HDR, before exposure): returns the inscattered light, the extinction through out.
float3 H3Atmosphere( float3 positionWs, out float3 extinction )
{
	extinction = 1;
	if ( g_flReachLook > 0.5 )
		return g_flNoFog > 0.5 ? 0 : ReachFog( positionWs, g_vCameraPositionWs, extinction );
	bool scene = g_flSceneLook > 0.5 && g_flSkyFog < 0.5;
	float4 fogSun = scene ? g_vSceneFogSun : g_vFogSun;
	float4 fogSunColor = scene ? g_vSceneFogSunColor : g_vFogSunColor;
	float4 fogMie = scene ? g_vSceneFogMie : g_vFogMie;
	float4 fogRayleigh = scene ? g_vSceneFogRayleigh : g_vFogRayleigh;
	float4 fogRayleighTheta = scene ? g_vSceneFogRayleighTheta : g_vFogRayleighTheta;
	float4 fogMieTheta = scene ? g_vSceneFogMieTheta : g_vFogMieTheta;
	float2 fogScale = scene ? g_vSceneFogScale : g_vFogScale;
	if ( fogScale.y < 0.5 || fogSunColor.w <= 0 || g_flNoFog > 0.5 )
		return 0;

	return H3Scattering( positionWs, fogSun, fogSunColor, fogMie, fogRayleigh, fogRayleighTheta, fogMieTheta, fogScale.x, extinction );
}

// Halo3ShadowDebug 14: the atmosphere's extinction; 15: the fogged point's height (world units / 64 + 0.5); 16: its distance from the camera (world units / 256).
float4 H3FogDebug( PixelInput i, float3 fogExtinction )
{
	float3 fogP = ( i.vPositionWithOffsetWs.xyz + g_vHighPrecisionLightingOffsetWs.xyz ) * g_vFogScale.x;
	float3 fogC = g_vCameraPositionWs * g_vFogScale.x;
	float3 v = g_flShadowDebug < 14.5 ? fogExtinction : g_flShadowDebug < 15.5 ? saturate( fogP.z / 64 + 0.5 ).xxx : saturate( length( fogP - fogC ) / 256 ).xxx;
	return float4( v, 1 );
}

#if HALO3_TERRAIN
// One terrain material's albedo and bump, weighted; as MCC's terrain, z is rebuilt from the summed bump and detail bump slopes, not added to a finished normal.
void H3TerrainLayer( inout float4 albedo, inout float3 nt, float w, float4 base, float4 detail, float4 bump, float4 detailBump, float2 unsignedXy )
{
	float2 xy = H3BumpNormal( bump, unsignedXy.x ).xy + H3BumpNormal( detailBump, unsignedXy.y ).xy;
	albedo += w * float4( base.rgb * detail.rgb * DetailMultiplier, base.a * detail.a );
	nt += w * float3( xy, sqrt( saturate( 1 - dot( xy, xy ) ) ) );
}
#endif

#if HALO3_WATER
// One slope (unsigned xy) of the wave slope array, blended between two of its layers by an animation phase 0-1.
// MCC samples the wave slopes trilinear, not anisotropic: seen at a grazing angle the waves blur smooth.
float2 H3WaveSlope( Texture2DArray waves, float2 uv, float phase )
{
	float layers = max( g_vWaterWave.z, 1 );
	float f = frac( phase ) * layers;
	float l0 = floor( f );
	float l1 = l0 + 1 >= layers ? 0 : l0 + 1;
	float2 a = waves.Sample( g_sTrilinearWrap, float3( uv, l0 ) ).xy * 2 - 1;
	float2 b = waves.Sample( g_sTrilinearWrap, float3( uv, l1 ) ).xy * 2 - 1;
	return lerp( a, b, f - l0 );
}

// Water (rmw) as MCC's water pixel shader (water_ps.txt): wave slopes for the normal, the static cube reflection by fresnel, a body of water colour lit by the lightmap through which the scene behind shows (bent by the waves, dimmed by the depth seen through it), faded at the banks, foam on top. It blends over the frame (premultiplied); dynamic refraction adds the waves' bend of it from a copy of the frame.
// One tap of a Reach water ripple's height and foam from the 2D array pattern texture (water_ripple_pixl_0).
float2 H3WaterRippleEval( Texture2DArray pat, float layers, float2 uv, float slice, float amp, float pendPhase, float pendRepeat, float foamW, float foamOut, float foamFade )
{
	float f = frac( slice ) * layers;
	float l0 = floor( f );
	float l1 = l0 + 1 >= layers ? 0 : l0 + 1;
	float4 s = lerp( pat.SampleLevel( g_sBilinearClamp, float3( uv, l0 ), 0 ), pat.SampleLevel( g_sBilinearClamp, float3( uv, l1 ), 0 ), f - l0 );
	float h = ( s.r - 0.5 ) * amp;
	float r = length( uv * 2 - 1 );
	if ( pendPhase > -0.01 )
		h *= cos( pendPhase - r * pendRepeat );
	float foam = foamW > 0.01 ? s.a * foamW * saturate( ( foamOut - r ) / max( foamFade, 0.001 ) ) : 0;
	return float2( h, foam );
}

// Accumulates world-space wave slopes and foam from active rwrd water ripples at a water pixel.
void H3WaterRipples( float2 worldXY, float3 tangentWs, float3 binormalWs, out float2 rippleSlope, out float rippleFoam )
{
	rippleSlope = 0;
	rippleFoam = 0;
	int count = min( (int)round( g_flWaterRippleCount ), 32 );
	if ( count <= 0 || g_flWaterRippleTable < 0 || g_flWaterRipplePattern < 0 )
		return;

	Texture2D table = Bindless::GetTexture2D( (int)round( g_flWaterRippleTable ) );
	Texture2DArray pat = Bindless::GetTexture2DArray( (int)round( g_flWaterRipplePattern ) );
	float width, height, layers;
	pat.GetDimensions( width, height, layers );

	[loop]
	for ( int k = 0; k < count; k++ )
	{
		float4 r0 = table.Load( int3( k, 0, 0 ) );
		float2 rel = ( worldXY - r0.xy ) / max( r0.z, 1e-4 );
		if ( abs( rel.x ) >= 1 || abs( rel.y ) >= 1 )
			continue;

		float4 r1 = table.Load( int3( k, 1, 0 ) );
		float4 r2 = table.Load( int3( k, 2, 0 ) );
		float2 ruv = rel * 0.5 + 0.5;
		float edge = saturate( ( 1.0 - max( abs( rel.x ), abs( rel.y ) ) ) * 8.0 );

		float2 c = H3WaterRippleEval( pat, layers, ruv, r1.x, r0.w, r1.y, r1.z, r1.w, r2.x, r2.y );
		if ( abs( r0.w ) > 1e-4 )
		{
			const float du = 0.015;
			float hx = H3WaterRippleEval( pat, layers, saturate( ruv + float2( du, 0 ) ), r1.x, r0.w, r1.y, r1.z, 0, 0, 1 ).x;
			float hy = H3WaterRippleEval( pat, layers, saturate( ruv + float2( 0, du ) ), r1.x, r0.w, r1.y, r1.z, 0, 0, 1 ).x;
			float2 grad = float2( hx - c.x, hy - c.x ) * ( 3.0 * edge );
			rippleSlope += float2( dot( grad, tangentWs.xy ), dot( grad, -binormalWs.xy ) );
		}
		rippleFoam = max( rippleFoam, c.y * edge );
	}
}

float4 H3Water( PixelInput i, float2 uv, float3 tangentWs, float3 binormalWs, float3 vertexNormal, float3 viewWs, float3 fogExtinction, float3 fogInscatter )
{
	bool reach = g_vWaterReach.x > 0.5;
	float3 positionWs = i.vPositionWithOffsetWs.xyz + g_vHighPrecisionLightingOffsetWs.xyz;
	float distance = length( g_vCameraPositionWs - positionWs ) / g_flWorldScale;
	float damping = max( distance / max( g_flWaterDamping, 1e-3 ), 1 );

	// The water's per-vertex parameters (Sh3: depth, global shape texture coordinate, displacement scale), unless Sh3 holds per-vertex light.
	int lmMode = (int)round( g_flLightingMode );
	bool hasParameters = i.vSh3.w > 0 && lmMode != 2 && lmMode != 6;
	float2 globalUv = i.vSh3.yz;

	// Wave slopes: Reach sums unweighted main/aux/detail slopes times slope_scaler (or two bump maps for waveshape bump) without distance damping; Halo 3 weights by sqrt(shape * height) and damps with distance.
	float2 slope = 0;
	float2 disturbance = 0;
	float autoCrest = 0;
	if ( reach )
	{
		if ( g_flWaveSlopeArray >= 0 && g_vWaterHeights.w > 0.5 )
		{
			Texture2DArray waves = Bindless::GetTexture2DArray( (int)round( g_flWaveSlopeArray ) );
			float warp = frac( g_flTime / max( g_vWaterWave.w, 0.01 ) );
			float2 mainOffset = H3Scrolled( g_vWaveDisplacementXform, g_vWaveDisplacementScroll );
			float2 mainUv = uv * g_vWaveDisplacementXform.xy + mainOffset;
			float2 auxUv = uv * g_vWaveSlopeXform.xy + H3Scrolled( g_vWaveSlopeXform, g_vWaveSlopeScroll );
			float2 main = H3WaveSlope( waves, mainUv, warp );
			float2 aux = H3WaveSlope( waves, auxUv, g_flTime / max( g_vWaterDetail.w, 0.01 ) );
			autoCrest = max( 1 - abs( main.x ) - abs( main.y ), 1 - abs( aux.x ) - abs( aux.y ) );
			float2 sum = main + aux;
			if ( g_vWaterDetail.z > 0 )
			{
				float2 detailUv = uv * ( g_vWaveDisplacementXform.xy * g_vWaterDetail.xy ) + mainOffset;
				sum += H3WaveSlope( waves, detailUv, warp * g_vWaterHeights.z ) * g_vWaterDetail.z;
			}
			slope = sum * g_vWaterReach.y;
			disturbance = slope;
		}
		else
		{
			float3 b1 = normalize( H3BumpNormal( SAMPLE( BumpMap, uv ), g_flBumpMapUnsigned ) );
			float3 b2 = normalize( H3BumpNormal( SAMPLE( BumpDetailMap, uv ), g_flBumpDetailMapUnsigned ) );
			slope = ( ( b1.xy + b2.xy ) / max( b1.z, 0.01 ) ) * g_vWaterReach.y;
			disturbance = slope;
		}
	}
	else if ( g_flWaveSlopeArray >= 0 )
	{
		Texture2DArray waves = Bindless::GetTexture2DArray( (int)round( g_flWaveSlopeArray ) );
		float warp = frac( g_flTime / max( g_vWaterWave.w, 0.01 ) );
		float shape = hasParameters ? H3GlobalShape( i.vSh3, damping ).x : 1;
		float mainWeight = g_vWaterHeights.w * sqrt( shape * g_vWaterHeights.x );
		float auxWeight = g_vWaterHeights.w * sqrt( shape * g_vWaterHeights.y );

		float2 mainUv = uv * g_vWaveDisplacementXform.xy + g_vWaveDisplacementXform.zw;
		float2 auxUv = uv * g_vWaveSlopeXform.xy + H3Scrolled( g_vWaveSlopeXform, g_vWaveSlopeScroll );
		float2 detailUv = uv * g_vWaveDisplacementXform.xy * g_vWaterDetail.xy + g_vWaveDisplacementXform.zw;
		float2 range = g_vWaterWave.xy;
		float2 main = H3WaveSlope( waves, mainUv, warp ) * range - range * 0.5;
		float2 aux = H3WaveSlope( waves, auxUv, g_flTime / max( g_vWaterDetail.w, 0.01 ) ) * range - range * 0.5;
		float2 detail = H3WaveSlope( waves, detailUv, warp * g_vWaterHeights.z ) * range - range * 0.5;
		float2 rest = aux * auxWeight + detail * g_vWaterDetail.z;
		slope = ( main * mainWeight + rest ) / damping;
		disturbance = main * max( g_vWaterRefract.y, mainWeight ) + rest;
	}
	else
	{
		float3 b = H3BumpNormal( SAMPLE( BumpMap, uv ) );
		slope = float2( b.x, -b.y ) / max( b.z, 0.1 );
		disturbance = slope;
	}

	float2 rippleSlope;
	float rippleFoam;
	H3WaterRipples( positionWs.xy / g_flWorldScale, tangentWs, binormalWs, rippleSlope, rippleFoam );
	slope += rippleSlope;
	disturbance += rippleSlope;

	// MCC's water: the normal is slope.x along the tangent, -slope.y along the binormal (its vertex shader negates the binormal), plus the vertex normal.
	float3 nt = normalize( float3( slope.x, -slope.y, 1 ) );
	float3 n = normalize( nt.x * tangentWs + nt.y * binormalWs + nt.z * vertexNormal );
	// Under water MCC's fresnel faces the normal down, toward the camera; the reflection is the same either way.
	bool underwater = g_vCameraUnderwater.x > 0.5;
	float nv = saturate( dot( underwater ? -n : n, viewWs ) );

	// Lightmap: Halo 3 clamps its first SH pair to 0..1; Reach decodes dual-vMF lobe + analytic visibility unclamped.
	float3 lightmap = 1;
	if ( lmMode == 1 && g_flLightprobeArray >= 0 )
		lightmap = saturate( H3DecodePair( Bindless::GetTexture2DArray( (int)round( g_flLightprobeArray ) ), i.vTextureCoords.zw, 0, g_vLightmapScales.x ) );
	else if ( lmMode == 2 )
		lightmap = saturate( i.vSh0.xyz );
	else if ( lmMode == 8 && g_flLightprobeArray >= 0 && g_flIntensityArray >= 0 )
	{
		float2 d = Bindless::GetTexture2D( (int)round( g_flIntensityArray ) ).SampleLevel( g_sLightmap, i.vTextureCoords.zw, 0 ).xy;
		Texture2DArray t = Bindless::GetTexture2DArray( (int)round( g_flLightprobeArray ) );
		float3 s0 = t.SampleLevel( g_sLightmap, float3( i.vTextureCoords.zw, 0 ), 0 ).rgb;
		float3 s1 = t.SampleLevel( g_sLightmap, float3( i.vTextureCoords.zw, 1 ), 0 ).rgb;
		lightmap = max( ( s0 + 2 * s1 - 1 ) * g_vLightmapScales.x * exp2( -9.000001 * d.x ) + d.y, 0 );
	}
	else if ( lmMode == 6 )
		lightmap = max( i.vSh1.xyz + i.vSh3.x, 0 );

	float fresnel;
	float3 reflection;
	if ( reach )
	{
		float3 nRefl = lerp( float3( 0, 0, 1 ), n, g_vWaterReachFresnel.y );
		float3 r = reflect( -viewWs, nRefl );
		float fd = saturate( g_vWaterReachFresnel.x - nv );
		fresnel = saturate( fd * fd * g_vWaterFresnel.x );
		int reflMode = (int)round( g_vWaterReach.z );
		reflection = 0;
		if ( reflMode > 0 && g_flHasEnvMap > 0.5 )
		{
			float4 env = H3SampleEnvRawAuto( float3( r.x, -r.y, r.z ) );
			float3 lit = saturate( lightmap - g_vWaterReflection.y );
			float sunspot = min( g_vWaterReflection.x, env.a ) + saturate( env.a - g_vWaterReflection.x ) * dot( lit, lit );
			float3 envRgb = reflMode == 2 ? env.rgb * env.rgb * 64.0 : env.rgb * 256.0;
			reflection = envRgb * sunspot * g_vWaterFresnel.y;
		}
	}
	else
	{
		float3 r = 2 * dot( viewWs, n ) * n - viewWs;
		// MCC's water reflects into the upper half only (|z|): steep waves seen at a grazing angle would otherwise reflect the cube's dark lower half.
		r.z = abs( r.z );
		// MCC's water: fresnel f0 + (1 - f0) (1 - n.v)^2.5; the cube's colour times min(sunspot_cut, alpha) plus, where its alpha passes the cut (the sun), how far the light is past shadow_intensity_mark, all times reflection_coefficient.
		fresnel = g_vWaterFresnel.x + ( 1 - g_vWaterFresnel.x ) * pow( 1 - nv, 2.5 );
		if ( g_flHasEnvMap > 0.5 )
		{
			float4 env = H3SampleEnvRawAuto( r );
			float3 lit = saturate( lightmap - g_vWaterReflection.y );
			reflection = env.rgb * ( min( g_vWaterReflection.x, env.a ) + saturate( env.a - g_vWaterReflection.x ) * dot( lit, lit ) ) * g_vWaterFresnel.y;
		}
		else
			reflection = H3ShIrradiance( H3StaticLight( i ), r ) * g_vWaterFresnel.y;
	}

	// The water colour (MCC reads watercolor_texture at the global shape texture coordinate) times watercolor_coefficient, lit; water_diffuse by how much the normal faces up, lit.
	float2 colorUv = reach ? ( hasParameters ? globalUv : uv ) * g_vBaseMapXform.xy + H3Scrolled( g_vBaseMapXform, g_vBaseMapScroll ) : ( hasParameters ? globalUv : uv );
	float3 waterColor = g_vWaterColor.rgb;
	if ( g_flWaterColorTexture > 0.5 )
	{
		waterColor = g_tBaseMap.Sample( reach ? g_sTrilinearWrap : g_sTrilinearClamp, colorUv ).rgb;
		if ( g_flBaseMapSrgb > 0.5 )
			waterColor = GammaToLinearSaturated( waterColor );
	}
	float3 body = waterColor * g_vWaterDiffuse.w * lightmap;
	float3 diffuse = g_vWaterDiffuse.rgb * saturate( n.z ) * lightmap;

	if ( g_bWireframeMode || ToolsVis::WantsToolsVis() )
	{
		H3Surface s;
		s.Albedo = waterColor;
		s.Alpha = 1;
		s.SpecularMask = 1;
		s.Normal = n;
		s.VertexNormal = vertexNormal;
		s.View = viewWs;
		s.Uv = uv;
		s.SunVisibility = 1;
		s.Prt = 1;
		return H3ToolsVis( i, s, nt, lightmap, reflection * fresnel, 0.05, 1, g_tBaseMap );
	}

	float2 pixel = i.vPositionSs.xy;
	float2 screenUv = pixel * g_vInvViewportSize;
	float3 behind = Depth::GetWorldPosition( pixel );
	float3 bend = 0;
	float seen;
	float bank = 1;
	if ( reach )
	{
		if ( g_flWaterBankPaint > 1.5 )
			bank = hasParameters && g_flGlobalShapeTexture >= 0 ? saturate( Bindless::GetTexture2D( (int)round( g_flGlobalShapeTexture ) ).Sample( g_sTrilinearClamp, globalUv ).a ) : 1;
		else if ( g_flWaterBankPaint > 0.5 )
			bank = saturate( g_tBaseMap.Sample( g_sTrilinearWrap, colorUv ).a );

		float depth = Depth::GetNormalized( pixel );
		if ( g_vWaterRefract.z > 0.5 )
		{
			float2 shift = slope * g_vWaterRefract.x * saturate( 2 / max( distance, 0.01 ) ) * bank;
			float2 bentUv = clamp( screenUv + shift, 0.001, 0.999 );
			float2 bentPixel = bentUv * g_vViewportSize;
			float bentDepth = Depth::GetNormalized( bentPixel );
			float3 bentBehind = Depth::GetWorldPosition( bentPixel );
			if ( bentDepth <= 1e-5 || dot( bentBehind - g_vCameraPositionWs, g_vCameraDirWs ) > dot( positionWs - g_vCameraPositionWs, g_vCameraDirWs ) )
			{
				float2 copyScale = g_vFrameBufferCopyInvSizeAndUvScale.zw;
				bend = g_tFrameBufferCopyTexture.SampleLevel( g_sBilinearClamp, bentUv * copyScale, 0 ).rgb - g_tFrameBufferCopyTexture.SampleLevel( g_sBilinearClamp, screenUv * copyScale, 0 ).rgb;
				behind = bentBehind;
				depth = bentDepth;
			}
		}
		// Reach water extinction uses vertical depth only (exp2) times saturate(extinct_distance / distance), scaled by 0.02 underwater.
		seen = depth <= 1e-5 ? ( underwater ? 1 : 0 ) : exp2( min( ( behind.z - positionWs.z ) / g_flWorldScale, 0 ) * g_vWaterColor.w );
		seen *= saturate( g_vWaterRefraction.y / max( distance, 0.01 ) );
		if ( underwater )
			seen *= 0.02;
	}
	else
	{
		// What shows through (MCC's refraction; under water it takes the depth behind as infinitely far, so only the banks show the frame): the frame's pixel moved by the undamped waves (the view direction's y, x times their slope times refraction_texcoord_shift), less where the bed lies within a third of a unit of the surface or the eye is past 2 units, and only onto what lies behind the water.
		// The water blends over the frame and adds how the frame copy changes from this pixel to the moved one: s&box's copy swaps a blurred copy into whatever its quarter-res D16 mask puts in front of the water (far shallow beds), and there both reads are blurred alike, while far away MCC's move is nothing.
		float depth = underwater ? 0 : Depth::GetNormalized( pixel );
		if ( g_vWaterRefract.z > 0.5 )
		{
			float bed = depth <= 1e-5 ? 1e4 : length( behind - positionWs ) / g_flWorldScale;
			float2 shift = viewWs.yx * disturbance * g_vWaterRefract.x * saturate( 3 * bed ) * saturate( 2 / max( distance, 1e-3 ) );
			float2 bentUv = clamp( screenUv + shift, 0.001, 0.999 );
			float2 bentPixel = bentUv * g_vViewportSize;
			float bentDepth = underwater ? 0 : Depth::GetNormalized( bentPixel );
			float3 bentBehind = Depth::GetWorldPosition( bentPixel );
			if ( bentDepth <= 1e-5 || dot( bentBehind - g_vCameraPositionWs, g_vCameraDirWs ) > dot( positionWs - g_vCameraPositionWs, g_vCameraDirWs ) )
			{
				float2 copyScale = g_vFrameBufferCopyInvSizeAndUvScale.zw;
				bend = g_tFrameBufferCopyTexture.SampleLevel( g_sBilinearClamp, bentUv * copyScale, 0 ).rgb - g_tFrameBufferCopyTexture.SampleLevel( g_sBilinearClamp, screenUv * copyScale, 0 ).rgb;
				behind = bentBehind;
				depth = bentDepth;
			}
		}

		// MCC's water: what shows through is exp(-murkiness x the depth seen through), that depth mostly the vertical one (refraction_depth_dominant_ratio), all gone by refraction_extinct_distance from the eye.
		float through = depth <= 1e-5 ? 1e4 : length( behind - positionWs ) / g_flWorldScale;
		float vertical = depth <= 1e-5 ? 1e4 : abs( positionWs.z - behind.z ) / g_flWorldScale;
		seen = saturate( exp( -g_vWaterColor.w * lerp( through, vertical, g_vWaterRefraction.x ) ) );
		seen *= saturate( 1 - distance / max( g_vWaterRefraction.y, 1e-3 ) );

		// The banks: painted in watercolor_texture's alpha (paint), by the water's own depth per vertex as MCC (bankalpha_infuence_depth), else by how far the bed behind lies below the surface.
		if ( g_flWaterBankPaint > 0.5 )
			bank = saturate( g_tBaseMap.Sample( g_sTrilinearClamp, hasParameters ? globalUv : uv ).a );
		else if ( g_vWaterFresnel.z > 0 && hasParameters )
			bank = saturate( i.vSh3.x / g_vWaterFresnel.z );
		else if ( g_vWaterFresnel.z > 0 && depth > 1e-5 )
			bank = saturate( ( positionWs.z - behind.z ) / ( g_vWaterFresnel.z * g_flWorldScale ) );
	}

	// Foam: auto (Halo 3 wave height, Reach slope crest), painted in global_shape_texture's blue, or both; foam_texture x foam_texture_detail, lit.
	float foam = 0;
	float3 foamColor = 0;
	int foamMode = (int)round( g_vWaterFoam.z );
	if ( reach )
	{
		if ( ( foamMode & 1 ) && g_vWaterHeights.w > 0.5 && g_vWaterFoam.x < 1.0 )
		{
			float f = saturate( autoCrest - g_vWaterFoam.x ) / max( saturate( 1.0 - g_vWaterFoam.x ), 1e-6 );
			foam = f > 0 ? pow( f, max( 1.0, g_vWaterFoam.y ) ) : 0;
		}
		if ( ( foamMode & 2 ) && hasParameters && g_flGlobalShapeTexture >= 0 )
		{
			float painted = Bindless::GetTexture2D( (int)round( g_flGlobalShapeTexture ) ).Sample( g_sTrilinearClamp, globalUv ).b;
			foam = max( foam, g_flGlobalShapeSrgb > 0.5 ? GammaToLinearSaturated( painted.xxx ).x : painted );
		}
		foam = max( foam, rippleFoam );
		foam *= g_vWaterReach.w * saturate( 20.0 / max( distance, 0.01 ) );
	}
	else
	{
		if ( foamMode & 1 )
			foam = pow( saturate( ( i.vWaterFoam.x - g_vWaterFoam.x ) / max( saturate( i.vWaterFoam.y - g_vWaterFoam.x ), 1e-6 ) ), g_vWaterFoam.y );
		if ( ( foamMode & 2 ) && hasParameters && g_flGlobalShapeTexture >= 0 )
		{
			float painted = Bindless::GetTexture2D( (int)round( g_flGlobalShapeTexture ) ).Sample( g_sTrilinearClamp, globalUv ).b;
			foam = max( foam, g_flGlobalShapeSrgb > 0.5 ? GammaToLinearSaturated( painted.xxx ).x : painted );
		}
		foam = max( foam, rippleFoam );
	}
	if ( foam > 0.002 )
	{
		float4 a = g_tDetailMap.Sample( g_sTrilinearWrap, uv * g_vDetailMapXform.xy + H3Scrolled( g_vDetailMapXform, g_vDetailMapScroll ) );
		float4 b = g_tDetailMap2.Sample( g_sTrilinearWrap, uv * g_vDetailMap2Xform.xy + H3Scrolled( g_vDetailMap2Xform, g_vDetailMap2Scroll ) );
		if ( g_flDetailMapSrgb > 0.5 ) a.rgb = GammaToLinearSaturated( a.rgb );
		if ( g_flDetailMap2Srgb > 0.5 ) b.rgb = GammaToLinearSaturated( b.rgb );
		foamColor = a.rgb * b.rgb * lightmap;
		foam = reach ? saturate( foam * a.a * b.a ) : foam * a.a * b.a;
	}

	// As MCC composes it (the scene left out, it's the frame behind): the body over what shows through, the reflection by fresnel, plus the diffuse, the scene again toward the banks, the foam on top; shown is how much of the scene is left in it. Fog falls on the rest. Premultiplied, plus the refraction's bend of what shows.
	float3 color = body * ( 1 - seen );
	float shown = seen;
	color = lerp( color, reflection, fresnel );
	shown *= 1 - fresnel;
	color += diffuse;
	color *= bank;
	shown = shown * bank + 1 - bank;
	color = lerp( color, foamColor, foam );
	shown *= 1 - foam;
	color = color * fogExtinction + fogInscatter * ( 1 - shown );

	float alpha = saturate( 1 - shown );
	float3 premultiplied = H3FinishColor( color / max( alpha, 1e-3 ) ) * alpha + shown * bend;

	// Under water MCC fogs the surface as its underwater pass fogged the frame: fog + 0.5 e^(-murkiness x distance) (colour - fog), here on the blend (the frame's part keeps its share).
	if ( underwater && g_vCameraUnderwater.y > 0.5 )
	{
		float k = 0.5 * saturate( exp( -g_vCameraUnderwater.z * distance ) );
		return float4( g_vUnderwaterFogColor * ( 1 - k ) + premultiplied * k, 1 - k * shown );
	}
	return float4( premultiplied, alpha );
}
#endif

#if ( S_ALPHA_TEST || HALO3_TRANSPARENT ) && !HALO3_TERRAIN
// Decorators (g_flAlphaTest 2) test their alpha times the distance fade against g_flDecoratorCutoff (0.3 Halo 3, 0.5 Reach), with or without a fade (Zanzibar's kelp has none); everything else against 0.5. Decals (F_ALPHA_TEST too) drop what falls outside their uv.
void H3AlphaClip( PixelInput i, float2 uv, float2 rawUv )
{
	if ( g_flAlphaTest > 0.5 )
	{
		if ( g_vDecoratorFade.y > g_vDecoratorFade.x )
			clip( SAMPLE( AlphaTestMap, uv ).a * i.vSh3.w - g_flDecoratorCutoff );
		else
			clip( SAMPLE( AlphaTestMap, uv ).a - ( g_flAlphaTest > 1.5 ? g_flDecoratorCutoff : 0.5 ) );
	}

	if ( g_flDecalKill > 0.5 && g_flDecalAlbedoUv1 < 0.5 && ( any( rawUv < 0 ) || any( rawUv > 1 ) ) )
		discard;
}
#endif

// Depth passes (prepasses, shadows) decide coverage only: a material that doesn't clip does no pixel work there and keeps early depth, so the lit shader runs once per pixel, in forward (running it in the prepass cost Guardian 25 ms a frame).
float4 H3DepthPs( PixelInput i )
{
	#if HALO3_WATER
		discard;
	#elif ( S_ALPHA_TEST || HALO3_TRANSPARENT ) && !HALO3_TERRAIN
		float2 rawUv = i.vTextureCoords.xy;
		float2 uv = rawUv;
		if ( g_flParallaxMode > 0.5 )
		{
			float3 viewWs = normalize( g_vCameraPositionWs - ( i.vPositionWithOffsetWs.xyz + g_vHighPrecisionLightingOffsetWs.xyz ) );
			float3 viewTs = normalize( float3( dot( viewWs, normalize( i.vTangentUWs ) ), dot( viewWs, normalize( i.vTangentVWs ) ), dot( viewWs, normalize( i.vNormalWs ) ) ) );
			uv = H3ParallaxUv( uv, viewTs );
		}
		H3AlphaClip( i, uv, rawUv );
	#endif
	return float4( 0, 0, 0, 1 );
}

// The colour as the material's own blend mode takes it (MainPs premultiplies it for the shared pipeline).
float4 H3MainPs( PixelInput i )
{
	#if S_MODE_DEPTH
	return H3DepthPs( i );
	#else

	H3LoadObject( i.vVertexColor );

	// MCC culls the water's back faces, and its front faces with the camera under water.
	#if HALO3_WATER
		if ( i.face == ( g_vCameraUnderwater.x > 0.5 ) )
			discard;
	#endif

	float3 vertexNormal = normalize( i.vNormalWs );
	float3 tangentWs = normalize( i.vTangentUWs );
	float3 binormalWs = normalize( i.vTangentVWs );
	float3 viewWs = normalize( g_vCameraPositionWs - ( i.vPositionWithOffsetWs.xyz + g_vHighPrecisionLightingOffsetWs.xyz ) );
	float2 uv = i.vTextureCoords.xy;

	H3Surface s;
	s.VertexNormal = vertexNormal;
	s.View = viewWs;
	s.SunVisibility = 1;
	s.Prt = 1;

	float3 fogExtinction;
	float3 fogInscatter = H3Atmosphere( i.vPositionWithOffsetWs.xyz + g_vHighPrecisionLightingOffsetWs.xyz, fogExtinction );

	#if HALO3_TERRAIN
		// Up to four materials by the blend map's channels (morph); off materials take no weight.
		float4 w = SAMPLE( BlendMap, uv ) * ( g_vTerrainMaterials > 0.5 );
		w /= max( dot( w, 1 ), 1e-4 );
		float4 albedo = 0;
		float3 nt = 0;
		// A material without weight here adds nothing (its weight times finite texels), so only the weighted ones are sampled: most pixels blend one or two. The uv's derivatives are taken before the branches, which differ across a quad.
		float2 uvDdx = ddx( uv ), uvDdy = ddy( uv );
		if ( w.x > 0.0 )
			H3TerrainLayer( albedo, nt, w.x, SAMPLE_GRAD( BaseMap0, uv, uvDdx, uvDdy ), SAMPLE_GRAD( DetailMap0, uv, uvDdx, uvDdy ), SAMPLE_GRAD( BumpMap0, uv, uvDdx, uvDdy ), SAMPLE_GRAD( DetailBump0, uv, uvDdx, uvDdy ), float2( g_flBumpMap0Unsigned, g_flDetailBump0Unsigned ) );
		if ( w.y > 0.0 )
			H3TerrainLayer( albedo, nt, w.y, SAMPLE_GRAD( BaseMap1, uv, uvDdx, uvDdy ), SAMPLE_GRAD( DetailMap1, uv, uvDdx, uvDdy ), SAMPLE_GRAD( BumpMap1, uv, uvDdx, uvDdy ), SAMPLE_GRAD( DetailBump1, uv, uvDdx, uvDdy ), float2( g_flBumpMap1Unsigned, g_flDetailBump1Unsigned ) );
		if ( w.z > 0.0 )
			H3TerrainLayer( albedo, nt, w.z, SAMPLE_GRAD( BaseMap2, uv, uvDdx, uvDdy ), SAMPLE_GRAD( DetailMap2, uv, uvDdx, uvDdy ), SAMPLE_GRAD( BumpMap2, uv, uvDdx, uvDdy ), SAMPLE_GRAD( DetailBump2, uv, uvDdx, uvDdy ), float2( g_flBumpMap2Unsigned, g_flDetailBump2Unsigned ) );
		if ( w.w > 0.0 )
			H3TerrainLayer( albedo, nt, w.w, SAMPLE_GRAD( BaseMap3, uv, uvDdx, uvDdy ), SAMPLE_GRAD( DetailMap3, uv, uvDdx, uvDdy ), SAMPLE_GRAD( BumpMap3, uv, uvDdx, uvDdy ), SAMPLE_GRAD( DetailBump3, uv, uvDdx, uvDdy ), float2( g_flBumpMap3Unsigned, g_flDetailBump3Unsigned ) );
		albedo.rgb *= g_vGlobalAlbedoTint * H3DecalAlbedo( i.vDecalTexCoords, i.vDecalTexCoord2 );
		nt = normalize( nt );
		s.Albedo = albedo.rgb;
		s.Alpha = 1;
		s.SpecularMask = albedo.a;
		s.Normal = normalize( nt.x * tangentWs + nt.y * binormalWs + nt.z * vertexNormal );
		s.Uv = uv;

		if ( g_flShadowDebug > 13.5 )
			return H3FogDebug( i, fogExtinction );
		Halo3Light light = H3StaticLight( i );
		s.SunVisibility = H3SunVisibility( i.vPositionWithOffsetWs.xyz + g_vHighPrecisionLightingOffsetWs.xyz, vertexNormal, light, true );
		float3 diffuse = H3DiffuseLight( light, s.Normal ) * dot( w, g_vTerrainDiffuse );
		float shadow = H3SunShadowFactor( light, s.Normal, s.SunVisibility );
		// Specular as MCC's terrain static_per_pixel: the specular materials' power, steepness and tint averaged by weight; a normalised phong lobe for the dominant light, the full SH toward the reflection as the area term and as the environment map's brightness, all tinted from the specular tint toward white by (1 - N.V)^steepness.
		float4 ws = w * ( g_vTerrainMaterials > 1.5 );
		float wsum = max( dot( ws, 1 ), 0 );
		float4 sw = ws * g_vTerrainSpecular;
		float power = ( dot( ws, g_vTerrainPower ) + 0.001 ) / max( wsum + 0.001, 0.001 );
		float steepness = ( dot( ws, g_vTerrainFresnel ) + 0.005 ) / max( wsum + 0.001, 0.001 );
		float3 tint = ws.x * g_vTerrainTint0 * ( 1 - g_vTerrainTintBlend.x ) + ws.y * g_vTerrainTint1 * ( 1 - g_vTerrainTintBlend.y ) + ws.z * g_vTerrainTint2 * ( 1 - g_vTerrainTintBlend.z ) + ws.w * g_vTerrainTint3 * ( 1 - g_vTerrainTintBlend.w );
		tint += dot( ws, g_vTerrainTintBlend ) * ( s.Albedo - tint );
		float nv = dot( s.View, s.Normal );
		tint = lerp( tint, 1, pow( 1 - saturate( nv ), steepness ) );

		float3 r = 2 * nv * s.Normal - s.View;
		float3 shC0 = light.C0 + 0.282095 * light.Intensity;
		float3 shift = 0.488602 * light.Direction;
		float3 shL1 = float3( dot( r, light.L1r - shift * light.Intensity.r ), dot( r, light.L1g - shift * light.Intensity.g ), dot( r, light.L1b - shift * light.Intensity.b ) );
		// Reach's terrain reads the diffuse table toward the reflection instead, / pi.
		float3 area = light.Vmf > 0.5 ? max( H3VmfIrradiance( light, r ) / HaloPi, 0 ) : max( 0.282095 * shC0 - 0.325735 * shL1, 0 );
		float nl = dot( s.Normal, light.SunDirection );
		float3 dominant = nv > 0 && nl > 0 ? light.SunIntensity * pow( saturate( dot( r, light.SunDirection ) ), power ) * ( power + 1 ) * 0.159155 : 0;

		// Environment map (dynamic: the cluster's baked cube as rgb x a x 256 at the level the roughness or the reflection's footprint picks; per_pixel: the shader's own cube) times the area radiance, env tint and the materials' environment contribution.
		float3 env = 0;
		if ( g_flEnvMode > 0.5 && ( g_flHasEnvMap > 0.5 || g_flHasObjectEnvMap > 0.5 ) )
		{
			float3 dir = float3( r.x, -r.y, r.z );
			float3 cube;
			if ( g_flEnvMode < 1.5 )
				cube = H3SampleEnvAuto( dir );
			else
			{
				float footprint = max( length( ddx( r ) ), length( ddy( r ) ) );
				float lod = max( sqrt( footprint ) * 6 - 0.6, max( 1.01 - 0.005 * power, 0.01 ) * g_flEnvRoughnessScale * 4 );
				float4 raw = H3SampleEnvRaw( dir, lod );
				cube = raw.rgb * raw.a * 256;
			}
			env = area * cube * g_vEnvTint * dot( sw, g_vTerrainEnv );
		}
		float ao = HaloAmbientOcclusion( i.vPositionSs );
		float3 diffuseAo = HaloDiffuseAmbientOcclusion( ao, s.Albedo );
		float3 specular = ( dominant * dot( sw, g_vTerrainAnalytical ) + area * dot( sw, g_vTerrainArea ) + env ) * tint * s.SpecularMask;
		g_vDebugSpecular = specular * ao;
		g_vDebugEnv = env * tint * s.SpecularMask * ao;
		float3 color = ( diffuse * diffuseAo * s.Albedo + specular * ao ) * shadow;
		// Lights take the dominant light's phong lobe (MCC's terrain dynamic_light), only where the surface faces the light and the eye.
		H3LightSpecular lightSpec = (H3LightSpecular)0;
		lightSpec.Model = wsum > 0 ? 2 : 0;
		lightSpec.Scale = tint * s.SpecularMask * dot( sw, g_vTerrainAnalytical );
		lightSpec.Power = power;
		lightSpec.FrontOnly = true;
		color += H3DynamicLights( s, i.vPositionWithOffsetWs.xyz + g_vHighPrecisionLightingOffsetWs.xyz, i.vPositionSs, dot( w, g_vTerrainDiffuse ), lightSpec );
		if ( g_vTerrainMaterials.y > 2.5 )
			color += w.y * H3SelfIllumination( uv, s.Albedo );
		color = H3ApplyReachWetness( color, s, light, i.vPositionWithOffsetWs.xyz + g_vHighPrecisionLightingOffsetWs.xyz, i.vSh3.z );

		// The view modes: the roughness from the materials' phong powers as two_lobe_phong's.
		if ( g_bWireframeMode || ToolsVis::WantsToolsVis() )
			return H3ToolsVis( i, s, nt, diffuse * diffuseAo * shadow, specular * ao * shadow, dot( w, max( 1.01 - 0.005 * g_vTerrainPower, 0.01 ) ), 1, g_tBaseMap0, ao );
		return float4( H3FinishColor( color * fogExtinction + fogInscatter ), 1 );
	#else
		// Parallax (simple height map or Reach decal sphere): shift uv along the tangent-space view.
		float2 rawUv = uv;
		float3 viewTs = normalize( float3( dot( viewWs, tangentWs ), dot( viewWs, binormalWs ), dot( viewWs, vertexNormal ) ) );
		if ( g_flParallaxMode > 0.5 )
			uv = H3ParallaxUv( uv, viewTs );

		#if HALO3_WATER
			return H3Water( i, uv, tangentWs, binormalWs, vertexNormal, viewWs, fogExtinction, fogInscatter );
		#endif

		#if ( S_ALPHA_TEST || HALO3_TRANSPARENT ) && !H3_FORWARD_EQUAL
			H3AlphaClip( i, uv, rawUv );
		#endif

		// Albedo mode 12 is Reach's fur, stepped along the tangent-space view.
		float4 albedo = (int)round( g_flAlbedoMode ) == 12
			? H3FurAlbedo( uv, viewTs )
			: H3Albedo( uv, viewWs, vertexNormal );

		// Bump (bump_mapping): 0 off, 1 standard, 2 detail (detail_unorm, detail_masked alike, masked by the mask's red), 4 detail_blend and 5 three_detail_blend (Reach: the detail normals blended by the base map's alpha times blend_alpha, added unscaled), 6 Reach mux's chosen bump layer.
		float3 nt = float3( 0, 0, 1 );
		int bumpMode = (int)round( g_flBumpMode );
		if ( bumpMode == 6 )
			nt = H3MuxBump( uv );
		else if ( bumpMode >= 1 )
			nt = H3BumpNormal( SAMPLE( BumpMap, uv ), g_flBumpMapUnsigned );
		if ( bumpMode == 2 || bumpMode == 3 )
		{
			float mask = bumpMode == 3 ? SAMPLE( BumpDetailMaskMap, uv ).r : 1;
			nt.xy += H3BumpNormal( SAMPLE( BumpDetailMap, uv ), g_flBumpDetailMapUnsigned ).xy * g_flBumpDetailCoefficient * mask;
		}
		else if ( bumpMode == 4 || bumpMode == 5 )
		{
			float blend = saturate( SAMPLE( BaseMap, uv ).a * g_flBlendAlpha );
			float2 d1 = H3BumpNormal( SAMPLE( BumpDetailMap, uv ), g_flBumpDetailMapUnsigned ).xy;
			float2 d2 = H3BumpNormal( SAMPLE( BumpDetailMap2, uv ), g_flBumpDetailMap2Unsigned ).xy;
			float2 detail = bumpMode == 4 ? lerp( d1, d2, blend )
				: lerp( lerp( d1, d2, saturate( 2 * blend ) ), H3BumpNormal( SAMPLE( BumpDetailMap3, uv ), g_flBumpDetailMap3Unsigned ).xy, saturate( 2 * blend - 1 ) );
			nt.xy += detail;
		}
		nt = normalize( nt );
		// Reach decal interior mapping (floor, hole, box) and unshifted alpha mask override.
		float decalMaskAlpha = g_flDecalAlphaMask > 0.5 ? SAMPLE( AlphaMaskMap, rawUv ).a : albedo.a;
		if ( g_flDecalInteriorMode > 0.5 )
		{
			H3DecalInterior( rawUv, viewTs, decalMaskAlpha, albedo.rgb, nt );
			albedo.a = min( decalMaskAlpha * 2.0, 1.0 );
		}
		else if ( g_flDecalAlphaMask > 0.5 )
		{
			albedo.a = decalMaskAlpha;
		}
		s.Normal = normalize( nt.x * tangentWs + nt.y * binormalWs + nt.z * vertexNormal );
		s.Albedo = max( albedo.rgb, 0 ) * H3DecalAlbedo( g_flDecalAlbedoUv1 > 0.5 ? float4( i.vTextureCoords.zw, 0, 0 ) : i.vDecalTexCoords, i.vDecalTexCoord2 );
		s.Alpha = saturate( albedo.a );
		s.Uv = uv;

		// Specular mask: 0 none (1), 1 from diffuse (albedo alpha), 2 from texture (alpha), 3 from colour texture (rgb luminance), 4 texture alpha times albedo alpha (Reach's specular_mask_mult_diffuse).
		int maskMode = (int)round( g_flSpecularMaskMode );
		s.SpecularMask = maskMode == 1 ? s.Alpha : maskMode == 2 ? SAMPLE( SpecularMaskTexture, uv ).a : maskMode == 3 ? dot( SAMPLE( SpecularMaskTexture, uv ).rgb, LumaWeights ) : maskMode == 4 ? s.Alpha * SAMPLE( SpecularMaskTexture, uv ).a : 1;

		#if HALO3_BLEND == 2 || HALO3_BLEND == 3
			// Multiply blends multiply the frame by the albedo itself; in the view modes and wireframe by one, so what's under them shows.
			if ( g_bWireframeMode || ToolsVis::WantsToolsVis() )
			{
				float one = HALO3_BLEND == 3 ? 0.5 : 1;
				return float4( one, one, one, 1 );
			}
			return float4( HALO3_BLEND == 3 ? s.Albedo * 0.5 : s.Albedo, 1 );
		#endif

		Halo3Light light = H3StaticLight( i );
		// A level's baked light already holds its own shadows, so the sun only darkens inside a caster's volume; probe-lit objects and flat lighting take the whole shadow map.
		int lightingMode = (int)round( g_flLightingMode );
		s.SunVisibility = H3SunVisibility( i.vPositionWithOffsetWs.xyz + g_vHighPrecisionLightingOffsetWs.xyz, vertexNormal, light, lightingMode != 3 && lightingMode != 5 && lightingMode != 7 );
		s.Prt = lightingMode == 3 || lightingMode == 7 ? 1 - i.vSh1.w : 1;
		if ( g_flShadowDebug > 13.5 )
			return H3FogDebug( i, fogExtinction );
		if ( g_flShadowDebug > 0.5 )
		{
			float3 pWs = i.vPositionWithOffsetWs.xyz + g_vHighPrecisionLightingOffsetWs.xyz;
			int cascade;
			float raw = SunCascadeVisibility( pWs, vertexNormal, cascade );
			float3 ambientD, sunD;
			H3DiffuseSplit( light, s.Normal, ambientD, sunD );
			float share = dot( LumaWeights, sunD ) / max( dot( LumaWeights, ambientD + sunD ), 1e-5 );
			float v = g_flShadowDebug < 1.5 ? s.SunVisibility : g_flShadowDebug < 2.5 ? raw : g_flShadowDebug < 3.5 ? H3ShadowReach( pWs, cascade ) : share;
			// 5 the cube map sample (rgb x a x 256), 6 the specular mask, 7 the SH radiance toward the reflection (H3PhongAreaRadiance), 8 the albedo: material debugging, through the same attribute.
			if ( g_flShadowDebug > 4.5 )
			{
				float3 r = 2 * dot( s.View, s.Normal ) * s.Normal - s.View;
				#if !HALO3_TERRAIN
				float4 raw4 = H3SampleEnvRaw( float3( r.x, -r.y, r.z ), 0 );
				#else
				float4 raw4 = 0;
				#endif
				float3 f0d = lerp( g_vFresnelColor, s.Albedo, g_flAlbedoBlend );
				float3 areaD;
				H3CookTorrance( s, light, f0d, g_flRoughness, areaD );
				float3 shadeD = H3Shade( s, light );
				float3 c = g_flShadowDebug < 5.5 ? raw4.rgb * raw4.a * 256 : g_flShadowDebug < 6.5 ? s.SpecularMask : g_flShadowDebug < 7.5 ? H3PhongAreaRadiance( light, r ) : g_flShadowDebug < 8.5 ? s.Albedo : g_flShadowDebug < 9.5 ? areaD : g_flShadowDebug < 10.5 ? f0d : g_flShadowDebug < 11.5 ? g_tCookTorranceCc.SampleLevel( g_sLightmap, float2( 0.9, 0.1 ), 0 ).rgb : g_flShadowDebug < 12.5 ? g_vDebugEnv : g_vDebugSpecular;
				return float4( H3FinishColor( c ), 1 );
			}
			return float4( v, v, v, 1 );
		}
		// Skip screen-space ambient occlusion on decorators (grass, weeds, ferns, plants) and foliage:
		// thin intersecting cut-out blades crush depth-reconstructed GTAO to near black.
		float ao = ( g_flAlphaTest > 1.5 || (int)round( g_flMaterialModel ) == 4 ) ? 1.0 : HaloAmbientOcclusion( i.vPositionSs );
		bool useSceneLighting = ( lightingMode == 3 || lightingMode == 7 ) && g_flHasProbe < 0.5 && g_flSceneLook < 0.5 && g_flHdr < 0.5;
		float3 color;
		[branch] if ( useSceneLighting )
		{
			fogExtinction = 1;
			fogInscatter = 0;
			color = H3SceneLighting( i, s, nt, tangentWs, binormalWs );
			color += H3SelfIllumination( uv, s.Albedo, float2( dot( viewWs, tangentWs ), dot( viewWs, binormalWs ) ), 1.0 );
		}
		else
		{
			// material_model none with self_illumination from_diffuse takes its albedo as self-illumination only: MCC's static_per_vertex_color templates add no albedo x vertex colour there (Forge World's ring carries vertex colour 1).
			color = (int)round( g_flLightingMode ) == 4 ? ( (int)round( g_flMaterialModel ) == 5 && (int)round( g_flSelfIllumMode ) == 4 ? 0 : s.Albedo * max( i.vSh0.rgb, 0 ) * HaloDiffuseAmbientOcclusion( ao, s.Albedo ) ) : H3Shade( s, light, ao );
			if ( (int)round( g_flMaterialModel ) != 5 )
				color += H3DynamicLights( s, i.vPositionWithOffsetWs.xyz + g_vHighPrecisionLightingOffsetWs.xyz, i.vPositionSs, g_flDiffuseCoefficient, H3MaterialLightSpecular( s ) );
			color = H3ApplyReachWetness( color, s, light, i.vPositionWithOffsetWs.xyz + g_vHighPrecisionLightingOffsetWs.xyz, i.vSh3.z );
			color += H3SelfIllumination( uv, s.Albedo, float2( dot( viewWs, tangentWs ), dot( viewWs, binormalWs ) ) );
		}

		// Halogram overlay: 1 additive, 2 additive detail, 3 multiply, 4 multiply and additive detail.
		int overlay = (int)round( g_flOverlayMode );
		if ( overlay > 0 )
		{
			float3 o = SAMPLE( OverlayMap, uv ).rgb * g_vOverlayTint * g_flOverlayIntensity;
			if ( overlay == 2 || overlay == 4 )
				o *= SAMPLE( OverlayDetailMap, uv ).rgb * DetailMultiplier;
			color = overlay == 3 ? color * o : color + o;
		}

		// Halogram edge fade: tint between centre and edge by facing.
		float opacity = s.Alpha;

		// Glass: the fresnel curve joins the opacity; Reach's glass takes its alpha blend source's.
		if ( (int)round( g_flMaterialModel ) == 6 )
			opacity = saturate( s.Alpha + H3GlassFresnel( dot( viewWs, s.Normal ) ) );
		else if ( (int)round( g_flMaterialModel ) == 9 )
			opacity = H3ReachGlassOpacity( s, uv );
		if ( g_flEdgeFade > 0.5 )
		{
			// |N.V| as MCC's halogram templates: a sheet fades toward its edge tint seen edge on from either side.
			float f = pow( abs( dot( viewWs, s.Normal ) ), max( g_flEdgeFadePower, 0.01 ) );
			color *= lerp( g_vEdgeFadeEdgeTint, g_vEdgeFadeCenterTint, f );
		}

		color *= g_vTint.rgb * g_vTint.a;

		if ( g_bWireframeMode || ToolsVis::WantsToolsVis() )
		{
			float shadow = H3SunShadowFactor( light, s.Normal, s.SunVisibility );
			float3 diffuseAo = HaloDiffuseAmbientOcclusion( ao, s.Albedo );
			float3 diffuse = ( (int)round( g_flLightingMode ) == 4 ? max( i.vSh0.rgb, 0 ) : H3DiffuseLight( light, s.Normal ) * g_flDiffuseCoefficient * shadow ) * diffuseAo;
			return H3ToolsVis( i, s, nt, diffuse, ( g_vDebugSpecular + g_vDebugEnv ) * shadow, g_flDebugRoughness, opacity, g_tBaseMap, ao );
		}

		// Fog: additive light only fades; everything else also gains the inscattered light. Premultiplied blends then scale the whole colour by the opacity, as MCC's templates do after fog and exposure (lockout's _0_0_0_0_0_0_4_5 and Valhalla's glass_wall alike).
		#if H3_SHARED_BLEND
			int blend = (int)round( g_flBlendMode );
			if ( useSceneLighting )
			{
				if ( g_bFogEnabled )
				{
					float3 fogPosWs = i.vPositionWithOffsetWs.xyz + g_vHighPrecisionLightingOffsetWs.xyz;
					if ( blend == 0 )
						color *= Fog::Transmittance( fogPosWs, i.vPositionSs.xy );
					else
						color = Fog::Apply( fogPosWs, i.vPositionSs.xy, color );
				}
				if ( blend == 4 )
					color *= opacity;
				return float4( color, blend == 0 ? 1 : opacity );
			}
			if ( blend == 0 )
				color *= fogExtinction;
			else if ( blend == 4 )
				color = ( color * fogExtinction + fogInscatter ) * opacity;
			else
				color = color * fogExtinction + fogInscatter;
			return float4( H3FinishColor( color ), blend == 0 ? 1 : opacity );
		#else
			if ( useSceneLighting )
			{
				if ( g_bFogEnabled )
				{
					float3 fogPosWs = i.vPositionWithOffsetWs.xyz + g_vHighPrecisionLightingOffsetWs.xyz;
					#if HALO3_BLEND == 0
						color *= Fog::Transmittance( fogPosWs, i.vPositionSs.xy );
					#else
						color = Fog::Apply( fogPosWs, i.vPositionSs.xy, color );
					#endif
				}
				#if HALO3_BLEND == 4
					color *= opacity;
				#endif
				#if HALO3_BLEND == 0
					return float4( color, 1 );
				#elif HALO3_BLEND == 4
					return float4( color, opacity );
				#else
					return float4( color, HALO3_BLEND < 0 ? 1 : opacity );
				#endif
			}
			#if HALO3_BLEND == 0
				color *= fogExtinction;
			#elif HALO3_BLEND == 4
				color = ( color * fogExtinction + fogInscatter ) * opacity;
			#else
				color = color * fogExtinction + fogInscatter;
			#endif
			float3 finished = H3FinishColor( color );

			#if HALO3_BLEND == 0
				return float4( finished, 1 );
			#elif HALO3_BLEND == 4
				return float4( finished, opacity );
			#else
				return float4( finished, HALO3_BLEND < 0 ? 1 : opacity );
			#endif
		#endif
	#endif
	#endif
}

// Pipeline 4 blends ONE, INV_SRC_ALPHA: additive is ( rgb, 0 ), alpha blend ( rgb a, a ), inverse alpha blend ( rgb ( 1 - a ), 1 - a ), premultiplied as it is.
float4 H3SharedBlend( float4 c )
{
	int blend = (int)round( g_flBlendMode );
	if ( blend == 0 )
		return float4( c.rgb, 0 );
	if ( blend == 1 )
		return float4( c.rgb * c.a, c.a );
	if ( blend == 5 )
		return float4( c.rgb * ( 1 - c.a ), 1 - c.a );
	return c;
}

[shader( "pixel" )] float4 MainPs( PixelInput i ) : SV_Target0
{
	#if !HALO3_TRANSPARENT && !HALO3_TERRAIN && !HALO3_FUR
	StaticCombo( S_TWO_SIDED, F_TWO_SIDED, Sys( ALL ) );
	// Transparents clip by their parameters instead (H3AlphaClip), as a clip without depth writes changes no pipeline state; F_ALPHA_TEST still tells Borealis they clip.
	StaticCombo( S_ALPHA_TEST, F_ALPHA_TEST, Sys( ALL ) );
	#endif
	#if !HALO3_FUR
	StaticCombo( S_MODE_DEPTH, 0..1, Sys( ALL ) );
	#endif
	#if HALO3_TRANSPARENT
	StaticCombo( S_BLEND_MODE, F_BLEND_MODE, Sys( ALL ) );
	StaticCombo( S_TRANSLUCENT_MATERIAL, F_TRANSLUCENT, Sys( ALL ) );
	#endif

	#if H3_SHARED_BLEND && !S_MODE_DEPTH
	return H3SharedBlend( H3MainPs( i ) );
	#else
	return H3MainPs( i );
	#endif
}
