using Blam.Gen3;
using Blam.Gen3.Tags;
using HaloWeapons;
using Sandbox.Rendering;

namespace Sandbox.Mounting.Blam.Gen3;

// ODST VISR (vision mode) runtime: flashlight toggle with on/off ramps and toggle sounds, vmdx colour/ping parameters,
// near-field recon_flashlight_1p fill light, object classification mask (Item/Ally/Enemy/Objective/World), and the
// halo3_visr post-process command list (edge outlines + rmss noise).
sealed class Gen3Visr
{
	public const string ShaderPath = "shaders/halo3_visr.shader";
	public const string MaskShaderPath = "shaders/halo3_visr_mask.shader";
	public const string ObjectiveTag = "halo3_visr_objective";

	// Toggle override: -1 uses the flashlight input, 0 forces VISR off, 1 forces VISR on.
	[ConVar( "halo3_visr", Help = "ODST VISR mode: -1 uses the flashlight toggle (default), 0 forces off, 1 forces on." )]
	public static int Force { get; set; } = -1;

	static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Scene, Gen3Visr> Scenes = new();

	[ConCmd( "halo3_visr_toggle", Help = "Toggles ODST VISR mode in the active scene." )]
	public static void ToggleCommand()
	{
		if ( Game.ActiveScene is { } scene && Scenes.TryGetValue( scene, out var visr ) )
			visr.RequestToggle();
	}

	static Material _material;
	static Material[] _bucketMaterials;
	static bool _maskMaterialTried;

	// Stencil bucket encodings matching ODST's (int)(bucket * 0.25 * 255) -> 0, 63, 127, 191; world clear is 254/255.
	static readonly float[] BucketValues = [0f / 255f, 63f / 255f, 127f / 255f, 191f / 255f];
	const int MaxClassifiedRenderers = 256;

	sealed record ScreenShaderSlot( ScreenShaderTag Shader, ScreenEffect Effect, Texture Warp, Texture Detail, Texture DetailMask );

	readonly CacheFile _cache;
	readonly GameObject _marker;
	readonly VisionModeTag _vmdx;
	readonly ScreenEffectTag _screenEffect;
	readonly ScreenShaderSlot _preHudNoise;
	readonly List<ScreenShaderSlot> _postHudOverlays = new();
	readonly LightTag _flashlight;
	readonly TagEntry _soundOn;
	readonly TagEntry _soundOff;
	readonly HashSet<string> _scavengerHuntNames;

	readonly Texture _maskTexture;
	readonly Texture _flashlightCookie;

	VisionModeState _state;
	VisionDamageState _damage;
	VisionPingParams _ping;
	bool _userEnabled;
	bool _toggleRequested;
	bool _hadFlashlightAction;
	bool _checkedFlashlightAction;

	const int ParamTexels = 16;
	readonly float[] _paramData = new float[ParamTexels * 4];
	Texture _params;

	CommandList _commands;
	CommandList _postHudCommands;
	readonly CameraLists _lists = new();
	readonly List<(ModelRenderer Renderer, int Bucket, float DistSq)> _classified = new();

	SceneSpotLight _headLight;
	readonly HashSet<Component> _suppressedFlashlights = new();

	// Non-null while VISR is active on a map whose vmdx carries a cfxs override (L200, sc150).
	public TagEntry CameraFxOverride => _state.Intensity > 0f ? _vmdx.CameraFx : null;

	public float VisionWeight { get; private set; }

	Gen3Visr( CacheFile cache, GameObject marker, VisionModeTag vmdx )
	{
		_cache = cache;
		_marker = marker;
		_vmdx = vmdx;
		_ping = vmdx.OnFoot;
		_screenEffect = VisionModeTag.ScreenEffectForScenario( cache );
		_flashlight = VisionModeTag.FlashlightForScenario( cache );
		(_soundOn, _soundOff) = VisionModeTag.ToggleSounds( cache );
		_scavengerHuntNames = VisionModeTag.ScavengerHuntObjectNames( cache );

		if ( _screenEffect is not null )
		{
			foreach ( var e in _screenEffect.Effects )
			{
				if ( e.Disabled || e.GetScreenShader() is not { } st || !ScreenShaderTag.IsScreenShader( st ) )
					continue;
				var ss = new ScreenShaderTag( st );
				var warp = LoadTexture( ss.WarpMap?.Bitmap, ss.WarpMap?.BitmapIndex ?? 0 );
				var detail = LoadTexture( ss.DetailMapA?.Bitmap, ss.DetailMapA?.BitmapIndex ?? 0 );
				if ( warp is null || detail is null )
					continue;
				var mask = LoadTexture( ss.DetailMaskA?.Bitmap, ss.DetailMaskA?.BitmapIndex ?? 0 );
				var slot = new ScreenShaderSlot( ss, e, warp, detail, mask );
				if ( ss.Layer == 0 )
					_preHudNoise ??= slot;
				else
					_postHudOverlays.Add( slot );
			}
			_postHudOverlays.Sort( static ( a, b ) => a.Shader.SortOrder.CompareTo( b.Shader.SortOrder ) );
		}

		_maskTexture = LoadTexture( _vmdx.Mask );
		if ( _flashlight?.Gel is { Address: not 0 } gel && gel.Class == BitmapTag.Class )
			_flashlightCookie = LoadTexture( gel );
	}

	// Returns a VISR runtime only when the map's game data defines a vmdx; returns null on Halo 3.
	public static Gen3Visr For( CacheFile cache, Scene scene, GameObject marker )
	{
		if ( VisionModeTag.ForScenario( cache ) is not { } vmdx )
			return null;
		var visr = new Gen3Visr( cache, marker, vmdx );
		if ( scene is not null )
			Scenes.AddOrUpdate( scene, visr );
		return visr;
	}

	public void RequestToggle() => _toggleRequested = true;

	// Steps toggle input, intensity ramp, ping clock, screen-effect brightening, and head fill light.
	public void Step( Scene scene, CameraComponent camera, Gen3ScreenEffects screenEffects, float exposureStops, float dt )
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

		if ( !scene.IsEditor && SandboxPlayer.FindLocalPlayer() is { } localPlayer && localPlayer.IsValid() )
		{
			_damage.Step( dt,
				HaloPlayerVitals.GetHealth( localPlayer ), HaloPlayerVitals.GetMaxHealth( localPlayer ),
				HaloPlayerVitals.GetArmour( localPlayer ), HaloPlayerVitals.GetMaxArmour( localPlayer ) );
		}
		else
		{
			_damage.Reset();
		}

		screenEffects?.SetVisionEffect( _screenEffect, _state.Intensity, _damage.StaminaDamage, _damage.HealthDamage );
		VisionWeight = EvaluateVisionWeight();
		UpdateHeadLight( scene, camera, exposureStops );
	}

	// Uploads per-frame shader parameters, gathers visible classified objects, and records the VISR command list.
	public void KeepPass( Scene scene, CameraComponent camera, Gen3PostFx postFx, BloomSettings bloom )
	{
		if ( camera is null || VisionWeight <= 1e-4f )
		{
			RemovePass();
			return;
		}

		_material ??= Material.Create( "halo3/visr.vmat", ShaderPath );
		if ( _material is null )
			return;

		EnsureBucketMaterials();

		_maskTexture?.MarkUsed( 65535 );
		MarkSlotUsed( _preHudNoise );
		for ( var i = 0; i < _postHudOverlays.Count; i++ )
			MarkSlotUsed( _postHudOverlays[i] );

		_classified.Clear();
		if ( _bucketMaterials is not null && scene is not null )
			GatherClassified( scene, camera );

		var hasNoise = _preHudNoise is not null;
		var hasClassMask = _classified.Count > 0 && _bucketMaterials is not null;
		UpdateParams( postFx, bloom, hasNoise, hasClassMask );

		if ( camera != _lists.Camera || _commands is null )
		{
			RemovePass();
			_commands = new CommandList( "Halo 3: ODST VISR" ) { Flags = CommandList.Flag.PostProcess };
			_postHudCommands = new CommandList( "Halo 3: ODST VISR Damage" ) { Flags = CommandList.Flag.PostProcess };
			_lists.Attach( camera );
			// Runs right after Gen3PostFx (Stage.BeforePostProcess, order 0) and before HaloScreenEffect/HUD.
			_lists.Add( _commands, Stage.BeforePostProcess, 10 );
			// Post-HUD rmss damage overlays (vision_mode_damage, vision_mode_health) run after Halo HUD (order 10000).
			_lists.Add( _postHudCommands, Stage.AfterPostProcess, 20000 );
		}

		RecordCommands( postFx?.State, hasNoise, hasClassMask );
		RecordPostHudOverlays();
	}

	static void MarkSlotUsed( ScreenShaderSlot slot )
	{
		if ( slot is null ) return;
		slot.Warp?.MarkUsed( 65535 );
		slot.Detail?.MarkUsed( 65535 );
		slot.DetailMask?.MarkUsed( 65535 );
	}

	static void EnsureBucketMaterials()
	{
		if ( _bucketMaterials is not null || _maskMaterialTried )
			return;
		_maskMaterialTried = true;

		var mats = new Material[BucketValues.Length];
		for ( var i = 0; i < BucketValues.Length; i++ )
		{
			var mat = Material.Create( $"halo3/visr_mask_{i}.vmat", MaskShaderPath, anonymous: true );
			if ( mat is null )
				return;
			mat.Set( "g_flVisrBucket", BucketValues[i] );
			mats[i] = mat;
		}
		_bucketMaterials = mats;
	}

	void RecordCommands( Texture exposureState, bool hasNoise, bool hasClassMask )
	{
		_commands.Reset();
		var frame = _commands.Attributes.GrabFrameTexture( "Halo3VisrSource" );
		_commands.Attributes.GrabDepthTexture( "Halo3VisrDepth" );
		_commands.Attributes.Set( "Halo3VisrParams", _params );
		if ( _maskTexture is not null )
			_commands.Attributes.Set( "Halo3VisrMask", _maskTexture );
		if ( exposureState is not null )
			_commands.Attributes.Set( "Halo3VisrExposureState", exposureState );

		RenderTargetHandle classMask = default;
		if ( hasClassMask )
		{
			classMask = _commands.GetRenderTarget( "halo3_visr_mask", 1, ImageFormat.RGBA8888, ImageFormat.None );
			_commands.ResourceBarrierTransition( classMask, ResourceState.RenderTarget );
			_commands.SetRenderTarget( classMask );
			_commands.Clear( new Color( 254f / 255f, 0f, 0f, 1f ), true, false, false );
			for ( var i = 0; i < _classified.Count; i++ )
			{
				var (renderer, bucket, _) = _classified[i];
				_commands.DrawRenderer( renderer, new RendererSetup { Material = _bucketMaterials[bucket] } );
			}
			_commands.ResourceBarrierTransition( classMask, ResourceState.PixelShaderResource );
			_commands.Attributes.Set( "Halo3VisrClassMask", classMask.ColorTexture );
		}

		if ( hasNoise )
		{
			var outlined = _commands.GetRenderTarget( "halo3_visr_out", 1, ImageFormat.RGBA16161616F, ImageFormat.None );
			_commands.ResourceBarrierTransition( outlined, ResourceState.RenderTarget );
			_commands.SetRenderTarget( outlined );
			_commands.Attributes.Set( "Halo3VisrSource", frame.ColorTexture );
			_commands.Attributes.Set( "Halo3VisrPass", 0 );
			_commands.Blit( _material );
			_commands.ResourceBarrierTransition( outlined, ResourceState.PixelShaderResource );

			_commands.ClearRenderTarget();
			_commands.Attributes.Set( "Halo3VisrSource", outlined.ColorTexture );
			var inputs = new VisionShaderInputs( _state.Intensity, _damage.HealthFraction, _damage.StaminaDamage, _damage.HealthDamage, 1f );
			BindNoisePass( _commands, _preHudNoise, inputs );
			_commands.Blit( _material );
			_commands.ReleaseRenderTarget( outlined );
		}
		else
		{
			_commands.ClearRenderTarget();
			_commands.Attributes.Set( "Halo3VisrSource", frame.ColorTexture );
			_commands.Attributes.Set( "Halo3VisrPass", 0 );
			_commands.Blit( _material );
		}

		if ( hasClassMask )
			_commands.ReleaseRenderTarget( classMask );
	}

	void RecordPostHudOverlays()
	{
		if ( _postHudCommands is null )
			return;
		_postHudCommands.Reset();
		if ( _postHudOverlays.Count == 0 || (_damage.StaminaDamage <= 1e-4f && _damage.HealthDamage <= 1e-4f) )
			return;

		for ( var i = 0; i < _postHudOverlays.Count; i++ )
		{
			var slot = _postHudOverlays[i];
			var alpha = EvaluateEffectWeight( slot.Effect );
			if ( alpha <= 1e-4f )
				continue;

			var inputs = new VisionShaderInputs( _state.Intensity, _damage.HealthFraction, _damage.StaminaDamage, _damage.HealthDamage, alpha );
			var (warpXform, detailXform, warpAmount, detailFade) = slot.Shader.Evaluate( Time.Now, inputs );
			if ( MathF.Abs( warpAmount ) <= 1e-5f && detailFade <= 1e-4f )
				continue;

			var frame = _postHudCommands.Attributes.GrabFrameTexture( "Halo3VisrSource" );
			_postHudCommands.ClearRenderTarget();
			_postHudCommands.Attributes.Set( "Halo3VisrSource", frame.ColorTexture );
			BindNoisePass( _postHudCommands, slot, warpXform, detailXform, warpAmount, detailFade );
			_postHudCommands.Blit( _material );
		}
	}

	void BindNoisePass( CommandList commands, ScreenShaderSlot slot, in VisionShaderInputs inputs )
	{
		var (warpXform, detailXform, warpAmount, detailFade) = slot.Shader.Evaluate( Time.Now, inputs );
		BindNoisePass( commands, slot, warpXform, detailXform, warpAmount, detailFade );
	}

	static void BindNoisePass( CommandList commands, ScreenShaderSlot slot, System.Numerics.Vector4 warpXform, System.Numerics.Vector4 detailXform, float warpAmount, float detailFade )
	{
		commands.Attributes.Set( "Halo3VisrWarpMap", slot.Warp );
		commands.Attributes.Set( "Halo3VisrDetailMap", slot.Detail );
		if ( slot.DetailMask is not null )
			commands.Attributes.Set( "Halo3VisrDetailMask", slot.DetailMask );
		commands.Attributes.Set( "Halo3VisrNoiseConfig", new Vector4( slot.Shader.WarpIsSigned ? 1f : 0f, warpAmount, detailFade, slot.Shader.DetailMultiplierA ) );
		commands.Attributes.Set( "Halo3VisrNoiseFlags", new Vector4( slot.DetailMask is not null ? 1f : 0f, 0f, 0f, 0f ) );
		commands.Attributes.Set( "Halo3VisrNoiseWarpXform", new Vector4( warpXform.X, warpXform.Y, warpXform.Z, warpXform.W ) );
		commands.Attributes.Set( "Halo3VisrNoiseDetailXform", new Vector4( detailXform.X, detailXform.Y, detailXform.Z, detailXform.W ) );
		commands.Attributes.Set( "Halo3VisrPass", 1 );
	}

	float EvaluateEffectWeight( ScreenEffect effect )
	{
		var input = effect.GetInputVariable();
		var range = effect.GetRangeVariable();
		float x;
		if ( string.Equals( input, "odst_damage_stamina", StringComparison.OrdinalIgnoreCase ) )
			x = _damage.StaminaDamage;
		else if ( string.Equals( input, "odst_damage_health", StringComparison.OrdinalIgnoreCase ) )
			x = _damage.HealthDamage;
		else if ( string.Equals( input, "flashlight_intensity", StringComparison.OrdinalIgnoreCase ) )
			x = _state.Intensity;
		else
			return 0f;

		if ( x <= 0f )
			return 0f;

		var y = string.Equals( range, "flashlight_intensity", StringComparison.OrdinalIgnoreCase ) ? _state.Intensity : 0f;
		var falloff = effect.GetObjectFalloff();
		return falloff.IsEmpty ? x : Math.Clamp( falloff.Evaluate( x, y ), 0f, 1f );
	}

	void GatherClassified( Scene scene, CameraComponent camera )
	{
		var eye = camera.WorldPosition;
		var maxDistSbox = MathF.Max( _ping.MaxDistance, 5f ) * Halo3Mount.WorldScale;
		var frustum = camera.GetFrustum();
		var exclude = camera.RenderExcludeTags;
		var localPlayer = scene.IsEditor ? null : SandboxPlayer.FindLocalPlayer();

		foreach ( var renderer in scene.GetAllComponents<ModelRenderer>() )
		{
			if ( !renderer.IsValid() || !renderer.Active || renderer.Model is not { IsError: false } )
				continue;
			if ( renderer.RenderOptions.Overlay || renderer.RenderType == ModelRenderer.ShadowRenderType.ShadowsOnly )
				continue;
			var go = renderer.GameObject;
			if ( exclude is not null && exclude.HasAny( go.Tags ) )
				continue;
			if ( go.Tags.Has( "viewmodel" ) || go.Tags.Has( "firstperson" ) || go.Tags.Has( "sky" ) || go.Tags.Has( ScenarioObjectsBuilder.SkyObjectTag ) )
				continue;

			var bounds = renderer.Bounds;
			var radius = bounds.Size.Length * 0.5f;
			var distSq = Vector3.DistanceBetweenSquared( bounds.Center, eye );
			var limit = maxDistSbox + radius;
			if ( distSq > limit * limit || !frustum.IsInside( bounds, true ) )
				continue;

			var bucket = ClassifyRenderer( renderer, localPlayer );
			if ( bucket >= 0 && bucket < BucketValues.Length )
				_classified.Add( (renderer, bucket, distSq) );
		}

		if ( _classified.Count > MaxClassifiedRenderers )
		{
			_classified.Sort( static ( a, b ) => a.DistSq.CompareTo( b.DistSq ) );
			_classified.RemoveRange( MaxClassifiedRenderers, _classified.Count - MaxClassifiedRenderers );
		}
		if ( _classified.Count > 1 )
			_classified.Sort( static ( a, b ) => a.Bucket.CompareTo( b.Bucket ) );
	}

	int ClassifyRenderer( ModelRenderer renderer, PlayerController localPlayer )
	{
		var go = renderer.GameObject;

		// Check explicit VISR override tags first on the renderer or any ancestor.
		for ( var cur = go; cur.IsValid(); cur = cur.Parent )
		{
			if ( cur.Tags.Has( "visr_world" ) )
				return -1;
			if ( cur.Tags.Has( "visr_objective" ) || cur.Tags.Has( ObjectiveTag ) || cur.Tags.Has( "halo3_terminal" ) )
				return VisionModeTag.CategoryObjective;
			if ( cur.Tags.Has( "visr_enemy" ) )
				return VisionModeTag.CategoryEnemy;
			if ( cur.Tags.Has( "visr_ally" ) )
				return VisionModeTag.CategoryAlly;
			if ( cur.Tags.Has( "visr_item" ) )
				return VisionModeTag.CategoryItem;
		}

		// Runtime gameplay components: weapons (held -> holder team, dropped -> item if ammo remains), vehicles (occupant team or item), equipment, players.
		if ( go.GetComponentInParent<Gen3Weapon>() is { } h3Weapon )
		{
			if ( h3Weapon.Owner.IsValid() )
				return ClassifyPlayer( h3Weapon.Owner, localPlayer );
			var magMax = h3Weapon.Tag?.Magazine( 0 )?.RoundsLoadedMaximum ?? 0;
			if ( magMax > 0 && h3Weapon.Loaded == 0 && h3Weapon.Reserve == 0 )
				return -1;
			if ( magMax <= 0 && h3Weapon.Age >= 1f )
				return -1;
			return VisionModeTag.CategoryItem;
		}
		if ( go.GetComponentInParent<Halo2Weapon>() is { } h2Weapon )
			return h2Weapon.Owner.IsValid() ? ClassifyPlayer( h2Weapon.Owner, localPlayer ) : VisionModeTag.CategoryItem;
		if ( go.GetComponentInParent<HaloWeapon>() is { } h1Weapon )
			return h1Weapon.Owner.IsValid() ? ClassifyPlayer( h1Weapon.Owner, localPlayer ) : VisionModeTag.CategoryItem;

		if ( go.GetComponentInParent<HavokVehicle>() is { } havok )
		{
			var occupant = VehicleOccupant( havok );
			return occupant.IsValid() ? ClassifyPlayer( occupant, localPlayer ) : VisionModeTag.CategoryItem;
		}
		if ( go.GetComponentInParent<HaloVehicle>() is { } ceVehicle )
			return ceVehicle.Driver.IsValid() ? ClassifyPlayer( ceVehicle.Driver, localPlayer ) : VisionModeTag.CategoryItem;

		if ( go.GetComponentInParent<Halo3EquipmentItem>() is not null
			|| go.GetComponentInParent<Halo3EquipmentPod>() is not null
			|| go.GetComponentInParent<HaloPowerupPickup>() is not null )
			return VisionModeTag.CategoryItem;

		if ( go.GetComponentInParent<PlayerController>() is { } player )
			return ClassifyPlayer( player, localPlayer );

		if ( go.GetComponentInParent<Sandbox.Npcs.BaseNpc>() is { } npc )
			return ClassifyNpc( npc, localPlayer );

		// Scenario-placed objects: scavenger hunt objectives, items/devices, and placed bipeds/giants.
		for ( var cur = go; cur.IsValid(); cur = cur.Parent )
		{
			if ( _scavengerHuntNames.Count > 0 && _scavengerHuntNames.Contains( VisionModeTag.ExtractPlacementName( cur.Name ) ) )
				return VisionModeTag.CategoryObjective;

			if ( cur.Tags.Has( "halo3_weapon" ) || cur.Tags.Has( "halo3_equipment" ) || cur.Tags.Has( "halo3_vehicle" )
				|| cur.Tags.Has( "halo3_machine" ) || cur.Tags.Has( "halo3_control" ) )
				return VisionModeTag.CategoryItem;

			if ( cur.Tags.Has( "halo3_biped" ) || cur.Tags.Has( "halo3_giant" ) )
			{
				if ( cur.Tags.Has( "enemy" ) )
					return VisionModeTag.CategoryEnemy;
				if ( cur.Tags.Has( "ally" ) || cur.Tags.Has( "friendly" ) )
					return VisionModeTag.CategoryAlly;
				return VisionModeTag.ClassifyBipedName( cur.Name );
			}

			if ( cur.Tags.Has( "enemy" ) )
				return VisionModeTag.CategoryEnemy;
			if ( cur.Tags.Has( "ally" ) || cur.Tags.Has( "friendly" ) )
				return VisionModeTag.CategoryAlly;
		}

		return -1;
	}

	static PlayerController VehicleOccupant( HavokVehicle vehicle )
	{
		if ( vehicle.Driver.IsValid() )
			return vehicle.Driver;
		foreach ( var seat in vehicle.Seats )
		{
			if ( seat.IsValid() && seat.GetOccupant() is { } occ && occ.IsValid() )
				return occ;
		}
		return vehicle.ParentVehicle.IsValid() ? VehicleOccupant( vehicle.ParentVehicle ) : null;
	}

	static int ClassifyPlayer( PlayerController player, PlayerController localPlayer )
	{
		if ( !player.IsValid() )
			return VisionModeTag.CategoryItem;
		if ( player == localPlayer )
			return VisionModeTag.CategoryAlly;
		return player.GameObject.Tags.Has( "enemy" ) ? VisionModeTag.CategoryEnemy : VisionModeTag.CategoryAlly;
	}

	// Classifies a Sandbox BaseNpc by its live disposition toward the local player, then by its faction and tags.
	static int ClassifyNpc( Sandbox.Npcs.BaseNpc npc, PlayerController localPlayer )
	{
		if ( !npc.IsValid() || npc.Health <= 0f )
			return -1;
		if ( localPlayer.IsValid() )
		{
			var disposition = npc.GetDisposition( localPlayer.GameObject );
			if ( disposition == Sandbox.Npcs.Disposition.Hostile )
				return VisionModeTag.CategoryEnemy;
			if ( disposition == Sandbox.Npcs.Disposition.Friendly )
				return VisionModeTag.CategoryAlly;
		}

		var faction = npc.Faction;
		if ( !string.IsNullOrEmpty( faction ) )
		{
			if ( string.Equals( faction, "enemy", StringComparison.OrdinalIgnoreCase )
				|| string.Equals( faction, "monster", StringComparison.OrdinalIgnoreCase ) )
				return VisionModeTag.CategoryEnemy;
			if ( string.Equals( faction, "ally", StringComparison.OrdinalIgnoreCase )
				|| string.Equals( faction, "player", StringComparison.OrdinalIgnoreCase )
				|| string.Equals( faction, "citizen", StringComparison.OrdinalIgnoreCase ) )
				return VisionModeTag.CategoryAlly;
		}

		if ( npc.GameObject.Tags.Has( "enemy" ) )
			return VisionModeTag.CategoryEnemy;
		if ( npc.GameObject.Tags.Has( "ally" ) || npc.GameObject.Tags.Has( "friendly" ) )
			return VisionModeTag.CategoryAlly;
		return VisionModeTag.CategoryItem;
	}

	void UpdateParams( Gen3PostFx postFx, BloomSettings bloom, bool hasNoise, bool hasClassMask )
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
		Row( 11, new Vector4( 1f / Halo3Mount.WorldScale, bloom.Exposure.Min, postFx?.State is not null ? 1f : 0f, hasClassMask ? 1f : 0f ) );

		Row( 12, new Vector4( _maskTexture is not null ? 1f : 0f, hasNoise ? 1f : 0f, 0f, 0f ) );
		Row( 13, Vector4.Zero );
		Row( 14, Vector4.Zero );
		Row( 15, new Vector4( 0f, 1f, 0f, w ) );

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
		if ( scene.IsEditor && _marker.IsValid() && _marker.Tags.Has( "visr" ) )
			return true;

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
		Gen3SoundPlayer.Play( _cache.Game.Ident, tag.Path, position, firstPerson: true );
	}

	static Texture LoadTexture( TagEntry bitmap, int index = 0 )
	{
		if ( bitmap is null || bitmap.Address == 0 || bitmap.Class != BitmapTag.Class )
			return null;
		var tex = Gen3Textures.Load( bitmap, Math.Max( 0, index ) );
		return tex is null || tex.IsError ? null : tex;
	}

	static float Lerp( float a, float b, float t ) => a + (b - a) * t;

	void RemovePass()
	{
		_lists.Detach();
		_commands = null;
		_postHudCommands = null;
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
