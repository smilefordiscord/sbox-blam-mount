using Blam.Halo3.Tags;

namespace Sandbox.Mounting.Blam.Halo3;

// Dynamic lights (ligh effect parts): each light part makes a light at each of its places when its event's duration starts, which lives its tag's destroy-after seconds with its functions over that life 0-1 (without one it stays while its event runs, its functions over seconds).
// As in MCC, an event that comes round again in the same slot (a looping one-event effect such as Icebox's sparks, or any event of a parallel effect) re-uses its parts and makes no new lights, unless the effect says not to re-use them.
// MCC lights them at the camera fx's self-illumination exposure (g_alt_exposure.x scales every effect light), not the scene's.
// They're s&box scene lights that halo3_shader's H3DynamicLights knows by a negative linear attenuation and lights with Halo's falloff and cone; s&box's own shaders see a quadratic falloff 1 / (D d^2) cut at R, the same past the light's core.
sealed partial class Halo3ParticleWorld
{
	sealed class LightInstance
	{
		public Halo3EffectLight Part;
		public EffectInstance Effect;
		public Place Place;
		public bool Timed;
		public int Born;
		public int LastTick;
		public (Vector3 Position, Rotation Rotation) Frame;
		public SceneLight Light;
	}

	readonly List<LightInstance> _lights = new();
	readonly Dictionary<(EffectInstance Effect, int Event, int Part, int Place), LightInstance> _lightsByKey = new();

	// Most dynamic lights effects keep on at once.
	const int MaxLights = 32;

	// The event's light parts: the timed ones made once as its duration starts, the others kept while it shows them.
	void ShowLights( EffectInstance effect, EventRun run )
	{
		var starting = !run.LightsMade;
		run.LightsMade = true;
		var parts = effect.Definition.Events[run.Event].Lights;
		for ( var pi = 0; pi < parts.Length; pi++ )
		{
			var part = parts[pi];
			var timed = part.Light.DestroyAfter > 0;
			if ( timed && (!starting || run.ReusingParts) )
				continue;

			var places = effect.Locations[part.Location >= 0 && part.Location < effect.Locations.Length ? part.Location : 0];
			for ( var p = 0; p < places.Count; p++ )
			{
				if ( timed )
				{
					if ( _lights.Count < MaxLights )
						_lights.Add( new LightInstance { Part = part, Effect = effect, Place = places[p], Timed = true, Born = _ticks, Frame = places[p].Frame } );
					continue;
				}

				var key = (effect, run.Event, pi, p);
				if ( !_lightsByKey.TryGetValue( key, out var instance ) )
				{
					if ( _lights.Count >= MaxLights )
						continue;
					instance = new LightInstance { Part = part, Effect = effect, Born = _ticks };
					_lightsByKey[key] = instance;
					_lights.Add( instance );
				}

				instance.Place = places[p];
				instance.LastTick = _ticks;
			}
		}
	}

	// Moves the lights onto their places at their age: a timed one goes after its destroy-after (30 ticks a second), the others when their effects stop showing them.
	void SnapshotLights()
	{
		var selfIllum = Halo3SceneUpkeep.SelfIllumExposure( Scene );
		var sceneStops = Scene.RenderAttributes.GetFloat( "Halo3SceneExposureStops" );
		var stops = selfIllum.x + selfIllum.y * (sceneStops - selfIllum.x);
		for ( var i = _lights.Count - 1; i >= 0; i-- )
		{
			var instance = _lights[i];
			var tag = instance.Part.Light;
			var ticks = _ticks - instance.Born;
			var shown = instance.Timed
				? ticks <= tag.DestroyAfter * 30
				: instance.LastTick >= _ticks - 1 && instance.Place.Valid && !instance.Effect.Done && !instance.Effect.Dormant;
			if ( !shown )
			{
				RemoveLight( i );
				continue;
			}

			// A timed light outlives its effect: when its carrier goes it stays where it was.
			if ( instance.Place.Valid )
				instance.Frame = instance.Place.Frame;
			var age = ticks * Tick;
			SnapshotLight( instance, instance.Timed ? age / tag.DestroyAfter : age, stops );
		}
	}

	void RemoveLight( int index )
	{
		var instance = _lights[index];
		if ( instance.Light.IsValid() )
			instance.Light.Delete();
		_lights.RemoveAt( index );
		if ( !instance.Timed )
		{
			foreach ( var key in _lightsByKey.Where( kv => kv.Value == instance ).Select( kv => kv.Key ).ToList() )
				_lightsByKey.Remove( key );
		}
	}

	void ClearLights()
	{
		for ( var i = _lights.Count - 1; i >= 0; i-- )
			RemoveLight( i );
		_lightsByKey.Clear();
	}

	void SnapshotLight( LightInstance instance, float input, float stops )
	{
		var tag = instance.Part.Light;
		var (origin, rotation) = instance.Frame;
		origin += rotation * instance.Part.Offset;
		rotation *= instance.Part.Orientation;
		if ( !instance.Light.IsValid() )
			instance.Light = MakeLight( tag, origin * Units );

		instance.Light.Position = origin * Units;
		instance.Light.Rotation = rotation;

		// The engine reads a light's cookie by bindless index, which asks texture streaming for none of its mips.
		if ( instance.Light is SceneSpotLight { LightCookie: { } cookie } )
			cookie.MarkUsed( 65535 );

		// Halo's colour x intensity / D, at the self-illumination exposure of the map's camera exposure for s&box's own shaders (H3DynamicLights takes it back out).
		var (color, intensity) = tag.At( input );
		var scale = intensity * MathF.Pow( 2, stops ) / 1.4938016f / Diffusion( tag );
		instance.Light.LightColor = new Color( color.X * scale, color.Y * scale, color.Z * scale );
	}

	// Halo floors the diffusion at 1e-6 and takes a max distance of 0 or less as 5.
	static float Diffusion( LightTag tag ) => MathF.Max( tag.DistanceDiffusion, 1e-6f );

	static float Reach( LightTag tag ) => tag.MaxDistance > 0 ? tag.MaxDistance : 5;

	// A sphere light lights all round, a projective one a cone of its field of view; the shadows and gel are ours (Halo's simple lights have neither).
	SceneLight MakeLight( LightTag tag, Vector3 position )
	{
		var reach = Reach( tag ) * Units;
		SceneLight light;
		if ( tag.Projective )
		{
			var spot = new SceneSpotLight( Scene.SceneWorld, position, Color.Black );
			var fov = tag.FieldOfView > 0 ? tag.FieldOfView : 0.5f;
			var smoothness = tag.AngularSmoothness > 0 ? tag.AngularSmoothness : 1;
			var outer = Math.Clamp( fov * 0.5f, 0.01f, 1.5f ).RadianToDegree();
			spot.ConeOuter = outer;
			spot.ConeInner = outer * (1 - Math.Clamp( smoothness, 0, 1 ));
			spot.LinearAttenuation = HaloLightCode( smoothness, tag.PercentSpherical );
			if ( tag.Gel is { Address: not 0 } gel && gel.Class == BitmapTag.Class )
			{
				Texture cookie = null;
				if ( Gen3Mount.Of( gel.Cache ) is { } mount && !mount.Particles.Gels.TryGetValue( gel.Path, out cookie ) )
				{
					var texture = Texture.Load( mount.TexturePath( gel.Path ) );
					mount.Particles.Gels[gel.Path] = cookie = texture is null || texture.IsError ? null : texture;
				}
				if ( cookie is not null )
					spot.LightCookie = cookie;
			}
			light = spot;
		}
		else
		{
			light = new ScenePointLight( Scene.SceneWorld, position, reach, Color.Black );
			light.LinearAttenuation = HaloLightCode( 1, 1 );
		}

		light.Radius = reach;
		light.QuadraticAttenuation = 10000 / (Diffusion( tag ) * Units * Units);
		light.ShadowsEnabled = tag.Projective;
		light.FogLighting = SceneLight.FogLightingMode.None;
		return light;
	}

	// Marks a light as Halo's for H3DynamicLights: a linear attenuation too small to matter, holding the cone's angular smoothness in 1/16ths and percent spherical in 1/100ths.
	static float HaloLightCode( float smoothness, float spherical )
	{
		var s = Math.Clamp( (int)MathF.Round( smoothness * 16 ), 1, 1024 );
		var p = Math.Clamp( (int)MathF.Round( spherical * 100 ), 0, 100 );
		return -(1 + p + 101 * s) * 1e-13f;
	}
}
