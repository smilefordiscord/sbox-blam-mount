using Blam.Halo3;
using Blam.Halo3.Tags;
using Halo.UI;
using Halo2.Combat;
using HaloWeapons;
using Sandbox.Mounting.Blam.Halo3;
using HudAnchor = Blam.Halo3.Tags.HudAnchor;
using AutoAim = Halo2.Combat.AutoAim;

namespace Halo3.UI;

[Title( "Halo 3 Weapon HUD" ), Icon( "my_location" )]
public sealed class Halo3WeaponHud : Component
{
	// ui/chud/globals gives the fullscreen Spartan HUD a 1280 x 720 canvas.
	const float ReferenceHeight = 720;

	// Halo 3's original 70 degree observer FOV becomes 43.5 degrees vertical
	// after the 4:3 conversion and render scale (docs/halo3/live_tools.md).
	static readonly float AuthoredHalfFovTan = MathF.Tan( 0.785f * MathF.Atan( 0.75f * MathF.Tan( 35f.DegreeToRadian() ) ) );

	static float ReticleFactor()
	{
		var scale = Math.Clamp( HaloWeaponHud.CrosshairScale, 0.25f, 3f );
		var vertical = HaloWeapon.VerticalFieldOfView;
		return vertical <= 1 ? scale : scale * AuthoredHalfFovTan / MathF.Tan( vertical.DegreeToRadian() * 0.5f );
	}

	static RealTimeSince _drew = 100;
	public static bool DrawsCrosshair => _drew < 0.5f;

	public static void Ensure( Scene scene )
	{
		if ( scene is null || scene.GetAllComponents<Halo3WeaponHud>().Any() ) return;
		var go = scene.CreateObject();
		go.Name = "halo 3 weapon hud";
		go.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved | GameObjectFlags.Hidden;
		go.AddComponent<Halo3WeaponHud>();
	}

	enum PageMode { Raw, MeterBlue, GradientU, Digits }

	readonly List<HaloHudRenderer.Quad> _quads = new();
	readonly Dictionary<(TagEntry, int, PageMode), Texture> _textures = new();
	HaloHudRenderer _renderer;
	WeaponHudData _data;
	Vector2 _screen;
	float _scale, _reticleScale;
	bool _reticle;
	HudTarget _target;
	string _lastError;

	static readonly Color Highlight = new( 0.55f, 0.88f, 1, 0.95f );
	static readonly Color Warning = new( 1, 0.23f, 0.16f );

	protected override void OnPreRender()
	{
		var player = PlayerController.FindLocalPlayer();
		var weapon = player?.GetComponent<BaseInventoryComponent>()?.ActiveItem as Halo3Weapon;
		var combat = Halo3Mount.Current?.Combat;
		var camera = Scene.Camera;
		if ( combat is null || weapon?.Tag is null || player.Health <= 0 || !camera.IsValid() ||
			camera.RenderExcludeTags.Has( "ui" ) || (!weapon.IsSupportWeapon && HaloSandboxWeapon.SeenFromOutside( weapon.Owner?.Controller, Scene )) )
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
			_screen = Screen.Size;
			_scale = _screen.y / ReferenceHeight;
			_reticleScale = _scale * ReticleFactor();
			_reticle = false;
			_target = HudTarget.Normal;
			var width = combat.Spartan?.AutoaimWidth ?? 0;
			if ( AutoAim.GetParameters( weapon.Tag, weapon.ZoomLevel, out var parameters ) &&
				AutoAim.Search( Halo2Unit.For( player.GameObject ), parameters, weapon.EyePosition, weapon.EyeAngles.Forward, out var target, width ) &&
				target.AutoaimLevel >= 1 )
			{
				_target = target.Point.Distance( target.Unit.Head ) <= HaloUnits.ToInches( width ) + 0.01f ? HudTarget.Headshot : HudTarget.Enemy;
				if ( weapon.ChargeLevel >= 1 && weapon.Tag.WeaponType == "plasma pistol" ) _target = HudTarget.PlasmaTrack;
			}

			var binoculars = weapon.ZoomLevel >= 0 && weapon.Tag.MagnificationLevels == 0;
			if ( !binoculars )
			{
				Draw( weapon, _data.Get( weapon.Tag.HudInterface ), false, false );
				if ( !_reticle && weapon.DualWielding && weapon.LeftWeapon is { Tag: not null } left )
					Draw( left, _data.Get( left.Tag.HudInterface ), true, false );
			}
			if ( binoculars || (weapon.ZoomLevel < 0 && !weapon.DualWielding && !weapon.IsSupportWeapon && HaloGrenades.Throwable) )
				Draw( weapon, _data.Get( "ui/chud/spartan.chdt" ), false, true );

			_renderer ??= Components.GetOrCreate<HaloHudRenderer>();
			if ( _renderer.Submit( camera, _quads ) && _reticle ) _drew = 0;
		}
		catch ( Exception e )
		{
			_renderer?.Clear();
			if ( e.Message != _lastError ) Log.Warning( $"Halo 3 HUD: {e.Message}" );
			_lastError = e.Message;
		}
	}

	void Draw( Halo3Weapon weapon, WeaponHud hud, bool left, bool unit )
	{
		if ( hud is null ) return;
		foreach ( var w in hud.Widgets )
		{
			if ( !w.Visible( weapon.ZoomLevel, left, _target ) ) continue;
			var grenade = w.Grenade;
			// Sandbox owns the ammo display for both hands. Keep the scope's own
			// markings and meters, which are anchored to the crosshair.
			if ( unit && (weapon.ZoomLevel < 0 ? grenade < 0 : w.Anchor != HudAnchor.Center) ) continue;
			if ( !unit && w.Anchor != HudAnchor.Crosshair ) continue;
			if ( w.Input == HudInput.GrenadeSelected && grenade != weapon.SelectedGrenade ) continue;
			if ( w.Input == HudInput.Charge && weapon.ChargeLevel <= 0 ) continue;

			var anchor = grenade >= 0 ? new Vector2( 64 + grenade * 68, 42 ) * _scale : _screen * 0.5f;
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

			var meter = w.Shader is HudShader.Meter or HudShader.Gradient;
			var pageMode = w.Shader == HudShader.Gradient ? PageMode.GradientU
				: w.Shader == HudShader.Meter ? PageMode.MeterBlue
				: PageMode.Raw;
			var page = Page( w.Sprite.Bitmap, w.Sprite.Image, pageMode );
			if ( page is null ) continue;
			// Only the sight and its charge indicator cover a fixed angle. Scope
			// masks and rulers stay in HUD coordinates at every zoom level.
			var scale = w.Shader == HudShader.Crosshair || w.Input == HudInput.Charge ? _reticleScale : _scale;
			var effect = default( HaloHudRenderer.QuadEffect );
			if ( w.Shader == HudShader.Crosshair )
			{
				color = _target == HudTarget.Normal ? Highlight : Warning;
				_reticle = true;
			}
			else if ( meter )
			{
				var amount = w.Input switch
				{
					HudInput.Heat => Math.Max( weapon.Heat, weapon.ChargeLevel ),
					HudInput.Battery => 1 - weapon.Age,
					_ => (float)weapon.Loaded / Math.Max( 1, (int)(weapon.Tag.Magazine( 0 )?.RoundsLoadedMaximum ?? 1) )
				};
				int threshold = w.Shader == HudShader.Meter ? Math.Max( 0, weapon.Loaded ) + 1 : (int)(Math.Clamp( amount, 0, 1 ) * 256);
				effect = new()
				{
					Kind = HaloHudRenderer.QuadKind.Meter,
					A = new Vector4( threshold, threshold, 0, 0 ),
					B = new Vector4( 120, 215, 255, 255 ),
					C = w.Input == HudInput.Heat ? new Vector4( 255, 80, 50, 255 ) : new Vector4( 185, 235, 255, 255 ),
					E = new Vector4( 25, 60, 95, 255 )
				};
				if ( low ) effect.B = effect.C = new Vector4( 255, 61, 38, 255 );
				color = Color.White;
			}
			else if ( grenade < 0 )
			{
				// chud_simple channel C tinting (e.g. sniper_rifle v_rulers uses HUD primary cyan color index 16).
				color = w.ColorInputC == 16 ? Highlight : Color.White;
				if ( unit && !w.Extend ) _reticle = true;
			}

			// Evaluate active .chad animation (rotation, scale, alpha, texture UV transform).
			var yawRad = 0f;
			var animSx = 1f;
			var animSy = 1f;
			var animAlpha = 1f;
			(float Su, float Sv, float Tu, float Tv)? animTex = null;
			if ( w.ActiveAnim is { } anim )
			{
				var inputKind = anim.InputSlot == 2 ? w.Input2 : w.Input;
				var inputVal = inputKind switch
				{
					HudInput.Charge => Math.Clamp( weapon.ChargeLevel, 0f, 1f ),
					HudInput.Heat => Math.Clamp( Math.Max( weapon.Heat, weapon.ChargeLevel ), 0f, 1f ),
					HudInput.Battery => Math.Clamp( 1f - weapon.Age, 0f, 1f ),
					HudInput.Pitch => Math.Clamp( 0.5f - weapon.EyeAngles.pitch / 180f, 0f, 1f ),
					HudInput.Yaw => ((weapon.EyeAngles.yaw % 360f) + 360f) % 360f / 360f,
					_ => 1f,
				};
				var timeMs = anim.SampleTimeMs( inputVal );
				yawRad = anim.SampleRotation( timeMs );
				(animSx, animSy) = anim.SampleScale( timeMs );
				animAlpha = Math.Clamp( anim.SampleAlpha( timeMs ), 0f, 1f );
				animTex = anim.SampleTexture( timeMs );
			}
			if ( animAlpha < 0.999f ) color = color.WithAlpha( color.a * animAlpha );

			var s = w.Sprite;
			var u0 = s.Left;
			var v0 = s.Top;
			var uSpan = s.Right - s.Left;
			var vSpan = s.Bottom - s.Top;
			if ( animTex is { } tex )
			{
				var su = tex.Su != 0 ? tex.Su : 1f;
				var sv = tex.Sv != 0 ? tex.Sv : 1f;
				u0 = u0 + uSpan * tex.Tu;
				v0 = v0 + vSpan * tex.Tv;
				uSpan *= su;
				vSpan *= sv;
				if ( w.Wrap )
				{
					u0 -= MathF.Floor( u0 );
					v0 -= MathF.Floor( v0 );
				}
			}
			var region = new Rect( u0 * page.Width, v0 * page.Height, uSpan * page.Width, vSpan * page.Height );
			var width = s.Width * w.ScaleX * animSx * scale;
			var height = s.Height * w.ScaleY * animSy * scale;
			var offset = new Vector2( w.X * scale, w.Y * scale );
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
					_quads.Add( new( page, rect, color, false, yawDeg ) { Region = region, Effect = effect } );
					if ( w.Extend ) Extend( page, rect, region, dx, dy );
				}
		}
	}

	// Scope masks describe one quadrant. Continue the outside row and column to
	// the viewport edges so the tint covers even very wide screens.
	void Extend( Texture texture, Rect r, Rect uv, int dx, int dy )
	{
		var x = r.Left + r.Width;
		var y = r.Top + r.Height;
		var width = (dx > 0 ? _screen.x : 0) - x;
		var height = (dy > 0 ? _screen.y : 0) - y;
		if ( width * dx > 0 )
			_quads.Add( new( texture, new Rect( x, r.Top, width, r.Height ), Color.White, false, 0 )
				{ Region = new Rect( uv.Right - 1, uv.Top, 1, uv.Height ) } );
		if ( height * dy > 0 )
			_quads.Add( new( texture, new Rect( r.Left, y, r.Width, height ), Color.White, false, 0 )
				{ Region = new Rect( uv.Left, uv.Bottom - 1, uv.Width, 1 ) } );
		if ( width * dx > 0 && height * dy > 0 )
			_quads.Add( new( texture, new Rect( x, y, width, height ), Color.White, false, 0 )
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
			var digit = Page( _data.Digits, value / divisor % 10, PageMode.Digits );
			if ( digit is null ) continue;
			_quads.Add( new( digit, new Rect( x - step, at.y - step, step * 2, step * 2 ), color, false, 0 )
				{ Region = new Rect( 0, 0, digit.Width, digit.Height ) } );
		}
	}

	Texture Page( TagEntry tag, int image, PageMode mode )
	{
		var key = (tag, image, mode);
		if ( _textures.TryGetValue( key, out var page ) ) return page;
		try
		{
			if ( mode == PageMode.Raw ) page = Halo3Textures.Load( tag, image );
			else
			{
				// Shared HUD meter shader tests the red channel:
				// - MeterBlue (Shader 1): copy blue channel (round index) into red.
				// - GradientU (Shader 4, chud_meter_gradient): write horizontal UV u*255 into red so bars fill bottom->top after -90 deg rotation.
				var pixels = BitmapPixels.Read( BitmapTag.ImagesOf( tag )[image] );
				var bytes = new byte[pixels.Width * pixels.Height * 4];
				BitmapDecoder.ToRgba8888( pixels.Format, pixels.Levels[0][0].Span, bytes, pixels.Width, pixels.Height );
				var w = pixels.Width;
				var denom = Math.Max( 1, w - 1 );
				for ( int i = 0, px = 0; i < bytes.Length; i += 4, px++ )
				{
					if ( mode == PageMode.Digits )
					{
						bytes[i + 3] = (byte)Math.Min( 255, bytes[i + 2] * 2 );
						bytes[i] = bytes[i + 1] = bytes[i + 2] = 255;
					}
					else if ( mode == PageMode.GradientU )
					{
						bytes[i] = (byte)((px % w) * 255 / denom);
					}
					else
					{
						bytes[i] = bytes[i + 2];
					}
				}
				page = Texture.Create( pixels.Width, pixels.Height, ImageFormat.RGBA8888 ).WithData( bytes ).Finish();
			}
		}
		catch ( Exception e ) { Log.Warning( $"Halo 3 HUD: couldn't load {tag}: {e.Message}" ); }
		return _textures[key] = page is { IsError: false, Width: > 0, Height: > 0 } ? page : null;
	}

	void ReleaseTextures()
	{
		foreach ( var pair in _textures )
			if ( pair.Key.Item3 != PageMode.Raw ) pair.Value?.Dispose();
		_textures.Clear();
	}

	protected override void OnDisabled() => _renderer?.Clear();
	protected override void OnDestroy() => ReleaseTextures();
}
