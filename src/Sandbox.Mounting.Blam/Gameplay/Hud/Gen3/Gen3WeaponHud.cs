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
	public static bool DrawsCrosshair => _drew < 0.5f;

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
	HudTarget _target;
	string _lastError;

	// When each drawn widget became active, for its time animation.
	readonly Dictionary<WeaponHud.Widget, float> _activeSince = new( ReferenceEqualityComparer.Instance );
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
		// A held weapon's HUD comes from its own game; a seat of another game's vehicle then draws nothing of its own.
		if ( (weapon?.GameIdent ?? rider?.Game) is { } game )
			GameIdent = game;
		if ( rider is not null && weapon is not null && !string.Equals( rider.Game, GameIdent, StringComparison.OrdinalIgnoreCase ) )
			rider = null;
		var mount = Gen3Mount.Find( GameIdent );
		var combat = mount?.Combat;
		if ( combat is null || (weapon is null && rider is null) || player.Health <= 0 || !camera.IsValid() || camera.RenderExcludeTags.Has( "ui" )
			|| ReachArmorAbilityController.HidesReticule( player ) )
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

			if ( weapon is not null )
			{
				var held = HudWeapon.Of( weapon );
				_target = weapon.IsLocked && weapon.Tag.TargetTracking is [{ AcquireTime: > 0 }, ..]
					? HudTarget.PlasmaTrack
					: Target( combat, player, weapon.Tag, weapon.ZoomLevel, weapon.EyePosition, weapon.EyeAngles.Forward, weapon.ChargeLevel >= 1 && weapon.Tag.WeaponType == "plasma pistol" );
				var binoculars = weapon.ZoomLevel >= 0 && weapon.Tag.MagnificationLevels == 0;
				if ( !binoculars )
				{
					Draw( held, _data.Get( weapon.Tag.HudInterface ), false, false );
					if ( !_reticle && weapon.DualWielding && weapon.LeftWeapon is { Tag: not null } left )
						Draw( HudWeapon.Of( left ), _data.Get( left.Tag.HudInterface ), true, false );
				}
				if ( binoculars || (weapon.ZoomLevel < 0 && !weapon.DualWielding && !weapon.IsSupportWeapon && HaloGrenades.Throwable) )
					Draw( held, _data.Get( _data.UnitHud ), false, true );
			}

			_inactive.Clear();
			foreach ( var widget in _activeSince.Keys )
				if ( !_activeNow.Contains( widget ) ) _inactive.Add( widget );
			foreach ( var widget in _inactive ) _activeSince.Remove( widget );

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

	// An enemy in full autoaim turns the reticle red, a headshot target in the autoaim width too, and the charged plasma pistol's tracking.
	static HudTarget Target( Gen3CombatData combat, PlayerController player, WeaponTag tag, int zoom, Vector3 eye, Vector3 forward, bool plasmaTrack )
	{
		var width = combat.Spartan?.AutoaimWidth ?? 0;
		if ( tag is null || !AutoAim.GetParameters( tag, zoom, out var parameters ) ||
			!AutoAim.Search( Halo2Unit.For( player.GameObject ), parameters, eye, forward, out var target, width ) || target.AutoaimLevel < 1 ) return HudTarget.Normal;
		if ( plasmaTrack ) return HudTarget.PlasmaTrack;
		return target.Point.Distance( target.Unit.Head ) <= HaloUnits.ToInches( width ) + 0.01f ? HudTarget.Headshot : HudTarget.Enemy;
	}

	void Draw( HudWeapon weapon, WeaponHud hud, bool left, bool unit )
	{
		if ( hud is null ) return;
		foreach ( var w in hud.Widgets )
		{
			if ( !w.Visible( weapon.Zoom, left, _target ) ) continue;
			var grenade = w.Grenade;
			// Sandbox owns the ammo display for both hands. Keep the scope's own
			// markings and meters, which are anchored to the crosshair.
			if ( unit && (weapon.Zoom < 0 ? grenade < 0 : w.Anchor != HudAnchor.Center) ) continue;
			if ( !unit && w.Anchor != HudAnchor.Crosshair ) continue;
			if ( w.Input == HudInput.GrenadeSelected && grenade != weapon.SelectedGrenade ) continue;
			if ( w.Input == HudInput.Charge && weapon.Charge <= 0 ) continue;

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

			_activeNow.Add( w );
			if ( !_activeSince.TryGetValue( w, out var activeAt ) ) _activeSince[w] = activeAt = RealTime.Now;
			var activeMs = (RealTime.Now - activeAt) * 1000f;

			var highRes = w.Shader == HudShader.Simple ? HighResScope( w.Sprite ) : null;
			Texture page;
			if ( highRes is not null )
			{
				page = highRes;
			}
			else if ( w.Shader == HudShader.Simple )
			{
				// The simple shader moves colours A and B towards colour D by scalar A (the laser's charge triangle whitens as it charges).
				var towardD = w.ScalarIsInput( 0 ) ? MathF.Round( InputValue( w.ScalarInput( 0 ), weapon ) * 16f ) / 16f : Math.Clamp( w.CustomScalar( 0 ), 0f, 1f );
				var cA = LerpRgb( ResolvedColor( w, w.ColorInputA ), ResolvedColor( w, w.ColorInputD ), towardD );
				var cB = LerpRgb( ResolvedColor( w, w.ColorInputB ), ResolvedColor( w, w.ColorInputD ), towardD );
				page = Page( new PageKey( w.Sprite.Bitmap, w.Sprite.Image, PageMode.Simple, cA, cB, ResolvedColor( w, w.ColorInputC ) ) );
			}
			else
			{
				var pageMode = w.Shader == HudShader.Crosshair ? PageMode.Alpha
					: w.Shader == HudShader.Meter ? PageMode.MeterBlue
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
			else if ( w.Shader == HudShader.Meter )
			{
				int threshold = w.IsReach && (w.Input != HudInput.Loaded || w.CustomScalar( 4 ) > 0)
					? (int)MathF.Round( Math.Clamp( InputValue( w.Input, weapon ), 0f, 1f ) * 255f ) + 1
					: Math.Max( 0, weapon.Loaded ) + 1;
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
				if ( grenade < 0 && unit && !w.Extend ) _reticle = true;
			}

			// Evaluate active .chad animation (position, rotation, scale, alpha, texture UV transform).
			var animPx = 0f;
			var animPy = 0f;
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
					HudInput.Charge => Math.Clamp( weapon.Charge, 0f, 1f ),
					HudInput.Heat => Math.Clamp( Math.Max( weapon.Heat, weapon.Charge ), 0f, 1f ),
					HudInput.Battery => Math.Clamp( 1f - weapon.Age, 0f, 1f ),
					HudInput.Pitch => Math.Clamp( 0.5f - weapon.Eye.pitch / 180f, 0f, 1f ),
					HudInput.Yaw => ((weapon.Eye.yaw % 360f) + 360f) % 360f / 360f,
					HudInput.WeaponError or HudInput.WeaponError2 => weapon.ErrorRad,
					HudInput.RemoteDetonate => weapon.RemoteDetonate,
					_ => w.IsReach ? 0f : 1f,
				};
				var timeMs = anim.SampleTimeMs( inputVal, activeMs );
				(animPx, animPy) = anim.SamplePosition( timeMs );
				yawRad = anim.SampleRotation( timeMs );
				(animSx, animSy) = anim.SampleScale( timeMs );
				animAlpha = Math.Clamp( anim.SampleAlpha( timeMs ), 0f, 1f );
				animTex = anim.SampleTexture( timeMs );
			}
			if ( animAlpha <= 0.001f ) continue;
			if ( animAlpha < 0.999f ) color = color.WithAlpha( color.a * animAlpha );

			var s = w.Sprite;
			var u0 = highRes is not null ? 0f : s.Left;
			var v0 = highRes is not null ? 0f : s.Top;
			var uSpan = highRes is not null ? 1f : s.Right - s.Left;
			var vSpan = highRes is not null ? 1f : s.Bottom - s.Top;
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
						AddWrapped( page, rect, u0, v0, uSpan, vSpan, color, effect );
					else
						_quads.Add( new( page, rect, color, false, yawDeg ) { Region = region, Effect = effect } );
					if ( w.Extend ) Extend( page, rect, region, dx, dy, color );
				}
		}
	}

	// HaloHudRenderer's sampler clamps UVs; split scrolling wrapped rulers when their span crosses 1.0.
	void AddWrapped( Texture page, Rect rect, float u0, float v0, float uSpan, float vSpan, Color color, HaloHudRenderer.QuadEffect effect )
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
				var subRect = new Rect(
					rect.Left + rect.Width * u.Frac0,
					rect.Top + rect.Height * v.Frac0,
					rect.Width * (u.Frac1 - u.Frac0),
					rect.Height * (v.Frac1 - v.Frac0) );
				var subRegion = new Rect( u.U * page.Width, v.V * page.Height, u.Span * page.Width, v.Span * page.Height );
				_quads.Add( new( page, subRect, color, false, 0 ) { Region = subRegion, Effect = effect } );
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

	uint ResolvedColor( WeaponHud.Widget w, int output ) =>
		_data.ResolveColor( output, w.CustomColorA, w.CustomColorB, w.CustomColorC, w.CustomColorD ) & 0x00FFFFFFu;

	// The 0 to 1 value of a widget input.
	static float InputValue( HudInput input, HudWeapon weapon ) => (int)input switch
	{
		1 => 1f,
		(int)HudInput.Charge => Math.Clamp( weapon.Charge, 0f, 1f ),
		(int)HudInput.Heat => Math.Clamp( Math.Max( weapon.Heat, weapon.Charge ), 0f, 1f ),
		(int)HudInput.Battery => Math.Clamp( 1f - weapon.Age, 0f, 1f ),
		(int)HudInput.RemoteDetonate => weapon.RemoteDetonate,
		_ => 0f,
	};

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
