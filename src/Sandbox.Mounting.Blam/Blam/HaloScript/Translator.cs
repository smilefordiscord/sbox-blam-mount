using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using Blam.Halo3.Tags;
using Kind = Blam.Halo3.Tags.ScenarioScripts.ScriptType;

namespace Blam.HaloScript;

// Per-map counts of what a translation emitted.
public sealed class TranslationStats
{
	public readonly Dictionary<string, int> Typed = new();
	public readonly Dictionary<string, int> Fallback = new();
	public readonly Dictionary<string, int> Forms = new();
	public readonly List<string> Gaps = new();
	public int Scripts, Threads, Statics, SleepingStatics, Globals, Objects, Names, Skipped, Unreachable;

	public static void Add( Dictionary<string, int> counts, string name ) => counts[name] = counts.GetValueOrDefault( name ) + 1;
}

// Translates a scenario's compiled HaloScript into one readable C# class on LevelScript, calling IHaloScriptHost for the built-ins; only the scripts the threads and global initialisers can reach are emitted.
public sealed class Translator
{
	// Goes up whenever the generated code changes, so cached translations are made again.
	public const int Version = 1;

	enum T { Void, Bool, Float, Int, String, Object, ObjectList, Name, Difficulty, Unknown }

	// An expression lowered to the statements it needs first and the C# expression for its value (null for none).
	sealed class Code
	{
		public List<string> Lines = [];
		public string Expr;
		public T Type;
		public object Const;
		public int Prec;
		public bool Effects;

		public bool Pure => Lines.Count == 0;

		public static Code Of( string expr, T type, int prec = 0, bool effects = false ) => new() { Expr = expr, Type = type, Prec = prec, Effects = effects };
	}

	sealed class Method( ScenarioScripts.Script script, bool iterator )
	{
		public ScenarioScripts.Script Script = script;
		public bool Iterator = iterator;
		public Dictionary<string, (string Id, T Type)> Params = new( StringComparer.OrdinalIgnoreCase );
		int _temps;

		public string Temp( string stem ) => stem + ++_temps;
	}

	sealed record HostFunction( string Name, string Method, T Return, T[] Params );

	static readonly HashSet<string> Keywords = [.. "abstract as base bool break byte case catch char checked class const continue decimal default delegate do double else enum event explicit extern false finally fixed float for foreach goto if implicit in int interface internal is lock long namespace new null object operator out override params private protected public readonly ref return sbyte sealed short sizeof stackalloc static string struct switch this throw true try typeof uint ulong unchecked unsafe ushort using virtual void volatile while var wait".Split( ' ' )];

	static readonly HashSet<string> BaseMembers = ["Host", "Tick", "Wake", "Startup", "Dormant", "Continuous", "RandomRange", "RealRandomRange", "Shuffle", "Update", "InitializeGlobals", "SleepForever", "CurrentThread", "Result"];

	static readonly Dictionary<string, HostFunction> Host = typeof( IHaloScriptHost ).GetMethods()
		.Select( m => (m, a: m.GetCustomAttribute<HsFunctionAttribute>()) )
		.Where( x => x.a is not null )
		.ToDictionary( x => x.a.Name, x => new HostFunction( x.a.Name, x.m.Name, OfClr( x.m.ReturnType ), x.m.GetParameters().Select( p => OfClr( p.ParameterType ) ).ToArray() ) );

	static readonly Dictionary<int, string> NameKinds = new()
	{
		[12] = "unit_seat_mapping", [13] = "trigger_volume", [14] = "cutscene_flag", [15] = "cutscene_camera_point", [16] = "cutscene_title", [17] = "cutscene_recording",
		[18] = "device_group", [19] = "ai", [20] = "ai_command_list", [21] = "ai_command_script", [23] = "ai_orders", [25] = "starting_profile", [26] = "conversation",
		[27] = "zone_set", [28] = "designer_zone", [29] = "point_reference", [30] = "style", [32] = "folder",
	};

	// Reach inserted 'player' at 27, shifting zone_set..folder up by 1.
	static readonly Dictionary<int, string> ReachNameKinds = new()
	{
		[12] = "unit_seat_mapping", [13] = "trigger_volume", [14] = "cutscene_flag", [15] = "cutscene_camera_point", [16] = "cutscene_title", [17] = "cutscene_recording",
		[18] = "device_group", [19] = "ai", [20] = "ai_command_list", [21] = "ai_command_script", [23] = "ai_orders", [25] = "starting_profile", [26] = "conversation",
		[28] = "zone_set", [29] = "designer_zone", [30] = "point_reference", [31] = "style", [33] = "folder",
	};

	readonly ScenarioScripts _s;
	readonly string _map, _class, _fingerprint;
	readonly Dictionary<string, ScenarioScripts.Script> _scripts = new( StringComparer.OrdinalIgnoreCase );
	readonly HashSet<string> _sleeping = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<string, string> _scriptIds = new( StringComparer.OrdinalIgnoreCase );
	readonly List<(string Id, T Type)> _globals = new();
	readonly HashSet<string> _used = new( StringComparer.Ordinal );
	readonly Dictionary<string, string> _objects = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<(string Kind, string Name), string> _names = new();

	public TranslationStats Stats { get; } = new();

	// The generated class, in Namespace.
	public string ClassName => _class;

	public const string Namespace = "Blam.HaloScript.Generated";

	public Translator( ScenarioScripts scripts, string map, string fingerprint = null )
	{
		_s = scripts;
		_map = map;
		_fingerprint = fingerprint ?? scripts.Fingerprint();
		var words = map.Split( ['_', '-', '.', ' '], StringSplitOptions.RemoveEmptyEntries ).Select( p => char.ToUpperInvariant( p[0] ) + p[1..] );
		_class = new string( string.Concat( words ).Select( c => char.IsLetterOrDigit( c ) ? c : '_' ).ToArray() );
		if ( _class.Length == 0 || !char.IsLetter( _class[0] ) )
			_class = "Map" + _class;
	}

	public bool IsEmpty => _s.IsEmpty;

	public ScenarioScripts Scripts => _s;

	static T OfClr( Type t ) => t == typeof( void ) ? T.Void : t == typeof( bool ) ? T.Bool : t == typeof( float ) ? T.Float : t == typeof( int ) ? T.Int
		: t == typeof( string ) ? T.String : t == typeof( HsObject ) ? T.Object : t == typeof( HsObjectList ) ? T.ObjectList : t == typeof( HsName ) ? T.Name : T.Unknown;

	// HaloScript value types (Halo 3/ODST or Reach numbering).
	T Of( int hs ) => _s.IsReachTypes ? OfReach( hs ) : OfHalo3( hs );

	static T OfHalo3( int hs ) => hs switch
	{
		4 => T.Void,
		5 => T.Bool,
		6 => T.Float,
		7 or 8 => T.Int,
		9 or 10 or 11 or 22 or 24 => T.String,
		31 => T.ObjectList,
		50 => T.Difficulty,
		>= 65 and <= 78 => T.Object,
		_ when NameKinds.ContainsKey( hs ) => T.Name,
		>= 33 and <= 64 => T.String,
		_ => T.Unknown,
	};

	static T OfReach( int hs ) => hs switch
	{
		4 => T.Void,
		5 => T.Bool,
		6 => T.Float,
		7 or 8 => T.Int,
		9 or 10 or 11 or 22 or 24 => T.String,
		27 => T.Object,
		32 => T.ObjectList,
		53 => T.Difficulty,
		>= 71 and <= 84 => T.Object,
		_ when ReachNameKinds.ContainsKey( hs ) => T.Name,
		>= 34 and <= 70 => T.String,
		_ => T.Unknown,
	};

	static string Cs( T t ) => t switch
	{
		T.Void => "void",
		T.Bool => "bool",
		T.Float => "float",
		T.Int => "int",
		T.String => "string",
		T.Object => "HsObject",
		T.ObjectList => "HsObjectList",
		T.Name => "HsName",
		T.Difficulty => "GameDifficulty",
		_ => "object",
	};

	static string Default( T t ) => t switch
	{
		T.Bool => "false",
		T.Float => "0f",
		T.Int => "0",
		T.Object => "HsObject.None",
		T.ObjectList => "HsObjectList.Empty",
		T.Difficulty => "GameDifficulty.Easy",
		_ => "null",
	};

	static string Float( float f ) => f == MathF.Floor( f ) && MathF.Abs( f ) < 1e7f ? $"{f:0}f" : f.ToString( "R", CultureInfo.InvariantCulture ) + "f";

	static string Str( string s )
	{
		var sb = new StringBuilder( "\"" );
		foreach ( var c in s )
			sb.Append( c switch { '\\' => "\\\\", '"' => "\\\"", '\n' => "\\n", '\r' => "\\r", '\t' => "\\t", _ => c.ToString() } );
		return sb.Append( '"' ).ToString();
	}

	static Code Literal( object value ) => value switch
	{
		bool b => new Code { Expr = b ? "true" : "false", Type = T.Bool, Const = b },
		float f => new Code { Expr = Float( f ), Type = T.Float, Const = f, Prec = f < 0 ? 1 : 0 },
		int i => new Code { Expr = i.ToString( CultureInfo.InvariantCulture ), Type = T.Int, Const = i, Prec = i < 0 ? 1 : 0 },
		string s => new Code { Expr = Str( s ), Type = T.String, Const = s },
		_ => throw new ArgumentException(),
	};

	string Identifier( string name, string suffix )
	{
		var sb = new StringBuilder();
		foreach ( var c in name )
			sb.Append( char.IsLetterOrDigit( c ) || c == '_' ? c : '_' );
		var id = sb.Length == 0 || char.IsDigit( sb[0] ) ? "_" + sb : sb.ToString();
		if ( Keywords.Contains( id ) || BaseMembers.Contains( id ) || id == _class )
			id += "_" + suffix;
		while ( !_used.Add( id ) )
			id += "_" + suffix;
		return id;
	}

	// Translation.

	public string Translate()
	{
		foreach ( var script in _s.Scripts )
			_scripts.TryAdd( script.Name, script );

		FindSleeping();

		foreach ( var script in _s.Scripts )
		{
			if ( script.Type != Kind.CommandScript )
				_scriptIds.TryAdd( script.Name, Identifier( script.Name, "script" ) );
		}
		foreach ( var global in _s.Globals )
			_globals.Add( (Identifier( global.Name, "global" ), Of( global.Type )) );

		var reachable = Reachable();
		var methods = new List<string>();
		foreach ( var script in _s.Scripts )
		{
			if ( !reachable.Contains( script.Name ) )
			{
				Stats.Unreachable++;
				continue;
			}
			Stats.Scripts++;
			if ( script.Type == Kind.CommandScript )
			{
				Stats.Skipped++;
				Stats.Gaps.Add( $"command script {script.Name} not translated" );
				methods.Add( $"\t// Command script {script.Name} (an AI command list) isn't translated." );
				continue;
			}
			methods.Add( Script( script ) );
		}

		var init = new List<string>();
		var fields = new List<string>();
		for ( var i = 0; i < _globals.Count; i++ )
		{
			var (id, type) = _globals[i];
			var method = new Method( null, false );
			var value = _s.Get( _s.Globals[i].Initial ) is null ? null : Convert( Expr( _s.Globals[i].Initial, method ), type );
			Stats.Globals++;
			if ( value is null )
				fields.Add( $"\t{Cs( type )} {id};" );
			else if ( value.Pure && !value.Effects )
				fields.Add( $"\t{Cs( type )} {id} = {value.Expr};" );
			else
			{
				fields.Add( $"\t{Cs( type )} {id};" );
				init.AddRange( value.Lines );
				init.Add( $"{id} = {value.Expr};" );
			}
		}

		var sb = new StringBuilder();
		sb.AppendLine( $"// {_map}: the scenario's HaloScript, translated by Blam.HaloScript.Translator (version {Version}) from the compiled scripts in the map; only what its threads can reach. Regenerated, not edited." );
		sb.AppendLine( "using System.Collections.Generic;" );
		sb.AppendLine( "using Blam.HaloScript;" );
		sb.AppendLine();
		sb.AppendLine( $"namespace {Namespace};" );
		sb.AppendLine();
		sb.AppendLine( $"[Map( {Str( _map )}, {Str( _fingerprint )} )]" );
		sb.AppendLine( $"public sealed class {_class} : LevelScript" );
		sb.AppendLine( "{" );
		foreach ( var f in fields )
			sb.AppendLine( f );
		if ( fields.Count > 0 )
			sb.AppendLine();
		foreach ( var (name, id) in _objects )
			sb.AppendLine( $"\treadonly HsObject {id};" );
		foreach ( var ((kind, name), id) in _names )
			sb.AppendLine( $"\treadonly HsName {id};" );
		if ( _objects.Count + _names.Count > 0 )
			sb.AppendLine();

		sb.AppendLine( $"\tpublic {_class}( IHaloScriptHost host, int seed = 0 ) : base( host, seed )" );
		sb.AppendLine( "\t{" );
		foreach ( var (name, id) in _objects )
			sb.AppendLine( $"\t\t{id} = Host.Object( {Str( name )} );" );
		foreach ( var ((kind, name), id) in _names )
			sb.AppendLine( $"\t\t{id} = Host.Name( {Str( kind )}, {Str( name )} );" );
		if ( _objects.Count + _names.Count > 0 )
			sb.AppendLine();
		foreach ( var script in _s.Scripts )
		{
			var register = script.Type switch { Kind.Startup => "Startup", Kind.Dormant => "Dormant", Kind.Continuous => "Continuous", _ => null };
			if ( register is not null && reachable.Contains( script.Name ) )
				sb.AppendLine( $"\t\t{register}( {_scriptIds[script.Name]} );" );
		}
		sb.AppendLine( "\t}" );

		if ( init.Count > 0 )
		{
			sb.AppendLine();
			sb.AppendLine( "\tprotected override void InitializeGlobals()" );
			sb.AppendLine( "\t{" );
			foreach ( var line in init )
				sb.AppendLine( "\t\t" + line );
			sb.AppendLine( "\t}" );
		}

		foreach ( var m in methods )
		{
			sb.AppendLine();
			sb.Append( m );
		}
		sb.AppendLine( "}" );
		return sb.ToString();
	}

	// Scripts that can run: startup and continuous threads and what global initialisers call, then every script they call or name (a wake or mp_wake_script names the dormant script it starts).
	HashSet<string> Reachable()
	{
		var reached = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		var queue = new Queue<ScenarioScripts.Script>( _s.Scripts.Where( s => s.Type is Kind.Startup or Kind.Continuous ) );
		void Follow( uint root )
		{
			foreach ( var name in Names( root ) )
			{
				if ( _scripts.TryGetValue( name, out var script ) && !reached.Contains( script.Name ) )
					queue.Enqueue( script );
			}
		}

		foreach ( var global in _s.Globals )
			Follow( global.Initial );
		while ( queue.TryDequeue( out var script ) )
		{
			if ( reached.Add( script.Name ) )
				Follow( script.Root );
		}
		return reached;
	}

	// Every function name and primitive text under an expression.
	IEnumerable<string> Names( uint datum )
	{
		if ( _s.Get( datum ) is not { } node )
			yield break;
		if ( node.IsPrimitive )
		{
			if ( !string.IsNullOrEmpty( node.Text ) )
				yield return node.Text;
			yield break;
		}
		yield return _s.FunctionName( node ) ?? "";
		foreach ( var arg in _s.Arguments( node ) )
		{
			foreach ( var name in Names( arg ) )
				yield return name;
		}
	}

	IEnumerable<string> Calls( uint datum )
	{
		if ( _s.Get( datum ) is not { IsPrimitive: false } node )
			yield break;
		yield return _s.FunctionName( node ) ?? "";
		foreach ( var arg in _s.Arguments( node ) )
		{
			foreach ( var name in Calls( arg ) )
				yield return name;
		}
	}

	// Static scripts that sleep, directly or through the static scripts they call, become iterators.
	void FindSleeping()
	{
		var changed = true;
		while ( changed )
		{
			changed = false;
			foreach ( var script in _s.Scripts.Where( s => s.Type is Kind.Static or Kind.Stub ) )
			{
				if ( _sleeping.Contains( script.Name ) )
					continue;
				if ( Calls( script.Root ).Any( n => n is "sleep" or "sleep_for_ticks" or "sleep_forever" or "sleep_until" or "sleep_until_game_ticks" || _sleeping.Contains( n ) && IsStatic( n ) ) )
				{
					_sleeping.Add( script.Name );
					changed = true;
				}
			}
		}
	}

	bool IsStatic( string name ) => _scripts.TryGetValue( name, out var s ) && s.Type is Kind.Static or Kind.Stub;

	static List<(string Name, int Type)> Parameters( ScenarioScripts.Script script ) =>
		script.Parameters.Select( ( name, i ) => (name, i < script.ParameterTypes.Count ? script.ParameterTypes[i] : 0) ).ToList();

	string Script( ScenarioScripts.Script script )
	{
		var thread = script.Type is Kind.Startup or Kind.Dormant or Kind.Continuous;
		var iterator = thread || _sleeping.Contains( script.Name );
		var method = new Method( script, iterator );
		var ret = thread ? T.Void : Of( script.ReturnType );
		var parameters = new List<string>();
		foreach ( var (name, type) in Parameters( script ) )
		{
			var id = name;
			if ( Keywords.Contains( id ) )
				id = "@" + id;
			method.Params[name] = (id, Of( type ));
			parameters.Add( $"{Cs( Of( type ) )} {id}" );
		}

		if ( thread )
			Stats.Threads++;
		else
		{
			Stats.Statics++;
			if ( iterator )
				Stats.SleepingStatics++;
		}

		List<string> body;
		if ( ret == T.Void )
			body = Stmt( script.Root, method );
		else
		{
			var value = Convert( Expr( script.Root, method ), ret );
			body = value.Lines;
			var expr = value.Expr ?? Default( ret );
			body.Add( iterator ? $"result?.Value = {expr};" : $"return {expr};" );
		}

		if ( iterator && !body.Any( l => l.TrimStart().StartsWith( "yield ", StringComparison.Ordinal ) || l.Contains( ") yield return" ) ) )
			body.Add( "yield break;" );
		if ( iterator && ret != T.Void )
			parameters.Add( $"Result<{Cs( ret )}> result = null" );

		var sb = new StringBuilder();
		var signature = iterator ? "IEnumerable<int>" : Cs( ret );
		sb.AppendLine( $"\t{signature} {_scriptIds[script.Name]}({(parameters.Count > 0 ? " " + string.Join( ", ", parameters ) + " " : "")})" );
		sb.AppendLine( "\t{" );
		foreach ( var line in body )
			sb.AppendLine( "\t\t" + line );
		sb.AppendLine( "\t}" );
		return sb.ToString();
	}

	// Statements.

	static List<string> Indent( List<string> lines ) => lines.Select( l => "\t" + l ).ToList();

	static bool IsSimple( List<string> lines ) => lines.Count == 1 && !lines[0].StartsWith( "if ", StringComparison.Ordinal ) && !lines[0].StartsWith( "while ", StringComparison.Ordinal ) && !lines[0].StartsWith( "foreach ", StringComparison.Ordinal );

	static void Block( List<string> into, string header, List<string> body, bool braces = false )
	{
		into.Add( header );
		if ( !braces && IsSimple( body ) )
		{
			into.Add( "\t" + body[0] );
			return;
		}
		into.Add( "{" );
		into.AddRange( Indent( body ) );
		into.Add( "}" );
	}

	// An if statement and nothing after it (so an else can chain onto it).
	static bool IsSingleIf( List<string> lines ) => lines.Count > 0 && lines[0].StartsWith( "if ( ", StringComparison.Ordinal )
		&& lines.Skip( 1 ).All( l => l.StartsWith( '\t' ) || l is "{" or "}" || l.StartsWith( "else", StringComparison.Ordinal ) );

	static void Discard( List<string> into, Code code )
	{
		into.AddRange( code.Lines );
		if ( code.Expr is null || !code.Effects )
			return;
		into.Add( code.Prec == 0 && code.Expr.EndsWith( ')' ) && !code.Expr.StartsWith( '(' ) ? code.Expr + ";" : $"_ = {code.Expr};" );
	}

	List<string> Stmt( uint datum, Method m )
	{
		var lines = new List<string>();
		if ( _s.Get( datum ) is not { } node || node.IsPrimitive )
			return lines;

		var name = _s.FunctionName( node ) ?? "";
		var args = _s.Arguments( node );
		switch ( name )
		{
			case "begin":
				Form( name );
				foreach ( var arg in args )
					lines.AddRange( Stmt( arg, m ) );
				return lines;

			case "begin_count":
			{
				Form( name );
				if ( args.Count < 2 )
					return lines;
				var count = Convert( Expr( args[0], m ), T.Int );
				lines.AddRange( count.Lines );
				if ( count.Const is int n )
				{
					for ( var i = 1; i < args.Count && i <= n; i++ )
						lines.AddRange( Stmt( args[i], m ) );
					return lines;
				}
				var limit = m.Temp( "count" );
				lines.Add( $"var {limit} = {count.Expr};" );
				for ( var i = 1; i < args.Count; i++ )
				{
					var body = Stmt( args[i], m );
					if ( body.Count > 0 )
						Block( lines, $"if ( {limit} >= {i} )", body );
				}
				return lines;
			}

			case "begin_random_count":
			{
				Form( name );
				if ( args.Count < 2 )
					return lines;
				var count = Convert( Expr( args[0], m ), T.Int );
				lines.AddRange( count.Lines );
				var left = m.Temp( "left" );
				lines.Add( $"var {left} = {count.Expr};" );
				var pick = m.Temp( "pick" );
				var body = new List<string> { $"if ( {left}-- <= 0 )", "\tbreak;", $"switch ( {pick} )", "{" };
				for ( var i = 1; i < args.Count; i++ )
				{
					body.Add( $"\tcase {i - 1}:" );
					body.AddRange( Indent( Indent( Stmt( args[i], m ) ) ) );
					body.Add( "\t\tbreak;" );
				}
				body.Add( "}" );
				Block( lines, $"foreach ( var {pick} in Shuffle( {args.Count - 1} ) )", body, braces: true );
				return lines;
			}

			case "begin_random":
			{
				Form( name );
				var pick = m.Temp( "pick" );
				var cases = new List<string> { $"switch ( {pick} )", "{" };
				for ( var i = 0; i < args.Count; i++ )
				{
					cases.Add( $"\tcase {i}:" );
					cases.AddRange( Indent( Indent( Stmt( args[i], m ) ) ) );
					cases.Add( "\t\tbreak;" );
				}
				cases.Add( "}" );
				Block( lines, $"foreach ( var {pick} in Shuffle( {args.Count} ) )", cases, braces: true );
				return lines;
			}

			case "if":
			{
				Form( name );
				if ( args.Count < 2 )
					return lines;
				var cond = Convert( Expr( args[0], m ), T.Bool );
				lines.AddRange( cond.Lines );
				var then = Stmt( args[1], m );
				var otherwise = args.Count > 2 ? Stmt( args[2], m ) : [];
				if ( cond.Const is bool b )
				{
					lines.AddRange( b ? then : otherwise );
					return lines;
				}
				if ( then.Count == 0 && otherwise.Count == 0 )
				{
					Discard( lines, cond );
					return lines;
				}
				if ( then.Count == 0 )
				{
					Block( lines, $"if ( {Not( cond ).Expr} )", otherwise );
					return lines;
				}
				Block( lines, $"if ( {cond.Expr} )", then, braces: otherwise.Count > 0 && !IsSimple( then ) );
				if ( otherwise.Count == 0 )
					return lines;
				if ( IsSingleIf( otherwise ) )
				{
					lines.Add( "else " + otherwise[0] );
					lines.AddRange( otherwise.Skip( 1 ) );
				}
				else
					Block( lines, "else", otherwise, braces: !IsSimple( then ) );
				return lines;
			}

			case "set":
			{
				return Expr( datum, m ).Lines;
			}

			case "sleep":
			case "sleep_for_ticks":
			{
				Form( name );
				if ( args.Count == 0 )
					return lines;
				var ticks = Convert( Expr( args[0], m ), T.Int );
				lines.AddRange( ticks.Lines );
				if ( args.Count > 1 )
				{
					Gap( $"{name} on another script" );
					lines.Add( $"Host.Call( {Str( name )}, {ticks.Expr}, {Str( _s.Get( args[1] )?.Text ?? "" )} );" );
					return lines;
				}
				if ( ticks.Const is int n && n <= 0 )
					return lines;
				lines.Add( $"yield return {ticks.Expr};" );
				return lines;
			}

			case "sleep_forever":
				Form( name );
				if ( args.Count > 0 )
				{
					Gap( "sleep_forever on another script" );
					lines.Add( $"Host.Call( \"sleep_forever\", {Str( _s.Get( args[0] )?.Text ?? "" )} );" );
					return lines;
				}
				lines.Add( "yield return SleepForever;" );
				return lines;

			case "sleep_until":
			case "sleep_until_game_ticks":
				Form( name );
				return SleepUntil( args, m );

			case "wake":
			case "mp_wake_script":
			{
				Form( name );
				if ( args.Count == 0 )
					return lines;
				var target = _s.Get( args[0] );
				if ( target is { IsPrimitive: true, IsVariable: false } && _scripts.TryGetValue( target.Value.Text, out var woken ) && woken.Type == Kind.Dormant )
					lines.Add( $"Wake( {_scriptIds[woken.Name]} );" );
				else
				{
					var arg = Convert( Expr( args[0], m ), T.String );
					lines.AddRange( arg.Lines );
					lines.Add( $"Wake( {arg.Expr} );" );
				}
				return lines;
			}
		}

		Discard( lines, Expr( datum, m ) );
		return lines;
	}

	// sleep_until: the condition each period ticks (30 by default) until it holds or the timeout passes.
	List<string> SleepUntil( List<uint> args, Method m )
	{
		var lines = new List<string>();
		if ( args.Count == 0 )
			return lines;
		var period = args.Count > 1 ? Convert( Expr( args[1], m ), T.Int ) : Literal( 30 );
		lines.AddRange( period.Lines );
		var wait = period.Const is int p ? Math.Max( p, 1 ).ToString( CultureInfo.InvariantCulture ) : $"System.Math.Max( {period.Expr}, 1 )";
		Code timeout = null;
		string start = null;
		if ( args.Count > 2 )
		{
			timeout = Convert( Expr( args[2], m ), T.Int );
			lines.AddRange( timeout.Lines );
			if ( timeout.Const is int t && t < 0 )
				timeout = null;
			else
			{
				start = m.Temp( "start" );
				lines.Add( $"var {start} = Tick;" );
			}
		}

		var cond = Convert( Expr( args[0], m ), T.Bool );
		var expired = timeout is null ? null : $"Tick - {start} >= {Wrap( timeout, 3 )}";
		if ( cond.Pure )
		{
			if ( cond.Const is true )
				return lines;
			var keepWaiting = Not( cond ).Expr;
			if ( cond.Const is false )
				keepWaiting = expired is null ? "true" : $"Tick - {start} < {Wrap( timeout, 3 )}";
			else if ( expired is not null )
				keepWaiting = $"{Wrap( Not( cond ), 5 )} && Tick - {start} < {Wrap( timeout, 3 )}";
			lines.Add( $"while ( {keepWaiting} )" );
			lines.Add( $"\tyield return {wait};" );
			return lines;
		}

		var body = new List<string>( cond.Lines );
		string stop = cond.Const is false ? expired : cond.Const is true ? "true" : expired is null ? cond.Expr : $"{Wrap( cond, 6 )} || {expired}";
		if ( stop is not null )
		{
			body.Add( $"if ( {stop} )" );
			body.Add( "\tbreak;" );
		}
		else if ( cond.Effects && cond.Const is null )
			body.Add( $"_ = {cond.Expr};" );
		body.Add( $"yield return {wait};" );
		Block( lines, "while ( true )", body, braces: true );
		return lines;
	}

	// Expressions.

	void Form( string name ) => TranslationStats.Add( Stats.Forms, name );

	void Gap( string what )
	{
		if ( !Stats.Gaps.Contains( what ) )
			Stats.Gaps.Add( what );
	}

	static string Wrap( Code c, int prec ) => c.Prec > prec ? $"({c.Expr})" : c.Expr;

	static Code Not( Code c )
	{
		if ( c.Const is bool b )
			return Literal( !b );
		if ( c.Prec == 1 && c.Expr.StartsWith( "!" ) && !c.Expr.StartsWith( "!=" ) && c.Expr.Length > 1 && (c.Expr[1] != '(' || Balanced( c.Expr[1..] )) )
			return new Code { Expr = c.Expr[1..].StartsWith( '(' ) ? c.Expr[2..^1] : c.Expr[1..], Type = T.Bool, Prec = c.Expr[1..].StartsWith( '(' ) ? 8 : 0, Effects = c.Effects, Lines = c.Lines };
		if ( c.Prec == 5 && c.Expr.Contains( " == " ) && c.Expr.Split( " == " ).Length == 2 )
			return new Code { Expr = c.Expr.Replace( " == ", " != " ), Type = T.Bool, Prec = 5, Effects = c.Effects, Lines = c.Lines };
		return new Code { Expr = "!" + Wrap( c, 1 ), Type = T.Bool, Prec = 1, Effects = c.Effects, Lines = c.Lines };
	}

	// Whether a "(...)" spans the whole string.
	static bool Balanced( string s )
	{
		var depth = 0;
		for ( var i = 0; i < s.Length; i++ )
		{
			depth += s[i] == '(' ? 1 : s[i] == ')' ? -1 : 0;
			if ( depth == 0 && i < s.Length - 1 )
				return false;
		}
		return depth == 0;
	}

	Code Convert( Code c, T target )
	{
		if ( c is null )
			return c;
		// A void value (a begin ending in a call) reads as false, 0 or none.
		if ( c.Expr is null && target is not (T.Void or T.Unknown) )
		{
			var value = target == T.Bool ? Literal( false ) : new Code { Expr = Default( target ), Type = target };
			return Keep( c, value );
		}
		if ( c.Type == target || target == T.Unknown || c.Expr is null )
			return c;
		switch ( target )
		{
			case T.Int when c.Type == T.Float:
				if ( c.Const is float f )
					return Keep( c, Literal( (int)f ) );
				return Keep( c, new Code { Expr = $"(int){Wrap( c, 0 )}", Type = T.Int, Prec = 1, Effects = c.Effects } );
			case T.Float when c.Type == T.Int:
				if ( c.Const is int i )
					return Keep( c, Literal( (float)i ) );
				return Keep( c, new Code { Expr = c.Expr, Type = T.Float, Prec = c.Prec, Effects = c.Effects } );
			case T.Bool when c.Type is T.Int or T.Float:
				return Keep( c, new Code { Expr = $"{Wrap( c, 4 )} != 0", Type = T.Bool, Prec = 5, Effects = c.Effects } );
			case T.Object when c.Type == T.ObjectList:
			case T.ObjectList when c.Type == T.Object:
				return Keep( c, new Code { Expr = c.Expr, Type = target, Prec = c.Prec, Effects = c.Effects } );
			case T.String when c.Type == T.Unknown:
			case T.Bool when c.Type == T.Unknown:
				return Keep( c, new Code { Expr = $"({Cs( target )}){Wrap( c, 0 )}", Type = target, Prec = 1, Effects = c.Effects } );
		}
		Gap( $"no conversion from {c.Type} to {target}" );
		return c;
	}

	static Code Keep( Code from, Code to )
	{
		to.Lines = from.Lines;
		return to;
	}

	// Lowers arguments in order, spilling earlier ones to locals when a later one needs statements first.
	List<Code> Args( IEnumerable<uint> args, Method m, Code into )
	{
		var codes = new List<Code>();
		foreach ( var arg in args )
		{
			var code = Expr( arg, m );
			if ( !code.Pure )
			{
				foreach ( var earlier in codes.Where( e => e.Effects && e.Const is null ) )
				{
					var temp = m.Temp( "t" );
					into.Lines.Add( $"var {temp} = {earlier.Expr};" );
					earlier.Expr = temp;
					earlier.Prec = 0;
					earlier.Effects = false;
				}
				into.Lines.AddRange( code.Lines );
				code.Lines = [];
			}
			into.Effects |= code.Effects;
			codes.Add( code );
		}
		return codes;
	}

	Code Expr( uint datum, Method m )
	{
		if ( _s.Get( datum ) is not { } node )
			return new Code { Type = T.Void };
		if ( node.IsPrimitive )
			return Primitive( node, m );

		var name = _s.FunctionName( node ) ?? "";
		var args = _s.Arguments( node );
		var type = Of( node.Type );

		if ( _scripts.TryGetValue( name, out var script ) && script.Type is Kind.Static or Kind.Stub )
			return ScriptCall( script, args, m );

		switch ( name )
		{
			case "begin":
			{
				Form( name );
				if ( args.Count == 0 )
					return new Code { Type = T.Void };
				var code = new Code();
				foreach ( var arg in args.Take( args.Count - 1 ) )
					code.Lines.AddRange( Stmt( arg, m ) );
				var last = Expr( args[^1], m );
				last.Lines.InsertRange( 0, code.Lines );
				return last;
			}

			case "if":
			{
				if ( type == T.Void || args.Count < 2 )
					return new Code { Lines = Stmt( datum, m ), Type = T.Void };
				Form( name );
				var cond = Convert( Expr( args[0], m ), T.Bool );
				var then = Convert( Expr( args[1], m ), type );
				var otherwise = args.Count > 2 ? Convert( Expr( args[2], m ), type ) : new Code { Expr = Default( type ), Type = type };
				otherwise.Expr ??= Default( type );
				then.Expr ??= Default( type );
				if ( cond.Const is bool b )
				{
					var chosen = b ? then : otherwise;
					chosen.Lines.InsertRange( 0, cond.Lines );
					return chosen;
				}
				if ( then.Pure && otherwise.Pure )
				{
					var c = new Code { Lines = cond.Lines, Type = type, Prec = 8, Effects = cond.Effects || then.Effects || otherwise.Effects };
					c.Expr = $"{Wrap( cond, 7 )} ? {Wrap( then, 7 )} : {Wrap( otherwise, 8 )}";
					if ( type == T.Bool && then.Const is true && otherwise.Const is false )
						return cond;
					if ( type == T.Bool && then.Const is false && otherwise.Const is true )
						return Not( cond );
					return c;
				}
				var temp = m.Temp( "value" );
				var result = new Code { Lines = new List<string>( cond.Lines ), Expr = temp, Type = type };
				result.Lines.Add( $"{Cs( type )} {temp};" );
				var thenLines = new List<string>( then.Lines ) { $"{temp} = {then.Expr};" };
				var elseLines = new List<string>( otherwise.Lines ) { $"{temp} = {otherwise.Expr};" };
				Block( result.Lines, $"if ( {cond.Expr} )", thenLines, braces: true );
				Block( result.Lines, "else", elseLines, braces: true );
				return result;
			}

			case "set":
			{
				Form( name );
				if ( args.Count < 2 || _s.Get( args[0] ) is not { } target )
					return new Code { Type = T.Void };
				var (id, globalType, engine) = Global( target );
				var value = Convert( Expr( args[1], m ), globalType );
				var code = new Code { Lines = value.Lines, Type = globalType, Expr = id };
				if ( engine )
				{
					code.Lines.Add( $"Host.SetGlobal( {Str( target.Text )}, {value.Expr} );" );
				}
				else
					code.Lines.Add( $"{id} = {value.Expr};" );
				return code;
			}

			case "and":
			case "or":
				Form( name );
				return Logical( name == "and", args, m );

			case "not":
			{
				Form( name );
				var code = new Code();
				var a = Args( args, m, code );
				if ( a.Count == 0 )
					return Literal( true );
				var not = Not( Convert( a[0], T.Bool ) );
				not.Lines = code.Lines;
				return not;
			}

			case "=":
			case "!=":
			case "<":
			case ">":
			case "<=":
			case ">=":
				Form( name );
				return Compare( name, args, m );

			case "+":
			case "-":
			case "*":
			case "/":
			case "%":
			case "min":
			case "max":
				Form( name );
				return Arithmetic( name, args, m );

			case "random_range":
			case "real_random_range":
			{
				TranslationStats.Add( Stats.Typed, name );
				var code = new Code { Type = name == "random_range" ? T.Int : T.Float, Effects = true };
				var a = Args( args, m, code );
				var target = code.Type;
				code.Expr = $"{(name == "random_range" ? "RandomRange" : "RealRandomRange")}( {string.Join( ", ", a.Select( x => Convert( x, target ).Expr ) )} )";
				return code;
			}

			case "sleep":
			case "sleep_for_ticks":
			case "sleep_forever":
			case "sleep_until":
			case "sleep_until_game_ticks":
			case "wake":
			case "mp_wake_script":
			case "begin_random":
			case "begin_count":
			case "begin_random_count":
			{
				var lines = Stmt( datum, m );
				return name is "sleep_until" or "sleep_until_game_ticks" && type == T.Bool ? new Code { Lines = lines, Expr = "true", Type = T.Bool, Const = null } : new Code { Lines = lines, Type = T.Void };
			}

			case "cond":
				Gap( "cond" );
				break;
		}

		return BuiltIn( name, args, type, m );
	}

	Code Primitive( ScenarioScripts.Node node, Method m )
	{
		if ( node.IsVariable && m.Params.TryGetValue( node.Text, out var parameter ) )
			return Code.Of( parameter.Id, parameter.Type );
		if ( node.IsVariable )
		{
			var (id, type, engine) = Global( node );
			if ( engine )
			{
				return Code.Of( $"Host.GetGlobal<{Cs( type )}>( {Str( node.Text )} )", type, effects: true );
			}
			return Code.Of( id, type );
		}

		var t = Of( node.Type );
		switch ( t )
		{
			case T.Bool:
				return Literal( (node.Value & 0xFF) != 0 );
			case T.Float:
				return Literal( BitConverter.Int32BitsToSingle( (int)node.Value ) );
			case T.Int:
				return Literal( node.Type == ScenarioScripts.Short ? (short)(node.Value & 0xFFFF) : (int)node.Value );
			case T.Object:
			case T.ObjectList:
				if ( string.IsNullOrEmpty( node.Text ) || node.Text == "none" )
					return Code.Of( "HsObject.None", t );
				if ( !_objects.TryGetValue( node.Text, out var field ) )
				{
					_objects[node.Text] = field = Identifier( node.Text, "object" );
					Stats.Objects++;
				}
				return Code.Of( field, t );
			case T.Name:
			{
				if ( string.IsNullOrEmpty( node.Text ) || node.Text == "none" )
					return Code.Of( "null", t );
				var kinds = _s.IsReachTypes ? ReachNameKinds : NameKinds;
				var key = (kinds[node.Type], node.Text);
				if ( !_names.TryGetValue( key, out var id ) )
				{
					_names[key] = id = Identifier( node.Text, key.Item1 );
					Stats.Names++;
				}
				return Code.Of( id, t );
			}
			case T.Difficulty:
				return Code.Of( string.IsNullOrEmpty( node.Text ) ? "GameDifficulty.Easy" : "GameDifficulty." + char.ToUpperInvariant( node.Text[0] ) + node.Text[1..], t );
			case T.String:
				return Literal( node.Text ?? "" );
			default:
				Gap( $"literal of hs type {node.Type}" );
				return Literal( node.Text ?? "" );
		}
	}

	(string Id, T Type, bool Engine) Global( ScenarioScripts.Node node )
	{
		var index = (int)(node.Value & 0xFFFF);
		if ( (index & 0x8000) == 0 && index < _globals.Count )
			return (_globals[index].Id, _globals[index].Type, false);
		return (null, Of( node.Type ), true);
	}

	Code Logical( bool and, List<uint> args, Method m )
	{
		var parts = args.Select( a => Convert( Expr( a, m ), T.Bool ) ).ToList();
		// Constants that don't decide anything drop out; one that decides it ends the list.
		var kept = new List<Code>();
		foreach ( var p in parts )
		{
			if ( p.Const is bool b && p.Pure )
			{
				if ( b == and )
					continue;
				if ( kept.All( k => k.Pure && !k.Effects ) )
					return Literal( !and );
				kept.Add( p );
				break;
			}
			kept.Add( p );
		}
		if ( kept.Count == 0 )
			return Literal( and );
		if ( kept.Count == 1 )
			return kept[0];

		var prec = and ? 6 : 7;
		if ( kept.Skip( 1 ).All( p => p.Pure ) )
		{
			var code = new Code { Lines = kept[0].Lines, Type = T.Bool, Prec = prec, Effects = kept.Any( p => p.Effects ) };
			code.Expr = string.Join( and ? " && " : " || ", kept.Select( p => Wrap( p, prec ) ) );
			return code;
		}

		// A later operand needs statements: short-circuit by hand.
		var temp = m.Temp( and ? "all" : "any" );
		var result = new Code { Lines = new List<string>( kept[0].Lines ), Expr = temp, Type = T.Bool };
		result.Lines.Add( $"var {temp} = {kept[0].Expr};" );
		var into = result.Lines;
		foreach ( var p in kept.Skip( 1 ) )
		{
			var body = new List<string>( p.Lines ) { $"{temp} = {p.Expr};" };
			Block( into, and ? $"if ( {temp} )" : $"if ( !{temp} )", body, braces: true );
		}
		return result;
	}

	Code Compare( string op, List<uint> args, Method m )
	{
		var code = new Code { Type = T.Bool };
		var a = Args( args, m, code );
		if ( a.Count < 2 )
			return Literal( false );
		var (x, y) = (a[0], a[1]);
		if ( x.Type != y.Type && x.Type is T.Int or T.Float && y.Type is T.Int or T.Float )
		{
			x = Convert( x, T.Float );
			y = Convert( y, T.Float );
		}

		if ( x.Const is not null && y.Const is not null )
		{
			bool? folded = op switch
			{
				"=" => Equals( x.Const, y.Const ),
				"!=" => !Equals( x.Const, y.Const ),
				_ when x.Const is IComparable cx && x.Const.GetType() == y.Const.GetType() => op switch
				{
					"<" => cx.CompareTo( y.Const ) < 0,
					">" => cx.CompareTo( y.Const ) > 0,
					"<=" => cx.CompareTo( y.Const ) <= 0,
					_ => cx.CompareTo( y.Const ) >= 0,
				},
				_ => null,
			};
			if ( folded is bool f )
				return Keep( code, Literal( f ) );
		}

		// x = true is x, x = false is !x.
		if ( op is "=" or "!=" && (x.Const is bool || y.Const is bool) )
		{
			var (value, constant) = x.Const is bool cb ? (y, cb) : (x, (bool)y.Const);
			var r = constant == (op == "=") ? value : Not( value );
			r.Lines = code.Lines;
			r.Effects |= code.Effects;
			return r;
		}

		var cs = op switch { "=" => "==", _ => op };
		var prec = op is "=" or "!=" ? 5 : 4;
		code.Expr = $"{Wrap( x, prec )} {cs} {Wrap( y, prec - 1 )}";
		code.Prec = prec;
		return code;
	}

	Code Arithmetic( string op, List<uint> args, Method m )
	{
		var code = new Code();
		var a = Args( args, m, code );
		if ( a.Count == 0 )
			return Keep( code, Literal( 0f ) );
		var anyFloat = op == "/" || a.Any( x => x.Type == T.Float );
		code.Type = anyFloat ? T.Float : T.Int;
		var nums = a.Select( x => Convert( x, code.Type ) ).ToList();

		if ( nums.All( n => n.Const is not null ) )
		{
			var values = nums.Select( n => System.Convert.ToSingle( n.Const, CultureInfo.InvariantCulture ) ).ToList();
			var r = op switch
			{
				"+" => values.Sum(),
				"*" => values.Aggregate( 1f, ( p, q ) => p * q ),
				"-" => values.Count == 1 ? -values[0] : values[0] - values[1],
				"/" => values.Count > 1 && values[1] != 0 ? values[0] / values[1] : 0f,
				"%" => values.Count > 1 && values[1] != 0 ? values[0] % values[1] : 0f,
				"min" => values.Min(),
				_ => values.Max(),
			};
			return Keep( code, code.Type == T.Int ? Literal( (int)r ) : Literal( r ) );
		}

		switch ( op )
		{
			case "min":
			case "max":
				code.Expr = nums.Skip( 1 ).Aggregate( nums[0].Expr, ( acc, n ) => $"System.Math.{(op == "min" ? "Min" : "Max")}( {acc}, {n.Expr} )" );
				return code;
			case "-" when nums.Count == 1:
				code.Expr = "-" + Wrap( nums[0], 1 );
				code.Prec = 1;
				return code;
		}

		var prec = op is "*" or "/" or "%" ? 2 : 3;
		var parts = nums.Select( ( n, i ) => i == 0 ? Wrap( n, prec ) : Wrap( n, prec - 1 ) ).ToList();
		// HaloScript divides reals: make sure C# does too.
		if ( op == "/" && a.All( x => x.Type == T.Int ) && nums[0].Const is null )
			parts[0] = $"(float){Wrap( a[0], 0 )}";
		code.Expr = string.Join( $" {op} ", op is "-" or "/" or "%" ? parts.Take( 2 ) : parts );
		code.Prec = prec;
		return code;
	}

	Code ScriptCall( ScenarioScripts.Script script, List<uint> args, Method m )
	{
		var code = new Code { Type = Of( script.ReturnType ), Effects = true };
		var a = Args( args, m, code );
		var types = Parameters( script ).Select( p => Of( p.Type ) ).ToList();
		var argv = a.Select( ( x, i ) => i < types.Count ? Convert( x, types[i] ).Expr : x.Expr ).ToList();
		var id = _scriptIds[script.Name];
		if ( !_sleeping.Contains( script.Name ) )
		{
			code.Expr = $"{id}({(argv.Count > 0 ? " " + string.Join( ", ", argv ) + " " : "")})";
			if ( code.Type == T.Void )
			{
				code.Lines.Add( code.Expr + ";" );
				code.Expr = null;
			}
			return code;
		}

		if ( !m.Iterator )
			Gap( $"sleeping script {script.Name} called where nothing can sleep" );
		if ( code.Type != T.Void )
		{
			var result = m.Temp( "result" );
			code.Lines.Add( $"var {result} = new Result<{Cs( code.Type )}>();" );
			argv.Add( result );
			code.Expr = result + ".Value";
		}
		code.Lines.Add( $"foreach ( var wait in {id}({(argv.Count > 0 ? " " + string.Join( ", ", argv ) + " " : "")}) )" );
		code.Lines.Add( "\tyield return wait;" );
		code.Effects = false;
		return code;
	}

	Code BuiltIn( string name, List<uint> args, T type, Method m )
	{
		var code = new Code { Effects = true };
		var a = Args( args, m, code );
		if ( Host.TryGetValue( name, out var host ) && a.Count <= host.Params.Length )
		{
			TranslationStats.Add( Stats.Typed, name );
			var argv = new List<string>();
			for ( var i = 0; i < host.Params.Length; i++ )
				argv.Add( i < a.Count ? Convert( a[i], host.Params[i] ).Expr : Default( host.Params[i] ) );
			code.Type = host.Return;
			code.Expr = $"Host.{host.Method}({(argv.Count > 0 ? " " + string.Join( ", ", argv ) + " " : "")})";
		}
		else
		{
			TranslationStats.Add( Stats.Fallback, name );
			var argv = new List<string> { Str( name ) };
			argv.AddRange( a.Select( x => x.Expr ?? "null" ) );
			code.Type = type;
			code.Expr = code.Type == T.Void ? $"Host.Call( {string.Join( ", ", argv )} )" : $"Host.Call<{Cs( code.Type )}>( {string.Join( ", ", argv )} )";
		}

		if ( code.Type == T.Void )
		{
			code.Lines.Add( code.Expr + ";" );
			code.Expr = null;
		}
		return code;
	}
}
