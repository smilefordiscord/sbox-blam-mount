using Blam.Gen3;
using Blam.Gen3.Tags;

namespace Sandbox.Mounting.Blam.Gen3;

// Lights dynamic Halo 3 models spawned at runtime on a Halo 3 map (first-person arms & weapons, third-person held/dropped weapons,
// spawned equipment, projectiles, characters, vehicles) from the map's lightmap probes, nearest baked cubemap, and scene exposure/fog.
// Static scenario-placed objects are handled once by Gen3ObjectLighting.ApplyOnce (Gen3ObjectRecords); everything else using
// halo3_shader is tracked here so moving objects and viewmodels receive proper HDR probes instead of falling back to H3NeutralLight().
sealed class Gen3DynamicObjectLights
{
	// World units an object moves before resampling the lightmap, and past which it snaps immediately.
	const float ResampleDistance = 0.05f;
	const float JumpDistance = 5f;
	// Smoothness of probe transition in 1/seconds (matches Halo 3's dynamic object lighting blend).
	const float EaseRate = 10f;

	sealed class Entry
	{
		public int Frame;
		public bool Built;
		public bool HasTarget;
		public bool SceneLookSet;
		public System.Numerics.Vector3 Center;
		public System.Numerics.Vector3 SampledAt;
		public LightProbe Target;
		public readonly System.Numerics.Vector3[] Coefficients = new System.Numerics.Vector3[9];
		public System.Numerics.Vector3 DominantDirection;
		public System.Numerics.Vector3 DominantIntensity;
		public Gen3Cubemap Cubemap;
		public Gen3Cubemap AppliedCubemap;

		// The light objects resting on this one take (Gen3ObjectHits).
		public Gen3ObjectHits.Light Light;
	}

	readonly Dictionary<ModelRenderer, Entry> _lit = new();
	readonly List<ModelRenderer> _gone = new();
	readonly List<(System.Numerics.Vector3 Position, LightProbe Probe)> _airProbes = new();
	readonly List<(System.Numerics.Vector3 Position, Gen3Cubemap Cubemap)> _cubemaps = new();
	CacheFile _cache;
	LightmapSampler _sampler;
	LightProbe _sky;
	double _lastTime = -1;
	int _frame;

	public void Update( Scene scene, CacheFile cache, CameraComponent camera )
	{
		if ( cache != _cache )
			LoadMap( cache );

		var now = RealTime.Now;
		var dt = _lastTime < 0 ? 0f : (float)Math.Clamp( now - _lastTime, 0, 0.1 );
		_lastTime = now;
		_frame++;

		var frustum = camera?.GetFrustum();

		foreach ( var renderer in scene.GetAllComponents<ModelRenderer>() )
		{
			if ( !renderer.IsValid() || !renderer.Active || renderer.Model is not { IsError: false } )
				continue;
			if ( Gen3ObjectLighting.IsRecorded( scene, renderer ) )
				continue;
			if ( !Gen3ObjectRecords.HasHalo3Shader( renderer ) )
				continue;

			if ( !_lit.TryGetValue( renderer, out var entry ) )
				_lit[renderer] = entry = new Entry();
			entry.Frame = _frame;

			var overlay = renderer.RenderOptions.Overlay
				|| renderer.GameObject.Tags.Has( "viewmodel" )
				|| renderer.GameObject.Tags.Has( "firstperson" );
			if ( !scene.IsEditor && !overlay && frustum is { } f && !f.IsInside( renderer.Bounds, true ) )
				continue;

			UpdateRenderer( renderer, entry, cache, camera, overlay, dt );
		}

		foreach ( var (renderer, entry) in _lit )
		{
			if ( entry.Frame != _frame )
				_gone.Add( renderer );
		}
		foreach ( var renderer in _gone )
			_lit.Remove( renderer );
		_gone.Clear();
	}

	void LoadMap( CacheFile cache )
	{
		_cache = cache;
		_sampler = LightmapSampler.For( cache );
		_airProbes.Clear();
		_cubemaps.Clear();
		_lit.Clear();

		var scenario = new ScenarioTag( cache.Scenario );
		try
		{
			_sky = ScenarioObjectsBuilder.SkyLighting( scenario );
		}
		catch ( Exception )
		{
			_sky = null;
		}

		try
		{
			if ( ScenarioLightmapProbes.For( scenario, _sky ) is { } probes )
			{
				foreach ( var air in probes.AirProbes )
				{
					if ( !air.Probe.IsZero )
						_airProbes.Add( (air.Position, air.Probe) );
				}
			}
		}
		catch ( Exception )
		{
		}

		try
		{
			var bsps = new ScenarioStructureBsps( cache );
			foreach ( var reference in bsps.SceneBsps )
			{
				if ( reference.Cubemaps is null )
					continue;
				var images = BitmapTag.ImagesOf( reference.Cubemaps ).Count;
				for ( var k = 0; k < Math.Min( images, bsps.CubemapPoints.Count ); k++ )
					_cubemaps.Add( (bsps.CubemapPoints[k], new Gen3Cubemap( reference.Cubemaps, k )) );
			}
		}
		catch ( Exception )
		{
		}
	}

	void UpdateRenderer( ModelRenderer renderer, Entry entry, CacheFile cache, CameraComponent camera, bool overlay, float dt )
	{
		if ( !entry.SceneLookSet && Gen3Mount.Of( cache ) is { } mount )
		{
			mount.Materials.SetSceneLook( renderer.Attributes, cache, writeFog: false );
			entry.SceneLookSet = true;
		}

		System.Numerics.Vector3 center;
		float radius;
		if ( overlay && camera is not null )
		{
			// First-person viewmodels live near the camera in overlay space; sample the map at the player's torso/eye position.
			var p = (camera.WorldPosition - Vector3.Up * 12f) / Halo3Mount.WorldScale;
			center = new System.Numerics.Vector3( p.x, p.y, p.z );
			radius = 0.35f;
		}
		else
		{
			var bounds = renderer.Bounds;
			var validBounds = bounds.Size.LengthSquared > 1e-4f;
			var p = (validBounds ? bounds.Center : renderer.WorldPosition) / Halo3Mount.WorldScale;
			center = new System.Numerics.Vector3( p.x, p.y, p.z );
			// Half-height starts the downward lightmap ray at the top of the object without poking through ceilings on wide props/vehicles.
			radius = MathF.Max( 0.25f, validBounds ? bounds.Size.z * 0.5f / Halo3Mount.WorldScale : 0.25f );
		}

		var moved = System.Numerics.Vector3.Distance( center, entry.Center );
		var jumped = !entry.Built || moved > JumpDistance;

		if ( jumped || System.Numerics.Vector3.Distance( center, entry.SampledAt ) >= ResampleDistance )
		{
			if ( SampleProbe( renderer, overlay, center, radius ) is { } probe )
			{
				entry.Target = probe;
				entry.HasTarget = true;
			}
			entry.Cubemap = NearestCubemap( center );
			entry.SampledAt = center;
		}

		entry.Center = center;

		if ( entry.HasTarget )
		{
			var target = entry.Target;
			var snap = jumped || dt <= 0f;
			var blend = snap ? 1f : 1f - MathF.Exp( -EaseRate * dt );
			var changed = snap;

			for ( var k = 0; k < 9; k++ )
			{
				var next = snap ? target.Coefficients[k]
					: System.Numerics.Vector3.Lerp( entry.Coefficients[k], target.Coefficients[k], blend );
				if ( System.Numerics.Vector3.DistanceSquared( next, entry.Coefficients[k] ) > 1e-8f )
					changed = true;
				entry.Coefficients[k] = next;
			}

			var nextDir = snap ? target.DominantDirection
				: System.Numerics.Vector3.Lerp( entry.DominantDirection, target.DominantDirection, blend );
			if ( nextDir.LengthSquared() > 1e-6f )
				nextDir = System.Numerics.Vector3.Normalize( nextDir );
			var nextInt = snap ? target.DominantIntensity
				: System.Numerics.Vector3.Lerp( entry.DominantIntensity, target.DominantIntensity, blend );
			if ( System.Numerics.Vector3.DistanceSquared( nextDir, entry.DominantDirection ) > 1e-6f
				|| System.Numerics.Vector3.DistanceSquared( nextInt, entry.DominantIntensity ) > 1e-8f )
				changed = true;
			entry.DominantDirection = nextDir;
			entry.DominantIntensity = nextInt;

			if ( changed )
			{
				Gen3Lightmap.SetProbe( renderer.Attributes, entry.Coefficients );
				var hasSun = nextDir.LengthSquared() > 1e-6f && nextInt.LengthSquared() > 0 ? 1f : 0f;
				renderer.Attributes.Set( "Halo3ProbeSun", new Vector4( nextDir.X, nextDir.Y, nextDir.Z, hasSun ) );
				renderer.Attributes.Set( "Halo3ProbeSunColor", new Vector4( nextInt.X, nextInt.Y, nextInt.Z, 0f ) );
				entry.Light ??= Gen3ObjectHits.Of( renderer );
				entry.Light.Coefficients = entry.Coefficients;
				entry.Light.DominantDirection = nextDir;
				entry.Light.DominantIntensity = nextInt;
			}
			entry.Built = true;
		}

		if ( entry.Cubemap is not null && !Equals( entry.Cubemap, entry.AppliedCubemap ) )
		{
			Gen3Lightmap.SetCubemap( renderer.Attributes, entry.Cubemap );
			entry.AppliedCubemap = entry.Cubemap;
		}
	}

	LightProbe SampleProbe( ModelRenderer renderer, bool overlay, System.Numerics.Vector3 center, float radius )
	{
		// A ray that meets another lit Halo object first takes that object's light; view models keep the lightmap.
		if ( !overlay && Gen3ObjectHits.Probe( renderer.Scene, _cache, _sampler, renderer.GameObject, center, radius ) is { } hit )
			return hit;
		if ( _sampler?.SampleObject( center, radius ) is { } sample )
			return sample.ToProbe();
		if ( _sky is not null )
			return _sky;
		return _airProbes.Count == 0 ? null
			: _airProbes.MinBy( p => System.Numerics.Vector3.DistanceSquared( p.Position, center ) ).Probe;
	}

	Gen3Cubemap NearestCubemap( System.Numerics.Vector3 position ) =>
		_cubemaps.Count == 0 ? null
			: _cubemaps.MinBy( c => System.Numerics.Vector3.DistanceSquared( c.Position, position ) ).Cubemap;
}
