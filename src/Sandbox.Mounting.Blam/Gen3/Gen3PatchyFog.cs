using Blam.Gen3;
using ReachPatchyFog = Blam.Gen3.Tags.ReachPatchyFog;

namespace Sandbox.Mounting.Blam.Gen3;

// Halo 3's patchy fog: 8 view-aligned noise sheets spaced by the sky atmosphere's distance between sheets, sliding toward the camera as it moves (a sheet passing the near plane comes back at the far end with a new identity, faded across so nothing pops), each sheet's noise shifted by the camera's sideways motion and turns times its depth so it stays put in the world, and moved by the wind.
// Drawn as one full-screen quad (halo3_patchy_fog.shader) sorted among the transparent things the sort distance ahead of the camera, as MCC adds it to its transparent list.
// The setting is the camera cluster's (MCC blends the settings of the clusters near the camera by portal distance; its multiplayer maps with one palette entry use the camera cluster's alone).
// Reach steps the same sheets from its atmosphere globals with its own damped follow and draws them with its fogg's density and tints (reach_patchy_fog.shader, docs/reach/exposure-patchy-fog.md).
sealed class Gen3PatchyFog
{
	public const string ShaderPath = "shaders/halo3_patchy_fog.shader";
	public const string ReachShaderPath = "shaders/reach_patchy_fog.shader";
	const int Identities = 100;

	static readonly string[] TransformAttributes =
	[
		"Halo3PatchyTransform0", "Halo3PatchyTransform1", "Halo3PatchyTransform2", "Halo3PatchyTransform3",
		"Halo3PatchyTransform4", "Halo3PatchyTransform5", "Halo3PatchyTransform6", "Halo3PatchyTransform7",
	];

	readonly SceneCustomObject _object;
	readonly Material _material;
	readonly object _lock = new();

	// skya header: noise bitmap (bindless index), texture repeat, distance between sheets, depth fade factor, transparent sort distance (world units).
	readonly int _noise;
	// The noise texture, held so its bindless index stays its own.
	Texture NoiseTexture { get; init; }
	// MCC reads the noise through an sRGB view (patchy_fog_generic), which our upload leaves to the shader.
	bool NoiseSrgb { get; init; }
	readonly float _repeat;
	readonly float _spacing;
	readonly float _depthFade;
	readonly float _sortDistance;

	// Per-view sheet state, stepped at most once per frame for each view.
	readonly PerView<ViewState> _views;
	readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
	Gen3Atmosphere _setting;
	readonly bool _reach;
	ReachPatchyFog _reachSetting;
	float _near = 0.1f;

	sealed class ViewState
	{
		public readonly RenderAttributes Attributes = new();
		public readonly Vertex[] Quad = new Vertex[6];
		public readonly float[] U = new float[Identities];
		public readonly float[] V = new float[Identities];
		public readonly Vector4[] Transforms = new Vector4[8];
		public Vector3 LastPosition;
		public Rotation LastRotation;
		public bool Started;
		public float Offset;
		public int Index;
		public float Roll;
		public double LastTime;
	}

	Gen3PatchyFog( SceneWorld world, int noise, float repeat, float spacing, float depthFade, float sortDistance, bool reach )
	{
		_reach = reach;
		_noise = noise;
		_repeat = repeat;
		_spacing = spacing;
		_depthFade = depthFade;
		_sortDistance = sortDistance;
		_views = new PerView<ViewState>( static () => new ViewState(), 50 * spacing );
		_material = reach ? Material.Create( "haloreach/patchy_fog.vmat", ReachShaderPath ) : Material.Create( "halo3/patchy_fog.vmat", ShaderPath );
		_object = new SceneCustomObject( world ) { RenderOverride = _ => Render() };
		_object.Flags.IsOpaque = false;
		_object.Flags.IsTranslucent = true;
		_object.Flags.CastShadows = false;
		_object.RenderingEnabled = false;
	}

	// The scenario sky atmosphere's patchy fog (Reach: its atmosphere globals'), or null when it has no bitmap.
	public static Gen3PatchyFog For( CacheFile cache, SceneWorld world )
	{
		var reach = cache.Game.Look == Gen3Look.Reach;
		if ( (reach ? global::Blam.Gen3.Tags.AtmosphereFogTag.PatchySheets( cache ) : global::Blam.Gen3.Tags.SkyAtmosphereTag.PatchyFog( cache )) is not { } fog )
			return null;
		var bitmap = fog.Bitmap;
		if ( bitmap is null || bitmap.Data.IsNull || fog.DistanceBetweenSheets <= 0 )
			return null;
		var texture = Gen3Mount.Of( cache ) is { } mount ? Texture.Load( mount.TexturePath( bitmap.Path ) ) : null;
		if ( texture is null || texture.IsError )
			return null;
		// sRGB noise reads through the texture's sRGB view where it has one, else the shader decodes it.
		var srgb = Gen3Textures.IsSrgb( bitmap );
		var view = srgb && Borealis.HasSrgbView( texture );
		return new Gen3PatchyFog( world, texture.Index + (view ? 1 : 0), fog.TextureRepeatRate, fog.DistanceBetweenSheets, fog.DepthFadeFactor, fog.TransparentSortDistance > 0 ? fog.TransparentSortDistance : 100, reach ) { NoiseTexture = texture, NoiseSrgb = srgb && !view };
	}

	// The camera cluster's setting (null or not patchy: none) and the scene camera, a fallback for where the fog sorts until a view has drawn it.
	public void Update( CameraComponent camera, Gen3Atmosphere setting, float seconds ) =>
		Keep( camera, setting is { PatchyFog: true } ? setting : null, null );

	// Reach's: the camera cluster's fogg patchy fog, drawn while its density is above 0.001 and the nearest sheets' height falloff leaves something to see from the camera's height.
	public void Update( CameraComponent camera, ReachPatchyFog setting, float seconds )
	{
		var visible = setting is { Density: > 0.001f } && camera.IsValid();
		if ( visible )
		{
			var span = setting.HalfHeight - setting.FullHeight;
			var falloff = MathF.Abs( span ) < 1e-4f ? 10000 : MathF.Log( 2 ) / span;
			var above = camera.WorldPosition.z / Halo3Mount.WorldScale - 8 * _spacing - setting.FullHeight;
			visible = MathF.Exp( -MathF.Max( 0, above ) * falloff ) >= 1e-4f;
		}
		Keep( camera, null, visible ? setting : null );
	}

	void Keep( CameraComponent camera, Gen3Atmosphere setting, ReachPatchyFog reachSetting )
	{
		var on = (_reach ? reachSetting is not null : setting is not null) && camera.IsValid() && _material is not null;
		lock ( _lock )
		{
			_setting = on ? setting : null;
			_reachSetting = on ? reachSetting : null;
			if ( on )
				_near = camera.ZNear / Halo3Mount.WorldScale;
		}
		if ( !on )
		{
			_object.RenderingEnabled = false;
			return;
		}

		// Sorted the sort distance ahead of the view that last stepped it, in a box reaching back over the eye so a view turned away still draws it (and so moves it along).
		var scale = Halo3Mount.WorldScale;
		Vector3 eye;
		Vector3 forward;
		lock ( _lock )
		{
			if ( _views.Latest is { Started: true } latest )
			{
				eye = latest.LastPosition * scale;
				forward = latest.LastRotation.Forward;
			}
			else
			{
				eye = camera.WorldPosition;
				forward = camera.WorldRotation.Forward;
			}
		}
		var reach = _sortDistance * scale;
		_object.Bounds = BBox.FromPositionAndSize( eye + forward * reach, reach * 2 + scale );
		_object.RenderingEnabled = true;
	}

	// Steps one view's sheets for the current frame and updates its attributes and quad.
	void Step( ViewState state, Gen3Atmosphere setting, ReachPatchyFog reachSetting, Vector3 position, Rotation rotation )
	{
		var scale = Halo3Mount.WorldScale;
		var near = _near;
		var s = _spacing;
		var now = _clock.Elapsed.TotalSeconds;
		var seconds = state.Started ? (float)Math.Clamp( now - state.LastTime, 0, 0.1 ) : 0;
		state.LastTime = now;
		if ( !state.Started )
		{
			state.Started = true;
			state.LastPosition = position;
			state.LastRotation = rotation;
			state.Offset = near;
		}

		// The camera's move (less the wind's) along its axes, and its turns (yaw left, pitch up, roll) in last frame's frame.
		var wind = reachSetting is { } r ? new Vector3( r.Wind.X, r.Wind.Y, r.Wind.Z ) : setting.Wind;
		var move = position - state.LastPosition - wind * seconds;
		var forward = rotation.Forward;
		var up = rotation.Up;
		var right = forward.Cross( up );
		float along = move.Dot( forward ), across = move.Dot( right ), lift = move.Dot( up );
		var lastForward = state.LastRotation.Forward;
		var lastLeft = state.LastRotation.Left;
		var lastUp = state.LastRotation.Up;
		var yaw = MathF.Atan2( forward.Dot( lastLeft ), forward.Dot( lastForward ) );
		var pitch = MathF.Asin( Math.Clamp( forward.Dot( lastUp ), -1, 1 ) );
		var roll = MathF.Atan2( up.Dot( lastLeft ), up.Dot( lastUp ) );
		state.LastPosition = position;
		state.LastRotation = rotation;

		// Teleports restart the sheets instead of smearing the noise across the jump.
		if ( move.Length > 50 * s )
		{
			along = across = lift = 0;
			yaw = pitch = roll = 0;
		}

		state.Offset -= along;
		if ( state.Offset < near )
		{
			var k = (int)MathF.Ceiling( (near - state.Offset) / s - 1e-6f );
			state.Offset += k * s;
			state.Index += k;
		}
		else if ( state.Offset > near + s )
		{
			var k = (int)MathF.Floor( (state.Offset - near) / s + 1e-6f );
			state.Offset -= k * s;
			state.Index -= k;
		}
		state.Index = ((state.Index % Identities) + Identities) % Identities;
		// The texture turns against the camera's roll (its basis rotates the screen's axes into the texture's), so the dust holds still as the view rolls, as when turning while looking up.
		state.Roll += roll;
		var t = Math.Clamp( (state.Offset - near) / s, 0, 1 );

		var (sin, cos) = MathF.SinCos( state.Roll );
		var repeat = _repeat / (MathF.PI * 2);
		var tanX = MathF.Tan( Graphics.FieldOfView.DegreeToRadian() / 2 );
		var viewport = Graphics.Viewport;
		var aspect = viewport.Height > 0 ? viewport.Width / viewport.Height : 16f / 9;
		var tanY = tanX / aspect;
		// Reach's sheets follow the camera's sideways move, lift, yaw and pitch only part of the way.
		var (followAcross, followLift, followYaw, followPitch) = _reach ? (0.7f, 0.85f, 0.87f, 0.94f) : (1f, 1f, 1f, 1f);
		for ( var i = 0; i < 8; i++ )
		{
			var depth = state.Offset + i * s;
			var id = (state.Index + i) % Identities;
			var a = followAcross * across - followYaw * yaw * depth;
			// Turning left brings what was left of centre (less u) to the centre, looking up what was above it (more v).
			var b = followLift * lift + followPitch * pitch * depth;
			state.U[id] += (cos * a - sin * b) / s;
			state.V[id] += (sin * a + cos * b) / s;
			var sx = repeat * MathF.Atan( tanX ) * depth / s;
			var sy = repeat * MathF.Atan( tanY ) * depth / s;
			var c = (77 * id) % 100;
			state.Transforms[i] = new Vector4( repeat * state.U[id] + 0.1f * (c % 10), repeat * state.V[id] + 0.1f * (c / 10), sx, sy );
		}

		var attributes = state.Attributes;
		attributes.Set( "Halo3PatchyNoise", (float)_noise );
		attributes.Set( "Halo3PatchyNoiseSrgb", NoiseSrgb ? 1f : 0f );
		for ( var i = 0; i < 8; i++ )
			attributes.Set( TransformAttributes[i], state.Transforms[i] );
		attributes.Set( "Halo3PatchyDepths0", new Vector4( state.Offset, state.Offset + s, state.Offset + 2 * s, state.Offset + 3 * s ) );
		attributes.Set( "Halo3PatchyDepths1", new Vector4( state.Offset + 4 * s, state.Offset + 5 * s, state.Offset + 6 * s, state.Offset + 7 * s ) );
		attributes.Set( "Halo3PatchyBasis", new Vector4( cos, sin, -sin, cos ) );
		attributes.Set( "Halo3PatchyFogScale", 1 / scale );
		if ( reachSetting is not null )
			SetReach( attributes, reachSetting, position.z, t, tanX, tanY );
		else
			SetHalo3( attributes, setting, t, s );

		// A quad a world unit ahead covering the view (with margin: the shader works from the pixel).
		var eye = Graphics.CameraPosition;
		var centre = eye + forward * scale;
		var half2 = scale * 1.5f;
		var x = rotation.Right * (tanX * half2);
		var y = up * (tanY * half2);
		var c0 = new Vertex { Position = centre - x + y, Color = Color32.White };
		var c1 = new Vertex { Position = centre - x - y, Color = Color32.White };
		var c2 = new Vertex { Position = centre + x - y, Color = Color32.White };
		var c3 = new Vertex { Position = centre + x + y, Color = Color32.White };
		state.Quad[0] = c0;
		state.Quad[1] = c1;
		state.Quad[2] = c2;
		state.Quad[3] = c0;
		state.Quad[4] = c2;
		state.Quad[5] = c3;
	}

	void SetHalo3( RenderAttributes attributes, Gen3Atmosphere setting, float t, float s )
	{
		var density = setting.SheetDensity;
		var full = setting.FullIntensityHeight;
		var half = setting.HalfIntensityHeight;
		var beta = new Vector3( setting.Rayleigh.x + setting.Mie.x, setting.Rayleigh.y + setting.Mie.y, setting.Rayleigh.z + setting.Mie.z );
		var sunColor = new Vector3( beta.x > 1e-4f ? setting.SunColor.x / beta.x : 0, beta.y > 1e-4f ? setting.SunColor.y / beta.y : 0, beta.z > 1e-4f ? setting.SunColor.z / beta.z : 0 );
		attributes.Set( "Halo3PatchyFades0", new Vector4( t, 1, 1, 1 ) * density );
		attributes.Set( "Halo3PatchyFades1", new Vector4( 1, 1, 1, 1 - t ) * density );
		attributes.Set( "Halo3PatchyAttenuation", new Vector4( full + setting.SeaLevel, MathF.Abs( half - full ) < 1e-6f ? 10000 : MathF.Log( 2 ) / (half - full), _depthFade, s ) );
		attributes.Set( "Halo3PatchySun", new Vector3( setting.Sun.x, setting.Sun.y, setting.Sun.z ) );
		attributes.Set( "Halo3PatchySunColor", sunColor );
		attributes.Set( "Halo3PatchyMieTheta", new Vector3( setting.MieTheta.x, setting.MieTheta.y, setting.MieTheta.z ) );
		attributes.Set( "Halo3PatchyMie", new Vector2( setting.Mie.x, setting.Mie.w ) );
	}

	// Reach's sheet constants: the near and far sheets' fades, the height fade (a slope of -0.5^(1/4) per full-to-half span from full intensity at the full height, squared twice in the shader), depth fade, density, tints and the view's tangents for its lens warp.
	void SetReach( RenderAttributes attributes, ReachPatchyFog setting, float eyeZ, float t, float tanX, float tanY )
	{
		var span = setting.HalfHeight - setting.FullHeight;
		var slope = MathF.Abs( span ) > 1e-4f ? -MathF.Sqrt( MathF.Sqrt( 0.5f ) ) / span : 0;
		attributes.Set( "Halo3PatchyFades0", new Vector4( t, 1, 1, 1 ) );
		attributes.Set( "Halo3PatchyFades1", new Vector4( 1, 1, 1, 1 - t ) );
		attributes.Set( "ReachPatchyFade", new Vector4( slope, 1 + (eyeZ - setting.FullHeight) * slope, _depthFade, setting.Density ) );
		attributes.Set( "ReachPatchyTint", new Vector3( setting.Tint.X, setting.Tint.Y, setting.Tint.Z ) );
		attributes.Set( "ReachPatchyInnerTint", new Vector3( setting.InnerTint.X, setting.InnerTint.Y, setting.InnerTint.Z ) );
		attributes.Set( "ReachPatchyLens", new Vector2( tanX, tanY ) );
	}

	void Render()
	{
		if ( _material is null )
			return;
		lock ( _lock )
		{
			var setting = _setting;
			var reachSetting = _reachSetting;
			if ( setting is null && reachSetting is null )
				return;
			var position = Graphics.CameraPosition / Halo3Mount.WorldScale;
			var rotation = Graphics.CameraRotation;
			var state = _views.Get( position, rotation.Forward, Graphics.Viewport.Size, out var stepNow );
			if ( stepNow )
				Step( state, setting, reachSetting, position, rotation );
			// Read by bindless index, so no material asks for its mips.
			NoiseTexture?.MarkUsed( 65535 );
			Graphics.Draw( state.Quad.AsSpan(), 6, _material, state.Attributes );
		}
	}

	public void Delete()
	{
		_object?.Delete();
		lock ( _lock )
			_views.Clear();
	}
}
