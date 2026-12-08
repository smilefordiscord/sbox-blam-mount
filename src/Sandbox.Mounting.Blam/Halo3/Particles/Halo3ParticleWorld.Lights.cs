using Blam.Halo3.Tags;

namespace Sandbox.Mounting.Blam.Halo3;

// Dynamic lights (ligh effect parts): an s&box spot (projective) or point light at each place of their location while their event's duration runs, which halo3_shader's H3DynamicLights draws.
// Halo's light falls off as intensity / distance^2 (world units), held flat within the distance diffusion; s&box's quadratic falloff gives the same with Attenuation = 10000 / (diffusion x Units^2), its colour exposed by the map's camera exposure as Halo's materials are.
sealed partial class Halo3ParticleWorld
{
	sealed class LightInstance
	{
		public Halo3EffectLight Part;
		public EffectInstance Effect;
		public Place Place;
		public int LastTick;
		public float Age;
		public GameObject Object;
		public Light Light;
	}

	readonly List<LightInstance> _lights = new();
	readonly Dictionary<(EffectInstance Effect, int Event, int Part, int Place), LightInstance> _lightsByKey = new();

	// Most dynamic lights effects keep on at once.
	const int MaxLights = 32;

	static readonly Dictionary<string, Texture> Gels = new();

	void ShowLights( EffectInstance effect, EventRun run, float age )
	{
		var parts = effect.Definition.Events[run.Event].Lights;
		for ( var pi = 0; pi < parts.Length; pi++ )
		{
			var part = parts[pi];
			var places = effect.Locations[part.Location >= 0 && part.Location < effect.Locations.Length ? part.Location : 0];
			for ( var p = 0; p < places.Count; p++ )
			{
				var key = (effect, run.Event, pi, p);
				if ( !_lightsByKey.TryGetValue( key, out var instance ) )
				{
					if ( _lights.Count >= MaxLights )
						continue;
					instance = new LightInstance { Part = part, Effect = effect };
					_lightsByKey[key] = instance;
					_lights.Add( instance );
				}

				instance.Place = places[p];
				instance.LastTick = _ticks;
				instance.Age = age;
			}
		}
	}

	// Moves the lights shown in the last tick onto their places; the ones their effects stopped showing go.
	void SnapshotLights()
	{
		var stops = Scene.RenderAttributes.GetFloat( "Halo3SceneExposureStops" );
		for ( var i = _lights.Count - 1; i >= 0; i-- )
		{
			var instance = _lights[i];
			var shown = instance.LastTick >= _ticks - 1 && instance.Place.Valid && !instance.Effect.Done && !instance.Effect.Dormant;
			if ( !shown )
			{
				RemoveLight( i );
				continue;
			}

			SnapshotLight( instance, stops );
		}
	}

	void RemoveLight( int index )
	{
		var instance = _lights[index];
		if ( instance.Object.IsValid() )
			instance.Object.Destroy();
		_lights.RemoveAt( index );
		foreach ( var key in _lightsByKey.Where( kv => kv.Value == instance ).Select( kv => kv.Key ).ToList() )
			_lightsByKey.Remove( key );
	}

	void ClearLights()
	{
		for ( var i = _lights.Count - 1; i >= 0; i-- )
			RemoveLight( i );
		_lightsByKey.Clear();
	}

	void SnapshotLight( LightInstance instance, float stops )
	{
		var tag = instance.Part.Light;
		if ( !instance.Object.IsValid() )
		{
			instance.Object = new GameObject( GameObject, true, $"light {System.IO.Path.GetFileName( tag.Tag.Path )}" );
			instance.Object.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked | GameObjectFlags.Hidden;
			instance.Light = tag.Projective ? MakeSpot( instance.Object, tag ) : instance.Object.AddComponent<PointLight>();
			instance.Light.FogMode = Light.FogInfluence.Disabled;
		}

		var (origin, rotation) = instance.Place.Frame;
		origin += rotation * instance.Part.Offset;
		rotation *= instance.Part.Orientation;
		instance.Object.WorldPosition = origin * Units;
		instance.Object.WorldRotation = rotation;

		var (color, intensity) = tag.At( instance.Age );
		var diffusion = MathF.Max( tag.DistanceDiffusion, 0.25f );
		var radius = (tag.MaxDistance > 0 ? tag.MaxDistance : 10) * Units;
		var attenuation = 10000 / (diffusion * Units * Units);
		var scale = intensity * MathF.Pow( 2, stops ) / 1.4938016f / diffusion * instance.Effect.A;
		var lit = new Color( color.X * scale, color.Y * scale, color.Z * scale );
		switch ( instance.Light )
		{
			case SpotLight spot:
				spot.Radius = radius;
				spot.Attenuation = attenuation;
				spot.LightColor = lit;
				break;
			case PointLight point:
				point.Radius = radius;
				point.Attenuation = attenuation;
				point.LightColor = lit;
				break;
		}
	}

	// A projective light: its field of view as the cone, softened by its angular smoothness, its gel as the cookie.
	static SpotLight MakeSpot( GameObject go, LightTag tag )
	{
		var spot = go.AddComponent<SpotLight>();
		var outer = Math.Clamp( (tag.FieldOfView > 0 ? tag.FieldOfView : 1) * 0.5f, 0.01f, 1.5f ).RadianToDegree();
		spot.ConeOuter = outer;
		spot.ConeInner = outer * (1 - Math.Clamp( tag.AngularSmoothness, 0, 1 ));
		spot.Shadows = true;
		if ( tag.Gel is { Address: not 0 } gel && gel.Class == BitmapTag.Class )
		{
			if ( !Gels.TryGetValue( gel.Path, out var cookie ) )
			{
				var texture = Texture.Load( Halo3Mount.TexturePath( gel.Path ) );
				Gels[gel.Path] = cookie = texture is null || texture.IsError ? null : texture;
			}
			if ( cookie is not null )
				spot.Cookie = cookie;
		}
		return spot;
	}
}
