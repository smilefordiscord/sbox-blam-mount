using System.Runtime.CompilerServices;

namespace Sandbox.Mounting.Blam;

// What differs under Borealis, s&box's renderer since December 2026.
static class Borealis
{
	public static bool Active => _active ??= AppDomain.CurrentDomain.GetAssemblies().Any( a => a.GetName().Name == "Borealis.Backend" );
	static bool? _active;
	static readonly ConditionalWeakTable<Material, Dictionary<string, Texture>> BindlessHeld = new();

	// Borealis draws a material in its opaque passes and depth prepass unless F_TRANSLUCENT (declared by our blending shaders) says it blends; its value is all it reads from a shader shipped as source.
	public static Material AsTranslucent( this Material material )
	{
		material?.SetFeature( "F_TRANSLUCENT", 1 );
		return material;
	}

	// Whether Borealis gives the texture an sRGB view, at its bindless index + 1: formats with an sRGB pair (RGBA8, BGRA8, BC1-3, BC7) do, the rest hold the linear view there too.
	public static bool HasSrgbView( Texture texture ) => Active && texture is not null && texture.ImageFormat is ImageFormat.RGBA8888 or ImageFormat.RGBX8888
		or ImageFormat.RGBA8888_LINEAR or ImageFormat.LINEAR_RGBA8888 or ImageFormat.BGRA8888 or ImageFormat.BGRX8888 or ImageFormat.BGRA8888_LINEAR
		or ImageFormat.BGRX8888_LINEAR or ImageFormat.LINEAR_BGRA8888 or ImageFormat.LINEAR_BGRX8888
		or ImageFormat.DXT1 or ImageFormat.DXT1_ONEBITALPHA or ImageFormat.DXT3 or ImageFormat.DXT5 or ImageFormat.BC7;

	// Binds a texture's bindless index to a material float parameter while keeping the texture strongly referenced for the material's lifetime.
	public static void SetBindless( this Material material, string name, Texture texture )
	{
		if ( material is null )
			return;
		var held = BindlessHeld.GetOrCreateValue( material );
		lock ( held )
		{
			if ( texture is not null )
				held[name] = texture;
			else
				held.Remove( name );
		}
		material.Set( name, texture is null ? -1f : (float)texture.Index );
	}
}
