using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Blam;
using Blam.Gen3;
using Halo.Vehicles;
using HaloShared;
using Sandbox.Mounting.Blam;
using Sandbox.Mounting.Blam.Halo1;
using Sandbox.Mounting.Blam.Halo2;
using Sandbox.Mounting.Blam.Gen3;
using Sandbox.UI;
using WorldUnits = HaloShared.WorldUnits;

namespace HaloWeapons;

// Enforces Halo CE, Halo 2 and Gen3 scenario kill trigger volumes, Reach soft-kill countdowns and safe zones, and abyss fall-death thresholds on the host during play, and configures Snowbound's shield doors on every peer.
public sealed class HaloMapHazards : GameObjectSystem<HaloMapHazards> {
	[ConVar( "halo_kill_volumes", ConVarFlags.Replicated | ConVarFlags.Saved, Help = "Kills players, NPCs and vehicles entering Halo map kill trigger volumes or falling below the map abyss floor." )]
	public static bool KillVolumesEnabled { get; set; } = true;

	[ConVar( "halo_soft_ceilings", ConVarFlags.Replicated | ConVarFlags.Saved, Help = "Applies Halo structure design acceleration push-back barriers and unwalkable slip surfaces." )]
	public static bool SoftCeilingsEnabled { get; set; } = true;

	sealed class MapHazards {
		public global::Blam.Gen3.KillVolumes KillVolumes { get; }
		public SoftCeilings SoftCeilings { get; }
		public bool EnforceSafeZones { get; }
		public bool HasSoftKill { get; }
		public bool HasAny => KillVolumes.Volumes.Count > 0 || (EnforceSafeZones && KillVolumes.SafeZones.Count > 0) || KillVolumes.AbyssZ.HasValue;

		public MapHazards( global::Blam.Gen3.KillVolumes killVolumes, bool enforceSafeZones, SoftCeilings softCeilings = null ) {
			KillVolumes = killVolumes;
			SoftCeilings = softCeilings;
			EnforceSafeZones = enforceSafeZones;
			HasSoftKill = killVolumes.HasSoftKillRules( enforceSafeZones );
		}

		public KillHazard Evaluate( System.Numerics.Vector3 pointWu ) =>
			KillVolumes.Evaluate( pointWu, EnforceSafeZones );

		public KillHazard Evaluate( System.Numerics.Vector3 pointWuA, System.Numerics.Vector3 pointWuB ) =>
			KillVolumes.Evaluate( pointWuA, pointWuB, EnforceSafeZones );
	}

	sealed class PlayerSoftKill {
		public SoftKillTimer Timer = SoftKillTimer.Create();
		public bool LastSentActive;
		public int LastSentSeconds = -1;
	}

	sealed class SoftCeilingMover {
		public System.Numerics.Vector3 PrevPosWu;
		public bool WasInside;
	}

	const float FatalDamage = 100_000f;
	const float MapScanInterval = 0.5f;
	const float ShieldDoorScanInterval = 1.0f;
	const float RetryDamageInterval = 0.25f;
	static readonly string[] SlipProbeSkipTags = ["player", "playercontroller", "trigger", "projectile", "debris", "ragdoll", "viewmodel"];

	// Cache loaded map hazard data across map reloads (keyed by "<game>:<mapName>").
	static readonly Dictionary<string, MapHazards> Cache = new( StringComparer.OrdinalIgnoreCase );

	readonly Dictionary<GameObject, float> _lastDamageAt = new();
	readonly Dictionary<PlayerController, PlayerSoftKill> _softKills = new();
	readonly Dictionary<GameObject, SoftCeilingMover> _softCeilingMovers = new();
	readonly HashSet<Rigidbody> _playerBodies = new();
	readonly List<PlayerController> _playerBuffer = new();
	readonly List<Rigidbody> _bodyBuffer = new();
	readonly List<Sandbox.Npcs.BaseNpc> _npcBuffer = new();
	readonly List<HaloVehicle> _vehicleBuffer = new();
	readonly List<HavokVehicle> _havokVehicleBuffer = new();
	readonly List<GameObject> _pruneBuffer = new();
	readonly List<PlayerController> _softKillPruneBuffer = new();
	GameObject _marker;
	string _game;
	string _mapName;
	MapHazards _hazards;
	bool _shieldDoorsConfigured;
	TimeUntil _nextMapScan;
	TimeUntil _nextDoorScan;

	// Local peer's soft-kill HUD state replicated from the host.
	bool _localSoftKillActive;
	float _localSoftKillRemaining;
	float _localSoftKillSyncedAt;

	public HaloMapHazards( Scene scene ) : base( scene ) {
		Listen( Stage.FinishFixedUpdate, 10, Tick, "Halo.MapHazards" );
	}

	internal void ApplySoftKillSync( Guid playerId, bool active, float remainingSeconds ) {
		var local = PlayerController.FindLocalPlayer();
		if ( !local.IsValid() || local.GameObject.Id != playerId ) return;

		_localSoftKillActive = active;
		_localSoftKillRemaining = Math.Clamp( remainingSeconds, 0f, SoftKillTimer.CountdownSeconds );
		_localSoftKillSyncedAt = Time.Now;
		if ( active )
			HaloSoftKillHud.Ensure( Scene );
	}

	internal bool TryGetLocalSoftKill( out float remaining ) {
		remaining = 0f;
		if ( !_localSoftKillActive || !KillVolumesEnabled ) return false;
		var local = PlayerController.FindLocalPlayer();
		if ( !local.IsValid() || !local.Active || local.Health <= 0 ) return false;
		if ( local.Body.IsValid() && local.Body.Tags.Has( "noclip" ) ) return false;

		var elapsed = MathF.Max( 0f, Time.Now - _localSoftKillSyncedAt );
		remaining = Math.Clamp( _localSoftKillRemaining - elapsed, 0f, SoftKillTimer.CountdownSeconds );
		return true;
	}

	void Tick() {
		if ( !Game.IsPlaying || Scene.IsEditor ) return;

		if ( (_marker is not null && !_marker.IsValid()) || _nextMapScan <= 0 ) {
			_nextMapScan = MapScanInterval;
			RefreshActiveMap();
		}

		// Snowbound shield doors are non-networked map placements, so tag them locally on every peer so prediction walks smoothly through them.
		if ( HaloGames.IsGen3( _game ) && !_shieldDoorsConfigured && _nextDoorScan <= 0 ) {
			_nextDoorScan = ShieldDoorScanInterval;
			ConfigureShieldDoors();
		}

		// Acceleration barriers and slip surfaces act on whichever peer simulates each player or physics body.
		if ( SoftCeilingsEnabled && _hazards?.SoftCeilings is { HasAny: true } softCeilings )
			ApplySoftCeilings( softCeilings );

		if ( !Networking.IsHost ) return;

		if ( !KillVolumesEnabled || _hazards is not { HasAny: true } ) {
			ClearAllSoftKills();
			return;
		}

		PruneDamageCooldowns();
		PruneSoftKills();
		CheckPlayers();
		CheckNpcs();
		CheckVehicles();
	}

	void RefreshActiveMap() {
		var (marker, game, mapName) = FindMapMarker();
		if ( marker == _marker && game == _game && string.Equals( mapName, _mapName, StringComparison.OrdinalIgnoreCase ) && (_hazards is not null || marker is null) )
			return;

		_marker = marker;
		_game = game;
		_mapName = mapName;
		_hazards = LoadHazards( game, mapName );
		_shieldDoorsConfigured = false;
		_nextDoorScan = 0;
		_lastDamageAt.Clear();
		_softCeilingMovers.Clear();
		_localSoftKillActive = false;
		if ( Networking.IsHost )
			ClearAllSoftKills();
	}

	(GameObject Marker, string Game, string MapName) FindMapMarker() {
		if ( HaloSceneMarkers.FindIn( Scene ) is { } found ) return (found.Object, found.Game, found.Map);

		foreach ( var instance in Scene.GetAllComponents<MapInstance>() ) {
			if ( !instance.IsValid() || !instance.IsLoaded ) continue;
			if ( HaloSceneMarkers.FindIn( instance.GameObject ) is { } inside ) return (inside.Object, inside.Game, inside.Map);
		}

		// Fallback to Scene.Source path (e.g. mount://halo2/maps/lockout.scene).
		if ( Scene.Source?.ResourcePath is { Length: > 0 } path && TryParseScenePath( path, out var game, out var map ) )
			return (null, game, map);

		return (null, null, null);
	}

	static bool TryParseScenePath( string path, out string game, out string mapName ) {
		game = null;
		mapName = null;
		const string scheme = "mount://";
		var slash = path.StartsWith( scheme, StringComparison.OrdinalIgnoreCase ) ? path.IndexOf( '/', scheme.Length ) : -1;
		if ( slash < 0 || !path[(slash + 1)..].StartsWith( "maps/", StringComparison.OrdinalIgnoreCase ) ) return false;
		var ident = path[scheme.Length..slash].ToLowerInvariant();
		if ( ident is not ("haloce" or "halo2") && !HaloGames.IsGen3( ident ) ) return false;
		game = ident;
		mapName = System.IO.Path.GetFileNameWithoutExtension( path[(slash + 1 + "maps/".Length)..] );
		return !string.IsNullOrEmpty( mapName );
	}

	static MapHazards LoadHazards( string game, string mapName ) {
		if ( game is null || string.IsNullOrWhiteSpace( mapName ) )
			return null;

		var key = $"{game}:{mapName}";
		lock ( Cache ) {
			if ( Cache.TryGetValue( key, out var cached ) )
				return cached;
		}

		MapHazards loaded = null;
		var mounted = false;
		try {
			switch ( game ) {
				case "haloce": {
					var mount = Sandbox.Mounting.Blam.MccMount.Find<HaloCeMount>( "haloce" );
					var mapsDir = System.IO.Path.GetDirectoryName( mount?.Bitmaps?.FilePath );
					if ( mount is not null && !string.IsNullOrEmpty( mapsDir ) ) {
						mounted = true;
						var mapPath = System.IO.Path.Combine( mapsDir, $"{mapName}.map" );
						if ( System.IO.File.Exists( mapPath ) ) {
							var kv = global::Blam.Halo1.KillVolumes.Read( mount.GetCache( mapPath ) );
							loaded = new MapHazards( new global::Blam.Gen3.KillVolumes( kv.Volumes, [], [], kv.AbyssZ ), enforceSafeZones: false );
						}
					}
					break;
				}
				case "halo2": {
					var mount = Sandbox.Mounting.Blam.MccMount.Find<Halo2Mount>( "halo2" );
					mounted = mount is not null;
					if ( mount?.GetMap( mapName ) is { } cache ) {
						var kv = global::Blam.Halo2.KillVolumes.Read( cache );
						loaded = new MapHazards( new global::Blam.Gen3.KillVolumes( kv.Volumes, [], [], kv.AbyssZ ), enforceSafeZones: false );
					}
					break;
				}
				default: {
					var mount = Gen3Mount.Find( game );
					mounted = mount is not null;
					if ( mount?.GetMap( mapName ) is { } cache ) {
						var kv = global::Blam.Gen3.KillVolumes.Read( cache );
						var sc = SoftCeilings.Read( cache );
						// Games with 4-byte trigger entries (Reach) carry per-trigger soft-kill flags and enforce scenario safe zones.
						var enforceSafeZones = cache.Game.Offsets.Scenario.SafeZoneTriggerSize >= 4;
						loaded = new MapHazards( kv, enforceSafeZones, sc.HasAny ? sc : null );
						if ( kv.ScriptDisabled.Count > 0 )
							Log.Info( $"HaloMapHazards: {key} leaves out {kv.ScriptDisabled.Count} kill volumes its campaign scripts turn off" );
					}
					break;
				}
			}
		}
		catch ( Exception e ) {
			Log.Warning( $"HaloMapHazards: couldn't read kill volumes for {key}: {e.Message}" );
		}

		// A game that isn't mounted yet is asked again on the next scan.
		if ( !mounted )
			return null;

		loaded ??= new MapHazards( new global::Blam.Gen3.KillVolumes( [], [], [], null ), enforceSafeZones: false );
		lock ( Cache )
			Cache[key] = loaded;
		return loaded;
	}

	// Snowbound's shield doors are placed crates tagged with camera_entity so players pass through while bullets and projectiles stay blocked.
	void ConfigureShieldDoors() {
		var found = 0;
		foreach ( var renderer in Scene.GetAllComponents<ModelRenderer>() ) {
			if ( !renderer.IsValid() || renderer.Model is not { } model ) continue;
			var path = model.ResourcePath ?? model.Name ?? "";
			if ( path.IndexOf( "airlock_field", StringComparison.OrdinalIgnoreCase ) < 0 ) continue;

			var go = renderer.GameObject;
			if ( !go.Tags.Has( "halo_shield_door", false ) ) {
				go.Tags.Add( "halo_shield_door" );
				go.Tags.Add( "camera_entity" );
			}
			found++;
		}

		// Mark done once scanned (Snowbound's map objects are already present once the scene marker exists).
		if ( found > 0 || !string.Equals( _mapName, "snowbound", StringComparison.OrdinalIgnoreCase ) )
			_shieldDoorsConfigured = true;
	}

	void CheckPlayers() {
		var checkSeated = _hazards.HasSoftKill || _hazards.EnforceSafeZones;
		_playerBuffer.Clear();
		foreach ( var player in Scene.GetAllComponents<PlayerController>() )
			_playerBuffer.Add( player );
		for ( var i = 0; i < _playerBuffer.Count; i++ ) {
			var player = _playerBuffer[i];
			if ( !player.IsValid() || !player.Active || player.Health <= 0 ) {
				ResetPlayerSoftKill( player );
				continue;
			}
			// Let Sandbox players flying in noclip explore out of bounds safely.
			if ( player.Body.IsValid() && player.Body.Tags.Has( "noclip" ) ) {
				ResetPlayerSoftKill( player );
				continue;
			}
			if ( player.IsSeated && !checkSeated ) continue;

			var feet = ToWorldUnits( player.WorldPosition );
			var chest = ToWorldUnits( player.WorldPosition + Vector3.Up * (player.CurrentHeight * 0.5f) );
			var hazard = _hazards.Evaluate( feet, chest );

			if ( hazard == KillHazard.InstantKill ) {
				ResetPlayerSoftKill( player );
				KillPlayerAndVehicleIfEmpty( player, asExplosion: player.IsSeated );
				continue;
			}

			if ( hazard == KillHazard.SoftKill ) {
				if ( !_softKills.TryGetValue( player, out var state ) )
					_softKills[player] = state = new PlayerSoftKill();

				var expired = state.Timer.Step( outOfBounds: true, Time.Delta );
				if ( expired ) {
					ResetPlayerSoftKill( player );
					KillPlayerAndVehicleIfEmpty( player, asExplosion: player.IsSeated );
					continue;
				}

				var seconds = state.Timer.DisplaySeconds;
				if ( !state.LastSentActive || state.LastSentSeconds != seconds ) {
					state.LastSentActive = true;
					state.LastSentSeconds = seconds;
					HaloMapHazardsNet.SyncSoftKill( player.GameObject.Id, true, state.Timer.Remaining );
				}
				continue;
			}

			if ( _softKills.TryGetValue( player, out var safeState ) ) {
				safeState.Timer.Step( outOfBounds: false, Time.Delta );
				if ( safeState.LastSentActive ) {
					safeState.LastSentActive = false;
					safeState.LastSentSeconds = -1;
					HaloMapHazardsNet.SyncSoftKill( player.GameObject.Id, false, 0f );
				}
				if ( safeState.Timer.IsFull )
					_softKills.Remove( player );
			}
		}
		_playerBuffer.Clear();
	}

	void KillPlayerAndVehicleIfEmpty( PlayerController player, bool asExplosion ) {
		var havokVehicle = player.IsSeated ? RootHavokVehicle( player.GetComponentInParent<HavokSeat>( false )?.Vehicle ) : null;
		var haloVehicle = player.IsSeated ? player.GetComponentInParent<HaloSeat>( false )?.Vehicle : null;

		ApplyFatalDamage( player.GameObject, player.WorldPosition, asExplosion );

		if ( havokVehicle.IsValid() && !HasAliveRider( havokVehicle ) )
			havokVehicle.GameObject.Destroy();
		if ( haloVehicle.IsValid() && !HasAliveRider( haloVehicle ) )
			haloVehicle.GameObject.Destroy();
	}

	void ResetPlayerSoftKill( PlayerController player ) {
		if ( player is null || !_softKills.TryGetValue( player, out var state ) ) return;
		if ( state.LastSentActive && player.IsValid() )
			HaloMapHazardsNet.SyncSoftKill( player.GameObject.Id, false, 0f );
		_softKills.Remove( player );
	}

	void ClearAllSoftKills() {
		if ( _softKills.Count == 0 ) return;
		foreach ( var (player, state) in _softKills ) {
			if ( state.LastSentActive && player.IsValid() )
				HaloMapHazardsNet.SyncSoftKill( player.GameObject.Id, false, 0f );
		}
		_softKills.Clear();
	}

	void PruneSoftKills() {
		if ( _softKills.Count == 0 ) return;
		_softKillPruneBuffer.Clear();
		foreach ( var player in _softKills.Keys ) {
			if ( !player.IsValid() ) _softKillPruneBuffer.Add( player );
		}
		for ( var i = 0; i < _softKillPruneBuffer.Count; i++ ) _softKills.Remove( _softKillPruneBuffer[i] );
		_softKillPruneBuffer.Clear();
	}

	void CheckNpcs() {
		_npcBuffer.Clear();
		foreach ( var npc in Scene.GetAllComponents<Sandbox.Npcs.BaseNpc>() )
			_npcBuffer.Add( npc );
		for ( var i = 0; i < _npcBuffer.Count; i++ ) {
			var npc = _npcBuffer[i];
			if ( !npc.IsValid() || !npc.Active || npc.Health <= 0 ) continue;

			var center = ToWorldUnits( npc.WorldPosition + Vector3.Up * 32f );
			if ( _hazards.Evaluate( center ) != KillHazard.InstantKill ) continue;

			ApplyFatalDamage( npc.GameObject, npc.WorldPosition );
		}
		_npcBuffer.Clear();
	}

	void CheckVehicles() {
		_vehicleBuffer.Clear();
		foreach ( var vehicle in Scene.GetAllComponents<HaloVehicle>() )
			_vehicleBuffer.Add( vehicle );
		for ( var i = 0; i < _vehicleBuffer.Count; i++ ) {
			var vehicle = _vehicleBuffer[i];
			if ( !vehicle.IsValid() || !vehicle.Active ) continue;

			var hazard = _hazards.Evaluate( ToWorldUnits( vehicle.WorldPosition ) );
			if ( hazard == KillHazard.None ) continue;

			if ( hazard == KillHazard.SoftKill ) {
				// Occupied vehicles follow their riders' soft-kill countdowns; unoccupied ones are cleaned up immediately.
				if ( !HasAliveRider( vehicle ) )
					vehicle.GameObject.Destroy();
				continue;
			}

			var anyAliveRider = false;
			foreach ( var seat in vehicle.Seats ) {
				if ( !seat.IsValid() || seat.GetOccupant() is not { IsValid: true } rider ) continue;
				if ( rider.Health > 0 ) {
					ResetPlayerSoftKill( rider );
					ApplyFatalDamage( rider.GameObject, rider.WorldPosition, asExplosion: true );
					if ( rider.Health > 0 ) anyAliveRider = true;
				}
			}

			// Destroy unoccupied vehicles (or vehicles whose riders have died) so they don't fall forever.
			if ( !anyAliveRider )
				vehicle.GameObject.Destroy();
		}
		_vehicleBuffer.Clear();

		if ( !_hazards.HasSoftKill && !_hazards.EnforceSafeZones ) return;

		_havokVehicleBuffer.Clear();
		foreach ( var vehicle in Scene.GetAllComponents<HavokVehicle>() )
			_havokVehicleBuffer.Add( vehicle );
		for ( var i = 0; i < _havokVehicleBuffer.Count; i++ ) {
			var vehicle = _havokVehicleBuffer[i];
			if ( !vehicle.IsValid() || !vehicle.Active || vehicle.ParentVehicle.IsValid() ) continue;

			var hazard = _hazards.Evaluate( ToWorldUnits( vehicle.WorldPosition ) );
			if ( hazard == KillHazard.None ) continue;

			if ( hazard == KillHazard.SoftKill ) {
				if ( !HasAliveRider( vehicle ) )
					vehicle.GameObject.Destroy();
				continue;
			}

			var anyAliveRider = KillHavokRiders( vehicle );
			if ( !anyAliveRider )
				vehicle.GameObject.Destroy();
		}
		_havokVehicleBuffer.Clear();
	}

	bool KillHavokRiders( HavokVehicle vehicle ) {
		var anyAlive = false;
		foreach ( var seat in vehicle.Seats ) {
			if ( !seat.IsValid() || seat.GetOccupant() is not { IsValid: true } rider ) continue;
			if ( rider.Health > 0 ) {
				ResetPlayerSoftKill( rider );
				ApplyFatalDamage( rider.GameObject, rider.WorldPosition, asExplosion: true );
				if ( rider.Health > 0 ) anyAlive = true;
			}
		}
		foreach ( var child in vehicle.ChildTurrets ) {
			if ( child.IsValid() && KillHavokRiders( child ) )
				anyAlive = true;
		}
		return anyAlive;
	}

	static HavokVehicle RootHavokVehicle( HavokVehicle vehicle ) {
		while ( vehicle.IsValid() && vehicle.ParentVehicle.IsValid() )
			vehicle = vehicle.ParentVehicle;
		return vehicle;
	}

	static bool HasAliveRider( HaloVehicle vehicle ) {
		foreach ( var seat in vehicle.Seats ) {
			if ( seat.IsValid() && seat.GetOccupant() is { IsValid: true, Health: > 0 } )
				return true;
		}
		return false;
	}

	static bool HasAliveRider( HavokVehicle vehicle ) {
		foreach ( var seat in vehicle.Seats ) {
			if ( seat.IsValid() && seat.GetOccupant() is { IsValid: true, Health: > 0 } )
				return true;
		}
		foreach ( var child in vehicle.ChildTurrets ) {
			if ( child.IsValid() && HasAliveRider( child ) )
				return true;
		}
		return false;
	}

	void ApplyFatalDamage( GameObject target, Vector3 position, bool asExplosion = false ) {
		if ( !target.IsValid() ) return;
		if ( _lastDamageAt.TryGetValue( target, out var last ) && Time.Now - last < RetryDamageInterval )
			return;
		_lastDamageAt[target] = Time.Now;

		var info = new DamageInfo( FatalDamage, null, null ) {
			Position = position,
			Origin = position + Vector3.Up * 16f,
		};
		info.Tags.Add( "fall" );
		info.Tags.Add( "kill_volume" );
		if ( asExplosion ) info.Tags.Add( "explosion" );

		target.GetComponentInParent<Component.IDamageable>()?.OnDamage( info );
	}

	void PruneDamageCooldowns() {
		if ( _lastDamageAt.Count == 0 ) return;
		_pruneBuffer.Clear();
		foreach ( var (go, at) in _lastDamageAt ) {
			if ( !go.IsValid() || Time.Now - at > 2f ) _pruneBuffer.Add( go );
		}
		for ( var i = 0; i < _pruneBuffer.Count; i++ ) _lastDamageAt.Remove( _pruneBuffer[i] );
		_pruneBuffer.Clear();
	}

	void ApplySoftCeilings( SoftCeilings softCeilings ) {
		var dt = Time.Delta;
		if ( dt <= 0f ) return;

		var toWu = WorldUnits.ToWorldUnits( 1f );
		var toInches = 1f / toWu;
		var gravity = Scene.PhysicsWorld.Gravity;
		var gravityNum = new System.Numerics.Vector3( gravity.x, gravity.y, gravity.z );

		_playerBodies.Clear();
		_playerBuffer.Clear();
		foreach ( var player in Scene.GetAllComponents<PlayerController>() )
			_playerBuffer.Add( player );

		for ( var i = 0; i < _playerBuffer.Count; i++ ) {
			var player = _playerBuffer[i];
			if ( !player.IsValid() ) continue;
			if ( player.Body.IsValid() )
				_playerBodies.Add( player.Body );
			if ( player.IsProxy || !player.Active || player.Health <= 0 || player.IsSeated || !player.Body.IsValid() || !player.Body.MotionEnabled )
				continue;
			if ( player.Body.Tags.Has( "noclip" ) )
				continue;

			var body = player.Body;
			var centerWu = ToWorldUnits( player.WorldPosition + Vector3.Up * (player.CurrentHeight * 0.5f) );
			if ( !_softCeilingMovers.TryGetValue( player.GameObject, out var mover ) ) {
				mover = new SoftCeilingMover { PrevPosWu = centerWu };
				_softCeilingMovers[player.GameObject] = mover;
			}

			if ( softCeilings.HasAcceleration ) {
				var velWu = ToWorldUnits( body.Velocity );
				if ( softCeilings.EvaluateAcceleration( centerWu, mover.PrevPosWu, velWu, dt, isBiped: true, mover.WasInside, out var newVelWu, out var pushNormal ) ) {
					var newVel = FromWorldUnits( newVelWu, toInches );
					if ( pushNormal.Z > 0.2f || newVel.z > 40f )
						player.PreventGrounding( 0.1f );
					body.Velocity = newVel;
					mover.WasInside = true;
				}
				else {
					mover.WasInside = false;
				}
			}
			mover.PrevPosWu = centerWu;

			if ( softCeilings.HasSlip ) {
				var feetWu = ToWorldUnits( player.WorldPosition );
				if ( softCeilings.TryEvaluateSlip( feetWu, out var triNormal )
					|| softCeilings.TryEvaluateSlip( feetWu + new System.Numerics.Vector3( 0f, 0f, 0.05f ), out triNormal ) ) {
					var wasGrounded = player.IsOnGround;
					var slope = wasGrounded ? player.GroundNormal : default;
					var nearSurface = wasGrounded;
					if ( !nearSurface ) {
						var tr = Scene.Trace.Ray( player.WorldPosition + Vector3.Up * 8f, player.WorldPosition + Vector3.Down * 18f )
							.WithoutTags( SlipProbeSkipTags )
							.IgnoreGameObjectHierarchy( player.GameObject )
							.Run();
						if ( tr.Hit && !tr.StartedSolid ) {
							nearSurface = true;
							slope = tr.Normal;
						}
					}
					if ( nearSurface ) {
						if ( slope.LengthSquared < 1e-4f )
							slope = new Vector3( triNormal.X, triNormal.Y, triNormal.Z );
						player.PreventGrounding( 0.12f );
						var vel = body.Velocity;
						var slid = SoftCeilings.ComputeSlipVelocity(
							new System.Numerics.Vector3( vel.x, vel.y, vel.z ),
							new System.Numerics.Vector3( slope.x, slope.y, slope.z ),
							gravityNum,
							dt );
						body.Velocity = new Vector3( slid.X, slid.Y, slid.Z );
					}
				}
			}
		}
		_playerBuffer.Clear();

		if ( softCeilings.HasAcceleration ) {
			_bodyBuffer.Clear();
			foreach ( var body in Scene.GetAllComponents<Rigidbody>() )
				_bodyBuffer.Add( body );

			for ( var i = 0; i < _bodyBuffer.Count; i++ ) {
				var body = _bodyBuffer[i];
				if ( !body.IsValid() || body.IsProxy || !body.MotionEnabled || _playerBodies.Contains( body ) )
					continue;
				if ( body.PhysicsBody is not { IsValid: true } physics )
					continue;

				var posWu = ToWorldUnits( physics.MassCenter );
				if ( posWu.X < softCeilings.AccelMin.X - SoftCeilings.VehicleMaxSearchWu || posWu.X > softCeilings.AccelMax.X + SoftCeilings.VehicleMaxSearchWu
					|| posWu.Y < softCeilings.AccelMin.Y - SoftCeilings.VehicleMaxSearchWu || posWu.Y > softCeilings.AccelMax.Y + SoftCeilings.VehicleMaxSearchWu
					|| posWu.Z < softCeilings.AccelMin.Z - SoftCeilings.VehicleMaxSearchWu || posWu.Z > softCeilings.AccelMax.Z + SoftCeilings.VehicleMaxSearchWu ) {
					if ( _softCeilingMovers.TryGetValue( body.GameObject, out var farMover ) ) {
						farMover.PrevPosWu = posWu;
						farMover.WasInside = false;
					}
					continue;
				}

				if ( !_softCeilingMovers.TryGetValue( body.GameObject, out var mover ) ) {
					mover = new SoftCeilingMover { PrevPosWu = posWu };
					_softCeilingMovers[body.GameObject] = mover;
				}

				var velWu = ToWorldUnits( body.Velocity );
				if ( softCeilings.EvaluateAcceleration( posWu, mover.PrevPosWu, velWu, dt, isBiped: false, mover.WasInside, out var newVelWu, out _ ) ) {
					body.Velocity = FromWorldUnits( newVelWu, toInches );
					mover.WasInside = true;
				}
				else {
					mover.WasInside = false;
				}
				mover.PrevPosWu = posWu;
			}
			_bodyBuffer.Clear();
		}

		if ( _softCeilingMovers.Count > 0 ) {
			_pruneBuffer.Clear();
			foreach ( var go in _softCeilingMovers.Keys ) {
				if ( !go.IsValid() ) _pruneBuffer.Add( go );
			}
			for ( var i = 0; i < _pruneBuffer.Count; i++ ) _softCeilingMovers.Remove( _pruneBuffer[i] );
			_pruneBuffer.Clear();
		}
	}

	static Vector3 FromWorldUnits( System.Numerics.Vector3 wu, float toInches ) =>
		new( wu.X * toInches, wu.Y * toInches, wu.Z * toInches );

	static System.Numerics.Vector3 ToWorldUnits( Vector3 inches ) {
		var s = WorldUnits.ToWorldUnits( 1f );
		return new System.Numerics.Vector3( inches.x * s, inches.y * s, inches.z * s );
	}
}

// Network RPCs replicating per-player soft-kill countdown state from the host to peers.
public static class HaloMapHazardsNet {
	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	public static void SyncSoftKill( Guid playerId, bool active, float remainingSeconds ) {
		Game.ActiveScene?.GetSystem<HaloMapHazards>()?.ApplySoftKillSync( playerId, active, remainingSeconds );
	}
}

// Local HUD overlay for Reach's return-to-battlefield soft-kill countdown and progressive red-darkening screen tint.
public sealed class HaloSoftKillHud : PanelComponent {
	static readonly ConditionalWeakTable<Scene, HaloSoftKillHud> _byScene = new();
	Panel _tint;
	Panel _banner;
	Label _message;
	Label _timer;

	public static void Ensure( Scene scene ) {
		if ( scene is null || Application.IsHeadless ) return;
		if ( _byScene.TryGetValue( scene, out var cached ) && cached.IsValid() ) return;
		var existing = scene.GetAllComponents<HaloSoftKillHud>().FirstOrDefault( o => o.IsValid() );
		if ( existing.IsValid() ) {
			_byScene.AddOrUpdate( scene, existing );
			return;
		}

		var go = scene.CreateLocalObject( "halo_soft_kill_hud" );
		go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.Hidden;
		go.AddComponent<ScreenPanel>();
		_byScene.AddOrUpdate( scene, go.AddComponent<HaloSoftKillHud>() );
	}

	protected override void OnStart() {
		base.OnStart();
		EnsurePanels();
	}

	void EnsurePanels() {
		if ( _tint is not null || Panel is null ) return;

		Panel.Style.Position = PositionMode.Absolute;
		Panel.Style.Left = 0;
		Panel.Style.Top = 0;
		Panel.Style.Width = Length.Percent( 100 );
		Panel.Style.Height = Length.Percent( 100 );
		Panel.Style.PointerEvents = PointerEvents.None;

		_tint = Panel.Add.Panel( "halo_soft_kill_tint" );
		_tint.Style.Position = PositionMode.Absolute;
		_tint.Style.Left = 0;
		_tint.Style.Top = 0;
		_tint.Style.Width = Length.Percent( 100 );
		_tint.Style.Height = Length.Percent( 100 );
		_tint.Style.PointerEvents = PointerEvents.None;
		_tint.Style.JustifyContent = Justify.Center;
		_tint.Style.AlignItems = Align.FlexStart;
		_tint.Style.Display = DisplayMode.None;

		_banner = _tint.Add.Panel( "halo_soft_kill_banner" );
		_banner.Style.Position = PositionMode.Absolute;
		_banner.Style.Top = Length.Percent( 28 );
		_banner.Style.FlexDirection = FlexDirection.Column;
		_banner.Style.AlignItems = Align.Center;
		_banner.Style.PaddingLeft = Length.Pixels( 26 );
		_banner.Style.PaddingRight = Length.Pixels( 26 );
		_banner.Style.PaddingTop = Length.Pixels( 12 );
		_banner.Style.PaddingBottom = Length.Pixels( 12 );
		_banner.Style.BackgroundColor = new Color( 0.08f, 0.02f, 0.02f, 0.62f );
		var border = new Color( 0.96f, 0.24f, 0.18f, 0.72f );
		_banner.Style.BorderLeftWidth = Length.Pixels( 1 );
		_banner.Style.BorderRightWidth = Length.Pixels( 1 );
		_banner.Style.BorderTopWidth = Length.Pixels( 2 );
		_banner.Style.BorderBottomWidth = Length.Pixels( 2 );
		_banner.Style.BorderLeftColor = border;
		_banner.Style.BorderRightColor = border;
		_banner.Style.BorderTopColor = border;
		_banner.Style.BorderBottomColor = border;

		_message = new Label { Text = "RETURN TO THE BATTLEFIELD", Classes = "halo_soft_kill_message" };
		_message.Style.FontSize = Length.Pixels( 24 );
		_message.Style.FontWeight = 700;
		_message.Style.LetterSpacing = Length.Pixels( 2 );
		_message.Style.MarginBottom = Length.Pixels( 4 );
		_banner.AddChild( _message );

		_timer = new Label { Text = "10", Classes = "halo_soft_kill_timer" };
		_timer.Style.FontSize = Length.Pixels( 36 );
		_timer.Style.FontWeight = 700;
		_banner.AddChild( _timer );
	}

	protected override void OnUpdate() {
		EnsurePanels();
		if ( _tint is null ) return;

		var hazards = Scene?.GetSystem<HaloMapHazards>();
		if ( hazards is null || !hazards.TryGetLocalSoftKill( out var remaining ) ) {
			_tint.Style.Display = DisplayMode.None;
			return;
		}

		_tint.Style.Display = DisplayMode.Flex;
		var progress = Math.Clamp( 1f - remaining / SoftKillTimer.CountdownSeconds, 0f, 1f );
		var pulse = 0.5f + 0.5f * MathF.Sin( Time.Now * 6.2831853f );

		// Mirrors Reach's out_of_bounds screen effect darkening and red tint ramp.
		_tint.Style.BackgroundColor = new Color( 0.35f, 0.02f, 0.02f, 0.08f + 0.34f * progress );

		var textColor = Color.Lerp( new Color( 1f, 0.96f, 0.94f, 0.98f ), new Color( 1f, 0.28f, 0.20f, 0.98f ), 0.35f + 0.65f * pulse );
		_message.Style.FontColor = textColor;
		_timer.Style.FontColor = textColor;
		_timer.Text = SoftKillTimer.DisplaySecondsFor( remaining ).ToString();
	}
}
