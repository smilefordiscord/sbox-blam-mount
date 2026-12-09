using CeLight = global::Blam.Halo1.ObjectLight;
using NVector3 = System.Numerics.Vector3;

namespace Sandbox.Mounting.Blam;

// halo1_model lit by the mount rather than by its own sky light: a Halo CE object light on a renderer's attributes, wherever the model is (CE's levels, or a CE model a game puts in a Halo 2 or Halo 3 level).
static class CeModelLighting
{
	public const string AmbientAttribute = "HaloObjectAmbient";
	const string Light0Attribute = "HaloObjectLight0";
	const string ToLight0Attribute = "HaloObjectToLight0";
	const string Light1Attribute = "HaloObjectLight1";
	const string ToLight1Attribute = "HaloObjectToLight1";
	const string ReflectionAttribute = "HaloObjectReflection";

	// tintIsRow (ambient w = 2) tells the shader the renderer's tint is still its lighting table row, for the change colours.
	public static void Apply( RenderAttributes attributes, CeLight light, bool tintIsRow = false )
	{
		attributes.Set( AmbientAttribute, new Vector4( (Vector3)light.Ambient, tintIsRow ? 2 : 1 ) );
		attributes.Set( Light0Attribute, (Vector3)light.Light0 );
		attributes.Set( ToLight0Attribute, (Vector3)light.ToLight0 );
		attributes.Set( Light1Attribute, (Vector3)light.Light1 );
		attributes.Set( ToLight1Attribute, (Vector3)light.ToLight1 );
		attributes.Set( ReflectionAttribute, (Vector3)light.Reflection );
	}

	// Takes the light away, so the shader goes back to its own.
	public static void Release( RenderAttributes attributes ) => attributes.Set( AmbientAttribute, Vector4.Zero );

	// Halo CE's reflection tint for the ground light C that gives this ambient and main light (0.4 C + 0.03 and C), the ground's colour taken as white.
	public static NVector3 GroundReflection( NVector3 ambient, NVector3 main )
	{
		var ground = Saturate( (ambient + main - new NVector3( 0.03f )) / 1.4f );
		var luminance = NVector3.Dot( ground, new NVector3( 0.299f, 0.587f, 0.114f ) );
		return Saturate( 2 * ground + new NVector3( 0.25f ) ) * Math.Clamp( 1.5f * luminance + 0.25f, 0, 1 );
	}

	static NVector3 Saturate( NVector3 v ) => NVector3.Clamp( v, NVector3.Zero, NVector3.One );
}
