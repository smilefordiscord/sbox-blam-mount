namespace Sandbox.Mounting.Blam;

// What differs under Borealis, s&box's renderer since December 2026.
static class Borealis
{
	public static bool Active => _active ??= AppDomain.CurrentDomain.GetAssemblies().Any( a => a.GetName().Name == "Borealis.Backend" );
	static bool? _active;

	// Borealis draws a material in its opaque passes and depth prepass unless F_TRANSLUCENT (declared by our blending shaders) says it blends; its value is all it reads from a shader shipped as source.
	public static Material AsTranslucent( this Material material )
	{
		material?.SetFeature( "F_TRANSLUCENT", 1 );
		return material;
	}
}
