using System.Runtime.CompilerServices;
using Blam.Gen3;
using Blam.Gen3.Tags;
using Halo.UI;
using Halo2.Combat;
using HaloWeapons;
using Sandbox.Mounting.Blam.Gen3;
using HudAnchor = Blam.Gen3.Tags.HudAnchor;
using AutoAim = Halo2.Combat.AutoAim;
using WeaponTag = Halo2.Data.WeaponTag;

namespace Gen3.UI;

[Title( "Halo 3 Weapon HUD" ), Icon( "my_location" ), Alias( "Halo3WeaponHud" )]
public sealed class Gen3WeaponHud : Component
{
	// ui/chud/globals gives the fullscreen Spartan HUD a 1280 x 720 canvas.
	const float ReferenceHeight = 720;

	// Authored observer FOV (70 in Halo 3/ODST, 78 in Reach) converted through Halo's 4:3 and 0.785 render scale.
	static float AuthoredHalfFovTan( float referenceFovDegrees ) =>
		MathF.Tan( 0.785f * MathF.Atan( 0.75f * MathF.Tan( (referenceFovDegrees * 0.5f).DegreeToRadian() ) ) );

	static float ReticleFactor( float referenceFovDegrees )
	{
		var scale = Math.Clamp( HaloWeaponHud.CrosshairScale, 0.25f, 3f );
		var vertical = HaloWeapon.VerticalFieldOfView;
		return vertical <= 1 ? scale : scale * AuthoredHalfFovTan( referenceFovDegrees ) / MathF.Tan( vertical.DegreeToRadian() * 0.5f );
	}

	static RealTimeSince _drew = 100;
	static RealTimeSince _drewReachAbility = 100;
	public static bool DrawsCrosshair => _drew < 0.5f;
	public static bool DrawsReachAbilityMeter => _drewReachAbility < 0.5f;

	static readonly ConditionalWeakTable<Scene, Gen3WeaponHud> _byScene = new();

	/// <summary>
	/// The Gen3 mount whose HUD it draws: the held weapon's, or the ridden vehicle's.
	/// </summary>
	[Property] public string GameIdent { get; set; } = "halo3";

	public static void Ensure( Scene scene )
	{
		if ( scene is null ) return;
		if ( _byScene.TryGetValue( scene, out var cached ) && cached.IsValid() ) return;
		var existing = scene.GetAllComponents<Gen3WeaponHud>().FirstOrDefault( h => h.IsValid() );
		if ( existing.IsValid() )
		{
			_byScene.AddOrUpdate( scene, existing );
			return;
		}
		var go = scene.CreateObject();
		go.Name = "halo 3 weapon hud";
		go.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved | GameObjectFlags.Hidden;
		_byScene.AddOrUpdate( scene, go.AddComponent<Gen3WeaponHud>() );
	}

	enum PageMode { Raw, Simple, MeterBlue, Alpha, Digits }

	readonly record struct PageKey( TagEntry Tag, int Image, PageMode Mode, uint ColorA = 0, uint ColorB = 0, uint ColorC = 0 );

	readonly List<HaloHudRenderer.Quad> _quads = new();
	readonly Dictionary<PageKey, Texture> _textures = new();
	readonly Dictionary<(string Path, int Sequence), Texture> _highResScopes = new();
	HighResScopes _scopeSource;
	string _scopeGame;
	HaloHudRenderer _renderer;
	WeaponHudData _data;
	Vector2 _screen;
	float _scale, _reticleScale;
	bool _reticle;
	bool _elite;
	bool _hidesReticle;
	HudTarget _target;
	ReachHudFlags _reachFlags;
	float _reachHealth, _reachShield, _reachShieldTrailing, _reachBoostEnergy, _reachAbilityEnergy;
	float _shieldLagDelay, _shieldWarnTimer;
	bool _hadShield;
	string _lastError;

	// When each drawn widget became active, for its time animation, and its last Reach flash state.
	readonly Dictionary<WeaponHud.Widget, float> _activeSince = new( ReferenceEqualityComparer.Instance );
	readonly Dictionary<WeaponHud.Widget, bool> _wasFlashing = new( ReferenceEqualityComparer.Instance );
	readonly HashSet<WeaponHud.Widget> _activeNow = new( ReferenceEqualityComparer.Instance );
	readonly List<WeaponHud.Widget> _inactive = new();

	static readonly Color Highlight = new( 0.55f, 0.88f, 1, 0.95f );
	static readonly Color Warning = new( 1, 0.23f, 0.16f );

	// The values a HUD's widgets read, from a held weapon or a vehicle gun.
	readonly record struct HudWeapon( Gen3Weapon Held, int Zoom, int Loaded, float Age, float Heat, bool Overheated, float Charge, float ErrorRad, Angles Eye, float RemoteDetonate = 0f )
	{
		public static HudWeapon Of( Gen3Weapon weapon )
		{
			var errorRad = 0f;
			if ( weapon.Tag?.Barrel( 0 ) is { ErrorAngle.Length: >= 2 } barrel )
			{
				var (low, high) = barrel.ErrorAngleBounds( 0f );
				errorRad = (low + (high - low) * Math.Clamp( weapon.WeaponError, 0f, 1f )).DegreeToRadian();
			}
			return new( weapon, weapon.ZoomLevel, weapon.Loaded, weapon.Age, weapon.Heat, weapon.Overheated, weapon.ChargeLevel, errorRad, weapon.EyeAngles, weapon.IsRemoteDetonateActive ? 1f : 0f );
		}

		public static HudWeapon Of( HavokVehicle gun, PlayerController rider )
		{
			var slot = gun?.GunSlot ?? default;
			return new( null, -1, slot.Loaded, slot.Age, slot.Heat, slot.Overheated, 0, 0, rider.EyeAngles );
		}

		public int SelectedGrenade => Held?.SelectedGrenade ?? -1;
		public int GrenadeCount( int type ) => Held?.GrenadeCount( type ) ?? 0;
	}

	protected override void OnPreRender()
	{
		var player = PlayerController.FindLocalPlayer();
		var weapon = player?.GetComponent<BaseInventoryComponent>()?.ActiveItem as Gen3Weapon;
		var camera = Scene.Camera;
		// A passenger's weapon keeps its HUD in the seat's third person camera; a driver's or gunner's is put away.
		var seated = HavokRiderHud.For( player );
		if ( weapon?.Tag is null || (seated is null ? !weapon.IsSupportWeapon && HaloSandboxWeapon.SeenFromOutside( weapon.Owner?.Controller, Scene ) : !seated.AllowsWeapons) ) weapon = null;
		var rider = seated is { IsGen3: true } ? seated : null;
		var ability = player.IsValid() ? ReachArmorAbilityController.For( player ) : null;
		if ( ability is not { HasAbility: true, Definition: not null } ) ability = null;
		// A held weapon's HUD comes from its own game; a seat of another game's vehicle then draws nothing of its own.
		if ( (weapon?.GameIdent ?? rider?.Game ?? ability?.GameIdent) is { } game )
			GameIdent = game;
		if ( rider is not null && weapon is not null && !string.Equals( rider.Game, GameIdent, StringComparison.OrdinalIgnoreCase ) )
			rider = null;
		var mount = Gen3Mount.Find( GameIdent );
		var combat = mount?.Combat;
		var isReach = mount?.Game.Offsets.HudInterface.ReachHud == true;
		var hidesReticle = ReachArmorAbilityController.HidesReticule( player );
		if ( combat is null || (weapon is null && rider is null && !(isReach && ability is not null)) || player.Health <= 0 || !camera.IsValid() || camera.RenderExcludeTags.Has( "ui" )
			|| (!isReach && hidesReticle) )
		{
			_renderer?.Clear();
			return;
		}

		try
		{
			if ( _data != combat.Hud )
			{
				ReleaseTextures();
				_data = combat.Hud;
			}
			_quads.Clear();
			_activeNow.Clear();
			_screen = Screen.Size;
			_scale = _screen.y / ReferenceHeight;
			_reticleScale = _scale * ReticleFactor( mount.Game.ReferenceFovDegrees );
			_reticle = false;
			_hidesReticle = hidesReticle;
			_elite = isReach && player.Renderer?.Model?.Name?.Contains( "elite", StringComparison.OrdinalIgnoreCase ) == true;

			if ( isReach )
				UpdateReachMeters( player, rider, ability, seated is not null );

			var drewReachAbility = false;
			if ( rider is not null )
			{
				// The vehicle weapons' HUDs, then the seat's unit HUD with the gun's state; the reticles go red on a target in the gun's autoaim along the view.
				_target = HudTarget.Normal;
				HavokVehicle firing = null;
				foreach ( var gun in rider.Guns )
				{
					firing = gun;
					_target = Target( combat, player, gun.GunTag, -1, camera.WorldPosition, camera.WorldRotation.Forward, false );
					Draw( HudWeapon.Of( gun, player ), _data.Get( gun.GunTag.HudInterface ), false, false );
				}
				Draw( HudWeapon.Of( firing, player ), _data.Get( rider.SeatHud ), false, false );
			}

			var drewUnitHud = false;
			if ( weapon is not null )
			{
				var held = HudWeapon.Of( weapon );
				_target = weapon.IsLocked && weapon.Tag.TargetTracking is [{ AcquireTime: > 0 }, ..]
					? HudTarget.PlasmaTrack
					: Target( combat, player, weapon.Tag, weapon.ZoomLevel, weapon.EyePosition, weapon.EyeAngles.Forward, weapon.ChargeLevel >= 1 && weapon.Tag.WeaponType == "plasma pistol" );
				var binoculars = weapon.ZoomLevel >= 0 && weapon.Tag.MagnificationLevels == 0;
				if ( !binoculars && !hidesReticle )
				{
					Draw( held, _data.Get( weapon.Tag.HudInterface ), false, false );
					if ( !_reticle && weapon.DualWielding && weapon.LeftWeapon is { Tag: not null } left )
						Draw( HudWeapon.Of( left ), _data.Get( left.Tag.HudInterface ), true, false );
				}
				if ( binoculars || isReach || (weapon.ZoomLevel < 0 && !weapon.DualWielding && !weapon.IsSupportWeapon && HaloGrenades.Throwable) )
				{
					var unitPath = _elite ? (_data.EliteUnitHud ?? _data.UnitHud) : _data.UnitHud;
					var drawGrenades = weapon.ZoomLevel < 0 && !weapon.DualWielding && !weapon.IsSupportWeapon && HaloGrenades.Throwable;
					Draw( held, _data.Get( unitPath ), false, true, drawGrenades );
					drewUnitHud = true;
				}
			}

			if ( isReach )
			{
				var emptyWeapon = new HudWeapon( null, -1, 0, 0, 0, false, 0, 0, player.EyeAngles );
				if ( !drewUnitHud )
				{
					var unitPath = _elite ? (_data.EliteUnitHud ?? _data.UnitHud) : _data.UnitHud;
					Draw( emptyWeapon, _data.Get( unitPath ), false, true, drawGrenades: false );
				}
				// Draw Reach's personal equipment energy meter at bottom-left unless the vehicle seat already draws its own boost meter there.
				var seatHasMeter = rider is not null && _data.Get( rider.SeatHud ) is { } seatHud
					&& seatHud.Widgets.Any( w => w.Anchor == HudAnchor.BottomLeft );
				if ( ability is not null && !seatHasMeter && _data.Get( ability.Definition.HudInterfaceTag ) is { } abilityHud )
				{
					var before = _quads.Count;
					Draw( emptyWeapon, abilityHud, false, false );
					drewReachAbility = _quads.Count > before;
				}
			}

			_inactive.Clear();
			foreach ( var widget in _activeSince.Keys )
				if ( !_activeNow.Contains( widget ) ) _inactive.Add( widget );
			foreach ( var widget in _inactive )
			{
				_activeSince.Remove( widget );
				_wasFlashing.Remove( widget );
			}

			_renderer ??= Components.GetOrCreate<HaloHudRenderer>();
			if ( _renderer.Submit( camera, _quads ) )
			{
				if ( _reticle ) _drew = 0;
				if ( drewReachAbility ) _drewReachAbility = 0;
			}
		}
		catch ( Exception e )
		{
			_renderer?.Clear();
			if ( e.Message != _lastError ) Log.Warning( $"Halo 3 HUD: {e.Message}" );
			_lastError = e.Message;
		}
	}

	// Samples Reach player vitals (with shield damage lag), vehicle boost energy and armor ability state for CHUD meters.
	void UpdateReachMeters( PlayerController player, HavokRiderHud rider, ReachArmorAbilityController ability, bool inVehicle )
	{
		var dt = Math.Clamp( Time.Delta, 0f, 0.1f );
		var maxHealth = MathF.Max( HaloPlayerVitals.GetMaxHealth( player ), 1f );
		_reachHealth = Math.Clamp( HaloPlayerVitals.GetHealth( player ) / maxHealth, 0f, 1f );

		var maxArmour = MathF.Max( HaloPlayerVitals.GetMaxArmour( player ), 1f );
		_reachShield = MathF.Max( 0f, HaloPlayerVitals.GetArmour( player ) / maxArmour );
		if ( _reachShield > 0.001f )
		{
			_hadShield = true;
			_shieldWarnTimer = 0f;
		}
		else if ( _hadShield )
		{
			_shieldWarnTimer = 3f;
			_hadShield = false;
		}
		else if ( _shieldWarnTimer > 0f )
		{
			_shieldWarnTimer = MathF.Max( 0f, _shieldWarnTimer - dt );
		}

		if ( _reachShield >= _reachShieldTrailing )
		{
			_reachShieldTrailing = _reachShield;
			_shieldLagDelay = 0f;
		}
		else
		{
			_shieldLagDelay += dt;
			if ( _shieldLagDelay >= 0.25f )
				_reachShieldTrailing = MathF.Max( _reachShield, _reachShieldTrailing - 1.2f * dt );
		}

		_reachBoostEnergy = rider?.Vehicle is { IsValid: true } vehicle ? Math.Clamp( vehicle.BoostEnergy, 0f, 1f ) : 1f;
		_reachAbilityEnergy = ability is not null ? Math.Clamp( ability.Energy, 0f, 1f ) : 0f;

		var flags = ReachHudFlags.HasHealth | ReachHudFlags.HasShield | ReachHudFlags.MotionSensor;
		if ( _shieldWarnTimer > 0f && _reachShield <= 0.001f ) flags |= ReachHudFlags.ShieldWarning;
		if ( _reachShield > 1f ) flags |= ReachHudFlags.Overshield1;
		if ( _reachShield > 2f ) flags |= ReachHudFlags.Overshield2;
		if ( _reachShield > 3f ) flags |= ReachHudFlags.Overshield3;
		if ( inVehicle ) flags |= ReachHudFlags.EquipmentDisabled;
		if ( ability is not null && _reachAbilityEnergy + 1e-4f >= ability.Definition.MinimumActivationEnergy )
			flags |= ReachHudFlags.EquipmentReady;
		_reachFlags = flags;
	}

	// An enemy in full autoaim turns the reticle red, a headshot target in the autoaim width too, and the charged plasma pistol's tracking.
	static HudTarget Target( Gen3CombatData combat, PlayerController player, WeaponTag tag, int zoom, Vector3 eye, Vector3 forward, bool plasmaTrack )
	{
		var width = combat.Spartan?.AutoaimWidth ?? 0;
		if ( tag is null || !AutoAim.GetParameters( tag, zoom, out var parameters ) ||
			!AutoAim.Search( Halo2Unit.For( player.GameObject ), parameters, eye, forward, out var target, width ) || target.AutoaimLevel < 1 ) return HudTarget.Normal;
		if ( plasmaTrack ) return HudTarget.PlasmaTrack;
		return target.Point.Distance( target.Unit.Head ) <= HaloUnits.ToInches( width ) + 0.01f ? HudTarget.Headshot : HudTarget.Enemy;
	}

	void Draw( HudWeapon weapon, WeaponHud hud, bool left, bool unit, bool drawGrenades = true )
	{
		if ( hud is null ) return;
		foreach ( var w in hud.Widgets )
		{
			if ( !w.Visible( weapon.Zoom, left, _target ) ) continue;
			if ( w.IsReach && !w.VisibleReach( _reachFlags ) ) continue;
			var grenade = w.Grenade;
			// Sandbox owns the ammo display for both hands. Keep the scope's own
			// markings and meters, which are anchored to the crosshair (plus Reach TopCenter/BottomLeft meters).
			if ( unit )
			{
				if ( weapon.Zoom < 0 )
				{
					var allowGrenade = grenade >= 0 && drawGrenades;
					var allowMeter = w.IsReach && w.Anchor == HudAnchor.TopCenter;
					if ( !allowGrenade && !allowMeter ) continue;
				}
				else if ( w.Anchor != HudAnchor.Center ) continue;
			}
			else
			{
				var allowCrosshair = w.Anchor == HudAnchor.Crosshair && !_hidesReticle;
				var allowMeter = w.IsReach && w.Anchor == HudAnchor.BottomLeft;
				if ( !allowCrosshair && !allowMeter ) continue;
			}
			if ( w.Input == HudInput.GrenadeSelected && grenade != weapon.SelectedGrenade ) continue;
			if ( w.Input == HudInput.Charge && weapon.Charge <= 0 ) continue;

			var anchor = AnchorPosition( w.Anchor, grenade );
			var count = grenade >= 0 ? weapon.GrenadeCount( grenade ) : 0;
			var low = w.Input switch
			{
				HudInput.Loaded => weapon.Loaded <= hud.LowAmmo,
				HudInput.Battery => (1 - weapon.Age) * 100 <= hud.LowBattery,
				HudInput.Heat => weapon.Overheated,
				_ => false
			};
			var color = low ? Warning : Highlight;
			if ( grenade >= 0 && grenade != weapon.SelectedGrenade ) color = color.WithAlpha( count > 0 ? 0.7f : 0.3f );
			if ( w.Sprite is null )
			{
				var at = anchor + new Vector2( w.X, w.Y ) * _scale;
				if ( w.ZoomLabel > 0 )
				{
					Number( w.ZoomLabel, at - new Vector2( w.ZoomLabel >= 10 ? 26 : 19, 0 ) * _scale, color );
					var stroke = new Rect( at.x - 13 * _scale, at.y - _scale, 14 * _scale, 2 * _scale );
					_quads.Add( new( null, stroke, color, false, 45 ) );
					_quads.Add( new( null, stroke, color, false, -45 ) );
				}
				else if ( grenade >= 0 ) Number( count, at, color );
				continue;
			}

			_activeNow.Add( w );
			var flashing = w.IsReach && w.IsReachFlashing( _reachFlags );
			if ( !_activeSince.TryGetValue( w, out var activeAt ) || (_wasFlashing.TryGetValue( w, out var prevFlash ) && prevFlash != flashing) )
				_activeSince[w] = activeAt = RealTime.Now;
			_wasFlashing[w] = flashing;
			var activeMs = (RealTime.Now - activeAt) * 1000f;

			// Evaluate active (or Reach flash) .chad animation (position, rotation, scale, color, alpha, flash scalar, texture UV).
			var animPx = 0f;
			var animPy = 0f;
			var yawRad = 0f;
			var animSx = 1f;
			var animSy = 1f;
			var animAlpha = 1f;
			var animFlash = 0f;
			uint? animColor = null;
			(float Su, float Sv, float Tu, float Tv)? animTex = null;
			var activeAnim = flashing ? w.FlashAnim : w.ActiveAnim;
			if ( activeAnim is { } anim )
			{
				var inputKind = anim.InputSlot == 2 ? w.Input2 : w.Input;
				var inputVal = inputKind switch
				{
					HudInput.Charge => Math.Clamp( weapon.Charge, 0f, 1f ),
					HudInput.Heat => Math.Clamp( Math.Max( weapon.Heat, weapon.Charge ), 0f, 1f ),
					HudInput.Battery => Math.Clamp( 1f - weapon.Age, 0f, 1f ),
					HudInput.Pitch => Math.Clamp( 0.5f - weapon.Eye.pitch / 180f, 0f, 1f ),
					HudInput.Yaw => w.IsReach ? WeaponHud.ReachYawInput( weapon.Eye.yaw, Gen3SceneUpkeep.LocalNorth( Scene ) ) : ((weapon.Eye.yaw % 360f) + 360f) % 360f / 360f,
					HudInput.WeaponError or HudInput.WeaponError2 => weapon.ErrorRad,
					HudInput.UnitHealth => _reachHealth * 255f,
					HudInput.UnitShield => _reachShield * 255f,
					HudInput.BoostEnergy => _reachBoostEnergy,
					HudInput.EquipmentEnergy => _reachAbilityEnergy * 255f,
					HudInput.RemoteDetonate => weapon.RemoteDetonate,
					_ => w.IsReach ? 0f : 1f,
				};
				var timeMs = anim.SampleTimeMs( inputVal, activeMs );
				(animPx, animPy) = anim.SamplePosition( timeMs );
				yawRad = anim.SampleRotation( timeMs );
				(animSx, animSy) = anim.SampleScale( timeMs );
				animAlpha = Math.Clamp( anim.SampleAlpha( timeMs ), 0f, 1f );
				animFlash = anim.SampleFlash( timeMs );
				animColor = anim.SampleColor( timeMs );
				animTex = anim.SampleTexture( timeMs );
			}
			if ( animAlpha <= 0.001f ) continue;

			var highRes = w.Shader == HudShader.Simple ? HighResScope( w.Sprite ) : null;
			Texture page;
			if ( highRes is not null )
			{
				page = highRes;
			}
			else if ( w.Shader == HudShader.Simple )
			{
				// The simple shader moves colours A and B towards colour D by scalar A (the laser's charge triangle whitens as it charges).
				var towardD = w.ScalarIsInput( 0 ) ? MathF.Round( InputValue( w.ScalarInput( 0 ), weapon ) * 16f ) / 16f
					: w.ScalarIsFlash( 0 ) ? MathF.Round( Math.Clamp( animFlash, 0f, 1f ) * 16f ) / 16f
					: Math.Clamp( w.CustomScalar( 0 ), 0f, 1f );
				var baseA = animColor is { } ovA ? QuantizeRgb( ovA ) : ResolvedColor( w, w.ColorInputA );
				var cA = LerpRgb( baseA, ResolvedColor( w, w.ColorInputD ), towardD );
				var cB = LerpRgb( ResolvedColor( w, w.ColorInputB ), ResolvedColor( w, w.ColorInputD ), towardD );
				page = Page( new PageKey( w.Sprite.Bitmap, w.Sprite.Image, PageMode.Simple, cA, cB, ResolvedColor( w, w.ColorInputC ) ) );
			}
			else
			{
				var pageMode = w.Shader == HudShader.Crosshair ? PageMode.Alpha
					: w.Shader == HudShader.Meter && !w.IsReach ? PageMode.MeterBlue
					: PageMode.Raw;
				page = Page( new PageKey( w.Sprite.Bitmap, w.Sprite.Image, pageMode ) );
			}
			if ( page is null ) continue;
			// Only the sight and its charge indicator cover a fixed angle. Scope
			// masks and rulers stay in HUD coordinates at every zoom level.
			var scale = w.Shader == HudShader.Crosshair || w.Input == HudInput.Charge ? _reticleScale : _scale;
			var effect = default( HaloHudRenderer.QuadEffect );
			if ( w.Shader == HudShader.Crosshair )
			{
				// The crosshair shader draws the bitmap's alpha in the palette's normal colour, or its enemy colour on a target.
				color = GammaColor( ResolvedColor( w, _target == HudTarget.Normal ? w.ColorInputA : w.ColorInputB ) );
				_reticle = true;
			}
			else if ( w.Shader == HudShader.Gradient )
			{
				// Scalar E is the meter's full value: an input spans 0 to it, a custom scalar is in its units.
				var full = w.CustomScalar( 4 ) > 0 ? w.CustomScalar( 4 ) : 1f;
				float Along( int output ) => w.ScalarIsInput( output ) ? InputValue( w.ScalarInput( output ), weapon ) : w.CustomScalar( output ) / full;
				float Plain( int output ) => w.ScalarIsInput( output ) ? InputValue( w.ScalarInput( output ), weapon ) : w.CustomScalar( output );
				var d = LinearRgb( ResolvedColor( w, w.ColorInputC ) );
				if ( w.IsReach ) d.w = 1f;
				effect = new()
				{
					Kind = HaloHudRenderer.QuadKind.Gradient,
					A = new Vector4( Along( 0 ), Along( 1 ), Plain( 2 ), Plain( 3 ) ),
					B = LinearRgb( ResolvedColor( w, w.ColorInputA ) ),
					C = LinearRgb( ResolvedColor( w, w.ColorInputB ) ),
					D = d,
					E = LinearRgb( ResolvedColor( w, w.ColorInputD ) )
				};
				color = Color.White;
			}
			else if ( w.Shader == HudShader.SingleColorMeter )
			{
				var val = w.ScalarIsInput( 0 ) ? InputValue( w.ScalarInput( 0 ), weapon ) : w.CustomScalar( 0 );
				var unlitAlpha = w.CustomScalar( 3 );
				var baseColor = LinearRgb( ResolvedColor( w, w.ColorInputA ) );
				effect = new()
				{
					Kind = HaloHudRenderer.QuadKind.Gradient,
					A = new Vector4( Math.Clamp( val, 0f, 1f ), 0f, 1f, unlitAlpha ),
					B = baseColor,
					C = baseColor,
					D = Vector4.Zero,
					E = baseColor,
				};
				color = Color.White;
			}
			else if ( w.Shader == HudShader.ShieldMeter && w.IsReach )
			{
				var valA = Math.Clamp( InputValue( w.ScalarInput( 0 ), weapon ), 0f, 1f );
				var valB = Math.Clamp( InputValue( w.ScalarInput( 1 ), weapon ), 0f, 1f );
				if ( valB <= 0f ) valA = valB = -0.001f;
				var sC = Math.Clamp( w.CustomScalar( 2 ), 0f, 1f );
				var sD = Math.Clamp( w.CustomScalar( 3 ), 0f, 1f );
				var sE = Math.Clamp( w.ScalarIsFlash( 4 ) ? animFlash : w.CustomScalar( 4 ), 0f, 1f );
				var unlitRgb = Vector4.Lerp( LinearRgb( ResolvedColor( w, w.ColorInputD ) ), LinearRgb( ResolvedColor( w, w.ColorInputE ) ), sE );
				var unlitA = Math.Clamp( sD + (1f - sD) * sE, 0f, 1f );
				effect = new()
				{
					Kind = HaloHudRenderer.QuadKind.ShieldMeter,
					A = new Vector4( valA, valB, sC, unlitA ),
					B = LinearRgb( animColor ?? ResolvedColor( w, w.ColorInputA ) ),
					C = LinearRgb( ResolvedColor( w, w.ColorInputB ) ),
					D = LinearRgb( ResolvedColor( w, w.ColorInputC ) ),
					E = unlitRgb,
				};
				color = Color.White;
			}
			else if ( w.Shader == HudShader.Meter && w.IsReach )
			{
				// Reach chud_meter: lit = lerp(ColorB, ColorA, map.g) at sC alpha where map.b < sA / sE, else lerp(ColorC, ColorD, sB) at lerp(sD, sC, sB) alpha.
				var sE = w.CustomScalar( 4 ) >= 0.0001f ? w.CustomScalar( 4 ) : 255f;
				var sA = w.ScalarIsInput( 0 ) ? ReachRawInput( w.ScalarInput( 0 ), weapon ) : w.CustomScalar( 0 );
				var frac = Math.Clamp( sA / sE, 0f, 1f );
				var sB = Math.Clamp( w.ScalarIsFlash( 1 ) ? animFlash : w.CustomScalar( 1 ), 0f, 1f );
				var sC = Math.Clamp( w.CustomScalar( 2 ), 0f, 1f );
				var sD = Math.Clamp( w.CustomScalar( 3 ), 0f, 1f );
				var litA = sC;
				var unlitA = Math.Clamp( sD + (sC - sD) * sB, 0f, 1f );
				var colA = LinearRgb( animColor ?? ResolvedColor( w, w.ColorInputA ) );
				var colB = LinearRgb( ResolvedColor( w, w.ColorInputB ) );
				var unlitRgb = Vector4.Lerp( LinearRgb( ResolvedColor( w, w.ColorInputC ) ), LinearRgb( ResolvedColor( w, w.ColorInputD ) ), sB );
				var threshold = frac <= 0f ? -0.001f : frac - 0.0005f;
				effect = new()
				{
					Kind = HaloHudRenderer.QuadKind.Gradient,
					A = new Vector4( litA > 0.001f ? threshold : -0.001f, 0f, 1f, litA > 0.001f ? unlitA / litA : 1f ),
					B = colB,
					C = colA,
					D = new Vector4( 0f, 0f, 0f, 1f ),
					E = unlitRgb,
				};
				color = Color.White.WithAlpha( litA > 0.001f ? litA : unlitA );
			}
			else if ( w.Shader == HudShader.Meter )
			{
				int threshold = Math.Max( 0, weapon.Loaded ) + 1;
				effect = new()
				{
					Kind = HaloHudRenderer.QuadKind.Meter,
					A = new Vector4( threshold, threshold, 0, 0 ),
					B = new Vector4( 120, 215, 255, 255 ),
					C = new Vector4( 185, 235, 255, 255 ),
					E = new Vector4( 25, 60, 95, 255 )
				};
				if ( low ) effect.B = effect.C = new Vector4( 255, 61, 38, 255 );
				color = Color.White;
			}
			else
			{
				// chud_simple colours are already baked into the page; keep only alpha modulation (e.g. unselected grenades).
				color = grenade >= 0 && grenade != weapon.SelectedGrenade
					? Color.White.WithAlpha( count > 0 ? 0.7f : 0.3f )
					: Color.White;
				if ( grenade < 0 && unit && !w.Extend && w.Anchor is HudAnchor.Crosshair or HudAnchor.Center ) _reticle = true;
			}

			if ( animAlpha < 0.999f ) color = color.WithAlpha( color.a * animAlpha );

			var s = w.Sprite;
			var u0 = highRes is not null ? 0f : s.Left;
			var v0 = highRes is not null ? 0f : s.Top;
			var uSpan = highRes is not null ? 1f : s.Right - s.Left;
			var vSpan = highRes is not null ? 1f : s.Bottom - s.Top;
			if ( animTex is { } tex )
				(u0, v0, uSpan, vSpan) = WeaponHud.ApplyTextureTransform( u0, v0, u0 + uSpan, v0 + vSpan, tex.Su, tex.Sv, tex.Tu, tex.Tv, w.Wrap, w.IsReach );
			var region = new Rect( u0 * page.Width, v0 * page.Height, uSpan * page.Width, vSpan * page.Height );
			if ( effect.Kind == HaloHudRenderer.QuadKind.Gradient )
			{
				effect.B.w = u0;
				effect.C.w = uSpan;
			}
			var width = s.Width * w.ScaleX * animSx * scale;
			var height = s.Height * w.ScaleY * animSy * scale;
			var offset = new Vector2( (w.X + animPx) * scale, (w.Y + animPy) * scale );
			var cos = MathF.Cos( yawRad );
			var sin = MathF.Sin( yawRad );
			var yawDeg = yawRad * (180f / MathF.PI);

			// Exact chud_simple.vtsh placement: mirror (v - pivot) BEFORE adding offset, and rotate around widget pivot (OriginX, OriginY).
			for ( var i = 0; i < (w.MirrorX ? 2 : 1); i++ )
				for ( var j = 0; j < (w.MirrorY ? 2 : 1); j++ )
				{
					var dx = i == 0 ? 1 : -1;
					var dy = j == 0 ? 1 : -1;
					var rw = width * dx;
					var rh = height * dy;
					var localCx = -0.5f * w.OriginX * rw;
					var localCy = -0.5f * w.OriginY * rh;
					var centerX = anchor.x + offset.x + localCx * cos - localCy * sin;
					var centerY = anchor.y + offset.y + localCx * sin + localCy * cos;
					var rect = new Rect( centerX - rw * 0.5f, centerY - rh * 0.5f, rw, rh );
					if ( w.Wrap && yawRad == 0f && (u0 + uSpan > 1f || v0 + vSpan > 1f) )
						AddWrapped( page, rect, u0, v0, uSpan, vSpan, color, w.Additive, effect );
					else
						_quads.Add( new( page, rect, color, w.Additive, yawDeg ) { Region = region, Effect = effect } );
					if ( w.Extend ) Extend( page, rect, region, dx, dy, color );
				}
		}
	}

	// HaloHudRenderer's sampler clamps UVs; split scrolling wrapped rulers when their span crosses 1.0.
	void AddWrapped( Texture page, Rect rect, float u0, float v0, float uSpan, float vSpan, Color color, bool additive, HaloHudRenderer.QuadEffect effect )
	{
		Span<(float U, float Span, float Frac0, float Frac1)> uParts = stackalloc (float, float, float, float)[2];
		int uCount;
		if ( u0 + uSpan > 1f && uSpan > 1e-5f )
		{
			var first = 1f - u0;
			var split = first / uSpan;
			uParts[0] = (u0, first, 0f, split);
			uParts[1] = (0f, uSpan - first, split, 1f);
			uCount = 2;
		}
		else
		{
			uParts[0] = (u0, uSpan, 0f, 1f);
			uCount = 1;
		}

		Span<(float V, float Span, float Frac0, float Frac1)> vParts = stackalloc (float, float, float, float)[2];
		int vCount;
		if ( v0 + vSpan > 1f && vSpan > 1e-5f )
		{
			var first = 1f - v0;
			var split = first / vSpan;
			vParts[0] = (v0, first, 0f, split);
			vParts[1] = (0f, vSpan - first, split, 1f);
			vCount = 2;
		}
		else
		{
			vParts[0] = (v0, vSpan, 0f, 1f);
			vCount = 1;
		}

		for ( var ui = 0; ui < uCount; ui++ )
			for ( var vi = 0; vi < vCount; vi++ )
			{
				var u = uParts[ui];
				var v = vParts[vi];
				if ( u.Span <= 1e-5f || v.Span <= 1e-5f ) continue;
				var subRect = new Rect(
					rect.Left + rect.Width * u.Frac0,
					rect.Top + rect.Height * v.Frac0,
					rect.Width * (u.Frac1 - u.Frac0),
					rect.Height * (v.Frac1 - v.Frac0) );
				var subRegion = new Rect( u.U * page.Width, v.V * page.Height, u.Span * page.Width, v.Span * page.Height );
				_quads.Add( new( page, subRect, color, additive, 0 ) { Region = subRegion, Effect = effect } );
			}
	}

	// Scope masks describe one quadrant. Continue the outside row and column to
	// the viewport edges so the tint covers even very wide screens.
	void Extend( Texture texture, Rect r, Rect uv, int dx, int dy, Color color )
	{
		var x = r.Left + r.Width;
		var y = r.Top + r.Height;
		var width = (dx > 0 ? _screen.x : 0) - x;
		var height = (dy > 0 ? _screen.y : 0) - y;
		if ( width * dx > 0 )
			_quads.Add( new( texture, new Rect( x, r.Top, width, r.Height ), color, false, 0 )
				{ Region = new Rect( uv.Right - 1, uv.Top, 1, uv.Height ) } );
		if ( height * dy > 0 )
			_quads.Add( new( texture, new Rect( r.Left, y, r.Width, height ), color, false, 0 )
				{ Region = new Rect( uv.Left, uv.Bottom - 1, uv.Width, 1 ) } );
		if ( width * dx > 0 && height * dy > 0 )
			_quads.Add( new( texture, new Rect( x, y, width, height ), color, false, 0 )
				{ Region = new Rect( uv.Right - 1, uv.Bottom - 1, 1, 1 ) } );
	}

	// Use the mounted BR counter digits until the game font is available.
	void Number( int value, Vector2 at, Color color )
	{
		if ( _data.Digits is null || value < 0 ) return;
		var step = 14 * _scale;
		var divisor = value >= 100 ? 100 : value >= 10 ? 10 : 1;
		var x = at.x - (divisor == 100 ? step : divisor == 10 ? step * 0.5f : 0);
		for ( ; divisor > 0; divisor /= 10, x += step )
		{
			var digit = Page( new PageKey( _data.Digits, value / divisor % 10, PageMode.Digits ) );
			if ( digit is null ) continue;
			_quads.Add( new( digit, new Rect( x - step, at.y - step, step * 2, step * 2 ), color, false, 0 )
				{ Region = new Rect( 0, 0, digit.Width, digit.Height ) } );
		}
	}

	Texture HighResScope( HudSprite sprite )
	{
		var path = sprite?.Bitmap?.Path;
		if ( string.IsNullOrEmpty( path ) ) return null;
		var key = (path, sprite.Sequence);
		if ( _highResScopes.TryGetValue( key, out var cached ) ) return cached;
		if ( _scopeSource is null || _scopeGame != GameIdent )
		{
			_scopeGame = GameIdent;
			_scopeSource = Gen3Mount.Find( GameIdent ) is { } scopeMount ? HighResScopes.LoadFromMcc( scopeMount.MccDirectory, scopeMount.Profile.HighResScopes ) : HighResScopes.LoadFromMcc( null );
		}
		Texture texture = null;
		if ( _scopeSource.TryGet( path, sprite.Sequence, out var pixels ) )
		{
			try
			{
				texture = Texture.Create( pixels.Width, pixels.Height, ImageFormat.RGBA8888 ).WithData( pixels.Rgba ).Finish();
			}
			catch ( Exception e ) { Log.Warning( $"Halo 3 HUD: couldn't build high-res scope {path}#{sprite.Sequence}: {e.Message}" ); }
		}
		return _highResScopes[key] = texture is { IsError: false, Width: > 0, Height: > 0 } ? texture : null;
	}

	Vector2 AnchorPosition( HudAnchor anchor, int grenade )
	{
		if ( grenade >= 0 ) return new Vector2( 64 + grenade * 68, 42 ) * _scale;
		return anchor switch
		{
			HudAnchor.TopCenter => new Vector2( _screen.x * 0.5f, 29f * _scale ),
			HudAnchor.BottomLeft => new Vector2( 32f * _scale, _screen.y - 29f * _scale ),
			_ => _screen * 0.5f,
		};
	}

	uint ResolvedColor( WeaponHud.Widget w, int output ) =>
		_data.ResolveColor( output, w.CustomColorA, w.CustomColorB, w.CustomColorC, w.CustomColorD, _elite ) & 0x00FFFFFFu;

	// The 0 to 1 value of a widget input.
	float InputValue( HudInput input, HudWeapon weapon ) => (int)input switch
	{
		1 => 1f,
		(int)HudInput.Charge => Math.Clamp( weapon.Charge, 0f, 1f ),
		(int)HudInput.Heat => Math.Clamp( Math.Max( weapon.Heat, weapon.Charge ), 0f, 1f ),
		(int)HudInput.Battery => Math.Clamp( 1f - weapon.Age, 0f, 1f ),
		(int)HudInput.RemoteDetonate => weapon.RemoteDetonate,
		(int)HudInput.UnitHealth => _reachHealth,
		(int)HudInput.UnitShield => Math.Clamp( _reachShield, 0f, 1f ),
		(int)HudInput.UnitShieldTrailing => Math.Clamp( _reachShieldTrailing, 0f, 1f ),
		(int)HudInput.Overshield1 => Math.Clamp( _reachShield - 1f, 0f, 1f ),
		(int)HudInput.Overshield2 => Math.Clamp( _reachShield - 2f, 0f, 1f ),
		(int)HudInput.Overshield3 => Math.Clamp( _reachShield - 3f, 0f, 1f ),
		(int)HudInput.Overshield1Trailing => Math.Clamp( _reachShieldTrailing - 1f, 0f, 1f ),
		(int)HudInput.Overshield2Trailing => Math.Clamp( _reachShieldTrailing - 2f, 0f, 1f ),
		(int)HudInput.Overshield3Trailing => Math.Clamp( _reachShieldTrailing - 3f, 0f, 1f ),
		(int)HudInput.BoostEnergy => _reachBoostEnergy,
		(int)HudInput.EquipmentEnergy => _reachAbilityEnergy,
		_ => 0f,
	};

	// Reach external inputs in their native shader scale (boost and charge are 0..1, equipment/health/heat are 0..255, battery is 0..100, ammo is rounds).
	float ReachRawInput( HudInput input, HudWeapon weapon ) => input switch
	{
		HudInput.BoostEnergy => _reachBoostEnergy,
		HudInput.EquipmentEnergy => _reachAbilityEnergy * 255f,
		HudInput.UnitHealth => _reachHealth * 255f,
		HudInput.Heat => Math.Clamp( Math.Max( weapon.Heat, weapon.Charge ), 0f, 1f ) * 255f,
		HudInput.Battery => Math.Clamp( 1f - weapon.Age, 0f, 1f ) * 100f,
		HudInput.Charge => Math.Clamp( weapon.Charge, 0f, 1f ),
		HudInput.Loaded => weapon.Loaded > 0 ? weapon.Loaded + 0.5f : 0f,
		_ => InputValue( input, weapon ) * 255f,
	};

	static uint QuantizeRgb( uint argb ) => argb & 0x00F0F0F0u;

	static uint LerpRgb( uint from, uint to, float t )
	{
		if ( t <= 0 || from == to ) return from;
		var (fr, fg, fb) = UnpackLinearRgb( from );
		var (tr, tg, tb) = UnpackLinearRgb( to );
		static uint Byte( float v ) => (uint)Math.Clamp( (int)MathF.Round( v * 255f ), 0, 255 );
		return Byte( fr + (tr - fr) * t ) << 16 | Byte( fg + (tg - fg) * t ) << 8 | Byte( fb + (tb - fb) * t );
	}

	static Vector4 LinearRgb( uint argb )
	{
		var (r, g, b) = UnpackLinearRgb( argb );
		return new Vector4( r, g, b, 0 );
	}

	// The shaders output the square root of their colour.
	static Color GammaColor( uint argb )
	{
		var (r, g, b) = UnpackLinearRgb( argb );
		return new Color( MathF.Sqrt( r ), MathF.Sqrt( g ), MathF.Sqrt( b ) );
	}

	static (float R, float G, float B) UnpackLinearRgb( uint argb ) =>
		(((argb >> 16) & 0xFF) * (1f / 255f), ((argb >> 8) & 0xFF) * (1f / 255f), (argb & 0xFF) * (1f / 255f));

	static byte Gamma2Byte( float v ) =>
		(byte)Math.Clamp( (int)MathF.Round( MathF.Sqrt( MathF.Max( 0f, v ) ) * 255f ), 0, 255 );

	Texture Page( PageKey key )
	{
		if ( _textures.TryGetValue( key, out var page ) ) return page;
		try
		{
			if ( key.Mode == PageMode.Raw ) page = Gen3Textures.Load( key.Tag, key.Image );
			else
			{
				var pixels = BitmapPixels.Read( BitmapTag.ImagesOf( key.Tag )[key.Image] );
				var bytes = new byte[pixels.Width * pixels.Height * 4];
				BitmapDecoder.ToRgba8888( pixels.Format, pixels.Levels[0][0].Span, bytes, pixels.Width, pixels.Height );
				if ( key.Mode == PageMode.Simple )
				{
					// Exact chud_simple.pixl channel evaluation:
					// rgb = sqrt(lerp(colorB, colorA, tex.g) + colorC * tex.b), alpha = tex.a.
					var (ar, ag, ab) = UnpackLinearRgb( key.ColorA );
					var (br, bg, bb) = UnpackLinearRgb( key.ColorB );
					var (cr, cg, cb) = UnpackLinearRgb( key.ColorC );
					for ( var i = 0; i < bytes.Length; i += 4 )
					{
						var g = bytes[i + 1] * (1f / 255f);
						var b = bytes[i + 2] * (1f / 255f);
						bytes[i] = Gamma2Byte( br + (ar - br) * g + cr * b );
						bytes[i + 1] = Gamma2Byte( bg + (ag - bg) * g + cg * b );
						bytes[i + 2] = Gamma2Byte( bb + (ab - bb) * g + cb * b );
					}
				}
				else
				{
					// The shared HUD meter shader tests the red channel, so MeterBlue copies the round index there from blue.
					for ( var i = 0; i < bytes.Length; i += 4 )
					{
						if ( key.Mode == PageMode.Digits )
						{
							bytes[i + 3] = (byte)Math.Min( 255, bytes[i + 2] * 2 );
							bytes[i] = bytes[i + 1] = bytes[i + 2] = 255;
						}
						else if ( key.Mode == PageMode.Alpha )
						{
							bytes[i] = bytes[i + 1] = bytes[i + 2] = 255;
						}
						else
						{
							bytes[i] = bytes[i + 2];
						}
					}
				}
				page = Texture.Create( pixels.Width, pixels.Height, ImageFormat.RGBA8888 ).WithData( bytes ).Finish();
			}
		}
		catch ( Exception e ) { Log.Warning( $"Halo 3 HUD: couldn't load {key.Tag}: {e.Message}" ); }
		return _textures[key] = page is { IsError: false, Width: > 0, Height: > 0 } ? page : null;
	}

	void ReleaseTextures()
	{
		foreach ( var pair in _textures )
			if ( pair.Key.Mode != PageMode.Raw ) pair.Value?.Dispose();
		_textures.Clear();
		foreach ( var texture in _highResScopes.Values )
			texture?.Dispose();
		_highResScopes.Clear();
		_scopeSource = null;
		_scopeGame = null;
	}

	protected override void OnDisabled() => _renderer?.Clear();
	protected override void OnDestroy() => ReleaseTextures();
}
