using System.Runtime.CompilerServices;
using Sandbox.Internal;

namespace Sandbox.Mounting.Blam;

// Borealis copies the frame for a translucent draw only when its object asks (SceneObject.Flags.WantsFrameBufferCopy), and a material made from a source shader never asks, so the shaders sampling g_tFrameBufferCopyTexture read black: this flags every renderer drawing a registered reader material, each frame.
sealed class FrameCopyReaders : Component, Component.ExecuteInEditor, IPreRenderSubscriber
{
	static readonly ConditionalWeakTable<Material, object> Readers = new();

	// Whether a model draws a reader: its materials are made (and registered) before it is built, so the answer never changes.
	static readonly ConditionalWeakTable<Model, object> ModelReads = new();
	static readonly object Yes = new(), No = new();

	// Marks a material whose shader samples g_tFrameBufferCopyTexture, or does only while the given feature is on (read when a model is first checked).
	public static void Register( Material material, string feature = null )
	{
		if ( material is null )
			return;

		Readers.AddOrUpdate( material, feature ?? Yes );
		Watch();
	}

	public static bool Reads( Material material ) => material is not null && Readers.TryGetValue( material, out var reader ) && ( reader is not string feature || material.GetFeature( feature ) != 0 );

	static bool Reads( Model model )
	{
		if ( model is null || model.IsError )
			return false;

		if ( ModelReads.TryGetValue( model, out var known ) )
			return known == Yes;

		var reads = false;
		foreach ( var material in model.Materials )
		{
			if ( Reads( material ) )
			{
				reads = true;
				break;
			}
		}

		ModelReads.AddOrUpdate( model, reads ? Yes : No );
		return reads;
	}

	static bool Reads( ModelRenderer renderer )
	{
		if ( !renderer.IsValid() )
			return false;

		if ( renderer.MaterialOverride is { } whole )
			return Reads( whole );

		if ( Reads( renderer.Model ) )
			return true;

		var materials = renderer.Materials;
		for ( var i = 0; i < materials.Count; i++ )
		{
			if ( materials.HasOverride( i ) && Reads( materials.GetOverride( i ) ) )
				return true;
		}

		return false;
	}

	static bool AnyReader( Scene scene ) => scene.GetAllComponents<ModelRenderer>().Any( Reads );

	readonly List<ModelRenderer> _renderers = new();
	int _framesUntilRefresh;

	// Every 10 frames, as renderers come and go and change models.
	void Refresh()
	{
		_framesUntilRefresh = 10;
		_renderers.Clear();
		foreach ( var renderer in Scene.GetAllComponents<ModelRenderer>() )
		{
			if ( Reads( renderer ) )
				_renderers.Add( renderer );
		}
	}

	// IPreRenderSubscriber is what gets OnPreRender called (see MirrorReflections).
	protected override void OnPreRender()
	{
		if ( --_framesUntilRefresh <= 0 )
			Refresh();

		// Set every frame: a model or material change recomputes the flags from the materials, which clears it.
		foreach ( var renderer in _renderers )
		{
			if ( !renderer.IsValid() || (!renderer.RenderOptions.Game && !renderer.RenderOptions.Overlay) || renderer.SceneObject is not { } sceneObject || !sceneObject.IsValid() )
				continue;

			if ( !sceneObject.Flags.WantsFrameBufferCopy )
				sceneObject.Flags.WantsFrameBufferCopy = true;
		}
	}

	// Shared by the mounts: materials from any of them can read the frame.
	static readonly SceneFeature Feature = SceneFeature.Of<FrameCopyReaders>( "halo frame copy readers", null, AnyReader, "Couldn't add the frame copy readers" );

	public static void Watch() => SceneWatcher.Watch( Feature );
}
