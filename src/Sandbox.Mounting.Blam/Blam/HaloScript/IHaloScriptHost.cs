using System;
using System.Collections.Generic;

namespace Blam.HaloScript;

// Names a host method as the implementation of a HaloScript built-in; the translator reads these to type its calls.
[AttributeUsage( AttributeTargets.Method )]
public sealed class HsFunctionAttribute( string name ) : Attribute
{
	public string Name { get; } = name;
}

// The map a translated scenario class was generated from.
[AttributeUsage( AttributeTargets.Class )]
public sealed class MapAttribute( string name, string fingerprint ) : Attribute
{
	public string Name { get; } = name;
	public string Fingerprint { get; } = fingerprint;
}

// HaloScript's game_difficulty, ordered as Halo orders it.
public enum GameDifficulty { Easy, Normal, Heroic, Legendary }

// A placed object (scenery, device, vehicle...) the scripts name, resolved once; Native is whatever the host binds it to.
public sealed class HsObject( string name )
{
	public static readonly HsObject None = new( "none" );

	public string Name { get; } = name;
	public object Native { get; set; }

	public override string ToString() => Name;

	public static implicit operator HsObjectList( HsObject obj ) => obj is null || obj == None ? HsObjectList.Empty : new HsObjectList( [obj] );
}

public sealed class HsObjectList( IReadOnlyList<HsObject> items )
{
	public static readonly HsObjectList Empty = new( [] );

	public IReadOnlyList<HsObject> Items { get; } = items;

	public override string ToString() => $"[{string.Join( ", ", Items )}]";

	// HaloScript passes a list where an object goes as its first object.
	public static implicit operator HsObject( HsObjectList list ) => list is { Items.Count: > 0 } ? list.Items[0] : HsObject.None;
}

// Any other scenario-named thing (trigger volume, cutscene flag, ai, device group...), resolved once.
public sealed class HsName( string kind, string name )
{
	public string Kind { get; } = kind;
	public string Name { get; } = name;
	public object Native { get; set; }

	public override string ToString() => Name;
}

// What translated scripts call into: the built-ins the multiplayer scripts use, typed, and Call for everything else.
public interface IHaloScriptHost
{
	HsObject Object( string name );
	HsName Name( string kind, string name );

	void BeginTick( int tick );
	void ThreadWoken( string thread );
	void ThreadFailed( string thread, Exception e );

	// A built-in with no typed method here.
	void Call( string function, params object[] args );
	T Call<T>( string function, params object[] args );

	// Engine globals (not the scenario's own).
	T GetGlobal<T>( string name );
	void SetGlobal( string name, object value );

	[HsFunction( "print" )] void Print( string text );

	[HsFunction( "scenery_animation_start" )] void SceneryAnimationStart( HsObject scenery, string animationGraph, string animation );
	[HsFunction( "scenery_animation_start_loop" )] void SceneryAnimationStartLoop( HsObject scenery, string animationGraph, string animation );
	[HsFunction( "scenery_get_animation_time" )] int SceneryGetAnimationTime( HsObject scenery );
	[HsFunction( "object_set_custom_animation_speed" )] void ObjectSetCustomAnimationSpeed( HsObject obj, float speed );
	[HsFunction( "object_set_function_variable" )] void ObjectSetFunctionVariable( HsObject obj, string variable, float value, float seconds );
	[HsFunction( "object_clear_function_variable" )] void ObjectClearFunctionVariable( HsObject obj, string variable );
	[HsFunction( "object_hide" )] void ObjectHide( HsObject obj, bool hidden );
	[HsFunction( "object_set_scale" )] void ObjectSetScale( HsObject obj, float scale, int ticks );
	[HsFunction( "object_cinematic_visibility" )] void ObjectCinematicVisibility( HsObject obj, bool visible );

	[HsFunction( "effect_new" )] void EffectNew( string effect, HsName flag );
	[HsFunction( "sound_impulse_start" )] void SoundImpulseStart( string sound, HsObject source, float scale );

	[HsFunction( "volume_test_players" )] bool VolumeTestPlayers( HsName volume );
	[HsFunction( "volume_test_object" )] bool VolumeTestObject( HsName volume, HsObject obj );
	[HsFunction( "volume_test_objects" )] bool VolumeTestObjects( HsName volume, HsObjectList objects );

	[HsFunction( "players" )] HsObjectList Players();
	[HsFunction( "unit" )] HsObject Unit( HsObject obj );
	[HsFunction( "list_get" )] HsObject ListGet( HsObjectList list, int index );
	[HsFunction( "list_count" )] int ListCount( HsObjectList list );

	[HsFunction( "vehicle_auto_turret" )] void VehicleAutoTurret( HsObject vehicle, HsName volume, float value1, float value2, float value3 );
	[HsFunction( "add_recycling_volume" )] void AddRecyclingVolume( HsName volume, int maxCount, int seconds );
}
