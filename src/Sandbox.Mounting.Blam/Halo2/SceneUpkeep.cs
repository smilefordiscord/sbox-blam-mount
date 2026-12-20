using Blam.Halo2.Tags;
using Sandbox.Internal;
using Sandbox.Rendering;

namespace Sandbox.Mounting.Blam.Halo2;

/// <summary>
/// What a Halo 2 scene needs done every frame: the order its sky's layers and open water draw in, what the open water
/// reflects, its weather (<see cref="Weather"/>, drawn right after the water), the lighting of the objects a game moves in it
/// (<see cref="MovingObjectLights"/>) and its bloom (<see cref="Bloom"/>, on the scene's camera).
/// </summary>
/// <remarks>
/// <para>Draw order: Halo draws the sky's layers one after another right after the opaque geometry, in its gamma space
/// frame, then the placed decals, then the water, then everything else transparent. These are a command list on the
/// scene's camera before every transparent thing (<see cref="KeepBeforeTransparents"/>), which every view of the scene
/// camera runs from its own eye. With no live scene camera they stay in the game layer, the sky's layers opaque.</para>
///
/// <para>Open water reflects the scene seen from a point above the water, rendered once into the six faces of a cube
/// (six square textures) shortly after the scene appears and again a moment later, once its textures have streamed
/// in. halo2_water.shader looks the faces up by the reflection of the view off the bumped surface. Halo rendered the
/// scene mirrored in the water's plane every frame. In s&amp;box that is another view of the whole scene per frame,
/// which took Zanzibar from 120 fps to 30-60 in the editor, even at a low resolution (most of a view's cost doesn't
/// depend on its size). What the sea mostly reflects is the sky, which a cube catches from anywhere, so the cube
/// holds the sky's layers only: level geometry seen from one fixed point reflected in the wrong places, and the point
/// (the level's centre) can be inside it (Dune's tower: the sea went dark). s&amp;box's EnvmapProbe would do this, but
/// its dynamic rendering doesn't run in editor scenes. The faces go on the water objects' attributes (HaloReflection0-5,
/// HaloHasReflection).</para>
///
/// <para>Mount component types can't be part of the scene the loader saves, so, as Halo 1's MirrorReflections does,
/// <see cref="Watch"/> looks for live scenes with a map marker (<see cref="MapTag"/>), a sky layer or a probe marker (<see cref="ProbeTag"/>) and adds this
/// to each on a hidden object that isn't saved.</para>
/// </remarks>
sealed class SceneUpkeep : Component, Component.ExecuteInEditor, IPreRenderSubscriber, IFixedUpdateSubscriber
{
	/// <summary>
	/// The marker object the open water's reflection cube is rendered from.
	/// </summary>
	public const string ProbeTag = "halo2_open_water_probe";

	/// <summary>
	/// The open water objects, which get the faces (and are left out of them).
	/// </summary>
	public const string WaterTag = "halo2_open_water";

	/// <summary>
	/// The sky's layers, drawn in the order they are in under their parent.
	/// </summary>
	public const string SkyLayerTag = "halo2_sky_layer";

	/// <summary>
	/// The decals (placed decals and decorators' floating decals), drawn after the sky and before the water.
	/// </summary>
	public const string DecalTag = "halo2_decal";

	// The marker object a map's scene carries, named MapPrefix and the map's name, since a game can load the map into a scene of its own.
	public const string MapTag = HaloSceneMarkers.Halo2Tag;
	static readonly MapMarker Marker = new( MapTag, HaloSceneMarkers.Halo2Prefix );

	// How often (frames) a scene without its map's marker looks for one, as a game swaps maps in the same scene.
	const int MapScanInterval = 30;

	const int FaceSize = 512;

	/// <summary>
	/// Frames after the component starts at which the cube is rendered: soon, and again as the sky's textures stream in
	/// (six small views of the sky alone are cheap).
	/// </summary>
	static readonly int[] RenderFrames = [1, 5, 30, 120, 300];

	/// <summary>
	/// How often (frames) the faces are handed to the water objects again, in case their scene objects were rebuilt.
	/// </summary>
	const int ReapplyInterval = 60;

	/// <summary>
	/// Each face's forward and up, as halo2_water.shader's SampleReflection expects them (+X, -X, +Y, -Y, +Z, -Z).
	/// </summary>
	static readonly (Vector3 Forward, Vector3 Up)[] Faces =
	[
		(Vector3.Forward, Vector3.Up), (Vector3.Backward, Vector3.Up),
		(Vector3.Left, Vector3.Up), (Vector3.Right, Vector3.Up),
		(Vector3.Up, Vector3.Backward), (Vector3.Down, Vector3.Forward),
	];

	readonly Texture[] _faces = new Texture[6];
	bool _rendered;
	int _frame;

	// Frames since the scene's map was found, which the cube's renders count.
	int _mapFrame;

	CommandList _bloom;
	CommandList _sunGlare;
	readonly CameraLists _cameraLists = new();

	Weather _weather;
	PlanarFog _planarFog;
	bool _planarFogSet;
	(Vector3 Direction, float SkyFogDensity)? _glareSun;
	bool _weatherLooked;

	GameObject _mapMarker;
	string _map;

	// Halo's order before the transparent things: to gamma space, the sky's layers, to linear, the placed decals, a grab, the open water.
	const string BeforeTransparentsName = "halo2 before transparents";
	HaloStageDraws _beforeTransparents;
	readonly List<HaloStageDraws.Step> _steps = new();

	// The sky alone, in place of the list above in the water's reflection cube.
	HaloStageDraws _reflectionSky;
	readonly List<HaloStageDraws.Step> _skySteps = new();

	readonly List<ModelRenderer> _skyLayers = new();

	// Whether the sky's blending materials are translucent (drawn by the list) or opaque (the world's opaque pass); null until set for this map.
	bool? _skyTranslucent;

	public const string WaterBehindAttribute = "HaloWaterBehind";
	public const string HasWaterBehindAttribute = "HaloHasWaterBehind";

	readonly FlareVisibility _flareVisibility = new();
	readonly MovingObjectLights _objectLights = new();
	readonly BspSwitcher _bspSwitcher = new();
	GameObject _fallbackEnvmap;
	bool _envmapChecked;

	// The sun's shadow casters for halo2_opaque: every shadow-casting renderer's bounds as a sphere, with its half extents so shadows stop near their caster instead of falling through floors.
	readonly ShadowCasters<object> _shadowCasters = new( "halo2 shadow casters", "HaloShadowCasterExtents", _ => null, ( renderer, _ ) =>
	{
		if ( renderer.RenderOptions.Overlay )
			return null;
		var bounds = renderer.Bounds;
		return new Vector4( bounds.Center, bounds.Size.Length * 0.5f );
	} );

	// The map's lifts and jump pads (PhantomVolumes), for the map MapOf finds, looked up again every PhantomMapInterval physics steps as a game can swap maps: a dedicated server never renders, so FollowMap's _map isn't set there.
	readonly PhantomVolumes _phantoms = new();
	string _phantomMap;
	int _phantomSteps;
	const int PhantomMapInterval = 50;

	// Leaves the map's marker in the scene being built.
	public static void Mark( string mapPath ) => Marker.Leave( System.IO.Path.GetFileNameWithoutExtension( mapPath ) );

	protected override void OnDisabled()
	{
		ClearPlanarFog();
		_shadowCasters.Clear( Scene );
		_bspSwitcher.Reset();
	}

	protected override void OnDestroy()
	{
		foreach ( var face in _faces )
			face?.Dispose();

		DetachCamera();
		_flareVisibility.Delete();
		_weather?.Delete();
		_beforeTransparents?.Delete();
		_beforeTransparents = null;
		_shadowCasters.Clear( Scene );
		_bspSwitcher.Reset();
		RemoveFallbackEnvmap();
	}

	void DetachCamera() => _cameraLists.Detach();

	// Follows the map the scene shows: its marker's, else the scene's own (mount://halo2/maps/<map>.scene).
	// When it changes, the weather, planar fog and sun glare are looked up again and the water's reflection is rendered again.
	void FollowMap()
	{
		if ( _mapMarker.IsValid() || (_frame > 1 && _frame % MapScanInterval != 0) )
			return;

		_mapMarker = Marker.Find( Scene );
		var map = _mapMarker is not null ? Marker.MapOf( _mapMarker ) : Marker.MapOf( Scene );
		if ( string.Equals( map, _map, StringComparison.OrdinalIgnoreCase ) )
			return;

		_map = map;
		DetachCamera();
		_sunGlare = null;
		_weather?.Delete();
		_weather = null;
		ClearPlanarFog();
		_planarFog = null;
		_glareSun = null;
		_weatherLooked = false;
		_rendered = false;
		_mapFrame = 0;
		_skyTranslucent = null;
		_bspSwitcher.Reset();
		RemoveFallbackEnvmap();
	}

	// The map a scene shows: its marker's, else the scene's own; null for none.
	public static string MapOf( Scene scene ) => Marker.MapOf( scene );

	// Puts the map's planar fog (PlanarFog) on the scene's render attributes once, when the map's weather has been looked up.
	void ApplyPlanarFog()
	{
		if ( _planarFogSet )
			return;

		SceneWeather();
		_planarFogSet = true;
		if ( _planarFog is not null )
			_planarFog.Apply( Scene.RenderAttributes );
		else
			PlanarFog.Clear( Scene.RenderAttributes );
	}

	// Takes the planar fog off the scene's render attributes; the next ApplyPlanarFog puts it back.
	void ClearPlanarFog()
	{
		if ( _planarFogSet && Scene is { } scene )
			PlanarFog.Clear( scene.RenderAttributes );

		_planarFogSet = false;
	}

	/// <summary>
	/// The weather of the map this scene shows (<see cref="FollowMap"/>), or null. Its planar fog is looked up with it.
	/// </summary>
	Weather SceneWeather()
	{
		if ( _weatherLooked )
			return _weather;

		// Looked up again until the mount is up.
		if ( _map is null || MccMount.Find<Halo2Mount>( "halo2" ) is not { } mount )
			return null;

		_weatherLooked = true;
		try
		{
			if ( mount.GetMap( _map ) is { } cache )
			{
				_weather = Weather.Build( cache );
				_planarFog = PlanarFog.Build( cache );
				_glareSun = LensFlareModels.GlareSun( new ScenarioTag( cache.Scenario ) );
			}
		}
		catch ( Exception e )
		{
			mount.Logger.Warning( e, $"Couldn't read the Halo 2 weather: {e.Message}" );
		}

		return _weather;
	}

	// IFixedUpdateSubscriber is what gets OnFixedUpdate called; the lifts push things in step with physics.
	protected override void OnFixedUpdate()
	{
		if ( Scene.IsEditor )
			return;
		if ( _phantomMap is null || _phantomSteps++ % PhantomMapInterval == 0 )
			_phantomMap = _map ?? MapOf( Scene );
		if ( _phantomMap is null )
			return;
		_phantoms.Keep( Scene, _phantomMap, () => MccMount.Find<Halo2Mount>( "halo2" )?.GetMap( _phantomMap ) is { } cache ? ObjectPhantoms.Build( cache ) : null );
		_phantoms.Step( Scene, Halo2Mount.WorldScale );
	}

	// IPreRenderSubscriber is what gets OnPreRender called; mount components declare it themselves.
	protected override void OnPreRender()
	{
		_frame++;
		FollowMap();
		var listed = KeepBeforeTransparents();
		_mapFrame++;
		if ( RenderFrames.Contains( _mapFrame ) && !Render( listed ) )
			_mapFrame--;

		if ( _rendered && _frame % ReapplyInterval == 0 )
			Apply();

		ApplyPlanarFog();
		_planarFog?.MarkUsed();
		if ( _sunGlare is not null )
			SunGlare.MarkUsed();

		AnimatedPrt.Update( Scene );
		_flareVisibility.Update( Scene );
		var camera = Camera();
		_bspSwitcher.Update( Scene, _map, camera );
		EnsureFallbackEnvmap( camera );
		_objectLights.Update( Scene, _map, camera );
		_shadowCasters.Upload( Scene, camera?.WorldPosition ?? Vector3.Zero );

		if ( camera is not null )
		{
			KeepInOrder( camera.WorldPosition, camera.WorldRotation.Forward, camera.ZFar );
			KeepBloom( camera );
		}
	}

	/// <summary>
	/// Keeps Halo 2's bloom (<see cref="Bloom"/>) and then its sun glare (<see cref="SunGlare"/>, for the map's sun) on the
	/// scene's camera, which the editor's view runs too.
	/// </summary>
	void KeepBloom( CameraComponent camera )
	{
		if ( camera == _cameraLists.Camera )
			return;

		_cameraLists.Attach( camera );
		_bloom ??= Bloom.Build();
		if ( _bloom is not null )
			_cameraLists.Add( _bloom, Stage.BeforePostProcess );

		// The lens flares' visibility, measured once the depth buffer holds the opaque things, before any flare draws.
		if ( _flareVisibility.Commands is { } flares )
			_cameraLists.Add( flares, Stage.AfterOpaque );

		SceneWeather();
		if ( _sunGlare is null && _glareSun is { } sun )
			_sunGlare = SunGlare.Build( sun.Direction, sun.SkyFogDensity );
		if ( _sunGlare is not null )
			_cameraLists.Add( _sunGlare, Stage.BeforePostProcess, SunGlare.Order );
	}

	// Keeps Halo's order before the transparent things as a list on the scene's live camera: to gamma space, the sky's blending layers in order, back to linear, the placed decals, a grab of the frame, the open water. False when there's no such camera: then they stay in the game layer.
	// Every view running the camera's lists (the game's, the editor's viewport, its RenderToTexture views) draws these from its own eye, never culled, and the sea refracts its own view's grab.
	bool KeepBeforeTransparents()
	{
		_beforeTransparents ??= HaloStageDraws.For( Scene, BeforeTransparentsName, Stage.AfterSkybox );
		FindSkyLayers();

		if ( !_beforeTransparents.Keep() )
		{
			SortSkyAsTranslucent( false );
			KeepSkyInWorld();
			return false;
		}

		_steps.Clear();
		AddSkySteps( _steps );

		// Halo draws the placed decals over the opaque level, after the sky (which only draws where nothing else is).
		foreach ( var go in Scene.FindAllWithTag( DecalTag ) )
		{
			if ( go.GetComponent<ModelRenderer>() is { } renderer )
				_steps.Add( HaloStageDraws.Step.Draw( renderer ) );
		}

		// The open water refracts the frame as it is just before it.
		var grabbed = false;
		foreach ( var go in Scene.FindAllWithTag( WaterTag ) )
		{
			if ( go.GetComponent<ModelRenderer>() is not { } renderer )
				continue;

			if ( !grabbed )
				_steps.Add( HaloStageDraws.Step.Grab( WaterBehindAttribute, HasWaterBehindAttribute ) );
			grabbed = true;
			_steps.Add( HaloStageDraws.Step.Draw( renderer ) );
		}

		var listed = _beforeTransparents.Update( _steps );
		SortSkyAsTranslucent( listed );
		return listed;
	}

	// The sky's layers in Halo's gamma space frame: to gamma space, each blending layer in order, back to linear.
	void AddSkySteps( List<HaloStageDraws.Step> steps )
	{
		var any = false;
		foreach ( var layer in _skyLayers )
		{
			if ( layer.Model is not { } model || !ScenarioObjectsBuilder.BlendsInGammaSpace( model ) )
				continue;

			if ( !any )
				SkyGamma.AddSteps( steps, toLinear: false );
			any = true;
			steps.Add( HaloStageDraws.Step.Draw( layer ) );

			// It writes gamma space colours between the conversions.
			layer.SceneObject?.Attributes.Set( SkyGamma.LayerAttribute, 1f );
		}

		if ( any )
			SkyGamma.AddSteps( steps, toLinear: true );
	}

	// The sky's layer renderers in Halo's order: under each parent in turn, in the order they are under it.
	void FindSkyLayers()
	{
		_skyLayers.Clear();
		foreach ( var layers in Scene.FindAllWithTag( SkyLayerTag ).GroupBy( l => l.Parent ) )
		{
			foreach ( var go in layers.OrderBy( l => l.Parent?.Children.IndexOf( l ) ?? 0 ) )
			{
				if ( go.GetComponent<ModelRenderer>() is { } renderer )
					_skyLayers.Add( renderer );
			}
		}
	}

	// The sky's blending materials are translucent while the list draws them and opaque in the world's opaque pass otherwise (ScenarioObjectsBuilder.KeepOutOfTranslucentSort); checked again every ReapplyInterval frames.
	void SortSkyAsTranslucent( bool translucent )
	{
		if ( _skyTranslucent == translucent && _frame % ReapplyInterval != 0 )
			return;

		_skyTranslucent = translucent;
		foreach ( var layer in _skyLayers )
		{
			if ( layer.IsValid() && layer.Model is { } model )
				ScenarioObjectsBuilder.SortSkyAsTranslucent( model, translucent );
		}
	}

	// Without the list the sky's layers draw in the world's opaque pass, which converts nothing, so they write linear colours.
	void KeepSkyInWorld()
	{
		foreach ( var layer in _skyLayers )
		{
			if ( layer.SceneObject is not { } sceneObject )
				continue;

			sceneObject.Attributes.Set( SkyGamma.LayerAttribute, 0f );
			KeepFromOcclusionCulling( sceneObject );
		}
	}

	// Moves the bounds of the weather and of the decals effects leave to boxes straight ahead of the view, which Borealis sorts custom objects by: the decals' layers in Halo's order, then the weather, before every other transparent thing.
	void KeepInOrder( Vector3 eye, Vector3 forward, float zFar )
	{
		BBox Ahead( float distance ) => BBox.FromPositionAndSize( eye + forward * distance, distance * BoundsSize );

		var water = MathF.Min( StructureBspModel.OpenWaterSortDepth * Halo2Mount.WorldScale, zFar * 0.9f );
		var decals = MathF.Min( DecalSortDepth * Halo2Mount.WorldScale, zFar * 0.95f );

		if ( SceneWeather() is { } weather )
			weather.ObjectIn( Scene.SceneWorld ).Bounds = Ahead( water * WeatherSortFraction );

		foreach ( var particles in Scene.GetAllComponents<Halo2ParticleWorld>() )
		{
			for ( var layer = 0; layer < Halo2ParticleWorld.DecalLayers; layer++ )
			{
				if ( particles.DecalLayerObject( layer ) is { } sceneObject )
					sceneObject.Bounds = Ahead( decals - (decals - water) * (layer + 1) / (Halo2ParticleWorld.DecalLayers + 1) );
			}
		}
	}

	// Borealis's occlusion culling must never drop a sky layer drawn by the world (its bounds hold the camera, so it likely never would): the internal NoOcclusionCulling flag, set once per object.
	static void KeepFromOcclusionCulling( SceneObject sceneObject )
	{
		if ( !sceneObject.IsValid() || OcclusionKept.TryGetValue( sceneObject, out _ ) || !EngineInternals.KeepFromOcclusionCulling( sceneObject ) )
			return;

		OcclusionKept.AddOrUpdate( sceneObject, OcclusionKept );
	}

	static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SceneObject, object> OcclusionKept = new();

	// How far ahead the decals effects leave start sorting (world units, at most nearly the far plane): their layers sort between this and the water's distance, so before the weather.
	const float DecalSortDepth = 350;

	/// <summary>
	/// How far ahead the weather sorts, as a fraction of the water's distance: just nearer, so it draws after it.
	/// </summary>
	const float WeatherSortFraction = 0.95f;

	/// <summary>
	/// The size of the box <see cref="KeepInOrder"/> puts the bounds in, for its distance: big enough on screen not to be
	/// culled as too small (s&amp;box drops anything under about 0.2% of the view across), small enough to stay nearly
	/// as far as the slab.
	/// </summary>
	const float BoundsSize = 0.1f;

	CameraComponent Camera() => SceneCameras.Main( Scene );

	// Places one lightweight realtime EnvmapProbe (rendered once on enable) in play scenes without one so stock metallic s&box props get environment reflections (dynamic probes don't run in editor scenes).
	void EnsureFallbackEnvmap( CameraComponent camera )
	{
		if ( _envmapChecked || Scene.IsEditor || Application.IsHeadless || _mapFrame < 5 )
			return;
		_envmapChecked = true;
		if ( Scene.GetAllComponents<EnvmapProbe>().Any() )
			return;

		var position = Scene.FindAllWithTag( ProbeTag ).FirstOrDefault()?.WorldPosition
			?? (Scene.GetAllComponents<SpawnPoint>().FirstOrDefault()?.WorldPosition is { } spawn ? spawn + Vector3.Up * 96f : (Vector3?)null)
			?? camera?.WorldPosition
			?? Vector3.Up * 96f;

		using ( Scene.Push() )
		{
			var go = new GameObject( true, "halo2 fallback envmap" );
			go.Flags |= GameObjectFlags.Hidden | GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
			go.WorldPosition = position;

			var probe = go.Components.Create<EnvmapProbe>( false );
			probe.Flags |= ComponentFlags.Hidden | ComponentFlags.NotSaved | ComponentFlags.NotNetworked;
			probe.Mode = EnvmapProbe.EnvmapProbeMode.Realtime;
			probe.UpdateStrategy = EnvmapProbe.CubemapDynamicUpdate.OnEnabled;
			probe.Resolution = EnvmapProbe.CubemapResolution.Small;
			probe.Bounds = BBox.FromPositionAndSize( Vector3.Zero, 65536f );
			probe.Feathering = 8f;
			probe.Priority = 0;
			probe.ZNear = 16f;
			probe.ZFar = 16384f;
			probe.MultiBounce = false;
			probe.Enabled = true;
			probe.Dirty = true;
			_fallbackEnvmap = go;
		}
	}

	void RemoveFallbackEnvmap()
	{
		if ( _fallbackEnvmap.IsValid() )
			_fallbackEnvmap.Destroy();
		_fallbackEnvmap = null;
		_envmapChecked = false;
	}

	bool Render( bool listed )
	{
		var probe = Scene.FindAllWithTag( ProbeTag ).FirstOrDefault();
		var camera = Camera();
		if ( probe is null )
			return true;
		if ( camera is null )
			return false;

		// The camera's command lists (Halo 2's bloom and sun glare) run in RenderToTexture whatever its ViewSetup says, and
		// only the camera's own switch keeps them out: Halo's mirror holds the sky as drawn, and the bloom runs once, over
		// the finished frame. With them in, the sea under the horizon was bloomed twice (Zanzibar: +18/255 red, +10 green
		// over MCC's in the first 30 pixels, where MCC's mirror is its sky to 1/255).
		var post = camera.EnablePostProcessing;
		camera.EnablePostProcessing = false;
		try
		{
			if ( listed && _beforeTransparents.Camera == camera )
				RenderSkyFaces( probe, camera );
			else
				RenderFaces( probe, camera );
		}
		finally
		{
			camera.EnablePostProcessing = post;
		}

		_rendered = true;
		Apply();
		return true;
	}

	// The faces with the camera's Halo lists swapped for the sky alone (its layers in Halo's gamma space frame): no decals or water in them, and no flare visibility pass.
	void RenderSkyFaces( GameObject probe, CameraComponent camera )
	{
		_reflectionSky ??= HaloStageDraws.Unattached( "halo2 reflection sky", Stage.AfterSkybox );
		_skySteps.Clear();
		AddSkySteps( _skySteps );
		_reflectionSky.Update( _skySteps );

		var others = _cameraLists.Camera == camera && _flareVisibility.Commands is { } flares
			? new[] { (flares, Stage.AfterOpaque, 0) }
			: null;
		HaloStageDraws.Without( camera, () => RenderFaces( probe, camera ), [_reflectionSky], others );
	}

	void RenderFaces( GameObject probe, CameraComponent camera )
	{
		var projection = Matrix.CreateProjection( camera.ZNear, camera.ZFar, 90, 1 );
		for ( var i = 0; i < Faces.Length; i++ )
		{
			_faces[i] ??= Texture.CreateRenderTarget( $"halo2 water reflection {i}", ImageFormat.RGBA16161616F, new Vector2( FaceSize, FaceSize ) );
			camera.RenderToTexture( _faces[i], new ViewSetup
			{
				Transform = new Transform( probe.WorldPosition, Rotation.LookAt( Faces[i].Forward, Faces[i].Up ) ),
				ProjectionMatrix = projection,
				FieldOfView = 90,
				RenderTags = new TagSet { SkyLayerTag },
				ExcludeTags = new TagSet { WaterTag },
				EnablePostprocessing = false,
				EnableUI = false,
				EnableDebugOverlays = false,
			} );
		}
	}

	/// <summary>
	/// Hands the faces to the water objects.
	/// </summary>
	void Apply()
	{
		foreach ( var water in Scene.FindAllWithTag( WaterTag ) )
		{
			if ( water.GetComponent<ModelRenderer>()?.SceneObject is not { } sceneObject )
				continue;

			for ( var i = 0; i < Faces.Length; i++ )
				sceneObject.Attributes.Set( $"HaloReflection{i}", _faces[i] );
			sceneObject.Attributes.Set( "HaloHasReflection", 1f );
		}
	}

	// Watching for scenes with a Halo 2 level, light probes or a sky layer.
	static readonly SceneFeature Feature = SceneFeature.Of<SceneUpkeep>( "halo2 scene upkeep", typeof( Halo2Mount ),
		scene => scene.FindAllWithTag( MapTag ).Any() || scene.FindAllWithTag( ProbeTag ).Any() || scene.FindAllWithTag( SkyLayerTag ).Any(),
		"Couldn't add the Halo 2 scene upkeep" );

	public static void Watch() => SceneWatcher.Watch( Feature );
}
