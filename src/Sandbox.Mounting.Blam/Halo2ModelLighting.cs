using H2Light = global::Blam.Halo2.ObjectLight;

namespace Sandbox.Mounting.Blam;

// halo2_opaque lit by the mount rather than by its fallback: a Halo 2 object light on a renderer's attributes, wherever the model is (Halo 2's levels, or a Halo 2 model a game puts in a Halo CE or Halo 3 level).
static class Halo2ModelLighting
{
	public const string AmbientAttribute = "HaloObjectAmbient";
	const string DirectAttribute = "HaloObjectDirect";
	const string ToDirectAttribute = "HaloObjectToDirect";
	const string IndirectAttribute = "HaloObjectIndirect";
	const string ToIndirectAttribute = "HaloObjectToIndirect";
	const string ScaleAttribute = "HaloObjectLightScale";

	public static void Apply( RenderAttributes attributes, H2Light light, float scale = 1 )
	{
		attributes.Set( AmbientAttribute, new Vector4( (Vector3)light.Ambient, 1 ) );
		attributes.Set( DirectAttribute, (Vector3)light.Direct );
		attributes.Set( ToDirectAttribute, (Vector3)light.ToDirect );
		attributes.Set( IndirectAttribute, (Vector3)light.Indirect );
		attributes.Set( ToIndirectAttribute, (Vector3)light.ToIndirect );
		attributes.Set( ScaleAttribute, scale );
	}

	// Takes the light away, so the shader goes back to its fallback.
	public static void Release( RenderAttributes attributes )
	{
		attributes.Set( AmbientAttribute, Vector4.Zero );
		attributes.Set( ScaleAttribute, 1f );
	}
}
