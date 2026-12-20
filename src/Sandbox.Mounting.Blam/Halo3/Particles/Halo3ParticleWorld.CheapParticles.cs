using Blam.Halo3.Tags;

namespace Sandbox.Mounting.Blam.Halo3;

// Reach cheap particles (cpem + cptl): lightweight spark and debris bursts stepped at 30 Hz and drawn through halo3_particle.shader.
sealed partial class Halo3ParticleWorld
{
	struct CheapParticle
	{
		public Vector3 Position;
		public Vector3 Previous;
		public Vector3 Velocity;
		public float Age;
		public float InvLifespan;
		public float Size;
		public float Rotation;
		public int TypeIndex;
		public byte Countdown;
		public bool AtRest;
	}

	sealed class CheapPool
	{
		public Halo3CheapLibraryDefinition Library;
		public object Group;
		public bool FirstPerson;
		public CheapParticle[] Particles = new CheapParticle[32];
		public int Count;
		public RenderSystem[] Renders;
	}

	readonly List<CheapPool> _cheapPools = new();
	readonly Dictionary<(Halo3CheapLibraryDefinition Library, object Group, bool FirstPerson), CheapPool> _cheapPoolByKey = new();
	readonly Dictionary<(EffectInstance Effect, int Event, int Part, int Place), float> _cheapAccumulators = new();
	int _cheapParticleCount;

	const int MaxCheapParticles = 2048;

	void ClearCheapParticles()
	{
		_cheapPools.Clear();
		_cheapPoolByKey.Clear();
		_cheapAccumulators.Clear();
		_cheapParticleCount = 0;
	}

	void EmitCheapEmitters( EffectInstance effect, EventRun run, float age, float step )
	{
		var parts = effect.Definition.Events[run.Event].CheapEmitters;
		for ( var pi = 0; pi < parts.Length; pi++ )
		{
			var part = parts[pi];
			var emitter = part.Emitter;
			var rate = emitter.RateAt( age );
			if ( rate <= 0 )
				continue;

			var loc = part.Location >= 0 && part.Location < effect.Locations.Length ? part.Location : 0;
			var places = effect.Locations[loc];
			var pool = GetCheapPool( part.Library, effect.Group, effect.Definition.FirstPerson );

			for ( var p = 0; p < places.Count; p++ )
			{
				if ( !places[p].Valid )
					continue;
				var key = (effect, run.Event, pi, p);
				_cheapAccumulators.TryGetValue( key, out var acc );
				acc += rate * step;
				var count = Math.Min( (int)MathF.Floor( acc ), 64 );
				acc -= count;
				_cheapAccumulators[key] = acc;
				if ( count <= 0 )
					continue;

				var (origin, rotation) = places[p].Frame;
				origin += rotation * part.Offset;
				rotation *= part.Orientation;

				for ( var n = 0; n < count && _cheapParticleCount < MaxCheapParticles; n++ )
					SpawnCheapParticle( pool, part, origin, rotation );
			}
		}
	}

	CheapPool GetCheapPool( Halo3CheapLibraryDefinition library, object group, bool firstPerson )
	{
		var key = (library, group, firstPerson);
		if ( _cheapPoolByKey.TryGetValue( key, out var pool ) )
			return pool;
		pool = new CheapPool
		{
			Library = library,
			Group = group,
			FirstPerson = firstPerson,
			Renders = new RenderSystem[library.Tag.Types.Count],
		};
		_cheapPoolByKey[key] = pool;
		_cheapPools.Add( pool );
		return pool;
	}

	void SpawnCheapParticle( CheapPool pool, Halo3CheapEmitterPart part, Vector3 origin, Rotation rotation )
	{
		var emitter = part.Emitter;
		var pick = _random.Next() * part.TotalWeight;
		var typeIndex = part.WeightedTypes[0].TypeIndex;
		var sum = 0f;
		for ( var i = 0; i < part.WeightedTypes.Length; i++ )
		{
			sum += part.WeightedTypes[i].Weight;
			if ( pick <= sum )
			{
				typeIndex = part.WeightedTypes[i].TypeIndex;
				break;
			}
		}

		var type = part.Library.Tag.Types[typeIndex];
		var life = _random.Range( emitter.Lifetime.X, emitter.Lifetime.Y );
		if ( life <= 0.01f )
			life = 0.25f;

		var u = _random.Next();
		var v = _random.Next();
		var posSample = part.PositionField is not null
			? part.PositionField.Sample( u, v )
			: _random.Direction();
		if ( emitter.PositionLocal )
			posSample = rotation * posSample;
		posSample *= emitter.PositionScale;
		if ( emitter.PositionFlatten != 0 )
		{
			var fwd = rotation.Forward;
			posSample -= fwd * (posSample.Dot( fwd ) * emitter.PositionFlatten);
		}

		var velSample = part.VelocityField is not null
			? part.VelocityField.Sample( _random.Next(), _random.Next() )
			: _random.Direction();
		if ( emitter.VelocityLocal )
			velSample = rotation * velSample;

		var directionality = _random.Range( emitter.Directionality.X, emitter.Directionality.Y );
		var velDir = Vector3.Lerp( velSample, rotation.Forward, Math.Clamp( directionality, 0f, 1f ) );
		if ( emitter.NormalizeVelocity && velDir.LengthSquared > 1e-6f )
			velDir = velDir.Normal;
		var speed = _random.Range( emitter.SpeedScale.X, emitter.SpeedScale.Y );
		var velocity = velDir * speed;

		var scaleMod = emitter.ParticleScaleModifier > 0 ? emitter.ParticleScaleModifier : 1f;
		var size = _random.Range( type.Size.X, type.Size.Y ) * scaleMod;

		if ( pool.Count == pool.Particles.Length )
			Array.Resize( ref pool.Particles, pool.Count * 2 );

		var pos = origin + posSample;
		pool.Particles[pool.Count++] = new CheapParticle
		{
			Position = pos,
			Previous = pos,
			Velocity = velocity,
			Age = 0,
			InvLifespan = 1f / life,
			Size = size,
			Rotation = emitter.RotationRandomness * (_random.Next() * MathF.PI * 2),
			TypeIndex = typeIndex,
			Countdown = (byte)(_random.Next() * 4),
		};
		_cheapParticleCount++;
	}

	void UpdateCheapParticles( float dt )
	{
		for ( var pi = _cheapPools.Count - 1; pi >= 0; pi-- )
		{
			var pool = _cheapPools[pi];
			var types = pool.Library.Tag.Types;
			var turbField = pool.Library.TurbulenceField;
			var turbFactors = pool.Library.Tag.TurbulenceFactors;

			for ( var i = 0; i < pool.Count; i++ )
			{
				ref var p = ref pool.Particles[i];
				p.Previous = p.Position;
				p.Age += dt * p.InvLifespan;
				if ( p.Age >= 1f )
				{
					pool.Particles[i] = pool.Particles[--pool.Count];
					_cheapParticleCount--;
					i--;
					continue;
				}

				if ( p.AtRest )
					continue;

				var type = types[p.TypeIndex];
				var vel = p.Velocity;
				if ( type.Turbulence != 0 )
				{
					var u = _gameTime * turbFactors.X + i * turbFactors.Z;
					var v = _gameTime * turbFactors.Y + i * turbFactors.W;
					var sample = turbField is not null ? turbField.Sample( u, v ) - new Vector3( 0.5f ) : FallbackTurbulence( u, v );
					vel += sample * type.Turbulence;
				}

				// Match cheap_particles_update_0_dx: position += vel * dt + (0,0,-gravity) * dt^2, vel += (-drag * vel + (0,0,-gravity)) * dt.
				p.Position += vel * dt + new Vector3( 0, 0, -type.Gravity * dt * dt );
				p.Velocity += (-p.Velocity * type.Drag + new Vector3( 0, 0, -type.Gravity )) * dt;

				if ( type.DepthRange > 0 )
				{
					if ( p.Countdown > 0 )
					{
						p.Countdown--;
						continue;
					}
					if ( !Trace( p.Previous, p.Position - p.Previous, out _, out var hit, out var normal ) )
					{
						p.Countdown = 3;
						continue;
					}
					var into = normal.Dot( p.Velocity );
					if ( into < 0 )
					{
						if ( type.Death > 0 && _random.Next() < type.Death )
						{
							pool.Particles[i] = pool.Particles[--pool.Count];
							_cheapParticleCount--;
							i--;
							continue;
						}
						p.Position = hit + normal * 0.005f;
						p.Velocity = (p.Velocity - normal * (2f * into)) * type.Elasticity;
						if ( p.Velocity.LengthSquared < 0.04f )
						{
							p.Velocity = Vector3.Zero;
							p.AtRest = true;
						}
						if ( type.ChangeTypeIndex >= 0 && type.ChangeTypeIndex < types.Count && pool.Library.Looks[type.ChangeTypeIndex] is not null )
							p.TypeIndex = type.ChangeTypeIndex;
					}
				}
			}

			if ( pool.Count == 0 )
			{
				_cheapPoolByKey.Remove( (pool.Library, pool.Group, pool.FirstPerson) );
				_cheapPools.RemoveAt( pi );
			}
		}

		if ( _cheapAccumulators.Count > 512 )
		{
			foreach ( var key in _cheapAccumulators.Keys.Where( k => k.Effect.Done ).ToList() )
				_cheapAccumulators.Remove( key );
		}
	}

	void SnapshotCheapParticles( float fraction, DrawFrame frame )
	{
		if ( _cheapPools.Count == 0 )
			return;

		for ( var pi = 0; pi < _cheapPools.Count; pi++ )
		{
			var pool = _cheapPools[pi];
			var types = pool.Library.Tag.Types;
			var looks = pool.Library.Looks;

			// Emit one DrawFrame system per active type in the pool so neighbouring sprites share one material draw.
			for ( var t = 0; t < types.Count; t++ )
			{
				var look = looks[t];
				if ( look is null )
					continue;

				var type = types[t];
				var start = frame.ItemCount;
				var mins = new Vector3( float.MaxValue );
				var maxs = new Vector3( float.MinValue );
				var reach = 0f;

				for ( var i = 0; i < pool.Count; i++ )
				{
					ref var p = ref pool.Particles[i];
					if ( p.TypeIndex != t )
						continue;

					var age = Math.Clamp( p.Age - (1f - fraction) * Tick * p.InvLifespan, 0f, 1f );
					var fade = type.FadeStart < 1f && age > type.FadeStart
						? Math.Clamp( 1f - (age - type.FadeStart) / MathF.Max( 1f - type.FadeStart, 1e-3f ), 0f, 1f )
						: 1f;
					if ( fade <= 0 )
						continue;

					EnsureItems( frame, frame.ItemCount + 1 );
					var pos = (p.Previous + (p.Position - p.Previous) * fraction) * Units;
					var size = p.Size * Units;
					var aspect = type.ScreenFacing ? 1f : MathF.Max( 1f, p.Velocity.Length * type.MotionBlurStretch * 0.1f );
					var alpha = (type.Additive ? 1f : type.Alpha) * fade;
					var color = new Vector4( type.Color.X * type.Intensity * fade, type.Color.Y * type.Intensity * fade, type.Color.Z * type.Intensity * fade, alpha );

					frame.Items[frame.ItemCount++] = new DrawItem
					{
						Position = pos,
						Direction = type.ScreenFacing ? Vector3.Zero : p.Velocity,
						Frame = Rotation.Identity,
						Rotation = p.Rotation,
						Size = size,
						Aspect = aspect,
						Color = color,
						Sprite = new Vector4( 0, 0, 1, MathF.Max( type.TextureYScale, 0.01f ) ),
						Next = new Vector4( 0, 0, 1, MathF.Max( type.TextureYScale, 0.01f ) ),
					};

					mins = mins.ComponentMin( pos );
					maxs = maxs.ComponentMax( pos );
					reach = MathF.Max( reach, size * MathF.Max( aspect, 1f ) );
				}

				var added = frame.ItemCount - start;
				if ( added <= 0 )
					continue;

				var render = pool.Renders[t] ??= NewRender( look, null, pool.Group, pool.FirstPerson );
				render.Reach = reach;
				if ( Envelope( render, new BBox( mins - reach, maxs + reach ) ) is { } bounds )
					AddDraw( frame, render, start, added, bounds );
			}
		}
	}
}
