using System;
using System.Collections.Generic;
using System.Linq;
using Blam;
using Halo.Vehicles;
using HaloShared;
using Sandbox.Mounting.Blam;
using WorldUnits = HaloShared.WorldUnits;

namespace HaloWeapons;

// Runs interactive Halo CE, Halo 2 and Halo 3 doors, buttons/switches, elevators and bridges across loaded Halo maps.
// Discovers loaded map markers, loads DeviceMapData lazily from DeviceCatalog, binds HaloDeviceMachine and HaloDeviceControl
// components to placed scene objects, runs host-authoritative proximity / switch activation with RPC sync, and scrubs
// SkinnedModelRenderer.Sequence.Time in Stage.StartFixedUpdate (PlaybackRate = 0) so MovingGeometry steps keyframed physics bodies in lockstep.
public sealed class HaloDevices : GameObjectSystem<HaloDevices>
{
	[ConVar( "halo_devices", ConVarFlags.Replicated, Help = "Enable interactive Halo CE / Halo 2 / Halo 3 doors, switches, elevators and bridges (default 1)." )]
	public static bool Enabled { get; set; } = true;

	// Campaign scripts don't run in the mount (docs/halo3/haloscript.md), so the doors only they open would stay shut.
	[ConVar( "halo_campaign_doors", ConVarFlags.Replicated | ConVarFlags.Saved, Help = "On campaign maps, doors only mission scripts open (named or grouped, not driven by a switch) open on approach instead, since campaign scripts don't run (default 1). Multiplayer maps are unaffected." )]
	public static bool CampaignDoors { get; set; } = true;

	const float ScanIntervalSeconds = 0.5f;
	const float MatchToleranceInches = 24f;
	const float NamedMatchToleranceInches = 48f;
	const float FallbackToleranceInches = 16f;

	static readonly string[] ObjectGroups = ["objects", "multiplayer"];

	internal sealed class ActiveMap
	{
		public string Key;
		public string GameIdent;
		public string MapName;
		public GameObject Marker;
		public DeviceMapData Data;
		public DeviceRuntimeState Runtime;
		public HaloDeviceMachine[] Machines;
		public HaloDeviceControl[] Controls;
		public float[] LastBroadcastGroupValues;
		public bool[] LastBroadcastGroupChanged;
		public float[] LastBroadcastLocalTargets;
	}

	readonly List<ActiveMap> _maps = new();
	readonly Dictionary<string, ActiveMap> _byKey = new( StringComparer.OrdinalIgnoreCase );
	readonly List<System.Numerics.Vector3> _actorBuffer = new();
	readonly List<DeviceEvent> _events = new();
	TimeUntil _nextScan;

	public HaloDevices( Scene scene ) : base( scene )
	{
		// Run in StartFixedUpdate (before Component.OnFixedUpdate) so MovingGeometry sees updated Sequence.Time in the exact same physics step.
		Listen( Stage.StartFixedUpdate, -10, FixedTick, "Halo.Devices" );
	}

	void FixedTick()
	{
		if ( !Game.IsPlaying || Scene.IsEditor || !Enabled )
			return;

		Prune();
		if ( _nextScan <= 0 )
		{
			_nextScan = ScanIntervalSeconds;
			Scan();
		}

		if ( _maps.Count == 0 )
			return;

		var dt = Time.Delta;
		if ( dt <= 0f )
			return;

		var isHost = Networking.IsHost;
		if ( isHost )
			CollectActors();

		for ( var i = 0; i < _maps.Count; i++ )
		{
			var map = _maps[i];
			map.Runtime.CampaignFallback = CampaignDoors && map.Data.Campaign;
			if ( isHost )
			{
				var proximityChanged = map.Runtime.UpdateProximity( System.Runtime.InteropServices.CollectionsMarshal.AsSpan( _actorBuffer ), dt );
				if ( proximityChanged )
					BroadcastChangedTargets( map );
			}

			_events.Clear();
			map.Runtime.Step( dt, _events );

			// Apply visual positions to every bound non-gear machine and control before MovingGeometry steps physics.
			for ( var m = 0; m < map.Machines.Length; m++ )
			{
				var comp = map.Machines[m];
				if ( comp.IsValid() )
					comp.ApplyPosition( map.Runtime.Machines[m].VisualPosition );
			}

			for ( var c = 0; c < map.Controls.Length; c++ )
			{
				var comp = map.Controls[c];
				if ( !comp.IsValid() )
					continue;
				var ctrlState = map.Runtime.Controls[c];
				comp.ApplyPosition( ctrlState.VisualPosition );
				comp.ApplyAvailability( !ctrlState.IsUnavailable );
			}

			// Play machine open/close/opened/closed audio locally in exact lockstep with the transition, only where a door is there to move.
			for ( var e = 0; e < _events.Count; e++ )
			{
				var ev = _events[e];
				if ( string.IsNullOrEmpty( ev.SoundPath ) )
					continue;

				if ( ev.Kind is DeviceEventKind.MachineOpening or DeviceEventKind.MachineClosing or DeviceEventKind.MachineOpened or DeviceEventKind.MachineClosed
					&& ev.Index >= 0 && ev.Index < map.Machines.Length && map.Machines[ev.Index].IsValid() )
					PlaySound( map.GameIdent, ev.SoundPath, map.Machines[ev.Index].WorldPosition );
			}
		}
	}

	void CollectActors()
	{
		_actorBuffer.Clear();
		foreach ( var player in Scene.GetAllComponents<PlayerController>() )
		{
			if ( !player.IsValid() || !player.Active || player.Health <= 0 )
				continue;
			// Sample center of player torso in Halo world units.
			_actorBuffer.Add( ToHalo( player.WorldPosition + Vector3.Up * 36f ) );
		}

		foreach ( var vehicle in Scene.GetAllComponents<HaloVehicle>() )
		{
			if ( !vehicle.IsValid() || !vehicle.Active )
				continue;
			_actorBuffer.Add( ToHalo( vehicle.WorldPosition ) );
		}
	}

	void Prune()
	{
		for ( var i = _maps.Count - 1; i >= 0; i-- )
		{
			var map = _maps[i];
			if ( map.Marker.IsValid() && map.Marker.Active )
				continue;

			_byKey.Remove( map.Key );
			_maps.RemoveAt( i );
		}
	}

	void Scan()
	{
		Claim( Scene );
		foreach ( var instance in Scene.GetAllComponents<MapInstance>().ToList() )
		{
			if ( instance.IsLoaded )
				Claim( instance.GameObject );
		}
	}

	void Claim( GameObject root )
	{
		foreach ( var marker in root.Children )
		{
			if ( !marker.IsValid() || !marker.Active )
				continue;

			if ( _maps.Any( m => m.Marker == marker ) )
				continue;

			if ( !TryIdentifyMarker( marker, out var gameIdent, out var mapName ) )
				continue;

			var data = DeviceCatalog.GetOrLoad( gameIdent, mapName );
			if ( data is null || data.IsEmpty )
				continue;

			var key = $"{gameIdent}:{mapName.ToLowerInvariant()}";
			if ( _byKey.ContainsKey( key ) )
				continue;

			var runtime = new DeviceRuntimeState( data );
			var map = new ActiveMap
			{
				Key = key,
				GameIdent = gameIdent,
				MapName = mapName,
				Marker = marker,
				Data = data,
				Runtime = runtime,
				Machines = new HaloDeviceMachine[data.Machines.Count],
				Controls = new HaloDeviceControl[data.Controls.Count],
				LastBroadcastGroupValues = runtime.Groups.Select( g => g.DesiredValue ).ToArray(),
				LastBroadcastGroupChanged = runtime.Groups.Select( g => g.Changed ).ToArray(),
				LastBroadcastLocalTargets = runtime.Machines.Select( m => m.LocalDesiredPosition ).ToArray(),
			};

			BindSceneObjects( root, map );
			var unbound = DisableImmovableMachines( map );
			_maps.Add( map );
			_byKey[key] = map;

			// Gears turn with the scene's own animation and are never bound.
			var boundMachines = map.Machines.Count( m => m.IsValid() );
			var gears = data.Machines.Count( m => m.Type == DeviceMachineType.Gear );
			var boundControls = map.Controls.Count( c => c.IsValid() );
			var scriptOnly = runtime.Machines.Count( m => m.ScriptOnlyDoor && m.Enabled );
			if ( boundMachines > 0 || boundControls > 0 )
				Log.Info( $"HaloDevices ({gameIdent}/{mapName}): bound {boundMachines}/{data.Machines.Count - gears} machines ({gears} gears), {boundControls}/{data.Controls.Count} controls, {data.DeviceGroups.Count} groups, {scriptOnly} script-only doors{(data.Campaign ? $" (halo_campaign_doors {(CampaignDoors ? 1 : 0)})" : "")}" );
			if ( unbound.Count > 0 )
				Log.Info( $"HaloDevices ({gameIdent}/{mapName}): {unbound.Count} machines held still and silent: {string.Join( "; ", unbound )}" );

			// Late-joining clients ask the host for current device group & machine states.
			if ( !Networking.IsHost )
				HaloDevicesNet.RequestFullSync( key );
		}
	}

	bool TryIdentifyMarker( GameObject marker, out string gameIdent, out string mapName )
	{
		var found = HaloSceneMarkers.Read( marker );
		gameIdent = found?.Game;
		mapName = found?.Map;
		return found is not null;
	}

	void BindSceneObjects( GameObject root, ActiveMap map )
	{
		var gen3 = HaloShared.HaloGames.IsGen3( map.GameIdent );
		var machineTag = gen3 ? "halo3_machine" : "machine";
		var controlTag = gen3 ? "halo3_control" : "control";

		var machineObjects = new List<GameObject>();
		var controlObjects = new List<GameObject>();

		foreach ( var group in root.Children )
		{
			if ( !group.IsValid() || !ObjectGroups.Contains( group.Name ) )
				continue;

			foreach ( var child in group.Children )
			{
				if ( !child.IsValid() || !child.Active )
					continue;
				if ( child.Tags.Has( machineTag, false ) )
					machineObjects.Add( child );
				else if ( child.Tags.Has( controlTag, false ) )
					controlObjects.Add( child );
			}
		}

		var claimedMachines = new HashSet<GameObject>();
		for ( var i = 0; i < map.Data.Machines.Count; i++ )
		{
			var def = map.Data.Machines[i];
			if ( def.Type == DeviceMachineType.Gear )
				continue;

			var expectedPos = root == Scene ? ToWorld( def.Position ) : root.WorldTransform.PointToWorld( ToWorld( def.Position ) );
			var go = MatchObject( machineObjects, claimedMachines, map.GameIdent, "placement_machine_", def.PlacementIndex, def.Name, def.TagPath, expectedPos );
			if ( go is null )
				continue;

			claimedMachines.Add( go );
			var comp = go.Components.Get<HaloDeviceMachine>() ?? go.AddComponent<HaloDeviceMachine>();
			comp.Initialize( this, map, i, def );
			comp.ApplyPosition( map.Runtime.Machines[i].VisualPosition );
			map.Machines[i] = comp;
		}

		var claimedControls = new HashSet<GameObject>();
		for ( var i = 0; i < map.Data.Controls.Count; i++ )
		{
			var def = map.Data.Controls[i];
			var expectedPos = root == Scene ? ToWorld( def.Position ) : root.WorldTransform.PointToWorld( ToWorld( def.Position ) );
			var go = MatchObject( controlObjects, claimedControls, map.GameIdent, "placement_control_", def.PlacementIndex, def.Name, def.TagPath, expectedPos );
			if ( go is null )
				continue;

			claimedControls.Add( go );
			var comp = go.Components.Get<HaloDeviceControl>() ?? go.AddComponent<HaloDeviceControl>();
			comp.Initialize( this, map, i, def );
			comp.ApplyPosition( map.Runtime.Controls[i].VisualPosition );
			comp.ApplyAvailability( !map.Runtime.Controls[i].IsUnavailable );
			map.Controls[i] = comp;
		}
	}

	// Machines with nothing in the scene to move (no object matched, or a model without a position animation) are stopped so they never play sounds or change state; returns why, one entry each.
	static List<string> DisableImmovableMachines( ActiveMap map )
	{
		var reasons = new List<string>();
		for ( var i = 0; i < map.Data.Machines.Count; i++ )
		{
			var def = map.Data.Machines[i];
			if ( def.Type == DeviceMachineType.Gear )
				continue;

			var comp = map.Machines[i];
			var reason = !comp.IsValid() ? "no scene object matched" : comp.CannotMoveReason();
			if ( reason is null )
				continue;

			map.Runtime.DisableMachine( i );
			var label = string.IsNullOrEmpty( def.Name ) ? TagFileName( def.TagPath ) : $"{TagFileName( def.TagPath )} ({def.Name})";
			reasons.Add( $"#{def.PlacementIndex} {label} at {def.Position.X:0.##},{def.Position.Y:0.##},{def.Position.Z:0.##}: {reason}" );
		}
		return reasons;
	}

	static GameObject MatchObject(
		List<GameObject> candidates,
		HashSet<GameObject> claimed,
		string gameIdent,
		string cePlacementPrefix,
		int placementIndex,
		string scriptName,
		string tagPath,
		Vector3 expectedPos )
	{
		// 1. Halo CE leaves exact placement_<kind>_<index> tags on placed objects.
		if ( gameIdent == "haloce" && placementIndex >= 0 )
		{
			var indexTag = $"{cePlacementPrefix}{placementIndex}";
			for ( var i = 0; i < candidates.Count; i++ )
			{
				var go = candidates[i];
				if ( !claimed.Contains( go ) && go.Tags.Has( indexTag, false ) )
					return go;
			}
		}

		// 2. Halo 3 appends " (<object name>)" to named placements.
		if ( !string.IsNullOrEmpty( scriptName ) )
		{
			var suffix = $" ({scriptName})";
			GameObject bestNamed = null;
			var bestNamedDistSq = NamedMatchToleranceInches * NamedMatchToleranceInches;
			for ( var i = 0; i < candidates.Count; i++ )
			{
				var go = candidates[i];
				if ( claimed.Contains( go ) || !go.Name.EndsWith( suffix, StringComparison.OrdinalIgnoreCase ) )
					continue;
				var distSq = go.WorldPosition.DistanceSquared( expectedPos );
				if ( distSq < bestNamedDistSq )
				{
					bestNamedDistSq = distSq;
					bestNamed = go;
				}
			}
			if ( bestNamed is not null )
				return bestNamed;
		}

		// 3. Match by tag file name + closest world position.
		var fileName = TagFileName( tagPath );
		GameObject bestFile = null;
		var bestFileDistSq = MatchToleranceInches * MatchToleranceInches;
		for ( var i = 0; i < candidates.Count; i++ )
		{
			var go = candidates[i];
			if ( claimed.Contains( go ) )
				continue;
			if ( !NameMatchesFile( go.Name, fileName ) )
				continue;
			var distSq = go.WorldPosition.DistanceSquared( expectedPos );
			if ( distSq < bestFileDistSq )
			{
				bestFileDistSq = distSq;
				bestFile = go;
			}
		}
		if ( bestFile is not null )
			return bestFile;

		// 4. Fallback: closest unmatched candidate of the right kind within tight tolerance.
		GameObject bestAny = null;
		var bestAnyDistSq = FallbackToleranceInches * FallbackToleranceInches;
		for ( var i = 0; i < candidates.Count; i++ )
		{
			var go = candidates[i];
			if ( claimed.Contains( go ) )
				continue;
			var distSq = go.WorldPosition.DistanceSquared( expectedPos );
			if ( distSq < bestAnyDistSq )
			{
				bestAnyDistSq = distSq;
				bestAny = go;
			}
		}
		return bestAny;
	}

	static bool NameMatchesFile( string goName, string fileName )
	{
		if ( string.IsNullOrEmpty( goName ) || string.IsNullOrEmpty( fileName ) )
			return false;
		if ( string.Equals( goName, fileName, StringComparison.OrdinalIgnoreCase ) )
			return true;
		return goName.StartsWith( fileName, StringComparison.OrdinalIgnoreCase )
			&& goName.Length > fileName.Length + 1
			&& goName[fileName.Length] == ' '
			&& goName[fileName.Length + 1] == '(';
	}

	static string TagFileName( string tagPath )
	{
		if ( string.IsNullOrEmpty( tagPath ) )
			return "";
		var normalized = tagPath.Replace( '\\', '/' );
		var slash = normalized.LastIndexOf( '/' );
		return slash >= 0 ? normalized[(slash + 1)..] : normalized;
	}

	// Host-authoritative operations

	internal void HostActivateControl( string mapKey, int controlIndex, GameObject user = null )
	{
		if ( !Networking.IsHost || !_byKey.TryGetValue( mapKey, out var map ) )
			return;
		if ( controlIndex < 0 || controlIndex >= map.Data.Controls.Count )
			return;

		var ctrlDef = map.Data.Controls[controlIndex];
		if ( ctrlDef.IsHealthStation )
		{
			HostActivateHealthStation( map, controlIndex, ctrlDef, user );
			return;
		}

		_events.Clear();
		var activated = map.Runtime.ActivateControl( controlIndex, _events );
		FinishHostControlAction( map, controlIndex, activated );
	}

	// Validates range and injury before healing body health only and starting the station cooldown.
	void HostActivateHealthStation( ActiveMap map, int controlIndex, ControlDef ctrlDef, GameObject user )
	{
		var player = user.IsValid() ? user.GetComponent<PlayerController>() : null;
		if ( !player.IsValid() || player.Health <= 0f )
			return;

		var stationPos = map.Controls[controlIndex].IsValid()
			? map.Controls[controlIndex].WorldPosition
			: ToWorld( ctrlDef.Position );
		if ( player.WorldPosition.Distance( stationPos ) > 192f )
			return;

		if ( !map.Runtime.CanActivateControl( controlIndex, out _ ) )
			return;

		var maxHealth = HaloPlayerVitals.GetMaxHealth( player );
		if ( !HaloPlayerVitals.TryHeal( player, maxHealth ) )
			return;

		_events.Clear();
		var activated = map.Runtime.ActivateControl( controlIndex, _events );
		FinishHostControlAction( map, controlIndex, activated );
		if ( activated )
			HaloDevicesNet.BroadcastHealthEffect( map.GameIdent, ctrlDef.RechargeEffect, player.GameObject, stationPos );
	}

	internal void HostTriggerControlDestroyed( string mapKey, int controlIndex )
	{
		if ( !Networking.IsHost || !_byKey.TryGetValue( mapKey, out var map ) )
			return;
		if ( controlIndex < 0 || controlIndex >= map.Data.Controls.Count )
			return;

		_events.Clear();
		var activated = map.Runtime.TriggerControlDestroyed( controlIndex, _events );
		FinishHostControlAction( map, controlIndex, activated );
	}

	void FinishHostControlAction( ActiveMap map, int controlIndex, bool activated )
	{
		var ctrlDef = map.Data.Controls[controlIndex];
		var ctrlState = map.Runtime.Controls[controlIndex];
		if ( activated )
		{
			HaloDevicesNet.BroadcastControlState( map.Key, controlIndex, ctrlState.LocalDesiredPosition, ctrlState.UsedOnce, ctrlState.CooldownRemaining );
			BroadcastChangedTargets( map );
		}

		var soundPos = map.Controls[controlIndex].IsValid()
			? map.Controls[controlIndex].WorldPosition
			: ToWorld( ctrlDef.Position );

		for ( var i = 0; i < _events.Count; i++ )
		{
			var ev = _events[i];
			if ( !string.IsNullOrEmpty( ev.SoundPath ) )
				HaloDevicesNet.BroadcastSound( map.GameIdent, ev.SoundPath, soundPos );
		}
	}

	internal void HostMeleeOpen( string mapKey, int machineIndex )
	{
		if ( !Networking.IsHost || !_byKey.TryGetValue( mapKey, out var map ) )
			return;
		if ( map.Runtime.TryMeleeOpenMachine( machineIndex ) )
			BroadcastChangedTargets( map );
	}

	internal void HostSendFullSync( string mapKey )
	{
		if ( !Networking.IsHost || !_byKey.TryGetValue( mapKey, out var map ) )
			return;

		for ( var g = 0; g < map.Runtime.Groups.Count; g++ )
		{
			var grp = map.Runtime.Groups[g];
			if ( grp.Changed || MathF.Abs( grp.DesiredValue - grp.Def.InitialValue ) > 1e-4f )
				HaloDevicesNet.BroadcastGroupState( map.Key, g, grp.DesiredValue, grp.Changed );
		}

		for ( var m = 0; m < map.Runtime.Machines.Count; m++ )
		{
			var mach = map.Runtime.Machines[m];
			if ( mach.IsGear )
				continue;
			HaloDevicesNet.BroadcastMachineState( map.Key, m, mach.ActualPosition, mach.LocalDesiredPosition, mach.UsedOnce );
		}

		for ( var c = 0; c < map.Runtime.Controls.Count; c++ )
		{
			var ctrl = map.Runtime.Controls[c];
			if ( ctrl.UsedOnce || ctrl.IsCoolingDown || MathF.Abs( ctrl.LocalDesiredPosition - (ctrl.Def.InitiallyOpen ? 1f : 0f) ) > 1e-4f )
				HaloDevicesNet.BroadcastControlState( map.Key, c, ctrl.LocalDesiredPosition, ctrl.UsedOnce, ctrl.CooldownRemaining );
		}
	}

	void BroadcastChangedTargets( ActiveMap map )
	{
		for ( var g = 0; g < map.Runtime.Groups.Count; g++ )
		{
			var grp = map.Runtime.Groups[g];
			if ( MathF.Abs( grp.DesiredValue - map.LastBroadcastGroupValues[g] ) > 1e-4f || grp.Changed != map.LastBroadcastGroupChanged[g] )
			{
				map.LastBroadcastGroupValues[g] = grp.DesiredValue;
				map.LastBroadcastGroupChanged[g] = grp.Changed;
				HaloDevicesNet.BroadcastGroupState( map.Key, g, grp.DesiredValue, grp.Changed );
			}
		}

		for ( var m = 0; m < map.Runtime.Machines.Count; m++ )
		{
			var mach = map.Runtime.Machines[m];
			if ( mach.IsGear )
				continue;
			if ( MathF.Abs( mach.LocalDesiredPosition - map.LastBroadcastLocalTargets[m] ) > 1e-4f )
			{
				map.LastBroadcastLocalTargets[m] = mach.LocalDesiredPosition;
				HaloDevicesNet.BroadcastMachineState( map.Key, m, mach.ActualPosition, mach.LocalDesiredPosition, mach.UsedOnce );
			}
		}
	}

	// Client-side sync receivers

	internal void ReceiveGroupState( string mapKey, int groupIndex, float desiredValue, bool changed )
	{
		if ( Networking.IsHost || !_byKey.TryGetValue( mapKey, out var map ) )
			return;
		map.Runtime.ApplySyncedGroup( groupIndex, desiredValue, changed );
	}

	internal void ReceiveMachineState( string mapKey, int machineIndex, float actualPosition, float localDesiredPosition, bool usedOnce )
	{
		if ( Networking.IsHost || !_byKey.TryGetValue( mapKey, out var map ) )
			return;
		map.Runtime.ApplySyncedMachine( machineIndex, actualPosition, localDesiredPosition, usedOnce );
		if ( machineIndex >= 0 && machineIndex < map.Machines.Length && map.Machines[machineIndex].IsValid() )
			map.Machines[machineIndex].ApplyPosition( map.Runtime.Machines[machineIndex].VisualPosition );
	}

	internal void ReceiveControlState( string mapKey, int controlIndex, float localDesiredPosition, bool usedOnce, float cooldownRemaining )
	{
		if ( Networking.IsHost || !_byKey.TryGetValue( mapKey, out var map ) )
			return;
		map.Runtime.ApplySyncedControl( controlIndex, localDesiredPosition, usedOnce, cooldownRemaining );
		if ( controlIndex >= 0 && controlIndex < map.Controls.Length && map.Controls[controlIndex].IsValid() )
		{
			var ctrlState = map.Runtime.Controls[controlIndex];
			map.Controls[controlIndex].ApplyPosition( ctrlState.VisualPosition );
			map.Controls[controlIndex].ApplyAvailability( !ctrlState.IsUnavailable );
		}
	}

	// Sound playback helper

	static readonly Dictionary<string, SoundEvent> SoundCache = new( StringComparer.OrdinalIgnoreCase );

	internal static void PlaySound( string gameIdent, string soundPath, Vector3 position )
	{
		if ( string.IsNullOrEmpty( gameIdent ) || string.IsNullOrEmpty( soundPath ) )
			return;

		var fullPath = $"mount://{gameIdent}/{soundPath}.sound";
		if ( !SoundCache.TryGetValue( fullPath, out var ev ) || !ev.IsValid() )
		{
			ev = Sandbox.Mounting.Directory.Get( gameIdent )?.GetByPath( fullPath ) is not null
				? GameResource.Load<SoundEvent>( fullPath )
				: null;
			SoundCache[fullPath] = ev;
		}

		if ( ev.IsValid() )
			Sandbox.Sound.Play( ev, position );
	}

	internal static Vector3 ToWorld( System.Numerics.Vector3 haloPoint ) =>
		new Vector3( haloPoint.X, haloPoint.Y, haloPoint.Z ) * WorldUnits.WorldScale;

	internal static System.Numerics.Vector3 ToHalo( Vector3 sboxPoint ) =>
		new System.Numerics.Vector3( sboxPoint.x, sboxPoint.y, sboxPoint.z ) / WorldUnits.WorldScale;
}

/// <summary>
/// Runtime driver attached to a placed Halo door, bridge or platform (<c>mach</c>).
/// Scrubs its <see cref="SkinnedModelRenderer"/> position animation at <c>PlaybackRate = 0</c> so
/// <see cref="MovingGeometry"/> sweeps its keyframed physics bodies in exact lockstep.
/// </summary>
public sealed class HaloDeviceMachine : Component, Component.IDamageable
{
	HaloDevices _system;
	HaloDevices.ActiveMap _map;
	int _machineIndex = -1;
	MachineDef _def;
	SkinnedModelRenderer _renderer;
	string _positionSequence;
	float _lastAppliedPosition = -1f;

	public MachineDef Definition => _def;

	internal void Initialize( HaloDevices system, HaloDevices.ActiveMap map, int machineIndex, MachineDef def )
	{
		_system = system;
		_map = map;
		_machineIndex = machineIndex;
		_def = def;

		_renderer = Components.Get<SkinnedModelRenderer>();
		if ( _renderer.IsValid() && _renderer.Model is { AnimationCount: > 0 } model )
		{
			_positionSequence = FindPositionSequence( model, _renderer.Sequence.Name, map.GameIdent );
			if ( !string.IsNullOrEmpty( _positionSequence ) )
			{
				_renderer.UseAnimGraph = false;
				_renderer.Sequence.Name = _positionSequence;
				_renderer.Sequence.Looping = false;
				_renderer.Sequence.Blending = false;
				_renderer.PlaybackRate = 0f;
			}

			EnsureMovingCollision( _renderer );
		}

		_lastAppliedPosition = -1f;
	}

	void EnsureMovingCollision( SkinnedModelRenderer renderer )
	{
		if ( renderer.Model?.Physics is not { Parts.Count: > 0 } )
			return;

		// Never attach ModelPhysics/Rigidbody to map doors or platforms — MovingGeometry drives direct keyframed PhysicsBodies
		// (Component = renderer) from renderer.Model.Physics so Sandbox's Physgun cannot hover, grab or unfreeze them.
		MovingGeometry.StripLegacyModelPhysics( GameObject );
		GameObject.Tags.Add( MovingGeometry.Tag );
		MovingGeometry.EnsureBound( GameObject );
	}

	// Null when it has a position animation to move by, else why not (for HaloDevices' log).
	internal string CannotMoveReason()
	{
		if ( !_renderer.IsValid() )
		{
			var model = Components.Get<ModelRenderer>()?.Model;
			return model is null ? "no model" : $"model {model.ResourcePath} has no animations";
		}

		if ( string.IsNullOrEmpty( _positionSequence ) )
		{
			var model = _renderer.Model;
			var names = model is null ? "" : string.Join( ", ", Enumerable.Range( 0, model.AnimationCount ).Select( model.GetAnimationName ) );
			return $"no position animation in {model?.ResourcePath} ({names})";
		}

		return null;
	}

	internal void ApplyPosition( float visualPosition )
	{
		if ( !_renderer.IsValid() || string.IsNullOrEmpty( _positionSequence ) )
			return;

		visualPosition = Math.Clamp( visualPosition, 0f, 1f );

		if ( _renderer.PlaybackRate != 0f )
			_renderer.PlaybackRate = 0f;

		if ( _renderer.Sequence.Name != _positionSequence )
		{
			_renderer.Sequence.Name = _positionSequence;
			_renderer.Sequence.Looping = false;
			_renderer.Sequence.Blending = false;
		}

		var so = _renderer.SceneModel;
		if ( !so.IsValid() )
			return;

		var duration = so.CurrentSequence.Duration;
		if ( duration <= 0f )
			return;

		if ( MathF.Abs( visualPosition - _lastAppliedPosition ) <= 1e-5f )
			return;

		_lastAppliedPosition = visualPosition;
		var time = visualPosition * duration;
		so.CurrentSequence.Time = time;
		_renderer.Sequence.Time = time;
	}

	public void OnDamage( in DamageInfo damage )
	{
		if ( _def is null || !_def.OpenedByMeleeAttack || _system is null || _map is null )
			return;

		var isMelee = damage.Tags.Contains( "melee" )
			|| damage.Position.DistanceSquared( damage.Origin ) <= 140f * 140f;
		if ( !isMelee )
			return;

		if ( Networking.IsHost )
			_system.HostMeleeOpen( _map.Key, _machineIndex );
		else
			HaloDevicesNet.RequestMeleeOpen( _map.Key, _machineIndex );
	}

	internal static string FindPositionSequence( Model model, string currentSequence, string gameIdent )
	{
		if ( model is null || model.AnimationCount <= 0 )
			return null;

		static bool IsStillOrLoop( string name ) => name.EndsWith( ":closed", StringComparison.OrdinalIgnoreCase )
			|| name.EndsWith( ":open", StringComparison.OrdinalIgnoreCase )
			|| name.EndsWith( ":loop", StringComparison.OrdinalIgnoreCase )
			|| name.EndsWith( "_wrapped", StringComparison.OrdinalIgnoreCase );

		var names = new List<string>();
		for ( var i = 0; i < model.AnimationCount; i++ )
		{
			var name = model.GetAnimationName( i );
			if ( string.IsNullOrEmpty( name ) )
				continue;
			if ( string.Equals( name, "device:position", StringComparison.OrdinalIgnoreCase ) )
				return name;
			names.Add( name );
		}

		// The scene starts a device on its position animation, which Halo 2 and Halo CE find through the graph (its position label or device slot) whatever it's called.
		if ( !string.IsNullOrEmpty( currentSequence ) && !IsStillOrLoop( currentSequence ) && names.Contains( currentSequence, StringComparer.OrdinalIgnoreCase ) )
			return currentSequence;

		// No other animation (an idle, a scripted fall) is a position animation: without one the device can't move.
		return names.FirstOrDefault( n => !IsStillOrLoop( n ) && n.Contains( "position", StringComparison.OrdinalIgnoreCase ) );
	}
}

/// <summary>
/// Pressable (and optionally shootable) Halo switch or button (<c>ctrl</c>) implementing <see cref="Component.IPressable"/>.
/// </summary>
public sealed class HaloDeviceControl : Component, Component.IPressable, Component.IDamageable
{
	const float PressCooldownSeconds = 0.25f;

	HaloDevices _system;
	HaloDevices.ActiveMap _map;
	int _controlIndex = -1;
	ControlDef _def;
	SkinnedModelRenderer _renderer;
	ModelRenderer _modelRenderer;
	string _positionSequence;
	float _lastAppliedPosition = -1f;
	bool _lastAvailable = true;
	TimeUntil _nextPressAllowed;

	public ControlDef Definition => _def;

	internal void Initialize( HaloDevices system, HaloDevices.ActiveMap map, int controlIndex, ControlDef def )
	{
		_system = system;
		_map = map;
		_controlIndex = controlIndex;
		_def = def;

		_renderer = Components.Get<SkinnedModelRenderer>();
		_modelRenderer = (ModelRenderer)_renderer ?? Components.Get<ModelRenderer>();
		_lastAvailable = true;
		if ( _renderer.IsValid() && _renderer.Model is { AnimationCount: > 0 } model )
		{
			_positionSequence = HaloDeviceMachine.FindPositionSequence( model, _renderer.Sequence.Name, map.GameIdent );
			if ( !string.IsNullOrEmpty( _positionSequence ) )
			{
				_renderer.UseAnimGraph = false;
				_renderer.Sequence.Name = _positionSequence;
				_renderer.Sequence.Looping = false;
				_renderer.Sequence.Blending = false;
				_renderer.PlaybackRate = 0f;
			}
		}

		// Strip any legacy ModelPhysics/Rigidbody so controls can never be grabbed with Sandbox's Physgun.
		MovingGeometry.StripLegacyModelPhysics( GameObject );

		// Ensure IPressable traces can always hit the control even if its collision model is empty.
		if ( Components.Get<Collider>() is null && _renderer?.Model?.Physics is not { Parts.Count: > 0 } )
		{
			var bounds = Components.Get<ModelRenderer>()?.Model?.Bounds ?? BBox.FromPositionAndSize( Vector3.Zero, 24f );
			var box = GameObject.AddComponent<BoxCollider>();
			box.Center = bounds.Center;
			box.Scale = bounds.Size.ComponentMax( new Vector3( 16f, 16f, 16f ) );
		}
		else if ( _renderer.IsValid() && !string.IsNullOrEmpty( _positionSequence ) && _renderer.Model?.Physics is { Parts.Count: > 0 } )
		{
			GameObject.Tags.Add( MovingGeometry.Tag );
			MovingGeometry.EnsureBound( GameObject );
		}

		_lastAppliedPosition = -1f;
	}

	internal void ApplyPosition( float visualPosition )
	{
		if ( !_renderer.IsValid() || string.IsNullOrEmpty( _positionSequence ) )
			return;

		visualPosition = Math.Clamp( visualPosition, 0f, 1f );

		if ( _renderer.PlaybackRate != 0f )
			_renderer.PlaybackRate = 0f;

		if ( _renderer.Sequence.Name != _positionSequence )
		{
			_renderer.Sequence.Name = _positionSequence;
			_renderer.Sequence.Looping = false;
			_renderer.Sequence.Blending = false;
		}

		var so = _renderer.SceneModel;
		if ( !so.IsValid() )
			return;

		var duration = so.CurrentSequence.Duration;
		if ( duration <= 0f )
			return;

		if ( MathF.Abs( visualPosition - _lastAppliedPosition ) <= 1e-5f )
			return;

		_lastAppliedPosition = visualPosition;
		var time = visualPosition * duration;
		so.CurrentSequence.Time = time;
		_renderer.Sequence.Time = time;
	}

	// Hides an un-animated health station medkit while cooling down or consumed so only its cabinet remains visible.
	internal void ApplyAvailability( bool available )
	{
		if ( _def is null || !_def.IsHealthStation || !string.IsNullOrEmpty( _positionSequence ) )
			return;
		if ( !_modelRenderer.IsValid() || _lastAvailable == available )
			return;
		_lastAvailable = available;
		_modelRenderer.Enabled = available;
	}

	bool IPressable.CanPress( IPressable.Event e ) =>
		Enabled && _def is not null && !_def.NotUsableFromAnySide && _def.TriggersWhen != DeviceControlTrigger.Destroyed;

	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e )
	{
		if ( _def is null || _map is null || _def.NotUsableFromAnySide || _def.TriggersWhen == DeviceControlTrigger.Destroyed )
			return null;

		var canActivate = _map.Runtime.CanActivateControl( _controlIndex, out var reason );
		if ( !canActivate )
		{
			if ( reason == ControlDenyReason.CoolingDown )
			{
				var seconds = Math.Max( 1, (int)MathF.Ceiling( _map.Runtime.Controls[_controlIndex].CooldownRemaining ) );
				return new IPressable.Tooltip( _def.IsHealthStation ? $"Recharging ({seconds}s)" : $"Wait ({seconds}s)", "hourglass_empty", null, Enabled: false, Pressable: this );
			}

			if ( _def.IsHealthStation && reason == ControlDenyReason.AlreadyUsed )
				return new IPressable.Tooltip( "Health Station Empty", "local_hospital", null, Enabled: false, Pressable: this );

			return reason switch
			{
				ControlDenyReason.Unpowered => new IPressable.Tooltip( "No Power", "lock", null, Enabled: false, Pressable: this ),
				ControlDenyReason.Locked or ControlDenyReason.AlreadyUsed => new IPressable.Tooltip( "Locked", "lock", null, Enabled: false, Pressable: this ),
				ControlDenyReason.AlreadyAtTarget => new IPressable.Tooltip( "Activated", "check_circle", null, Enabled: false, Pressable: this ),
				_ => null,
			};
		}

		if ( _def.IsHealthStation )
		{
			if ( e.Source is PlayerController player && HaloPlayerVitals.GetHealth( player ) >= HaloPlayerVitals.GetMaxHealth( player ) - 0.01f )
				return new IPressable.Tooltip( "Health Full", "local_hospital", null, Enabled: false, Pressable: this );
			return new IPressable.Tooltip( BuildPromptTitle(), "local_hospital", null, Enabled: true, Pressable: this );
		}

		return new IPressable.Tooltip( BuildPromptTitle(), "touch_app", null, Enabled: true, Pressable: this );
	}

	bool IPressable.Press( IPressable.Event e )
	{
		if ( _def is null || _system is null || _map is null || _nextPressAllowed > 0 )
			return false;

		GameObject user = null;
		if ( _def.IsHealthStation )
		{
			if ( e.Source is not PlayerController player || player.Health <= 0f )
				return false;
			if ( !_map.Runtime.CanActivateControl( _controlIndex, out _ ) )
				return false;
			if ( HaloPlayerVitals.GetHealth( player ) >= HaloPlayerVitals.GetMaxHealth( player ) - 0.01f )
				return false;
			user = player.GameObject;
		}

		_nextPressAllowed = PressCooldownSeconds;

		if ( Networking.IsHost )
			_system.HostActivateControl( _map.Key, _controlIndex, user );
		else
			HaloDevicesNet.RequestControlPress( _map.Key, _controlIndex, user );

		return true;
	}

	bool IPressable.Pressing( IPressable.Event e ) => false;

	public void OnDamage( in DamageInfo damage )
	{
		if ( _def is null || _def.TriggersWhen != DeviceControlTrigger.Destroyed || _system is null || _map is null )
			return;

		if ( Networking.IsHost )
			_system.HostTriggerControlDestroyed( _map.Key, _controlIndex );
		else
			HaloDevicesNet.RequestControlDestroyed( _map.Key, _controlIndex );
	}

	string BuildPromptTitle()
	{
		var current = _map.Runtime.GetControlDesiredPosition( _controlIndex );
		var opening = _def.Type switch
		{
			DeviceControlType.OnButton => true,
			DeviceControlType.OffButton => false,
			DeviceControlType.CallButton => _def.CallValue >= 0.5f,
			_ => current < 0.5f,
		};

		// Prefer explicit Halo 2/3 action string if meaningful.
		if ( !string.IsNullOrWhiteSpace( _def.ActionString ) )
		{
			var formatted = FormatActionString( _def.ActionString, opening );
			if ( !string.IsNullOrEmpty( formatted ) )
				return formatted;
		}

		// Infer a natural prompt from linked machines sharing the same position group.
		if ( _def.PositionGroup >= 0 )
		{
			foreach ( var mach in _map.Data.Machines )
			{
				if ( mach.PositionGroup != _def.PositionGroup )
					continue;

				var hint = $"{mach.TagPath} {mach.Name}";
				if ( hint.Contains( "gate", StringComparison.OrdinalIgnoreCase ) )
					return opening ? "Open Gate" : "Close Gate";
				if ( hint.Contains( "bridge", StringComparison.OrdinalIgnoreCase ) )
					return opening ? "Extend Bridge" : "Retract Bridge";
				if ( mach.IsElevator || hint.Contains( "elevator", StringComparison.OrdinalIgnoreCase ) || hint.Contains( "lift", StringComparison.OrdinalIgnoreCase ) )
					return "Activate Lift";
				if ( hint.Contains( "door", StringComparison.OrdinalIgnoreCase ) )
					return opening ? "Open Door" : "Close Door";
			}
		}

		return _def.Type switch
		{
			DeviceControlType.OffButton => "Deactivate Switch",
			DeviceControlType.CallButton => "Call",
			DeviceControlType.Health => "Use Health Station",
			_ => "Activate Switch",
		};
	}

	static string FormatActionString( string actionString, bool opening )
	{
		var clean = actionString.Trim();
		if ( clean.Equals( "device_health", StringComparison.OrdinalIgnoreCase ) )
			return "Use Health Station";
		if ( clean.Equals( "generic_switch", StringComparison.OrdinalIgnoreCase )
			|| clean.Equals( "switch", StringComparison.OrdinalIgnoreCase )
			|| clean.Equals( "use", StringComparison.OrdinalIgnoreCase ) )
			return "Activate Switch";

		if ( clean.Contains( "gate", StringComparison.OrdinalIgnoreCase ) )
			return opening ? "Open Gate" : "Close Gate";
		if ( clean.Contains( "bridge", StringComparison.OrdinalIgnoreCase ) )
			return opening ? "Extend Bridge" : "Retract Bridge";
		if ( clean.Contains( "door", StringComparison.OrdinalIgnoreCase ) )
			return opening ? "Open Door" : "Close Door";
		if ( clean.Contains( "lift", StringComparison.OrdinalIgnoreCase ) || clean.Contains( "elevator", StringComparison.OrdinalIgnoreCase ) )
			return "Activate Lift";

		// Convert snake_case string id to Title Case.
		var parts = clean.Split( '_', StringSplitOptions.RemoveEmptyEntries );
		if ( parts.Length == 0 )
			return null;

		for ( var i = 0; i < parts.Length; i++ )
		{
			var p = parts[i];
			parts[i] = char.ToUpperInvariant( p[0] ) + (p.Length > 1 ? p[1..].ToLowerInvariant() : "");
		}
		return string.Join( ' ', parts );
	}
}

/// <summary>
/// Network RPCs synchronizing Halo device activations, group state, machine positions and sounds across host and clients.
/// </summary>
public static class HaloDevicesNet
{
	[Rpc.Host]
	public static void RequestControlPress( string mapKey, int controlIndex, GameObject user = null )
	{
		if ( Rpc.Caller is not null && !Rpc.Caller.IsHost && user.IsValid() && user.Network.Owner != Rpc.Caller )
			return;
		Game.ActiveScene?.GetSystem<HaloDevices>()?.HostActivateControl( mapKey, controlIndex, user );
	}

	[Rpc.Host]
	public static void RequestControlDestroyed( string mapKey, int controlIndex )
	{
		Game.ActiveScene?.GetSystem<HaloDevices>()?.HostTriggerControlDestroyed( mapKey, controlIndex );
	}

	[Rpc.Host]
	public static void RequestMeleeOpen( string mapKey, int machineIndex )
	{
		Game.ActiveScene?.GetSystem<HaloDevices>()?.HostMeleeOpen( mapKey, machineIndex );
	}

	[Rpc.Host]
	public static void RequestFullSync( string mapKey )
	{
		Game.ActiveScene?.GetSystem<HaloDevices>()?.HostSendFullSync( mapKey );
	}

	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	public static void BroadcastGroupState( string mapKey, int groupIndex, float desiredValue, bool changed )
	{
		Game.ActiveScene?.GetSystem<HaloDevices>()?.ReceiveGroupState( mapKey, groupIndex, desiredValue, changed );
	}

	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	public static void BroadcastMachineState( string mapKey, int machineIndex, float actualPosition, float localDesiredPosition, bool usedOnce )
	{
		Game.ActiveScene?.GetSystem<HaloDevices>()?.ReceiveMachineState( mapKey, machineIndex, actualPosition, localDesiredPosition, usedOnce );
	}

	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	public static void BroadcastControlState( string mapKey, int controlIndex, float localDesiredPosition, bool usedOnce, float cooldownRemaining )
	{
		Game.ActiveScene?.GetSystem<HaloDevices>()?.ReceiveControlState( mapKey, controlIndex, localDesiredPosition, usedOnce, cooldownRemaining );
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	public static void BroadcastSound( string gameIdent, string soundPath, Vector3 position )
	{
		HaloDevices.PlaySound( gameIdent, soundPath, position );
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	public static void BroadcastHealthEffect( string gameIdent, string effectPath, GameObject recipient, Vector3 stationPos )
	{
		if ( recipient.IsValid() && !string.IsNullOrEmpty( effectPath ) )
			HaloExplosiveBarrel.SpawnEffectPrefab( gameIdent, effectPath, recipient.WorldPosition, recipient.WorldRotation, looping: false, muteSounds: false, parent: recipient );
		HaloMountAssets.FlashLight( Game.ActiveScene, stationPos, new Color( 0.29f, 0.55f, 1.0f ), 100f, 0.25f );
	}
}
