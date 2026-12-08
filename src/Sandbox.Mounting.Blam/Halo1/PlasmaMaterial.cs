using Blam.Halo1;
using Blam.Halo1.Tags;

namespace Sandbox.Mounting.Blam.Halo1;

/// <summary>
/// Builds s&amp;box materials for Halo CE's plasma shaders (shader_transparent_plasma): the shield
/// shells of elites, the cyborg, the monitor and sentinels, drawn by halo1_plasma.shader and driven
/// by the object's functions (the <c>HaloFunctionA-D</c> attributes). Registered per tag as
/// <c>mount://haloce/&lt;shader tag path&gt;.vmat</c> for a game to draw over a model (a second renderer
/// with the material as its override), and built for model geometry that uses one.
/// </summary>
/// <remarks>
/// The noise maps are 3D bitmaps (the stock one is 32x32x32 A8Y8), bound as bindless volume textures.
/// </remarks>
static class PlasmaMaterial
{
	public const string ShaderPath = "shaders/halo1_plasma.shader";

	public static Material Create( HaloCeMount host, string name, CacheFile cache, TagEntry shaderTag )
	{
		var shader = new ShaderTransparentPlasmaTag( cache, shaderTag );
		var material = Material.Create( name, ShaderPath ).AsTranslucent();
		if ( material is null )
			return null;

		SetNoise( host, material, shader.PrimaryNoiseMap, "g_flPrimaryNoiseVolume" );
		SetNoise( host, material, shader.SecondaryNoiseMap, "g_flSecondaryNoiseVolume" );

		material.Set( "g_vPrimaryAnimation", new Vector4( (Vector3)shader.PrimaryAnimationDirection, shader.PrimaryAnimationPeriod ) );
		material.Set( "g_vSecondaryAnimation", new Vector4( (Vector3)shader.SecondaryAnimationDirection, shader.SecondaryAnimationPeriod ) );
		material.Set( "g_vNoiseScale", new Vector2( shader.PrimaryNoiseMapScale, shader.SecondaryNoiseMapScale ) );

		material.Set( "g_vPerpendicularPlasma", new Vector4( (Vector3)shader.PerpendicularTint, shader.PerpendicularBrightness ) );
		material.Set( "g_vParallelPlasma", new Vector4( (Vector3)shader.ParallelTint, shader.ParallelBrightness ) );
		material.Set( "g_vPlasmaTint", Vector3.One );

		// Without a source the shell is at full intensity and not pushed out.
		material.Set( "g_vPlasmaSources", new Vector2( (float)shader.IntensitySource, (float)shader.OffsetSource ) );
		material.Set( "g_flPlasmaIntensityExponent", shader.IntensityExponent );
		material.Set( "g_vPlasmaOffset", new Vector2( shader.OffsetAmount * HaloCeMount.WorldScale, shader.OffsetExponent ) );
		material.Set( "g_flPlasmaWorldScale", HaloCeMount.WorldScale );

		return material;
	}

	// Binds a 3D noise volume by bindless index; without one (a load failure) the shader reads flat grey.
	static void SetNoise( HaloCeMount host, Material material, TagEntry bitmapTag, string volumeParam )
	{
		var volume = MaterialTextures.Load( host, material, bitmapTag, 0 );
		material.SetBindless( volumeParam, volume is { Depth: > 1 } ? volume : null );
	}
}

/// <summary>
/// Loads a plasma shader tag as a material.
/// </summary>
sealed class PlasmaMaterialLoader( string mapPath, uint tagId ) : HaloCeLoader
{
	protected override object Load()
	{
		var cache = Host.GetCache( mapPath );
		var tag = cache.GetTag( tagId );
		return tag is null ? null : PlasmaMaterial.Create( Host, Path, cache, tag );
	}
}
