using System;
using Halo;
using Halo.Data;
using Halo.Vehicles;

namespace HaloWeapons;

// Makes the weapons and vehicles a Halo CE map places real. The mount draws them as plain models, tagged with their kind and their
// scenario placement or multiplayer item spawn; every machine hides those, and the host spawns networked weapons and HaloVehicles in their
// place from the mount's prefabs for their tags (mount://haloce/entities/weapons|vehicles/<name>.prefab). Multiplayer item spawns bring their
// weapon back as Halo does. Sandbox's cleanup can't reach it (its events are a game type a mount can't implement), so cleaned up items stay gone.
public sealed class HaloMapItems : GameObjectSystem<HaloMapItems> {
	// The marker the mount puts in every Halo CE map, also tagged halo_map_<map name>.
	const string MapTag = "halo_map";

	// How far (wu) a multiplayer item may lie from its spawn and still hold it.
	const float SpawnRadius = 0.5f;

	sealed class Spot {
		// The map's marker, gone once the map unloads.
		public GameObject Map;
		public bool Vehicle;
		public string Tag;
		public Transform At;
		// Halo leaves the item hanging where it's placed until something pushes it.
		public bool AtRest;
		// A multiplayer item spawn's period, 0 for a placed object.
		public float RespawnSeconds;
		public TimeUntil Due;
		public GameObject Current;
	}

	readonly List<Spot> _spots = new();
	readonly HashSet<GameObject> _maps = new();
	TimeUntil _nextLook;

	public HaloMapItems( Scene scene ) : base( scene ) {
		Listen( Stage.StartUpdate, 0, Update, "Halo.MapItems" );
	}

	void Update() {
		if ( !Game.IsPlaying || Scene.IsEditor ) return;
		if ( _nextLook <= 0 ) {
			_nextLook = 0.5f;
			Forget();
			Claim( Scene );
			foreach ( var instance in Scene.GetAllComponents<MapInstance>().ToList() )
				if ( instance.IsLoaded ) Claim( instance.GameObject );
		}
		if ( Networking.IsHost ) Respawn();
	}

	// Takes over the placed weapons and vehicles of Halo CE maps new under root: the scene itself, or Sandbox's MapInstance.
	void Claim( GameObject root ) {
		foreach ( var marker in root.Children.Where( c => c.Tags.Has( MapTag ) ).ToList() ) {
			if ( !_maps.Add( marker ) ) continue;
			var name = marker.Tags.TryGetAll().FirstOrDefault( t => t.StartsWith( MapTag + "_", StringComparison.Ordinal ) )?[(MapTag.Length + 1)..];
			var data = name is null ? null : HaloDataStore.Map( name );
			if ( data is null ) continue;

			int weapons = 0, vehicles = 0;
			foreach ( var group in root.Children.Where( c => c.Name is "objects" or "netgame items" ).ToList() ) {
				foreach ( var placed in group.Children.ToList() ) {
					if ( Replace( marker, data, placed ) is not { } vehicle ) continue;
					if ( vehicle ) vehicles++;
					else weapons++;
				}
			}
			if ( weapons + vehicles > 0 ) Log.Info( $"Halo map {name}: {weapons} weapons and {vehicles} vehicles made real" );
		}
	}

	// Hides a placed weapon or vehicle and, on the host, spawns the real one in its place. Null when it isn't one, or has no Halo data.
	bool? Replace( GameObject map, HaloMapData data, GameObject placed ) {
		// Disabled: only a campaign script creates it.
		if ( !placed.Enabled ) return null;
		var vehicle = placed.Tags.Has( "vehicle" );
		if ( !vehicle && !placed.Tags.Has( "weapon" ) ) return null;
		var tag = TagOf( data, placed, vehicle );
		if ( tag is null || (vehicle ? VehicleDefinition.Get( tag ) is null : HaloDataStore.Game?.Weapon( tag ) is null) ) return null;

		placed.Enabled = false;
		if ( !Networking.IsHost ) return vehicle;

		var spot = new Spot {
			Map = map,
			Vehicle = vehicle,
			Tag = tag,
			At = new Transform( placed.WorldPosition, placed.WorldRotation ),
			AtRest = placed.Tags.Has( "at_rest" ),
			RespawnSeconds = IndexOf( placed, "respawn_" ) ?? 0,
		};
		_spots.Add( spot );
		Spawn( spot );
		return vehicle;
	}

	// A scenario placement's tag (placement_<kind>_<index>), or the item a multiplayer item spawn (netgame_item_<index>) showed, by name in its collection.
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

	void Spawn( Spot spot ) {
		var prefab = spot.Vehicle ? VehiclePrefab( spot.Tag ) : WeaponPrefab( spot.Tag );
		if ( prefab is null && !spot.Vehicle ) return;
		var go = prefab is not null
			? prefab.Clone( new CloneConfig { Transform = spot.At, StartEnabled = false } )
			: Create( spot );

		// The map brings them back on load, so a save keeps none.
		go.Flags |= GameObjectFlags.NotSaved;
		go.Tags.Add( "removable" );
		go.NetworkSpawn( true, null );
		if ( spot.AtRest && go.GetComponent<Rigidbody>() is { } body ) body.Sleeping = true;

		spot.Current = go;
		spot.Due = spot.RespawnSeconds;
	}

	// A vehicle the mount has no prefab for.
	static GameObject Create( Spot spot ) {
		var go = new GameObject( false, FileName( spot.Tag ) );
		go.WorldTransform = spot.At;
		go.Tags.Add( HaloVehicle.Tag );
		go.AddComponent<HaloVehicle>().VehicleTag = spot.Tag;
		return go;
	}

	// The mount's prefab for a Halo CE weapon tag, named after the tag's file (spaces as underscores), as the mount registers them.
	static GameObject WeaponPrefab( string tag ) =>
		GameObject.GetPrefab( $"mount://haloce/entities/weapons/{FileName( tag ).Replace( ' ', '_' )}.prefab" );

	// The mount's prefab for a Halo CE vehicle tag, named the same way.
	static GameObject VehiclePrefab( string tag ) =>
		GameObject.GetPrefab( $"mount://haloce/{SandboxVehicles.PrefabPath( tag )}" );

	static bool Lying( Spot spot ) => spot.Current.IsValid() && (spot.Vehicle || spot.Current.GetComponent<BaseCombatWeapon>() is { IsHeld: false });

	// Host: each multiplayer item spawn is due once a period. A new item comes when the last one was taken, or knocked away
	// and come to rest elsewhere (that one goes), as Halo's netgame equipment does.
	void Respawn() {
		foreach ( var spot in _spots ) {
			if ( spot.RespawnSeconds <= 0 || spot.Due > 0 ) continue;
			spot.Due = spot.RespawnSeconds;

			if ( Lying( spot ) ) {
				var away = HaloUnits.ToWorldUnits( spot.Current.WorldPosition.Distance( spot.At.Position ) ) > SpawnRadius;
				var moving = spot.Current.GetComponent<Rigidbody>() is { } body && body.Velocity.Length > 1;
				if ( !away || moving ) continue;
				spot.Current.Destroy();
			}
			Spawn( spot );
		}
	}

	// A map gone (Sandbox changed map) takes its items, but not weapons someone's carrying.
	void Forget() {
		_maps.RemoveWhere( m => !m.IsValid() );
		foreach ( var spot in _spots.Where( s => !s.Map.IsValid() ).ToList() ) {
			if ( Lying( spot ) ) spot.Current.Destroy();
			_spots.Remove( spot );
		}
	}
}
