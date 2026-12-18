using System.Runtime.CompilerServices;

namespace Sandbox.Mounting.Blam;

// Material helpers for Borealis, s&box's renderer.
static class Borealis
{
	static readonly ConditionalWeakTable<Material, Dictionary<string, Texture>> BindlessHeld = new();
	static readonly ConditionalWeakTable<Model, Material[]> ModelMaterialsHeld = new();

	// Keeps the managed Material wrappers a runtime model's meshes and material groups were built with alive as long as
	// the Model is. Mesh/ModelBuilder pass only raw native IMaterial handles, and NativeResourceCache holds Materials
	// weakly: if a Material made with Material.Create is collected before Borealis reads the model's draws (e.g. a
	// weapon preview model preloaded before being spawned), Material.FromNative constructs a fresh wrapper without
	// MadeFromShader or SetInCode, which Borealis tries to load from disk and draws as the red error shader, while
	// FrameCopyReaders, MaterialParamTable and BindlessHeld also lose their entries.
	public static Model HoldMaterials( this Model model, IEnumerable<Material> materials = null )
	{
		if ( model is null )
			return null;

		var held = new HashSet<Material>();
		foreach ( var m in model.Materials )
		{
			if ( m is not null )
				held.Add( m );
		}
		if ( materials is not null )
		{
			foreach ( var m in materials )
			{
				if ( m is not null )
					held.Add( m );
			}
		}
		if ( held.Count > 0 )
			ModelMaterialsHeld.AddOrUpdate( model, held.ToArray() );
		return model;
	}

	public static Model HoldMaterial( this Model model, Material material ) =>
		material is null ? model : model.HoldMaterials( [material] );

	// Borealis draws a material in its opaque passes and depth prepass unless F_TRANSLUCENT (declared by our blending shaders) says it blends; its value is all it reads from a shader shipped as source.
	public static Material AsTranslucent( this Material material )
	{
		material?.SetFeature( "F_TRANSLUCENT", 1 );
		return material;
	}

	// Whether Borealis gives the texture an sRGB view, at its bindless index + 1: formats with an sRGB pair (RGBA8, BGRA8, BC1-3, BC7) do, the rest hold the linear view there too.
	public static bool HasSrgbView( Texture texture ) => texture is not null && texture.ImageFormat is ImageFormat.RGBA8888 or ImageFormat.RGBX8888
		or ImageFormat.RGBA8888_LINEAR or ImageFormat.LINEAR_RGBA8888 or ImageFormat.BGRA8888 or ImageFormat.BGRX8888 or ImageFormat.BGRA8888_LINEAR
		or ImageFormat.BGRX8888_LINEAR or ImageFormat.LINEAR_BGRA8888 or ImageFormat.LINEAR_BGRX8888
		or ImageFormat.DXT1 or ImageFormat.DXT1_ONEBITALPHA or ImageFormat.DXT3 or ImageFormat.DXT5 or ImageFormat.BC7;

	// Binds a texture's bindless index to a material float parameter while keeping the texture strongly referenced for the material's lifetime.
	public static void SetBindless( this Material material, string name, Texture texture )
	{
		if ( material is null )
			return;
		var held = BindlessHeld.GetOrCreateValue( material );
		bool had;
		lock ( held )
		{
			had = held.ContainsKey( name );
			if ( texture is not null )
				held[name] = texture;
			else
				held.Remove( name );
		}
		material.Set( name, texture is null ? -1f : (float)texture.Index );
		material.AskForMips( name, texture, had );
	}

	// Draws ask texture streaming for the mips of the textures their material holds by name (BackendMaterial.Asks), and a bindless texture isn't held by name, so it stays at its smallest mips unless the material also holds it under a name no shader declares (which binds nothing).
	// Only textures with mips can stream; had (a texture was held for this name) swaps the last one for White, as clearing a texture set in code makes the material's draw copy again.
	public static void AskForMips( this Material material, string name, Texture texture, bool had )
	{
		if ( texture is { Mips: > 1 } )
			material.Set( AskPrefix + name, texture );
		else if ( had )
			material.Set( AskPrefix + name, Texture.White );
	}

	const string AskPrefix = "g_tStreamAsk_";
}
