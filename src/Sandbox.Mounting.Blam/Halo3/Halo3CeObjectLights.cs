using Blam.Halo3;
using Blam.Halo3.Tags;
using CeLight = Blam.Halo1.ObjectLight;
using CeShape = Blam.Halo1.ObjectLightingShape;
using CeLighting = Blam.Halo1.MovingObjectLighting;

namespace Sandbox.Mounting.Blam.Halo3;

// Lights the Halo CE models a game puts on a Halo 3 map (Sandbox's CE weapons and their view models) from that map: the lightmap under the CE object's bounding sphere as MCC samples it for an object without a baked probe (else the sky model's lighting), turned into halo1_model's ambient, main and bounce lights, eased as Halo CE eases a moving object's light.
sealed class Halo3CeObjectLights
{
	const string AmbientAttribute = "HaloObjectAmbient";
	const string Light0Attribute = "HaloObjectLight0";
	const string ToLight0Attribute = "HaloObjectToLight0";
	const string Light1Attribute = "HaloObjectLight1";
	const string ToLight1Attribute = "HaloObjectToLight1";
	const string ReflectionAttribute = "HaloObjectReflection";
	const string ScaleAttribute = "HaloObjectLightScale";

	// World units an object moves before it's sampled again, and past which in one frame it has jumped and takes its new light at once.
	const float ResampleDistance = 0.05f;
	const float JumpDistance = 5;

	sealed class Lit
	{
		public CeShape Shape;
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
				_sky = ScenarioObjectsBuilder.SkyLighting( new ScenarioTag( cache.Scenario ) );
			}
			catch ( Exception )
			{
				_sky = null;
			}
			// As Halo3ProbeVolume: the light in s&box's albedo x light terms at the map's exposure.
			_scale = MathF.Pow( 2, Halo3Materials.CameraExposure( cache ) ) / 1.4938016f;
			_lit.Clear();
		}

		var now = RealTime.Now;
		var seconds = _lastTime < 0 ? 0 : (float)Math.Clamp( now - _lastTime, 0, 0.1 );
		_lastTime = now;
		_frame++;
		var frustum = camera?.GetFrustum();

		foreach ( var renderer in scene.GetAllComponents<ModelRenderer>() )
		{
			if ( !renderer.IsValid() || !renderer.Active || renderer.Model is not { } model || Halo1.MovingObjectLights.LightingShapeOf( model ) is not { } shape )
				continue;

			if ( !_lit.TryGetValue( renderer, out var lit ) || lit.Shape != shape )
				_lit[renderer] = lit = new Lit { Shape = shape };
			lit.Frame = _frame;

			var visible = frustum is not { } f || f.IsInside( renderer.Bounds, true );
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
			{
				renderer.Attributes.Set( AmbientAttribute, Vector4.Zero );
				renderer.Attributes.Set( ScaleAttribute, 1f );
			}
		}
		_gone.Clear();
	}

	void Light( ModelRenderer renderer, Lit lit, bool visible, float seconds )
	{
		var center = (System.Numerics.Vector3)(Halo1.MovingObjectLights.Center( renderer, lit.Shape ) / Halo3Mount.WorldScale);
		var moved = System.Numerics.Vector3.Distance( center, lit.Center );
		var jumped = !lit.Built || moved > JumpDistance;

		if ( jumped || System.Numerics.Vector3.Distance( center, lit.SampledAt ) >= ResampleDistance )
		{
			if ( Sample( center, lit.Shape.Radius ) is var (target, scale) )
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

		var light = lit.Light;
		var attributes = renderer.Attributes;
		attributes.Set( AmbientAttribute, new Vector4( (Vector3)light.Ambient, 1 ) );
		attributes.Set( Light0Attribute, (Vector3)light.Light0 );
		attributes.Set( ToLight0Attribute, (Vector3)light.ToLight0 );
		attributes.Set( Light1Attribute, (Vector3)light.Light1 );
		attributes.Set( ToLight1Attribute, (Vector3)light.ToLight1 );
		attributes.Set( ReflectionAttribute, (Vector3)light.Reflection );
		attributes.Set( ScaleAttribute, lit.Scale );
		lit.Applied = light;
		lit.AppliedScale = lit.Scale;
	}

	(CeLight Light, float Scale)? Sample( System.Numerics.Vector3 center, float radius )
	{
		var probe = _sampler?.SampleObject( center, radius )?.ToProbe() ?? _sky;
		return probe is null ? null : ToCe( probe.Coefficients, probe.DominantDirection, _scale );
	}

	// Halo CE's object light for an L2 probe: the main light along the dominant direction and the bounce light opposite, each the probe's light that way above its light from the sides (the ambient), all in Halo CE's gamma space, since halo1_model adds them there and lights albedo x light as a whole. Light past 1 (Halo 3's sun at the map's exposure) is handed over divided by its brightest channel, which comes back as the scale.
	static (CeLight Light, float Scale) ToCe( System.Numerics.Vector3[] coefficients, System.Numerics.Vector3 dominant, float scale )
	{
		var d = dominant.LengthSquared() > 1e-6f ? System.Numerics.Vector3.Normalize( dominant ) : System.Numerics.Vector3.UnitZ;
		var u = System.Numerics.Vector3.Normalize( System.Numerics.Vector3.Cross( d, MathF.Abs( d.Z ) < 0.9f ? System.Numerics.Vector3.UnitZ : System.Numerics.Vector3.UnitX ) );
		var v = System.Numerics.Vector3.Cross( d, u );

		System.Numerics.Vector3 Toward( System.Numerics.Vector3 n ) => System.Numerics.Vector3.Max( LightmapSample.IrradianceToward( coefficients, n ), System.Numerics.Vector3.Zero ) * scale;

		var sides = (Toward( u ) + Toward( -u ) + Toward( v ) + Toward( -v )) * 0.25f;
		var main = Toward( d );
		var bounce = Toward( -d );
		var peak = MathF.Max( 1, MathF.Max( Max( sides ), MathF.Max( Max( main ), Max( bounce ) ) ) );

		var ambient = Gamma( sides / peak );
		var light0 = System.Numerics.Vector3.Max( Gamma( main / peak ) - ambient, System.Numerics.Vector3.Zero );
		var light1 = System.Numerics.Vector3.Max( Gamma( bounce / peak ) - ambient, System.Numerics.Vector3.Zero );

		// Halo CE's reflection tint for the ground light C that gives this ambient and main light (0.4 C + 0.03 and C), the ground's colour taken as white (as Halo2.MovingObjectLights does).
		var ground = Saturate( (ambient + light0 - new System.Numerics.Vector3( 0.03f )) / 1.4f );
		var luminance = System.Numerics.Vector3.Dot( ground, new System.Numerics.Vector3( 0.299f, 0.587f, 0.114f ) );
		var reflection = Saturate( 2 * ground + new System.Numerics.Vector3( 0.25f ) ) * Math.Clamp( 1.5f * luminance + 0.25f, 0, 1 );

		return (new CeLight( ambient, light0, d, light1, -d, reflection ), peak);
	}

	static float Max( System.Numerics.Vector3 v ) => MathF.Max( v.X, MathF.Max( v.Y, v.Z ) );

	// Linear light to halo1_model's gamma space (its LinearToHalo), clamped to 1 as it clamps the light.
	static System.Numerics.Vector3 Gamma( System.Numerics.Vector3 c ) => new( Gamma( c.X ), Gamma( c.Y ), Gamma( c.Z ) );

	static float Gamma( float c )
	{
		c = Math.Clamp( c, 0, 1 );
		return c <= 0.0031308f ? c * 12.92f : 1.055f * MathF.Pow( c, 1 / 2.4f ) - 0.055f;
	}

	static System.Numerics.Vector3 Saturate( System.Numerics.Vector3 v ) => System.Numerics.Vector3.Clamp( v, System.Numerics.Vector3.Zero, System.Numerics.Vector3.One );
}
