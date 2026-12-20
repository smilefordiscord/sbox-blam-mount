using Blam.Gen3;
using Blam.Gen3.Tags;
using CeLight = Blam.Halo1.ObjectLight;
using CeShape = Blam.Halo1.ObjectLightingShape;
using CeLighting = Blam.Halo1.MovingObjectLighting;
using H2Light = Blam.Halo2.ObjectLight;
using H2Shape = Sandbox.Mounting.Blam.Halo2.MovingObjectLights.ObjectShape;

namespace Sandbox.Mounting.Blam.Gen3;

// Lights the Halo CE and Halo 2 models a game puts on a Halo 3 map (Sandbox's CE and Halo 2 weapons, their view models, and spawned objects) from that map: the lightmap under the object's bounding sphere as MCC samples it for an object without a baked probe (else the sky model's lighting), turned into halo1_model's or halo2_opaque's ambient, main and bounce lights, eased as Halo CE eases a moving object's light.
sealed class Gen3CeObjectLights
{
	const string ScaleAttribute = "HaloObjectLightScale";

	// World units an object moves before it's sampled again, and past which in one frame it has jumped and takes its new light at once.
	const float ResampleDistance = 0.05f;
	const float JumpDistance = 5;

	sealed class Lit
	{
		public CeShape CeShape;
		public H2Shape H2Shape;
		public int Frame;
		public bool Built;
		public bool HasTarget;
		public bool Visible;
		public System.Numerics.Vector3 Center;
		public System.Numerics.Vector3 SampledAt;
		public CeLight Target;
		public CeLight Light;
		public CeLight? Applied;

		// How far past Halo CE's range of 1 the light goes (the shader's HaloObjectLightScale): the lights are handed over divided by it.
		public float TargetScale = 1;
		public float Scale = 1;
		public float AppliedScale = -1;
	}

	readonly Dictionary<ModelRenderer, Lit> _lit = new();
	readonly List<ModelRenderer> _gone = new();
	CacheFile _cache;
	LightmapSampler _sampler;
	LightProbe _sky;
	float _scale;
	double _lastTime = -1;
	int _frame;

	public void Update( Scene scene, CacheFile cache, CameraComponent camera )
	{
		if ( cache != _cache )
		{
			_cache = cache;
			_sampler = LightmapSampler.For( cache );
			try
			{
				_sky = ScenarioObjectsBuilder.SkyLighting( new ScenarioTag( cache.Scenario ), spherical: true );
			}
			catch ( Exception )
			{
				_sky = null;
			}
			// As Gen3ProbeVolume: the light in s&box's albedo x light terms at the map's exposure.
			_scale = MathF.Pow( 2, Gen3Mount.Of( cache )?.Materials.CameraExposure( cache ) ?? LightmapBrightness.DefaultExposureStops ) / 1.4938016f;
			_lit.Clear();
		}

		var now = RealTime.Now;
		var seconds = _lastTime < 0 ? 0 : (float)Math.Clamp( now - _lastTime, 0, 0.1 );
		_lastTime = now;
		_frame++;
		var frustum = camera?.GetFrustum();

		foreach ( var renderer in scene.GetAllComponents<ModelRenderer>() )
		{
			if ( !renderer.IsValid() || !renderer.Active || renderer.Model is not { } model )
				continue;

			var ceShape = Halo1.MovingObjectLights.LightingShapeOf( model );
			var h2Shape = ceShape is null ? Halo2.MovingObjectLights.LightingShapeOf( model ) : null;
			if ( ceShape is null && h2Shape is null )
				continue;

			if ( !_lit.TryGetValue( renderer, out var lit ) || lit.CeShape != ceShape || lit.H2Shape != h2Shape )
				_lit[renderer] = lit = new Lit { CeShape = ceShape, H2Shape = h2Shape };
			lit.Frame = _frame;

			var visible = renderer.RenderOptions.Overlay || frustum is not { } f || f.IsInside( renderer.Bounds, true );
			Light( renderer, lit, visible, seconds );
		}

		// Renderers no longer here go back to the shader's own lighting.
		foreach ( var (renderer, lit) in _lit )
		{
			if ( lit.Frame != _frame )
				_gone.Add( renderer );
		}
		foreach ( var renderer in _gone )
		{
			_lit.Remove( renderer );
			if ( renderer.IsValid() )
				Halo2ModelLighting.Release( renderer.Attributes );
		}
		_gone.Clear();
	}

	void Light( ModelRenderer renderer, Lit lit, bool visible, float seconds )
	{
		var center = (System.Numerics.Vector3)((lit.CeShape is not null
			? Halo1.MovingObjectLights.Center( renderer, lit.CeShape )
			: Halo2.MovingObjectLights.Center( renderer, lit.H2Shape )) / Halo3Mount.WorldScale);
		var radius = lit.CeShape?.Radius ?? lit.H2Shape.Radius;
		var moved = System.Numerics.Vector3.Distance( center, lit.Center );
		var jumped = !lit.Built || moved > JumpDistance;

		if ( jumped || System.Numerics.Vector3.Distance( center, lit.SampledAt ) >= ResampleDistance )
		{
			if ( Sample( renderer, center, radius ) is var (target, scale) )
			{
				lit.Target = target;
				lit.TargetScale = scale;
				lit.HasTarget = true;
			}
			lit.SampledAt = center;
		}

		// Nothing to light it by yet (no lightmap under it, no sky model): the shader keeps its own.
		if ( !lit.HasTarget )
		{
			lit.Center = center;
			lit.Visible = visible;
			return;
		}

		// Halo CE moves the light toward a new sample only while the object moves and stays drawn; otherwise it takes it at once.
		if ( jumped || !lit.Visible )
		{
			lit.Light = lit.Target;
			lit.Scale = lit.TargetScale;
		}
		else if ( moved > 1e-4f )
		{
			var step = CeLighting.MaximumChangePerSecond * seconds;
			lit.Light = CeLighting.Step( lit.Light, lit.Target, step );
			lit.Scale += Math.Clamp( lit.TargetScale - lit.Scale, -step * lit.Scale, step * lit.Scale );
		}

		lit.Built = true;
		lit.Center = center;
		lit.Visible = visible;

		if ( lit.Applied is { } applied && CeLighting.Difference( applied, lit.Light ) < 1e-5f && MathF.Abs( lit.AppliedScale - lit.Scale ) < 1e-5f )
			return;

		if ( lit.CeShape is not null )
		{
			CeModelLighting.Apply( renderer.Attributes, lit.Light );
			renderer.Attributes.Set( ScaleAttribute, lit.Scale );
		}
		else
		{
			// halo2_opaque doubles its object light (min( 2 albedo light, 1 )) where halo1_model doesn't.
			var h2 = new H2Light( lit.Light.Ambient * 0.5f, lit.Light.Light0 * 0.5f, lit.Light.ToLight0, lit.Light.Light1 * 0.5f, lit.Light.ToLight1 );
			Halo2ModelLighting.Apply( renderer.Attributes, h2, lit.Scale );
		}
		lit.Applied = lit.Light;
		lit.AppliedScale = lit.Scale;
	}

	(CeLight Light, float Scale)? Sample( ModelRenderer renderer, System.Numerics.Vector3 center, float radius )
	{
		// A ray that meets another lit Halo object first takes its light; view models keep the lightmap.
		var hit = renderer.RenderOptions.Overlay ? null : Gen3ObjectHits.Probe( renderer.Scene, _cache, _sampler, renderer.GameObject, center, radius );
		var sample = hit is null ? _sampler?.SampleObject( center, radius ) : null;
		if ( sample is { Vmf: true } || (hit is not null && _sampler.IsVmf) )
		{
			// Reach's vMF probe: its main light the analytic light, else the lobe.
			var light = hit ?? sample.Value.ToProbe();
			var main = light.DominantIntensity != System.Numerics.Vector3.Zero ? light.DominantDirection : light.Coefficients[0];
			return ToCe( n => ReachVmf.IrradianceToward( light, n ), main, _scale );
		}
		var probe = hit ?? sample?.ToProbe() ?? _sky;
		return probe is null ? null : ToCe( n => LightmapSample.IrradianceToward( probe.Coefficients, n ), probe.DominantDirection, _scale );
	}

	// Halo CE's object light for a probe (its irradiance over pi toward a direction): the main light along the dominant direction and the bounce light opposite, each the probe's light that way above its light from the sides (the ambient), all in Halo CE's gamma space, since halo1_model adds them there and lights albedo x light as a whole. Light past 1 (Halo 3's sun at the map's exposure) is handed over divided by its brightest channel, which comes back as the scale.
	static (CeLight Light, float Scale) ToCe( Func<System.Numerics.Vector3, System.Numerics.Vector3> irradiance, System.Numerics.Vector3 dominant, float scale )
	{
		var d = dominant.LengthSquared() > 1e-6f ? System.Numerics.Vector3.Normalize( dominant ) : System.Numerics.Vector3.UnitZ;
		var u = System.Numerics.Vector3.Normalize( System.Numerics.Vector3.Cross( d, MathF.Abs( d.Z ) < 0.9f ? System.Numerics.Vector3.UnitZ : System.Numerics.Vector3.UnitX ) );
		var v = System.Numerics.Vector3.Cross( d, u );

		System.Numerics.Vector3 Toward( System.Numerics.Vector3 n ) => System.Numerics.Vector3.Max( irradiance( n ), System.Numerics.Vector3.Zero ) * scale;

		var sides = (Toward( u ) + Toward( -u ) + Toward( v ) + Toward( -v )) * 0.25f;
		var main = Toward( d );
		var bounce = Toward( -d );
		var peak = MathF.Max( 1, MathF.Max( Max( sides ), MathF.Max( Max( main ), Max( bounce ) ) ) );

		var ambient = Gamma( sides / peak );
		var light0 = System.Numerics.Vector3.Max( Gamma( main / peak ) - ambient, System.Numerics.Vector3.Zero );
		var light1 = System.Numerics.Vector3.Max( Gamma( bounce / peak ) - ambient, System.Numerics.Vector3.Zero );

		return (new CeLight( ambient, light0, d, light1, -d, CeModelLighting.GroundReflection( ambient, light0 ) ), peak);
	}

	static float Max( System.Numerics.Vector3 v ) => MathF.Max( v.X, MathF.Max( v.Y, v.Z ) );

	// Linear light to halo1_model's gamma space (its LinearToHalo), clamped to 1 as it clamps the light.
	static System.Numerics.Vector3 Gamma( System.Numerics.Vector3 c ) => new( Gamma( c.X ), Gamma( c.Y ), Gamma( c.Z ) );

	static float Gamma( float c )
	{
		c = Math.Clamp( c, 0, 1 );
		return c <= 0.0031308f ? c * 12.92f : 1.055f * MathF.Pow( c, 1 / 2.4f ) - 0.055f;
	}

}
