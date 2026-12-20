using Blam.Halo3;
using Blam.Halo3.Tags;
using HaloWeapons;
using Sandbox.Rendering;

namespace Sandbox.Mounting.Blam.Halo3;

// ODST VISR (vision mode) runtime: flashlight toggle with on/off ramps and toggle sounds, vmdx colour/ping parameters,
// near-field recon_flashlight_1p fill light, and the halo3_visr post-process command list (edge outlines + rmss noise).
sealed class Halo3Visr
{
	public const string ShaderPath = "shaders/halo3_visr.shader";

	// Toggle override: -1 uses the flashlight input, 0 forces VISR off, 1 forces VISR on.
	[ConVar( "halo3_visr", Help = "ODST VISR mode: -1 uses the flashlight toggle (default), 0 forces off, 1 forces on." )]
	public static int Force { get; set; } = -1;

	static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Scene, Halo3Visr> Scenes = new();

	[ConCmd( "halo3_visr_toggle", Help = "Toggles ODST VISR mode in the active scene." )]
	public static void ToggleCommand()
	{
		if ( Game.ActiveScene is { } scene && Scenes.TryGetValue( scene, out var visr ) )
			visr.RequestToggle();
	}

	static Material _material;

	readonly CacheFile _cache;
	readonly VisionModeTag _vmdx;
	readonly ScreenEffectTag _screenEffect;
	readonly ScreenShaderTag _noiseShader;
	readonly LightTag _flashlight;
	readonly TagEntry _soundOn;
	readonly TagEntry _soundOff;

	readonly Texture _maskTexture;
	readonly Texture _warpTexture;
	readonly Texture _detailTexture;
	readonly Texture _detailMaskTexture;
	readonly Texture _flashlightCookie;

	VisionModeState _state;
	VisionPingParams _ping;
	bool _userEnabled;
	bool _toggleRequested;
	bool _hadFlashlightAction;
	bool _checkedFlashlightAction;

	const int ParamTexels = 16;
	readonly float[] _paramData = new float[ParamTexels * 4];
	Texture _params;

	CommandList _commands;
	readonly CameraLists _lists = new();
	(Texture ExposureState, bool HasNoise)? _builtFor;

	SceneSpotLight _headLight;
	readonly HashSet<Component> _suppressedFlashlights = new();

	// Non-null while VISR is active on a map whose vmdx carries a cfxs override (L200, sc150).
	public TagEntry CameraFxOverride => _state.Intensity > 0f ? _vmdx.CameraFx : null;

	public float VisionWeight { get; private set; }

	Halo3Visr( CacheFile cache, VisionModeTag vmdx )
	{
		_cache = cache;
		_vmdx = vmdx;
		_ping = vmdx.OnFoot;
		_screenEffect = VisionModeTag.ScreenEffectForScenario( cache );
		_flashlight = VisionModeTag.FlashlightForScenario( cache );
		(_soundOn, _soundOff) = VisionModeTag.ToggleSounds( cache );

		if ( _screenEffect is not null )
		{
			foreach ( var e in _screenEffect.Effects )
			{
				if ( e.GetScreenShader() is { } st && ScreenShaderTag.IsScreenShader( st ) )
				{
					var ss = new ScreenShaderTag( st );
					if ( ss.Layer == 0 )
					{
						_noiseShader = ss;
						break;
					}
				}
			}
		}

		_maskTexture = LoadTexture( _vmdx.Mask );
		if ( _noiseShader is not null )
		{
			_warpTexture = LoadTexture( _noiseShader.WarpMap?.Bitmap, _noiseShader.WarpMap?.BitmapIndex ?? 0 );
			_detailTexture = LoadTexture( _noiseShader.DetailMapA?.Bitmap, _noiseShader.DetailMapA?.BitmapIndex ?? 0 );
			_detailMaskTexture = LoadTexture( _noiseShader.DetailMaskA?.Bitmap, _noiseShader.DetailMaskA?.BitmapIndex ?? 0 );
		}
		if ( _flashlight?.Gel is { Address: not 0 } gel && gel.Class == BitmapTag.Class )
			_flashlightCookie = LoadTexture( gel );
	}

	// Returns a VISR runtime only when the map's game data defines a vmdx; returns null on Halo 3.
	public static Halo3Visr For( CacheFile cache, Scene scene )
	{
		if ( VisionModeTag.ForScenario( cache ) is not { } vmdx )
			return null;
		var visr = new Halo3Visr( cache, vmdx );
		if ( scene is not null )
			Scenes.AddOrUpdate( scene, visr );
		return visr;
	}

	public void RequestToggle() => _toggleRequested = true;

	// Steps toggle input, intensity ramp, ping clock, screen-effect brightening, and head fill light.
	public void Step( Scene scene, CameraComponent camera, Halo3ScreenEffects screenEffects, float exposureStops, float dt )
	{
		SuppressSandboxFlashlight( scene );

		var desired = ResolveEnabled( scene );
		if ( desired != _state.Enabled )
		{
			_state.Enabled = desired;
			PlaySound( desired ? _soundOn : _soundOff, camera?.WorldPosition ?? Vector3.Zero );
		}

		var targetPing = SelectPingParams( scene );
		var blend = Math.Clamp( dt, 0f, 1f );
		_ping = new VisionPingParams(
			Lerp( _ping.MaxDistance, targetPing.MaxDistance, blend ),
			Lerp( _ping.PingSpeed, targetPing.PingSpeed, blend ),
			Lerp( _ping.PingWidth, targetPing.PingWidth, blend ),
			targetPing.UnusedW,
			Lerp( _ping.PingDelay, targetPing.PingDelay, blend ) );

		if ( _state.Step( dt, _ping ) && _vmdx.PingSound is { } pingSound )
			PlaySound( pingSound, camera?.WorldPosition ?? Vector3.Zero );

		screenEffects?.SetVisionEffect( _screenEffect, _state.Intensity );
		VisionWeight = EvaluateVisionWeight();
		UpdateHeadLight( scene, camera, exposureStops );
	}

	// Uploads per-frame shader parameters and keeps the post-process command list attached while VISR is visible.
	public void KeepPass( CameraComponent camera, Halo3PostFx postFx, BloomSettings bloom )
	{
		if ( camera is null || VisionWeight <= 1e-4f )
		{
			RemovePass();
			return;
		}

		_material ??= Material.Create( "halo3/visr.vmat", ShaderPath );
		if ( _material is null )
			return;

		_maskTexture?.MarkUsed( 65535 );
		_warpTexture?.MarkUsed( 65535 );
		_detailTexture?.MarkUsed( 65535 );
		_detailMaskTexture?.MarkUsed( 65535 );

		var hasNoise = _noiseShader is not null && _warpTexture is not null && _detailTexture is not null;
		UpdateParams( postFx, bloom, hasNoise );

		var key = (postFx?.State, hasNoise);
		if ( camera != _lists.Camera || _builtFor != key )
		{
			RemovePass();
			_commands = BuildCommands( postFx?.State, hasNoise );
			_builtFor = key;
			_lists.Attach( camera );
			// Runs right after Halo3PostFx (Stage.BeforePostProcess, order 0) and before HaloScreenEffect/HUD.
			_lists.Add( _commands, Stage.BeforePostProcess, 10 );
		}
	}

	CommandList BuildCommands( Texture exposureState, bool hasNoise )
	{
		var commands = new CommandList( "Halo 3: ODST VISR" ) { Flags = CommandList.Flag.PostProcess };
		var frame = commands.Attributes.GrabFrameTexture( "Halo3VisrSource" );
		commands.Attributes.GrabDepthTexture( "Halo3VisrDepth" );
		commands.Attributes.Set( "Halo3VisrParams", _params );
		if ( _maskTexture is not null )
			commands.Attributes.Set( "Halo3VisrMask", _maskTexture );
		if ( exposureState is not null )
			commands.Attributes.Set( "Halo3VisrExposureState", exposureState );

		if ( hasNoise )
		{
			var outlined = commands.GetRenderTarget( "halo3_visr_out", 1, ImageFormat.RGBA16161616F, ImageFormat.None );
			commands.ResourceBarrierTransition( outlined, ResourceState.RenderTarget );
			commands.SetRenderTarget( outlined );
			commands.Attributes.Set( "Halo3VisrSource", frame.ColorTexture );
			commands.Attributes.Set( "Halo3VisrPass", 0 );
			commands.Blit( _material );
			commands.ResourceBarrierTransition( outlined, ResourceState.PixelShaderResource );

			commands.ClearRenderTarget();
			commands.Attributes.Set( "Halo3VisrSource", outlined.ColorTexture );
			commands.Attributes.Set( "Halo3VisrWarpMap", _warpTexture );
			commands.Attributes.Set( "Halo3VisrDetailMap", _detailTexture );
			if ( _detailMaskTexture is not null )
				commands.Attributes.Set( "Halo3VisrDetailMask", _detailMaskTexture );
			commands.Attributes.Set( "Halo3VisrPass", 1 );
			commands.Blit( _material );
			commands.ReleaseRenderTarget( outlined );
		}
		else
		{
			commands.ClearRenderTarget();
			commands.Attributes.Set( "Halo3VisrSource", frame.ColorTexture );
			commands.Attributes.Set( "Halo3VisrPass", 0 );
			commands.Blit( _material );
		}

		return commands;
	}

	void UpdateParams( Halo3PostFx postFx, BloomSettings bloom, bool hasNoise )
	{
		void Row( int texel, Vector4 v )
		{
			_paramData[texel * 4] = v.x;
			_paramData[texel * 4 + 1] = v.y;
			_paramData[texel * 4 + 2] = v.z;
			_paramData[texel * 4 + 3] = v.w;
		}

		var w = VisionWeight;
		var pingFrac = _state.PingTime - MathF.Floor( _state.PingTime );
		for ( var i = 0; i < VisionModeTag.CategoryCount; i++ )
		{
			var cat = _vmdx.Categories[i];
			var baseCol = cat.EvaluateBaseColor( pingFrac ) * (cat.BaseIntensity * w);
			var pingCol = cat.EvaluatePingColor( pingFrac ) * (cat.PingIntensity * w);
			Row( i * 2, new Vector4( baseCol.X, baseCol.Y, baseCol.Z, cat.Alpha * w ) );
			Row( i * 2 + 1, new Vector4( pingCol.X, pingCol.Y, pingCol.Z, cat.InnerEdgeScale ) );
		}

		Row( 10, new Vector4( _ping.MaxDistance, _state.PingTime, _ping.PingWidth, _ping.PingSpeed * _ping.PingDelay ) );
		Row( 11, new Vector4( 1f / Halo3Mount.WorldScale, bloom.Exposure.Min, postFx?.State is not null ? 1f : 0f, 0f ) );

		var warpXform = new System.Numerics.Vector4( 1, 1, 0, 0 );
		var detailXform = new System.Numerics.Vector4( 1, 1, 0, 0 );
		float warpAmount = 0f, detailFade = 0f, detailMult = 1f;
		if ( hasNoise )
		{
			(warpXform, detailXform, warpAmount, detailFade) = _noiseShader.Evaluate( Time.Now, _state.Intensity );
			detailMult = _noiseShader.DetailMultiplierA;
		}

		Row( 12, new Vector4( _maskTexture is not null ? 1f : 0f, hasNoise ? 1f : 0f, _noiseShader?.WarpIsSigned == true ? 1f : 0f, warpAmount ) );
		Row( 13, new Vector4( warpXform.X, warpXform.Y, warpXform.Z, warpXform.W ) );
		Row( 14, new Vector4( detailXform.X, detailXform.Y, detailXform.Z, detailXform.W ) );
		Row( 15, new Vector4( detailFade, detailMult, _detailMaskTexture is not null ? 1f : 0f, w ) );

		if ( _params is null )
			_params = Texture.Create( ParamTexels, 1, ImageFormat.RGBA32323232F ).WithData( new ReadOnlySpan<float>( _paramData ) ).WithDynamicUsage().Finish();
		else
			_params.Update( new ReadOnlySpan<float>( _paramData ), 0, 0, ParamTexels, 1 );
	}

	bool ResolveEnabled( Scene scene )
	{
		if ( _toggleRequested )
		{
			_toggleRequested = false;
			_userEnabled = !_userEnabled;
		}

		var attr = scene.RenderAttributes.GetFloat( "Halo3VisrForce", -1f );
		if ( attr >= 0f )
			return attr > 0.5f;
		if ( Force >= 0 )
			return Force > 0;

		if ( !scene.IsEditor && FlashlightPressed() )
			_userEnabled = !_userEnabled;

		return _userEnabled;
	}

	bool FlashlightPressed()
	{
		if ( !_checkedFlashlightAction )
		{
			_checkedFlashlightAction = true;
			_hadFlashlightAction = Input.GetActions().Any( a => string.Equals( a.Name, "Flashlight", StringComparison.OrdinalIgnoreCase ) );
		}
		return _hadFlashlightAction ? Input.Pressed( "Flashlight" ) : Input.Keyboard.Pressed( "f" );
	}

	// Disables Sandbox's default white flashlight on the local player while on an ODST VISR map so F toggles VISR alone.
	void SuppressSandboxFlashlight( Scene scene )
	{
		if ( scene.IsEditor )
			return;
		var player = SandboxPlayer.FindLocalPlayer();
		if ( !player.IsValid() )
			return;
		foreach ( var component in player.GameObject.GetComponentsInChildren<Component>( true ) )
		{
			if ( component.GetType().Name != "PlayerFlashlight" || !component.Enabled )
				continue;
			component.Enabled = false;
			_suppressedFlashlights.Add( component );
		}
	}

	VisionPingParams SelectPingParams( Scene scene )
	{
		if ( scene.IsEditor )
			return _vmdx.Flying;
		return SandboxPlayer.FindLocalPlayer()?.IsSeated == true ? _vmdx.InVehicle : _vmdx.OnFoot;
	}

	float EvaluateVisionWeight()
	{
		if ( _state.Intensity <= 0f )
			return 0f;
		if ( _screenEffect is null )
			return _state.Intensity;

		var maxWeight = 0f;
		foreach ( var e in _screenEffect.Effects )
		{
			var vm = e.GetVisionMode();
			if ( vm <= 0f )
				continue;
			var falloff = e.GetObjectFalloff();
			var w = falloff.IsEmpty ? _state.Intensity : Math.Clamp( falloff.Evaluate( _state.Intensity, 0f ), 0f, 1f );
			maxWeight = MathF.Max( maxWeight, w * vm );
		}
		return maxWeight > 0f ? Math.Clamp( maxWeight, 0f, 1f ) : _state.Intensity;
	}

	void UpdateHeadLight( Scene scene, CameraComponent camera, float exposureStops )
	{
		if ( _flashlight is null || camera is null || _state.Intensity <= 1e-3f )
		{
			if ( _headLight.IsValid() )
			{
				_headLight.Delete();
				_headLight = null;
			}
			return;
		}

		if ( !_headLight.IsValid() )
		{
			var units = Halo3Mount.WorldScale;
			var reach = (_flashlight.MaxDistance > 0f ? _flashlight.MaxDistance : 7f) * units;
			var fov = _flashlight.FieldOfView > 0f ? _flashlight.FieldOfView : 1.745329f;
			var smoothness = _flashlight.AngularSmoothness > 0f ? _flashlight.AngularSmoothness : 1f;
			var diffusion = MathF.Max( _flashlight.DistanceDiffusion, 1e-6f );
			var outer = Math.Clamp( fov * 0.5f, 0.01f, 1.5f ).RadianToDegree();

			var spot = new SceneSpotLight( scene.SceneWorld, camera.WorldPosition, Color.Black )
			{
				Radius = reach,
				ConeOuter = outer,
				ConeInner = outer * (1f - Math.Clamp( smoothness, 0f, 1f )),
				LinearAttenuation = HaloLightCode( smoothness, _flashlight.PercentSpherical ),
				QuadraticAttenuation = 10000f / (diffusion * units * units),
				ShadowsEnabled = false,
				FogLighting = SceneLight.FogLightingMode.None,
			};
			if ( _flashlightCookie is not null )
				spot.LightCookie = _flashlightCookie;
			_headLight = spot;
		}

		_headLight.Position = camera.WorldPosition;
		_headLight.Rotation = camera.WorldRotation;
		_flashlightCookie?.MarkUsed( 65535 );

		var (color, intensity) = _flashlight.At( _state.Intensity );
		var scale = intensity * MathF.Pow( 2f, exposureStops ) / 1.4938016f / MathF.Max( _flashlight.DistanceDiffusion, 1e-6f );
		_headLight.LightColor = new Color( color.X * scale, color.Y * scale, color.Z * scale );
	}

	static float HaloLightCode( float smoothness, float spherical )
	{
		var s = Math.Clamp( (int)MathF.Round( smoothness * 16f ), 1, 1024 );
		var p = Math.Clamp( (int)MathF.Round( spherical * 100f ), 0, 100 );
		return -(1 + p + 101 * s) * 1e-13f;
	}

	void PlaySound( TagEntry tag, Vector3 position )
	{
		if ( tag is null || string.IsNullOrEmpty( tag.Path ) )
			return;
		Halo3SoundPlayer.Play( _cache.Game.Ident, tag.Path, position, firstPerson: true );
	}

	static Texture LoadTexture( TagEntry bitmap, int index = 0 )
	{
		if ( bitmap is null || bitmap.Address == 0 || bitmap.Class != BitmapTag.Class )
			return null;
		var tex = Halo3Textures.Load( bitmap, Math.Max( 0, index ) );
		return tex is null || tex.IsError ? null : tex;
	}

	static float Lerp( float a, float b, float t ) => a + (b - a) * t;

	void RemovePass()
	{
		_lists.Detach();
		_commands = null;
		_builtFor = null;
	}

	public void Delete()
	{
		RemovePass();
		_params?.Dispose();
		_params = null;
		if ( _headLight.IsValid() )
			_headLight.Delete();
		_headLight = null;
		foreach ( var component in _suppressedFlashlights )
		{
			if ( component.IsValid() )
				component.Enabled = true;
		}
		_suppressedFlashlights.Clear();
	}
}
