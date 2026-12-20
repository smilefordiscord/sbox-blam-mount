using Blam;
using Blam.Gen3;
using Blam.Gen3.Tags;

namespace Sandbox.Mounting.Blam.Gen3;

// How a piece of geometry gets its static lighting, which picks the material's lighting path.
enum Gen3Lighting
{
	// The BSP's SH lightmap arrays, at the vertex's lightmap texcoord.
	PerPixel,

	// SH per vertex (Gen3Vertex.Sh0..Sh3).
	PerVertex,

	// One L2 SH probe for the whole mesh (instances lit by a single probe, objects): Gen3Lightmap.SetProbe on the renderer; a neutral ambient until then.
	Probe,

	Unlit,

	// A colour per vertex (Gen3Vertex.Sh0.rgb) as the whole light, diffuse only: MCC's static_per_vertex_color, which lights sky models from their baked vertex colours.
	VertexColor,

	// A neutral ambient plus the s&box sun, for baked light the mount can't read (a Reach lightmap whose textures are missing).
	Flat,

	// Reach's dual-vMF light per vertex (Gen3Vertex.Sh0..Sh3 as ReachVmf lays it out).
	VmfPerVertex,

	// One Reach vMF probe for the whole mesh (Gen3Lightmap.SetProbe with a ReachVmf probe); s&box's lighting until then.
	VmfProbe,

	// Reach's vMF lightmap (the Lbsp's intensity array and direction map) at the vertex's lightmap texcoord; Sh0.w = 1 where the surface has no analytic light (ReachVmf.NoAnalyticLight).
	VmfPerPixel,
}

// Materials for Halo 3 render method tags (rmsh, rmtr, rmfl, rmhg, rmw, rmd, rmcs, rmct): halo3_shader.shader and its variants.
// Each category's chosen option becomes a mode number of the shader, each texture parameter one of its slots (with its transform and sRGB-ness), each real a parameter by name.
// One image of a BSP's baked cube maps bitmap (ScenarioStructureBsp.Cubemaps), the environment a dynamic environment_mapping surface reflects; equal by tag and image so materials share.
sealed record Gen3Cubemap( TagEntry Bitmap, int Index )
{
	public bool Equals( Gen3Cubemap other ) => other is not null && other.Bitmap?.Id == Bitmap?.Id && other.Index == Index;
	public override int GetHashCode() => HashCode.Combine( Bitmap?.Id, Index );
}

sealed partial class Gen3Materials( Gen3Mount mount )
{
	public const string ShaderPath = "shaders/halo3_shader.shader";
	public const string TransparentShaderPath = "shaders/halo3_shader_transparent.shader";
	public const string TerrainShaderPath = "shaders/halo3_terrain.shader";
	public const string WaterShaderPath = "shaders/halo3_water.shader";
	public const string FurShaderPath = "shaders/halo3_fur.shader";
	public const string FurStencilShaderPath = "shaders/halo3_fur_stencil.shader";

	// Materials made, per map (cache) for the two maps used last: older maps' materials are dropped so they and their textures can go once their scenes do.
	readonly List<(CacheFile Cache, Dictionary<(TagEntry Shader, Gen3Lighting Lighting, Gen3Lightmap Lightmap, float SkyScale, Gen3Cubemap Cubemap, TagEntry Surface, TagEntry AlbedoDecal, AnalyticLight? AnalyticLight), Material> Materials)> Created = new();
	const int MapsKept = 2;

	Dictionary<(TagEntry, Gen3Lighting, Gen3Lightmap, float, Gen3Cubemap, TagEntry, TagEntry, AnalyticLight?), Material> CreatedFor( CacheFile cache )
	{
		var index = Created.FindIndex( c => c.Cache == cache );
		var entry = index >= 0 ? Created[index] : (cache, new Dictionary<(TagEntry, Gen3Lighting, Gen3Lightmap, float, Gen3Cubemap, TagEntry, TagEntry, AnalyticLight?), Material>());
		if ( index >= 0 )
			Created.RemoveAt( index );
		Created.Insert( 0, entry );
		if ( Created.Count > MapsKept )
			Created.RemoveRange( MapsKept, Created.Count - MapsKept );
		return entry.Item2;
	}

	// Materials whose texture transforms follow time-driven overlays halo3_shader can't (any wave but a ramp: cosine wobbles, curves, scales), re-evaluated on the CPU each frame by Animate. Each entry is the transform parameter, its tag value, and the overlays on it: 2 uniform scale, 3/4 scale x/y, 5/6 translation x/y.
	sealed record AnimatedTransform( Material Material, CacheFile Cache, string Parameter, Vector4 Base, List<(int Type, float Period, Gen3Function Function)> Overlays );

	readonly List<AnimatedTransform> Animated = new();
	Material _flat;
	float _animatedAt = -1;

	// Moves every animated transform to time t (Gen3SceneUpkeep, once per frame): Halo's function of frac( t / period ) per overlay, over the tag's transform; drops entries of maps no longer cached.
	public void Animate( float t )
	{
		Gen3MaterialParams.CommitPending();
		lock ( Created )
		{
			if ( t == _animatedAt )
				return;
			_animatedAt = t;
			var moved = new HashSet<Material>();
			for ( var i = Animated.Count - 1; i >= 0; i-- )
			{
				var a = Animated[i];
				if ( Created.All( c => c.Cache != a.Cache ) )
				{
					Animated.RemoveAt( i );
					continue;
				}

				var xform = a.Base;
				foreach ( var (type, period, function) in a.Overlays )
				{
					var x = t / period;
					var v = function.Evaluate( x - MathF.Floor( x ) );
					switch ( type )
					{
						case 2: xform.x = xform.y = v; break;
						case 3: xform.x = v; break;
						case 4: xform.y = v; break;
						case 5: xform.z = v; break;
						default: xform.w = v; break;
					}
				}
				if ( Gen3MaterialParams.Write( a.Material, a.Parameter, xform ) )
					moved.Add( a.Material );
				else
					a.Material.Set( a.Parameter, xform );
			}
			foreach ( var material in moved )
				Gen3MaterialParams.Upload( material );
		}
	}

	// Forgets every material made (mount shutdown).
	public void Clear()
	{
		lock ( Created )
		{
			Created.Clear();
			Animated.Clear();
			_animatedAt = -1;
			WeaponDisplay.Clear( mount.Ident );
			Gen3ShaderFunctions.Clear( mount.Ident );
		}
		// The parameter table is shared by every Gen3 mount; the last one to go clears it.
		if ( Gen3Mount.Active.All( m => m == mount ) )
			Gen3MaterialParams.Clear();
		lock ( Exposures )
			Exposures.Clear();
		lock ( Atmospheres )
			Atmospheres.Clear();
		lock ( VmfLights )
			VmfLights.Clear();
	}

	// A material for a render method tag, or null for one that isn't drawn this way (particles, beams, light volumes...).
	// Materials are shared per (shader, lighting, lightmap, sky scale, cube map): the first caller's name sticks.
	// skyScale > 0: for a sky drawn as a 3D skybox that many times larger (its fog measures distances that much larger).
	// cubemap: the BSP's baked cube map the surface reflects when its environment_mapping option is dynamic (MCC binds the cluster's; a cubemap per material since BSP meshes can't carry attributes).
	// surface: for a pre-lighting decal, the shader of the surface under it, whose lighting terms it takes (LightLike).
	// albedoDecal: a render model's multiply decal drawn in this surface's albedo (AddModelDecalAlbedo), its own material rather than a copy, which a model resolved by name to the surface's.
	public Material Create( string name, TagEntry shader, Gen3Lighting lighting, Gen3Lightmap lightmap = null, float skyScale = 0, Gen3Cubemap cubemap = null, TagEntry surface = null, TagEntry albedoDecal = null, AnalyticLight? analyticLight = null )
	{
		if ( shader is null )
			return null;
		// Without a render method reader for the game every surface is one flat grey material.
		if ( !mount.Reads( Gen3Parts.Shaders ) )
			return _flat ??= Material.Load( "materials/dev/reflectivity_30.vmat" );
		var decorator = shader.Class == DecoratorSetClass;
		// Decorators carry baked radiance as constant L0 SH in Sh0 (StructureBspBuilder.PrepareDecorators), even on Reach.
		if ( !decorator )
			lighting = StaticLighting( shader.Cache, lighting );
		// A cube map only a dynamic environment map reads; any other surface is the same material whichever cluster it's in.
		if ( cubemap is not null && !UsesDynamicCubemap( shader ) )
			cubemap = null;
		var key = (shader, lighting, lighting is Gen3Lighting.PerPixel or Gen3Lighting.VmfPerPixel ? lightmap : null, skyScale, cubemap, surface, albedoDecal, analyticLight);
		lock ( Created )
		{
			if ( CreatedFor( shader.Cache ).TryGetValue( key, out var existing ) )
				return existing;
		}

		var tag = decorator ? null : ShaderTag.Get( shader );
		if ( !decorator && tag?.Definition is null )
			return null;

		var builder = decorator ? null : Gen3MaterialModes.Builder( tag.Kind );
		if ( !decorator )
			NoteDefinition( tag, builder );

		Material material;
		try
		{
			material = decorator ? Decorator( name, shader ) : builder switch
			{
				"terrain" => Terrain( name, tag ),
				"standard" => Standard( name, tag ),
				"water" => Water( name, tag ),
				"stencil" => FurStencil( name, tag ),
				"black" => Black( name ),
				_ => null,
			};
		}
		catch ( Exception e )
		{
			mount.Logger.Warning( e, $"Material for {shader}: {e.Message}" );
			material = null;
		}

		if ( material is null )
			return null;

		if ( builder == "stencil" )
		{
			lock ( Created )
				CreatedFor( shader.Cache )[key] = material;
			return material;
		}

		if ( surface is not null )
			LightLike( material, tag, ShaderTag.Get( surface ) );
		if ( tag?.Kind == "decal" )
		{
			material.SetParam( "g_flDecalKill", 1f );
			// The kill is a clip, which halo3_shader compiles only into its alpha test variants.
			material.SetFeature( "F_ALPHA_TEST", 1 );
		}
		if ( albedoDecal is not null && ShaderTag.Get( albedoDecal ) is { } decalTag )
			AddModelDecalAlbedo( material, decalTag );
		SetLighting( material, lighting, lightmap );
		SetLook( material, shader.Cache, analyticLight );
		material.SetParam( "g_flExposureStops", CameraExposure( shader.Cache ) );
		if ( cubemap is not null && UsesDynamicCubemap( tag ) )
			SetDynamicCubemap( material, cubemap );

		// Render method flags: 1 don't fog, 2 custom fog with the skya setting the shader names, which wins over don't fog (MCC fogs Icebox's sky_turf1, flagged both, with setting 0).
		var flags = tag?.Flags ?? 0;
		if ( (flags & 2) != 0 && (Gen3Atmosphere.ForSetting( shader.Cache, tag.CustomFog ) ?? Atmosphere( shader.Cache )) is { } customFog )
		{
			customFog.Apply( material, skyScale );
			material.SetParam( "g_flSkyFog", 1f );
		}
		else if ( (flags & 1) != 0 )
			material.SetParam( "g_flNoFog", 1f );
		else if ( Atmosphere( shader.Cache ) is { } fog )
			fog.Apply( material, skyScale );

		Gen3MaterialParams.Commit( material );
		lock ( Created )
			CreatedFor( shader.Cache )[key] = material;
		return material;
	}

	readonly HashSet<string> NotedDefinitions = new();

	// Logs once per definition whose render methods aren't world materials here (screen effects, unknown definitions).
	void NoteDefinition( ShaderTag tag, string builder )
	{
		if ( builder is not (null or "screen") )
			return;
		lock ( NotedDefinitions )
		{
			if ( !NotedDefinitions.Add( tag.Definition.Tag.Path ) )
				return;
		}
		mount.Logger.Info( $"{tag.Definition.Tag.Path} render methods aren't world materials here, first {tag.Tag.Path}" );
	}

	// The lighting path a game's surfaces take: Reach's vMF form of the same path.
	static Gen3Lighting StaticLighting( CacheFile cache, Gen3Lighting lighting ) => cache.Game.StaticLighting switch
	{
		Gen3StaticLighting.DualVmf => lighting switch
		{
			Gen3Lighting.PerVertex => Gen3Lighting.VmfPerVertex,
			Gen3Lighting.Probe => Gen3Lighting.VmfProbe,
			Gen3Lighting.PerPixel => Gen3Lighting.VmfPerPixel,
			_ => lighting,
		},
		_ => lighting,
	};

	// Reach's materials: its fog and composite (Gen3Look.Reach), and for its vMF light the sky's sun (or resolved stli scenario light) as the analytic light and the area specular table.
	void SetLook( Material material, CacheFile cache, AnalyticLight? analyticOverride = null )
	{
		if ( cache.Game.Look == Gen3Look.Reach )
			material.SetParam( "g_flReachLook", 1f );
		if ( cache.Game.StaticLighting != Gen3StaticLighting.DualVmf || VmfLightFor( cache ) is not { } vmf )
			return;
		if ( analyticOverride is { } al )
		{
			material.SetParam( "g_vVmfSun", new Vector4( al.Direction.X, al.Direction.Y, al.Direction.Z, 1 ) );
			material.SetParam( "g_vVmfSunColor", new Vector3( al.Intensity.X, al.Intensity.Y, al.Intensity.Z ) );
		}
		else if ( vmf.Sun is { } sun )
		{
			material.SetParam( "g_vVmfSun", new Vector4( sun.DominantDirection.X, sun.DominantDirection.Y, sun.DominantDirection.Z, 1 ) );
			material.SetParam( "g_vVmfSunColor", new Vector3( sun.DominantIntensity.X, sun.DominantIntensity.Y, sun.DominantIntensity.Z ) );
		}
		if ( vmf.DiffusePower is not null )
			SetBindless( material, "g_flVmfDiffusePower", vmf.DiffusePower );
	}

	readonly Dictionary<CacheFile, (LightProbe Sun, Texture DiffusePower)> VmfLights = new();

	// A map's sky lighting (its sun) and rasterizer\diffuse_power_specular\diffuse_power, read once.
	(LightProbe Sun, Texture DiffusePower)? VmfLightFor( CacheFile cache )
	{
		lock ( VmfLights )
		{
			if ( VmfLights.TryGetValue( cache, out var known ) )
				return known;
		}
		var sun = cache.Scenario is { } scenario && !scenario.Data.IsNull ? ScenarioObjectsBuilder.SkyLighting( new ScenarioTag( scenario ) ) : null;
		var table = cache.FindTag( ReachVmf.DiffusePowerPath, "bitm" ) is { } tag ? Texture.Load( mount.TexturePath( tag.Path ) ) : null;
		var found = (sun is { DominantIntensity: var i } && i != System.Numerics.Vector3.Zero ? sun : null, table is { IsError: false } ? table : null);
		lock ( VmfLights )
			VmfLights[cache] = found;
		return found;
	}

	// Whether a shader's environment map is the dynamic one, the only one that reflects a BSP's baked cube map (decorator sets have none).
	internal static bool UsesDynamicCubemap( TagEntry shader ) => shader is not null && shader.Class != DecoratorSetClass && UsesDynamicCubemap( ShaderTag.Get( shader ) );

	static bool UsesDynamicCubemap( ShaderTag tag ) => (tag?.Option( "environment_mapping" ) ?? tag?.Option( "environment_map" )) == "dynamic"
		|| (tag?.Tag.Cache.Game.Look == Gen3Look.Reach && (tag.Option( "reflection" ) == "dynamic" || tag.Option( "wetness" ) is "ripples" or "flood"));

	// The baked cube map a dynamic environment_mapping surface reflects, in the EnvMap slot as the per_pixel option's cube: MCC reads it as rgb * a * 256 at a level set by the roughness.
	void SetDynamicCubemap( Material material, Gen3Cubemap cubemap )
	{
		if ( !IsCube( cubemap.Bitmap, cubemap.Index ) )
			return;
		var loaded = Texture.Load( mount.TexturePath( cubemap.Bitmap.Path, cubemap.Index ) );
		if ( loaded is null || loaded.IsError )
			return;
		material.SetSlotTexture( "EnvMap", loaded, ShaderBitmaps.IsSrgb( cubemap.Bitmap, cubemap.Index ) );
		material.SetParam( "g_flHasEnvMap", 1f );
	}

	// A cube map bitmap loads as a cube texture (BitmapTextureLoader), which halo3_shader reads only through its env map slot; a 2D bitmap there reflects nothing.
	internal static bool IsCube( TagEntry bitmap, int index ) => ShaderBitmaps.Type( bitmap, index ) == (int)BitmapType.CubeMap;

	// A texture a material reaches by bindless index (-1 for none), held by the material's parameter block (Gen3MaterialParams).
	static void SetBindless( Material material, string name, Texture texture ) => material.SetParam( name, texture );

	// Lighting path and, per pixel, the BSP's lightmap arrays as bindless indices with their scales (Reach's: the intensity array, the direction map and the compress constant).
	static void SetLighting( Material material, Gen3Lighting lighting, Gen3Lightmap lightmap )
	{
		var lightprobe = lighting is Gen3Lighting.PerPixel or Gen3Lighting.VmfPerPixel ? lightmap?.LightprobeArray : null;
		var intensity = lightprobe is not null ? lightmap.IntensityArray : null;
		var mode = lighting switch
		{
			Gen3Lighting.PerPixel when lightprobe is not null => 1,
			Gen3Lighting.VmfPerPixel => lightprobe is not null && intensity is not null ? 8 : 5,
			Gen3Lighting.PerVertex => 2,
			Gen3Lighting.Probe => 3,
			Gen3Lighting.VertexColor => 4,
			Gen3Lighting.Flat => 5,
			Gen3Lighting.VmfPerVertex => 6,
			Gen3Lighting.VmfProbe => 7,
			_ => 0,
		};
		material.SetParam( "g_flLightingMode", (float)mode );
		if ( mode is not (1 or 8) )
			return;

		var s = lightmap.Scales;
		SetBindless( material, "g_flLightprobeArray", lightprobe );
		SetBindless( material, "g_flIntensityArray", intensity );
		material.SetParam( "g_vLightmapScales", new Vector4( s[0], s[1], s[2], s[3] ) );
		material.SetParam( "g_flLightmapScale4", s[4] );
	}

	// Puts a transparent material in its blend's shared pipeline (F_BLEND_MODE) with the blend in g_flBlendMode: multiply and double multiply in multiply's (halo3_shader drew them alike), the rest in the premultiplied one.
	internal static void SetBlendMode( Material material, int blend )
	{
		material.SetFeature( "F_BLEND_MODE", blend is 2 or 3 ? 2 : 4 );
		material.SetParam( "g_flBlendMode", (float)blend );
	}

	// shaders\shader and the definitions sharing its categories (foliage, halogram, custom, cortana, decal), and Reach's glass, fur and mux through modes of their own.
	Material Standard( string name, ShaderTag tag )
	{
		string Option( string category ) => Gen3MaterialModes.Option( tag, category );
		var blend = Gen3MaterialModes.BlendMode( Option( "blend_mode" ) );
		var fur = tag.Kind == "fur" && blend < 0;
		var material = Material.Create( name, fur ? FurShaderPath : blend < 0 ? ShaderPath : TransparentShaderPath, anonymous: true );
		if ( material is null )
			return null;
		if ( blend >= 0 )
		{
			SetBlendMode( material, blend );
			material.SetFeature( "F_TRANSLUCENT", 1 );
		}

		SetDefaults( material, StandardSlots );
		foreach ( var texture in tag.Textures )
		{
			if ( TextureSlot( texture.Name ) is not { } slot )
				continue;
			if ( tag.Kind == "mux" && MuxArray( slot ) is { } array && ShaderBitmaps.Type( texture.Bitmap, texture.BitmapIndex ) == (int)BitmapType.Array )
				SetMuxArray( material, slot, array, texture, tag );
			else
				SetTexture( material, slot, texture, tag );
		}

		// Reach foliage clips by the base map's alpha.
		var alphaTest = Option( "alpha_test" ) is not (null or "none" or "off");
		if ( Gen3MaterialModes.AlphaTestFromAlbedo( Option( "alpha_test" ) ) && tag.Texture( "base_map" ) is { } alphaFromBase )
			SetTexture( material, "AlphaTestMap", alphaFromBase, tag );

		material.SetParam( "g_flAlbedoMode", (float)Gen3MaterialModes.AlbedoMode( tag, Option( "albedo" ) ) );
		material.SetParam( "g_flBumpMode", (float)Gen3MaterialModes.BumpMode( Option( "bump_mapping" ) ) );
		material.SetParam( "g_flAlphaTest", alphaTest ? 1f : 0f );
		// Borealis's depth prepass clips cut-outs only for materials with this feature; without it their clipped texels hide what's behind them.
		if ( !fur )
			material.SetFeature( "F_ALPHA_TEST", alphaTest ? 1 : 0 );
		material.SetParam( "g_flSpecularMaskMode", (float)Gen3MaterialModes.SpecularMaskMode( Option( "specular_mask" ) ) );
		material.SetParam( "g_flMaterialModel", (float)Gen3MaterialModes.MaterialModel( tag.Kind, Option( "material_model" ) ) );
		material.SetParam( "g_flEnvMode", (float)Gen3MaterialModes.EnvMode( Option( "environment_mapping" ) ) );
		material.SetParam( "g_flSelfIllumMode", (float)Gen3MaterialModes.SelfIllumMode( Option( "self_illumination" ) ) );
		SetSelfIllumWaves( material, tag );
		material.SetParam( "g_flParallaxMode", (float)Gen3MaterialModes.ParallaxMode( Option( "parallax" ) ) );
		material.SetParam( "g_flDecalInteriorMode", (float)Gen3MaterialModes.DecalInteriorMode( Option( "interier" ) ) );
		if ( tag.Tag.Cache.Game.Look == Gen3Look.Reach )
			material.SetParam( "g_flWetnessMode", (float)Gen3MaterialModes.WetnessMode( tag.Kind, Option( "wetness" ) ) );
		material.SetParam( "g_flOverlayMode", (float)Gen3MaterialModes.OverlayMode( Option( "overlay" ) ) );
		material.SetParam( "g_flEdgeFade", Option( "edge_fade" ) is "simple" ? 1f : 0f );
		if ( tag.Bool( "use_material_texture" ) == true )
			material.SetParam( "g_flUseMaterialTexture", 1f );
		if ( Gen3MaterialModes.AlphaBlendSource( tag ) is var source and > 0 )
			material.SetParam( "g_flAlphaBlendSource", (float)source );

		foreach ( var (real, parameter, components) in Reals )
		{
			if ( tag.Real( real ) is { } v )
				SetReal( material, parameter, components, v );
		}

		// Reach fur's layer count is an int parameter.
		if ( tag.Kind == "fur" && tag.Ints.FirstOrDefault( i => i.Name == "layers_of_4" ) is { Name: not null } layers )
			material.SetParam( "g_flLayersOf4", (float)layers.Value );

		// Decals: the base map is whatever the albedo option samples, tinted when the tinting option says so.
		if ( tag.Kind == "decal" )
		{
			if ( tag.Option( "albedo" ) == "change_color" && tag.Texture( "change_color_map" ) is { } cc )
				SetTexture( material, "BaseMap", cc, tag );
			if ( tag.Option( "tinting" ) is { } tinting && tinting != "none" )
			{
				var t = tag.Vector( "tint_color", System.Numerics.Vector4.One );
				material.SetParam( "g_vTint", new Vector4( t.X, t.Y, t.Z, tag.Scalar( "intensity", 1 ) ) );
			}
		}

		// Chameleon: the facing and grazing colours and the fresnel power where halo3_shader reads them.
		if ( tag.Option( "albedo" )?.StartsWith( "chameleon" ) == true )
		{
			SetReal( material, "g_vAlbedoColor", 4, tag.Vector( "chameleon_color0", System.Numerics.Vector4.One ) );
			SetReal( material, "g_vAlbedoColor2", 4, tag.Vector( "chameleon_color1", System.Numerics.Vector4.One ) );
			material.SetParam( "g_vAlbedoColor3", new Vector4( 1, 1, 1, tag.Scalar( "chameleon_fresnel_power", 1 ) ) );
		}

		// Plasma: the three band thinnesses in one vector.
		if ( tag.Real( "thinness_medium" ) is not null )
			material.SetParam( "g_vPlasmaThinness", new Vector3( tag.Scalar( "thinness_medium", 1 ), tag.Scalar( "thinness_wide", 1 ), tag.Scalar( "thinness_sharp", 1 ) ) );

		Gen3ShaderFunctions.Register( mount.Ident, material, tag );
		return material;
	}

	// Reach fur stencil pre-pass (rmfs): clips by alpha_test_map and writes stencil bit 0x10 so rmfu draws only inside the hair silhouette.
	Material FurStencil( string name, ShaderTag tag )
	{
		var material = Material.Create( name, FurStencilShaderPath, anonymous: true );
		if ( material is null )
			return null;
		var alphaTest = tag.Option( "alpha_test" ) is not (null or "none" or "off");
		material.Set( "g_flAlphaTest", alphaTest ? 1f : 0f );
		var texture = tag.Texture( "alpha_test_map" );
		var loaded = texture?.Bitmap is not null ? Texture.Load( mount.TexturePath( texture.Bitmap.Path, Math.Max( 0, texture.BitmapIndex ) ) ) : null;
		material.Set( "g_tAlphaTestMap", loaded is { IsError: false } ? loaded : SolidTextures.White );
		var x = texture?.Transform ?? new System.Numerics.Vector4( 1, 1, 0, 0 );
		material.Set( "g_vAlphaTestMapXform", new Vector4( x.X, x.Y, x.Z, x.W ) );
		return material;
	}

	// shaders\black (ODST's rmbk, rasterizer\black): an opaque surface drawn plain black.
	Material Black( string name )
	{
		var material = Material.Create( name, ShaderPath, anonymous: true );
		if ( material is null )
			return null;
		SetDefaults( material, StandardSlots );
		material.SetParam( "g_flAlbedoMode", 2f );
		material.SetParam( "g_vAlbedoColor", new Vector4( 0, 0, 0, 1 ) );
		return material;
	}

	// Terrain: up to four materials (base, detail, bump, detail bump each) blended by the blend map's channels.
	Material Terrain( string name, ShaderTag tag )
	{
		var material = Material.Create( name, TerrainShaderPath, anonymous: true );
		if ( material is null )
			return null;

		SetDefaults( material, TerrainSlots );
		foreach ( var texture in tag.Textures )
		{
			if ( TerrainSlot( texture.Name ) is { } slot )
				SetTexture( material, slot, texture, tag );
		}

		var modes = new float[4];
		for ( var m = 0; m < 4; m++ )
		{
			var option = tag.Option( $"material_{m}" );
			modes[m] = option switch
			{
				null or "off" => 0,
				_ when option.Contains( "self_illum" ) => 3,
				_ when !option.Contains( "specular" ) => 1,
				_ => 2,
			};
		}
		material.SetParam( "g_vTerrainMaterials", new Vector4( modes[0], modes[1], modes[2], modes[3] ) );

		Vector4 PerMaterial( string prefix, float fallback ) => new(
			tag.Scalar( $"{prefix}_m_0", fallback ), tag.Scalar( $"{prefix}_m_1", fallback ), tag.Scalar( $"{prefix}_m_2", fallback ), tag.Scalar( $"{prefix}_m_3", fallback ) );

		material.SetParam( "g_vTerrainDiffuse", PerMaterial( "diffuse_coefficient", 1 ) );
		material.SetParam( "g_vTerrainSpecular", PerMaterial( "specular_coefficient", 0 ) );
		material.SetParam( "g_vTerrainPower", PerMaterial( "specular_power", 10 ) );
		material.SetParam( "g_vTerrainAnalytical", PerMaterial( "analytical_specular_contribution", 0.5f ) );
		material.SetParam( "g_vTerrainArea", PerMaterial( "area_specular_contribution", 0.5f ) );
		material.SetParam( "g_vTerrainTintBlend", PerMaterial( "albedo_specular_tint_blend", 0 ) );
		material.SetParam( "g_vTerrainFresnel", PerMaterial( "fresnel_curve_steepness", 5 ) );
		material.SetParam( "g_vTerrainEnv", PerMaterial( "environment_specular_contribution", 0 ) );
		material.SetParam( "g_flEnvMode", (float)Gen3MaterialModes.EnvMode( tag.Option( "environment_map" ) ) );
		var envTint = tag.Vector( "env_tint_color", System.Numerics.Vector4.One );
		material.SetParam( "g_vEnvTint", new Vector3( envTint.X, envTint.Y, envTint.Z ) );
		material.SetParam( "g_flEnvRoughnessScale", tag.Scalar( "env_roughness_scale", 1 ) );
		for ( var m = 0; m < 4; m++ )
		{
			var t = tag.Vector( $"specular_tint_m_{m}", System.Numerics.Vector4.One );
			material.SetParam( $"g_vTerrainTint{m}", new Vector3( t.X, t.Y, t.Z ) );
		}
		var tint = tag.Vector( "global_albedo_tint", System.Numerics.Vector4.One );
		material.SetParam( "g_vGlobalAlbedoTint", new Vector3( tint.X, tint.Y, tint.Z ) );

		if ( modes[1] > 2.5f )
		{
			material.SetParam( "g_flSelfIllumMode", 1f );
			if ( tag.Real( "self_illum_color_m_1" ) is { } c )
				material.SetParam( "g_vSelfIllumColor", new Vector3( c.X, c.Y, c.Z ) );
			material.SetParam( "g_flSelfIllumIntensity", tag.Scalar( "self_illum_intensity_m_1", 1 ) );
		}
		if ( tag.Tag.Cache.Game.Look == Gen3Look.Reach )
		{
			var wetMode = Gen3MaterialModes.WetnessMode( tag.Kind, tag.Option( "wetness" ) );
			material.SetParam( "g_flWetnessMode", (float)wetMode );
			if ( wetMode > 0 )
			{
				material.SetParam( "g_flWetDimCoeff", tag.Scalar( "wet_material_dim_coefficient", 1 ) );
				var dimTint = tag.Vector( "wet_material_dim_tint", new System.Numerics.Vector4( 0.847f, 0.847f, 0.922f, 1 ) );
				material.SetParam( "g_vWetDimTint", new Vector3( dimTint.X, dimTint.Y, dimTint.Z ) );
				if ( wetMode == 2 )
				{
					material.SetParam( "g_flWetSheenContrib", tag.Scalar( "wet_sheen_reflection_contribution", 0 ) );
					var sheenTint = tag.Vector( "wet_sheen_reflection_tint", System.Numerics.Vector4.One );
					material.SetParam( "g_vWetSheenTint", new Vector3( sheenTint.X, sheenTint.Y, sheenTint.Z ) );
					material.SetParam( "g_flWetSheenThickness", tag.Scalar( "wet_sheen_thickness", 0 ) );
					material.SetParam( "g_flWetSpecMaskTweak", tag.Scalar( "specular_mask_tweak_weight", 0 ) );
					material.SetParam( "g_flWetSurfaceTilt", tag.Scalar( "surface_tilt_tweak_weight", 0 ) );
				}
			}
		}
		return material;
	}

	static readonly TagClass DecoratorSetClass = new( "dctr" );

	// A decorator set (dctr: grass, plants, rocks; no render method): its one bitmap as an alpha-tested foliage or diffuse material, two-sided when its render flags ask for it.
	Material Decorator( string name, TagEntry dctr )
	{
		var material = Material.Create( name, ShaderPath, anonymous: true );
		if ( material is null )
			return null;
		var set = new DecoratorSetTag( dctr );
		if ( set.IsTwoSided() )
			material.SetFeature( "F_TWO_SIDED", 1 );
		SetDefaults( material, StandardSlots );

		var bitmap = set.Texture;
		if ( bitmap is not null )
		{
			var texture = new ShaderTexture( "base_map", bitmap, 0, 0, 0, 0, System.Numerics.Vector4.UnitX + System.Numerics.Vector4.UnitY );
			SetTexture( material, "BaseMap", texture, null );
			SetTexture( material, "AlphaTestMap", texture, null );
			// 2: a decorator's alpha test against g_flDecoratorCutoff (0.3 Halo 3, 0.5 Reach).
			material.SetParam( "g_flAlphaTest", 2f );
			material.SetParam( "g_flDecoratorCutoff", set.AlphaCutoff() );
			material.SetFeature( "F_ALPHA_TEST", 1 );
		}
		var shading = set.RenderShader;
		var diffuseOnly = set.UsesReachShaders() ? shading is 2 or 3 or 5 or 6 : shading is 2 or 5;
		material.SetParam( "g_flMaterialModel", diffuseOnly ? 0f : 4f );
		return material;
	}

	// Water (rmw): halo3_water (see H3Water), MCC's water shaders: wave slope array normals and displacement, the static cube reflection by fresnel, a body of water colour through which the scene behind shows (bent by the waves), foam.
	Material Water( string name, ShaderTag tag )
	{
		var material = Material.Create( name, WaterShaderPath, anonymous: true );
		if ( material is null )
			return null;

		var reach = tag.Tag.Cache.Game.Look == Gen3Look.Reach;
		FrameCopyReaders.Register( material );
		material.SetFeature( "F_BLEND_MODE", 4 );
		material.SetFeature( "F_TRANSLUCENT", 1 );
		SetDefaults( material, StandardSlots );
		material.SetParam( "g_flWorldScale", Halo3Mount.WorldScale );

		if ( tag.Texture( "environment_map" ) is { } env )
			SetTexture( material, "EnvMap", env, tag );
		if ( tag.Option( "watercolor" ) == "texture" && tag.Texture( "watercolor_texture" ) is { } watercolor )
		{
			SetTexture( material, "BaseMap", watercolor, tag );
			material.SetParam( "g_flWaterColorTexture", 1f );
		}
		// bankalpha paint fades banks by watercolor_texture's alpha; Reach also supports from_shape_texture_alpha (global_shape_texture's alpha).
		var bankOption = tag.Option( "bankalpha" );
		if ( bankOption == "paint" && tag.Texture( "watercolor_texture" ) is { } bankPaint )
		{
			if ( tag.Option( "watercolor" ) != "texture" )
				SetTexture( material, "BaseMap", bankPaint, tag );
			material.SetParam( "g_flWaterBankPaint", 1f );
		}
		else if ( reach && bankOption == "from_shape_texture_alpha" )
			material.SetParam( "g_flWaterBankPaint", 2f );
		if ( tag.Texture( "bump_map" ) is { } bump )
			SetTexture( material, "BumpMap", bump, tag );
		if ( reach && tag.Texture( "bump_detail_map" ) is { } bumpDetail )
			SetTexture( material, "BumpDetailMap", bumpDetail, tag );

		// The wave slope array: its layers are the animation's frames, the time warp overlays' periods its speeds.
		if ( tag.Texture( "wave_slope_array" ) is { Bitmap: not null } slopes )
		{
			var waves = Texture.Load( mount.TexturePath( slopes.Bitmap.Path, Math.Max( 0, slopes.BitmapIndex ) ) );
			if ( waves is not null && !waves.IsError && waves.Depth > 1 )
			{
				SetBindless( material, "g_flWaveSlopeArray", waves );
				SetTransform( material, "g_vWaveSlope", slopes, tag );
				var detailSteepness = reach && tag.Option( "detail" ) != "repeat" ? 0 : tag.Scalar( "detail_slope_steepness", 0.5f );
				material.SetParam( "g_vWaterWave", new Vector4( tag.Scalar( "slope_range_x", 0.5f ), tag.Scalar( "slope_range_y", 0.5f ), waves.Depth, WarpPeriod( tag, "time_warp", 1 ) ) );
				material.SetParam( "g_vWaterDetail", new Vector4( tag.Scalar( "detail_slope_scale_x", 4 ), tag.Scalar( "detail_slope_scale_y", 4 ), detailSteepness, WarpPeriod( tag, "time_warp_aux", 1.3f ) ) );
				material.SetParam( "g_flWaterDamping", tag.Scalar( "wave_visual_damping_distance", 8 ) );
				var displacementTexture = tag.Texture( "wave_displacement_array" );
				var displacement = displacementTexture?.Transform ?? new System.Numerics.Vector4( 1, 1, 0, 0 );

				// MCC's water vertex shader moves the (tessellated) surface by the displacement array (waveshape default).
				var displacementArray = tag.Option( "waveshape" ) == "default" && displacementTexture is { Bitmap: not null } ? Texture.Load( mount.TexturePath( displacementTexture.Bitmap.Path, Math.Max( 0, displacementTexture.BitmapIndex ) ) ) : null;
				if ( displacementArray is { IsError: false } && displacementArray.Depth > 1 )
				{
					SetBindless( material, "g_flWaveDisplacementArray", displacementArray );
					material.SetParam( "g_vDisplacementRange", new Vector4( tag.Scalar( "displacement_range_x", 0 ), tag.Scalar( "displacement_range_y", 0 ), tag.Scalar( "displacement_range_z", 0 ), 0 ) );
					material.SetParam( "g_vChoppiness", new Vector4( tag.Scalar( "choppiness_forward", 1 ), tag.Scalar( "choppiness_backward", 1 ), tag.Scalar( "choppiness_side", 1 ), 0 ) );
				}
				if ( reach && displacementTexture is not null )
					SetTransform( material, "g_vWaveDisplacement", displacementTexture, tag );
				else
					material.SetParam( "g_vWaveDisplacementXform", new Vector4( displacement.X, displacement.Y, displacement.Z, displacement.W ) );
				material.SetParam( "g_vWaterHeights", new Vector4( tag.Scalar( "wave_height", 0.5f ), tag.Scalar( "wave_height_aux", 0.5f ), tag.Scalar( "detail_slope_scale_z", 1 ), tag.Option( "waveshape" ) == "default" ? 1 : 0 ) );
			}
		}

		var color = tag.Vector( "water_color_pure", new System.Numerics.Vector4( 0.03f, 0.06f, 0.07f, 1 ) );
		material.SetParam( "g_vWaterColor", new Vector4( color.X, color.Y, color.Z, Math.Max( tag.Scalar( "water_murkiness", 3 ), 0.05f ) ) );
		var waterDiffuse = tag.Vector( "water_diffuse", System.Numerics.Vector4.Zero );
		var colorCoeff = reach && tag.Option( "watercolor" ) != "texture" ? 1 : tag.Scalar( "watercolor_coefficient", 1 );
		material.SetParam( "g_vWaterDiffuse", new Vector4( waterDiffuse.X, waterDiffuse.Y, waterDiffuse.Z, colorCoeff ) );
		material.SetParam( "g_vWaterRefraction", new Vector2( tag.Scalar( "refraction_depth_dominant_ratio", 0.95f ), tag.Scalar( "refraction_extinct_distance", 1000 ) ) );
		var bank = bankOption == "depth" ? tag.Scalar( "bankalpha_infuence_depth", 0.2f ) : 0;

		// The global shape (how strong the waves are where): painted in global_shape_texture's red at the water's per-vertex global texture coordinate, or the depth over globalshape_infuence_depth.
		var globalShape = tag.Option( "global_shape" ) switch { "paint" => 1f, "depth" => 2f, _ => 0f };
		material.SetParam( "g_vGlobalShape", new Vector2( globalShape, tag.Scalar( "globalshape_infuence_depth", 1 ) ) );
		// Foam (foam_texture in DetailMap, foam_texture_detail in DetailMap2): from the wave height or slope crest (auto), painted in the global shape texture's blue (paint), or both.
		var foam = tag.Option( "foam" ) switch { "auto" => 1f, "paint" => 2f, "both" => 3f, _ => 0f };
		if ( foam > 0 && tag.Texture( "foam_texture" ) is { } foamTexture )
			SetTexture( material, "DetailMap", foamTexture, tag );
		if ( foam > 0 && tag.Texture( "foam_texture_detail" ) is { } foamDetail )
			SetTexture( material, "DetailMap2", foamDetail, tag );
		material.SetParam( "g_vWaterFoam", new Vector4( reach ? tag.Scalar( "foam_cut", 1 ) : tag.Scalar( "foam_height", 0.5f ), tag.Scalar( "foam_pow", 1 ), foam, 0 ) );

		// Dynamic refraction reads the scene behind from a copy of the frame, bent by the waves.
		material.SetParam( "g_vWaterRefract", new Vector4( tag.Scalar( "refraction_texcoord_shift", 0 ), tag.Scalar( "minimal_wave_disturbance", 1 ), tag.Option( "refraction" ) == "dynamic" ? 1 : 0, 0 ) );

		var needsShape = globalShape == 1 || foam >= 2 || (reach && bankOption == "from_shape_texture_alpha");
		var shapeTexture = needsShape && tag.Texture( "global_shape_texture" ) is { Bitmap: not null } shape ? Texture.Load( mount.TexturePath( shape.Bitmap.Path, Math.Max( 0, shape.BitmapIndex ) ) ) : null;
		material.SetSrgbTexture( "g_flGlobalShapeTexture", "g_flGlobalShapeSrgb", shapeTexture is { IsError: false } ? shapeTexture : null,
			tag.Texture( "global_shape_texture" ) is { Bitmap: not null } s && ShaderBitmaps.IsSrgb( s.Bitmap, s.BitmapIndex ) );
		// The reflection as MCC's water PS scales it (reflection_coefficient, Valhalla's 600, against a sunspot_cut of 0.01); the sun's glint comes from the cube's alpha, not an analytic term.
		var fresnel = reach ? Math.Max( tag.Scalar( "fresnel_coefficient", 0.1f ), 0 ) : Math.Clamp( tag.Scalar( "fresnel_coefficient", 0.1f ), 0, 1 );
		material.SetParam( "g_vWaterFresnel", new Vector4( fresnel, tag.Scalar( "reflection_coefficient", 1 ), bank, 0 ) );
		material.SetParam( "g_vWaterReflection", new Vector2( tag.Scalar( "sunspot_cut", 1 ), tag.Scalar( "shadow_intensity_mark", 0 ) ) );

		if ( reach )
		{
			var reflMode = tag.Option( "reflection" ) switch { "none" => 0f, "dynamic" => 2f, _ => 1f };
			material.SetParam( "g_vWaterReach", new Vector4( 1, tag.Scalar( "slope_scaler", 1 ), reflMode, tag.Scalar( "foam_coefficient", 1 ) ) );
			material.SetParam( "g_vWaterReachFresnel", new Vector3( tag.Scalar( "fresnel_dark_spot", 1 ), tag.Scalar( "normal_variation_tweak", 1 ), 0 ) );
		}
		return material;
	}

	// How far (world units) MCC's water vertex shader can move a water vertex of this shader at most, along any axis: H3WaterDisplacement's largest texel (displacement_range less half of it) per layer, for a displacement scale and global shape of 1, times the largest choppiness. 0 unless waveshape is default.
	// Whether a shader blends (its blend_mode isn't opaque): MCC draws it in the transparent pass whatever the mesh part's type says (Sandtrap's additive god ray and steam sheets are opaque type 2 parts).
	public static bool IsBlended( TagEntry shader ) => shader is not null && ShaderTag.Get( shader ) is { } tag && Gen3MaterialModes.BlendMode( Gen3MaterialModes.Option( tag, "blend_mode" ) ) >= 0;

	public static float WaterDisplacementReach( TagEntry shader )
	{
		if ( ShaderTag.Get( shader ) is not { } tag || tag.Option( "waveshape" ) != "default" || tag.Texture( "wave_displacement_array" ) is not { } displacement )
			return 0;
		var heights = Math.Abs( tag.Scalar( "wave_height", 0.5f ) ) + Math.Abs( tag.Scalar( "wave_height_aux", 0.5f ) );
		var chop = Math.Max( 1, Math.Max( Math.Abs( tag.Scalar( "choppiness_forward", 1 ) ), Math.Max( Math.Abs( tag.Scalar( "choppiness_backward", 1 ) ), Math.Abs( tag.Scalar( "choppiness_side", 1 ) ) ) ) );
		if ( shader.Cache.Game.Look == Gen3Look.Reach )
			return 0.5f * heights * chop;
		var range = Math.Max( Math.Abs( tag.Scalar( "displacement_range_x", 0 ) ), Math.Max( Math.Abs( tag.Scalar( "displacement_range_y", 0 ) ), Math.Abs( tag.Scalar( "displacement_range_z", 0 ) ) ) );
		var area = MathF.Sqrt( Math.Max( Math.Abs( displacement.Transform.X * displacement.Transform.Y ), 1e-6f ) );
		return range * 0.5f * heights * chop / area;
	}

	// The period of the overlay driving a time warp (its animation runs once per period), or a fallback.
	static float WarpPeriod( ShaderTag tag, string real, float fallback ) =>
		tag.Overlays.FirstOrDefault( o => o.Target == real && o.Period > 0 )?.Period ?? fallback;

	// Every slot's neutral texture (as the shader's defaults, set explicitly): grey albedo maps (MCC's 50% grey in linear, x the detail multiplier = 1), flat bumps, white masks, black self-illumination.
	static readonly Lazy<Texture> NeutralGrey = new( () => SolidTextures.Of( 56, 56, 56, 255 ) );

	static readonly (string Slot, int Kind)[] StandardSlots =
	[
		("BaseMap", 0), ("DetailMap", 0), ("DetailMap2", 0), ("DetailMap3", 0), ("DetailMapOverlay", 0), ("ChangeColorMap", 3), ("BumpMap", 1), ("BumpDetailMap", 1),
		("BumpDetailMap2", 1), ("BumpDetailMap3", 1), ("BumpDetailMaskMap", 2), ("AlphaTestMap", 2), ("SpecularMaskTexture", 2), ("MaterialTexture", 2), ("SelfIllumMap", 3), ("SelfIllumDetailMap", 0), ("AlphaMaskMap", 2),
		("HeightMap", 4), ("OverlayMap", 3), ("OverlayDetailMap", 0), ("EnvMap", 3),
	];

	static readonly (string Slot, int Kind)[] TerrainSlots =
	[
		("BlendMap", 5), ("BaseMap0", 0), ("DetailMap0", 0), ("BumpMap0", 1), ("DetailBump0", 1), ("BaseMap1", 0), ("DetailMap1", 0), ("BumpMap1", 1), ("DetailBump1", 1),
		("BaseMap2", 0), ("DetailMap2", 0), ("BumpMap2", 1), ("DetailBump2", 1), ("BaseMap3", 0), ("DetailMap3", 0), ("BumpMap3", 1), ("DetailBump3", 1),
		("SelfIllumMap", 3), ("SelfIllumDetailMap", 0), ("EnvMap", 3),
	];

	static readonly Lazy<Texture> RedOnly = new( () => SolidTextures.Of( 255, 0, 0, 0 ) );

	static void SetDefaults( Material material, (string Slot, int Kind)[] slots )
	{
		foreach ( var (slot, kind) in slots )
		{
			material.SetParam( $"g_t{slot}", kind switch
			{
				0 => NeutralGrey.Value,
				1 => SolidTextures.FlatNormal,
				2 => SolidTextures.White,
				3 => SolidTextures.Transparent,
				4 => SolidTextures.Grey,
				_ => RedOnly.Value,
			} );
			material.SetParam( $"g_fl{slot}Srgb", 0f );
		}
	}

	// The halo3_shader slot a texture parameter goes to, or null for one it doesn't sample.
	internal static string TextureSlot( string name ) => name switch
	{
		"base_map" or "tex0_sampler" or "fur_hairs_map" => "BaseMap",
		"detail_map" or "fur_tint_map" => "DetailMap",
		"detail_map2" => "DetailMap2",
		"detail_map3" => "DetailMap3",
		"detail_map_overlay" => "DetailMapOverlay",
		"change_color_map" or "color_mask_map" or "blend_map" => "ChangeColorMap",
		"bump_map" => "BumpMap",
		"bump_detail_map" => "BumpDetailMap",
		"bump_detail_map2" => "BumpDetailMap2",
		"bump_detail_map3" => "BumpDetailMap3",
		"bump_detail_mask_map" => "BumpDetailMaskMap",
		"alpha_test_map" => "AlphaTestMap",
		"specular_mask_texture" => "SpecularMaskTexture",
		"material_texture" => "MaterialTexture",
		"self_illum_map" or "meter_map" or "noise_map_a" => "SelfIllumMap",
		"self_illum_detail_map" or "noise_map_b" => "SelfIllumDetailMap",
		"alpha_mask_map" => "AlphaMaskMap",
		"height_map" => "HeightMap",
		"overlay_map" => "OverlayMap",
		"overlay_detail_map" => "OverlayDetailMap",
		"environment_map" or "custom_cube" or "flat_environment_map" => "EnvMap",
		"opacity_texture" => "OpacityTexture",
		"warp_map" => "WarpMap",
		"material_map" => "MaterialMap",
		"interier" => "InteriorMap",
		"wall_map" => "WallMap",
		_ => null,
	};

	// halo3_terrain's slot for a terrain texture parameter (<name>_m_<material>).
	static string TerrainSlot( string name )
	{
		switch ( name )
		{
			case "blend_map": return "BlendMap";
			case "self_illum_map_m_1": return "SelfIllumMap";
			case "self_illum_detail_map_m_1": return "SelfIllumDetailMap";
			case "environment_map": return "EnvMap";
		}
		if ( name.Length < 5 || name[^4..^1] != "_m_" || name[^1] is < '0' or > '3' )
			return null;
		var m = name[^1];
		return name[..^4] switch
		{
			"base_map" => $"BaseMap{m}",
			"detail_map" => $"DetailMap{m}",
			"bump_map" => $"BumpMap{m}",
			"detail_bump" => $"DetailBump{m}",
			_ => null,
		};
	}

	// Reals by Halo name → halo3_shader parameter, with how many components it takes (1 scalar, 3 colour, 4 vector).
	internal static readonly (string Real, string Parameter, int Components)[] Reals =
	[
		("albedo_color", "g_vAlbedoColor", 4),
		("albedo_color2", "g_vAlbedoColor2", 4),
		("albedo_second_color", "g_vAlbedoColor2", 4),
		("albedo_color3", "g_vAlbedoColor3", 4),
		("neutral_gray", "g_vNeutralGray", 4),
		("bump_detail_coefficient", "g_flBumpDetailCoefficient", 1),
		("blend_alpha", "g_flBlendAlpha", 1),
		("height_scale", "g_flHeightScale", 1),
		("diffuse_coefficient", "g_flDiffuseCoefficient", 1),
		("specular_coefficient", "g_flSpecularCoefficient", 1),
		("roughness", "g_flRoughness", 1),
		("albedo_blend", "g_flAlbedoBlend", 1),
		("fresnel_color", "g_vFresnelColor", 3),
		("specular_tint", "g_vSpecularTint", 3),
		("analytical_specular_contribution", "g_flAnalyticalSpecular", 1),
		("analytical_roughness", "g_flAnalyticalRoughness", 1),
		("material_texture_black_roughness", "g_flMaterialTextureBlackRoughness", 1),
		("material_texture_black_specular_multiplier", "g_flMaterialTextureBlackSpecular", 1),
		("analytical_power", "g_flAnalyticalPower", 1),
		("area_specular_contribution", "g_flAreaSpecular", 1),
		("analytical_anti_shadow_control", "g_flAntiShadowControl", 1),
		("normal_specular_power", "g_flNormalSpecularPower", 1),
		("normal_specular_tint", "g_vNormalSpecularTint", 3),
		("glancing_specular_power", "g_flGlancingSpecularPower", 1),
		("glancing_specular_tint", "g_vGlancingSpecularTint", 3),
		("fresnel_curve_steepness", "g_flFresnelCurveSteepness", 1),
		("fresnel_coefficient", "g_flFresnelCoefficient", 1),
		("fresnel_curve_bias", "g_flFresnelCurveBias", 1),
		("albedo_specular_tint_blend", "g_flAlbedoSpecularTintBlend", 1),
		("rim_fresnel_coefficient", "g_flRimFresnelCoefficient", 1),
		("rim_fresnel_color", "g_vRimFresnelColor", 3),
		("rim_fresnel_power", "g_flRimFresnelPower", 1),
		("rim_coefficient", "g_flRimFresnelCoefficient", 1),
		("rim_tint", "g_vRimFresnelColor", 3),
		("rim_power", "g_flRimFresnelPower", 1),
		("env_tint_color", "g_vEnvTint", 3),
		("environment_map_specular_contribution", "g_flEnvContribution", 1),
		("env_roughness_scale", "g_flEnvRoughnessScale", 1),
		("self_illum_color", "g_vSelfIllumColor", 3),
		("self_illum_intensity", "g_flSelfIllumIntensity", 1),
		("channel_a", "g_vChannelA", 4),
		("channel_b", "g_vChannelB", 4),
		("channel_c", "g_vChannelC", 4),
		("meter_color_on", "g_vMeterColorOn", 3),
		("meter_color_off", "g_vMeterColorOff", 3),
		("meter_value", "g_flMeterValue", 1),
		("color_medium", "g_vPlasmaColorMedium", 4),
		("color_wide", "g_vPlasmaColorWide", 4),
		("color_sharp", "g_vPlasmaColorSharp", 4),
		("layer_depth", "g_flLayerDepth", 1),
		("layer_contrast", "g_flLayerContrast", 1),
		("texcoord_aspect_ratio", "g_flTexcoordAspectRatio", 1),
		("depth_darken", "g_flDepthDarken", 1),
		("layers_of_4", "g_flLayersOf4", 1),
		("overlay_tint", "g_vOverlayTint", 3),
		("overlay_intensity", "g_flOverlayIntensity", 1),
		("edge_fade_center_tint", "g_vEdgeFadeCenterTint", 3),
		("edge_fade_edge_tint", "g_vEdgeFadeEdgeTint", 3),
		("edge_fade_power", "g_flEdgeFadePower", 1),
		("opacity_fresnel_coefficient", "g_flOpacityFresnelCoefficient", 1),
		("opacity_fresnel_curve_steepness", "g_flOpacityFresnelSteepness", 1),
		("opacity_fresnel_curve_bias", "g_flOpacityFresnelBias", 1),
		("env_roughness_offset", "g_flEnvRoughnessOffset", 1),
		("blend_material_scale", "g_flMuxBlendScale", 1),
		("blend_material_offset", "g_flMuxBlendOffset", 1),
		("fur_deep_color", "g_vFurDeepColor", 3),
		("fur_tint_color", "g_vFurTintColor", 3),
		("fur_intensity", "g_flFurIntensity", 1),
		("fur_alpha_scale", "g_flFurAlphaScale", 1),
		("fur_shear_x", "g_flFurShearX", 1),
		("fur_shear_y", "g_flFurShearY", 1),
		("fur_fix", "g_flFurFix", 1),
		("warp_amount_x", "g_flWarpAmountX", 1),
		("warp_amount_y", "g_flWarpAmountY", 1),
		("wet_material_dim_coefficient", "g_flWetDimCoeff", 1),
		("wet_material_dim_tint", "g_vWetDimTint", 3),
		("wet_sheen_reflection_contribution", "g_flWetSheenContrib", 1),
		("wet_sheen_reflection_tint", "g_vWetSheenTint", 3),
		("wet_sheen_thickness", "g_flWetSheenThickness", 1),
		("specular_mask_tweak_weight", "g_flWetSpecMaskTweak", 1),
		("surface_tilt_tweak_weight", "g_flWetSurfaceTilt", 1),
		("sphere_radius", "g_flSphereRadius", 1),
		("sphere_height", "g_flSphereHeight", 1),
		("mask_threshold", "g_flInteriorMaskThreshold", 1),
		("thin_shell_height", "g_flThinShellHeight", 1),
		("hole_radius", "g_flInteriorExtent", 1),
		("box_size", "g_flInteriorExtent", 1),
		("fog_factor", "g_flInteriorFogFactor", 1),
		("fog_top_color", "g_vInteriorFogTop", 3),
		("fog_bottom_color", "g_vInteriorFogBottom", 3),
	];

	static void SetReal( Material material, string parameter, int components, System.Numerics.Vector4 v )
	{
		switch ( components )
		{
			case 1: material.SetParam( parameter, v.X ); break;
			case 3: material.SetParam( parameter, new Vector3( v.X, v.Y, v.Z ) ); break;
			default: material.SetParam( parameter, new Vector4( v.X, v.Y, v.Z, v.W ) ); break;
		}
	}

	// A texture into a slot with its transform (and time-driven scroll) and sRGB flag; a missing bitmap leaves the slot's neutral default.
	void SetTexture( Material material, string slot, ShaderTexture texture, ShaderTag tag )
	{
		SetTransform( material, $"g_v{slot}", texture, tag );
		if ( texture.Bitmap is null )
			return;

		// The AR compass's default is 9, outside its eight selectable frames.
		if ( slot == "SelfIllumMap" && WeaponDisplay.Register( mount.Ident, material, texture, tag ) )
			texture = texture with { BitmapIndex = 0 };
		var loaded = Texture.Load( mount.TexturePath( texture.Bitmap.Path, Math.Max( 0, texture.BitmapIndex ) ) );
		if ( loaded is null || loaded.IsError )
			return;
		// Cube maps go only to the env map slot, and it takes only cube maps (a 2D bitmap there reflects nothing).
		if ( IsCube( texture.Bitmap, texture.BitmapIndex ) != (slot == "EnvMap") )
			return;
		material.SetSlotTexture( slot, loaded, ShaderBitmaps.IsSrgb( texture.Bitmap, texture.BitmapIndex ) );
		// A bump map in an unsigned format (the Wraith's DXT5 one) is read as it comes, as MCC's albedo pass samples it (halo3_shader's H3BumpNormal).
		if ( slot.Contains( "Bump", StringComparison.Ordinal ) && !slot.EndsWith( "MaskMap", StringComparison.Ordinal ) )
			material.SetParam( $"g_fl{slot}Unsigned", ShaderBitmaps.IsSignedBump( texture.Bitmap, texture.BitmapIndex ) ? 0f : 1f );
		if ( slot == "DetailMap" && ((texture.AddressMode & 3) == 3 || ((texture.AddressMode >> 4) & 3) == 3) )
			material.SetParam( "g_flDetailMapClamp", 1f );
		if ( slot == "EnvMap" )
			material.SetParam( "g_flHasEnvMap", 1f );
	}

	// The bindless index parameter of mux's texture array for a slot (its base, detail and bump maps are arrays whose layer the material map picks).
	static string MuxArray( string slot ) => slot switch
	{
		"BaseMap" => "g_flMuxBaseArray",
		"DetailMap" => "g_flMuxDetailArray",
		"BumpMap" => "g_flMuxBumpArray",
		_ => null,
	};

	// A mux texture array by bindless index, with the slot's transform, sRGB flag and (for the bump) unsigned flag.
	void SetMuxArray( Material material, string slot, string parameter, ShaderTexture texture, ShaderTag tag )
	{
		SetTransform( material, $"g_v{slot}", texture, tag );
		var loaded = Texture.Load( mount.TexturePath( texture.Bitmap.Path, Math.Max( 0, texture.BitmapIndex ) ) );
		if ( loaded is null || loaded.IsError )
			return;
		material.SetSrgbTexture( parameter, $"{parameter}Srgb", loaded, ShaderBitmaps.IsSrgb( texture.Bitmap, texture.BitmapIndex ) );
		if ( slot == "BumpMap" )
			material.SetParam( "g_flMuxBumpArrayUnsigned", ShaderBitmaps.IsSignedBump( texture.Bitmap, texture.BitmapIndex ) ? 0f : 1f );
	}

	// The self-illumination's time-driven pulses, which halo3_shader evaluates with g_flTime: a value overlay on self_illum_intensity, and a colour overlay on self_illum_color whose gradient goes as up to four stops (ShaderOverlay.TimeWave).
	static void SetSelfIllumWaves( Material material, ShaderTag tag )
	{
		foreach ( var overlay in tag?.Overlays ?? [] )
		{
			if ( overlay.TimeWave is not { } wave )
				continue;
			if ( overlay.Type == 0 && overlay.Target == "self_illum_intensity" )
			{
				// A clamping function holds its curve to 0-1, so the value stays within its output range (Zanzibar's gate blink curve runs -2 to 10).
				var f = new Gen3Function( overlay.Function );
				var (low, high) = f.Clamps ? (MathF.Min( f.Minimum, f.Maximum ), MathF.Max( f.Minimum, f.Maximum )) : (float.MinValue, float.MaxValue);
				material.SetParam( "g_vSelfIllumPulse", new Vector4( wave.Offset, wave.Scale, low, high ) );
				material.SetParam( "g_vSelfIllumPulseWave", new Vector4( wave.Period, wave.Frequency, wave.Phase, wave.Kind ) );
			}
			else if ( overlay.Type == 1 && overlay.Target == "self_illum_color" )
			{
				var stops = new Gen3Function( overlay.Function ).GradientStops;
				if ( stops.Length == 0 )
					continue;
				for ( var i = 0; i < 4; i++ )
				{
					var c = Gen3Function.ToVector( stops[Math.Min( i, stops.Length - 1 )] );
					material.SetParam( $"g_vSelfIllumColorStop{i}", new Vector4( c.X, c.Y, c.Z, 1 ) );
				}
				material.SetParam( "g_vSelfIllumColorCurve", new Vector4( wave.Offset, wave.Scale, stops.Length, 0 ) );
				material.SetParam( "g_vSelfIllumColorWave", new Vector4( wave.Period, wave.Frequency, wave.Phase, wave.Kind ) );
			}
		}
	}

	// <prefix>Xform (scale u, scale v, offset u, offset v) and <prefix>Scroll from the time-driven translation overlays on it (types 5 x, 6 y): the offset runs from the function's start to its end each period (an identity function or a periodic slide), which halo3_shader turns into a speed (xy) over a repeat range (zw).
	void SetTransform( Material material, string prefix, ShaderTexture texture, ShaderTag tag )
	{
		var t = texture.Transform;
		var scroll = Vector4.Zero;
		foreach ( var overlay in tag?.Overlays ?? [] )
		{
			if ( overlay.Target != texture.Name || overlay.Type is not (5 or 6) || overlay.TimeWave?.Ramp is not { } line || line.To == line.From )
				continue;
			var range = line.To - line.From;
			if ( overlay.Type == 5 )
			{
				t.Z = line.From;
				scroll.x = range / line.Period;
				scroll.z = range;
			}
			else
			{
				t.W = line.From;
				scroll.y = range / line.Period;
				scroll.w = range;
			}
		}
		material.SetParam( $"{prefix}Xform", new Vector4( t.X, t.Y, t.Z, t.W ) );
		material.SetParam( $"{prefix}Scroll", scroll );

		// The other time-driven transform overlays (waves that aren't ramps, curves, scales) run on the CPU (Animate).
		var animated = new List<(int, float, Gen3Function)>();
		foreach ( var overlay in tag?.Overlays ?? [] )
		{
			if ( overlay.Target != texture.Name || overlay.Type is < 2 or > 6 || !string.IsNullOrEmpty( overlay.Input ) || overlay.Period <= 0 )
				continue;
			if ( overlay.Type is 5 or 6 && overlay.TimeWave?.Ramp is { } ramp && ramp.To != ramp.From )
				continue;
			var function = new Gen3Function( overlay.Function );
			if ( !function.IsEmpty && !function.IsColor )
				animated.Add( (overlay.Type, overlay.Period, function) );
		}
		if ( animated.Count > 0 )
			lock ( Created )
				Animated.Add( new AnimatedTransform( material, tag.Tag.Cache, $"{prefix}Xform", new Vector4( t.X, t.Y, t.Z, t.W ), animated ) );
	}

	readonly Dictionary<CacheFile, float> Exposures = new();

	// The map's fixed exposure in stops (LightmapBrightness.Exposure: its camera fx's auto exposure target for its average lightmap light).
	public float CameraExposure( CacheFile cache )
	{
		if ( cache is null )
			return LightmapBrightness.DefaultExposureStops;
		lock ( Exposures )
		{
			if ( !Exposures.TryGetValue( cache, out var stops ) )
				Exposures[cache] = stops = LightmapBrightness.Exposure( cache ).Stops;
			return stops;
		}
	}

	// Gives a live renderer its scene's map's exposure and fog (halo3_shader's Halo3SceneLook): a model shared between maps has materials made from the first map with its tags, whose exposure and fog may be another map's (Last Resort's vehicles came out at 005_intro's 3.3 stops).
	// positionScale > 0: the renderer is drawn that many times smaller than it is (an object in the 3D skybox's scene). on false: the values without the switch (a scene's, for the objects whose records turn it on). writeFog false lets main-scene renderers inherit live blended fog from Scene.RenderAttributes.
	public void SetSceneLook( RenderAttributes attributes, CacheFile cache, float positionScale = 0, bool on = true, Gen3Atmosphere atmosphereOverride = null, bool writeFog = true )
	{
		if ( attributes is null || cache is null )
			return;
		if ( on )
			attributes.Set( "Halo3SceneLook", 1f );
		attributes.Set( "Halo3SceneExposureStops", CameraExposure( cache ) );
		if ( !writeFog && positionScale <= 0 )
			return;
		if ( (atmosphereOverride ?? Atmosphere( cache )) is { } fog )
			fog.Apply( attributes, positionScale );
		else
			attributes.Set( "Halo3FogScale", new Vector2( 1, 0 ) );
	}

	// Sets atmosphere fog and look mode on a halo3_particle.shader material (particles, light volumes, beams, contrails, cheap particles).
	public void ApplyEffectFog( Material material, bool fog, CacheFile cache, bool extinctionOnly = false )
	{
		material.Set( "g_flFog", fog ? (extinctionOnly ? 2f : 1f) : 0f );
		if ( cache?.Game.Look == Gen3Look.Reach )
			material.Set( "g_flReachLook", 1f );
		else if ( fog && Atmosphere( cache ) is { } atmosphere )
			atmosphere.Apply( material );
	}

	readonly Dictionary<CacheFile, Gen3Atmosphere> Atmospheres = new();

	// The map's atmosphere fog (its most used skya setting), or null for none; Reach fogs with its fogg height fog instead (ReachFog).
	public Gen3Atmosphere Atmosphere( CacheFile cache )
	{
		if ( cache is null || cache.Game.Look != Gen3Look.Halo3 )
			return null;
		lock ( Atmospheres )
		{
			if ( !Atmospheres.TryGetValue( cache, out var fog ) )
				Atmospheres[cache] = fog = Gen3Atmosphere.ForScenario( cache );
			return fog;
		}
	}
}

// Halo 3's atmosphere fog for halo3_shader: one skya atmosphere setting's Rayleigh/Mie scattering, applied per pixel.
// MCC picks the setting per cluster; this takes the one most clusters use for the whole map, setting 0 when no cluster names one (Valhalla's live AtmosphereVS constants are its setting 0).
sealed class Gen3Atmosphere
{
	public string Name { get; init; }
	public Vector4 Sun { get; init; }
	public Vector4 SunColor { get; init; }
	public Vector4 Mie { get; init; }
	public Vector4 Rayleigh { get; init; }
	public Vector4 RayleighTheta { get; init; }
	public Vector4 MieTheta { get; init; }

	// Flags (bit 0 enable, 1 override the real sun, 2 patchy fog) and the patchy fog's sheet density, the heights its intensity is full and half at (world units) and its wind.
	public uint Flags { get; init; }
	public float SeaLevel { get; init; }
	public float SheetDensity { get; init; }
	public float FullIntensityHeight { get; init; }
	public float HalfIntensityHeight { get; init; }
	public Vector3 Wind { get; init; }
	public bool PatchyFog => (Flags & 1) != 0 && (Flags & 4) != 0 && SheetDensity > 0.001f;

	// A setting of the scenario's sky atmosphere, or null.
	public static Gen3Atmosphere ForSetting( CacheFile cache, int index ) => FromSetting( SkyAtmosphereTag.Setting( cache, index ) );

	// positionScale > 0: positions are drawn that many times smaller than they are (a 3D skybox's).
	public void Apply( Material material, float positionScale = 0 )
	{
		material.SetParam( "g_vFogSun", Sun );
		material.SetParam( "g_vFogSunColor", SunColor );
		material.SetParam( "g_vFogMie", Mie );
		material.SetParam( "g_vFogRayleigh", Rayleigh );
		material.SetParam( "g_vFogRayleighTheta", RayleighTheta );
		material.SetParam( "g_vFogMieTheta", MieTheta );
		material.SetParam( "g_vFogScale", new Vector2( (positionScale > 0 ? positionScale : 1) / Halo3Mount.WorldScale, 1 ) );
	}

	// The same as scene attributes (Gen3Materials.SetSceneLook).
	public void Apply( RenderAttributes attributes, float positionScale = 0 )
	{
		attributes.Set( "Halo3FogSun", Sun );
		attributes.Set( "Halo3FogSunColor", SunColor );
		attributes.Set( "Halo3FogMie", Mie );
		attributes.Set( "Halo3FogRayleigh", Rayleigh );
		attributes.Set( "Halo3FogRayleighTheta", RayleighTheta );
		attributes.Set( "Halo3FogMieTheta", MieTheta );
		attributes.Set( "Halo3FogScale", new Vector2( (positionScale > 0 ? positionScale : 1) / Halo3Mount.WorldScale, 1 ) );
	}

	// The setting most of the scenario's clusters use.
	public static Gen3Atmosphere ForScenario( CacheFile cache ) => FromSetting( SkyAtmosphereTag.Dominant( cache ) );

	// One atmosphere setting, as Halo 3 builds its constants: the sun's colour with its luminance replaced by the intensity (colour * intensity / Y709( colour ); Valhalla's 1.659), its direction from the pitch as an angle from straight up.
	public static Gen3Atmosphere FromSetting( AtmosphereSetting s )
	{
		if ( s is null )
			return null;
		var pitch = s.Pitch * MathF.PI / 180;
		var heading = s.Heading * MathF.PI / 180;
		var sun = new Vector3( MathF.Cos( heading ) * MathF.Sin( pitch ), MathF.Sin( heading ) * MathF.Sin( pitch ), MathF.Cos( pitch ) ).Normal;
		var tint = s.Color;
		var luminance = 0.212656f * tint.X + 0.715158f * tint.Y + 0.0721856f * tint.Z;
		var color = tint * (luminance > 1e-6f ? s.Intensity / luminance : 0);
		var g = s.SunPhaseFunction;
		Vector4 V( System.Numerics.Vector3 v, float w ) => new( v.X, v.Y, v.Z, w );
		return new Gen3Atmosphere
		{
			Name = s.Name,
			Sun = new Vector4( sun.x, sun.y, sun.z, s.DistanceBias ),
			SunColor = V( color, s.MaxFogThickness ),
			Mie = V( s.BetaP, s.SunPhaseFunction ),
			Rayleigh = V( s.BetaM, s.SeaLevel ),
			RayleighTheta = V( s.BetaMThetaPrefix, s.RayleighHeightScale ),
			MieTheta = V( s.BetaPThetaPrefix * (1 - g * g), s.MieHeightScale ),
			Flags = s.Flags,
			SeaLevel = s.SeaLevel,
			SheetDensity = s.SheetDensity,
			FullIntensityHeight = s.FullIntensityHeight,
			HalfIntensityHeight = s.HalfIntensityHeight,
			Wind = new Vector3( s.WindDirection.X, s.WindDirection.Y, s.WindDirection.Z ),
		};
	}
}
