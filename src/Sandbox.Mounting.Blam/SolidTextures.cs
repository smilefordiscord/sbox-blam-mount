namespace Sandbox.Mounting.Blam;

// One-pixel textures for material inputs a tag leaves empty: materials made at runtime bind an error texture to any input that isn't set, rather than the shader's declared default.
static class SolidTextures
{
	static readonly Lazy<Texture> _white = new( () => Of( 255, 255, 255, 255 ) );
	static readonly Lazy<Texture> _grey = new( () => Of( 128, 128, 128, 255 ) );
	static readonly Lazy<Texture> _flatNormal = new( () => Of( 128, 128, 255, 255 ) );
	static readonly Lazy<Texture> _transparent = new( () => Of( 0, 0, 0, 0 ) );

	public static Texture White => _white.Value;
	public static Texture Grey => _grey.Value;
	public static Texture FlatNormal => _flatNormal.Value;
	public static Texture Transparent => _transparent.Value;

	// A new one-pixel texture of the colour.
	public static Texture Of( byte r, byte g, byte b, byte a ) =>
		Texture.Create( 1, 1 ).WithData( new[] { r, g, b, a } ).WithStaticUsage().Finish();
}
