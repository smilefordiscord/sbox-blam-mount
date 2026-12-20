using System;
using Blam;
using Halo.Vehicles;
using HaloShared;
using Sandbox.Mounting.Blam;
using Sandbox.Mounting.Blam.Halo1;
using Sandbox.Mounting.Blam.Halo2;
using Sandbox.Mounting.Blam.Halo3;
using WorldUnits = HaloShared.WorldUnits;

namespace HaloWeapons;

// Enforces Halo CE, Halo 2 and Gen3 scenario kill trigger volumes and abyss fall-death thresholds
// on the host during play, and configures Snowbound's shield doors (airlock_field*) on every peer
// so players pass through while bullets and projectiles are blocked.
public sealed class HaloMapHazards : GameObjectSystem<HaloMapHazards> {
	[ConVar( "halo_kill_volumes", ConVarFlags.Replicated | ConVarFlags.Saved, Help = "Kills players, NPCs and vehicles entering Halo map kill trigger volumes or falling below the map abyss floor." )]
	public static bool KillVolumesEnabled { get; set; } = true;

	sealed record MapHazards( IReadOnlyList<KillVolumeBox> Volumes, float? AbyssZ ) {
		public bool HasAny => Volumes.Count > 0 || AbyssZ.HasValue;

		public bool IsFatal( System.Numerics.Vector3 pointWu ) {
			for ( var i = 0; i < Volumes.Count; i++ ) {
				if ( Volumes[i].Contains( pointWu ) )
					return true;
			}
			return AbyssZ is { } z && pointWu.Z < z;
		}
	}

	const float FatalDamage = 100_000f;
	const float MapScanInterval = 0.5f;
	const float ShieldDoorScanInterval = 1.0f;
	const float RetryDamageInterval = 0.25f;

	// Cache loaded map hazard data across map reloads (keyed by "<game>:<mapName>").
	static readonly Dictionary<string, MapHazards> Cache = new( StringComparer.OrdinalIgnoreCase );

	readonly Dictionary<GameObject, float> _lastDamageAt = new();
	readonly List<PlayerController> _playerBuffer = new();
	readonly List<Sandbox.Npcs.BaseNpc> _npcBuffer = new();
	readonly List<HaloVehicle> _vehicleBuffer = new();
	readonly List<GameObject> _pruneBuffer = new();
	GameObject _marker;
	string _game;
	string _mapName;
	MapHazards _hazards;
	bool _shieldDoorsConfigured;
	TimeUntil _nextMapScan;
	TimeUntil _nextDoorScan;

	public HaloMapHazards( Scene scene ) : base( scene ) {
		Listen( Stage.FinishFixedUpdate, 10, Tick, "Halo.MapHazards" );
	}

	void Tick() {
		if ( !Game.IsPlaying || Scene.IsEditor ) return;

		if ( (_marker is not null && !_marker.IsValid()) || _nextMapScan <= 0 ) {
			_nextMapScan = MapScanInterval;
			RefreshActiveMap();
		}

		// Snowbound shield doors are non-networked map placements, so tag them locally on every peer
		// (host + clients) so client-side PlayerController prediction walks smoothly through them.
		if ( HaloGames.IsGen3( _game ) && !_shieldDoorsConfigured && _nextDoorScan <= 0 ) {
			_nextDoorScan = ShieldDoorScanInterval;
			ConfigureShieldDoors();
		}

		if ( !Networking.IsHost || !KillVolumesEnabled || _hazards is not { HasAny: true } )
			return;

		PruneDamageCooldowns();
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
							loaded = new MapHazards( kv.Volumes, kv.AbyssZ );
						}
					}
					break;
				}
				case "halo2": {
					var mount = Sandbox.Mounting.Blam.MccMount.Find<Halo2Mount>( "halo2" );
					mounted = mount is not null;
					if ( mount?.GetMap( mapName ) is { } cache ) {
						var kv = global::Blam.Halo2.KillVolumes.Read( cache );
						loaded = new MapHazards( kv.Volumes, kv.AbyssZ );
					}
					break;
				}
				default: {
					var mount = Gen3Mount.Find( game );
					mounted = mount is not null;
					if ( mount?.GetMap( mapName ) is { } cache ) {
						var kv = global::Blam.Halo3.KillVolumes.Read( cache );
						loaded = new MapHazards( kv.Volumes, kv.AbyssZ );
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

		loaded ??= new MapHazards( [], null );
		lock ( Cache )
			Cache[key] = loaded;
		return loaded;
	}

	// Snowbound's shield doors are placed crates (objects/levels/multi/snowbound/airlock_field*).
	// Tagging them with "camera_entity" uses Sandbox's built-in collision rule (camera_entity vs player = Ignore)
	// while keeping full collision against Sandbox bullets/projectiles and Halo CE/2 projectile traces.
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
		_playerBuffer.Clear();
		foreach ( var player in Scene.GetAllComponents<PlayerController>() )
			_playerBuffer.Add( player );
		for ( var i = 0; i < _playerBuffer.Count; i++ ) {
			var player = _playerBuffer[i];
			if ( !player.IsValid() || !player.Active || player.IsSeated || player.Health <= 0 ) continue;
			// Let Sandbox players flying in noclip explore out of bounds safely.
			if ( player.Body.IsValid() && player.Body.Tags.Has( "noclip" ) ) continue;

			var feet = ToWorldUnits( player.WorldPosition );
			var chest = ToWorldUnits( player.WorldPosition + Vector3.Up * (player.CurrentHeight * 0.5f) );
			if ( !_hazards.IsFatal( feet ) && !_hazards.IsFatal( chest ) ) continue;

			ApplyFatalDamage( player.GameObject, player.WorldPosition );
		}
		_playerBuffer.Clear();
	}

	void CheckNpcs() {
		_npcBuffer.Clear();
		foreach ( var npc in Scene.GetAllComponents<Sandbox.Npcs.BaseNpc>() )
			_npcBuffer.Add( npc );
		for ( var i = 0; i < _npcBuffer.Count; i++ ) {
			var npc = _npcBuffer[i];
			if ( !npc.IsValid() || !npc.Active || npc.Health <= 0 ) continue;

			var center = ToWorldUnits( npc.WorldPosition + Vector3.Up * 32f );
			if ( !_hazards.IsFatal( center ) ) continue;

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

			var posWu = ToWorldUnits( vehicle.WorldPosition );
			if ( !_hazards.IsFatal( posWu ) ) continue;

			var anyAliveRider = false;
			foreach ( var seat in vehicle.Seats ) {
				if ( !seat.IsValid() || seat.GetOccupant() is not { IsValid: true } rider ) continue;
				if ( rider.Health > 0 ) {
					ApplyFatalDamage( rider.GameObject, rider.WorldPosition, asExplosion: true );
					if ( rider.Health > 0 ) anyAliveRider = true;
				}
			}

			// Destroy unoccupied vehicles (or vehicles whose riders have died) so they don't fall forever.
			if ( !anyAliveRider ) {
				vehicle.GameObject.Destroy();
			}
		}
		_vehicleBuffer.Clear();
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

	static System.Numerics.Vector3 ToWorldUnits( Vector3 inches ) {
		var s = WorldUnits.ToWorldUnits( 1f );
		return new System.Numerics.Vector3( inches.x * s, inches.y * s, inches.z * s );
	}
}
