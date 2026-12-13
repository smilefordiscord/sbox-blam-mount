using System;
using Halo;
using Halo.Data;
using Halo.Vehicles;
using HaloShared;

namespace HaloWeapons;

// In Sandbox, halo_map_items 0 hides map items. With 1 the host replaces supported placements with networked prefabs.
// Unsupported items stay as models. The scene loaders already disable placements for other game types.
public sealed class HaloMapItems : GameObjectSystem<HaloMapItems> {
	[ConVar( "halo_map_items", ConVarFlags.Replicated | ConVarFlags.Saved, Help = "Halo maps' own weapons and vehicles in Sandbox: 0 leaves them out, 1 makes them real ones to pick up and drive." )]
	public static bool Enabled { get; set; }

	enum MapGame { HaloCe, Halo2, Halo3 }

	// The marker each game's scene loader leaves at a map's root (CE's also tagged halo_map_<map name>), and the groups its placed objects are in.
	static readonly (string Tag, MapGame Game)[] Markers = [("halo_map", MapGame.HaloCe), ("halo2_map", MapGame.Halo2), ("halo3_screen_effects", MapGame.Halo3)];
	static readonly string[] Groups = ["objects", "netgame items", "multiplayer"];

	// How far (wu) a multiplayer item may lie from its spawn and still hold it.
	const float SpawnRadius = 0.5f;

	sealed class Item {
		public GameObject Placed;
		public bool Vehicle;
		// The mount's prefab for it; a CE vehicle without one gets a bare HaloVehicle for VehicleTag. Neither: it stays a model.
		public GameObject Prefab;
		public string VehicleTag;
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

	readonly List<Map> _maps = new();
	bool _shown;

	public HaloMapItems( Scene scene ) : base( scene ) {
		Listen( Stage.StartUpdate, 0, Update, "Halo.MapItems" );
	}

	// Sandbox's own convar, there only while Sandbox runs.
	static bool InSandbox => ConsoleSystem.GetValue( "sandbox.gravity" ) is not null;

	void Update() {
		if ( !Game.IsPlaying || Scene.IsEditor || !InSandbox ) return;
		Forget();
		Claim( Scene );
		foreach ( var instance in Scene.GetAllComponents<MapInstance>().ToList() )
			if ( instance.IsLoaded ) Claim( instance.GameObject );

		if ( _shown != Enabled ) {
			_shown = Enabled;
			foreach ( var map in _maps ) Apply( map );
		}
		if ( Networking.IsHost && Enabled ) Respawn();
	}

	// Takes over the placed items of Halo maps new under root: the scene itself, or Sandbox's MapInstance.
	void Claim( GameObject root ) {
		foreach ( var marker in root.Children ) {
			var game = Markers.FirstOrDefault( m => marker.Tags.Has( m.Tag ) );
			if ( game.Tag is null || _maps.Any( m => m.Marker == marker ) ) continue;

			var map = new Map { Marker = marker };
			var data = game.Game == MapGame.HaloCe ? CeMap( marker ) : null;
			foreach ( var group in root.Children.Where( c => Groups.Contains( c.Name ) ).ToList() )
				foreach ( var placed in group.Children )
					if ( Find( game.Game, data, placed ) is { } item ) map.Items.Add( item );

			_maps.Add( map );
			Apply( map );
			var real = map.Items.Count( i => i.Real );
			if ( map.Items.Count > 0 ) Log.Info( $"Halo map {marker.Name}: {map.Items.Count} placed items, {real} of them can be real (halo_map_items {(Enabled ? 1 : 0)})" );
		}
	}

	static HaloMapData CeMap( GameObject marker ) {
		const string prefix = "halo_map_";
		var name = marker.Tags.TryGetAll().FirstOrDefault( t => t.StartsWith( prefix, StringComparison.Ordinal ) )?[prefix.Length..];
		return name is null ? null : HaloDataStore.Map( name );
	}

	// A placed weapon, vehicle or piece of equipment, with what makes it real if the mount can. Null for anything else, or one placed off (another game type's, or only a script creates it).
	static Item Find( MapGame game, HaloMapData data, GameObject placed ) {
		if ( !placed.Enabled ) return null;
		var prefix = game == MapGame.Halo3 ? "halo3_" : "";
		var vehicle = placed.Tags.Has( prefix + "vehicle" );
		var weapon = placed.Tags.Has( prefix + "weapon" );
		var equipment = placed.Tags.Has( prefix + "equipment" )
			|| (game == MapGame.Halo3 && (placed.Tags.Has( "halo3_mp_powerup" ) || placed.Tags.Has( "halo3_mp_equipment" )));
		if ( !vehicle && !weapon && !equipment ) return null;

		var item = new Item {
			Placed = placed,
			Vehicle = vehicle,
			At = new Transform( placed.WorldPosition, placed.WorldRotation ),
			AtRest = placed.Tags.Has( "at_rest" ),
			RespawnSeconds = IndexOf( placed, "respawn_" ) ?? 0,
		};

		if ( game == MapGame.HaloCe ) {
			var tag = data is not null ? TagOf( data, placed, vehicle ) : null;
			if ( vehicle && tag is not null && VehicleDefinition.Get( tag ) is not null ) {
				item.Prefab = Prefab<HaloCeGame>( SandboxVehicles.PrefabPath( tag ) );
				if ( item.Prefab is null ) item.VehicleTag = tag;
			}
			else if ( weapon && tag is not null && HaloDataStore.Game?.Weapon( tag ) is not null ) {
				item.Prefab = Prefab<HaloCeGame>( $"entities/weapons/{FileName( tag ).Replace( ' ', '_' )}.prefab" );
			}
			else if ( equipment && EquipmentPrefabPath( game, tag ?? placed.Name ) is { } eqPath ) {
				item.Prefab = Prefab<HaloCeGame>( eqPath );
			}
		}
		else if ( vehicle ) {
			var file = PlacementName( placed );
			// Halo 2 uses one Warthog tag and places the variant's turret as a named child.
			if ( game == MapGame.Halo2 && file.Contains( "warthog", StringComparison.OrdinalIgnoreCase )
				&& (placed.Name.Contains( "gauss", StringComparison.OrdinalIgnoreCase ) || placed.Tags.Has( "variant_gauss" )
					|| placed.Children.Any( child => child.Tags.Has( "attached" ) && child.Name.Equals( "gauss", StringComparison.OrdinalIgnoreCase ) )) )
				file = "warthog_gauss";

			var path = SandboxVehicles.PrefabPath( file );
			item.Prefab = game == MapGame.Halo2 ? Prefab<Halo2.Combat.Halo2Game>( path ) : Prefab<Halo3Game>( path );
		}
		else if ( game == MapGame.Halo2 ) {
			if ( weapon )
				item.Prefab = Prefab<Halo2.Combat.Halo2Game>( $"entities/weapons/{placed.Name.Replace( ' ', '_' )}.prefab" );
			else if ( equipment && EquipmentPrefabPath( game, placed.Name ) is { } eqPath )
				item.Prefab = Prefab<Halo2.Combat.Halo2Game>( eqPath );
		}
		else if ( game == MapGame.Halo3 ) {
			if ( weapon )
				item.Prefab = Prefab<Halo3Game>( SandboxWeapons.PrefabPath( PlacementName( placed ) ) );
			else if ( equipment && EquipmentPrefabPath( game, placed.Name ) is { } h3Path )
				item.Prefab = Prefab<Halo3Game>( h3Path );
		}

		return item;
	}

	// Halo 3 appends " (scenario name)" to the tag's filename.
	static string PlacementName( GameObject placed ) {
		var suffix = placed.Name.IndexOf( " (", StringComparison.Ordinal );
		return suffix < 0 ? placed.Name : placed.Name[..suffix];
	}

	// Maps a placed Halo CE, Halo 2 or Halo 3 equipment/powerup tag or object name to its SandboxEquipment prefab path, or null.
	static string EquipmentPrefabPath( MapGame game, string nameOrTag ) {
		if ( string.IsNullOrEmpty( nameOrTag ) ) return null;
		var key = nameOrTag.ToLowerInvariant().Replace( '\\', '/' );

		// Powerups (Health Pack, Overshield, Active Camouflage) across CE, Halo 2 and Halo 3.
		// In Halo 3 multiplayer, powerup_red is Overshield and powerup_yellow is Custom Powerup.
		if ( key.Contains( "health" ) || key.Contains( "powerup_yellow" ) )
			return SandboxEquipment.HealthPackPath;
		if ( key.Contains( "overshield" ) || key.Contains( "over shield" ) || key.Contains( "super shield" ) || key.Contains( "powerup_red" ) )
			return SandboxEquipment.OvershieldPath;
		if ( key.Contains( "camo" ) || key.Contains( "invis" ) || key.Contains( "powerup_blue" ) )
			return SandboxEquipment.ActiveCamoPath;

		// Halo CE / Halo 2 grenades placed as equipment.
		if ( game is MapGame.HaloCe or MapGame.Halo2 ) {
			if ( key.Contains( "frag" ) && key.Contains( "grenade" ) )
				return SandboxEquipment.FragGrenadePath;
			if ( key.Contains( "plasma" ) && key.Contains( "grenade" ) )
				return SandboxEquipment.PlasmaGrenadePath;
		}

		// Halo 3 deployable MP equipment.
		if ( game == MapGame.Halo3 ) {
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
	static GameObject Prefab<TGame>( string path ) where TGame : IHaloGame {
		var full = $"mount://{TGame.Ident}/{path}";
		return GameMount<TGame>.Mount?.GetByPath( full ) is not null ? GameObject.GetPrefab( full ) : null;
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
		foreach ( var item in _maps.SelectMany( m => m.Items ) ) {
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

	// A map gone (Sandbox changed map) takes its items, but not weapons someone's carrying.
	void Forget() {
		foreach ( var map in _maps.Where( m => !m.Marker.IsValid() ).ToList() ) {
			foreach ( var item in map.Items )
				if ( Lying( item ) ) item.Current.Destroy();
			_maps.Remove( map );
		}
	}
}
