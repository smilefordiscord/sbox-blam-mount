using Blam.Gen3;
using Blam.Gen3.Tags;
using Sandbox.Internal;
using Sandbox.Rendering;

namespace Sandbox.Mounting.Blam.Gen3;

// What a Halo 3 scene needs every frame on top of its saved objects: its post-processing (Gen3PostFx, from the camera fx) and its weather (Gen3Weather), both picked by the cluster the camera is in.
// Mount component types can't be saved in a mounted scene, so the loader leaves a marker object (Mark) and Watch adds this to each live scene that has one, on a hidden object that isn't saved, as Halo2/SceneUpkeep does.
[Alias( "Halo3SceneUpkeep" )]
sealed class Gen3SceneUpkeep : Component, Component.ExecuteInEditor, IPreRenderSubscriber, IUpdateSubscriber, IFixedUpdateSubscriber
{
	// The marker the scene loader leaves, named after the map and tagged with its game (HaloSceneMarkers).
	public const string MarkerTag = HaloSceneMarkers.Gen3Tag;
	static readonly MapMarker Marker = new( MarkerTag, HaloSceneMarkers.Gen3Prefix );

#if DEBUG
	[ConVar( "halo3_shadow_debug", Help = "Draws halo3_shader's sun shadow terms instead of the scene: 1 the visibility used, 2 the raw shadow map visibility, 3 the caster volume reach, 4 the sun's share of the diffuse light." )]
#endif
	public static int ShadowDebug { get; set; } = 0;

	// How often (seconds) the camera's cluster is looked up again.
	const double LocateInterval = 0.25;

	CacheFile _cache;
	ClusterAtmospherics _atmospherics;

	// MCC's cook_torrance area specular tables (rasterizer\cc0236, rasterizer\dd0236: 32x32 RGBA16F), for halo3_shader's H3CookTorrance.
	Texture _cookTorranceCc;
	Texture _cookTorranceDd;
	// rasg's default bitmap 7, the auto exposure measure's weights.
	Texture _exposureWeights;
	Gen3ScreenEffects _screenEffects;
	Gen3Visr _visr;
	TagEntry _visrCameraFx;
	// Reach's look (Gen3Look.Reach): its global screen effect's grading for the composite and its fogg palette, blended spatially by dumplings and smoothly across cluster changes.
	ReachGrading? _reachGrading;
	AtmosphereFogTag[] _reachFogs;
	ReachPatchyFog[] _reachPatchy;
	AtmosphereDumpling[] _reachDumplings;
	float[] _reachTargetWeights;
	float[] _reachFinalWeights;
	int _reachFallbackFog = -1;
	ReachPatchyFog _blendedReachPatchy;
	// Halo 3 and ODST cluster atmosphere blending (skya portal distances + smooth fallback).
	AtmosphereSetting[] _halo3Settings;
	SkyAtmosphereBlend _halo3Blend;
	ClusterPortalGraph _portalGraph;
	float[] _halo3TargetWeights;
	Gen3Atmosphere _blendedHalo3Atmosphere;
	readonly FogWeightSmoother _fogSmoother = new();
	float _fogBlendTime = 0.85f;
	bool _hasMultiFog;
	// Reach's scrolling sky cloud shadow gel (scnr sky +0x10..0x2B): texture, sRGB handling, parameters and sky sun direction.
	SkyClouds? _reachClouds;
	Texture _reachCloudTexture;
	int _reachCloudIndex = -1;
	bool _reachCloudDecodeSrgb;
	System.Numerics.Vector3 _reachCloudSun;
	// Reach's shared puddle noise boundary texture (rasterizer\rain\rain_noise_boundary) for wetness ripples.
	Texture _reachWetNoise;
	Gen3Distortion _distortion;
	Gen3PatchyFog _patchyFog;
	WaterVolumes _water;
	readonly Dictionary<int, Gen3Atmosphere> _settings = new();

	// rasg's motion blur (+0x88 taps, +0x8C max blur, +0x94 blur scale, +0x9C centre falloff, +0xA0 expected frame time) and the camera it last blurred from.
	MotionBlurFrame _blur = HaloMotionBlur.Default;
	float _expectedFrameTime = HaloMotionBlur.DefaultExpectedFrameTime;
	readonly MotionBlurTracker _motionBlur = new();
	CameraFxTag _cameraFx;

	// Each Halo 3 scene's camera fx, for what lights at its self-illumination exposure from the CPU (Gen3ParticleWorld's effect lights).
	static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Scene, CameraFxTag> CameraFxs = new();
	sealed class NorthHolder( float radians ) { public float Radians { get; } = radians; }
	static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Scene, NorthHolder> LocalNorths = new();

	// A scene's self-illumination exposure (preferred stops, change) as halo3_shader's g_vSelfIllumExposure has it; (0, 1), the scene's own exposure, without a camera fx.
	public static Vector2 SelfIllumExposure( Scene scene ) => scene is not null && CameraFxs.TryGetValue( scene, out var fx )
		? new Vector2( fx.SelfIllumPreferredExposure, fx.SelfIllumExposureChange )
		: new Vector2( 0, 1 );

	// Reach scenario compass north offset in radians, or zero when none applies.
	public static float LocalNorth( Scene scene ) => scene is not null && LocalNorths.TryGetValue( scene, out var n ) ? n.Radians : 0f;

	// The mount the scene's map comes from, while it's active.
	Gen3Mount Mount => Gen3Mount.Of( _cache );

	// The map's fixed exposure in stops.
	float Exposure => Mount?.Materials.CameraExposure( _cache ) ?? LightmapBrightness.DefaultExposureStops;

	Gen3Weather _weather;
	Gen3LevelAudio _levelAudio;
	ZoneSetSwitcher _zoneSets;
	ZoneSetScene _zoneSet;
	GameObject _fallbackEnvmap;
	bool _envmapChecked;
	int _renderFrames;
	Gen3LevelScript _script;
	Gen3ScriptClock _scriptClock;
	bool _scriptRead;
	// Seconds on the clock the level scripts share with every machine (Gen3ScriptClock).
	double _scriptSeconds;
	GameObject _marker;
	bool _looked;

	AtmosphereCluster _cluster;
	BloomSettings _bloomSettings = BloomSettings.Fallback;
	double _nextLocate;
	readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
	double _lastTime = -1;

	readonly Gen3PostFx _postFx = new();
	// Halo CE and Halo 2 models a game puts on the map (Sandbox's CE and Halo 2 weapons), lit by it.
	readonly Gen3CeObjectLights _ceObjectLights = new();
	// Dynamic Halo 3 models spawned at runtime (FP viewmodels, held/dropped weapons, equipment, projectiles), lit by the map's probes and cubemaps.
	readonly Gen3DynamicObjectLights _dynamicObjectLights = new();
	CommandList _post;
	readonly CameraLists _postLists = new();
	HaloMotionVectors _motionVectors;
	CommandList _underwater;
	readonly CameraLists _underwaterLists = new();
	(BloomSettings Bloom, float Stops, int Debug)? _postBuiltFor;

	// The sun's shadow casters for halo3_shader: every renderer's bounds as a sphere, with its half extents.
	readonly ShadowCasters<object> _shadowCasters = new( "halo3 shadow casters", "Halo3ShadowCasterExtents", _ => null, ( renderer, _ ) =>
	{
		var bounds = renderer.Bounds;
		return new Vector4( bounds.Center, bounds.Size.Length * 0.5f );
	} );

	// Leaves the marker in the scene being built and starts watching for it.
	public static void Mark( CacheFile cache, ZoneSetScene zoneSet = null )
	{
		var marker = Marker.Leave( System.IO.Path.GetFileNameWithoutExtension( cache.FilePath ) );
		marker.Tags.Add( HaloSceneMarkers.GameTag( cache.Game.Ident ) );
		if ( zoneSet is not null )
		{
			marker.Tags.Add( HaloSceneMarkers.FixedZoneSetTag );
			marker.Tags.Add( HaloSceneMarkers.ZoneSetTag( zoneSet.SceneKey ) );
		}
		Watch();
	}

	protected override void OnDestroy()
	{
		_script?.Dispose();
		_script = null;
		_levelAudio?.Dispose();
		_levelAudio = null;
		_scriptClock?.Withdraw();
		_zoneSets?.Dispose();
		_zoneSets = null;
		RemoveFallbackEnvmap();
		RemovePostFx();
		_visr?.Delete();
		_visr = null;
		_postFx.Delete();
		_distortion?.Delete();
		_patchyFog?.Delete();
		_weather?.Delete();
		_shadowCasters.Clear( Scene );
		if ( Scene.IsValid() )
		{
			Scene.RenderAttributes.Set( "Halo3ReachCloudTexture", -1f );
			Scene.RenderAttributes.Set( "Halo3ReachWetness", Vector4.Zero );
			Scene.RenderAttributes.Set( "Halo3ReachWetNoise", -1f );
		}
	}

	// Every renderer that casts into the sun's shadow map (the level's are off), the nearest first.
	void UploadShadowCasters( Vector3 eye )
	{
		_shadowCasters.Upload( Scene, eye );
		// Only set from the convar when it's on, so a script can set the attribute itself (the mount's convars aren't known to the editor's console).
		if ( ShadowDebug > 0 )
			Scene.RenderAttributes.Set( "Halo3ShadowDebug", (float)ShadowDebug );
	}

	// The level scripts at the tick the shared clock has reached, which a late joiner's first frame fast-forwards to.
	void RunScripts()
	{
		if ( _scriptClock?.Elapsed( Time.NowDouble ) is not { } seconds )
			return;
		_scriptSeconds = seconds;
		try
		{
			if ( !_scriptRead )
			{
				_scriptRead = true;
				_script = Gen3LevelScript.For( _cache, Scene, _scriptClock.Seed );
			}
			_script?.AdvanceTo( (int)Math.Min( Math.Floor( seconds * 30 ), int.MaxValue ) );
		}
		catch ( Exception e )
		{
			Mount?.Logger.Warning( e, $"{_cache.Name}'s level scripts: {e.Message}" );
			_script?.Dispose();
			_script = null;
		}
	}

	// The map's camera fx, clusters and weather, looked up once from the marker's name.
	bool Look()
	{
		if ( _looked )
			return _atmospherics is not null;

		_looked = true;
		try
		{
			if ( FindMap() is not (var marker, var cache) )
				return false;

			_cache = cache;
			_marker = marker;
			_cookTorranceCc = Table( cache, "rasterizer\\cc0236" );
			_cookTorranceDd = Table( cache, "rasterizer\\dd0236" );
			_exposureWeights = Table( cache, "shaders\\default_bitmaps\\bitmaps\\auto_exposure_weight" );
			_cameraFx = CameraFxTag.ForScenario( cache );
			if ( _cameraFx is not null )
				CameraFxs.AddOrUpdate( Scene, _cameraFx );
			_atmospherics = new ClusterAtmospherics( cache );
			var fixedZoneSet = marker.Tags.Has( HaloSceneMarkers.FixedZoneSetTag );
			_zoneSet = HaloSceneMarkers.ZoneSetOf( marker ) is { } zoneSetKey
				? Mount?.Profile.ZoneSetScenes.FirstOrDefault( z => string.Equals( z.SceneKey, zoneSetKey, StringComparison.OrdinalIgnoreCase ) )
				: null;
			_zoneSets = fixedZoneSet ? null : new ZoneSetSwitcher( cache, _atmospherics );
			_weather = new Gen3Weather( cache );
			_levelAudio = new Gen3LevelAudio( cache, Scene, _zoneSet );
			_bloomSettings = BloomSettings.From( _cameraFx );
			var reach = cache.Game.Look == Gen3Look.Reach;
			LocalNorths.AddOrUpdate( Scene, new( reach && cache.Scenario is { Address: not 0 } scnr ? scnr.Data.F32( 0x20 ) : 0f ) );
			_screenEffects = new Gen3ScreenEffects( reach ? null : ScreenEffectTag.ForScenario( cache ) );
			_reachGrading = reach ? ReachScreenEffectTag.ForScenario( cache )?.Grading() ?? ReachGrading.Neutral : null;
			_reachFogs = reach ? AtmosphereFogTag.Palette( cache ) : null;
			_reachPatchy = reach ? AtmosphereFogTag.PatchyPalette( cache ) : null;
			_reachDumplings = reach ? AtmosphereDumpling.ReadAll( cache ) : null;
			_fogSmoother.Reset();
			if ( reach )
			{
				LoadReachClouds( cache );
				_reachWetNoise = Table( cache, "rasterizer\\rain\\rain_noise_boundary" );
				_fogBlendTime = FogWeightSmoother.TimeConstantFromCameraFx( _cameraFx );
				_reachFallbackFog = _reachFogs is not null ? Array.FindIndex( _reachFogs, f => f is not null ) : -1;
				if ( _reachFogs is { Length: > 0 } )
				{
					_reachTargetWeights = new float[_reachFogs.Length];
					_reachFinalWeights = new float[_reachFogs.Length];
				}
				_hasMultiFog = (_reachFogs is { Length: > 1 }) || (_reachDumplings is { Length: > 0 });
			}
			else if ( _atmospherics.Settings.Count > 1 )
			{
				_halo3Settings = Enumerable.Range( 0, _atmospherics.Settings.Count ).Select( i => SkyAtmosphereTag.Setting( cache, i ) ).ToArray();
				_halo3Blend = SkyAtmosphereBlend.Read( cache );
				_portalGraph = new ClusterPortalGraph( cache, _atmospherics );
				_halo3TargetWeights = new float[_halo3Settings.Length];
				_fogBlendTime = FogWeightSmoother.TimeConstantFromCameraFx( _cameraFx, fallbackSeconds: 0.5f );
				_hasMultiFog = true;
			}
			var measure = cache.Game.Offsets.CameraFx;
			_postFx.MeasureRule = new Vector2( float.IsFinite( measure.MeasureClamp ) ? measure.MeasureClamp : 1e9f, measure.MeasureStops );
			_postFx.ReachBloom = cache.Game.Look == Gen3Look.Reach;
			Gen3ScreenEffects.Register( Scene, _screenEffects );
			_visr = Gen3Visr.For( cache, Scene, marker );
			_distortion = new Gen3Distortion();
			Gen3Distortion.Register( Scene, _distortion );
			_patchyFog = Gen3PatchyFog.For( cache, Scene.SceneWorld );
			_levelSpan = LevelSpan( cache );
			_water = new WaterVolumes( cache );
			ReadMotionBlur( cache );
			_scriptClock = fixedZoneSet ? null : new Gen3ScriptClock( cache.Game.Ident, cache.Name, Scene );
		}
		catch ( Exception e )
		{
			(Mount ?? Gen3Mount.First)?.Logger.Warning( e, $"Couldn't read the Halo 3 screen effects: {e.Message}" );
			_atmospherics = null;
		}
		return _atmospherics is not null;
	}

	(GameObject Marker, CacheFile Cache)? FindMap()
	{
		var marker = Marker.Find( Scene );
		return marker is not null && Gen3Mount.Find( HaloSceneMarkers.GameOf( marker ) ) is { } mount && mount.GetMap( Marker.MapOf( marker ) ) is { } cache ? (marker, cache) : null;
	}

	// A map changed under a MapInstance takes its marker with it: going too lets Watch add a fresh upkeep for the next map.
	bool LeaveWithMarker()
	{
		if ( _marker is null || _marker.IsValid() )
			return false;
		GameObject.Destroy();
		return true;
	}

	// The map's man cannons and gravity lifts (PhantomVolumes), in step with physics; the map is looked up again every PhantomMapInterval steps until found.
	readonly PhantomVolumes _phantoms = new();
	CacheFile _phantomCache;
	int _phantomSteps;
	const int PhantomMapInterval = 50;

	// IFixedUpdateSubscriber is what gets OnFixedUpdate called.
	protected override void OnFixedUpdate()
	{
		if ( Scene.IsEditor || LeaveWithMarker() )
			return;
		if ( (_phantomCache ??= _cache) is null && _phantomSteps++ % PhantomMapInterval == 0 )
			_phantomCache = FindMap()?.Cache;
		if ( _phantomCache is not { } cache || cache.File.IsDisposed )
			return;
		_phantoms.Keep( Scene, cache.Name, () => Gen3ObjectPhantoms.Build( cache ) );
		_phantoms.Step( Scene, Halo3Mount.WorldScale );
	}

	// A dedicated server draws nothing, so OnPreRender never runs there; it still keeps the script clock its clients go by.
	protected override void OnUpdate()
	{
		if ( !Application.IsHeadless || LeaveWithMarker() )
			return;
		if ( _scriptClock is null && FindMap() is (var marker, var cache) )
		{
			(_marker, _cache) = (marker, cache);
			if ( !marker.Tags.Has( HaloSceneMarkers.FixedZoneSetTag ) )
				_scriptClock = new Gen3ScriptClock( cache.Game.Ident, cache.Name, Scene );
		}
		_scriptClock?.Elapsed( Time.NowDouble );
	}

	static Texture Table( CacheFile cache, string path )
	{
		var tag = cache.FindTag( path, "bitm" );
		if ( tag is null )
			return null;
		var texture = Gen3Mount.Of( cache ) is { } mount ? Texture.Load( mount.TexturePath( tag.Path ) ) : null;
		return texture is null || texture.IsError ? null : texture;
	}

	// IPreRenderSubscriber is what gets OnPreRender called; mount components declare it themselves.
	protected override void OnPreRender()
	{
		if ( LeaveWithMarker() || !Look() || _cache.File.IsDisposed )
			return;
		_renderFrames++;

		// Lookup tables read through attributes, which ask texture streaming for no mips: they must be whole.
		_cookTorranceCc?.MarkUsed( 65535 );
		_cookTorranceDd?.MarkUsed( 65535 );
		_exposureWeights?.MarkUsed( 65535 );

		if ( _cookTorranceCc is not null && _cookTorranceDd is not null )
		{
			Scene.RenderAttributes.Set( "Halo3CookTorranceCc", _cookTorranceCc );
			Scene.RenderAttributes.Set( "Halo3CookTorranceDd", _cookTorranceDd );
			Scene.RenderAttributes.Set( "Halo3HasCookTorranceTables", 1f );
		}

		var now = _clock.Elapsed.TotalSeconds;
		var frameTime = _lastTime < 0 ? 0 : (float)(now - _lastTime);
		var dt = Math.Clamp( frameTime, 0, 0.1f );
		_lastTime = now;
		Mount?.Materials.Animate( Time.Now );
		RunScripts();
		_levelAudio?.Update( Scene );

		// The view the weather last drew for (the editor's too), else the scene's camera; with neither, the weather object still goes in the world to learn the view.
		var camera = Camera();
		if ( (_weather.LastCamera ?? camera?.WorldPosition) is not { } eye )
		{
			_weather.KeepAround( Scene.SceneWorld, null );
			return;
		}

		// Update the camera cluster immediately when crossing clusters on multi-fog maps, or on LocateInterval otherwise.
		var eyeWu = new System.Numerics.Vector3( eye.x / Halo3Mount.WorldScale, eye.y / Halo3Mount.WorldScale, eye.z / Halo3Mount.WorldScale );
		var timedLocate = now >= _nextLocate;
		if ( timedLocate || _cluster is null || _hasMultiFog || !_cluster.Contains( eyeWu ) )
		{
			if ( timedLocate )
				_nextLocate = now + LocateInterval;
			var located = _atmospherics.Locate( eyeWu ) ?? _cluster;
			if ( located != _cluster || timedLocate )
			{
				_cluster = located;
				_weather.SetActive( _atmospherics.WeatherOf( _cluster ) );
				_bloomSettings = EffectiveBloomSettings();
			}
		}

		Gen3ObjectLighting.ApplyOnce( Scene, _cache, _zoneSet );
		Gen3ObjectLighting.Keep( Scene );
		KeepReachFog( eyeWu, dt );
		KeepHalo3Fog( eyeWu, dt );
		KeepReachClouds( now );
		_ceObjectLights.Update( Scene, _cache, camera );
		_dynamicObjectLights.Update( Scene, _cache, camera );
		UploadShadowCasters( eye );
		_zoneSets?.Update( Scene, eye );
		EnsureFallbackEnvmap( camera, eye );
		// Halo draws the whole level however far it reaches (Forge World's mountains are kilometres out), past the game camera's own far plane.
		if ( camera is not null && camera.ZFar < _levelSpan )
			camera.ZFar = _levelSpan;

		try
		{
			_weather.KeepAround( Scene.SceneWorld, eye );
			_weather.Update( Scene, dt );
		}
		catch ( Exception e )
		{
			Mount?.Logger.Warning( $"Couldn't update the {_cache.Game.Title} weather: {e.Message}" );
		}

		// Reach surface wetness and puddle noise boundary map for halo3_shader.
		if ( _cache.Game.Look == Gen3Look.Reach )
		{
			_reachWetNoise?.MarkUsed( 65535 );
			var wet = _weather.ReachWetness;
			Scene.RenderAttributes.Set( "Halo3ReachWetness", new Vector4( wet, _weather.ReachRippleStrength, 1f / Halo3Mount.WorldScale, wet > 0.001f ? 1f : 0f ) );
			Scene.RenderAttributes.Set( "Halo3ReachWetNoise", _reachWetNoise is not null ? (float)_reachWetNoise.Index : -1f );
		}

		if ( camera is not null )
		{
			if ( _visr is not null )
			{
				_visr.Step( Scene, camera, _screenEffects, Exposure, dt );
				if ( _visr.CameraFxOverride != _visrCameraFx )
				{
					_visrCameraFx = _visr.CameraFxOverride;
					_bloomSettings = EffectiveBloomSettings();
				}
			}
			KeepPostFx( camera );
			_screenEffects.Step( dt );
			var frame = Frame( camera, frameTime );
			_postFx.Update( frame );
			_visr?.KeepPass( Scene, camera, _postFx, _bloomSettings );
			KeepUnderwater( camera, frame );
			if ( _reachPatchy is not null )
				_patchyFog?.Update( camera, _blendedReachPatchy ?? AtmosphereFogTag.PatchyForCluster( _reachPatchy, _atmospherics.FogOf( _cluster ) ), dt );
			else
				_patchyFog?.Update( camera, _blendedHalo3Atmosphere ?? SettingOf( _cluster ), dt );
		}
		ShareHdrWithSky();
		// The map's fixed exposure for what draws without the post-processing (halo3_weather's fallback; halo3_shader takes it per renderer).
		Scene.RenderAttributes.Set( "Halo3SceneExposureStops", Exposure );
		// The camera fx's self-illumination exposure (halo3_shader's H3SelfIllumExposure).
		if ( _cameraFx is not null )
			Scene.RenderAttributes.Set( "Halo3SelfIllumExposure", new Vector2( _cameraFx.SelfIllumPreferredExposure, _cameraFx.SelfIllumExposureChange ) );
	}

	BloomSettings EffectiveBloomSettings()
	{
		var entry = _atmospherics.CameraFxOf( _cluster );
		if ( _visr?.CameraFxOverride is { } visrFx )
		{
			var clusterFx = entry?.CameraFx is { } own ? CameraFxTag.Get( own, _cameraFx ) : _cameraFx;
			return BloomSettings.From( CameraFxTag.Get( visrFx, clusterFx ) );
		}
		return BloomSettings.From( _cameraFx, entry );
	}

	// The camera cluster's sky atmosphere setting, read once per setting; the map's own when the cluster names none, as the atmosphere fog does (all of Guardian's clusters).
	Gen3Atmosphere SettingOf( AtmosphereCluster cluster )
	{
		if ( _atmospherics?.SettingOf( cluster ) is not { } setting )
			return Mount?.Materials.Atmosphere( _cache );
		if ( !_settings.TryGetValue( setting.Index, out var atmosphere ) )
			_settings[setting.Index] = atmosphere = Gen3Atmosphere.ForSetting( _cache, setting.Index );
		return atmosphere;
	}

	// Reach's fog table constants for the camera's height (ReachFogConstants), blending atmosphere dumplings spatially and cluster fog switches smoothly over time.
	void KeepReachFog( System.Numerics.Vector3 eyeWu, float dt )
	{
		if ( _reachFogs is not { Length: > 0 } )
			return;

		AtmosphereFogTag fog;
		if ( !_hasMultiFog )
		{
			var clusterFog = _atmospherics.FogOf( _cluster );
			fog = AtmosphereFogTag.ForCluster( _reachFogs, clusterFog );
			_blendedReachPatchy = _reachPatchy is not null ? AtmosphereFogTag.PatchyForCluster( _reachPatchy, clusterFog ) : null;
		}
		else
		{
			Array.Clear( _reachTargetWeights );
			var clusterFog = _atmospherics.FogOf( _cluster );
			var targetIndex = clusterFog >= 0 && clusterFog < _reachFogs.Length && _reachFogs[clusterFog] is not null ? clusterFog : _reachFallbackFog;
			if ( targetIndex >= 0 )
				_reachTargetWeights[targetIndex] = 1f;

			var smoothedCluster = _fogSmoother.Step( _reachTargetWeights, dt, _fogBlendTime );
			FogBlending.CombineReachWeights( _reachDumplings, eyeWu, smoothedCluster, _reachFallbackFog, _reachFinalWeights );
			fog = FogBlending.BlendReachFog( _reachFogs, _reachFinalWeights );
			_blendedReachPatchy = _reachPatchy is not null ? FogBlending.BlendReachPatchy( _reachPatchy, _reachFinalWeights ) : null;
		}
		if ( fog is null )
			return;

		_reachFog = ReachFogConstants.Build( fog, eyeWu.Z );
		SetReachFog( Scene.RenderAttributes, _reachFog.Value, 1 / Halo3Mount.WorldScale );
	}

	// The camera's Reach fog constants this frame (KeepReachFog), which ShareHdrWithSky passes on to the 3D skybox.
	ReachFogConstants? _reachFog;

	// unitsPerInch: Halo world units per s&box unit of the positions the draws see.
	static void SetReachFog( RenderAttributes a, ReachFogConstants c, float unitsPerInch )
	{
		static Vector4 V( System.Numerics.Vector4 v ) => new( v.X, v.Y, v.Z, v.W );
		a.Set( "Halo3ReachFogAtm0", V( c.Atm0 ) );
		a.Set( "Halo3ReachFogAtm1", V( c.Atm1 ) );
		a.Set( "Halo3ReachFogAtm2", V( c.Atm2 ) );
		a.Set( "Halo3ReachFogAtm3", V( c.Atm3 ) );
		a.Set( "Halo3ReachFogLight0", V( c.Fog0 ) );
		a.Set( "Halo3ReachFogLight1", V( c.Fog1 ) );
		a.Set( "Halo3ReachFogLight2", V( c.Fog2 ) );
		a.Set( "Halo3ReachFogLut0", V( c.Lut0 ) );
		a.Set( "Halo3ReachFogLut1", V( c.Lut1 ) );
		a.Set( "Halo3ReachFogLut2", V( c.Lut2 ) );
		a.Set( "Halo3ReachFogScale", new Vector4( unitsPerInch, 1, c.HasFogLight ? 1 : 0, 0 ) );
	}

	// Halo 3 and ODST cluster-to-cluster skya fog blending using portal distances from skya +0x20..+0x28 with smooth fallback across non-portal transitions.
	void KeepHalo3Fog( System.Numerics.Vector3 eyeWu, float dt )
	{
		if ( _halo3Settings is not { Length: > 1 } || _portalGraph is null )
			return;

		var found = _portalGraph.ComputeWeights( _cluster, eyeWu, _halo3Blend, c => _atmospherics.SettingOf( c )?.Index ?? -1, _halo3TargetWeights );
		if ( !found )
		{
			Array.Clear( _halo3TargetWeights );
			var fallback = _atmospherics.SettingOf( _cluster )?.Index ?? 0;
			if ( fallback >= 0 && fallback < _halo3TargetWeights.Length )
				_halo3TargetWeights[fallback] = 1f;
		}

		// Maps with valid portal blend distances blend spatially with light smoothing for BSP jumps; degenerate Min>=Max maps use the full temporal blend.
		var smoothTau = _halo3Blend.MinDistance >= _halo3Blend.MaxDistance ? _fogBlendTime : MathF.Min( _fogBlendTime, 0.2f );
		var weights = _fogSmoother.Step( _halo3TargetWeights, dt, smoothTau );

		var singleIndex = -1;
		var activeCount = 0;
		for ( var i = 0; i < weights.Length; i++ )
		{
			if ( weights[i] > 1e-5f )
			{
				singleIndex = i;
				activeCount++;
			}
		}

		Gen3Atmosphere atmosphere;
		if ( activeCount == 1 )
		{
			if ( !_settings.TryGetValue( singleIndex, out atmosphere ) )
				_settings[singleIndex] = atmosphere = Gen3Atmosphere.FromSetting( _halo3Settings[singleIndex] );
		}
		else
		{
			atmosphere = Gen3Atmosphere.FromSetting( FogBlending.BlendHalo3Atmosphere( _halo3Settings, weights ) );
		}

		_blendedHalo3Atmosphere = atmosphere;
		atmosphere?.Apply( Scene.RenderAttributes );
	}

	// Loads the scenario sky's scrolling cloud shadow texture and sun direction (scnr sky +0x10..0x2B).
	void LoadReachClouds( CacheFile cache )
	{
		if ( cache.Scenario is not { Address: not 0 } scnr || Gen3Mount.Of( cache ) is not { } mount )
			return;
		var scenario = new ScenarioTag( scnr );
		var sky = scenario.Skies.FirstOrDefault( s => s.Clouds() is { Texture.Address: not 0 } );
		if ( sky?.Clouds() is not { Texture: { Address: not 0 } bitmap } clouds )
			return;
		var texture = Texture.Load( mount.TexturePath( bitmap.Path ) );
		if ( texture is null || texture.IsError )
			return;
		var sun = ScenarioObjectsBuilder.SkyLighting( scenario )?.DominantDirection ?? System.Numerics.Vector3.UnitZ;
		if ( sun.LengthSquared() > 1e-6f )
			sun = System.Numerics.Vector3.Normalize( sun );
		var srgb = Gen3Textures.IsSrgb( bitmap );
		var srgbView = srgb && Borealis.HasSrgbView( texture );
		_reachClouds = clouds;
		_reachCloudTexture = texture;
		_reachCloudIndex = texture.Index + (srgbView ? 1 : 0);
		_reachCloudDecodeSrgb = srgb && !srgbView;
		_reachCloudSun = sun;
	}

	// Uploads the active scrolling cloud shadow gel projection for Reach dual-vMF surfaces and decorators.
	void KeepReachClouds( double now )
	{
		if ( _reachClouds is not { } clouds || _reachCloudTexture is null || _reachCloudIndex < 0 )
			return;
		_reachCloudTexture.MarkUsed( 65535 );
		var t = _scriptClock is not null ? (float)_scriptSeconds : (float)now;
		var (row0, row1) = clouds.Projection( _reachCloudSun, t );
		var a = Scene.RenderAttributes;
		a.Set( "Halo3ReachCloudTexture", (float)_reachCloudIndex );
		a.Set( "Halo3ReachCloudSrgb", _reachCloudDecodeSrgb ? 1f : 0f );
		a.Set( "Halo3ReachCloudXform0", new Vector4( row0.X, row0.Y, row0.Z, row0.W ) );
		a.Set( "Halo3ReachCloudXform1", new Vector4( row1.X, row1.Y, row1.Z, row1.W ) );
		a.Set( "Halo3ReachCloudSun", new Vector4( _reachCloudSun.X, _reachCloudSun.Y, _reachCloudSun.Z, 1f / Halo3Mount.WorldScale ) );
	}

	// This frame's screen effects and motion blur for the camera.
	PostFrame Frame( CameraComponent camera, float frameTime )
	{
		var view = camera.WorldTransform;
		var eye = view.Position / Halo3Mount.WorldScale;
		var viewer = LocalViewer();
		// First person as the weapons see it (a vehicle's or the player's third-person camera is outside).
		var firstPerson = viewer.IsValid() && !HaloWeapons.HaloSandboxWeapon.SeenFromOutside( viewer, Scene ) && !camera.RenderExcludeTags.Has( "firstperson" );
		var frame = _reachGrading is { } grading
			? _screenEffects.EvaluateReach( grading, eye, view.Rotation.Forward, firstPerson, viewer )
			: _screenEffects.Evaluate( eye, view.Rotation.Forward, firstPerson, viewer );

		// Under water (inside one of the structure design's water volumes), MCC fogs the frame and its LDR alpha of 1 stops the motion blur.
		var water = _water?.At( new System.Numerics.Vector3( eye.x, eye.y, eye.z ) );
		return frame with
		{
			Blur = _motionBlur.Step( _blur, camera, frameTime, _expectedFrameTime, suppress: water is not null ),
			Underwater = water is not null,
			Murkiness = water?.Murkiness ?? 0,
			FogColor = water is null ? default : new Vector3( water.Color.X, water.Color.Y, water.Color.Z ),
		};
	}

	// Returns the local player driving this scene's view, or null in the editor.
	PlayerController LocalViewer() => Scene.IsEditor
		? null
		: Scene.GetAllComponents<PlayerController>().FirstOrDefault( p => !p.IsProxy && (p.Network.Owner is null || p.Network.Owner == Connection.Local) );

	void ReadMotionBlur( CacheFile cache )
	{
		if ( global::Blam.Gen3.Tags.RasterizerMotionBlur.Read( cache ) is not { } d )
			return;
		// ODST and Reach store no tap count; Halo 3's 6 stands in.
		_blur = new MotionBlurFrame( false, 1, d.Taps > 0 ? Math.Clamp( d.Taps, 2, 20 ) : 6, new Vector2( d.MaximumBlur.X, d.MaximumBlur.Y ), new Vector2( d.BlurScale.X, d.BlurScale.Y ), d.CenterFalloff, Vector2.Zero );
		_expectedFrameTime = d.ExpectedDt > 0 ? d.ExpectedDt : 0.03f;
	}

	// Keeps the post-processing for the current settings on the scene's camera (which the editor's view runs too), rebuilt when the camera fx changes.
	void KeepPostFx( CameraComponent camera )
	{
		var key = (_bloomSettings, Exposure, Gen3PostFx.Debug);
		if ( camera == _postLists.Camera && _postBuiltFor == key )
			return;

		RemovePostFx();
		_post = _postFx.Build( key.Item1, key.Item2, _exposureWeights, _distortion );
		_postBuiltFor = key;
		_postLists.Attach( camera );
		if ( _post is null )
			return;

		_postLists.Add( _post, Stage.BeforePostProcess );
		_motionVectors = HaloMotionVectors.AddTo( camera );
		SetHdr( true );
	}

	// What halo3_shader's water reads of the camera under water: x 1 under water (the surfaces are seen from below), y 1 to fog them as MCC (only with the post-processing on, whose units the fog colour is in), z murkiness; and the fog colour.
	public const string CameraUnderwaterAttribute = "Halo3CameraUnderwater";
	public const string UnderwaterFogAttribute = "Halo3UnderwaterFog";

	// MCC's underwater pass on the camera while it's inside a water volume (and the post-processing runs), and the water surfaces' view of it.
	void KeepUnderwater( CameraComponent camera, in PostFrame frame )
	{
		var fog = frame.Underwater && _post is not null;
		if ( !fog || camera != _underwaterLists.Camera )
			RemoveUnderwater();
		if ( fog && _underwaterLists.Camera is null && (_underwater ??= _postFx.BuildUnderwater()) is not null )
		{
			_underwaterLists.Attach( camera );
			_underwaterLists.Add( _underwater, Stage.AfterSkybox );
		}
		Scene.RenderAttributes.Set( CameraUnderwaterAttribute, new Vector4( frame.Underwater ? 1 : 0, fog ? 1 : 0, frame.Murkiness, 0 ) );
		Scene.RenderAttributes.Set( UnderwaterFogAttribute, frame.FogColor );
	}

	void RemoveUnderwater()
	{
		_underwaterLists.Detach();
	}

	// The materials' HDR output and exposure state (ShareHdrWithSky passes them on to the 3D skybox).
	void SetHdr( bool on )
	{
		Scene.RenderAttributes.Set( Gen3PostFx.HdrAttribute, on ? 1f : 0f );
		Scene.RenderAttributes.Set( Gen3PostFx.StateAttribute, on && _postFx.State is { } state ? (float)state.Index : -1f );
	}

	// The 3D skybox's draws see neither this scene's attributes nor their own scene's, only their renderers': without these the sky tone maps itself and the post-processing tone maps it again (Valhalla's sky washed out to white, its ring and far mountains gone).
	void ShareHdrWithSky()
	{
		var hdr = Scene.RenderAttributes.GetFloat( Gen3PostFx.HdrAttribute );
		var state = Scene.RenderAttributes.GetFloat( Gen3PostFx.StateAttribute, -1f );
		var probe = SkyProbe();
		foreach ( var skybox in Scene.GetAllComponents<Skybox3D>() )
		{
			// The scene the engine's Skybox3D builds from its scene file, which has no public accessor.
			if ( EngineInternals.SkyboxScene( skybox ) is not { } sky || !sky.IsValid() )
				continue;
			foreach ( var renderer in sky.GetAllComponents<ModelRenderer>() )
			{
				renderer.Attributes.Set( Gen3PostFx.HdrAttribute, hdr );
				renderer.Attributes.Set( Gen3PostFx.StateAttribute, state );
				// MCC draws the sky with the level's self-illumination exposure; Reach's skies are self-illumination alone.
				if ( _cameraFx is not null )
					renderer.Attributes.Set( "Halo3SelfIllumExposure", new Vector2( _cameraFx.SelfIllumPreferredExposure, _cameraFx.SelfIllumExposureChange ) );
				// Reach's height fog, at the sky's true distances (the skybox scene is SkyboxScale times smaller): without it the sky lost MCC's haze over its cloud layers (Boneyard's storm, Powerhouse's clouds came out raw, dark and contrasty).
				if ( _reachFog is { } reachFog )
					SetReachFog( renderer.Attributes, reachFog, ScenarioObjectsBuilder.SkyboxScale / Halo3Mount.WorldScale );
				// cook_torrance's area specular tables: without them the sky water's environment map took the Schlick stand-in, far darker at a grazing view than MCC's.
				if ( _cookTorranceCc is not null && _cookTorranceDd is not null )
				{
					renderer.Attributes.Set( "Halo3CookTorranceCc", _cookTorranceCc );
					renderer.Attributes.Set( "Halo3CookTorranceDd", _cookTorranceDd );
					renderer.Attributes.Set( "Halo3HasCookTorranceTables", 1f );
				}
				if ( probe is not null && renderer.Attributes.GetFloat( "Halo3HasProbe" ) < 0.5f )
					Gen3Lightmap.SetProbe( renderer.Attributes, probe );
				if ( IsSkyObject( renderer.GameObject ) )
				{
					// Objects hung on the sky (Standoff's dishes) are fogged as the level's objects are, at their true distance.
					Mount?.Materials.SetSceneLook( renderer.Attributes, _cache, ScenarioObjectsBuilder.SkyboxScale, atmosphereOverride: _blendedHalo3Atmosphere );
					KeepSkyAnimation( renderer );
				}
			}
		}
	}

	static bool IsSkyObject( GameObject go )
	{
		for ( var g = go; g.IsValid(); g = g.Parent )
		{
			if ( g.Tags.Has( ScenarioObjectsBuilder.SkyObjectTag ) )
				return true;
		}
		return false;
	}

	readonly Dictionary<SkinnedModelRenderer, float> _skyAnimationRates = new();

	// The 3D skybox steps its scene more than once a frame (Standoff's dishes turned 2.4 times too fast), so a looping animation there is held still and set to the time the scripts' shared clock says.
	void KeepSkyAnimation( ModelRenderer renderer )
	{
		if ( renderer is not SkinnedModelRenderer skinned || string.IsNullOrEmpty( skinned.Sequence.Name ) || !skinned.Sequence.Looping )
			return;
		if ( !_skyAnimationRates.TryGetValue( skinned, out var rate ) )
		{
			_skyAnimationRates[skinned] = rate = skinned.PlaybackRate;
			skinned.PlaybackRate = 0;
		}
		var duration = skinned.Sequence.Duration;
		if ( duration > 0 )
			skinned.Sequence.Time = (float)(_scriptSeconds * rate % duration);
	}

	LightProbe _skyProbe;
	bool _skyProbeRead;

	// The sky object's lighting, for its meshes without baked vertex colours (Zanzibar's islands were dark silhouettes on the neutral ambient): MCC finds no lightmap under the sky's origin and lights it with the sky model's own SH (RenderModelTag.Lighting). The lightmap under the origin took Zanzibar's courtyard sand with a ground bounce, which greyed its far sea.
	LightProbe SkyProbe()
	{
		if ( _skyProbeRead )
			return _skyProbe;
		_skyProbeRead = true;
		try
		{
			_skyProbe = ScenarioObjectsBuilder.SkyLighting( new ScenarioTag( _cache.Scenario ) );
		}
		catch ( Exception e )
		{
			Mount?.Logger.Warning( e, $"Couldn't light the {_cache.Game.Title} sky: {e.Message}" );
		}
		return _skyProbe;
	}

	void RemovePostFx()
	{
		RemoveUnderwater();
		_postLists.Detach();
		if ( _motionVectors.IsValid() )
			_motionVectors.Destroy();
		_motionVectors = null;
		_post = null;
		_postBuiltFor = null;
		if ( Scene.IsValid() )
			SetHdr( false );
	}

	CameraComponent Camera() => SceneCameras.Main( Scene );

	float _levelSpan;

	// The diagonal of every BSP's world bounds in inches, with a margin: the farthest any level geometry can be from a camera inside it.
	static float LevelSpan( CacheFile cache )
	{
		var at = cache.Game.Offsets.StructureBsp;
		var min = new Vector3( float.MaxValue );
		var max = new Vector3( float.MinValue );
		foreach ( var bsp in new ScenarioStructureBsps( cache ).Bsps )
		{
			if ( bsp.Bsp is not { Data.IsNull: false } tag )
				continue;
			var d = tag.Data;
			var lo = new Vector3( d.F32( at.WorldBounds ), d.F32( at.WorldBounds + 8 ), d.F32( at.WorldBounds + 0x10 ) );
			var hi = new Vector3( d.F32( at.WorldBounds + 4 ), d.F32( at.WorldBounds + 0xC ), d.F32( at.WorldBounds + 0x14 ) );
			if ( !float.IsFinite( lo.x + lo.y + lo.z + hi.x + hi.y + hi.z ) || hi.x < lo.x || hi.y < lo.y || hi.z < lo.z || (hi - lo).Length > 100_000 )
				continue;
			min = Vector3.Min( min, lo );
			max = Vector3.Max( max, hi );
		}
		return max.x < min.x ? 0 : (max - min).Length * Halo3Mount.WorldScale * 1.1f;
	}

	// Places one lightweight realtime EnvmapProbe (rendered once on enable) in play scenes without one so stock metallic s&box props get environment reflections (dynamic probes don't run in editor scenes).
	void EnsureFallbackEnvmap( CameraComponent camera, Vector3 eye )
	{
		if ( _envmapChecked || Scene.IsEditor || Application.IsHeadless || _renderFrames < 5 )
			return;
		_envmapChecked = true;
		if ( Scene.GetAllComponents<EnvmapProbe>().Any() )
			return;

		var position = (Scene.GetAllComponents<SpawnPoint>().FirstOrDefault()?.WorldPosition is { } spawn ? spawn + Vector3.Up * 96f : (Vector3?)null)
			?? camera?.WorldPosition
			?? eye;

		using ( Scene.Push() )
		{
			var go = new GameObject( true, "halo3 fallback envmap" );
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

	// Watching for scenes with the marker; every Gen3 mount shares it.
	static readonly SceneFeature Feature = SceneFeature.Of<Gen3SceneUpkeep>( "halo3 scene upkeep", null, scene => HaloSceneMarkers.HasGen3Map( scene ), "Couldn't add the Halo 3 scene upkeep" );

	public static void Watch() => SceneWatcher.Watch( Feature );
}
