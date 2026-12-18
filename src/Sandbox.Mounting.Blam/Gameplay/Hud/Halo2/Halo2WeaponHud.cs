using System.Runtime.CompilerServices;
using System.Text.Json;
using Halo2.Combat;
using Halo2.Data;
using HaloWeapons;
using HaloShared;

namespace Halo2.UI;

// Halo 2's own weapon HUD for the held Halo 2 weapon, from halo2sbox's HUD: the weapon HUD's widgets at the screen centre (crosshairs, red over an enemy, and scope masks) and the binoculars' mask; a vehicle rider's seat and gun HUDs (HavokRiderHud) likewise.
// Ammo and health stay on Sandbox's own HUD, as with the Halo CE weapons.
[Title( "Halo 2 Weapon HUD" ), Icon( "my_location" )]
public sealed class Halo2WeaponHud : Component {
	// MCC draws centre widgets at the window height over 960 pixels per unit, whatever the aspect ratio; the reticle bitmap draws at half that.
	const float ReferenceHeight = 960;
	const string ReticleBitmap = "ui/hud/bitmaps/new_hud/crosshairs/hud_reticles.bitm";

	// When the HUD last drew for the weapon, so Halo2Weapon keeps its plain crosshair hidden.
	static RealTimeSince _drew = 100;
	public static bool DrawsCrosshair => _drew < 0.5f;

	static readonly ConditionalWeakTable<Scene, Halo2WeaponHud> _byScene = new();

	// The scene's HUD, made the first time a Halo 2 weapon asks for it.
	public static void Ensure( Scene scene ) {
		if ( scene is null ) return;
		if ( _byScene.TryGetValue( scene, out var cached ) && cached.IsValid() ) return;
		var existing = scene.GetAllComponents<Halo2WeaponHud>().FirstOrDefault( h => h.IsValid() );
		if ( existing.IsValid() ) {
			_byScene.AddOrUpdate( scene, existing );
			return;
		}
		var go = scene.CreateObject();
		go.Name = "halo 2 weapon hud";
		go.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved | GameObjectFlags.Hidden;
		_byScene.AddOrUpdate( scene, go.AddComponent<Halo2WeaponHud>() );
	}

	readonly Halo2HudRenderer _renderer = new();
	readonly Dictionary<string, Texture> _textures = new();
	Vector2 _screen;
	float _crosshairScale, _fovFactor;
	string _lastError;

	// The values a HUD's widgets read, from the held weapon or a vehicle gun.
	readonly record struct HudWeapon( WeaponTag Tag, WeaponSlotState Slot, int Zoom, float Charge ) {
		public static HudWeapon Of( Halo2Weapon weapon ) => new( weapon.Tag, weapon.HandState( Hand.Right ), weapon.ZoomLevel, weapon.HandChargeLevel( Hand.Right ) );
		public static HudWeapon Of( HavokVehicle gun ) => new( gun.GunTag, gun.GunSlot, -1, 0 );
		public static HudWeapon Unarmed => new( null, default, -1, 0 );
	}

	protected override void OnPreRender() {
		var player = PlayerController.FindLocalPlayer();
		var weapon = player?.GetComponent<BaseInventoryComponent>()?.ActiveItem as Halo2Weapon;
		var hud = Halo2HudData.Current;
		var camera = Scene.Camera;
		// A passenger's weapon keeps its HUD in the seat's third person camera; a driver's or gunner's is put away.
		var seated = HavokRiderHud.For( player );
		if ( weapon?.Tag is null || (seated is null ? HaloSandboxWeapon.SeenFromOutside( weapon.Owner?.Controller, Scene ) : !seated.AllowsWeapons) ) weapon = null;
		var rider = seated is { IsHalo3: false } ? seated : null;
		if ( hud is null || (weapon is null && rider is null) || player.Health <= 0 || !camera.IsValid() || camera.RenderExcludeTags.Has( "ui" ) ) {
			_renderer.Clear();
			return;
		}

		try {
			_screen = Screen.Size;
			_crosshairScale = _screen.y / ReferenceHeight;
			_fovFactor = FovFactor();
			_renderer.Begin( _screen );

			if ( rider is not null ) {
				// The vehicle weapons' HUDs, then the seat's unit HUD with the gun's state; the reticles flash red on a target in the gun's autoaim along the view.
				if ( rider.Guns.Count == 0 ) BeginState( player, 0, HudWeapon.Unarmed, camera.WorldPosition, camera.WorldRotation.Forward );
				foreach ( var gun in rider.Guns ) {
					var state = HudWeapon.Of( gun );
					BeginState( player, 0, state, camera.WorldPosition, camera.WorldRotation.Forward );
					DrawHud( hud, hud.WeaponHud( gun.GunPath ), state, false );
				}
				DrawHud( hud, hud.Hud( rider.SeatHud ), null, false );
			}

			if ( weapon is not null ) {
				// Halo 2 draws the weapon's HUD, then the unit's.
				var held = HudWeapon.Of( weapon );
				BeginState( player, weapon.SelectedGrenade, held, weapon.EyePosition, weapon.EyeAngles.Forward );
				DrawHud( hud, hud.WeaponHud( weapon.WeaponTag ), held, false );
				DrawHud( hud, hud.Hud( hud.MultiplayerUnitHud ), null, true );
			}
			if ( _renderer.HasDraws ) _drew = 0;
			_renderer.Submit( camera );
		}
		catch ( Exception e ) {
			_renderer.Clear();
			if ( e.Message != _lastError ) {
				_lastError = e.Message;
				Log.Warning( $"Halo 2 HUD: {e.Message}" );
			}
		}
	}

	protected override void OnDisabled() => _renderer.Clear();

	protected override void OnDestroy() => _renderer.Dispose();

	// MCC's crosshairs cover a fixed angle of its default view; Sandbox's own field of view resizes them as the CE weapon HUD does.
	static float FovFactor() {
		var authored = 2 * MathF.Atan( MathF.Tan( 86f.DegreeToRadian() * 0.5f ) * (9f / 16f) ).RadianToDegree();
		var ours = HaloWeapon.VerticalFieldOfView;
		var scale = Math.Clamp( global::Halo.UI.HaloWeaponHud.CrosshairScale, 0.25f, 3f );
		if ( ours <= 1 ) return scale;
		return MathF.Tan( authored.DegreeToRadian() * 0.5f ) / MathF.Tan( ours.DegreeToRadian() * 0.5f ) * scale;
	}

	// The widgets at the crosshair; those at the screen's edges are the ammo, grenade, shield and sensor readouts Sandbox's HUD covers.
	static bool AtCrosshair( Halo2HudBitmapWidget widget ) => widget.Anchor is null or "center" or "crosshair" or "lock-on target";

	// A unit HUD (weapon null) reads no weapon; of the biped's, only the binoculars' mask draws, while a seat's draws whole.
	void DrawHud( Halo2HudData hud, Halo2HudDefinition definition, HudWeapon? weapon, bool biped ) {
		if ( definition is null ) return;
		foreach ( var widget in definition.BitmapWidgets ) {
			if ( !AtCrosshair( widget ) || widget.SpecialHudType is not (null or "" or "unspecial") ) continue;
			if ( biped && !widget.YesUnitFlags.Contains( "binoculars enabled" ) ) continue;
			if ( !Visible( widget, weapon ) ) continue;
			DrawBitmapWidget( hud, widget, WidgetInputs( widget, weapon ) );
		}
	}

	// state

	readonly HashSet<string> _unitFlags = new(), _extraFlags = new(), _gameFlags = new(), _weaponFlags = new();
	float _autoaim;

	void BeginState( PlayerController owner, int selectedGrenade, HudWeapon weapon, Vector3 eye, Vector3 forward ) {
		var grenades = HaloGrenades.For( owner );
		var frags = grenades?.Frags ?? 0;
		var plasmas = grenades?.Plasmas ?? 0;

		_unitFlags.Clear();
		_unitFlags.Add( "default" );
		_unitFlags.Add( frags + plasmas <= 0 ? "grenade type is none" : selectedGrenade == 1 ? "grenade type is plasma" : "grenade type is frag" );
		_unitFlags.Add( "unit is single wielding" );
		var zoom = weapon.Zoom;
		_unitFlags.Add( zoom switch { 0 => "unit is zoomed level 1", 1 => "unit is zoomed level 2", < 0 => "unit is unzoomed", _ => "unit is zoomed level 2" } );
		if ( CombatSim.Binoculars( weapon.Tag, zoom ) ) _unitFlags.Add( "binoculars enabled" );
		_unitFlags.Add( "motion sensor enabled" );
		_unitFlags.Add( "shield enabled" );

		// Everyone is an enemy in Sandbox; only an enemy in full autoaim turns the reticles red.
		_extraFlags.Clear();
		_autoaim = 0;
		var me = owner is null ? null : Halo2Unit.For( owner.GameObject );
		if ( me is not null && weapon.Tag is not null && Halo2.Combat.AutoAim.GetParameters( weapon.Tag, zoom, out var parameters )
			&& Halo2.Combat.AutoAim.Search( me, parameters, eye, forward, out var target ) && target.AutoaimLevel > 0 ) {
			_autoaim = target.AutoaimLevel;
			if ( _autoaim >= 1 ) {
				var width = HaloUnits.ToInches( HaloDataStore.SpartanBiped?.AutoaimWidth ?? 0 );
				if ( target.Point.Distance( target.Unit.Head ) <= width + 0.01f ) _extraFlags.Add( "autoaim headshot" );
				if ( weapon.Charge >= 1 ) _extraFlags.Add( "autoaim plasma" );
			}
		}

		_gameFlags.Clear();
		_gameFlags.Add( "free for all" );
		_gameFlags.Add( "user leading" );
		_gameFlags.Add( "other score invalid" );
		_gameFlags.Add( "untimed game" );
	}

	// Shown when any of its yes flags is set and none of its no flags.
	bool Visible( Halo2HudBitmapWidget widget, HudWeapon? weapon ) {
		_weaponFlags.Clear();
		if ( weapon is { } held ) {
			_weaponFlags.Add( "primary weapon" );
			var slot = held.Slot;
			if ( OutOfAmmo( held.Tag, slot ) ) _weaponFlags.Add( "out of ammo" );
			if ( widget.AgeCutoff > slot.Age ) _weaponFlags.Add( "age below cutoff" );
		}

		var yes = Any( widget.YesUnitFlags, _unitFlags ) || Any( widget.YesExtraFlags, _extraFlags )
			|| Any( widget.YesWeaponFlags, _weaponFlags ) || Any( widget.YesGameEngineStateFlags, _gameFlags );
		return yes && !Any( widget.NoUnitFlags, _unitFlags ) && !Any( widget.NoExtraFlags, _extraFlags )
			&& !Any( widget.NoWeaponFlags, _weaponFlags ) && !Any( widget.NoGameEngineStateFlags, _gameFlags );
	}

	// Out of rounds and reserve, or an energy weapon's battery is used up.
	static bool OutOfAmmo( WeaponTag tag, WeaponSlotState slot ) {
		var magazine = tag?.Magazine( 0 );
		var loadedMaximum = magazine?.RoundsLoadedMaximum ?? 0;
		var inventoryMaximum = magazine?.RoundsInventoryMaximum ?? 0;
		return (loadedMaximum != 0 && slot.Loaded == 0 && inventoryMaximum != 0 && slot.Reserve == 0) || slot.Age >= 1;
	}

	static bool Any( string[] flags, HashSet<string> set ) {
		foreach ( var flag in flags )
			if ( set.Contains( flag ) ) return true;
		return false;
	}

	float[] WidgetInputs( Halo2HudBitmapWidget widget, HudWeapon? weapon ) {
		var inputs = new float[4];
		for ( var i = 0; i < 4; i++ ) inputs[i] = InputValue( widget.Input( i ), weapon );
		return inputs;
	}

	static float GameSeconds => HaloTick.Count * HaloUnits.TickInterval;

	float InputValue( string name, HudWeapon? weapon ) {
		var slot = weapon?.Slot ?? default;
		var loadedMaximum = weapon?.Tag?.Magazine( 0 )?.RoundsLoadedMaximum ?? 0;
		return name switch {
			"one" => 1,
			"time" => GameSeconds,
			"global hud fade" => 1,
			"unit autoaimed" => _autoaim >= 1 ? 1 : 0,
			"weapon clip ammo" => slot.Loaded,
			"weapon total ammo" => slot.Reserve,
			"weapon clip ammo fraction" => loadedMaximum > 0 ? (float)slot.Loaded / loadedMaximum : 0,
			"weapon heat" => slot.Heat,
			"weapon battery" => weapon is null ? 0 : 100 - 100 * slot.Age,
			"weapon battery fraction" => weapon is null ? 0 : 1 - slot.Age,
			"weapon overheated" => slot.Overheated ? 1 : 0,
			"weapon time on overheat" => slot.Overheated ? GameSeconds : 0,
			_ => 0,
		};
	}

	// A named value a function reads: a widget input or the Elite flag; anything else is 1.
	static float Resolve( string name, float[] inputs ) => name switch {
		"hud_input1" => inputs[0],
		"hud_input2" => inputs[1],
		"hud_input3" => inputs[2],
		"hud_input4" => inputs[3],
		"hud_elite" => 0,
		_ => 1,
	};

	// drawing

	// The frame at its registration point, flipped, or stretched and mirrored into a full screen scope mask.
	void DrawBitmapWidget( Halo2HudData hud, Halo2HudBitmapWidget widget, float[] inputs ) {
		var shader = hud.Shader( widget.Shader );
		if ( TemplateOf( shader ) is not { } template ) return;
		var texture = Frame( hud, widget.Bitmap, widget.FullscreenSequenceIndex );
		if ( texture is null ) return;

		var constants = Constants( shader, template, inputs );
		var (scale, theta, effectOffset) = Effect( widget, inputs );
		var frame = new Vector2( (int)(texture.Width * scale.x), (int)(texture.Height * scale.y) );
		var s = _crosshairScale * (widget.Bitmap == ReticleBitmap ? 0.5f : 1) * (ScopeOverlay( widget ) ? 1 : _fovFactor);

		var mirrorX = widget.HasFlag( "scope mirror horizontally" );
		var mirrorY = widget.HasFlag( "scope mirror vertically" );

		// A full screen mask meets its mirror image at the crosshair; MCC uses the tag's registration point, whose 1.25 on the binoculars was laid out for Halo 2's lowered crosshair and leaves the mask a quarter frame high around MCC's centred one.
		// Other mirrored widgets (the beam rifle's zoomed heat and battery arcs) keep the tag's, their mirror image below them.
		var registration = widget.RegistrationPoint;
		if ( widget.HasFlag( "scope stretch" ) ) {
			if ( mirrorX ) registration.x = 1;
			if ( mirrorY ) registration.y = 1;
		}
		var center = new Vector2( MathF.Floor( _screen.x / 2 ), MathF.Floor( _screen.y / 2 ) );
		var position = center + s * (widget.Offset + effectOffset - registration * frame);
		Vector2 uv0 = Vector2.Zero, uv1 = Vector2.One;
		if ( widget.HasFlag( "flip horizontally" ) ) (uv0.x, uv1.x) = (uv1.x, uv0.x);
		if ( widget.HasFlag( "flip vertically" ) ) (uv0.y, uv1.y) = (uv1.y, uv0.y);

		// A stretched frame is ten frames wide, the image in its last tenth and its edge texels clamped outward.
		if ( widget.HasFlag( "scope stretch" ) ) {
			position -= 9 * frame * s;
			s *= 10;
			uv0 -= 9 * (uv1 - uv0);
		}

		var size = frame * s;
		_renderer.Quad( template, texture, constants, position, size, uv0, uv1, theta );
		if ( mirrorX ) _renderer.Quad( template, texture, constants, position + new Vector2( size.x, 0 ), size, new Vector2( uv1.x, uv0.y ), new Vector2( uv0.x, uv1.y ), theta );
		if ( mirrorY ) _renderer.Quad( template, texture, constants, position + new Vector2( 0, size.y ), size, new Vector2( uv0.x, uv1.y ), new Vector2( uv1.x, uv0.y ), theta );
		if ( mirrorX && mirrorY ) _renderer.Quad( template, texture, constants, position + size, size, uv1, uv0, theta );
	}

	// A scope mask and the widgets drawn only while zoomed (its crosshair lines, range ticks, magnification, zoomed ammo) are screen art laid out around the mask, so they keep Halo's scale; only reticles follow the field of view.
	static bool ScopeOverlay( Halo2HudBitmapWidget widget ) => widget.IsScope || Array.IndexOf( widget.NoUnitFlags, "unit is unzoomed" ) >= 0;

	// A widget's effect: scale, rotation in radians, and an offset in HUD units.
	static (Vector2 Scale, float Theta, Vector2 Offset) Effect( Halo2HudBitmapWidget widget, float[] inputs ) {
		var effect = widget.Effect?.FirstOrDefault();
		var scale = Vector2.One;
		var offset = Vector2.Zero;
		var theta = 0f;
		if ( effect?.Decoded is not { } f ) return (scale, theta, offset);

		if ( effect.HasFlag( "apply theta" ) && f.Theta is not null ) theta += f.Theta.Scalar( Resolve( effect.ThetaInput, inputs ) );
		if ( effect.HasFlag( "apply offset" ) )
			offset += new Vector2( f.HorizontalOffset?.Scalar( Resolve( effect.HorizontalOffsetInput, inputs ) ) ?? 0, f.VerticalOffset?.Scalar( Resolve( effect.VerticalOffsetInput, inputs ) ) ?? 0 );
		if ( effect.HasFlag( "apply scale" ) )
			scale *= new Vector2( f.HorizontalScale?.Scalar( Resolve( effect.HorizontalScaleInput, inputs ) ) ?? 1, f.VerticalScale?.Scalar( Resolve( effect.VerticalScaleInput, inputs ) ) ?? 1 );
		return (scale, theta, offset);
	}

	// A bitmap's sequence frame as the mount registers it: <bitmap>/<sequence>_0.vtex, or <bitmap>.vtex without sequences; Spartans use each sequence's first frame.
	Texture Frame( Halo2HudData hud, string bitmap, int sequence ) {
		if ( string.IsNullOrEmpty( bitmap ) || hud.Bitmap( bitmap ) is not { } tag ) return null;
		if ( tag.Sequences.Count > 0 && sequence >= tag.Sequences.Count ) return null;
		var path = HaloResources.TexturePath( tag.Sequences.Count == 0 ? bitmap : $"{bitmap[..bitmap.LastIndexOf( '.' )]}/{sequence}_0" );
		if ( _textures.TryGetValue( path, out var texture ) ) return texture;
		texture = Texture.Load( path, false );
		// Unmipped, as halo2_hud reads the full size image: a mip chain made the half size reticles draw from their half resolution level.
		texture = texture is { IsValid: true, Width: > 0 } ? texture : null;
		return _textures[path] = texture;
	}

	static Halo2HudRenderer.Template? TemplateOf( Halo2HudShader shader ) => shader?.Template switch {
		"hud\\widget_simple_flash" => Halo2HudRenderer.Template.SimpleFlash,
		"hud\\widget_simple_custom" => Halo2HudRenderer.Template.SimpleCustom,
		"hud\\widget_gradient_flash" => Halo2HudRenderer.Template.GradientFlash,
		"hud\\ammo_meter" or "hud\\widget_legacy_meter" or "hud\\widget_meter_custom" => Halo2HudRenderer.Template.Meter,
		"hud\\shield_test" => Halo2HudRenderer.Template.Shield,
		"hud\\dashlight_generic" => Halo2HudRenderer.Template.Dashlight,
		_ => null,
	};

	// The tag's constants, then their animations, then the engine's global fade.
	static Halo2HudConstants Constants( Halo2HudShader shader, Halo2HudRenderer.Template template, float[] inputs ) {
		var c = new Halo2HudConstants();
		var pass = shader.Passes.FirstOrDefault();
		if ( pass is null ) return c;

		foreach ( var (key, value) in pass.Constants ) {
			var (register, components) = Register( key );
			c[register] = Write( c[register], components, value.ValueKind == JsonValueKind.Array
				? value.EnumerateArray().Select( x => x.GetSingle() ).ToArray()
				: new[] { value.GetSingle() } );
		}

		foreach ( var animation in pass.Animations ) {
			var (register, components) = Register( animation.Target );
			var function = animation.Function;
			if ( function is null ) continue;
			var x = string.IsNullOrEmpty( animation.Input ) ? Time.Now / MathF.Max( animation.Period, 0.001f ) : Resolve( animation.Input, inputs );
			if ( string.IsNullOrEmpty( animation.Input ) && function.Type != "periodic" ) x -= MathF.Floor( x );
			var value = function.Colors is { Count: 2 } && components.Length == 3
				? function.Color( x ) is var rgb ? new[] { rgb.x, rgb.y, rgb.z } : null
				: new[] { function.Scalar( x ) };
			c[register] = Write( c[register], components, value );
		}

		switch ( template ) {
			case Halo2HudRenderer.Template.SimpleFlash: c.C2.w = 1; break;
			case Halo2HudRenderer.Template.SimpleCustom: c.C1 = new Vector4( 0, 0, 0, 1 ); break;
			case Halo2HudRenderer.Template.GradientFlash: c.C6.w = 1; break;
			case Halo2HudRenderer.Template.Meter: c.C8.w = 1; break;
			case Halo2HudRenderer.Template.Shield: c.C7.w = 1; break;
		}
		return c;
	}

	// "c2.xyz" is register 2, components "xyz".
	static (int Register, string Components) Register( string target ) {
		var dot = target.IndexOf( '.' );
		return (int.Parse( target[1..dot] ), target[(dot + 1)..]);
	}

	static Vector4 Write( Vector4 v, string components, float[] values ) {
		for ( var i = 0; i < components.Length && i < values.Length; i++ ) {
			switch ( components[i] ) {
				case 'x': v.x = values[i]; break;
				case 'y': v.y = values[i]; break;
				case 'z': v.z = values[i]; break;
				case 'w': v.w = values[i]; break;
			}
		}
		return v;
	}
}
