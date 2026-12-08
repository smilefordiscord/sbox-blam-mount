using System.Reflection;
using Sandbox.Internal;
using Sandbox.Rendering;

namespace Sandbox.Mounting.Blam.Halo1;

/// <summary>
/// Puts the planar fog and its screen layers where Halo draws them among the transparent things, and
/// grabs the frames they blend over in gamma space (halo1_fog_plane.shader).
/// </summary>
/// <remarks>
/// Done by command lists on the live scene camera (see <see cref="DrawInLists"/>): right after the opaque level a grab
/// (HaloFogPlaneBehind), the fogs and the water; after every transparent a grab (HaloWeatherBehind), the weather and the
/// BSPs' detail objects (grass, reeds); last a grab (HaloFogBehind) and the screen layers. s&amp;box's own frame copy for
/// translucent readers is masked by the reader's depth, and the fog writes none, so the groups read these grabs instead.
///
/// Without a live scene camera everything stays in the world's own drawing.
///
/// Added to live scenes with fogs, detail objects or weather the way <see cref="MirrorReflections"/> is.
/// </remarks>
sealed class PlanarFogFrame : Component, Component.ExecuteInEditor, IPreRenderSubscriber
{
	public const string FrameAttribute = "HaloFogBehind";
	public const string HasFrameAttribute = "HaloHasFogBehind";
	public const string PlaneFrameAttribute = "HaloFogPlaneBehind";
	public const string HasPlaneFrameAttribute = "HaloHasFogPlaneBehind";

	// On the BSPs' detail objects, which draw after the water (see the remarks).
	public const string DetailObjectsTag = "halo1_detail_objects";

	/// <summary>
	/// On the BSPs' water, which reads the frame grabbed before the fog as what's behind it: s&amp;box's copy is taken after the fog has drawn, and the fog's coarse water mask leaves a band along every shore fogged twice.
	/// </summary>
	public const string WaterTag = "halo1_water";

	// On the level's weather, which draws before the detail objects with a grab of its own (see the remarks).
	public const string WeatherTag = "halo1_weather";
	public const string WeatherFrameAttribute = "HaloWeatherBehind";
	public const string HasWeatherFrameAttribute = "HaloHasWeatherBehind";

	readonly List<ModelRenderer> _fogs = new();
	readonly List<ModelRenderer> _screens = new();
	readonly List<ModelRenderer> _details = new();
	readonly List<ModelRenderer> _water = new();
	readonly List<ModelRenderer> _weather = new();
	int _framesUntilRefresh;

	// Halo's ordered groups as command lists on the scene camera: the fog and the water before every transparent, then weather and detail objects, then the screen layers after them all.
	HaloStageDraws _planeList, _weatherList, _detailList, _screenList;
	readonly List<HaloStageDraws.Step> _planeSteps = new();
	readonly List<HaloStageDraws.Step> _weatherSteps = new();
	readonly List<HaloStageDraws.Step> _screenSteps = new();

	// The detail objects' custom draws (see ClusterVisibility) inserted in the detail list, as last recorded and as found now.
	readonly List<IVisibleDraw> _listedDraws = new();
	readonly List<IVisibleDraw> _drawsNow = new();
	ClusterVisibility _visibility;

	// Renderers whose own grab attributes were set for the lists, which they'd otherwise override.
	readonly HashSet<ModelRenderer> _prepared = new();
	bool _inLists;

	protected override void OnEnabled()
	{
		Refresh();
	}

	protected override void OnDisabled()
	{
		LeaveLists();
	}

	protected override void OnDestroy()
	{
		LeaveLists();
	}

	void Refresh()
	{
		Find( PlanarFog.PlaneTag, _fogs );
		Find( PlanarFog.ScreenTag, _screens );
		Find( DetailObjectsTag, _details );
		Find( WaterTag, _water );
		Find( WeatherTag, _weather );

		// Looked for again soon while playing without it: it comes with the level a little later.
		_visibility = Scene.GetAllComponents<ClusterVisibility>().FirstOrDefault( v => v.IsValid() );
		_framesUntilRefresh = _visibility is null && Game.IsPlaying ? 15 : 120;
	}

	void Find( string tag, List<ModelRenderer> renderers )
	{
		renderers.Clear();
		foreach ( var go in Scene.FindAllWithTag( tag ) )
		{
			if ( go.GetComponent<ModelRenderer>() is { } renderer && renderer.IsValid() )
				renderers.Add( renderer );
		}
	}

	// IPreRenderSubscriber is what gets OnPreRender called (see MirrorReflections).
	protected override void OnPreRender()
	{
		if ( --_framesUntilRefresh <= 0 )
			Refresh();

		if ( !DrawInLists() )
			LeaveLists();
	}

	// Draws the groups from command lists on the scene camera; false (nothing done) without a live scene camera.
	bool DrawInLists()
	{
		if ( HaloStageDraws.LiveCamera( Scene ) is null )
			return false;

		_inLists = true;
		_planeList ??= HaloStageDraws.For( Scene, "halo1 planar fog", Stage.AfterSkybox );
		_weatherList ??= HaloStageDraws.For( Scene, "halo1 weather", Stage.AfterTransparent, 0 );
		_detailList ??= HaloStageDraws.For( Scene, "halo1 detail objects", Stage.AfterTransparent, 1 );
		_screenList ??= HaloStageDraws.For( Scene, "halo1 fog screens", Stage.AfterTransparent, 2 );

		// Right after the opaque level: the frame before the fog, every fog (each draws only in a view inside it), then the water, which reads that frame as what's behind it.
		_planeSteps.Clear();
		AddDraws( _planeSteps, _fogs, plane: true );
		AddDraws( _planeSteps, _water, plane: true );
		if ( _planeSteps.Count > 0 )
			_planeSteps.Insert( 0, HaloStageDraws.Step.Grab( PlaneFrameAttribute, HasPlaneFrameAttribute ) );

		// After every transparent: weather over the frame grabbed just before it (it falls only where its volume is around the view), then the detail objects.
		_weatherSteps.Clear();
		AddDraws( _weatherSteps, _weather, weather: true );
		if ( _weatherSteps.Count > 0 )
			_weatherSteps.Insert( 0, HaloStageDraws.Step.Grab( WeatherFrameAttribute, HasWeatherFrameAttribute ) );

		_drawsNow.Clear();
		foreach ( var details in _details )
		{
			if ( !details.IsValid() || !details.Active )
				continue;

			// Drawn by ClusterVisibility's custom draw (the cells around the camera) while playing; the renderer itself is hidden then.
			if ( _visibility.IsValid() && _visibility.CustomDrawOf( details ) is { } draw )
				_drawsNow.Add( draw );
			else
				_weatherSteps.Add( HaloStageDraws.Step.Draw( details ) );
		}

		// Last, the screen layers over the frame grabbed after everything else (each draws only in a view inside its fog).
		_screenSteps.Clear();
		AddDraws( _screenSteps, _screens, screen: true );
		if ( _screenSteps.Count > 0 )
			_screenSteps.Insert( 0, HaloStageDraws.Step.Grab( FrameAttribute, HasFrameAttribute ) );

		if ( !_planeList.Update( _planeSteps ) | !_weatherList.Update( _weatherSteps ) | !_screenList.Update( _screenSteps ) | !_detailList.Keep() )
		{
			LeaveLists();
			return false;
		}

		ListDetailDraws();
		return true;
	}

	void AddDraws( List<HaloStageDraws.Step> steps, List<ModelRenderer> renderers, bool plane = false, bool screen = false, bool weather = false )
	{
		foreach ( var renderer in renderers )
		{
			if ( !renderer.IsValid() || !renderer.Active )
				continue;

			Prepare( renderer, plane, screen, weather );
			steps.Add( HaloStageDraws.Step.Draw( renderer ) );
		}
	}

	// A renderer's own attributes win over its list's, so the grab flags it was given before say what its list grabs, and its old copies go.
	void Prepare( ModelRenderer renderer, bool plane, bool screen, bool weather )
	{
		if ( renderer.SceneObject is not { } sceneObject || !_prepared.Add( renderer ) )
			return;

		var attributes = sceneObject.Attributes;
		attributes.Set( PlaneFrameAttribute, (Texture)null );
		attributes.Set( FrameAttribute, (Texture)null );
		attributes.Set( WeatherFrameAttribute, (Texture)null );
		attributes.Set( HasPlaneFrameAttribute, plane );
		attributes.Set( HasFrameAttribute, screen );
		attributes.Set( HasWeatherFrameAttribute, weather );
	}

	// Records the detail list again when the custom draws in it change; each draw keeps its own inserted list up to date.
	void ListDetailDraws()
	{
		var same = _drawsNow.Count == _listedDraws.Count;
		for ( var i = 0; same && i < _drawsNow.Count; i++ )
			same = _drawsNow[i] == _listedDraws[i];
		if ( same )
			return;

		foreach ( var draw in _listedDraws )
		{
			if ( !_drawsNow.Contains( draw ) )
				draw.Listed = false;
		}

		var commands = _detailList.Commands;
		commands.Reset();
		foreach ( var draw in _drawsNow )
		{
			draw.Listed = true;
			commands.InsertList( draw.Commands );
		}

		_listedDraws.Clear();
		_listedDraws.AddRange( _drawsNow );
	}

	// Takes the lists off the camera and gives everything back to the world's own drawing.
	void LeaveLists()
	{
		if ( !_inLists )
			return;

		_inLists = false;
		foreach ( var draw in _listedDraws )
			draw.Listed = false;
		_listedDraws.Clear();
		foreach ( var renderer in _prepared )
			Restore( renderer );
		_prepared.Clear();

		_planeList?.Delete();
		_weatherList?.Delete();
		_detailList?.Delete();
		_screenList?.Delete();
		_planeList = _weatherList = _detailList = _screenList = null;
	}

	// Clears the grab flags Prepare gave a renderer.
	static void Restore( ModelRenderer renderer )
	{
		if ( renderer.IsValid() && renderer.SceneObject is { } sceneObject )
		{
			sceneObject.Attributes.Set( HasFrameAttribute, false );
			sceneObject.Attributes.Set( HasPlaneFrameAttribute, false );
			sceneObject.Attributes.Set( HasWeatherFrameAttribute, false );
		}
	}

	// Watching for scenes with such fogs (see MirrorReflections).

	static readonly object WatchLock = new();
	static System.Threading.Timer _watchTimer;
	static int _scanQueued;

	static readonly PropertyInfo AllScenesProperty = typeof( Scene ).GetProperty( "_all", BindingFlags.NonPublic | BindingFlags.Static );

	/// <summary>
	/// The hidden object holding a scene's fog frame, looked for by name (see MirrorReflections).
	/// </summary>
	const string ObjectName = "halo planar fog frame";

	/// <summary>
	/// Starts looking for live scenes with fogs, detail objects or weather, twice a second. Safe to call
	/// more than once.
	/// </summary>
	public static void Watch()
	{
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
				if ( !scene.IsValid() || scene.Children.Any( g => g.Name == ObjectName ) || !scene.FindAllWithTag( PlanarFog.PlaneTag ).Concat( scene.FindAllWithTag( DetailObjectsTag ) ).Concat( scene.FindAllWithTag( WeatherTag ) ).Any() )
					continue;

				AddTo( scene );
			}
		}
		catch ( Exception e )
		{
			HaloCeMount.Current?.Logger.Warning( e, $"Couldn't add the planar fog's frame: {e.Message}" );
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
			var frame = go.Components.Create<PlanarFogFrame>( false );
			go.Flags &= ~GameObjectFlags.Deserializing;
			frame.Flags |= ComponentFlags.Hidden | ComponentFlags.NotSaved | ComponentFlags.NotNetworked;
			frame.Enabled = true;
		}
	}
}
