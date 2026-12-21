using Blam;
using Blam.Gen3;
using Blam.Gen3.Tags;

namespace Sandbox.Mounting.Blam.Gen3;

// A Halo 3 map's weather: the particle systems of the weather effect (skya atmosphere setting +0x8C) of the cluster the camera is in, kept in a box around the camera and wrapped as MCC's weather systems are ("follow the camera and wrap seamlessly").
// Simulated on the main thread (Update, from Gen3SceneUpkeep) and drawn by one translucent scene object around the camera (Render), so it sorts after every other transparent thing.
// Plausible rather than exact: each emitter's ranged constants (count, lifespan, velocity, size, acceleration) are sampled per particle, its curves (alpha, tint, scale over age) become a fade in and out at their peak; velocity starts straight down within the emission angle, the self acceleration is taken as a world space push (the tags' vectors read as wind drift), physics movement parameter 0 as gravity and 1 as drag, both per 30 Hz tick.
// Systems flagged for GPU occlusion (bit 13: covered places stay dry in MCC through a height map seen from above) hide particles under the level: one downward trace per 1 world unit column, cached.
sealed class Gen3Weather
{
	public const string ShaderPath = "shaders/halo3_weather.shader";

	// Most particles of one system (snow_heavy has 2000).
	const int MaxParticles = 4000;

	// The wrap box's half size bounds (world units): rain emitters reach 120 out, which would spread their drops to nothing.
	const float MinimumBox = 2, MaximumBox = 15;

	// Seconds to fade a weather in or out when the camera changes cluster.
	const float FadeTime = 1.5f;

	// Emission shapes: 2 globe, 4 tube (Assembly effe enum).
	const int GlobeShape = 2;

	// Halo's tick rate, for the per-tick physics parameters.
	const float TickRate = 30;

	// A particle this close to the camera (world units) fades out.
	const float NearFade = 0.1f;

	// Reach's GPU rain grid (128x128 drops) and drop alpha scale.
	const float ReachDropCount = 128 * 128;
	const float ReachAlphaScale = 0.5f;

	static readonly TagClass RainClass = new( "rain" );

	readonly CacheFile _cache;
	readonly Dictionary<uint, Effect> _effects = new();
	readonly Occlusion _occlusion = new();
	bool _rainBlockersLoaded;
	uint _activeId;

	// The camera the weather was last drawn for (s&box units), which follows the editor's view too.
	public Vector3? LastCamera { get; private set; }
	Vector3 _lastForward = Vector3.Forward;

	// Current Reach surface wetness amount (0..1) and rain ripple strength driven by active rain.
	public float ReachWetness { get; private set; }
	public float ReachRippleStrength { get; private set; }

	public Gen3Weather( CacheFile cache )
	{
		_cache = cache;
	}

	// Which weather effect runs (null: none); the others fade out.
	public void SetActive( TagEntry effect )
	{
		_activeId = effect?.Id ?? 0;
		if ( effect is null )
			return;
		if ( !_rainBlockersLoaded && effect.Is( RainClass ) )
		{
			_rainBlockersLoaded = true;
			try
			{
				_occlusion.SetRainBlockers( RainBlockers.Read( _cache ) );
			}
			catch ( Exception e )
			{
				Gen3Mount.Of( _cache )?.Logger.Warning( e, $"Couldn't read the {_cache.Game.Title} rain blockers: {e.Message}" );
			}
		}
		lock ( _effects )
		{
			if ( !_effects.ContainsKey( effect.Id ) )
				_effects[effect.Id] = Effect.Build( effect );
		}
	}

	Effect[] Effects()
	{
		lock ( _effects )
			return _effects.Values.Where( e => e is not null ).ToArray();
	}

	// Steps every effect with some weight and rebuilds what Render draws (main thread).
	public void Update( Scene scene, float dt )
	{
		if ( LastCamera is not { } cameraWorld )
			return;

		var camera = cameraWorld / Halo3Mount.WorldScale;
		var forward = _lastForward;
		float wetTarget = 0, rippleTarget = 0;
		foreach ( var effect in Effects() )
		{
			effect.Weight = Math.Clamp( effect.Weight + (effect.Id == _activeId ? dt : -dt) / FadeTime, 0, 1 );
			if ( effect.Weight > 0 )
			{
				effect.Update( camera, forward, dt, scene, _occlusion );
				if ( effect.ReachWetness > 0 )
				{
					wetTarget = MathF.Max( wetTarget, effect.ReachWetness * effect.Weight );
					rippleTarget = MathF.Max( rippleTarget, effect.ReachRippleStrength * effect.Weight );
				}
			}
			else
				effect.Reset();
		}
		ReachWetness = wetTarget;
		ReachRippleStrength = rippleTarget;
	}

	// Per scene: the drawn object.

	SceneCustomObject _object;
	static Material _material;

	public SceneCustomObject ObjectIn( SceneWorld world )
	{
		if ( _object is { } existing && existing.IsValid() && existing.World == world )
			return existing;

		// On the main thread (rendering isn't).
		_material ??= Material.Create( "halo3/weather.vmat", ShaderPath );

		_object?.Delete();
		_object = new SceneCustomObject( world ) { RenderOverride = _ => Render() };
		_object.Flags.IsOpaque = false;
		_object.Flags.IsTranslucent = true;
		_object.Flags.CastShadows = false;
		return _object;
	}

	// Keeps the object's bounds around the camera, so it is never culled and sorts nearest (drawn last); everywhere until a view has drawn it, and again whenever no view drew it since the last call (a camera that jumped out of the bounds would otherwise leave LastCamera behind for good).
	public void KeepAround( SceneWorld world, Vector3? camera )
	{
		var o = ObjectIn( world );
		var drawn = _drawn;
		_drawn = false;
		o.Bounds = drawn && (LastCamera ?? camera) is { } eye
			? BBox.FromPositionAndSize( eye, 4 * MaximumBox * Halo3Mount.WorldScale )
			: BBox.FromPositionAndSize( Vector3.Zero, 1e7f );
	}

	volatile bool _drawn;

	public void Delete()
	{
		_object?.Delete();
		_object = null;
	}

	void Render()
	{
		try
		{
			LastCamera = Graphics.CameraPosition;
			_lastForward = Graphics.CameraRotation.Forward;
			_drawn = true;
			if ( _material is null )
				return;
			foreach ( var effect in Effects() )
			{
				if ( effect.Weight > 0 )
					effect.Draw( _material );
			}
		}
		catch ( Exception e )
		{
			Gen3Mount.Of( _cache )?.Logger.Warning( $"Couldn't draw the {_cache.Game.Title} weather: {e.Message}" );
		}
	}

	// One weather effect's particle systems (Halo 3/ODST effe or Reach rain).
	sealed class Effect
	{
		public uint Id { get; init; }
		public string Name { get; init; }
		public float Weight;
		public float ReachWetness { get; init; }
		public float ReachRippleStrength { get; init; }
		public List<Particles> Systems { get; init; }

		public static Effect Build( TagEntry tag )
		{
			try
			{
				var systems = new List<Particles>();
				float reachWetness = 0, reachRipple = 0;
				if ( tag.Is( RainClass ) )
				{
					var rainTag = new RainTag( tag );
					if ( Particles.BuildReach( rainTag ) is { } rain )
					{
						systems.Add( rain );
						reachWetness = Math.Clamp( rainTag.RainAmount, 0f, 1f );
						reachRipple = Math.Clamp( rainTag.RippleStrength, 0f, 1f );
					}
				}
				else
				{
					var effect = new WeatherEffectTag( tag );
					foreach ( var system in effect.Systems )
					{
						foreach ( var emitter in system.Emitters )
						{
							if ( Particles.Build( system, emitter ) is { } particles )
								systems.Add( particles );
						}
					}
				}
				return new Effect { Id = tag.Id, Name = tag.Path, Systems = systems, ReachWetness = reachWetness, ReachRippleStrength = reachRipple };
			}
			catch ( Exception e )
			{
				Gen3Mount.Of( tag.Cache )?.Logger.Warning( e, $"Couldn't read the {tag.Cache.Game.Title} weather {tag.Path}: {e.Message}" );
				return null;
			}
		}

		public void Update( Vector3 camera, Vector3 forward, float dt, Scene scene, Occlusion occlusion )
		{
			foreach ( var s in Systems )
				s.Update( camera, forward, dt, Weight, scene, occlusion );
		}

		public void Reset()
		{
			foreach ( var s in Systems )
				s.Started = false;
		}

		public void Draw( Material material )
		{
			foreach ( var s in Systems )
				s.Draw( material );
		}
	}

	// One emitter's particles (or Reach rain drops), in Halo world units around the camera.
	sealed class Particles
	{
		readonly WeatherEmitter _emitter;
		readonly RainTag _rain;
		readonly Texture _sprite;
		readonly float _srgb;
		readonly bool _srgbView;
		readonly bool _additive;
		readonly bool _occluded;
		readonly bool _streak;
		readonly Vector3 _tint;
		readonly float _box;
		readonly float _forwardShift;
		readonly float _nearFade;
		readonly bool _reachFade;
		readonly Vector3 _reachVelocity;
		readonly float _reachWidth, _reachHeight, _reachAlpha;
		readonly Random _random = new();
		readonly Vector3[] _position, _velocity, _acceleration;
		readonly float[] _age, _life, _width, _height, _alpha;
		readonly bool[] _hidden;
		readonly int _count;
		readonly float _gravity, _drag;
		readonly Vertex[] _vertices;
		readonly ushort[] _indices;
		readonly object _lock = new();
		int _drawn;
		public bool Started;

		Particles( WeatherParticleSystem system, WeatherEmitter emitter, Texture sprite, bool srgb, bool additive, int count )
		{
			_emitter = emitter;
			_sprite = sprite;
			// An sRGB sprite reads through its sRGB view where it has one, else the shader decodes it.
			_srgbView = srgb && Borealis.HasSrgbView( sprite );
			_srgb = srgb && !_srgbView ? 1f : 0f;
			_additive = additive;
			_occluded = (system.Flags & 0x2000) != 0;
			_streak = system.IsStreak;
			_tint = Vector3.One;
			_count = count;
			// A globe emitter's box holds as much as its sphere (same particle density).
			_box = Math.Clamp( emitter.EmissionRadius.Largest * (emitter.Shape == GlobeShape ? 0.806f : 1), MinimumBox, MaximumBox );
			_nearFade = NearFade;
			_gravity = emitter.Gravity * TickRate;
			_drag = emitter.Drag is > 0 and < 1 ? -MathF.Log( 1 - emitter.Drag ) * TickRate : 0;
			_position = new Vector3[count];
			_velocity = new Vector3[count];
			_acceleration = new Vector3[count];
			_age = new float[count];
			_life = new float[count];
			_width = new float[count];
			_height = new float[count];
			_alpha = new float[count];
			_hidden = new bool[count];
			_vertices = new Vertex[count * 4];
			_indices = QuadIndices.Make( count );
		}

		Particles( RainTag rain, Texture sprite, bool srgb, int count, float box, float width, float height, float alpha, Vector3 tint )
		{
			_rain = rain;
			_sprite = sprite;
			_srgbView = srgb && Borealis.HasSrgbView( sprite );
			_srgb = srgb && !_srgbView ? 1f : 0f;
			_occluded = true;
			_streak = true;
			_tint = tint;
			_count = count;
			_box = box;
			_forwardShift = 0.45f * 2f * box;
			_nearFade = MathF.Max( rain.DropFadeDistance, 1e-4f );
			_reachFade = true;
			_reachVelocity = new Vector3( rain.Direction.X, rain.Direction.Y, rain.Direction.Z ) * rain.Speed;
			_reachWidth = width;
			_reachHeight = height;
			_reachAlpha = alpha;
			_position = new Vector3[count];
			_velocity = new Vector3[count];
			_acceleration = new Vector3[count];
			_age = new float[count];
			_life = new float[count];
			_width = new float[count];
			_height = new float[count];
			_alpha = new float[count];
			_hidden = new bool[count];
			_vertices = new Vertex[count * 4];
			_indices = QuadIndices.Make( count );
		}

		public static Particles Build( WeatherParticleSystem system, WeatherEmitter emitter )
		{
			var shader = ShaderTag.Get( system.Particle );
			if ( shader?.Texture( "base_map" ) is not { Bitmap: { } bitmap } map )
				return null;

			var count = (int)emitter.MaximumCount.Largest;
			if ( count <= 0 )
				count = (int)(emitter.Rate.Largest * emitter.Lifespan.Largest);
			count = Math.Clamp( count, 0, MaxParticles );
			if ( count == 0 )
				return null;

			var sprite = Gen3Mount.Of( bitmap.Cache ) is { } mount ? Texture.Load( mount.TexturePath( bitmap.Path, map.BitmapIndex ) ) : null;
			var srgb = ShaderBitmaps.IsSrgb( bitmap, map.BitmapIndex );
			var blend = shader.Option( "blend_mode" ) ?? "";
			var additive = blend.StartsWith( "add", StringComparison.Ordinal );
			return new Particles( system, emitter, sprite, srgb, additive, count );
		}

		public static Particles BuildReach( RainTag rain )
		{
			if ( !rain.HasDrops )
				return null;

			var effectiveCube = rain.EffectiveCubeSize;
			var box = Math.Clamp( effectiveCube * 0.5f, MinimumBox, MaximumBox );
			var ratio = MathF.Min( 2f * box / effectiveCube, 1f );
			var count = Math.Clamp( (int)MathF.Round( ReachDropCount * ratio * ratio * ratio ), 0, MaxParticles );
			if ( count == 0 )
				return null;

			var bitmap = rain.DropTexture;
			var sprite = Gen3Mount.Of( bitmap.Cache ) is { } mount ? Texture.Load( mount.TexturePath( bitmap.Path, 0 ) ) : null;
			var srgb = ShaderBitmaps.IsSrgb( bitmap, 0 );

			var width = rain.DropSize;
			var streakLength = rain.Speed / TickRate;
			var aspect = Math.Clamp( streakLength / MathF.Max( width, 1e-4f ), 1f, MathF.Max( rain.MaxStreakAspect, 1f ) );
			var height = width * aspect;
			var brightnessDiv = MathF.Max( aspect, MathF.Max( rain.MinBrightnessAspect, 1f ) );
			var subsampleBoost = MathF.Min( ReachDropCount / count, 4f );
			var alpha = Math.Clamp( rain.DropAlpha * ReachAlphaScale / brightnessDiv * subsampleBoost, 0f, 1f );
			// Non-alpha-blend tags (m70_bonus_heavy_rain) tune intensity for a refraction shader; cap it for alpha blending.
			var intensity = rain.AlphaBlend ? rain.DropIntensity : MathF.Min( rain.DropIntensity, 1.5f );
			var tint = new Vector3( rain.DropTint.X, rain.DropTint.Y, rain.DropTint.Z ) * intensity;
			return new Particles( rain, sprite, srgb, count, box, width, height, alpha, tint );
		}

		float Rand() => _random.NextSingle();

		float Signed() => 2 * Rand() - 1;

		void Spawn( int i, Vector3 center, bool anywhereInLife )
		{
			_position[i] = center + new Vector3( Signed(), Signed(), Signed() ) * _box;
			if ( _rain is not null )
			{
				_velocity[i] = _reachVelocity;
				_acceleration[i] = Vector3.Zero;
				_life[i] = float.PositiveInfinity;
				_age[i] = 0;
				_width[i] = _reachWidth;
				_height[i] = _reachHeight;
				_alpha[i] = _reachAlpha;
				_hidden[i] = false;
				return;
			}

			var e = _emitter;
			// Straight down, tilted up to the emission angle.
			var angle = e.EmissionAngle.Sample( Rand() ) * MathF.PI / 180 * MathF.Sqrt( Rand() );
			var heading = Rand() * 2 * MathF.PI;
			var direction = new Vector3( MathF.Sin( angle ) * MathF.Cos( heading ), MathF.Sin( angle ) * MathF.Sin( heading ), -MathF.Cos( angle ) );
			_velocity[i] = direction * e.InitialVelocity.Sample( Rand() );

			var push = Vector3.Lerp( (Vector3)e.AccelerationFrom, (Vector3)e.AccelerationTo, Rand() );
			_acceleration[i] = push * e.SelfAcceleration.Sample( Rand() );

			_life[i] = MathF.Max( e.Lifespan.Sample( Rand() ), 0.1f );
			_age[i] = anywhereInLife ? Rand() * _life[i] : 0;
			var size = e.Size.Sample( Rand() );
			var scale = e.Scale.IsConstant ? e.Scale.Sample( Rand() ) : 1;
			_height[i] = size;
			_width[i] = size * (scale > 0 ? scale : 1);
			_alpha[i] = Math.Clamp( e.Alpha.Largest, 0, 1 );
			_hidden[i] = false;
		}

		public void Update( Vector3 camera, Vector3 forward, float dt, float weight, Scene scene, Occlusion occlusion )
		{
			var center = _forwardShift > 0 ? camera + forward * _forwardShift : camera;
			if ( !Started )
			{
				for ( var i = 0; i < _count; i++ )
					Spawn( i, center, true );
				Started = true;
			}

			var damping = MathF.Exp( -_drag * dt );
			var box = _box;
			var drawn = 0;
			lock ( _lock )
			{
				for ( var i = 0; i < _count; i++ )
				{
					Vector3 v;
					if ( _rain is null )
					{
						_age[i] += dt;
						if ( _age[i] >= _life[i] )
							Spawn( i, center, false );

						v = _velocity[i] + (_acceleration[i] + new Vector3( 0, 0, -_gravity )) * dt;
						v *= damping;
						_velocity[i] = v;
					}
					else
						v = _velocity[i];
					var p = _position[i] + v * dt;

					// Wrapped into the box around the camera; a wrapped particle is checked for cover again.
					var r = p - center;
					var wrapped = false;
					r.x = Wrap( r.x, box, ref wrapped );
					r.y = Wrap( r.y, box, ref wrapped );
					r.z = Wrap( r.z, box, ref wrapped );
					p = center + r;
					_position[i] = p;
					if ( _rain is not null )
						_hidden[i] = occlusion.Covered( scene, p );
					else if ( wrapped || _age[i] <= dt )
						_hidden[i] = _occluded && occlusion.Covered( scene, p );
					if ( _hidden[i] )
						continue;

					var fade = _rain is not null ? 1f : Envelope( _age[i], _life[i] );
					var distance = (p - camera).Length;
					if ( _reachFade )
						fade *= Math.Clamp( distance / _nearFade - 1f, 0f, 1f );
					else if ( distance < _nearFade )
						fade *= distance / _nearFade;
					var alpha = _alpha[i] * fade * weight;
					if ( alpha <= 1e-3f )
						continue;

					var vertex = new Vertex
					{
						Position = p * Halo3Mount.WorldScale,
						Normal = v * Halo3Mount.WorldScale,
						Color = Color.White,
						TexCoord1 = new Vector4( _width[i] * Halo3Mount.WorldScale, _height[i] * Halo3Mount.WorldScale, alpha, _additive ? 1 : 0 ),
					};
					foreach ( var corner in Corners )
					{
						vertex.TexCoord0 = new Vector4( corner.x, corner.y, 0, 0 );
						_vertices[drawn++] = vertex;
					}
				}
				_drawn = drawn;
			}
		}

		static float Wrap( float x, float half, ref bool wrapped )
		{
			if ( x < -half )
			{
				wrapped = true;
				return x + 2 * half * MathF.Ceiling( (-half - x) / (2 * half) );
			}
			if ( x > half )
			{
				wrapped = true;
				return x - 2 * half * MathF.Ceiling( (x - half) / (2 * half) );
			}
			return x;
		}

		// Fades in over the first fifth of a life (at most half a second) and out over the last fifth.
		static float Envelope( float age, float life )
		{
			var fadeIn = MathF.Min( 0.2f * life, 0.5f );
			var a = fadeIn > 0 ? Math.Clamp( age / fadeIn, 0, 1 ) : 1;
			var b = Math.Clamp( (life - age) / (0.2f * life), 0, 1 );
			return MathF.Min( a, b );
		}

		public void Draw( Material material )
		{
			if ( _sprite is null )
				return;
			lock ( _lock )
			{
				if ( _drawn == 0 )
					return;
				_sprite.MarkUsed( 65535 );
				Graphics.Attributes.Set( "Halo3WeatherSprite", (float)(_sprite.Index + (_srgbView ? 1 : 0)) );
				Graphics.Attributes.Set( "Halo3WeatherSrgb", _srgb );
				Graphics.Attributes.Set( "Halo3WeatherStreak", _streak ? 1f : 0f );
				Graphics.Attributes.Set( "Halo3WeatherTint", _tint );
				Graphics.Draw( _vertices.AsSpan(), _drawn, _indices.AsSpan(), _drawn / 4 * 6, material );
			}
		}
	}

	// Which places are under cover: per 1 world unit column, the highest surface hit by a ray down from above the level or by Reach's sddt rain blockers.
	sealed class Occlusion
	{
		readonly Dictionary<(int, int), float> _tops = new();
		RainBlockers _blockers;

		// Above every Halo 3 level (world units).
		const float Ceiling = 2000;

		public void SetRainBlockers( RainBlockers blockers )
		{
			_blockers = blockers is { Instances.Count: > 0 } ? blockers : null;
			_tops.Clear();
		}

		public bool Covered( Scene scene, Vector3 p )
		{
			var key = ((int)MathF.Floor( p.x ), (int)MathF.Floor( p.y ));
			if ( !_tops.TryGetValue( key, out var top ) )
			{
				if ( _tops.Count > 200_000 )
					_tops.Clear();
				top = float.NegativeInfinity;
				var cx = key.Item1 + 0.5f;
				var cy = key.Item2 + 0.5f;
				try
				{
					var from = new Vector3( cx, cy, Ceiling ) * Halo3Mount.WorldScale;
					var to = new Vector3( cx, cy, -Ceiling ) * Halo3Mount.WorldScale;
					var trace = scene.Trace.Ray( from, to ).Run();
					if ( trace.Hit )
						top = trace.HitPosition.z / Halo3Mount.WorldScale;
				}
				catch ( Exception )
				{
				}
				if ( _blockers is not null )
				{
					var blockerTop = _blockers.CeilingAt( cx, cy );
					if ( blockerTop > top )
						top = blockerTop;
				}
				_tops[key] = top;
			}
			return p.z < top - 0.05f;
		}
	}

	static readonly Vector2[] Corners = [new( 0, 0 ), new( 1, 0 ), new( 1, 1 ), new( 0, 1 )];
}
