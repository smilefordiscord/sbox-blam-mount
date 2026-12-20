using System;
using Halo;
using Halo.Data;
using Halo.Vehicles;
using HaloShared;
using Sandbox.Mounting.Blam;

namespace HaloWeapons;

// In Sandbox, halo_map_items 0 hides map items. With 1 the host replaces supported placements with networked prefabs.
// Unsupported items stay as models. The scene loaders already disable placements for other game types.
public sealed class HaloMapItems : GameObjectSystem<HaloMapItems> {
	[ConVar( "halo_map_items", ConVarFlags.Replicated | ConVarFlags.Saved, Help = "Halo maps' own weapons and vehicles in Sandbox: 0 leaves them out, 1 makes them real ones to pick up and drive." )]
	public static bool Enabled { get; set; }

	// The groups a map's placed objects are in, beside its HaloSceneMarkers marker.
	static readonly string[] Groups = ["objects", "netgame items", "multiplayer"];

	// How far (wu) a multiplayer item may lie from its spawn and still hold it.
	const float SpawnRadius = 0.5f;

	sealed class Item {
		public GameObject Placed;
		public bool Vehicle;
		// The mount's prefab for it; a CE vehicle without one gets a bare HaloVehicle for VehicleTag. Neither: it stays a model.
		public GameObject Prefab;
		public string VehicleTag;
		public string Variant;
		public Transform At;
		// Halo leaves the item hanging where it's placed until something pushes it.
		public bool AtRest;
		// A multiplayer item spawn's period, 0 for a placed object.
		public float RespawnSeconds;
		public TimeUntil Due;
		public GameObject Current;

		public bool Real => Prefab is not null || VehicleTag is not null;
	}

	sealed class Map {
		// Gone once the map unloads.
		public GameObject Marker;
		public readonly List<Item> Items = new();
	}

	const float UpdateIntervalSeconds = 0.25f;

	readonly List<Map> _maps = new();
	readonly List<MapInstance> _mapInstances = new();
	readonly List<(GameObject Marker, string Game)> _pendingMarkers = new();
	readonly List<GameObject> _groups = new();
	TimeUntil _nextUpdate;
	bool _shown;

	public HaloMapItems( Scene scene ) : base( scene ) {
		Listen( Stage.StartUpdate, 0, Update, "Halo.MapItems" );
	}

	// Sandbox's own convar, there only while Sandbox runs.
	static bool InSandbox => ConsoleSystem.GetValue( "sandbox.gravity" ) is not null;

	void Update() {
		if ( !Game.IsPlaying || Scene.IsEditor ) return;
		if ( _nextUpdate > 0 && _shown == Enabled ) return;
		_nextUpdate = UpdateIntervalSeconds;
		if ( !InSandbox ) return;

		Forget();
		Claim( Scene );
		_mapInstances.Clear();
		foreach ( var instance in Scene.GetAllComponents<MapInstance>() )
			if ( instance.IsValid() && instance.IsLoaded ) _mapInstances.Add( instance );
		for ( var i = 0; i < _mapInstances.Count; i++ )
			Claim( _mapInstances[i].GameObject );
		_mapInstances.Clear();

		if ( _shown != Enabled ) {
			_shown = Enabled;
			for ( var i = 0; i < _maps.Count; i++ ) Apply( _maps[i] );
		}
		if ( Networking.IsHost && Enabled ) Respawn();
	}

	bool HasMap( GameObject marker ) {
		for ( var i = 0; i < _maps.Count; i++ )
			if ( _maps[i].Marker == marker ) return true;
		return false;
	}

	static bool TryGetMarkerGame( GameObject marker, out string game ) {
		game = HaloSceneMarkers.Read( marker )?.Game;
		return game is not null;
	}

	static bool IsGroupName( string name ) {
		for ( var i = 0; i < Groups.Length; i++ )
			if ( string.Equals( name, Groups[i], StringComparison.Ordinal ) ) return true;
		return false;
	}

	// Takes over the placed items of Halo maps new under root: the scene itself, or Sandbox's MapInstance.
	void Claim( GameObject root ) {
		_pendingMarkers.Clear();
		var children = root.Children;
		for ( var i = 0; i < children.Count; i++ ) {
			var marker = children[i];
			if ( TryGetMarkerGame( marker, out var game ) && !HasMap( marker ) )
				_pendingMarkers.Add( (marker, game) );
		}
		if ( _pendingMarkers.Count == 0 ) return;

		_groups.Clear();
		for ( var i = 0; i < children.Count; i++ ) {
			var child = children[i];
			if ( IsGroupName( child.Name ) ) _groups.Add( child );
		}

		for ( var i = 0; i < _pendingMarkers.Count; i++ ) {
			var (marker, game) = _pendingMarkers[i];
			var map = new Map { Marker = marker };
			var data = game == "haloce" ? CeMap( marker ) : null;
			for ( var g = 0; g < _groups.Count; g++ ) {
				var group = _groups[g];
				foreach ( var placed in group.Children )
					if ( Find( game, data, placed ) is { } item ) map.Items.Add( item );
			}

			_maps.Add( map );
			Apply( map );
			var real = 0;
			for ( var j = 0; j < map.Items.Count; j++ )
				if ( map.Items[j].Real ) real++;
			if ( map.Items.Count > 0 ) Log.Info( $"Halo map {marker.Name}: {map.Items.Count} placed items, {real} of them can be real (halo_map_items {(Enabled ? 1 : 0)})" );
		}

		_pendingMarkers.Clear();
		_groups.Clear();
	}

	static HaloMapData CeMap( GameObject marker ) {
		const string prefix = "halo_map_";
		var name = marker.Tags.TryGetAll().FirstOrDefault( t => t.StartsWith( prefix, StringComparison.Ordinal ) )?[prefix.Length..];
		return name is null ? null : HaloDataStore.Map( name );
	}

	// A placed weapon, vehicle or piece of equipment, with what makes it real if the mount can. Null for anything else, or one placed off (another game type's, or only a script creates it).
	static Item Find( string game, HaloMapData data, GameObject placed ) {
		if ( !placed.Enabled ) return null;
		var gen3 = HaloGames.IsGen3( game );
		var prefix = gen3 ? "halo3_" : "";
		var vehicle = placed.Tags.Has( prefix + "vehicle" );
		var weapon = placed.Tags.Has( prefix + "weapon" );
		var equipment = placed.Tags.Has( prefix + "equipment" )
			|| (gen3 && (placed.Tags.Has( "halo3_mp_powerup" ) || placed.Tags.Has( "halo3_mp_equipment" )));
		if ( !vehicle && !weapon && !equipment ) return null;

		var item = new Item {
			Placed = placed,
			Vehicle = vehicle,
			At = new Transform( placed.WorldPosition, placed.WorldRotation ),
			AtRest = placed.Tags.Has( "at_rest" ),
			RespawnSeconds = IndexOf( placed, "respawn_" ) ?? 0,
		};

		if ( game == "haloce" ) {
			var tag = data is not null ? TagOf( data, placed, vehicle ) : null;
			if ( vehicle && tag is not null && VehicleDefinition.Get( tag ) is not null ) {
				item.Prefab = Prefab( game, SandboxVehicles.PrefabPath( tag ) );
				if ( item.Prefab is null ) item.VehicleTag = tag;
			}
			else if ( weapon && tag is not null && HaloDataStore.Game?.Weapon( tag ) is not null ) {
				item.Prefab = Prefab( game, $"entities/weapons/{FileName( tag ).Replace( ' ', '_' )}.prefab" );
			}
			else if ( equipment && EquipmentPrefabPath( game, tag ?? placed.Name ) is { } eqPath ) {
				item.Prefab = Prefab( game, eqPath );
			}
		}
		else if ( vehicle ) {
			var file = PlacementName( placed );
			var variant = VariantOf( placed );
			// Halo 2 uses one Warthog tag and places the variant's turret as a named child.
			if ( game == "halo2" && file.Contains( "warthog", StringComparison.OrdinalIgnoreCase )
				&& (placed.Name.Contains( "gauss", StringComparison.OrdinalIgnoreCase ) || string.Equals( variant, "gauss", StringComparison.OrdinalIgnoreCase )
					|| placed.Children.Any( child => child.Tags.Has( "attached" ) && child.Name.Equals( "gauss", StringComparison.OrdinalIgnoreCase ) )) )
				file = "warthog_gauss";

			var path = SandboxVehicles.PrefabPathFor( game, file, variant );
			item.Prefab = Prefab( game, path );
			if ( gen3 && !string.IsNullOrEmpty( variant ) )
				item.Variant = variant;
		}
		else if ( game == "halo2" ) {
			if ( weapon )
				item.Prefab = Prefab( game, $"entities/weapons/{placed.Name.Replace( ' ', '_' )}.prefab" );
			else if ( equipment && EquipmentPrefabPath( game, placed.Name ) is { } eqPath )
				item.Prefab = Prefab( game, eqPath );
		}
		else if ( gen3 ) {
			if ( weapon )
				item.Prefab = Prefab( game, SandboxWeapons.PrefabPath( PlacementName( placed ) ) );
			else if ( equipment && EquipmentPrefabPath( game, placed.Name ) is { } h3Path )
				item.Prefab = Prefab( game, h3Path );
		}

		return item;
	}

	// Halo 3 appends " (scenario name)" to the tag's filename.
	static string PlacementName( GameObject placed ) {
		var suffix = placed.Name.IndexOf( " (", StringComparison.Ordinal );
		return suffix < 0 ? placed.Name : placed.Name[..suffix];
	}

	// Returns the placed vehicle's variant name from its variant_<name> tag, or null.
	static string VariantOf( GameObject placed ) {
		const string prefix = "variant_";
		foreach ( var tag in placed.Tags.TryGetAll() )
			if ( tag.StartsWith( prefix, StringComparison.Ordinal ) && tag.Length > prefix.Length )
				return tag[prefix.Length..];
		return null;
	}

	// Maps a placed Halo CE, Halo 2 or Halo 3 equipment/powerup tag or object name to its SandboxEquipment prefab path, or null.
	static string EquipmentPrefabPath( string game, string nameOrTag ) {
		if ( string.IsNullOrEmpty( nameOrTag ) ) return null;
		var key = nameOrTag.ToLowerInvariant().Replace( '\\', '/' );

		// Reach armor abilities before the generic camo powerup check so active_camouflage maps to the ability instead of powerup_blue.
		if ( string.Equals( game, "haloreach", StringComparison.OrdinalIgnoreCase ) ) {
			if ( key.Contains( "sprint" ) )
				return SandboxEquipment.ReachAbilityPrefabPath( global::Blam.Gen3.ReachArmorAbilityKind.Sprint );
			if ( key.Contains( "jet_pack" ) || key.Contains( "jetpack" ) )
				return SandboxEquipment.ReachAbilityPrefabPath( global::Blam.Gen3.ReachArmorAbilityKind.Jetpack );
			if ( key.Contains( "armor_lock" ) )
				return SandboxEquipment.ReachAbilityPrefabPath( global::Blam.Gen3.ReachArmorAbilityKind.ArmorLock );
			if ( key.Contains( "active_camouflage" ) || (key.Contains( "equipment" ) && key.Contains( "camo" )) )
				return SandboxEquipment.ReachAbilityPrefabPath( global::Blam.Gen3.ReachArmorAbilityKind.ActiveCamo );
			if ( key.Contains( "hologram" ) )
				return SandboxEquipment.ReachAbilityPrefabPath( global::Blam.Gen3.ReachArmorAbilityKind.Hologram );
			if ( key.Contains( "drop_shield" ) && !key.Contains( "drop_shield_shield" ) )
				return SandboxEquipment.ReachAbilityPrefabPath( global::Blam.Gen3.ReachArmorAbilityKind.DropShield );
			if ( key.Contains( "evade" ) )
				return SandboxEquipment.ReachAbilityPrefabPath( global::Blam.Gen3.ReachArmorAbilityKind.Evade );
		}

		// Powerups (Health Pack, Overshield, Active Camouflage) across CE, Halo 2 and Halo 3.
		// In Halo 3 multiplayer, powerup_red is Overshield and powerup_yellow is Custom Powerup.
		if ( key.Contains( "health" ) || key.Contains( "powerup_yellow" ) )
			return SandboxEquipment.HealthPackPath;
		if ( key.Contains( "overshield" ) || key.Contains( "over shield" ) || key.Contains( "super shield" ) || key.Contains( "powerup_red" ) )
			return SandboxEquipment.OvershieldPath;
		if ( key.Contains( "camo" ) || key.Contains( "invis" ) || key.Contains( "powerup_blue" ) )
			return SandboxEquipment.ActiveCamoPath;

		// Halo CE / Halo 2 grenades placed as equipment.
		if ( game is "haloce" or "halo2" ) {
			if ( key.Contains( "frag" ) && key.Contains( "grenade" ) )
				return SandboxEquipment.FragGrenadePath;
			if ( key.Contains( "plasma" ) && key.Contains( "grenade" ) )
				return SandboxEquipment.PlasmaGrenadePath;
		}

		// Halo 3 deployable MP equipment.
		if ( HaloGames.IsGen3( game ) ) {
			for ( int i = 0; i < SandboxEquipment.Halo3Grenades.Length; i++ )
				if ( key.Contains( SandboxEquipment.Halo3Grenades[i].Tag ) )
					return SandboxEquipment.Halo3GrenadePath( i );
			if ( key.Contains( "bubbleshield" ) || key.Contains( "bubble_shield" ) )
				return SandboxEquipment.Halo3EquipmentPrefabPath( Halo3EquipmentKind.BubbleShield );
			if ( key.Contains( "gravlift" ) || key.Contains( "grav_lift" ) || key.Contains( "gravity_lift" ) )
				return SandboxEquipment.Halo3EquipmentPrefabPath( Halo3EquipmentKind.GravityLift );
			if ( key.Contains( "regenerator" ) )
				return SandboxEquipment.Halo3EquipmentPrefabPath( Halo3EquipmentKind.Regenerator );
			if ( key.Contains( "powerdrain" ) || key.Contains( "power_drain" ) )
				return SandboxEquipment.Halo3EquipmentPrefabPath( Halo3EquipmentKind.PowerDrain );
			if ( key.Contains( "tripmine" ) || key.Contains( "trip_mine" ) )
				return SandboxEquipment.Halo3EquipmentPrefabPath( Halo3EquipmentKind.TripMine );
			if ( key.Contains( "superflare" ) || key.Contains( "flare" ) )
				return SandboxEquipment.Halo3EquipmentPrefabPath( Halo3EquipmentKind.Flare );
			if ( key.Contains( "instantcover" ) || key.Contains( "deployable_cover" ) )
				return SandboxEquipment.Halo3EquipmentPrefabPath( Halo3EquipmentKind.DeployableCover );
		}

		return null;
	}

	// A CE scenario placement's tag (placement_<kind>_<index>), or the item a multiplayer item spawn (netgame_item_<index>) showed, by name in its collection.
	static string TagOf( HaloMapData data, GameObject placed, bool vehicle ) {
		if ( IndexOf( placed, vehicle ? "placement_vehicle_" : "placement_weapon_" ) is int index ) {
			var placements = vehicle ? data.Vehicles : data.Weapons;
			return index < placements.Count ? placements[index].Tag : null;
		}

		if ( IndexOf( placed, "netgame_item_" ) is int spawn && spawn < data.NetgameEquipment.Count ) {
			var path = data.NetgameEquipment[spawn].ItemCollection;
			var collection = HaloDataStore.Game?.ItemCollection( path ) ?? HaloDataStore.Tag<ItemCollectionTag>( path );
			return collection?.Permutations.Select( p => p.Item )
				.FirstOrDefault( item => item is not null && FileName( item ).Equals( placed.Name, StringComparison.OrdinalIgnoreCase ) );
		}

		return null;
	}

	static int? IndexOf( GameObject go, string prefix ) {
		var tag = go.Tags.TryGetAll().FirstOrDefault( t => t.StartsWith( prefix, StringComparison.Ordinal ) );
		return tag is not null && int.TryParse( tag[prefix.Length..], out var index ) ? index : null;
	}

	static string FileName( string tagPath ) => System.IO.Path.GetFileNameWithoutExtension( tagPath.Replace( '\\', '/' ) );

	// A prefab the game's mount registers (mount://<ident>/<path>), or null.
	static GameObject Prefab( string game, string path ) {
		var full = $"mount://{game}/{path}";
		return Sandbox.Mounting.Directory.Get( game )?.GetByPath( full ) is not null ? GameObject.GetPrefab( full ) : null;
	}

	// Shows the map's items as halo_map_items says: hidden, or the real ones in place of their models.
	void Apply( Map map ) {
		foreach ( var item in map.Items ) {
			if ( !item.Placed.IsValid() ) continue;
			item.Placed.Enabled = Enabled && !item.Real;
			if ( !Networking.IsHost || !item.Real ) continue;

			if ( !Enabled && Lying( item ) ) item.Current.Destroy();
			else if ( Enabled && !item.Current.IsValid() ) Spawn( item );
		}
	}

	void Spawn( Item item ) {
		var go = item.Prefab is not null
			? item.Prefab.Clone( new CloneConfig { Transform = item.At, StartEnabled = false } )
			: Create( item );

		if ( !string.IsNullOrEmpty( item.Variant ) && go.GetComponent<HavokVehicle>() is { } havok )
			havok.Variant = item.Variant;

		// The map brings them back on load, so a save keeps none.
		go.Flags |= GameObjectFlags.NotSaved;
		go.Tags.Add( "removable" );
		go.NetworkSpawn( true, null );
		if ( item.AtRest && go.GetComponent<Rigidbody>() is { } body ) body.Sleeping = true;

		item.Current = go;
		item.Due = item.RespawnSeconds;
	}

	// A CE vehicle the mount has no prefab for.
	static GameObject Create( Item item ) {
		var go = new GameObject( false, FileName( item.VehicleTag ) );
		go.WorldTransform = item.At;
		go.Tags.Add( HaloVehicle.Tag );
		go.AddComponent<HaloVehicle>().VehicleTag = item.VehicleTag;
		return go;
	}

	// The placement flag covers both HaloVehicle and HavokVehicle, including mounted turrets.
	static bool Lying( Item item ) => item.Current.IsValid()
		&& (item.Vehicle
			|| item.Current.GetComponent<BaseCombatWeapon>() is { IsHeld: false }
			|| item.Current.GetComponent<HaloPowerupPickup>() is { Available: true });

	// Host: each multiplayer item spawn is due once a period. A new item comes when the last one was taken, or knocked away
	// and come to rest elsewhere (that one goes), as Halo's netgame equipment does.
	void Respawn() {
		for ( var m = 0; m < _maps.Count; m++ ) {
			var items = _maps[m].Items;
			for ( var i = 0; i < items.Count; i++ ) {
				var item = items[i];
				if ( !item.Real || item.RespawnSeconds <= 0 || item.Due > 0 ) continue;
				item.Due = item.RespawnSeconds;

				if ( Lying( item ) ) {
					var away = WorldUnits.ToWorldUnits( item.Current.WorldPosition.Distance( item.At.Position ) ) > SpawnRadius;
					if ( !away || item.Current.GetComponent<Rigidbody>() is { Velocity.Length: > 1 } ) continue;
					// A keyframed hull can be moving, and stopped vehicles can still have riders.
					if ( item.Vehicle && (item.Current.GetComponent<HaloVehicle>() is { SimVelocity.Length: > 1 }
						|| item.Current.GetComponent<HavokVehicle>() is { SimVelocity.Length: > 1 }
						|| item.Current.GetComponentsInChildren<BaseChair>().Any( seat => seat.IsOccupied )) ) continue;
					item.Current.Destroy();
				}
				Spawn( item );
			}
		}
	}

	// A map gone (Sandbox changed map) takes its items, but not weapons someone's carrying.
	void Forget() {
		for ( var i = _maps.Count - 1; i >= 0; i-- ) {
			var map = _maps[i];
			if ( map.Marker.IsValid() ) continue;
			for ( var j = 0; j < map.Items.Count; j++ )
				if ( Lying( map.Items[j] ) ) map.Items[j].Current.Destroy();
			_maps.RemoveAt( i );
		}
	}
}
