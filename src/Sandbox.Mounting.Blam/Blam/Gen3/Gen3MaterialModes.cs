using System;
using System.Collections.Generic;
using Blam.Gen3.Tags;

namespace Blam.Gen3;

// How well the mount's material path draws one render method option.
public enum Gen3MaterialMatch
{
	// The option's own mode, or an option that changes nothing the mount draws.
	Native,

	// The closest mode the shaders have.
	Closest,

	// Not drawn: the category's default stands in.
	Unmapped,
}

// How Gen3 render method options land on the mount's material shaders (halo3_shader and its terrain and water variants), by option name, shared by the materials and the headless surveys.
public static class Gen3MaterialModes
{
	// The builder a definition's render methods go to: standard (Reach's glass, fur and mux with modes of their own), terrain, water or stencil (Reach's fur stencil pre-pass); effect and screen for those drawn by the particle and screen effect paths; null for an unknown definition.
	public static string Builder( string kind ) => kind switch
	{
		"shader" or "foliage" or "halogram" or "custom" or "cortana" or "decal" or "glass" or "fur" or "mux" => "standard",
		"terrain" => "terrain",
		"water" => "water",
		"particle" or "contrail" or "beam" or "light_volume" => "effect",
		"screen" => "screen",
		"fur_stencil" => "stencil",
		_ => null,
	};

	// A category's option as the material path reads it: mux's bump and materials under their shaders\shader names, and glass blended as Reach draws it (its postprocess blend mode is alpha blend on every glass tag).
	public static string Option( ShaderTag tag, string category )
	{
		if ( tag is null )
			return null;
		var option = tag.Option( category );
		if ( option is not null )
			return option;
		return (tag.Kind, category) switch
		{
			("mux", "bump_mapping") => tag.Option( "bump" ) switch { "base_only" or "base_and_detail" => "mux", _ => null },
			("mux", "material_model") => tag.Option( "materials" ),
			("glass", "blend_mode") => "alpha_blend",
			_ => null,
		};
	}

	// halo3_shader's g_flAlphaBlendSource for Reach glass: 1 the albedo's alpha, 2 that joined by the opacity fresnel, 3 the opacity texture's alpha joined by it, 4 its colour, 5 it times the albedo's alpha; 0 for every other definition.
	public static int AlphaBlendSource( ShaderTag tag ) => tag?.Kind != "glass" ? 0 : tag.Option( "alpha_blend_source" ) switch
	{
		"from_albedo_alpha_without_fresnel" => 1,
		"from_albedo_alpha" => 2,
		"from_opacity_map_alpha" => 3,
		"from_opacity_map_rgb" => 4,
		"from_opacity_map_alpha_and_albedo_alpha" => 5,
		_ => 1,
	};

	// halo3_shader's g_flAlbedoMode.
	public static int AlbedoMode( string option ) => option is not null && Albedo.TryGetValue( option, out var m ) ? m.Mode : 0;

	// A definition's albedo mode: mux's options pick a layer of its texture arrays per pixel (13).
	public static int AlbedoMode( ShaderTag tag, string option ) => tag?.Kind == "mux" ? 13 : AlbedoMode( option );

	static readonly Dictionary<string, (int Mode, Gen3MaterialMatch Match)> Albedo = new()
	{
		["default"] = (0, Gen3MaterialMatch.Native),
		["simple"] = (0, Gen3MaterialMatch.Native),
		["detail_blend"] = (1, Gen3MaterialMatch.Native),
		["constant_color"] = (2, Gen3MaterialMatch.Native),
		["two_change_color"] = (3, Gen3MaterialMatch.Native),
		["two_change_color_anim_overlay"] = (3, Gen3MaterialMatch.Native),
		["two_change_color_chameleon"] = (3, Gen3MaterialMatch.Native),
		["two_change_color_tex_overlay"] = (3, Gen3MaterialMatch.Native),
		["four_change_color"] = (4, Gen3MaterialMatch.Native),
		["four_change_color_applying_to_specular"] = (4, Gen3MaterialMatch.Closest),
		["three_detail_blend"] = (5, Gen3MaterialMatch.Native),
		["two_detail_overlay"] = (6, Gen3MaterialMatch.Native),
		["two_detail"] = (7, Gen3MaterialMatch.Native),
		["color_mask"] = (8, Gen3MaterialMatch.Native),
		["color_mask_hard_light"] = (8, Gen3MaterialMatch.Native),
		["two_detail_black_point"] = (9, Gen3MaterialMatch.Native),
		["two_color"] = (10, Gen3MaterialMatch.Native),
		["chameleon"] = (11, Gen3MaterialMatch.Native),
		["chameleon_masked"] = (11, Gen3MaterialMatch.Native),
		["chameleon_albedo_masked"] = (11, Gen3MaterialMatch.Native),
		["map"] = (0, Gen3MaterialMatch.Native),
		["base_only"] = (0, Gen3MaterialMatch.Closest),
		["base_and_detail"] = (0, Gen3MaterialMatch.Native),
		["fur_multilayer"] = (12, Gen3MaterialMatch.Native),
	};

	// Decal albedo options the decal compositor (DecalAlbedo) and the standard path draw.
	static readonly Dictionary<string, Gen3MaterialMatch> DecalAlbedo = new()
	{
		["diffuse_only"] = Gen3MaterialMatch.Native,
		["diffuse_plus_alpha"] = Gen3MaterialMatch.Native,
		["diffuse_plus_alpha_mask"] = Gen3MaterialMatch.Native,
		["palettized"] = Gen3MaterialMatch.Native,
		["palettized_plus_alpha"] = Gen3MaterialMatch.Native,
		["palettized_plus_alpha_mask"] = Gen3MaterialMatch.Native,
		["vector_alpha"] = Gen3MaterialMatch.Native,
		["vector_alpha_drop_shadow"] = Gen3MaterialMatch.Native,
		["change_color"] = Gen3MaterialMatch.Native,
		["patchy_emblem"] = Gen3MaterialMatch.Closest,
	};

	// halo3_shader's g_flBumpMode: 0 off, 1 standard, 2 detail, 3 detail masked, 4 detail blend, 5 three detail blend, 6 mux's bump array layer.
	public static int BumpMode( string option ) => option switch
	{
		"mux" => 6,
		"standard" or "standard_mask" => 1,
		"detail" or "detail_unorm" => 2,
		"detail_masked" or "detail_plus_detail_masked" => 3,
		"detail_blend" => 4,
		"three_detail_blend" => 5,
		"standard_wrinkle" => 1,
		"detail_wrinkle" => 2,
		_ => 0,
	};

	// halo3_shader's g_flSpecularMaskMode: 0 none, 1 from diffuse, 2 from texture, 3 from colour texture, 4 texture times diffuse.
	public static int SpecularMaskMode( string option ) => option switch
	{
		"specular_mask_from_diffuse" => 1,
		"specular_mask_from_texture" => 2,
		"specular_mask_from_color_texture" => 3,
		"specular_mask_mult_diffuse" => 4,
		_ => 0,
	};

	// halo3_shader's g_flMaterialModel: 0 diffuse only, 1 cook_torrance family, 2 two lobe phong, 3 single lobe phong, 4 foliage, 5 none (unlit), 6 glass, 7 organism, 8 Reach fur, 9 Reach glass.
	public static int MaterialModel( string kind, string option )
	{
		if ( kind == "foliage" )
			return 4;
		// Reach's fur and glass definitions light their own way whatever their material_model says (docs/reach/shader-groups.md).
		if ( kind == "fur" )
			return 8;
		if ( kind == "glass" )
			return 9;
		// Halograms have no material model: MCC's halogram templates draw their self-illumination, overlay and edge fade only, no albedo lit by the level (Sandtrap's god ray sheets).
		if ( kind == "halogram" )
			return 5;
		return option switch
		{
			null or "diffuse_only" => 0,
			"two_lobe_phong" or "two_lobe_phong_tint_map" => 2,
			"single_lobe_phong" => 3,
			"foliage" => 4,
			"none" => 5,
			"glass" => 6,
			"organism" => 7,
			_ when option.StartsWith( "cook_torrance", StringComparison.Ordinal ) || option == "car_paint" => 1,
			_ => 0,
		};
	}

	// halo3_shader's g_flEnvMode: 0 none, 1 per pixel, 2 dynamic, 3 flat or other.
	public static int EnvMode( string option ) => option switch
	{
		null or "none" => 0,
		"per_pixel" or "custom_map" => 1,
		"dynamic" => 2,
		_ => 3,
	};

	// halo3_shader's g_flSelfIllumMode; Reach's window_room compiles to zero in shipping templates.
	public static int SelfIllumMode( string option ) => option switch
	{
		null or "off" or "none" or "window_room" => 0,
		"3_channel_self_illum" => 2,
		"plasma" or "plasma_wide_and_sharp_five_change_color" => 3,
		"from_diffuse" => 4,
		"illum_detail" or "illum_detail_world_space_four_cc" => 5,
		"meter" => 6,
		"self_illum_times_diffuse" => 7,
		"simple_with_alpha_mask" => 8,
		"illum_change_color" or "simple_four_change_color" or "change_color" or "change_color_detail" => 9,
		"multilayer_additive" => 10,
		_ => 1,
	};

	// halo3_shader's g_flParallaxMode: 0 off, 1 height map, 2 Reach decal sphere.
	public static int ParallaxMode( string option ) => option switch
	{
		null or "off" => 0,
		"sphere" => 2,
		_ => 1,
	};

	// halo3_shader's g_flDecalInteriorMode: 0 off, 1 floor/simple, 2 hole, 3 box.
	public static int DecalInteriorMode( string option ) => option switch
	{
		"simple" or "floor" => 1,
		"hole" => 2,
		"box" => 3,
		_ => 0,
	};

	// halo3_shader's g_flWetnessMode on Reach: 0 dry/proof, 1 darkening, 2 puddle ripples and sheen.
	public static int WetnessMode( string kind, string option ) => option switch
	{
		"ripples" or "flood" => 2,
		"default" when kind is "shader" or "terrain" or "custom" or "mux" => 1,
		"simple" when kind == "foliage" => 1,
		_ => 0,
	};

	// halo3_shader's g_flOverlayMode.
	public static int OverlayMode( string option ) => option switch
	{
		"additive" => 1,
		"additive_detail" => 2,
		"multiply" => 3,
		"multiply_and_additive_detail" => 4,
		_ => 0,
	};

	// halo3_shader_transparent's blend for a blend_mode option (Gen3Materials.SetBlendMode), -1 for opaque.
	public static int BlendMode( string option ) => option switch
	{
		null or "opaque" => -1,
		"additive" or "add_src_times_srcalpha" or "add_src_times_dstalpha" or "multiply_add" or "maximum" => 0,
		"alpha_blend" => 1,
		"multiply" => 2,
		"double_multiply" => 3,
		"pre_multiplied_alpha" => 4,
		"inv_alpha_blend" => 5,
		_ => 1,
	};

	// Whether the alpha test option clips by the base map's alpha (Reach foliage) rather than an alpha test map.
	public static bool AlphaTestFromAlbedo( string option ) => option == "from_albedo_alpha";

	// Every category of a render method with its chosen option and how the mount draws it.
	public static IEnumerable<(string Category, string Option, Gen3MaterialMatch Match)> Map( ShaderTag tag )
	{
		if ( tag?.Definition is null )
			yield break;
		var builder = Builder( tag.Kind );
		foreach ( var category in tag.Definition.Categories )
		{
			var option = tag.Option( category.Name );
			var match = builder switch
			{
				"standard" => Standard( tag.Kind, category.Name, option ),
				"terrain" => Terrain( category.Name, option ),
				"water" => Water( category.Name, option ),
				"stencil" => Stencil( category.Name, option ),
				_ => Gen3MaterialMatch.Unmapped,
			};
			yield return (category.Name, option, match);
		}
	}

	static Gen3MaterialMatch Standard( string kind, string category, string option ) => category switch
	{
		"albedo" when kind == "decal" => option is not null && DecalAlbedo.TryGetValue( option, out var d ) ? d : Gen3MaterialMatch.Unmapped,
		"albedo" when kind == "mux" => option is "base_only" or "base_and_detail" ? Gen3MaterialMatch.Native : Gen3MaterialMatch.Unmapped,
		// mux's base_and_detail bump has no detail layer here (no map uses it).
		"bump" when kind == "mux" => option switch
		{
			"base_only" => Gen3MaterialMatch.Native,
			"base_and_detail" => Gen3MaterialMatch.Closest,
			_ => Gen3MaterialMatch.Unmapped,
		},
		"albedo" => option is not null && Albedo.TryGetValue( option, out var a ) ? a.Match : Gen3MaterialMatch.Unmapped,
		"bump_mapping" or "bump" => option switch
		{
			"off" or "leave" or "standard" or "standard_mask" or "detail" or "detail_unorm" or "detail_masked" or "detail_plus_detail_masked" or "detail_blend" or "three_detail_blend" or "base_only" or "base_and_detail" => Gen3MaterialMatch.Native,
			"standard_wrinkle" or "detail_wrinkle" => Gen3MaterialMatch.Closest,
			_ => Gen3MaterialMatch.Unmapped,
		},
		"alpha_test" => option is "none" or "off" or "simple" or "on" or "from_texture" or "from_albedo_alpha" ? Gen3MaterialMatch.Native : Gen3MaterialMatch.Unmapped,
		"specular_mask" => option is "no_specular_mask" or "specular_mask_from_diffuse" or "specular_mask_from_texture" or "specular_mask_from_color_texture" or "specular_mask_mult_diffuse" ? Gen3MaterialMatch.Native : Gen3MaterialMatch.Unmapped,
		"material_model" or "materials" when kind == "foliage" => option is "default" or "flat" ? Gen3MaterialMatch.Native : Gen3MaterialMatch.Closest,
		"material_model" or "materials" => option switch
		{
			"diffuse_only" or "two_lobe_phong" or "single_lobe_phong" or "foliage" or "none" or "glass" or "organism" or "cook_torrance" => Gen3MaterialMatch.Native,
			_ when option?.StartsWith( "cook_torrance", StringComparison.Ordinal ) == true => Gen3MaterialMatch.Native,
			"car_paint" or "two_lobe_phong_tint_map" => Gen3MaterialMatch.Closest,
			_ => Gen3MaterialMatch.Unmapped,
		},
		"environment_mapping" => option switch
		{
			"none" or "per_pixel" or "dynamic" or "from_flat_texture" or "custom_map" => Gen3MaterialMatch.Native,
			_ => Gen3MaterialMatch.Unmapped,
		},
		"self_illumination" => option switch
		{
			"off" or "none" or "simple" or "3_channel_self_illum" or "plasma" or "from_diffuse" or "illum_detail" or "meter" or "self_illum_times_diffuse" or "simple_with_alpha_mask" or "multilayer_additive" or "change_color" or "illum_change_color" or "window_room" => Gen3MaterialMatch.Native,
			"change_color_detail" or "simple_four_change_color" or "illum_detail_world_space_four_cc" or "plasma_wide_and_sharp_five_change_color" => Gen3MaterialMatch.Closest,
			_ => Gen3MaterialMatch.Unmapped,
		},
		"blend_mode" => option is "opaque" or "additive" or "add_src_times_srcalpha" or "add_src_times_dstalpha" or "multiply_add" or "maximum" or "alpha_blend" or "multiply" or "double_multiply" or "pre_multiplied_alpha" or "inv_alpha_blend" ? Gen3MaterialMatch.Native : Gen3MaterialMatch.Unmapped,
		"parallax" => option is "off" or "simple" or "interpolated" or "simple_detail" or "sphere" ? Gen3MaterialMatch.Native : Gen3MaterialMatch.Unmapped,
		"interier" => option is "off" or "simple" or "floor" or "hole" or "box" ? Gen3MaterialMatch.Native : Gen3MaterialMatch.Unmapped,
		"overlay" => option is "none" or "additive" or "additive_detail" or "multiply" or "multiply_and_additive_detail" ? Gen3MaterialMatch.Native : Gen3MaterialMatch.Unmapped,
		"edge_fade" => option is "none" or "simple" ? Gen3MaterialMatch.Native : Gen3MaterialMatch.Unmapped,
		"misc" => option is "default" or "first_person_never" or "first_person_sometimes" or "first_person_always" ? Gen3MaterialMatch.Native : Gen3MaterialMatch.Unmapped,
		"alpha_blend_source" when kind == "glass" => option switch
		{
			"from_albedo_alpha_without_fresnel" or "from_albedo_alpha" or "from_opacity_map_alpha" => Gen3MaterialMatch.Native,
			"from_opacity_map_rgb" or "from_opacity_map_alpha_and_albedo_alpha" => Gen3MaterialMatch.Closest,
			_ => Gen3MaterialMatch.Unmapped,
		},
		"alpha_blend_source" => option switch
		{
			"from_albedo_alpha_without_fresnel" => Gen3MaterialMatch.Native,
			"from_albedo_alpha" => Gen3MaterialMatch.Closest,
			_ => Gen3MaterialMatch.Unmapped,
		},
		"render_pass" or "tinting" => Gen3MaterialMatch.Native,
		"specular" => option == "leave" ? Gen3MaterialMatch.Native : Gen3MaterialMatch.Unmapped,
		"blending" => option == "standard" ? Gen3MaterialMatch.Native : Gen3MaterialMatch.Unmapped,
		"warp" when kind == "fur" => option is "none" or "from_texture" ? Gen3MaterialMatch.Native : Gen3MaterialMatch.Unmapped,
		"wetness" => option is "default" or "proof" or "simple" or "ripples" or "flood" ? Gen3MaterialMatch.Native : Gen3MaterialMatch.Unmapped,
		_ => Off( option ),
	};

	static Gen3MaterialMatch Terrain( string category, string option ) => category switch
	{
		"blending" => option == "morph" ? Gen3MaterialMatch.Native : Gen3MaterialMatch.Unmapped,
		"environment_map" => option is "none" or "per_pixel" or "dynamic" ? Gen3MaterialMatch.Native : Gen3MaterialMatch.Unmapped,
		"wetness" => option is "default" or "proof" or "ripples" or "flood" ? Gen3MaterialMatch.Native : Gen3MaterialMatch.Unmapped,
		_ when category.StartsWith( "material_", StringComparison.Ordinal ) => option switch
		{
			"off" or "diffuse_only" or "diffuse_plus_specular" or "diffuse_only_plus_self_illum" or "diffuse_plus_specular_plus_self_illum" => Gen3MaterialMatch.Native,
			_ when option?.StartsWith( "diffuse_only_(", StringComparison.Ordinal ) == true || option?.StartsWith( "diffuse_plus_specular_(", StringComparison.Ordinal ) == true => Gen3MaterialMatch.Native,
			null => Gen3MaterialMatch.Unmapped,
			_ => Gen3MaterialMatch.Closest,
		},
		_ => Off( option ),
	};

	static Gen3MaterialMatch Water( string category, string option ) => category switch
	{
		"waveshape" => option is "default" or "bump" ? Gen3MaterialMatch.Native : Gen3MaterialMatch.Unmapped,
		"watercolor" => option is "pure" or "texture" ? Gen3MaterialMatch.Native : Gen3MaterialMatch.Unmapped,
		"reflection" => option == "static" ? Gen3MaterialMatch.Native : Gen3MaterialMatch.Closest,
		"refraction" => option is "dynamic" or "none" ? Gen3MaterialMatch.Native : Gen3MaterialMatch.Unmapped,
		"bankalpha" => option is "none" or "paint" or "depth" ? Gen3MaterialMatch.Native : Gen3MaterialMatch.Unmapped,
		"global_shape" => option is "none" or "paint" or "depth" ? Gen3MaterialMatch.Native : Gen3MaterialMatch.Unmapped,
		"foam" => option is "none" or "auto" or "paint" or "both" ? Gen3MaterialMatch.Native : Gen3MaterialMatch.Unmapped,
		"appearance" => Gen3MaterialMatch.Native,
		_ => Off( option ),
	};

	static Gen3MaterialMatch Stencil( string category, string option ) => category switch
	{
		"alpha_test" => option is "none" or "off" or "on" ? Gen3MaterialMatch.Native : Gen3MaterialMatch.Unmapped,
		_ => Off( option ),
	};

	// A category the path doesn't read is fine at its neutral option (off, none, default) and not drawn otherwise: wetness, distortion, soft fade, warp, interior mapping...
	static Gen3MaterialMatch Off( string option ) => option is "off" or "none" or "default" or "proof" ? Gen3MaterialMatch.Native : Gen3MaterialMatch.Unmapped;
}
