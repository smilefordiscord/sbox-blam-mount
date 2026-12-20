using System;
using System.Collections.Generic;
using System.Linq;
using Blam.Halo3.Tags;

namespace Blam.Halo3;

// An object or editor-folder create/destroy step replayed from a Firefight scenario's survival startup script.
public enum SurvivalOperationKind
{
	CreateFolder,
	DestroyFolder,
	CreateObject,
	DestroyObject,
	DestroyContaining,
}

public readonly record struct SurvivalOperation( SurvivalOperationKind Kind, string Target );

// Phase B Firefight arena dressing derived from the scenario's compiled HaloScript (shared by ODST survival zone sets and Reach Firefight maps).
// Replays the entry script that switches to the Firefight zone set, its static init helper, and survival_mode (plus Reach's ammo-crate script) in order so later creates override earlier folder destroys (e.g. pod_dare in h100).
public sealed class SurvivalDressing
{
	// Predicates enabled in a standard Firefight match (ODST armory boons and Alpha Site side doors, Reach ammo crates).
	static readonly HashSet<string> EnabledPredicates = new( StringComparer.OrdinalIgnoreCase )
	{
		"survival_mode_scenario_boons_enable",
		"survival_mode_is_vanilla_variant",
		"survival_mode_ammo_crates_enable",
	};

	public IReadOnlyList<SurvivalOperation> Operations { get; }
	public IReadOnlyDictionary<string, float> DevicePositions { get; }
	public IReadOnlyDictionary<string, float> DeviceGroupPositions { get; }

	public SurvivalDressing( IReadOnlyList<SurvivalOperation> operations, IReadOnlyDictionary<string, float> devicePositions = null, IReadOnlyDictionary<string, float> deviceGroupPositions = null )
	{
		Operations = operations;
		DevicePositions = devicePositions ?? new Dictionary<string, float>( StringComparer.OrdinalIgnoreCase );
		DeviceGroupPositions = deviceGroupPositions ?? new Dictionary<string, float>( StringComparer.OrdinalIgnoreCase );
	}

	// Derives survival dressing for an ODST Firefight zone set or a Reach Firefight scenario; null on campaign, multiplayer, and Halo 3 scenes.
	public static SurvivalDressing Read( ScenarioTag scenario, ZoneSetScene zoneSet )
	{
		if ( scenario is null )
			return null;

		string zoneSetName;
		if ( zoneSet is { SurvivalOnly: true } )
			zoneSetName = zoneSet.ZoneSetName;
		else if ( zoneSet is null && scenario.IsSurvival() )
			zoneSetName = scenario.ZoneSets.FirstOrDefault()?.Name;
		else
			return null;

		if ( string.IsNullOrEmpty( zoneSetName ) )
			return null;

		return FromScripts( ScenarioScripts.Read( scenario.Tag ), zoneSetName );
	}

	// Engine-free AST extraction from compiled HaloScript, callable directly from Tier 1 tests.
	public static SurvivalDressing FromScripts( ScenarioScripts scripts, string zoneSetName )
	{
		if ( scripts is null || scripts.IsEmpty || string.IsNullOrEmpty( zoneSetName ) )
			return null;

		var byName = new Dictionary<string, ScenarioScripts.Script>( StringComparer.OrdinalIgnoreCase );
		foreach ( var script in scripts.Scripts )
		{
			if ( !string.IsNullOrEmpty( script.Name ) )
				byName.TryAdd( script.Name, script );
		}

		// Find the arena entry script calling (switch_zone_set <zoneSetName>).
		ScenarioScripts.Script entry = null;
		foreach ( var script in scripts.Scripts )
		{
			if ( SwitchesToZoneSet( scripts, script.Root, zoneSetName ) )
			{
				entry = script;
				break;
			}
		}
		if ( entry is null )
			return null;

		// Seed global string/folder/object values from their compiled initial expressions.
		var globals = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
		foreach ( var global in scripts.Globals )
		{
			if ( !string.IsNullOrEmpty( global.Name ) && scripts.Get( global.Initial ) is { IsPrimitive: true, Text.Length: > 0 } init )
				globals[global.Name] = init.Text;
		}

		var operations = new List<SurvivalOperation>();
		var devicePositions = new Dictionary<string, float>( StringComparer.OrdinalIgnoreCase );
		var deviceGroupPositions = new Dictionary<string, float>( StringComparer.OrdinalIgnoreCase );
		var visited = new HashSet<string>( StringComparer.OrdinalIgnoreCase );

		string ResolveText( uint datum )
		{
			if ( scripts.Get( datum ) is not { IsPrimitive: true, Text.Length: > 0 } node )
				return null;
			return node.IsVariable && globals.TryGetValue( node.Text, out var value ) ? value : node.Text;
		}

		float? ResolveFloat( uint datum )
		{
			if ( scripts.Get( datum ) is not { IsPrimitive: true } node )
				return null;
			return node.Type switch
			{
				ScenarioScripts.Real => BitConverter.UInt32BitsToSingle( node.Value ),
				ScenarioScripts.Short => (short)(node.Value & 0xFFFF),
				ScenarioScripts.Long => (int)node.Value,
				_ => null,
			};
		}

		void ExecuteScript( ScenarioScripts.Script script, bool inSurvivalMode )
		{
			if ( script is null || !visited.Add( script.Name ) )
				return;
			Walk( script.Root, inSurvivalMode );
		}

		void Walk( uint datum, bool inSurvivalMode )
		{
			if ( scripts.Get( datum ) is not { IsPrimitive: false } call )
				return;

			var fn = scripts.FunctionName( call );
			if ( string.IsNullOrEmpty( fn ) )
				return;

			var args = scripts.Arguments( call );
			if ( string.Equals( fn, "begin", StringComparison.OrdinalIgnoreCase ) )
			{
				foreach ( var arg in args )
					Walk( arg, inSurvivalMode );
				return;
			}

			if ( string.Equals( fn, "if", StringComparison.OrdinalIgnoreCase ) )
			{
				if ( args.Count >= 2 && scripts.Get( args[0] ) is { IsPrimitive: false } cond && scripts.FunctionName( cond ) is { } predicate && EnabledPredicates.Contains( predicate ) )
					Walk( args[1], inSurvivalMode );
				return;
			}

			// Stop before the wave/pregame runtime loop.
			if ( string.Equals( fn, "sleep_until", StringComparison.OrdinalIgnoreCase ) )
				return;

			if ( string.Equals( fn, "set", StringComparison.OrdinalIgnoreCase ) )
			{
				if ( args.Count >= 2 && scripts.Get( args[0] ) is { Text.Length: > 0 } target && ResolveText( args[1] ) is { Length: > 0 } value )
					globals[target.Text] = value;
				return;
			}

			if ( string.Equals( fn, "wake", StringComparison.OrdinalIgnoreCase ) )
			{
				if ( args.Count >= 1 && ResolveText( args[0] ) is { Length: > 0 } woken )
				{
					if ( string.Equals( woken, "survival_mode", StringComparison.OrdinalIgnoreCase ) && byName.TryGetValue( woken, out var survivalScript ) )
						ExecuteScript( survivalScript, inSurvivalMode: true );
					else if ( inSurvivalMode && string.Equals( woken, "survival_ammo_crate_create", StringComparison.OrdinalIgnoreCase ) && byName.TryGetValue( woken, out var ammoScript ) )
						ExecuteScript( ammoScript, inSurvivalMode: true );
				}
				return;
			}

			if ( string.Equals( fn, "object_create_folder", StringComparison.OrdinalIgnoreCase ) || string.Equals( fn, "object_create_folder_anew", StringComparison.OrdinalIgnoreCase ) )
			{
				if ( args.Count >= 1 && ResolveText( args[0] ) is { Length: > 0 } folder )
					operations.Add( new SurvivalOperation( SurvivalOperationKind.CreateFolder, folder ) );
				return;
			}

			if ( string.Equals( fn, "object_destroy_folder", StringComparison.OrdinalIgnoreCase ) )
			{
				if ( args.Count >= 1 && ResolveText( args[0] ) is { Length: > 0 } folder )
					operations.Add( new SurvivalOperation( SurvivalOperationKind.DestroyFolder, folder ) );
				return;
			}

			if ( string.Equals( fn, "object_create", StringComparison.OrdinalIgnoreCase ) || string.Equals( fn, "object_create_anew", StringComparison.OrdinalIgnoreCase ) )
			{
				if ( args.Count >= 1 && ResolveText( args[0] ) is { Length: > 0 } obj )
					operations.Add( new SurvivalOperation( SurvivalOperationKind.CreateObject, obj ) );
				return;
			}

			if ( string.Equals( fn, "object_destroy", StringComparison.OrdinalIgnoreCase ) )
			{
				if ( args.Count >= 1 && ResolveText( args[0] ) is { Length: > 0 } obj )
					operations.Add( new SurvivalOperation( SurvivalOperationKind.DestroyObject, obj ) );
				return;
			}

			if ( string.Equals( fn, "object_destroy_containing", StringComparison.OrdinalIgnoreCase ) )
			{
				if ( args.Count >= 1 && ResolveText( args[0] ) is { Length: > 0 } pattern )
					operations.Add( new SurvivalOperation( SurvivalOperationKind.DestroyContaining, pattern ) );
				return;
			}

			if ( string.Equals( fn, "device_set_position", StringComparison.OrdinalIgnoreCase ) || string.Equals( fn, "device_set_position_immediate", StringComparison.OrdinalIgnoreCase ) )
			{
				if ( args.Count >= 2 && ResolveText( args[0] ) is { Length: > 0 } device && ResolveFloat( args[1] ) is { } position )
					devicePositions[device] = position;
				return;
			}

			if ( string.Equals( fn, "device_group_set_immediate", StringComparison.OrdinalIgnoreCase ) )
			{
				if ( args.Count >= 2 && ResolveText( args[0] ) is { Length: > 0 } group && ResolveFloat( args[1] ) is { } position )
					deviceGroupPositions[group] = position;
				return;
			}

			// Direct static setup helpers called from the arena entry script (e.g. h100_initialize_survival_a/b).
			if ( !inSurvivalMode && byName.TryGetValue( fn, out var helper ) && helper.Type == ScenarioScripts.ScriptType.Static )
				ExecuteScript( helper, inSurvivalMode: false );
		}

		ExecuteScript( entry, inSurvivalMode: false );
		return operations.Count == 0 && devicePositions.Count == 0 && deviceGroupPositions.Count == 0
			? null
			: new SurvivalDressing( operations, devicePositions, deviceGroupPositions );
	}

	// Whether a placement ends up spawned after replaying the survival startup operations in order.
	public bool IsPlaced( ScenarioTag scenario, ScenarioPlacement placement ) =>
		placement is not null && IsPlaced( placement.NeverPlaced, placement.NotAutomatically, placement.Name, folder => scenario.InFolder( placement, folder ) );

	// Pure placement evaluation for tests and callers without a ScenarioTag.
	public bool IsPlaced( bool neverPlaced, bool notAutomatically, string objectName, Func<string, bool> inFolder )
	{
		if ( neverPlaced )
			return false;

		var exists = !notAutomatically;
		for ( var i = 0; i < Operations.Count; i++ )
		{
			var op = Operations[i];
			switch ( op.Kind )
			{
				case SurvivalOperationKind.CreateFolder:
					if ( inFolder is not null && inFolder( op.Target ) )
						exists = true;
					break;
				case SurvivalOperationKind.DestroyFolder:
					if ( inFolder is not null && inFolder( op.Target ) )
						exists = false;
					break;
				case SurvivalOperationKind.CreateObject:
					if ( !string.IsNullOrEmpty( objectName ) && string.Equals( objectName, op.Target, StringComparison.OrdinalIgnoreCase ) )
						exists = true;
					break;
				case SurvivalOperationKind.DestroyObject:
					if ( !string.IsNullOrEmpty( objectName ) && string.Equals( objectName, op.Target, StringComparison.OrdinalIgnoreCase ) )
						exists = false;
					break;
				case SurvivalOperationKind.DestroyContaining:
					if ( !string.IsNullOrEmpty( objectName ) && objectName.Contains( op.Target, StringComparison.OrdinalIgnoreCase ) )
						exists = false;
					break;
			}
		}
		return exists;
	}

	// Applies initial Firefight door/elevator position overrides from the survival startup script.
	public ScenarioPlacement ApplyDevicePosition( ScenarioTag scenario, ScenarioPlacement placement )
	{
		if ( placement is null || !placement.IsDevice )
			return placement;

		float? overridePosition = null;
		var groupIndex = placement.DevicePositionGroup();
		var groupNames = scenario.DeviceGroupNames();
		if ( groupIndex >= 0 && groupIndex < groupNames.Count && DeviceGroupPositions.TryGetValue( groupNames[groupIndex], out var groupPos ) )
			overridePosition = groupPos;
		if ( !string.IsNullOrEmpty( placement.Name ) && DevicePositions.TryGetValue( placement.Name, out var objectPos ) )
			overridePosition = objectPos;

		if ( overridePosition is not { } value )
			return placement;

		var clamped = Math.Clamp( value, 0f, 1f );
		if ( placement.DeviceReversed() )
			clamped = 1f - clamped;
		return placement with { DevicePosition = clamped };
	}

	static bool SwitchesToZoneSet( ScenarioScripts scripts, uint root, string zoneSetName )
	{
		var seen = new HashSet<uint>();
		var stack = new Stack<uint>();
		stack.Push( root );
		while ( stack.Count > 0 )
		{
			var datum = stack.Pop();
			if ( !seen.Add( datum ) || scripts.Get( datum ) is not { IsPrimitive: false } call )
				continue;

			var fn = scripts.FunctionName( call );
			var args = scripts.Arguments( call );
			if ( string.Equals( fn, "switch_zone_set", StringComparison.OrdinalIgnoreCase ) && args.Count >= 1
				&& scripts.Get( args[0] ) is { IsPrimitive: true } target
				&& string.Equals( target.Text, zoneSetName, StringComparison.OrdinalIgnoreCase ) )
				return true;

			for ( var i = 0; i < args.Count; i++ )
				stack.Push( args[i] );
		}
		return false;
	}
}
