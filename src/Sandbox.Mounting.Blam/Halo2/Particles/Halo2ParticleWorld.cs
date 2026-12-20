using Sandbox.Internal;

namespace Sandbox.Mounting.Blam.Halo2;

// Halo 2's effects and particles, run the way Halo 2 runs them: effects and particles step at Halo's 30 Hz tick and are drawn between their last two ticks.
// Prefabs and scenes only carry engine components, so an effect root is marked (Halo2ParticleEffects) and this, added to the scene by Watch, plays it.
sealed partial class Halo2ParticleWorld : Component, Component.ExecuteInEditor, IPreRenderSubscriber
{
	const float Tick = 1 / 30f;

	// Longest a frame steps: a hitch doesn't throw particles through walls or run hundreds of ticks.
	const float MaxFrameTime = 0.1f;

	const float Units = Halo2Mount.WorldScale;

	readonly ParticleRandom _random = new();

	readonly EffectRoots _roots = new( Halo2ParticleEffects.RootTag );

	float _tickTime;
	float _now;
	int _frame;

	// What the last frame cost (milliseconds) and drew, for checking.
	internal float UpdateMilliseconds;
	internal int ParticleCount;

	protected override void OnEnabled()
	{
		ClearRender();
		_views.Start( Scene.SceneWorld );
	}

	protected override void OnDisabled()
	{
		_effects.Clear();
		_effectsByRoot.Clear();
		_systems.Clear();
		_particleCount = 0;
		ClearRender();
		ClearDecals();
		DeleteDecalLayers();
	}

	// After the components' updates, so an effect spawned this frame starts this frame.
	protected override void OnPreRender()
	{
		var timer = System.Diagnostics.Stopwatch.StartNew();
		var dt = Math.Clamp( Time.Delta, 0, MaxFrameTime );
		_now += dt;
		_frame++;

		try
		{
			Discover();
			_views.Update( Scene );

			_tickTime += dt;
			while ( _tickTime >= Tick )
			{
				_tickTime -= Tick;
				_gameTime += Tick;
				UpdateEffects( Tick );
				UpdateSystems( Tick );
				UpdateDecals();
			}

			Snapshot( _tickTime / Tick );
			SnapshotDecals();
			UpdateMilliseconds = (float)timer.Elapsed.TotalMilliseconds;
		}
		catch ( Exception e )
		{
			MccMount.Find<Halo2Mount>( "halo2" )?.Logger.Warning( e, $"Halo 2 particles: {e.Message}" );
		}
	}

	// Seconds of game time, Halo's "game time" input.
	float _gameTime;

	// Starts effects spawned since the last frame.
	void Discover() => _roots.Discover( Scene, _frame, _effectsByRoot.ContainsKey, Start );

	// Starts the effect a root's token names; false if it names none.
	bool Start( GameObject root )
	{
		foreach ( var tag in root.Tags.TryGetAll() )
		{
			if ( Halo2ParticleLibrary.IsToken( tag ) && Halo2ParticleLibrary.Get( tag ) is { } effect )
			{
				StartEffect( effect, root, null );
				return true;
			}
		}

		return false;
	}

	// Watching for scenes with Halo 2 effects.
	static readonly SceneFeature Feature = SceneFeature.Of<Halo2ParticleWorld>( "halo 2 particles", typeof( Halo2Mount ), scene => scene.FindAllWithTag( Halo2ParticleEffects.RootTag ).Any(), "Couldn't add Halo 2 particles", prefabScenes: false );

	public static void Watch() => SceneWatcher.Watch( Feature );
}
