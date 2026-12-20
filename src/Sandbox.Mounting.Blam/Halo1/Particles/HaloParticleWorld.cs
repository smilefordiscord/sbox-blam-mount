using Sandbox.Internal;
using Blam.Halo1;

namespace Sandbox.Mounting.Blam.Halo1;

// Halo CE's particles, particle systems and effect lights, simulated and drawn the way Halo does it. Particles belong to the world, so they outlive the effect that made them unless they stay attached.
sealed partial class HaloParticleWorld : Component, Component.ExecuteInEditor, IPreRenderSubscriber
{
	// One of Halo's game ticks, which effects run at.
	const float Tick = 1 / 30f;

	// Longest step a frame takes: a hitch doesn't throw particles through walls.
	const float MaxFrameTime = 0.1f;

	const float Units = HaloCeMount.WorldScale;

	readonly ParticleRandom _random = new();
	readonly EffectRoots _roots = new( HaloEffects.RootTag );
	float _tickTime;

	// Time the last frame's update and the last view's draw took, for checking the cost.
	internal float UpdateMilliseconds;
	internal float DrawMilliseconds;
	internal int DrawRuns;
	internal int DrawQuads;
	float _now;
	int _frame;

	protected override void OnEnabled()
	{
		ClearRender();
		MakeClampMaterials();
	}

	protected override void OnDisabled()
	{
		foreach ( var light in _lights )
			light.Destroy();
		_lights.Clear();
		_effects.Clear();
		_effectsByRoot.Clear();
		_systems.Clear();
		ClearParticles();
		ClearRender();
	}

	// Runs after the components' updates, so an effect spawned this frame starts this frame.
	protected override void OnPreRender()
	{
		var timer = System.Diagnostics.Stopwatch.StartNew();
		var dt = Math.Clamp( Time.Delta, 0, MaxFrameTime );
		_now += dt;
		_frame++;
		Traces = 0;

		try
		{
			Discover();
			UpdateWater();

			// Effects run at Halo's tick; particles and systems move every frame.
			_tickTime += dt;
			while ( _tickTime >= Tick )
			{
				_tickTime -= Tick;
				UpdateEffects( Tick );
			}

			UpdateParticles( dt );
			UpdateSystems( dt );
			UpdateLights( dt );
			Snapshot();
			UpdateMilliseconds = (float)timer.Elapsed.TotalMilliseconds;
		}
		catch ( Exception e )
		{
			MccMount.Find<HaloCeMount>( "haloce" )?.Logger.Warning( e, $"Halo particles: {e.Message}" );
		}
	}

	// Starts effects spawned since the last frame.
	void Discover() => _roots.Discover( Scene, _frame, go => _effectsByRoot.ContainsKey( go ) || _systemsByRoot.ContainsKey( go ), go => Start( go ) );

	// Starts what a root's token names. False if it names nothing that plays.
	bool Start( GameObject root, Vector3 velocity = default )
	{
		string token = null;
		foreach ( var tag in root.Tags.TryGetAll() )
		{
			if ( HaloEffectLibrary.IsToken( tag ) && root.Tags.Has( tag, false ) )
			{
				token = tag;
				break;
			}
		}

		if ( token is null )
			return false;

		switch ( HaloEffectLibrary.Get( token ) )
		{
			case HaloEffectDefinition effect:
				StartEffect( effect, root, velocity );
				return true;

			case HaloSystemDefinition system:
				StartAttachedSystem( system, root );
				return true;

			default:
				return false;
		}
	}

	// The child a game drives an effect through (see ControlsName).
	static GameObject FindControls( GameObject root ) => EffectControls.Find( root, HaloEffects.ControlsName );

	// Halo's scales A and B, and CE's change color in the controls' scale (white without controls).
	static (float A, float B, Vector3 Color) ReadControls( GameObject controls )
	{
		var (a, b) = EffectControls.Scales( controls );
		if ( controls is null || !controls.IsValid() )
			return (a, b, Vector3.One);

		var s = controls.LocalScale;
		return (a, b, new Vector3( Math.Clamp( s.x, 0, 1 ), Math.Clamp( s.y, 0, 1 ), Math.Clamp( s.z, 0, 1 ) ));
	}

	// What carries an effect: the nearest halo_attachments root above it, else its own root.
	static EffectCarrier CarrierFor( GameObject root )
	{
		var carrier = root;
		for ( var go = root; go is not null && go is not Sandbox.Scene; go = go.Parent )
		{
			if ( go.Tags.Has( "halo_attachments", false ) )
			{
				carrier = go;
				break;
			}
		}

		return new EffectCarrier { Object = carrier };
	}

	// Watching for scenes with a Halo CE level or Halo effects.
	static readonly SceneFeature Feature = SceneFeature.Of<HaloParticleWorld>( "halo particles", typeof( HaloCeMount ),
		scene => scene.FindAllWithTag( MovingObjectLights.MapTag ).Any() || scene.FindAllWithTag( HaloEffects.RootTag ).Any(),
		"Couldn't add Halo particles", prefabScenes: false );

	public static void Watch() => SceneWatcher.Watch( Feature );
}
