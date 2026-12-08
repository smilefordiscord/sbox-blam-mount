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
