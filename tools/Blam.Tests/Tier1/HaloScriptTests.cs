using System.Threading;
using Blam.HaloScript;
using Blam.Halo3.Tags;
using Blam.Tests.Support;
using Sandbox.Mounting.Blam.Halo3;
using Xunit;
using Kind = Blam.Halo3.Tags.ScenarioScripts.ScriptType;

namespace Blam.Tests.Tier1;

// Synthetic scenario scripts translated by Translator, compiled by the mount's LevelScriptCompiler and run tick by tick on LevelScript.
public sealed class HaloScriptTests
{
	static int _maps;

	// Translates, compiles and instantiates; each call compiles its own assembly, so maps get unique names.
	static (LevelScript Level, LevelScriptCompiler.Result Result) Load( ScenarioScripts scripts, IHaloScriptHost host, int seed = 0, string map = null )
	{
		map ??= "test_map_" + Interlocked.Increment( ref _maps );
		var result = LevelScriptCompiler.For( scripts, map, null );
		return ((LevelScript)Activator.CreateInstance( result.Type, host, seed ), result);
	}

	static void Run( LevelScript level, int ticks )
	{
		for ( var i = 0; i < ticks; i++ )
			level.Update();
	}

	[Fact]
	public void StartupScriptSleepsInTicks()
	{
		var s = new ScriptBuilder();
		s.Script( "intro", Kind.Startup, s.Begin( s.Do( "print", s.Str( "a" ) ), s.Do( "sleep", s.Int( 30 ) ), s.Do( "print", s.Str( "b" ) ) ) );
		var host = new RecordingHost();
		var (level, _) = Load( s.Build(), host );
		Run( level, 40 );
		Assert.Equal( [1], host.TicksOf( "a" ) );
		Assert.Equal( [31], host.TicksOf( "b" ) );
		Assert.Empty( host.Failures );
	}

	[Fact]
	public void ContinuousScriptRunsAgainTheTickAfterItEnds()
	{
		var s = new ScriptBuilder();
		s.Script( "loop", Kind.Continuous, s.Begin( s.Do( "print", s.Str( "c" ) ), s.Do( "sleep", s.Int( 2 ) ) ) );
		var host = new RecordingHost();
		var (level, _) = Load( s.Build(), host );
		Run( level, 10 );
		Assert.Equal( [1, 4, 7, 10], host.TicksOf( "c" ) );
	}

	[Fact]
	public void SleepZeroDoesNotWait()
	{
		var s = new ScriptBuilder();
		s.Script( "intro", Kind.Startup, s.Begin( s.Do( "sleep", s.Int( 0 ) ), s.Do( "print", s.Str( "now" ) ) ) );
		var host = new RecordingHost();
		var (level, _) = Load( s.Build(), host );
		Run( level, 1 );
		Assert.Equal( [1], host.TicksOf( "now" ) );
	}

	[Fact]
	public void WakeRunsADormantScriptLaterInOrderOnTheSameTick()
	{
		var s = new ScriptBuilder();
		s.Script( "starter", Kind.Startup, s.Begin( s.Do( "sleep", s.Int( 5 ) ), s.Do( "wake", s.Named( Hs.String, "sleeper" ) ) ) );
		s.Script( "sleeper", Kind.Dormant, s.Do( "print", s.Str( "awake" ) ) );
		var host = new RecordingHost();
		var (level, _) = Load( s.Build(), host );
		Run( level, 20 );
		Assert.Equal( [6], host.TicksOf( "awake" ) );
		Assert.Equal( [6], host.TicksOf( "woken sleeper" ) );
	}

	[Fact]
	public void WakeRunsADormantScriptEarlierInOrderOnTheNextTick()
	{
		var s = new ScriptBuilder();
		s.Script( "sleeper", Kind.Dormant, s.Do( "print", s.Str( "awake" ) ) );
		s.Script( "starter", Kind.Startup, s.Begin( s.Do( "sleep", s.Int( 5 ) ), s.Do( "wake", s.Named( Hs.String, "sleeper" ) ) ) );
		var host = new RecordingHost();
		var (level, _) = Load( s.Build(), host );
		Run( level, 20 );
		Assert.Equal( [7], host.TicksOf( "awake" ) );
	}

	[Fact]
	public void DormantScriptNobodyWakesNeverRunsAndIsNotTranslated()
	{
		var s = new ScriptBuilder();
		s.Script( "intro", Kind.Startup, s.Do( "print", s.Str( "a" ) ) );
		s.Script( "orphan", Kind.Dormant, s.Do( "print", s.Str( "never" ) ) );
		var host = new RecordingHost();
		var (level, result) = Load( s.Build(), host );
		Run( level, 5 );
		Assert.Empty( host.TicksOf( "never" ) );
		Assert.Equal( 1, result.Stats.Unreachable );
		Assert.DoesNotContain( "orphan", result.Source );
	}

	[Fact]
	public void SleepUntilPollsAtItsPeriod()
	{
		var s = new ScriptBuilder();
		var volume = s.Named( Hs.TriggerVolume, "hill" );
		s.Script( "watch", Kind.Startup, s.Begin(
			s.Do( "sleep_until", s.Call( "volume_test_players", Hs.Boolean, volume ), s.Int( 10 ) ),
			s.Do( "print", s.Str( "entered" ) ) ) );
		var host = new RecordingHost { PlayersInVolume = ( tick, v ) => v.Name == "hill" && v.Kind == "trigger_volume" && tick >= 25 };
		var (level, _) = Load( s.Build(), host );
		Run( level, 40 );
		Assert.Equal( [31], host.TicksOf( "entered" ) );
	}

	[Fact]
	public void SleepUntilGivesUpAtItsTimeout()
	{
		var s = new ScriptBuilder();
		s.Script( "watch", Kind.Startup, s.Begin(
			s.Do( "sleep_until", s.Call( "volume_test_players", Hs.Boolean, s.Named( Hs.TriggerVolume, "hill" ) ), s.Int( 5 ), s.Int( 12 ) ),
			s.Do( "print", s.Str( "done" ) ) ) );
		var host = new RecordingHost();
		var (level, _) = Load( s.Build(), host );
		Run( level, 40 );
		Assert.Equal( [16], host.TicksOf( "done" ) );
	}

	[Fact]
	public void GlobalsInitialiseAndUpdate()
	{
		var s = new ScriptBuilder();
		s.Global( "counter", Hs.Long, s.Int( 5 ) );
		s.Script( "count", Kind.Continuous, s.Begin(
			s.Do( "set", s.GlobalRef( "counter" ), s.Call( "+", Hs.Long, s.GlobalRef( "counter" ), s.Int( 1 ) ) ),
			s.Do( "if", s.Call( "=", Hs.Boolean, s.GlobalRef( "counter" ), s.Int( 8 ) ), s.Do( "print", s.Str( "eight" ) ) ) ) );
		var host = new RecordingHost();
		var (level, _) = Load( s.Build(), host );
		Run( level, 10 );
		Assert.Equal( [3], host.TicksOf( "eight" ) );
	}

	[Fact]
	public void EngineGlobalsGoThroughTheHost()
	{
		var s = new ScriptBuilder();
		s.Script( "check", Kind.Startup, s.Begin(
			s.Do( "if", s.Call( "=", Hs.Boolean, s.Variable( Hs.Long, "rasterizer_frame_count", 0x8001 ), s.Int( 7 ) ), s.Do( "print", s.Str( "seven" ) ) ),
			s.Do( "set", s.Variable( Hs.Real, "texture_camera_exposure", 0x8002 ), s.Real( 2.5f ) ) ) );
		var host = new RecordingHost();
		host.EngineGlobals["rasterizer_frame_count"] = 7;
		var (level, _) = Load( s.Build(), host );
		Run( level, 1 );
		Assert.Equal( [1], host.TicksOf( "seven" ) );
		Assert.Equal( 2.5f, host.EngineGlobals["texture_camera_exposure"] );
	}

	[Fact]
	public void StaticScriptsTakeParametersAndReturnValues()
	{
		var s = new ScriptBuilder();
		var scenery = s.Named( Hs.Scenery, "door" );
		s.Script( "half", Kind.Static, s.Call( "/", Hs.Real, s.Variable( Hs.Real, "x", 0 ), s.Real( 2 ) ), Hs.Real, ("x", Hs.Real) );
		s.Script( "open", Kind.Startup, s.Do( "object_set_scale", scenery, s.Call( "half", Hs.Real, s.Real( 3 ) ), s.Short( 15 ) ) );
		var host = new RecordingHost();
		var (level, result) = Load( s.Build(), host );
		Run( level, 1 );
		Assert.Equal( [1], host.TicksOf( "scale door 1.5 15" ) );
		Assert.Equal( 1, result.Stats.Statics );
		Assert.Equal( 1, result.Stats.Objects );
	}

	[Fact]
	public void SleepingStaticScriptsReturnTheirValueWhenTheyFinish()
	{
		var s = new ScriptBuilder();
		s.Global( "got", Hs.Long );
		s.Script( "wait_and_get", Kind.Static, s.Call( "begin", Hs.Long, s.Do( "sleep", s.Int( 3 ) ), s.Int( 42 ) ), Hs.Long );
		s.Script( "main", Kind.Startup, s.Begin(
			s.Do( "set", s.GlobalRef( "got" ), s.Call( "wait_and_get", Hs.Long ) ),
			s.Do( "if", s.Call( "=", Hs.Boolean, s.GlobalRef( "got" ), s.Int( 42 ) ), s.Do( "print", s.Str( "got" ) ) ) ) );
		var host = new RecordingHost();
		var (level, result) = Load( s.Build(), host );
		Run( level, 10 );
		Assert.Equal( [4], host.TicksOf( "got" ) );
		Assert.Equal( 1, result.Stats.SleepingStatics );
	}

	[Fact]
	public void UntypedBuiltInsFallBackToHostCall()
	{
		var s = new ScriptBuilder();
		s.Script( "spawn", Kind.Startup, s.Do( "ai_place", s.Named( Hs.Ai, "marines" ) ) );
		var host = new RecordingHost();
		var (level, result) = Load( s.Build(), host );
		Run( level, 1 );
		Assert.Equal( [1], host.TicksOf( "call ai_place(marines)" ) );
		Assert.Equal( 1, result.Stats.Fallback["ai_place"] );
		Assert.Equal( 1, result.Stats.Names );
	}

	[Fact]
	public void TypedBuiltInsCallTheirHostMethod()
	{
		var s = new ScriptBuilder();
		s.Script( "setup", Kind.Startup, s.Do( "add_recycling_volume", s.Named( Hs.TriggerVolume, "garbage" ), s.Int( 10 ), s.Int( 30 ) ) );
		var host = new RecordingHost();
		var (level, result) = Load( s.Build(), host );
		Run( level, 1 );
		Assert.Equal( [1], host.TicksOf( "recycle garbage 10 30" ) );
		Assert.Equal( 1, result.Stats.Typed["add_recycling_volume"] );
	}

	[Fact]
	public void BeginRandomRunsEveryBranchOnceInASeededOrder()
	{
		List<string> Order( int seed )
		{
			var s = new ScriptBuilder();
			s.Script( "shuffle", Kind.Startup, s.Call( "begin_random", Hs.Void, s.Do( "print", s.Str( "1" ) ), s.Do( "print", s.Str( "2" ) ), s.Do( "print", s.Str( "3" ) ), s.Do( "print", s.Str( "4" ) ) ) );
			var host = new RecordingHost();
			var (level, _) = Load( s.Build(), host, seed );
			Run( level, 1 );
			return host.Events.Select( e => e.Event ).ToList();
		}

		var orders = Enumerable.Range( 0, 8 ).Select( Order ).ToList();
		foreach ( var order in orders )
			Assert.Equal( ["1", "2", "3", "4"], order.Order() );
		Assert.Equal( orders[3], Order( 3 ) );
		Assert.True( orders.Select( o => string.Concat( o ) ).Distinct().Count() > 1 );
	}

	[Fact]
	public void LogicAndArithmeticFoldConstants()
	{
		var s = new ScriptBuilder();
		s.Script( "folds", Kind.Startup, s.Begin(
			s.Do( "if", s.Call( "and", Hs.Boolean, s.Bool( true ), s.Call( ">", Hs.Boolean, s.Call( "*", Hs.Long, s.Int( 6 ), s.Int( 7 ) ), s.Int( 41 ) ) ), s.Do( "print", s.Str( "yes" ) ), s.Do( "print", s.Str( "no" ) ) ),
			s.Do( "if", s.Call( "or", Hs.Boolean, s.Bool( false ), s.Call( "<", Hs.Boolean, s.Call( "-", Hs.Real, s.Real( 1 ), s.Real( 2.5f ) ), s.Real( -2 ) ) ), s.Do( "print", s.Str( "bad" ) ) ) ) );
		var host = new RecordingHost();
		var (level, result) = Load( s.Build(), host );
		Run( level, 1 );
		Assert.Equal( ["yes"], host.Events.Select( e => e.Event ) );
		Assert.DoesNotContain( "\"no\"", result.Source );
	}

	[Fact]
	public void IntegerDivisionDividesAsReals()
	{
		var s = new ScriptBuilder();
		s.Global( "seven", Hs.Long, s.Int( 7 ) );
		s.Script( "divide", Kind.Startup, s.Do( "object_set_scale", s.Named( Hs.Scenery, "box" ), s.Call( "/", Hs.Real, s.GlobalRef( "seven" ), s.Int( 2 ) ), s.Short( 0 ) ) );
		var host = new RecordingHost();
		var (level, _) = Load( s.Build(), host );
		Run( level, 1 );
		Assert.Equal( [1], host.TicksOf( "scale box 3.5 0" ) );
	}

	[Fact]
	public void NamesThatAreNotCSharpIdentifiersStillCompile()
	{
		var s = new ScriptBuilder();
		s.Global( "class", Hs.Long, s.Int( 1 ) );
		s.Global( "Tick", Hs.Long, s.Int( 2 ) );
		s.Script( "base", Kind.Static, s.Do( "print", s.Str( "base \"quoted\"\n" ) ) );
		s.Script( "3-way.split", Kind.Startup, s.Begin( s.Call( "base", Hs.Void ), s.Do( "object_hide", s.Named( Hs.Scenery, "if" ), s.Bool( true ) ) ) );
		var host = new RecordingHost();
		var (level, _) = Load( s.Build(), host, map: "070-odd.map name" );
		Run( level, 1 );
		Assert.Equal( [1], host.TicksOf( "base \"quoted\"\n" ) );
		Assert.Equal( [1], host.TicksOf( "hide if True" ) );
	}

	[Fact]
	public void AThreadThatThrowsStopsAloneAndIsReported()
	{
		var s = new ScriptBuilder();
		s.Script( "bad", Kind.Continuous, s.Do( "list_get", s.Call( "players", Hs.ObjectList ), s.Int( 0 ) ) );
		s.Script( "good", Kind.Continuous, s.Do( "print", s.Str( "tick" ) ) );
		var host = new ThrowingHost();
		var (level, _) = Load( s.Build(), host );
		Run( level, 3 );
		Assert.Equal( [1, 2, 3], host.TicksOf( "tick" ) );
		Assert.Single( host.Failures );
		Assert.Equal( "bad", host.Failures[0].Thread );
	}

	sealed class ThrowingHost : IHaloScriptHost
	{
		readonly RecordingHost _inner = new();
		public List<(string Thread, Exception Error)> Failures => _inner.Failures;
		public List<int> TicksOf( string text ) => _inner.TicksOf( text );
		public HsObject Object( string name ) => _inner.Object( name );
		public HsName Name( string kind, string name ) => _inner.Name( kind, name );
		public void BeginTick( int tick ) => _inner.BeginTick( tick );
		public void ThreadWoken( string thread ) => _inner.ThreadWoken( thread );
		public void ThreadFailed( string thread, Exception e ) => _inner.ThreadFailed( thread, e );
		public void Call( string function, params object[] args ) => _inner.Call( function, args );
		public T Call<T>( string function, params object[] args ) => _inner.Call<T>( function, args );
		public T GetGlobal<T>( string name ) => _inner.GetGlobal<T>( name );
		public void SetGlobal( string name, object value ) => _inner.SetGlobal( name, value );
		public void Print( string text ) => _inner.Print( text );
		public void SceneryAnimationStart( HsObject scenery, string animationGraph, string animation ) { }
		public void SceneryAnimationStartLoop( HsObject scenery, string animationGraph, string animation ) { }
		public int SceneryGetAnimationTime( HsObject scenery ) => 0;
		public void ObjectSetCustomAnimationSpeed( HsObject obj, float speed ) { }
		public void ObjectSetFunctionVariable( HsObject obj, string variable, float value, float seconds ) { }
		public void ObjectClearFunctionVariable( HsObject obj, string variable ) { }
		public void ObjectHide( HsObject obj, bool hidden ) { }
		public void ObjectSetScale( HsObject obj, float scale, int ticks ) { }
		public void ObjectCinematicVisibility( HsObject obj, bool visible ) { }
		public void EffectNew( string effect, HsName flag ) { }
		public void SoundImpulseStart( string sound, HsObject source, float scale ) { }
		public bool VolumeTestPlayers( HsName volume ) => false;
		public bool VolumeTestObject( HsName volume, HsObject obj ) => false;
		public bool VolumeTestObjects( HsName volume, HsObjectList objects ) => false;
		public HsObjectList Players() => HsObjectList.Empty;
		public HsObject Unit( HsObject obj ) => obj;
		public HsObject ListGet( HsObjectList list, int index ) => throw new InvalidOperationException( "no players" );
		public int ListCount( HsObjectList list ) => 0;
		public void VehicleAutoTurret( HsObject vehicle, HsName volume, float value1, float value2, float value3 ) { }
		public void AddRecyclingVolume( HsName volume, int maxCount, int seconds ) { }
	}

	[Fact]
	public void CommandScriptsAreReportedAsGaps()
	{
		var s = new ScriptBuilder();
		s.Script( "cs_walk", Kind.CommandScript, s.Do( "print", s.Str( "walk" ) ) );
		s.Script( "main", Kind.Startup, s.Do( "print", s.Str( "cs_walk" ) ) );
		var translator = new Translator( s.Build(), "gaps" );
		translator.Translate();
		Assert.Equal( 1, translator.Stats.Skipped );
		Assert.Contains( translator.Stats.Gaps, g => g.Contains( "cs_walk" ) );
	}

	[Fact]
	public void FingerprintFollowsTheScripts()
	{
		ScenarioScripts Build( int value )
		{
			var s = new ScriptBuilder();
			s.Script( "intro", Kind.Startup, s.Do( "sleep", s.Int( value ) ) );
			return s.Build();
		}

		Assert.Equal( Build( 30 ).Fingerprint(), Build( 30 ).Fingerprint() );
		Assert.NotEqual( Build( 30 ).Fingerprint(), Build( 31 ).Fingerprint() );
		Assert.Matches( "^[0-9A-F]{64}$", Build( 30 ).Fingerprint() );
	}

	[Fact]
	public void TranslationIsDeterministic()
	{
		ScenarioScripts Build()
		{
			var s = new ScriptBuilder();
			s.Global( "g", Hs.Real, s.Real( 0.25f ) );
			s.Script( "a", Kind.Startup, s.Begin( s.Do( "object_hide", s.Named( Hs.Scenery, "x" ), s.Bool( true ) ), s.Do( "wake", s.Named( Hs.String, "b" ) ) ) );
			s.Script( "b", Kind.Dormant, s.Do( "effect_new", s.Str( "fx\\boom" ), s.Named( 14, "flag" ) ) );
			return s.Build();
		}

		Assert.Equal( new Translator( Build(), "same" ).Translate(), new Translator( Build(), "same" ).Translate() );
	}

	[Fact]
	public void CompiledTranslationsAreCachedByKey()
	{
		var s = new ScriptBuilder();
		s.Script( "intro", Kind.Startup, s.Do( "print", s.Str( "cached" ) ) );
		var scripts = s.Build();
		var directory = Path.Combine( Path.GetTempPath(), "blam-tests-" + Guid.NewGuid().ToString( "N" ) );
		try
		{
			var first = LevelScriptCompiler.For( scripts, "cache_test", directory );
			var second = LevelScriptCompiler.For( scripts, "cache_test", directory );
			Assert.False( first.Cached );
			Assert.True( second.Cached );
			Assert.Equal( first.Key, second.Key );
			Assert.StartsWith( "cache_test.", first.Key );
			Assert.True( File.Exists( Path.Combine( directory, first.Key + ".dll" ) ) );

			var host = new RecordingHost();
			var level = (LevelScript)Activator.CreateInstance( second.Type, host, 0 );
			level.Update();
			Assert.Equal( [1], host.TicksOf( "cached" ) );
		}
		finally
		{
			if ( Directory.Exists( directory ) )
				Directory.Delete( directory, true );
		}
	}
}
