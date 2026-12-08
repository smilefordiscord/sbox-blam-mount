using System.Runtime.CompilerServices;
using Blam.Halo3;
using Blam.Halo3.Tags;

namespace Sandbox.Mounting.Blam.Halo3;

// The level's own HaloScript (ScenarioScripts) run at Halo's 30 Hz tick, for what a multiplayer map scripts by itself: Icebox's Hornet flyover and train, Waterfall's Longswords and Pelicans.
// Startup scripts run once, continuous ones every tick, dormant ones once woken; each is a thread that sleeps. Only what such scripts use does anything (scenery animations, object function variables, hiding, scale); the rest evaluate to nothing.
// Objects the scripts animate are skinned from the start (ScenarioObjectsBuilder), and their effect sites (LevelEffects, tagged with their model node and scaling function) follow their nodes and go on and off with the functions the script sets.
sealed class Halo3LevelScript
{
	const float Tick = 1 / 30f;

	// Most expressions one thread evaluates in a tick before it's made to wait for the next.
	const int MaxStepsPerTick = 20000;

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

	sealed record Frame( ScenarioScripts.Script Script, object[] Values );

	sealed class Box
	{
		public object Value;
	}

	sealed class Thread
	{
		public ScenarioScripts.Script Script;
		public IEnumerator<int> Body;
		public bool Asleep;
		public bool Done;
		public int WakeTick;
		public int Steps;
	}

	// An object the scripts name, with its effect sites.
	sealed class ScriptObject
	{
		public string Name;
		public GameObject Object;
		public SkinnedModelRenderer Renderer;
		public GameObject Effects;
		public ObjectFunctionSet Functions;
		public readonly Dictionary<string, (float From, float To, float Start, float Length)> Variables = new( StringComparer.OrdinalIgnoreCase );
		public readonly List<(GameObject Go, int Node, Transform Offset)> Followers = new();
		public readonly List<(GameObject Site, string Function)> Gated = new();
		public bool Bound;
		public bool Hidden;
	}

	readonly CacheFile _cache;
	readonly Scene _scene;
	readonly ScenarioScripts _scripts;
	readonly Dictionary<string, ScenarioScripts.Script> _scriptsByName = new( StringComparer.OrdinalIgnoreCase );
	readonly object[] _globals;
	readonly List<Thread> _threads = new();
	readonly Dictionary<string, ScriptObject> _objects = new( StringComparer.OrdinalIgnoreCase );
	readonly HashSet<string> _animated;
	readonly HashSet<string> _unknown = new();
	readonly Random _random;
	Dictionary<string, TagEntry> _placements;

	int _tick;
	bool _started;
	int _bindAttempts;
	Thread _current;

	float Seconds => _tick * Tick;

	Halo3LevelScript( CacheFile cache, Scene scene, ScenarioScripts scripts, int seed )
	{
		_cache = cache;
		_scene = scene;
		_scripts = scripts;
		_random = new Random( seed );
		foreach ( var script in scripts.Scripts )
			_scriptsByName.TryAdd( script.Name, script );
		_globals = new object[scripts.Globals.Count];
		_animated = AnimatedObjects( cache );
	}

	// The scripts of the map, their random numbers drawn from seed, or null when there are none to run.
	public static Halo3LevelScript For( CacheFile cache, Scene scene, int seed )
	{
		var scripts = ScenarioScripts.Read( cache.Scenario );
		return scripts.IsEmpty ? null : new Halo3LevelScript( cache, scene, scripts, seed );
	}

	// Runs whole ticks until tick of them have run, so machines given the same tick and seed are in the same state.
	public void AdvanceTo( int tick )
	{
		if ( !_started )
		{
			// The animated objects' sites are measured against their nodes in the rest pose, before anything plays.
			if ( !BindAnimated() && ++_bindAttempts < 120 )
				return;
			Start();
		}

		while ( _tick < tick )
		{
			_tick++;
			RunThreads();
		}

		foreach ( var obj in _objects.Values )
			Keep( obj );
	}

	bool BindAnimated()
	{
		var all = true;
		foreach ( var name in _animated )
		{
			var obj = Object( name );
			if ( obj is not null && !obj.Bound )
				all = false;
		}
		return all;
	}

	void Start()
	{
		_started = true;
		for ( var i = 0; i < _globals.Length; i++ )
		{
			var box = new Box();
			try
			{
				foreach ( var _ in Eval( _scripts.Globals[i].Initial, null, box ) )
				{
				}
			}
			catch ( Exception )
			{
			}
			_globals[i] = box.Value;
		}

		foreach ( var script in _scripts.Scripts )
		{
			if ( script.Type is ScenarioScripts.ScriptType.Startup or ScenarioScripts.ScriptType.Continuous or ScenarioScripts.ScriptType.Dormant )
				_threads.Add( new Thread { Script = script, Body = Run( script ).GetEnumerator(), Asleep = script.Type == ScenarioScripts.ScriptType.Dormant } );
		}
	}

	IEnumerable<int> Run( ScenarioScripts.Script script )
	{
		do
		{
			foreach ( var wait in Eval( script.Root, null, new Box() ) )
				yield return wait;
			if ( script.Type == ScenarioScripts.ScriptType.Continuous )
				yield return 1;
		}
		while ( script.Type == ScenarioScripts.ScriptType.Continuous );
	}

	void RunThreads()
	{
		for ( var i = 0; i < _threads.Count; i++ )
		{
			var thread = _threads[i];
			if ( thread.Done || thread.Asleep || _tick < thread.WakeTick )
				continue;

			_current = thread;
			thread.Steps = 0;
			try
			{
				if ( thread.Body.MoveNext() )
					thread.WakeTick = _tick + Math.Max( thread.Body.Current, 1 );
				else
					thread.Done = true;
			}
			catch ( Exception e )
			{
				thread.Done = true;
				Halo3Mount.Current?.Logger.Warning( e, $"{_cache.Name}: script {thread.Script.Name} stopped: {e.Message}" );
			}
			_current = null;
		}
	}

	// Evaluates an expression into result, yielding the ticks it sleeps.
	IEnumerable<int> Eval( uint datum, Frame parameters, Box result )
	{
		result.Value = null;
		if ( _scripts.Get( datum ) is not { } node )
			yield break;

		if ( _current is { } thread && ++thread.Steps > MaxStepsPerTick )
		{
			thread.Steps = 0;
			yield return 1;
		}

		if ( node.IsPrimitive )
		{
			result.Value = Primitive( node, parameters );
			yield break;
		}

		var name = _scripts.FunctionName( node ) ?? "";
		var args = _scripts.Arguments( node );
		var box = new Box();

		// A call to one of the scenario's own scripts, with its parameters.
		if ( _scriptsByName.TryGetValue( name, out var script ) && script.Type is ScenarioScripts.ScriptType.Static or ScenarioScripts.ScriptType.Stub )
		{
			var values = new object[args.Count];
			for ( var i = 0; i < args.Count; i++ )
			{
				foreach ( var wait in Eval( args[i], parameters, box ) )
					yield return wait;
				values[i] = box.Value;
			}
			foreach ( var wait in Eval( script.Root, new Frame( script, values ), result ) )
				yield return wait;
			yield break;
		}

		switch ( name )
		{
			case "begin":
			case "begin_random":
				foreach ( var arg in name == "begin" ? args : args.OrderBy( _ => _random.Next() ).ToList() )
				{
					foreach ( var wait in Eval( arg, parameters, result ) )
						yield return wait;
				}
				yield break;

			case "if":
				if ( args.Count < 2 )
					yield break;
				foreach ( var wait in Eval( args[0], parameters, box ) )
					yield return wait;
				if ( Truthy( box.Value ) )
				{
					foreach ( var wait in Eval( args[1], parameters, result ) )
						yield return wait;
				}
				else if ( args.Count > 2 )
				{
					foreach ( var wait in Eval( args[2], parameters, result ) )
						yield return wait;
				}
				yield break;

			case "set":
				if ( args.Count < 2 )
					yield break;
				foreach ( var wait in Eval( args[1], parameters, box ) )
					yield return wait;
				if ( _scripts.Get( args[0] ) is { IsVariable: true } variable && Global( variable.Value ) is int index )
					_globals[index] = box.Value;
				result.Value = box.Value;
				yield break;

			case "and":
			case "or":
			{
				var and = name == "and";
				var value = and;
				foreach ( var arg in args )
				{
					foreach ( var wait in Eval( arg, parameters, box ) )
						yield return wait;
					if ( Truthy( box.Value ) != and )
					{
						value = !and;
						break;
					}
				}
				result.Value = value;
				yield break;
			}

			case "sleep":
			{
				if ( args.Count < 1 )
					yield break;
				foreach ( var wait in Eval( args[0], parameters, box ) )
					yield return wait;
				var ticks = (int)ToFloat( box.Value );
				if ( ticks > 0 )
					yield return ticks;
				yield break;
			}

			case "sleep_forever":
				while ( true )
					yield return int.MaxValue / 2;

			case "sleep_until":
			{
				if ( args.Count < 1 )
					yield break;
				var period = 30;
				var timeout = -1;
				if ( args.Count > 1 )
				{
					foreach ( var wait in Eval( args[1], parameters, box ) )
						yield return wait;
					period = Math.Max( (int)ToFloat( box.Value ), 1 );
				}
				if ( args.Count > 2 )
				{
					foreach ( var wait in Eval( args[2], parameters, box ) )
						yield return wait;
					timeout = (int)ToFloat( box.Value );
				}
				var start = _tick;
				while ( true )
				{
					foreach ( var wait in Eval( args[0], parameters, box ) )
						yield return wait;
					if ( Truthy( box.Value ) || timeout >= 0 && _tick - start >= timeout )
						break;
					yield return period;
				}
				yield break;
			}
		}

		// Everything else evaluates its arguments first.
		var argv = new object[args.Count];
		for ( var i = 0; i < args.Count; i++ )
		{
			foreach ( var wait in Eval( args[i], parameters, box ) )
				yield return wait;
			argv[i] = box.Value;
		}
		result.Value = Call( name, argv );
	}

	object Call( string name, object[] a )
	{
		float F( int i ) => i < a.Length ? ToFloat( a[i] ) : 0;
		ScriptObject O( int i ) => i < a.Length && a[i] is string s ? Object( s ) : null;

		switch ( name )
		{
			case "not": return !Truthy( a.Length > 0 ? a[0] : null );
			case "=": return a.Length > 1 && Equal( a[0], a[1] );
			case "!=": return a.Length > 1 && !Equal( a[0], a[1] );
			case "<": return F( 0 ) < F( 1 );
			case ">": return F( 0 ) > F( 1 );
			case "<=": return F( 0 ) <= F( 1 );
			case ">=": return F( 0 ) >= F( 1 );
			case "+": return a.Select( ToFloat ).Sum();
			case "*": return a.Select( ToFloat ).Aggregate( 1f, ( x, y ) => x * y );
			case "-": return a.Length == 1 ? -F( 0 ) : F( 0 ) - F( 1 );
			case "/": return F( 1 ) == 0 ? 0f : F( 0 ) / F( 1 );
			case "min": return a.Length == 0 ? 0f : a.Select( ToFloat ).Min();
			case "max": return a.Length == 0 ? 0f : a.Select( ToFloat ).Max();
			case "random_range":
			{
				var (lower, upper) = ((int)F( 0 ), (int)F( 1 ));
				return upper > lower ? _random.Next( lower, upper ) : lower;
			}
			case "real_random_range": return F( 0 ) + (F( 1 ) - F( 0 )) * _random.NextSingle();
			case "print": return null;

			case "wake":
			case "mp_wake_script":
				if ( a.Length > 0 && a[0] is string script )
				{
					foreach ( var thread in _threads )
					{
						if ( string.Equals( thread.Script.Name, script, StringComparison.OrdinalIgnoreCase ) && thread.Asleep )
						{
							thread.Asleep = false;
							thread.WakeTick = _tick;
						}
					}
				}
				return null;

			case "scenery_animation_start":
			case "scenery_animation_start_loop":
			case "custom_animation":
			case "custom_animation_loop":
				if ( O( 0 ) is { } animated && a.Length > 2 && a[2] is string animation )
					StartAnimation( animated, animation, name.EndsWith( "_loop", StringComparison.Ordinal ) );
				return null;

			case "scenery_get_animation_time":
				return O( 0 ) is { } timed ? AnimationTicksLeft( timed ) : 0;

			case "object_set_custom_animation_speed":
				if ( O( 0 )?.Renderer is { } sped )
					sped.PlaybackRate = MathF.Max( F( 1 ), 0 );
				return null;

			case "object_set_function_variable":
				if ( O( 0 ) is { } target && a.Length > 2 && a[1] is string variable )
				{
					var current = VariableValue( target, variable ) ?? 0;
					target.Variables[variable] = (current, F( 2 ), Seconds, MathF.Max( F( 3 ), 0 ));
				}
				return null;

			case "object_clear_function_variable":
				if ( O( 0 ) is { } cleared && a.Length > 1 && a[1] is string clearedVariable )
					cleared.Variables.Remove( clearedVariable );
				return null;

			case "object_hide":
				if ( O( 0 ) is { } hidden )
				{
					hidden.Hidden = Truthy( a.Length > 1 ? a[1] : null );
					if ( hidden.Object.IsValid() )
						hidden.Object.Enabled = !hidden.Hidden;
					if ( hidden.Effects.IsValid() )
						hidden.Effects.Enabled = !hidden.Hidden;
				}
				return null;

			case "object_set_scale":
				if ( O( 0 ) is { } scaled && F( 1 ) > 0 )
				{
					if ( scaled.Object.IsValid() )
						scaled.Object.WorldScale = F( 1 );
					if ( scaled.Effects.IsValid() )
						scaled.Effects.WorldScale = F( 1 );
				}
				return null;

			case "volume_test_players":
			case "volume_test_object":
			case "volume_test_objects":
				return false;

			case "players":
			case "unit":
			case "list_get":
				return null;

			case "list_count":
				return 0;

			// Nothing to show for these here.
			case "object_cinematic_visibility":
			case "effect_new":
			case "sound_impulse_start":
				return null;
		}

		if ( _unknown.Add( name ) )
			Halo3Mount.Current?.Logger.Info( $"{_cache.Name}: script function {name} does nothing here" );
		return null;
	}

	object Primitive( ScenarioScripts.Node node, Frame parameters )
	{
		// A parameter of the script being run, by name: flag 0x10 marks names of parameters and of devices alike.
		if ( node.IsVariable && parameters is not null )
		{
			var index = parameters.Script.Parameters.IndexOf( node.Text );
			if ( index >= 0 && index < parameters.Values.Length )
				return parameters.Values[index];
		}

		if ( node.IsVariable && !node.IsParameter )
			return Global( node.Value ) is int index ? _globals[index] : null;

		return node.Type switch
		{
			ScenarioScripts.Boolean => (node.Value & 0xFF) != 0,
			ScenarioScripts.Real => BitConverter.Int32BitsToSingle( (int)node.Value ),
			ScenarioScripts.Short => (float)(short)(node.Value & 0xFFFF),
			ScenarioScripts.Long => (float)(int)node.Value,
			_ => node.Text,
		};
	}

	// A scenario global's index (engine globals, high bit set, aren't the scenario's).
	int? Global( uint value )
	{
		var index = (int)(value & 0xFFFF);
		return (index & 0x8000) == 0 && index < _globals.Length ? index : null;
	}

	static bool Truthy( object value ) => value switch
	{
		bool b => b,
		float f => f != 0,
		int i => i != 0,
		string s => !string.IsNullOrEmpty( s ) && s != "false" && s != "none",
		_ => false,
	};

	static float ToFloat( object value ) => value switch
	{
		bool b => b ? 1 : 0,
		float f => f,
		int i => i,
		string s when float.TryParse( s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsed ) => parsed,
		_ => 0,
	};

	static bool Equal( object a, object b ) => a is string sa && b is string sb
		? string.Equals( sa, sb, StringComparison.OrdinalIgnoreCase )
		: MathF.Abs( ToFloat( a ) - ToFloat( b ) ) < 1e-5f;

	// Objects.

	// The scene object of a placed object the scripts name ("<file> (<name>)" under the objects roots), with its effects; null when it isn't placed.
	ScriptObject Object( string name )
	{
		if ( string.IsNullOrEmpty( name ) )
			return null;
		if ( _objects.TryGetValue( name, out var known ) )
		{
			if ( known is not null && !known.Bound )
				Bind( known );
			return known;
		}

		var suffix = $" ({name})";
		GameObject found = null;
		foreach ( var root in _scene.Children.Where( c => c.Name is "objects" or "multiplayer" ) )
		{
			found = root.Children.FirstOrDefault( c => c.Name.EndsWith( suffix, StringComparison.OrdinalIgnoreCase ) );
			if ( found is not null )
				break;
		}
		if ( found is null )
		{
			_objects[name] = null;
			return null;
		}

		var effects = _scene.Children.FirstOrDefault( c => c.Name == "effects" )?.Children.FirstOrDefault( c => c.Name == found.Name );
		_placements ??= new ScenarioTag( _cache.Scenario ).Placements.Where( p => !string.IsNullOrEmpty( p.Name ) && p.Object is not null )
			.GroupBy( p => p.Name, StringComparer.OrdinalIgnoreCase ).ToDictionary( g => g.Key, g => g.First().Object, StringComparer.OrdinalIgnoreCase );
		var obj = new ScriptObject
		{
			Name = name,
			Object = found,
			Renderer = found.GetComponent<SkinnedModelRenderer>(),
			Effects = effects,
			Functions = new ObjectFunctionSet( _placements.GetValueOrDefault( name ) ),
		};
		_objects[name] = obj;
		Bind( obj );
		return obj;
	}

	// Measures the object's effect sites and locations against its nodes, and notes the sites its functions turn on and off.
	void Bind( ScriptObject obj )
	{
		if ( obj.Effects is null || !obj.Effects.Tags.Has( LevelEffects.ScriptedTag ) )
		{
			obj.Bound = true;
			return;
		}

		var renderer = obj.Renderer;
		if ( renderer is null || !renderer.IsValid() || renderer.Model is null || !renderer.SceneModel.IsValid() )
			return;

		var bones = renderer.Model.Bones;
		var followers = new List<(GameObject, int, Transform)>();
		foreach ( var site in obj.Effects.Children )
		{
			foreach ( var go in new[] { site }.Concat( site.Children ) )
			{
				if ( Node( go ) is not int node || node >= bones.AllBones.Count )
					continue;
				if ( !renderer.TryGetBoneTransform( bones.AllBones[node], out var bone ) )
					return;
				followers.Add( (go, node, bone.ToLocal( go.WorldTransform )) );
			}

			foreach ( var tag in site.Tags.TryGetAll() )
			{
				if ( tag.StartsWith( LevelEffects.FunctionTagPrefix, StringComparison.OrdinalIgnoreCase ) )
					obj.Gated.Add( (site, tag[LevelEffects.FunctionTagPrefix.Length..]) );
			}
		}

		obj.Followers.AddRange( followers );
		obj.Bound = true;
	}

	static int? Node( GameObject go )
	{
		foreach ( var tag in go.Tags.TryGetAll() )
		{
			if ( tag.StartsWith( LevelEffects.NodeTagPrefix, StringComparison.OrdinalIgnoreCase ) && int.TryParse( tag[LevelEffects.NodeTagPrefix.Length..], out var node ) )
				return node;
		}
		return null;
	}

	float? VariableValue( ScriptObject obj, string name )
	{
		if ( !obj.Variables.TryGetValue( name, out var v ) )
			return null;
		var t = v.Length > 0 ? Math.Clamp( (Seconds - v.Start) / v.Length, 0, 1 ) : 1;
		return v.From + (v.To - v.From) * t;
	}

	// Each frame: sites on their nodes, on while what scales them is above 0.
	void Keep( ScriptObject obj )
	{
		if ( obj is null || !obj.Bound )
			return;

		if ( obj.Renderer.IsValid() && obj.Followers.Count > 0 )
		{
			var bones = obj.Renderer.Model.Bones;
			foreach ( var (go, node, offset) in obj.Followers )
			{
				if ( go.IsValid() && obj.Renderer.TryGetBoneTransform( bones.AllBones[node], out var bone ) )
					go.WorldTransform = bone.ToWorld( offset );
			}
		}

		foreach ( var (site, function) in obj.Gated )
		{
			if ( !site.IsValid() )
				continue;
			var on = !obj.Hidden && obj.Functions.Value( function, v => VariableValue( obj, v ) ) > 0;
			if ( site.Enabled != on )
				site.Enabled = on;
		}
	}

	static void StartAnimation( ScriptObject obj, string animation, bool loop )
	{
		if ( obj.Renderer is not { } renderer || !renderer.IsValid() || renderer.Model is not { } model )
			return;
		if ( !Enumerable.Range( 0, model.AnimationCount ).Any( i => model.GetAnimationName( i ) == animation ) )
		{
			Halo3Mount.Current?.Logger.Info( $"{obj.Name} has no animation {animation}" );
			return;
		}

		renderer.PlaybackRate = 1;
		renderer.Sequence.Looping = loop;
		renderer.Sequence.Name = animation;
		try
		{
			renderer.Sequence.Time = 0;
		}
		catch ( Exception )
		{
		}
	}

	// Ticks left in the object's animation at normal speed, 0 once it's played out.
	static float AnimationTicksLeft( ScriptObject obj )
	{
		if ( obj.Renderer is not { } renderer || !renderer.IsValid() || string.IsNullOrEmpty( renderer.Sequence.Name ) )
			return 0;
		try
		{
			if ( renderer.Sequence.IsFinished )
				return 0;
			return MathF.Max( MathF.Ceiling( (renderer.Sequence.Duration - renderer.Sequence.Time) * 30 - 0.01f ), 0 );
		}
		catch ( Exception )
		{
			return 0;
		}
	}
}
