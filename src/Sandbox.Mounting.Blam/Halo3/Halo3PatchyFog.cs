using Blam.Halo3;

namespace Sandbox.Mounting.Blam.Halo3;

// Halo 3's patchy fog: 8 view-aligned noise sheets spaced by the sky atmosphere's distance between sheets, sliding toward the camera as it moves (a sheet passing the near plane comes back at the far end with a new identity, faded across so nothing pops), each sheet's noise shifted by the camera's sideways motion and turns times its depth so it stays put in the world, and moved by the wind.
// Drawn as one full-screen quad (halo3_patchy_fog.shader) sorted among the transparent things the sort distance ahead of the camera, as MCC adds it to its transparent list.
// The setting is the camera cluster's (MCC blends the settings of the clusters near the camera by portal distance; its multiplayer maps with one palette entry use the camera cluster's alone).
sealed class Halo3PatchyFog
{
	public const string ShaderPath = "shaders/halo3_patchy_fog.shader";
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
	Halo3Atmosphere _setting;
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

	Halo3PatchyFog( SceneWorld world, int noise, float repeat, float spacing, float depthFade, float sortDistance )
	{
		_noise = noise;
		_repeat = repeat;
		_spacing = spacing;
		_depthFade = depthFade;
		_sortDistance = sortDistance;
		_views = new PerView<ViewState>( static () => new ViewState(), 50 * spacing );
		_material = Material.Create( "halo3/patchy_fog.vmat", ShaderPath );
		_object = new SceneCustomObject( world ) { RenderOverride = _ => Render() };
		_object.Flags.IsOpaque = false;
		_object.Flags.IsTranslucent = true;
		_object.Flags.CastShadows = false;
		_object.RenderingEnabled = false;
	}

	// The scenario sky atmosphere's patchy fog (scnr +0x680 skya: +0x4 fog bitmap, +0x14 repeat, +0x18 sheet spacing, +0x1C depth fade, +0x2C sort distance), or null when it has no bitmap.
	public static Halo3PatchyFog For( CacheFile cache, SceneWorld world )
	{
		var skya = cache?.Scenario?.Data.Reference( 0x680 );
		if ( skya is null || skya.Data.IsNull )
			return null;
		var d = skya.Data;
		var bitmap = d.Reference( 0x04 );
		if ( bitmap is null || bitmap.Data.IsNull || d.F32( 0x18 ) <= 0 )
			return null;
		var texture = Texture.Load( Halo3Mount.TexturePath( bitmap.Path ) );
		if ( texture is null || texture.IsError )
			return null;
		// sRGB noise reads through the texture's sRGB view where it has one, else the shader decodes it.
		var srgb = Halo3Textures.IsSrgb( bitmap );
		var view = srgb && Borealis.HasSrgbView( texture );
		return new Halo3PatchyFog( world, texture.Index + (view ? 1 : 0), d.F32( 0x14 ), d.F32( 0x18 ), d.F32( 0x1C ), d.F32( 0x2C ) > 0 ? d.F32( 0x2C ) : 100 ) { NoiseTexture = texture, NoiseSrgb = srgb && !view };
	}

	// The camera cluster's setting (null or not patchy: none) and the scene camera, a fallback for where the fog sorts until a view has drawn it.
	public void Update( CameraComponent camera, Halo3Atmosphere setting, float seconds )
	{
		var on = setting is { PatchyFog: true } && camera.IsValid() && _material is not null;
		lock ( _lock )
		{
			_setting = on ? setting : null;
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
	void Step( ViewState state, Halo3Atmosphere setting, Vector3 position, Rotation rotation )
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
		var move = position - state.LastPosition - setting.Wind * seconds;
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
		for ( var i = 0; i < 8; i++ )
		{
			var depth = state.Offset + i * s;
			var id = (state.Index + i) % Identities;
			var a = across - yaw * depth;
			// Turning left brings what was left of centre (less u) to the centre, looking up what was above it (more v).
			var b = lift + pitch * depth;
			state.U[id] += (cos * a - sin * b) / s;
			state.V[id] += (sin * a + cos * b) / s;
			var sx = repeat * MathF.Atan( tanX ) * depth / s;
			var sy = repeat * MathF.Atan( tanY ) * depth / s;
			var c = (77 * id) % 100;
			state.Transforms[i] = new Vector4( repeat * state.U[id] + 0.1f * (c % 10), repeat * state.V[id] + 0.1f * (c / 10), sx, sy );
		}

		var density = setting.SheetDensity;
		var full = setting.FullIntensityHeight;
		var half = setting.HalfIntensityHeight;
		var beta = new Vector3( setting.Rayleigh.x + setting.Mie.x, setting.Rayleigh.y + setting.Mie.y, setting.Rayleigh.z + setting.Mie.z );
		var sunColor = new Vector3( beta.x > 1e-4f ? setting.SunColor.x / beta.x : 0, beta.y > 1e-4f ? setting.SunColor.y / beta.y : 0, beta.z > 1e-4f ? setting.SunColor.z / beta.z : 0 );

		var attributes = state.Attributes;
		attributes.Set( "Halo3PatchyNoise", (float)_noise );
		attributes.Set( "Halo3PatchyNoiseSrgb", NoiseSrgb ? 1f : 0f );
		for ( var i = 0; i < 8; i++ )
			attributes.Set( TransformAttributes[i], state.Transforms[i] );
		attributes.Set( "Halo3PatchyDepths0", new Vector4( state.Offset, state.Offset + s, state.Offset + 2 * s, state.Offset + 3 * s ) );
		attributes.Set( "Halo3PatchyDepths1", new Vector4( state.Offset + 4 * s, state.Offset + 5 * s, state.Offset + 6 * s, state.Offset + 7 * s ) );
		attributes.Set( "Halo3PatchyFades0", new Vector4( t, 1, 1, 1 ) * density );
		attributes.Set( "Halo3PatchyFades1", new Vector4( 1, 1, 1, 1 - t ) * density );
		attributes.Set( "Halo3PatchyBasis", new Vector4( cos, sin, -sin, cos ) );
		attributes.Set( "Halo3PatchyAttenuation", new Vector4( full + setting.SeaLevel, MathF.Abs( half - full ) < 1e-6f ? 10000 : MathF.Log( 2 ) / (half - full), _depthFade, s ) );
		attributes.Set( "Halo3PatchySun", new Vector3( setting.Sun.x, setting.Sun.y, setting.Sun.z ) );
		attributes.Set( "Halo3PatchySunColor", sunColor );
		attributes.Set( "Halo3PatchyMieTheta", new Vector3( setting.MieTheta.x, setting.MieTheta.y, setting.MieTheta.z ) );
		attributes.Set( "Halo3PatchyMie", new Vector2( setting.Mie.x, setting.Mie.w ) );
		attributes.Set( "Halo3PatchyFogScale", 1 / scale );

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

	void Render()
	{
		if ( _material is null )
			return;
		lock ( _lock )
		{
			if ( _setting is not { } setting )
				return;
			var position = Graphics.CameraPosition / Halo3Mount.WorldScale;
			var rotation = Graphics.CameraRotation;
			var state = _views.Get( position, rotation.Forward, Graphics.Viewport.Size, out var stepNow );
			if ( stepNow )
				Step( state, setting, position, rotation );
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
