using Sandbox.Internal;

namespace Sandbox.Mounting.Blam.Gen3;

// Halo 3's effects and particles, run by the mount itself (the user's call for Halo 2, kept for Halo 3): effects and particles step at Halo's 30 Hz tick and are drawn between their last two ticks.
// Prefabs and scenes only carry engine components, so an effect root is marked (Gen3ParticleEffects) and this, added to the scene by Watch, plays it. The rules follow MCC's particle compute shaders and the tags.
[Alias( "Halo3ParticleWorld" )]
sealed partial class Gen3ParticleWorld : Component, Component.ExecuteInEditor, IPreRenderSubscriber
{
	const float Tick = 1 / 30f;

	// Longest a frame catches up (seconds of real time, in 30 Hz ticks). The editor renders on demand, so the time since its last frame is real time the effects should have run.
	const float MaxFrameTime = 1f;

	readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
	double _lastFrame = -1;

	const float Units = Halo3Mount.WorldScale;

	readonly ParticleRandom _random = new();

	readonly EffectRoots _roots = new( Gen3ParticleEffects.RootTag, replayWhenInactive: true );

	float _tickTime;
	float _now;
	int _frame;

	// Seconds of game time, Halo's "game time" input.
	float _gameTime;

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
		// The draw objects first: the lists they hang off are cleared after.
		ClearRender();
		_effects.Clear();
		_effectsByRoot.Clear();
		_systems.Clear();
		_particleCount = 0;
		_volumes.Clear();
		_volumesByKey.Clear();
		ClearLights();
		ClearBeamsAndContrails();
		ClearCheapParticles();
		ClearWaterRipples();
		ClearShieldImpacts();
	}

	// After the components' updates, so an effect spawned this frame starts this frame.
	protected override void OnPreRender()
	{
		var timer = System.Diagnostics.Stopwatch.StartNew();

		// Real time, not Time.Delta: in the editor frames come only when something redraws.
		var clock = _clock.Elapsed.TotalSeconds;
		var dt = _lastFrame < 0 ? 0 : (float)Math.Clamp( clock - _lastFrame, 0, MaxFrameTime );
		_lastFrame = clock;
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
				_ticks++;
				UpdateEffects( Tick );
				UpdateSystems( Tick );
				UpdateBeamsAndContrails( Tick );
				UpdateCheapParticles( Tick );
				UpdateWaterRipples( Tick );
				UpdateShieldImpacts( Tick );
			}

			Snapshot( _tickTime / Tick );
			SnapshotBeamsAndContrails( _tickTime / Tick );
			WriteDistortion();
			UpdateMilliseconds = (float)timer.Elapsed.TotalMilliseconds;
		}
		catch ( Exception e )
		{
			Gen3Mount.First?.Logger.Warning( e, $"Halo 3 particles: {e.Message}" );
		}
	}

	// Starts effects spawned since the last frame.
	void Discover() => _roots.Discover( Scene, _frame, _effectsByRoot.ContainsKey, Start );

	// Starts the effect a root's token names; false if it names none.
	bool Start( GameObject root )
	{
		var tags = root.Tags.TryGetAll().ToList();
		var map = tags.FirstOrDefault( t => t.StartsWith( Gen3ParticleEffects.MapTagPrefix, StringComparison.Ordinal ) )?[Gen3ParticleEffects.MapTagPrefix.Length..];
		foreach ( var tag in tags )
		{
			if ( Gen3ParticleLibrary.IsToken( tag ) && Gen3ParticleLibrary.Of( tag )?.Get( tag, map, root.Tags.Has( Gen3ParticleEffects.FirstPersonTag ) ) is { } effect )
			{
				StartEffect( effect, root, null );
				return true;
			}
		}

		return false;
	}

	// Watching for scenes with Gen3 effects; every Gen3 mount shares it.
	static readonly SceneFeature Feature = SceneFeature.Of<Gen3ParticleWorld>( "halo 3 particles", null, scene => scene.FindAllWithTag( Gen3ParticleEffects.RootTag ).Any(), "Couldn't add Halo 3 particles", prefabScenes: false );

	public static void Watch() => SceneWatcher.Watch( Feature );
}
