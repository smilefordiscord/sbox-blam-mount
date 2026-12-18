using Sandbox.Internal;
using Sandbox.Rendering;

namespace Sandbox.Mounting.Blam;

// The motion blur for a frame: Halo 3 rasg's taps, max blur, blur scale and centre falloff, expected / last frame time, on unless the camera jumped, the crosshair in NDC, and s&box's motion blur strength.
readonly record struct MotionBlurFrame( bool On, float TimeScale, int Taps, Vector2 Maximum, Vector2 Scale, float CentreFalloff, Vector2 Crosshair, float Strength = 1 );

// Halo 3's per-pixel motion blur settings and s&box's motion blur strength slider, shared by Halo CE, Halo 2 and Halo 3.
static class HaloMotionBlur
{
	public const string ShaderPath = "shaders/halo_motion_blur.shader";

	// Before Halo 2's bloom (0) and sun glare (500), matching Halo 3's order (motion blur before bloom).
	public const int Order = -100;

	// Halo 3's rasg defaults (globals\rasterizer_globals: taps 6, max 0.03/0.05, scale 0.05/0.15, centre falloff 1.4, expected dt 0.03).
	public const float DefaultExpectedFrameTime = 0.03f;
	public static readonly MotionBlurFrame Default = new( false, 1, 6, new Vector2( 0.03f, 0.05f ), new Vector2( 0.05f, 0.15f ), 1.4f, Vector2.Zero );

	static float _cachedScale = 1;
	static float _cachedScaleTime = -1;

	// s&box's motion blur setting: 0 when the player turned it off, else the strength slider (1 is Halo's strength), read once per frame.
	public static float Scale
	{
		get
		{
			var now = RealTime.Now;
			if ( now != _cachedScaleTime )
			{
				_cachedScaleTime = now;
				_cachedScale = float.TryParse( ConsoleSystem.GetValue( "r_motionblur_scale" ), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var s ) ? Math.Max( s, 0 ) : 1;
			}
			return _cachedScale;
		}
	}
}

// Tracks the camera's last view to suppress blur on cuts and teleports, matching Halo 3 MCC (>60 degrees turn or >5 world units jump).
sealed class MotionBlurTracker
{
	Transform? _lastView;

	public void Reset() => _lastView = null;

	public MotionBlurFrame Step( in MotionBlurFrame settings, CameraComponent camera, float frameTime, float expectedFrameTime, bool suppress = false )
	{
		var view = camera.WorldTransform;
		var strength = HaloMotionBlur.Scale;
		var on = !suppress && strength > 0 && _lastView is { } last
			&& last.Rotation.Forward.Dot( view.Rotation.Forward ) >= 0.5f && last.Rotation.Up.Dot( view.Rotation.Up ) >= 0.5f
			&& last.Position.Distance( view.Position ) <= 5 * MccMount.WorldScale;
		_lastView = view;
		var scale = frameTime > 1e-4f ? expectedFrameTime / frameTime : 1;
		return settings with { On = on, TimeScale = scale, Strength = strength };
	}
}

// Asks s&box for objects' own motion while the per pixel motion blur is on: Borealis resolves it only for a camera whose post-processing says it reads it (internal to the engine, see EngineInternals), and the Halo motion blur is a command list, not a post-process.
sealed class HaloMotionVectors : BasePostProcess<HaloMotionVectors>
{
	// Asking from a new scene's first frames lets Borealis resolve motion against the last scene's freed targets, which throws mid-frame and leaves the 3D skybox drawing on only some frames (docs/sbox/object-motion-scene-switch.md).
	const int WarmUpRenders = 60;

	int _renders;

	public static HaloMotionVectors AddTo( CameraComponent camera )
	{
		if ( !EngineInternals.CanReadMotion || !camera.IsValid() )
			return null;
		var component = camera.GameObject.AddComponent<HaloMotionVectors>();
		component.Flags |= ComponentFlags.NotSaved | ComponentFlags.Hidden | ComponentFlags.NotNetworked;
		return component;
	}

	public override void Render()
	{
		if ( _renders < WarmUpRenders )
		{
			_renders++;
			return;
		}
		if ( HaloMotionBlur.Scale <= 0 )
			return;
		EngineInternals.LastLayerReadsMotion( Camera );
	}
}

// Standalone Halo 3 per-pixel motion blur command list (halo_motion_blur.shader) for Halo CE and Halo 2 scenes.
sealed class HaloMotionBlurPass
{
	enum Pass { MotionTiles, MotionNeighbours, MotionBlur, MotionVelocity }

	const int ParamTexels = 3;
	static Material _material;

	readonly float[] _paramData = new float[ParamTexels * 4];
	Texture _params;

	public CommandList Build()
	{
		_material ??= Material.Create( "halo/motion_blur.vmat", HaloMotionBlur.ShaderPath );
		if ( _material is null )
			return null;

		if ( _params is null )
		{
			Update( HaloMotionBlur.Default );
			_params = Texture.Create( ParamTexels, 1, ImageFormat.RGBA32323232F ).WithData( new ReadOnlySpan<float>( _paramData ) ).WithDynamicUsage().Finish();
		}

		// Only in views with post-processing: skipped in reflection cubes, mirrors and scope captures.
		var commands = new CommandList( "Halo motion blur" ) { Flags = CommandList.Flag.PostProcess };
		var frame = commands.Attributes.GrabFrameTexture( "HaloMotionBlurFrame" );
		commands.Attributes.GrabDepthTexture( "HaloMotionBlurDepth" );
		var velocity = commands.GetRenderTarget( "halo_motion_velocity", 1, ImageFormat.RGBA16161616F, ImageFormat.None );
		var tiles = commands.GetRenderTarget( "halo_motion_tiles", 16, ImageFormat.RGBA16161616F, ImageFormat.None );
		var neighbours = commands.GetRenderTarget( "halo_motion_tiles_max", 16, ImageFormat.RGBA16161616F, ImageFormat.None );

		commands.Attributes.Set( "HaloMotionBlurParams", _params );
		Draw( commands, Pass.MotionVelocity, frame, velocity );
		commands.Attributes.Set( "HaloMotionVelocity", velocity.ColorTexture );
		Draw( commands, Pass.MotionTiles, velocity, tiles );
		Draw( commands, Pass.MotionNeighbours, tiles, neighbours );

		commands.ClearRenderTarget();
		commands.Attributes.Set( "HaloMotionBlurSource", frame.ColorTexture );
		commands.Attributes.Set( "HaloMotionBlurTiles", neighbours.ColorTexture );
		commands.Attributes.Set( "HaloMotionBlurPass", (int)Pass.MotionBlur );
		commands.Blit( _material );

		commands.ReleaseRenderTarget( velocity );
		commands.ReleaseRenderTarget( tiles );
		commands.ReleaseRenderTarget( neighbours );
		return commands;
	}

	public void Update( in MotionBlurFrame blur )
	{
		void Row( int texel, Vector4 v )
		{
			_paramData[texel * 4] = v.x;
			_paramData[texel * 4 + 1] = v.y;
			_paramData[texel * 4 + 2] = v.z;
			_paramData[texel * 4 + 3] = v.w;
		}

		Row( 0, new Vector4( blur.TimeScale, blur.On ? 1 : 0, blur.Crosshair.x, blur.Crosshair.y ) );
		Row( 1, new Vector4( blur.Maximum.x, blur.Maximum.y, blur.Scale.x, blur.Scale.y ) );
		Row( 2, new Vector4( blur.Taps, blur.CentreFalloff, 0, blur.Strength ) );
		_params?.Update( new ReadOnlySpan<float>( _paramData ), 0, 0, ParamTexels, 1 );
	}

	public void Delete()
	{
		_params?.Dispose();
		_params = null;
	}

	static void Draw( CommandList commands, Pass pass, RenderTargetHandle source, RenderTargetHandle target )
	{
		commands.ResourceBarrierTransition( target, ResourceState.RenderTarget );
		commands.SetRenderTarget( target );
		commands.Attributes.Set( "HaloMotionBlurSource", source.ColorTexture );
		commands.Attributes.Set( "HaloMotionBlurPass", (int)pass );
		commands.Blit( _material );
		commands.ResourceBarrierTransition( target, ResourceState.PixelShaderResource );
	}
}

// Runs Halo 3's custom per-pixel motion blur on every live Halo CE and Halo 2 scene (Halo 3 runs it inside Halo3PostFx).
sealed class HaloMotionBlurScene : Component, Component.ExecuteInEditor, IPreRenderSubscriber
{
	readonly HaloMotionBlurPass _pass = new();
	readonly MotionBlurTracker _tracker = new();
	readonly CameraLists _lists = new();
	readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();

	CommandList _commands;
	HaloMotionVectors _motionVectors;
	GameObject _marker;
	int _framesUntilHalo3Check;
	double _lastTime = -1;

	protected override void OnDisabled() => Detach();

	protected override void OnDestroy()
	{
		Detach();
		_pass.Delete();
	}

	// IPreRenderSubscriber is what gets OnPreRender called; mount components declare it themselves.
	protected override void OnPreRender()
	{
		if ( _marker is null || !_marker.IsValid() )
		{
			if ( HasHalo3Map( Scene ) )
			{
				GameObject.Destroy();
				return;
			}
			_marker = FindMarker( Scene );
			if ( _marker is null )
			{
				GameObject.Destroy();
				return;
			}
			_tracker.Reset();
			_framesUntilHalo3Check = 120;
		}
		else if ( --_framesUntilHalo3Check <= 0 )
		{
			_framesUntilHalo3Check = 120;
			if ( HasHalo3Map( Scene ) )
			{
				GameObject.Destroy();
				return;
			}
		}

		var now = _clock.Elapsed.TotalSeconds;
		var frameTime = _lastTime < 0 ? 0 : (float)(now - _lastTime);
		_lastTime = now;

		var camera = SceneCameras.Main( Scene );
		if ( camera is null || HaloMotionBlur.Scale <= 0 )
		{
			Detach();
			return;
		}

		if ( camera != _lists.Camera )
		{
			Detach();
			_commands ??= _pass.Build();
			if ( _commands is null )
				return;
			_lists.Attach( camera );
			_lists.Add( _commands, Stage.BeforePostProcess, HaloMotionBlur.Order );
			_motionVectors = HaloMotionVectors.AddTo( camera );
		}

		_pass.Update( _tracker.Step( HaloMotionBlur.Default, camera, frameTime, HaloMotionBlur.DefaultExpectedFrameTime ) );
	}

	void Detach()
	{
		_lists.Detach();
		if ( _motionVectors.IsValid() )
			_motionVectors.Destroy();
		_motionVectors = null;
		_tracker.Reset();
	}

	static bool HasHalo3Map( Scene scene ) => scene.FindAllWithTag( Halo3.Halo3SceneUpkeep.MarkerTag ).Any();

	static GameObject FindMarker( Scene scene ) =>
		scene.FindAllWithTag( Halo1.MovingObjectLights.MapTag ).FirstOrDefault( g => g.IsValid() )
		?? scene.FindAllWithTag( Halo2.SceneUpkeep.MapTag ).FirstOrDefault( g => g.IsValid() );

	static readonly SceneFeature Feature = SceneFeature.Of<HaloMotionBlurScene>(
		"halo motion blur",
		null,
		scene => !HasHalo3Map( scene ) && FindMarker( scene ) is not null,
		"Couldn't add Halo motion blur",
		prefabScenes: false );

	public static void Watch() => SceneWatcher.Watch( Feature );
}
