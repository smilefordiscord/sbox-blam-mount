using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Blam.Halo3;
using Blam.Halo3.Tags;
using Blam.HaloScript;

namespace Sandbox.Mounting.Blam.Halo3;

// The level's own HaloScript run at Halo's 30 Hz tick, for what a multiplayer map scripts by itself: Icebox's Hornet flyover and train, Waterfall's Longswords and Pelicans.
// At map load the scripts are translated to C# and compiled off the main thread (LevelScriptCompiler, cached per user), then run as a LevelScript on Halo3ScriptHost's built-ins.
// AdvanceTo runs whole ticks up to a tick count, so every machine given the same seed and tick shows the same thing; a map whose scripts don't compile logs once and runs none.
sealed class Halo3LevelScript : IDisposable
{
	const float TickSeconds = 1 / 30f;

	// Frames to wait for the animated objects to be measured in their rest pose before the scripts start anyway.
	const int MaxBindFrames = 120;

	static readonly ConditionalWeakTable<CacheFile, HashSet<string>> Animated = new();

	// The names of the objects the scenario's scripts play scenery animations on.
	public static HashSet<string> AnimatedObjects( CacheFile cache )
	{
		lock ( Animated )
		{
			if ( Animated.TryGetValue( cache, out var known ) )
				return known;
			HashSet<string> names;
			try
			{
				names = ScenarioScripts.Read( cache.Scenario ).AnimatedObjects();
			}
			catch ( Exception e )
			{
				Halo3Mount.Current?.Logger.Warning( e, $"{cache.Name}: couldn't read the scenario's scripts: {e.Message}" );
				names = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
			}
			Animated.AddOrUpdate( cache, names );
			return names;
		}
	}

	readonly CacheFile _cache;
	readonly int _seed;
	readonly Halo3ScriptHost _host;
	readonly HashSet<string> _animated;
	Task<LevelScriptCompiler.Result> _build;
	LevelScript _level;
	AssemblyLoadContext _context;
	bool _failed;
	bool _bound;
	int _bindFrames;
	float _tickTime;
	int _clockTick;

	Halo3LevelScript( CacheFile cache, Scene scene, int seed, ScenarioScripts scripts )
	{
		_cache = cache;
		_seed = seed;
		_host = new Halo3ScriptHost( cache, scene );
		_animated = AnimatedObjects( cache );
		var map = System.IO.Path.GetFileNameWithoutExtension( cache.FilePath );
		var directory = LevelScriptCompiler.DefaultCacheDirectory;
		_build = Task.Run( () => LevelScriptCompiler.For( scripts, map, directory ) );
	}

	// The scripts of the map, or null when there are none to run; seed is the scripts' only source of randomness.
	public static Halo3LevelScript For( CacheFile cache, Scene scene, int seed )
	{
		var scripts = ScenarioScripts.Read( cache.Scenario );
		return scripts.IsEmpty ? null : new Halo3LevelScript( cache, scene, seed, scripts );
	}

	// Ticks the scripts have run.
	public int Tick => _level?.Tick ?? 0;

	// Runs whole ticks until the scripts have run tick of them (any jump, for a late joiner), then shows the result; call every frame. Until the scripts are compiled and the animated objects bound, nothing runs and the next call catches up.
	public void AdvanceTo( int tick )
	{
		if ( !Ready() )
			return;
		while ( _level.Tick < tick )
			_level.Update();
		_host.Present();
	}

	// Runs the scripts on a local clock from when they're ready.
	public void Update( float dt )
	{
		if ( !Ready() )
			return;
		_tickTime += dt;
		while ( _tickTime >= TickSeconds )
		{
			_tickTime -= TickSeconds;
			_clockTick++;
		}
		AdvanceTo( _clockTick );
	}

	bool Ready()
	{
		if ( _level is not null )
			return true;
		if ( _failed || _build is null )
			return false;

		// The animated objects' sites are measured against their nodes in the rest pose, before anything plays.
		if ( !_bound )
			_bound = _host.BindAnimated( _animated ) || ++_bindFrames >= MaxBindFrames;
		if ( !_build.IsCompleted || !_bound )
			return false;

		try
		{
			var result = _build.GetAwaiter().GetResult();
			_context = result.Context;
			_level = (LevelScript)Activator.CreateInstance( result.Type, _host, _seed );
			Halo3Mount.Current?.Logger.Info( result.Cached
				? $"{_cache.Name}: scripts loaded from the cache ({result.Key}, {result.LoadMs:0} ms)"
				: $"{_cache.Name}: scripts translated ({result.Stats.Threads} threads, {result.Stats.Statics} static scripts, {result.TranslateMs:0} ms) and compiled ({result.CompileMs:0} ms) into {result.Key}" );
			return true;
		}
		catch ( Exception e )
		{
			_failed = true;
			Halo3Mount.Current?.Logger.Warning( $"{_cache.Name}: the level's scripts won't run: {e.Message}" );
			Dispose();
			return false;
		}
	}

	// Drops the compiled scripts so their context can be unloaded.
	public void Dispose()
	{
		_level = null;
		if ( _context is not null )
		{
			_context.Unload();
			_context = null;
		}
		else if ( _build is { IsCompleted: false } )
			_build.ContinueWith( t => t.Result.Context.Unload(), TaskContinuationOptions.OnlyOnRanToCompletion );
		_build = null;
	}
}
