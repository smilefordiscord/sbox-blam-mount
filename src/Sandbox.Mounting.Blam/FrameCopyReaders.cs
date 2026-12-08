using System.Reflection;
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
			if ( !renderer.IsValid() || !renderer.RenderOptions.Game || renderer.SceneObject is not { } sceneObject || !sceneObject.IsValid() )
				continue;

			if ( !sceneObject.Flags.WantsFrameBufferCopy )
				sceneObject.Flags.WantsFrameBufferCopy = true;
		}
	}

	// Watching for scenes with reader renderers (see PlanarFogFrame).

	static readonly object WatchLock = new();
	static System.Threading.Timer _watchTimer;
	static int _scanQueued;

	static readonly PropertyInfo AllScenesProperty = typeof( Scene ).GetProperty( "_all", BindingFlags.NonPublic | BindingFlags.Static );

	// The hidden object holding a scene's component, looked for by name.
	const string ObjectName = "halo frame copy readers";

	// Started by the first registered material; safe to call more than once.
	public static void Watch()
	{
		if ( !Borealis.Active )
			return;

		lock ( WatchLock )
		{
			_watchTimer ??= new System.Threading.Timer( _ => QueueScan(), null, 0, 500 );
		}
	}

	public static void StopWatching()
	{
		lock ( WatchLock )
		{
			_watchTimer?.Dispose();
			_watchTimer = null;
		}
	}

	static void QueueScan()
	{
		if ( System.Threading.Interlocked.Exchange( ref _scanQueued, 1 ) == 1 )
			return;

		MainThread.Queue( Scan );
	}

	static void Scan()
	{
		_scanQueued = 0;
		try
		{
			var scenes = AllScenesProperty?.GetValue( null ) is System.Collections.IEnumerable all ? all.OfType<Scene>().ToList() : Scene.All.ToList();
			foreach ( var scene in scenes )
			{
				if ( !scene.IsValid() || scene.Children.Any( g => g.Name == ObjectName ) || !AnyReader( scene ) )
					continue;

				AddTo( scene );
			}
		}
		catch ( Exception e )
		{
			Log.Warning( e, $"Couldn't add the frame copy readers: {e.Message}" );
		}
	}

	static void AddTo( Scene scene )
	{
		using ( scene.Push() )
		{
			var go = new GameObject( true, ObjectName );
			go.Flags |= GameObjectFlags.Hidden | GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;

			// As in MirrorReflections: the game's type library doesn't know mount types.
			go.Flags |= GameObjectFlags.Deserializing;
			var readers = go.Components.Create<FrameCopyReaders>( false );
			go.Flags &= ~GameObjectFlags.Deserializing;
			readers.Flags |= ComponentFlags.Hidden | ComponentFlags.NotSaved | ComponentFlags.NotNetworked;
			readers.Enabled = true;
		}
	}
}
