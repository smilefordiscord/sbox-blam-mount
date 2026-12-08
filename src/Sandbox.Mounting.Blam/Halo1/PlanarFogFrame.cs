using System.Reflection;
using Sandbox.Internal;
using Sandbox.Rendering;

namespace Sandbox.Mounting.Blam.Halo1;

/// <summary>
/// Puts the planar fog and its screen layers where Halo draws them among the transparent things, and
/// grabs the frames they blend over in gamma space (halo1_fog_plane.shader).
/// </summary>
/// <remarks>
/// While the camera is in the bounds of a fog, its fog draw is given bounds far straight ahead of the
/// camera, so it sorts before every other transparent thing (Halo draws the planar fog right after the
/// opaque level), and its screen layer draw bounds just past the near plane, so it sorts after them all,
/// the water too (Halo draws them last). The BSPs' detail objects (grass, reeds) sort just behind the
/// screen layers' grab: Halo blends them after the water and before the screen layers.
///
/// s&amp;box's frame copy for translucent readers is masked by the reader's own depth, and the fog
/// writes none, so it reads black. So objects of this one's grab the frame just before the fog draws
/// (HaloFogPlaneBehind) and just before the screen layers draw (HaloFogBehind), and they read the copies.
///
/// Weather (rain, snow) sorts just behind the detail objects, after the fog and the water as Halo drew it, with a grab of its own right before it (HaloWeatherBehind) that it blends over in gamma space (halo1_particles.shader).
///
/// On Borealis, with a live scene camera, all of this is done by command lists on that camera instead (see <see cref="DrawInLists"/>): every view draws the groups in Halo's order with grabs of its own.
///
/// Added to live scenes with fogs, detail objects or weather the way <see cref="MirrorReflections"/> is.
/// </remarks>
sealed class PlanarFogFrame : Component, Component.ExecuteInEditor, IPreRenderSubscriber
{
	public const string FrameAttribute = "HaloFogBehind";
	public const string HasFrameAttribute = "HaloHasFogBehind";
	public const string PlaneFrameAttribute = "HaloFogPlaneBehind";
	public const string HasPlaneFrameAttribute = "HaloHasFogPlaneBehind";

	/// <summary>
	/// On the BSPs' detail objects, which sort after the water (see the remarks).
	/// </summary>
	public const string DetailObjectsTag = "halo1_detail_objects";

	/// <summary>
	/// On the BSPs' water, which reads the frame grabbed before the fog as what's behind it: s&amp;box's copy is taken after the fog has drawn, and the fog's coarse water mask leaves a band along every shore fogged twice.
	/// </summary>
	public const string WaterTag = "halo1_water";

	// On the level's weather, which sorts behind the detail objects with a grab of its own (see the remarks).
	public const string WeatherTag = "halo1_weather";
	public const string WeatherFrameAttribute = "HaloWeatherBehind";
	public const string HasWeatherFrameAttribute = "HaloHasWeatherBehind";

	/// <summary>
	/// How far ahead the fogs and the grab before them sort, as fractions of the camera's far plane.
	/// </summary>
	const float PlaneGrabSortFraction = 0.95f;
	const float FogSortFraction = 0.9f;

	/// <summary>
	/// How far ahead the grab and the screen layers sort, in multiples of the camera's near plane.
	/// </summary>
	const float DetailSortNear = 4f;
	const float GrabSortNear = 3f;
	const float ScreenSortNear = 2f;
	const float WeatherGrabSortNear = 6f;
	const float WeatherSortNear = 5f;

	/// <summary>
	/// The size of the sorting boxes for their distance: big enough on screen not to be culled as too
	/// small, small enough to stay nearly as far.
	/// </summary>
	const float BoundsSize = 0.1f;

	readonly List<ModelRenderer> _fogs = new();
	readonly List<ModelRenderer> _screens = new();
	readonly List<ModelRenderer> _details = new();
	readonly List<ModelRenderer> _water = new();
	readonly List<ModelRenderer> _weather = new();
	readonly Grabber _planeGrab = new( "halo fog plane behind", PlaneFrameAttribute );
	readonly Grabber _screenGrab = new( "halo fog behind", FrameAttribute );
	readonly Grabber _weatherGrab = new( "halo weather behind", WeatherFrameAttribute );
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
		foreach ( var fog in _fogs.Concat( _screens ).Concat( _details ).Concat( _weather ).Concat( _water ) )
			Restore( fog );

		_planeGrab.Disable();
		_screenGrab.Disable();
		_weatherGrab.Disable();
	}

	protected override void OnDestroy()
	{
		LeaveLists();
		_planeGrab.Dispose();
		_screenGrab.Dispose();
		_weatherGrab.Dispose();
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

		if ( DrawInLists() )
			return;

		LeaveLists();

		var camera = Scene.Camera is { } main && main.IsValid() && main.Enabled
			? main
			: Scene.GetAllComponents<CameraComponent>().FirstOrDefault( c => c.IsValid() && c.Enabled );

		var eye = camera?.WorldPosition ?? default;
		var forward = camera?.WorldRotation.Forward ?? default;
		BBox Ahead( float distance ) => BBox.FromPositionAndSize( eye + forward * distance, distance * BoundsSize );

		bool InFog( ModelRenderer fog ) => camera is not null && fog.IsValid() && fog.Active && fog.Model.Bounds.Contains( eye );

		var fogged = false;
		foreach ( var fog in _fogs )
		{
			if ( !InFog( fog ) || fog.SceneObject is not { } sceneObject )
			{
				Restore( fog );
				continue;
			}

			fogged = true;
			sceneObject.Bounds = Ahead( camera.ZFar * FogSortFraction );
			SourceVisibility.KeepDrawn( sceneObject );
			_planeGrab.Apply( sceneObject, HasPlaneFrameAttribute );
		}

		_planeGrab.Place( Scene.SceneWorld, fogged ? Ahead( camera.ZFar * PlaneGrabSortFraction ) : null );
		foreach ( var water in _water )
		{
			if ( water.IsValid() && water.SceneObject is { } sceneObject )
			{
				if ( fogged )
					_planeGrab.Apply( sceneObject, HasPlaneFrameAttribute );
				else
					sceneObject.Attributes.Set( HasPlaneFrameAttribute, false );
			}
		}

		foreach ( var details in _details )
		{
			if ( camera is null || !details.IsValid() || details.SceneObject is not { } sceneObject )
				Restore( details );
			else
			{
				sceneObject.Bounds = Ahead( camera.ZNear * DetailSortNear );
				SourceVisibility.KeepDrawn( sceneObject );
			}
		}

		var screened = false;
		foreach ( var screen in _screens )
		{
			if ( !InFog( screen ) || screen.SceneObject is not { } sceneObject )
			{
				Restore( screen );
				continue;
			}

			screened = true;
			sceneObject.Bounds = Ahead( camera.ZNear * ScreenSortNear );
			SourceVisibility.KeepDrawn( sceneObject );
			_screenGrab.Apply( sceneObject, HasFrameAttribute );
		}

		_screenGrab.Place( Scene.SceneWorld, screened ? Ahead( camera.ZNear * GrabSortNear ) : null );

		var raining = false;
		foreach ( var weather in _weather )
		{
			if ( camera is null || !weather.IsValid() || !weather.Active || !weather.Model.Bounds.Contains( eye ) || weather.SceneObject is not { } sceneObject )
			{
				Restore( weather );
				continue;
			}

			raining = true;
			sceneObject.Bounds = Ahead( camera.ZNear * WeatherSortNear );
			SourceVisibility.KeepDrawn( sceneObject );
			_weatherGrab.Apply( sceneObject, HasWeatherFrameAttribute );
		}

		_weatherGrab.Place( Scene.SceneWorld, raining ? Ahead( camera.ZNear * WeatherGrabSortNear ) : null );
	}

	// Draws the groups from command lists on the scene camera; false (nothing done) on the old renderer or without a live scene camera.
	bool DrawInLists()
	{
		if ( HaloStageDraws.LiveCamera( Scene ) is null )
			return false;

		if ( !_inLists )
		{
			_inLists = true;
			_planeGrab.Disable();
			_screenGrab.Disable();
			_weatherGrab.Disable();
			_planeGrab.Dispose();
			_screenGrab.Dispose();
			_weatherGrab.Dispose();
			foreach ( var renderer in _fogs.Concat( _screens ).Concat( _details ).Concat( _weather ).Concat( _water ) )
				Restore( renderer );
		}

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
		_prepared.Clear();

		_planeList?.Delete();
		_weatherList?.Delete();
		_detailList?.Delete();
		_screenList?.Delete();
		_planeList = _weatherList = _detailList = _screenList = null;
	}

	static void Restore( ModelRenderer fog )
	{
		if ( fog.IsValid() && fog.SceneObject is { } sceneObject )
		{
			sceneObject.Bounds = fog.Model.Bounds;
			sceneObject.Attributes.Set( HasFrameAttribute, false );
			sceneObject.Attributes.Set( HasPlaneFrameAttribute, false );
			sceneObject.Attributes.Set( HasWeatherFrameAttribute, false );
		}
	}

	// A copy of the frame as far as it's drawn, made by an object of its own sorted among the transparent things.
	sealed class Grabber( string name, string attribute )
	{
		SceneCustomObject _object;
		Texture _frame;
		bool _copyFailed;

		Texture Frame => _copyFailed ? null : _frame;

		public void Apply( SceneObject sceneObject, string hasAttribute )
		{
			if ( Frame is { } frame )
				sceneObject.Attributes.Set( attribute, frame );
			sceneObject.Attributes.Set( hasAttribute, Frame is not null );
		}

		// Sorts the grab at these bounds in this world, or stops it with none.
		public void Place( SceneWorld world, BBox? bounds )
		{
			if ( bounds is not { } box )
			{
				if ( _object is not null )
					_object.RenderingEnabled = false;
				return;
			}

			if ( _object is null || !_object.IsValid() || _object.World != world )
			{
				_object?.Delete();
				_object = new SceneCustomObject( world ) { RenderOverride = _ => Grab() };
				_object.Flags.IsOpaque = false;
				_object.Flags.IsTranslucent = true;
				_object.Flags.CastShadows = false;
				SourceVisibility.KeepDrawn( _object );
			}

			_object.RenderingEnabled = true;
			_object.Bounds = box;
		}

		public void Disable()
		{
			_object?.Delete();
			_object = null;
		}

		public void Dispose()
		{
			_frame?.Dispose();
			_frame = null;
		}

		void Grab()
		{
			if ( _copyFailed )
				return;

			try
			{
				var frame = Graphics.GrabFrameTexture( attribute ).ColorTarget;
				_frame = Texture.CreateRenderTarget( name, frame.ImageFormat, frame.Size, _frame );
				Graphics.CopyTexture( frame, _frame );
			}
			catch ( Exception e )
			{
				_copyFailed = true;
				HaloCeMount.Current?.Logger.Warning( $"Couldn't copy the frame ({name}): {e.Message}" );
			}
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
