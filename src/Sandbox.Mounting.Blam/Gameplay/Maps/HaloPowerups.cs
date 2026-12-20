using System;
using System.Collections.Concurrent;
using System.Reflection;
using HaloShared;
using Sandbox.Mounting.Blam;

namespace HaloWeapons;

// Which Halo powerup a pickup grants.
public enum HaloPowerupKind {
	HealthPack = 0,
	Overshield = 1,
	ActiveCamo = 2,
	FragGrenade = 3,
	PlasmaGrenade = 4,
	SpikeGrenade = 5,
	FirebombGrenade = 6,
}

// Reads and writes Sandbox's Player vitals (Health, MaxHealth, Armour, MaxArmour) through reflection,
// matching SandboxPlayer.cs so the mount stays decoupled from Sandbox's game assembly.
internal static class HaloPlayerVitals {
	sealed record Properties( PropertyInfo Health, PropertyInfo MaxHealth, PropertyInfo Armour, PropertyInfo MaxArmour );

	static readonly ConcurrentDictionary<Type, Properties> Cache = new();

	static bool Find( PlayerController player, out Component target, out Properties props ) {
		target = null;
		props = null;
		if ( !player.IsValid() ) return false;

		foreach ( var component in player.GameObject.Components.GetAll<Component.IDamageable>() ) {
			var p = Cache.GetOrAdd( component.GetType(), static type => new Properties(
				FindFloat( type, "Health" ),
				FindFloat( type, "MaxHealth" ),
				FindFloat( type, "Armour" ),
				FindFloat( type, "MaxArmour" ) ) );
			if ( p.Health is null ) continue;
			target = component as Component;
			props = p;
			return target.IsValid();
		}
		return false;
	}

	static PropertyInfo FindFloat( Type type, string name ) =>
		type.GetProperty( name, BindingFlags.Instance | BindingFlags.Public ) is { PropertyType: var t } p && t == typeof( float ) ? p : null;

	public static float GetHealth( PlayerController player ) =>
		Find( player, out var target, out var props ) && props.Health.GetValue( target ) is float f ? f : 100f;

	public static float GetMaxHealth( PlayerController player ) =>
		Find( player, out var target, out var props ) && props.MaxHealth?.GetValue( target ) is float f && f > 0 ? f : 100f;

	public static float GetArmour( PlayerController player ) =>
		Find( player, out var target, out var props ) && props.Armour?.GetValue( target ) is float f ? f : 0f;

	public static float GetMaxArmour( PlayerController player ) =>
		Find( player, out var target, out var props ) && props.MaxArmour?.GetValue( target ) is float f && f > 0 ? f : 100f;

	public static bool TryHeal( PlayerController player, float amount ) {
		if ( !Networking.IsHost || !(amount > 0) || !Find( player, out var target, out var props ) || !props.Health.CanWrite )
			return false;

		var health = props.Health.GetValue( target ) is float h ? h : 100f;
		var max = props.MaxHealth?.GetValue( target ) is float m && m > 0 ? m : 100f;
		if ( health <= 0f || health >= max - 0.01f ) return false;

		props.Health.SetValue( target, MathF.Min( max, health + amount ) );
		return true;
	}

	public static bool TrySetArmour( PlayerController player, float value ) {
		if ( !Networking.IsHost || !Find( player, out var target, out var props ) || props.Armour is not { CanWrite: true } )
			return false;

		props.Armour.SetValue( target, MathF.Max( 0f, value ) );
		return true;
	}
}

// Host-authoritative sound/resource helpers shared by Halo powerups, equipment and terminals.
internal static class HaloMountAssets {
	public static bool MountHas( string fullPath ) {
		if ( string.IsNullOrEmpty( fullPath ) || !fullPath.StartsWith( "mount://", StringComparison.OrdinalIgnoreCase ) )
			return false;
		var slash = fullPath.IndexOf( '/', 8 );
		if ( slash <= 8 ) return false;
		var ident = fullPath[8..slash];
		try {
			return Sandbox.Mounting.Directory.Get( ident )?.GetByPath( fullPath ) is not null;
		}
		catch {
			return false;
		}
	}

	public static Model LoadModel( params string[] paths ) {
		foreach ( var path in paths ) {
			if ( string.IsNullOrEmpty( path ) || !MountHas( path ) ) continue;
			var model = Model.Load( path );
			if ( model is not null && !model.IsError ) return model;
		}
		return null;
	}

	public static Material LoadMaterial( params string[] paths ) {
		foreach ( var path in paths ) {
			if ( string.IsNullOrEmpty( path ) || !MountHas( path ) ) continue;
			var mat = Material.Load( path );
			if ( mat is not null && mat.IsValid && !mat.IsError ) return mat;
		}
		return null;
	}

	public static SoundHandle PlaySound( Vector3 position, bool localOnly, params string[] soundPaths ) {
		if ( Application.IsHeadless ) return null;
		foreach ( var path in soundPaths ) {
			if ( string.IsNullOrEmpty( path ) || !MountHas( path ) ) continue;
			if ( GameResource.Load<SoundEvent>( path ) is not { } ev ) continue;
			var handle = Sandbox.Sound.Play( ev, position );
			if ( handle is null ) continue;
			if ( localOnly ) {
				handle.ListenLocal = true;
				handle.SpacialBlend = 0f;
				handle.DistanceAttenuation = false;
				handle.AirAbsorption = false;
				handle.OcclusionEnabled = false;
				handle.ReverbEnabled = false;
			}
			return handle;
		}
		return null;
	}

	public static void FlashLight( Scene scene, Vector3 position, Color color, float radius = 140f, float duration = 0.25f ) {
		if ( scene is null || Application.IsHeadless ) return;
		var go = scene.CreateLocalObject( "halo_pickup_flash" );
		go.WorldPosition = position;
		var light = go.AddComponent<PointLight>();
		light.Radius = radius;
		light.LightColor = color * 3.5f;
		light.Shadows = false;
		var temp = go.AddComponent<TemporaryEffect>();
		temp.DestroyAfterSeconds = duration;
		temp.WaitForChildEffects = false;
	}
}

// Active Halo powerup state on a player: Overshield (ramping + decaying over-health shield absorption with visual shimmer)
// and Active Camouflage (refractive camo material / alpha fade for ~30s that momentarily flickers on firing or damage).
[Title( "Halo Powerup Effects" ), Icon( "shield" )]
public sealed class HaloPowerupEffects : Component {
	// Overshield ramps up over 2.0s to 150 extra shield points (matching Halo's 2x overshield bars), then decays slowly over ~45s.
	public const float OvershieldChargeMax = 150f;
	const float OvershieldRampDuration = 2.0f;
	const float OvershieldDecayPerSecond = 3.2f;

	// Active camo lasts 30 seconds by default, fading in over 1.2s and fading out over the last 2.5s.
	public const float DefaultCamoDuration = 30f;
	const float CamoFadeInSeconds = 1.2f;
	const float CamoFadeOutSeconds = 2.5f;
	const float CamoFlickerDecayPerSecond = 0.85f;

	[Sync( SyncFlags.FromHost )] public float OvershieldCharge { get; set; }
	[Sync( SyncFlags.FromHost )] public float OvershieldRamp { get; set; }
	[Sync( SyncFlags.FromHost )] public float CamoRemaining { get; set; }
	[Sync( SyncFlags.FromHost )] public float CamoElapsed { get; set; }
	[Sync( SyncFlags.FromHost )] public float CamoFlicker { get; set; }
	[Sync( SyncFlags.FromHost )] public string ActiveGame { get; set; }

	PlayerController _player;
	float _trackedArmour;
	float _trackedHealth;
	bool _trackingInitialized;
	BaseInventoryItem _trackedWeapon;
	int _trackedClip = -1;
	float _trackedH2Heat;

	sealed class SavedRenderer {
		public ModelRenderer Renderer;
		public Color OriginalTint;
		public ModelRenderer.ShadowRenderType OriginalShadows;
	}

	readonly Dictionary<ModelRenderer, SavedRenderer> _saved = new();
	SkinnedModelRenderer _camoOverlay;
	SkinnedModelRenderer _shieldOverlay;
	PointLight _shieldLight;

	static Material _ceCamoMaterial;
	static bool _ceCamoChecked;
	static Material _h2OvershieldMaterial;
	static bool _h2OvershieldChecked;
	static Material _ceShieldMaterial;
	static bool _ceShieldChecked;

	public bool HasOvershield => OvershieldCharge > 0.1f;
	public bool HasActiveCamo => CamoRemaining > 0.05f || ExternalCamoStrength > 0.05f;
	internal float ExternalCamoStrength { get; set; }

	public static HaloPowerupEffects Ensure( PlayerController player ) {
		if ( !player.IsValid() ) return null;
		return player.GameObject.Components.Get<HaloPowerupEffects>() ?? player.GameObject.AddComponent<HaloPowerupEffects>();
	}

	protected override void OnAwake() {
		_player = Components.Get<PlayerController>();
	}

	protected override void OnDestroy() {
		RestoreAllRenderers();
		DestroyOverlays();
	}

	protected override void OnDisabled() {
		RestoreAllRenderers();
		DestroyOverlays();
	}

	// Host only: grants Overshield (ramping charge + Sandbox Armour damage absorption).
	public void GrantOvershield( string game ) {
		if ( !Networking.IsHost ) return;
		_player ??= Components.Get<PlayerController>();
		if ( !_player.IsValid() ) return;

		ActiveGame = game;
		OvershieldCharge = OvershieldChargeMax;
		OvershieldRamp = 0f;
		_trackedArmour = HaloPlayerVitals.GetArmour( _player );
		_trackedHealth = HaloPlayerVitals.GetHealth( _player );
		_trackingInitialized = true;
	}

	// Host only: grants Active Camouflage for the given duration (~30s).
	public void GrantActiveCamo( string game, float duration = DefaultCamoDuration ) {
		if ( !Networking.IsHost ) return;
		_player ??= Components.Get<PlayerController>();
		if ( !_player.IsValid() ) return;

		ActiveGame = game;
		if ( CamoRemaining <= 0f ) CamoElapsed = 0f;
		CamoRemaining = MathF.Max( CamoRemaining, duration > 0f ? duration : DefaultCamoDuration );
		CamoFlicker = 0f;
		_trackedArmour = HaloPlayerVitals.GetArmour( _player );
		_trackedHealth = HaloPlayerVitals.GetHealth( _player );
		_trackingInitialized = true;
	}

	// Host only: drains Overshield directly (e.g. from Halo 3 Power Drain EMP).
	public void DrainOvershield( float amount ) {
		if ( !Networking.IsHost || !(amount > 0f) ) return;
		if ( OvershieldCharge <= 0f ) return;

		OvershieldCharge = MathF.Max( 0f, OvershieldCharge - amount );
		_player ??= Components.Get<PlayerController>();
		if ( _player.IsValid() ) {
			var armour = HaloPlayerVitals.GetArmour( _player );
			var next = MathF.Max( 0f, armour - amount );
			HaloPlayerVitals.TrySetArmour( _player, next );
			_trackedArmour = next;
		}
		TriggerFlicker( 0.85f );
	}

	// Host only: spikes active camo visibility flicker (on weapon fire or incoming damage).
	public void TriggerFlicker( float intensity = 1f ) {
		if ( !Networking.IsHost || CamoRemaining <= 0f ) return;
		CamoFlicker = Math.Clamp( MathF.Max( CamoFlicker, intensity ), 0f, 1f );
	}

	protected override void OnFixedUpdate() {
		if ( !Networking.IsHost ) return;
		_player ??= Components.Get<PlayerController>();
		if ( !_player.IsValid() ) return;

		var health = HaloPlayerVitals.GetHealth( _player );
		var armour = HaloPlayerVitals.GetArmour( _player );
		if ( health <= 0f ) {
			OvershieldCharge = 0f;
			OvershieldRamp = 0f;
			CamoRemaining = 0f;
			CamoFlicker = 0f;
			_trackingInitialized = false;
			return;
		}

		if ( !_trackingInitialized ) {
			_trackedHealth = health;
			_trackedArmour = armour;
			_trackingInitialized = true;
		}

		var healthDrop = MathF.Max( 0f, _trackedHealth - health );
		var armourDrop = MathF.Max( 0f, _trackedArmour - armour );
		var dt = Time.Delta;

		// Overshield update: ramp up over 2s, sync into Sandbox Player.Armour, subtract incoming damage, and slowly decay.
		if ( OvershieldCharge > 0f ) {
			if ( OvershieldRamp < 1f ) {
				OvershieldRamp = MathF.Min( 1f, OvershieldRamp + dt / OvershieldRampDuration );
				var rampedTarget = OvershieldCharge * OvershieldRamp;
				if ( armour < rampedTarget ) {
					HaloPlayerVitals.TrySetArmour( _player, rampedTarget );
					armour = rampedTarget;
				}
			}
			else {
				if ( armourDrop > 0.01f ) {
					OvershieldCharge = MathF.Max( 0f, OvershieldCharge - armourDrop );
				}

				var decay = OvershieldDecayPerSecond * dt;
				OvershieldCharge = MathF.Max( 0f, OvershieldCharge - decay );
				if ( armour > 0f ) {
					var targetArmour = MathF.Min( armour, OvershieldCharge );
					if ( MathF.Abs( armour - targetArmour ) > 0.01f ) {
						HaloPlayerVitals.TrySetArmour( _player, targetArmour );
						armour = targetArmour;
					}
				}
				else {
					OvershieldCharge = 0f;
				}
			}
		}

		// Active Camouflage update: tick down timer and flicker when damaged or firing.
		if ( CamoRemaining > 0f ) {
			CamoElapsed += dt;
			CamoRemaining = MathF.Max( 0f, CamoRemaining - dt );

			if ( healthDrop > 0.1f || armourDrop > 0.1f )
				CamoFlicker = 1f;

			if ( IsFiringWeapon() )
				CamoFlicker = MathF.Max( CamoFlicker, 0.85f );

			if ( CamoFlicker > 0f )
				CamoFlicker = MathF.Max( 0f, CamoFlicker - CamoFlickerDecayPerSecond * dt );

			if ( CamoRemaining <= 0f ) {
				CamoElapsed = 0f;
				CamoFlicker = 0f;
			}
		}

		_trackedHealth = health;
		_trackedArmour = armour;
	}

	bool IsFiringWeapon() {
		if ( !_player.IsValid() ) return false;
		var active = _player.GameObject.GetComponentInChildren<BaseInventoryComponent>()?.ActiveItem;
		if ( !active.IsValid() ) {
			_trackedWeapon = null;
			_trackedClip = -1;
			_trackedH2Heat = 0f;
			return false;
		}

		var fired = false;
		if ( active is HaloWeapon haloWeapon && haloWeapon.Firing )
			fired = true;

		if ( active is Halo2Weapon halo2Weapon ) {
			if ( _trackedWeapon == active && halo2Weapon.Heat > _trackedH2Heat + 0.01f )
				fired = true;
			_trackedH2Heat = halo2Weapon.Heat;
		}

		if ( active is BaseCombatWeapon weapon ) {
			if ( _trackedWeapon == active && _trackedClip > 0 && weapon.Clip1 < _trackedClip )
				fired = true;
			_trackedClip = weapon.Clip1;
		}
		_trackedWeapon = active;

		if ( fired ) return true;
		if ( _player.Network.Owner is { } owner && owner.Down( "attack1" ) )
			return true;
		if ( !_player.IsProxy && Input.Down( "attack1" ) )
			return true;

		return false;
	}

	protected override void OnUpdate() {
		if ( Application.IsHeadless ) return;
		_player ??= Components.Get<PlayerController>();
		if ( !_player.IsValid() ) return;

		var camoStrength = MathF.Max( ComputeCamoStrength(), Math.Clamp( ExternalCamoStrength, 0f, 1f ) );
		var shieldStrength = OvershieldCharge > 0.1f
			? Math.Clamp( (OvershieldCharge / OvershieldChargeMax) * MathF.Max( 0.25f, OvershieldRamp ), 0f, 1f )
			: 0f;

		if ( camoStrength <= 0.01f && shieldStrength <= 0.01f ) {
			if ( _saved.Count > 0 ) RestoreAllRenderers();
			DestroyOverlays();
			return;
		}

		UpdateVisuals( camoStrength, shieldStrength );
	}

	float ComputeCamoStrength() {
		if ( CamoRemaining <= 0.01f ) return 0f;
		var fadeIn = Math.Clamp( CamoElapsed / CamoFadeInSeconds, 0f, 1f );
		var fadeOut = Math.Clamp( CamoRemaining / CamoFadeOutSeconds, 0f, 1f );
		var baseStrength = MathF.Min( fadeIn, fadeOut );
		// Firing or taking damage momentarily breaks cloak down to ~25% opacity shimmer before re-cloaking.
		return Math.Clamp( baseStrength * (1f - CamoFlicker * 0.78f), 0f, 1f );
	}

	void UpdateVisuals( float camoStrength, float shieldStrength ) {
		var body = _player.Renderer;
		if ( !body.IsValid() ) return;

		PruneSavedRenderers();

		var pulse = 0.5f + 0.5f * MathF.Sin( Time.Now * 8.5f );
		var camoMat = camoStrength > 0.02f ? GetCamoMaterial() : null;
		var shieldMat = shieldStrength > 0.02f ? GetOvershieldMaterial() : null;

		// Collect the player's body, clothing and held world model renderers (skip our own overlays).
		foreach ( var r in body.GameObject.GetComponentsInChildren<ModelRenderer>( true ) ) {
			if ( !r.IsValid() || r == _camoOverlay || r == _shieldOverlay ) continue;
			if ( r.GameObject.Tags.Has( "viewmodel" ) || r.GameObject.Tags.Has( "firstperson" ) ) continue;

			if ( !_saved.TryGetValue( r, out var saved ) ) {
				saved = new SavedRenderer {
					Renderer = r,
					OriginalTint = r.Tint,
					OriginalShadows = r.RenderType,
				};
				_saved[r] = saved;
			}

			var tint = saved.OriginalTint;
			if ( shieldStrength > 0.02f && camoStrength < 0.5f ) {
				// Golden-cyan Halo overshield shimmer tint.
				var shimmer = Color.Lerp( new Color( 1.0f, 0.92f, 0.55f ), new Color( 0.55f, 0.95f, 1.0f ), pulse );
				tint = Color.Lerp( tint, shimmer, 0.35f * shieldStrength );
			}

			if ( camoStrength > 0.02f ) {
				// Halo CE/2 active camo: shadowless + translucent silhouette with refraction overlay when available.
				var targetAlpha = camoMat is not null ? 0.06f : 0.14f;
				var alpha = MathX.Lerp( saved.OriginalTint.a, targetAlpha, camoStrength );
				tint = Color.Lerp( tint, new Color( 0.78f, 0.9f, 1.0f, alpha ), camoStrength * 0.45f ).WithAlpha( alpha );
				r.RenderType = ModelRenderer.ShadowRenderType.Off;
				r.Attributes.Set( "HaloCamo", camoStrength );
			}
			else {
				r.RenderType = saved.OriginalShadows;
				r.Attributes.Set( "HaloCamo", 0f );
			}

			r.Tint = tint;
		}

		// Active Camouflage refraction shell (Halo CE active_camouflage.vmat) bone-merged over the player body.
		if ( camoStrength > 0.02f && camoMat is not null ) {
			EnsureOverlay( ref _camoOverlay, body, "halo_camo_overlay", camoMat );
			if ( _camoOverlay.IsValid() ) {
				_camoOverlay.Enabled = true;
				_camoOverlay.Attributes.Set( "HaloCamo", camoStrength );
				_camoOverlay.Tint = Color.White.WithAlpha( camoStrength );
			}
		}
		else if ( _camoOverlay.IsValid() ) {
			_camoOverlay.Enabled = false;
		}

		// Overshield plasma shell (Halo 2/CE overshield material) + gentle shimmer point light.
		if ( shieldStrength > 0.02f ) {
			if ( shieldMat is not null ) {
				EnsureOverlay( ref _shieldOverlay, body, "halo_overshield_overlay", shieldMat );
				if ( _shieldOverlay.IsValid() ) {
					_shieldOverlay.Enabled = true;
					_shieldOverlay.Attributes.Set( "HaloOvershieldAmount", shieldStrength );
					_shieldOverlay.Attributes.Set( "HaloShieldGlowSource", 0.35f + 0.45f * pulse );
					_shieldOverlay.Attributes.Set( "HaloShieldHit", OvershieldRamp < 1f ? 1f - OvershieldRamp : 0f );
					_shieldOverlay.Attributes.Set( "HaloCamo", camoStrength );
					_shieldOverlay.Attributes.Set( "HaloChangeColor0", new Vector3( 0.45f, 0.85f, 1.0f ) );
				}
			}

			if ( !_shieldLight.IsValid() ) {
				var lightGo = Scene.CreateLocalObject( "halo_overshield_light" );
				lightGo.SetParent( GameObject, false );
				lightGo.LocalPosition = Vector3.Up * 42f;
				_shieldLight = lightGo.AddComponent<PointLight>();
				_shieldLight.Shadows = false;
				_shieldLight.Radius = 96f;
			}
			if ( _shieldLight.IsValid() ) {
				_shieldLight.Enabled = camoStrength < 0.5f;
				var lightColor = Color.Lerp( new Color( 0.4f, 0.85f, 1.0f ), new Color( 1.0f, 0.9f, 0.45f ), pulse );
				_shieldLight.LightColor = lightColor * (1.4f * shieldStrength);
			}
		}
		else {
			if ( _shieldOverlay.IsValid() ) _shieldOverlay.Enabled = false;
			if ( _shieldLight.IsValid() ) _shieldLight.Enabled = false;
		}
	}

	void EnsureOverlay( ref SkinnedModelRenderer overlay, SkinnedModelRenderer body, string name, Material material ) {
		if ( overlay.IsValid() && overlay.Model == body.Model && overlay.BoneMergeTarget == body )
			return;
		if ( overlay.IsValid() ) overlay.GameObject.Destroy();

		var go = Scene.CreateLocalObject( name );
		go.SetParent( body.GameObject, false );
		go.LocalPosition = Vector3.Zero;
		go.LocalRotation = Rotation.Identity;
		go.LocalScale = Vector3.One;
		go.Tags.Add( "firstperson-hidden" );
		overlay = go.AddComponent<SkinnedModelRenderer>();
		overlay.Model = body.Model;
		overlay.UseAnimGraph = false;
		overlay.BoneMergeTarget = body;
		overlay.MaterialOverride = material;
		overlay.RenderType = ModelRenderer.ShadowRenderType.Off;
	}

	void PruneSavedRenderers() {
		List<ModelRenderer> dead = null;
		foreach ( var key in _saved.Keys ) {
			if ( !key.IsValid() ) (dead ??= new()).Add( key );
		}
		if ( dead is null ) return;
		foreach ( var key in dead ) _saved.Remove( key );
	}

	void RestoreAllRenderers() {
		foreach ( var saved in _saved.Values ) {
			if ( !saved.Renderer.IsValid() ) continue;
			saved.Renderer.Tint = saved.OriginalTint;
			saved.Renderer.RenderType = saved.OriginalShadows;
			saved.Renderer.Attributes.Set( "HaloCamo", 0f );
		}
		_saved.Clear();
	}

	void DestroyOverlays() {
		if ( _camoOverlay.IsValid() ) _camoOverlay.GameObject.Destroy();
		if ( _shieldOverlay.IsValid() ) _shieldOverlay.GameObject.Destroy();
		if ( _shieldLight.IsValid() ) _shieldLight.GameObject.Destroy();
		_camoOverlay = null;
		_shieldOverlay = null;
		_shieldLight = null;
	}

	static Material GetCamoMaterial() {
		if ( !_ceCamoChecked ) {
			_ceCamoChecked = true;
			_ceCamoMaterial = HaloMountAssets.LoadMaterial( "mount://haloce/rasterizer/active_camouflage.vmat" );
		}
		return _ceCamoMaterial;
	}

	static Material GetOvershieldMaterial() {
		if ( !_h2OvershieldChecked ) {
			_h2OvershieldChecked = true;
			_h2OvershieldMaterial = HaloMountAssets.LoadMaterial(
				"mount://halo2/objects/characters/masterchief/masterchief_mp_overshield.vmat",
				"mount://halo2/objects/characters/masterchief/masterchief_overshield.vmat" );
		}
		if ( _h2OvershieldMaterial is not null ) return _h2OvershieldMaterial;

		if ( !_ceShieldChecked ) {
			_ceShieldChecked = true;
			_ceShieldMaterial = HaloMountAssets.LoadMaterial(
				"mount://haloce/characters/cyborg/shaders/cyborg_shield.vmat" );
		}
		return _ceShieldMaterial;
	}
}

// Interactive Halo powerup pickup (Health Pack, Overshield, Active Camouflage).
// Works both as a Sandbox spawn-menu item and when spawned on Halo maps by HaloMapItems with touch pickup & optional respawn.
[Title( "Halo Powerup Pickup" ), Icon( "local_hospital" )]
public sealed class HaloPowerupPickup : Component, Component.IPressable {
	// Default Halo walk-over pickup radius (~0.45 wu = ~54 in).
	public const float DefaultPickupRadius = 54f;

	[Property] public HaloPowerupKind Kind { get; set; } = HaloPowerupKind.HealthPack;
	int GrenadeType => Kind - HaloPowerupKind.FragGrenade;
	bool IsGrenade => GrenadeType is >= 0 and < 4;
	/// <summary>The mount whose visuals and sounds the powerup prefers: haloce, halo2 or a Gen3 game. Left empty, it's the game of the map the powerup sits in.</summary>
	[Property] public string GameIdent { get; set; }
	[Property] public string ModelPath { get; set; } = "";
	[Property] public float PickupRadius { get; set; } = DefaultPickupRadius;
	// 0 = consumed/destroyed on pickup (Sandbox spawn menu / HaloMapItems handles map respawn). > 0 = hides and respawns itself.
	[Property] public float RespawnSeconds { get; set; } = 0f;
	[Property] public float HealthAmount { get; set; } = 100f;
	[Property] public float CamoDuration { get; set; } = HaloPowerupEffects.DefaultCamoDuration;
	[Property] public bool FloatingSpin { get; set; } = true;

	[Sync( SyncFlags.FromHost ), Change( nameof( OnAvailableChanged ) )]
	public bool Available { get; set; } = true;

	GameObject _visual;
	TimeUntil _respawnAt;
	Vector3 _baseVisualLocalPos;
	float _spinPhase;

	public void OnAvailableChanged( bool oldValue, bool newValue ) {
		ApplyVisualState( newValue );
	}

	protected override void OnStart() {
		if ( string.IsNullOrEmpty( GameIdent ) ) GameIdent = SceneGame();
		_spinPhase = Game.Random.Float( 0f, MathF.PI * 2f );
		BuildVisualAndCollision();
		ApplyVisualState( Available );
	}

	void BuildVisualAndCollision() {
		if ( _visual.IsValid() ) return;

		_visual = new GameObject( GameObject, true, "visual" );
		_visual.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		var renderer = _visual.AddComponent<ModelRenderer>();

		var modelPath = ResolveModelPath();
		Model model = null;
		if ( !string.IsNullOrEmpty( modelPath ) ) {
			if ( string.Equals( GameIdent, "haloce", StringComparison.OrdinalIgnoreCase ) && modelPath.StartsWith( "mount://haloce/", StringComparison.OrdinalIgnoreCase ) )
				model = Halo.HaloResources.SetMountedModelWithGlass( renderer, modelPath );
			if ( model is null && HaloMountAssets.MountHas( modelPath ) ) {
				var loaded = Model.Load( modelPath );
				if ( loaded is not null && !loaded.IsError ) {
					renderer.Model = loaded;
					model = loaded;
				}
			}
		}

		if ( model is null ) {
			renderer.Model = Kind == HaloPowerupKind.HealthPack ? Model.Cube : Model.Sphere;
			_visual.LocalScale = Kind == HaloPowerupKind.HealthPack ? new Vector3( 0.45f, 0.35f, 0.22f ) : new Vector3( 0.45f );
			renderer.Tint = AccentColor();
		}

		// Subtle Halo powerup glow light on orbs.
		if ( Kind is HaloPowerupKind.Overshield or HaloPowerupKind.ActiveCamo ) {
			var light = _visual.AddComponent<PointLight>();
			light.LightColor = AccentColor() * 2.0f;
			light.Radius = 72f;
			light.Shadows = false;
		}

		_baseVisualLocalPos = _visual.LocalPosition;

		// Lightweight collider so players can interact with Use or spawn/physgun it without tripping over it.
		var bounds = model is not null ? model.Bounds : new BBox( new Vector3( -10, -10, 0 ), new Vector3( 10, 10, 20 ) );
		var box = GetOrAddComponent<BoxCollider>();
		box.Center = bounds.Center;
		box.Scale = Vector3.Max( bounds.Size, new Vector3( 14, 14, 14 ) );

		if ( RespawnSeconds <= 0f ) {
			var body = GetOrAddComponent<Rigidbody>();
			body.MassOverride = 12f;
			body.LinearDamping = 1.5f;
			body.AngularDamping = 2.0f;
		}
		else {
			box.IsTrigger = true;
		}
	}

	// The game of the map the powerup came with, else of the scene's map (its own or a MapInstance's), else Halo CE.
	string SceneGame() {
		if ( HaloSceneMarkers.GameAt( GameObject ) is { } game ) return game;
		if ( HaloSceneMarkers.FindIn( Scene ) is { } marker ) return marker.Game;
		foreach ( var instance in Scene.GetAllComponents<MapInstance>() ) {
			if ( instance.IsValid() && instance.IsLoaded && HaloSceneMarkers.FindIn( instance.GameObject ) is { } inside ) return inside.Game;
		}
		return "haloce";
	}

	string ResolveModelPath() {
		if ( !string.IsNullOrEmpty( ModelPath ) ) return ModelPath;
		var game = GameIdent?.ToLowerInvariant() ?? "";
		var gen3 = HaloGames.IsGen3( game );
		return (game, Kind) switch {
			("haloce", HaloPowerupKind.HealthPack) => "mount://haloce/powerups/healthpack/healthpack.vmdl",
			("haloce", HaloPowerupKind.Overshield) => "mount://haloce/powerups/over shield/over shield.vmdl",
			("haloce", HaloPowerupKind.ActiveCamo) => "mount://haloce/powerups/active camoflage/active camoflage.vmdl",
			("halo2", HaloPowerupKind.Overshield) => "mount://halo2/objects/powerups/overshield/overshield.vmdl",
			("halo2", HaloPowerupKind.ActiveCamo) => "mount://halo2/objects/powerups/active_camouflage/active_camouflage.vmdl",
			("halo3odst", HaloPowerupKind.HealthPack) => "mount://halo3odst/objects/gear/atlas/military/health_pack/health_pack.vmdl",
			("halo3odst", HaloPowerupKind.ActiveCamo) => "mount://halo3odst/objects/equipment/invisibility_equipment/invisibility_equipment.vmdl",
			("haloreach", HaloPowerupKind.HealthPack) => "mount://haloreach/objects/equipment/health_pack/health_pack.vmdl",
			(_, HaloPowerupKind.Overshield) when gen3 => $"mount://{game}/objects/multi/powerups/powerup_red/powerup_red.vmdl",
			(_, HaloPowerupKind.ActiveCamo) when gen3 => $"mount://{game}/objects/multi/powerups/powerup_blue/powerup_blue.vmdl",
			(_, HaloPowerupKind.HealthPack) when gen3 => $"mount://{game}/objects/multi/powerups/powerup_yellow/powerup_yellow.vmdl",
			_ => "mount://haloce/powerups/healthpack/healthpack.vmdl",
		};
	}

	Color AccentColor() => Kind switch {
		HaloPowerupKind.HealthPack => new Color( 0.95f, 0.2f, 0.2f ),
		HaloPowerupKind.Overshield => new Color( 0.95f, 0.85f, 0.25f ),
		HaloPowerupKind.ActiveCamo => new Color( 0.35f, 0.78f, 1.0f ),
		_ => Color.White,
	};

	void ApplyVisualState( bool available ) {
		if ( _visual.IsValid() ) _visual.Enabled = available;
		foreach ( var col in Components.GetAll<Collider>( FindMode.EverythingInSelf ) )
			col.Enabled = available;
	}

	protected override void OnUpdate() {
		if ( !Available || !_visual.IsValid() ) return;
		if ( !FloatingSpin || Kind == HaloPowerupKind.HealthPack ) return;

		var t = Time.Now + _spinPhase;
		_visual.LocalRotation = Rotation.FromYaw( t * 65f );
		_visual.LocalPosition = _baseVisualLocalPos + Vector3.Up * (MathF.Sin( t * 2.5f ) * 3.5f);
	}

	protected override void OnFixedUpdate() {
		if ( !Networking.IsHost || !Game.IsPlaying || Scene.IsEditor ) return;

		if ( !Available ) {
			if ( RespawnSeconds > 0f && _respawnAt <= 0f )
				Available = true;
			return;
		}

		// Walk-over touch pickup radius (matches Halo CE/2/3 powerups).
		var radiusSq = PickupRadius * PickupRadius;
		var pos = WorldPosition;
		foreach ( var player in Scene.GetAllComponents<PlayerController>() ) {
			if ( !player.IsValid() || !player.Active || player.Health <= 0f ) continue;
			var feet = player.WorldPosition;
			var mid = feet + Vector3.Up * 32f;
			if ( feet.DistanceSquared( pos ) > radiusSq && mid.DistanceSquared( pos ) > radiusSq )
				continue;

			if ( TryGrantTo( player ) )
				break;
		}
	}

	public bool CanPress( IPressable.Event e ) {
		if ( !Available || e.Source is not PlayerController player || player.Health <= 0f ) return false;
		if ( IsGrenade ) return HaloGrenades.Throwable && HaloGrenades.For( player )?.CanAddHalo3( GrenadeType ) == true;
		if ( Kind == HaloPowerupKind.HealthPack )
			return HaloPlayerVitals.GetHealth( player ) < HaloPlayerVitals.GetMaxHealth( player ) - 0.01f;
		return true;
	}

	public bool Press( IPressable.Event e ) {
		if ( e.Source is not PlayerController player ) return false;
		if ( !CanPress( e ) ) return false;
		RequestPickup( player.GameObject );
		return true;
	}

	public IPressable.Tooltip? GetTooltip( IPressable.Event e ) {
		if ( !Available ) return null;
		var (title, icon) = Kind switch {
			HaloPowerupKind.HealthPack => ("Health Pack", "local_hospital"),
			HaloPowerupKind.Overshield => ("Overshield", "shield"),
			HaloPowerupKind.ActiveCamo => ("Active Camouflage", "visibility_off"),
			_ when IsGrenade => (SandboxEquipment.Halo3Grenades[GrenadeType].Title, "sports_baseball"),
			_ => ("Powerup", "bolt"),
		};
		return new IPressable.Tooltip( $"Pick up {title}", icon, "" ) { Enabled = CanPress( e ) };
	}

	[Rpc.Host]
	void RequestPickup( GameObject actor ) {
		if ( !Available || !actor.IsValid() ) return;
		var player = actor.GetComponent<PlayerController>();
		if ( !player.IsValid() || player.Health <= 0f ) return;
		if ( player.WorldPosition.Distance( WorldPosition ) > MathF.Max( PickupRadius * 2.5f, 160f ) ) return;
		TryGrantTo( player );
	}

	bool TryGrantTo( PlayerController player ) {
		if ( !Networking.IsHost || !Available || !player.IsValid() ) return false;

		switch ( Kind ) {
			case HaloPowerupKind.HealthPack:
				if ( !HaloPlayerVitals.TryHeal( player, HealthAmount ) )
					return false;
				break;

			case HaloPowerupKind.Overshield:
				HaloPowerupEffects.Ensure( player )?.GrantOvershield( GameIdent );
				break;

			case HaloPowerupKind.ActiveCamo:
				HaloPowerupEffects.Ensure( player )?.GrantActiveCamo( GameIdent, CamoDuration );
				break;
			default:
				if ( !IsGrenade || !HaloGrenades.Throwable || HaloGrenades.For( player ) is not { } grenades
					|| !grenades.CanAddHalo3( GrenadeType ) ) return false;
				grenades.AddHalo3( GrenadeType );
				break;
		}

		var pickupPos = WorldPosition;
		BroadcastPickupFeedback( player.GameObject, (int)Kind, GameIdent, pickupPos );

		if ( RespawnSeconds > 0f ) {
			Available = false;
			_respawnAt = RespawnSeconds;
		}
		else {
			Available = false;
			GameObject.Destroy();
		}

		return true;
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void BroadcastPickupFeedback( GameObject recipient, int kindInt, string game, Vector3 position ) {
		var kind = (HaloPowerupKind)kindInt;
		var gen3 = HaloGames.IsGen3( game );
		var isLocal = recipient.IsValid() && !recipient.IsProxy;

		// Other games fall back to Halo CE's and Halo 3's sounds.
		string[] sounds = (kind, gen3) switch {
			(>= HaloPowerupKind.FragGrenade, true) => [ $"mount://{game}/sound/weapons/equipment/equipment_pickup.sound" ],
			(HaloPowerupKind.HealthPack, true) => [
				$"mount://{game}/sound/game_sfx/multiplayer/pickup_health.sound",
				"mount://haloce/sound/sfx/ui/pickup_health.sound",
			],
			(HaloPowerupKind.HealthPack, _) => [
				"mount://haloce/sound/sfx/ui/pickup_health.sound",
				"mount://halo3/sound/game_sfx/multiplayer/pickup_health.sound",
			],
			(HaloPowerupKind.Overshield, true) => [
				$"mount://{game}/sound/weapons/equipment/equipment_pickup.sound",
				"mount://haloce/sound/sfx/ui/pickup_dbl_shield.sound",
			],
			(HaloPowerupKind.Overshield, _) => [
				"mount://haloce/sound/sfx/ui/pickup_dbl_shield.sound",
				"mount://halo3/sound/weapons/equipment/equipment_pickup.sound",
			],
			(HaloPowerupKind.ActiveCamo, true) when string.Equals( game, "halo3odst", StringComparison.OrdinalIgnoreCase ) => [
				$"mount://{game}/sound/weapons/equipment/invisibility/invisibility_activate.sound",
				$"mount://{game}/sound/weapons/equipment/equipment_pickup.sound",
			],
			(HaloPowerupKind.ActiveCamo, true) => [
				$"mount://{game}/sound/game_sfx/multiplayer/pickup_invis.sound",
				$"mount://{game}/sound/weapons/equipment/invisibility/invisibility_activate.sound",
				"mount://haloce/sound/sfx/ui/pickup_invis.sound",
			],
			(HaloPowerupKind.ActiveCamo, _) => [
				"mount://haloce/sound/sfx/ui/pickup_invis.sound",
				"mount://halo3/sound/game_sfx/multiplayer/pickup_invis.sound",
			],
			_ => [],
		};

		HaloMountAssets.PlaySound( position, isLocal, sounds );

		var flashColor = kind switch {
			HaloPowerupKind.HealthPack => new Color( 0.95f, 0.25f, 0.25f ),
			HaloPowerupKind.Overshield => new Color( 1.0f, 0.9f, 0.35f ),
			HaloPowerupKind.ActiveCamo => new Color( 0.4f, 0.85f, 1.0f ),
			_ => Color.White,
		};
		HaloMountAssets.FlashLight( Game.ActiveScene, position + Vector3.Up * 12f, flashColor, 130f, 0.25f );

		// Reach lacks Halo 3's invisibility_equipment/fx/equipment tag and uses its powerup core burst instead.
		if ( kind == HaloPowerupKind.ActiveCamo && gen3 ) {
			var fx = string.Equals( game, "haloreach", StringComparison.OrdinalIgnoreCase )
				? "objects/multi/powerups/fx/core"
				: "objects/equipment/invisibility_equipment/fx/equipment";
			HaloExplosiveBarrel.SpawnEffectPrefab( game, fx, position, Rotation.Identity, looping: false, muteSounds: true, parent: null );
		}
	}
}
