namespace Sandbox.Mounting.Blam;

// Shaders more than one game draws with.
static class SharedShaders
{
	// Contrails (CE's and Halo 2's).
	public const string Contrail = "shaders/halo1_contrail.shader";

	// Sprites in Halo's gamma space blend (CE's and Halo 2's particles and effect sprites).
	public const string Sprite = "shaders/halo1_sprite.shader";

	// Lens flares (Halo 2's and Halo 3's).
	public const string LensFlare = "shaders/halo2_lens_flare.shader";

	// The depth prepass that keeps a translucent model from showing its own back faces (CE's and Halo 2's).
	public const string DepthPrepass = "shaders/halo2_depth_prepass.shader";
}
