using System;
using Halo;
using Halo.Data;
using Halo.Vehicles;
using HaloShared;

namespace HaloWeapons;

// The weapons, vehicles and equipment Halo maps place (CE, Halo 2 and Halo 3) in Sandbox, which the mount draws as plain models tagged with their kind.
// halo_map_items 0 (the default) hides them on every machine, so a map starts with only what players spawn. With 1 the host spawns networked Sandbox
// weapons and HaloVehicles in place of the ones the mount has prefabs for (Halo CE's weapons and vehicles, Halo 2's multiplayer weapons), multiplayer
// item spawns bring theirs back as Halo does, and the rest stay as models. Other game types' objects never show: the scene loaders place them off.
// Only in Sandbox, since a game of its own (halo1sbox) handles a map's items itself. Sandbox's cleanup can't reach it (its events are a game type a mount can't implement), so cleaned up items stay gone.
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
		if ( !vehicle && !weapon && !placed.Tags.Has( prefix + "equipment" ) ) return null;

		var item = new Item {
			Placed = placed,
			Vehicle = vehicle,
			At = new Transform( placed.WorldPosition, placed.WorldRotation ),
			AtRest = placed.Tags.Has( "at_rest" ),
			RespawnSeconds = IndexOf( placed, "respawn_" ) ?? 0,
		};

		if ( game == MapGame.HaloCe && data is not null && TagOf( data, placed, vehicle ) is { } tag ) {
			if ( vehicle && VehicleDefinition.Get( tag ) is not null ) {
				item.Prefab = Prefab<HaloCeGame>( SandboxVehicles.PrefabPath( tag ) );
				if ( item.Prefab is null ) item.VehicleTag = tag;
			}
			else if ( weapon && HaloDataStore.Game?.Weapon( tag ) is not null )
				item.Prefab = Prefab<HaloCeGame>( $"entities/weapons/{FileName( tag ).Replace( ' ', '_' )}.prefab" );
		}
		// Halo 2's weapon prefabs are named after the tag's file, as the object is.
		else if ( game == MapGame.Halo2 && weapon )
			item.Prefab = Prefab<Halo2.Combat.Halo2Game>( $"entities/weapons/{placed.Name.Replace( ' ', '_' )}.prefab" );

		return item;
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

	static bool Lying( Item item ) => item.Current.IsValid() && (item.Vehicle || item.Current.GetComponent<BaseCombatWeapon>() is { IsHeld: false });

	// Host: each multiplayer item spawn is due once a period. A new item comes when the last one was taken, or knocked away
	// and come to rest elsewhere (that one goes), as Halo's netgame equipment does.
	void Respawn() {
		foreach ( var item in _maps.SelectMany( m => m.Items ) ) {
			if ( !item.Real || item.RespawnSeconds <= 0 || item.Due > 0 ) continue;
			item.Due = item.RespawnSeconds;

			if ( Lying( item ) ) {
				var away = WorldUnits.ToWorldUnits( item.Current.WorldPosition.Distance( item.At.Position ) ) > SpawnRadius;
				var moving = item.Current.GetComponent<Rigidbody>() is { } body && body.Velocity.Length > 1;
				if ( !away || moving ) continue;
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
