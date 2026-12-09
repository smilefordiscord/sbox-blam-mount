using System.Globalization;
using Blam.HaloScript;

namespace Blam.Tests.Support;

// A script host that records what translated scripts do, tick by tick, and answers queries from settable functions.
public sealed class RecordingHost : IHaloScriptHost
{
	public int Tick { get; private set; }
	public List<(int Tick, string Event)> Events { get; } = [];
	public List<(string Thread, Exception Error)> Failures { get; } = [];

	public Func<int, HsName, bool> PlayersInVolume { get; set; } = ( _, _ ) => false;
	public Dictionary<string, object> EngineGlobals { get; } = new( StringComparer.OrdinalIgnoreCase );
	public Func<string, object[], object> CallResult { get; set; } = ( _, _ ) => null;

	void Log( string text ) => Events.Add( (Tick, text) );

	static string Format( object value ) => value switch
	{
		float f => f.ToString( "R", CultureInfo.InvariantCulture ),
		null => "null",
		_ => Convert.ToString( value, CultureInfo.InvariantCulture ),
	};

	// The ticks an event happened at.
	public List<int> TicksOf( string text ) => Events.Where( e => e.Event == text ).Select( e => e.Tick ).ToList();

	public HsObject Object( string name ) => new( name );
	public HsName Name( string kind, string name ) => new( kind, name );

	public void BeginTick( int tick ) => Tick = tick;
	public void ThreadWoken( string thread ) => Log( "woken " + thread );
	public void ThreadFailed( string thread, Exception e ) => Failures.Add( (thread, e) );

	public void Call( string function, params object[] args ) => Log( $"call {function}({string.Join( ", ", args.Select( Format ) )})" );

	public T Call<T>( string function, params object[] args )
	{
		Log( $"call {function}({string.Join( ", ", args.Select( Format ) )})" );
		return CallResult( function, args ) is T value ? value : default;
	}

	public T GetGlobal<T>( string name ) => EngineGlobals.TryGetValue( name, out var value ) && value is T typed ? typed : default;
	public void SetGlobal( string name, object value ) => EngineGlobals[name] = value;

	public void Print( string text ) => Log( text );

	public void SceneryAnimationStart( HsObject scenery, string animationGraph, string animation ) => Log( $"animate {scenery} {animation}" );
	public void SceneryAnimationStartLoop( HsObject scenery, string animationGraph, string animation ) => Log( $"loop {scenery} {animation}" );
	public int SceneryGetAnimationTime( HsObject scenery ) => 0;
	public void ObjectSetCustomAnimationSpeed( HsObject obj, float speed ) => Log( $"speed {obj} {Format( speed )}" );
	public void ObjectSetFunctionVariable( HsObject obj, string variable, float value, float seconds ) => Log( $"function {obj} {variable} {Format( value )}" );
	public void ObjectClearFunctionVariable( HsObject obj, string variable ) => Log( $"clear {obj} {variable}" );
	public void ObjectHide( HsObject obj, bool hidden ) => Log( $"hide {obj} {hidden}" );
	public void ObjectSetScale( HsObject obj, float scale, int ticks ) => Log( $"scale {obj} {Format( scale )} {ticks}" );
	public void ObjectCinematicVisibility( HsObject obj, bool visible ) => Log( $"visible {obj} {visible}" );
	public void EffectNew( string effect, HsName flag ) => Log( $"effect {effect} {flag}" );
	public void SoundImpulseStart( string sound, HsObject source, float scale ) => Log( $"sound {sound}" );
	public bool VolumeTestPlayers( HsName volume ) => PlayersInVolume( Tick, volume );
	public bool VolumeTestObject( HsName volume, HsObject obj ) => false;
	public bool VolumeTestObjects( HsName volume, HsObjectList objects ) => false;
	public HsObjectList Players() => HsObjectList.Empty;
	public HsObject Unit( HsObject obj ) => obj;
	public HsObject ListGet( HsObjectList list, int index ) => index >= 0 && index < list.Items.Count ? list.Items[index] : HsObject.None;
	public int ListCount( HsObjectList list ) => list.Items.Count;
	public void VehicleAutoTurret( HsObject vehicle, HsName volume, float value1, float value2, float value3 ) => Log( $"turret {vehicle}" );
	public void AddRecyclingVolume( HsName volume, int maxCount, int seconds ) => Log( $"recycle {volume} {maxCount} {seconds}" );
}
