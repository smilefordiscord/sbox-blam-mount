namespace Sandbox.Mounting.Blam.Halo2;

/// <summary>
/// Halo 2's sky drawn in Halo's gamma space: the frame taken to gamma space just before the sky's first layer and back
/// just after the last (halo2_sky_gamma.shader). In between, the layers write gamma space colours
/// (halo2_transparent.shader, while their renderers have <see cref="LayerAttribute"/> set), so their ordinary blending
/// is Halo's.
/// </summary>
/// <remarks>
/// <para>Halo blends every layer in its gamma space frame buffer. Blending in s&amp;box's linear frame instead changed
/// how a partly transparent layer mixes with what's behind it: Lockout's grey mountain clouds brightened the dark
/// rock too much and barely darkened the snow (a solid wisp, where MCC's are a thin veil), and premultiplied soft
/// edges darkened by their coverage^2.2 (a dark band where the mountains fade out over the floor below them). The
/// layers also add to one another, which a gamma space add against s&amp;box's frame copy (taken once, before them)
/// couldn't do.</para>
/// <para>The conversions are steps of <see cref="SceneUpkeep"/>'s list before the transparent things
/// (<see cref="AddSteps"/>), with the layers drawn between them.</para>
/// </remarks>
static class SkyGamma
{
	public const string ShaderPath = "shaders/halo2_sky_gamma.shader";

	/// <summary>
	/// The renderer attribute that makes a sky layer write gamma space colours (1) rather than linear ones.
	/// </summary>
	public const string LayerAttribute = "HaloSkyGamma";

	const string FrameAttribute = "HaloSkyGammaFrame";

	// One material per direction, so a list's blit reads the list's own attributes (its grab).
	static Material _toGammaMaterial, _toLinearMaterial;

	// On the main thread (rendering isn't).
	static Material MaterialFor( bool toLinear )
	{
		if ( toLinear )
			return _toLinearMaterial ??= Make( "halo2/sky_gamma_to_linear.vmat", 1 );
		return _toGammaMaterial ??= Make( "halo2/sky_gamma.vmat", 0 );

		static Material Make( string name, float toLinear )
		{
			var material = Material.Create( name, ShaderPath );
			material?.Set( "g_flToLinear", toLinear );
			return material;
		}
	}

	// A command list's steps taking the frame to gamma space (or back to linear).
	public static void AddSteps( List<HaloStageDraws.Step> steps, bool toLinear )
	{
		if ( MaterialFor( toLinear ) is not { } material )
			return;

		steps.Add( HaloStageDraws.Step.Grab( FrameAttribute ) );
		steps.Add( HaloStageDraws.Step.Blit( material ) );
	}
}
