using Sandbox.Mounting.Blam;

namespace HaloWeapons;

// Sandbox lists entity prefabs tagged "item" under the game's name in the spawn menu.
static class SandboxVehicles
{
	public sealed record Entry( string Tag, string Title );

	public static readonly Entry[] HaloCe =
	[
		new( "vehicles/warthog/mp_warthog.vehi", "M12 Warthog" ),
		new( "vehicles/rwarthog/rwarthog.vehi", "M12R Rocket Warthog" ),
		new( "vehicles/scorpion/scorpion_mp.vehi", "M808B Scorpion" ),
		new( "vehicles/ghost/ghost_mp.vehi", "Ghost" ),
		new( "vehicles/banshee/banshee_mp.vehi", "Banshee" ),
		new( "vehicles/c gun turret/c gun turret_mp.vehi", "Shade Turret" ),
	];

	public sealed record HavokEntry( string Tag, string Title, string Variant = null, string PrefabName = null );

	public static readonly HavokEntry[] Halo2 =
	[
		new( "objects/vehicles/warthog/warthog.vehi", "M12 Warthog", "default", "warthog" ),
		new( "objects/vehicles/warthog/warthog.vehi", "M12G1 Gauss Warthog", "gauss", "warthog_gauss" ),
		new( "objects/vehicles/ghost/ghost.vehi", "Ghost" ),
		new( "objects/vehicles/spectre/spectre.vehi", "Spectre" ),
		new( "objects/vehicles/scorpion/scorpion.vehi", "M808B Scorpion", "multiplayer" ),
		new( "objects/vehicles/wraith/wraith.vehi", "Wraith", "multiplayer" ),
		new( "objects/vehicles/banshee/banshee.vehi", "Banshee" ),
		new( "objects/vehicles/c_turret_ap/c_turret_ap.vehi", "Covenant AP Turret" ),
		new( "objects/vehicles/h_turret_ap/h_turret_ap.vehi", "Human AP Turret" ),
	];

	public static readonly HavokEntry[] Halo3 =
	[
		new( "objects/vehicles/warthog/warthog.vehi", "M12 Warthog" ),
		new( "objects/vehicles/warthog/warthog_gauss.vehi", "M12G1 Gauss Warthog" ),
		new( "objects/vehicles/warthog/warthog_troop.vehi", "M12T Troop Warthog" ),
		new( "objects/vehicles/mongoose/mongoose.vehi", "M274 Mongoose" ),
		new( "objects/vehicles/ghost/ghost.vehi", "Ghost" ),
		new( "objects/vehicles/brute_chopper/brute_chopper.vehi", "Brute Chopper" ),
		new( "objects/vehicles/mauler/mauler.vehi", "Prowler" ),
		new( "objects/vehicles/scorpion/scorpion.vehi", "M808B Scorpion" ),
		new( "objects/vehicles/wraith/wraith.vehi", "Wraith" ),
		new( "objects/vehicles/wraith/wraith_anti_air.vehi", "Anti-Air Wraith" ),
		new( "objects/vehicles/banshee/banshee.vehi", "Banshee" ),
		new( "objects/vehicles/hornet/hornet.vehi", "AV-14 Hornet" ),
		new( "objects/vehicles/shade/shade.vehi", "Shade Turret" ),
		new( "objects/levels/multi/shrine/behemoth/behemoth.vehi", "M312 Elephant" ),
	];

	// ODST's drivable vehicles are Halo 3's without the Elephant (behemoth.vehi/hlmt/mode are absent from all ODST maps); the Troop Warthog is a variant on warthog.vehi.
	public static readonly HavokEntry[] Halo3Odst =
	[
		new( "objects/vehicles/warthog/warthog.vehi", "M12 Warthog" ),
		new( "objects/vehicles/warthog/warthog_gauss.vehi", "M12G1 Gauss Warthog" ),
		new( "objects/vehicles/warthog/warthog.vehi", "M12T Troop Warthog", "troop", "warthog_troop" ),
		new( "objects/vehicles/mongoose/mongoose.vehi", "M274 Mongoose" ),
		new( "objects/vehicles/ghost/ghost.vehi", "Ghost" ),
		new( "objects/vehicles/brute_chopper/brute_chopper.vehi", "Brute Chopper" ),
		new( "objects/vehicles/mauler/mauler.vehi", "Prowler" ),
		new( "objects/vehicles/scorpion/scorpion.vehi", "M808B Scorpion" ),
		new( "objects/vehicles/wraith/wraith.vehi", "Wraith" ),
		new( "objects/vehicles/wraith/wraith_anti_air.vehi", "Anti-Air Wraith" ),
		new( "objects/vehicles/banshee/banshee.vehi", "Banshee" ),
		new( "objects/vehicles/hornet/hornet.vehi", "AV-14 Hornet" ),
		new( "objects/vehicles/shade/shade.vehi", "Shade Turret" ),
	];

	// Reach's Forge World vehicles: the multiplayer palette, then MCC's additions (Falcon loadouts, troop Warthog, Fuel Rod Shade and the civilian vehicles).
	public static readonly HavokEntry[] HaloReach =
	[
		new( "objects/vehicles/human/warthog/warthog.vehi", "M12 Warthog", "default", "warthog" ),
		new( "objects/vehicles/human/warthog/warthog.vehi", "M12G1 Gauss Warthog", "gauss", "warthog_gauss_variant" ),
		new( "objects/vehicles/human/warthog/warthog.vehi", "M12R Rocket Warthog", "rocket", "warthog_rocket_variant" ),
		new( "objects/vehicles/human/warthog/warthog.vehi", "M12 Troop Warthog", "troop", "warthog_troop_variant" ),
		new( "objects/vehicles/human/mongoose/mongoose.vehi", "M274 Mongoose" ),
		new( "objects/vehicles/human/scorpion/scorpion.vehi", "M808B Scorpion" ),
		new( "objects/vehicles/human/falcon/falcon.vehi", "UH-144 Falcon", "multiplayer", "falcon" ),
		new( "objects/vehicles/human/falcon/falcon.vehi", "UH-144 Falcon (Grenadier)", "grenade", "falcon_grenade" ),
		new( "objects/vehicles/human/falcon/falcon.vehi", "UH-144 Falcon (Transport)", "no_guns", "falcon_transport" ),
		new( "objects/vehicles/covenant/ghost/ghost.vehi", "Ghost" ),
		new( "objects/vehicles/covenant/revenant/revenant.vehi", "Revenant" ),
		new( "objects/vehicles/covenant/wraith/wraith.vehi", "Wraith" ),
		new( "objects/vehicles/covenant/banshee/banshee.vehi", "Banshee" ),
		new( "objects/vehicles/human/sabre/sabre.vehi", "YSS-1000 Sabre" ),
		new( "objects/vehicles/covenant/turrets/shade/shade.vehi", "Shade Turret", "plasma_cannon", "shade" ),
		new( "objects/vehicles/covenant/turrets/shade/shade.vehi", "Fuel Rod Shade", "flak_cannon", "shade_fuel_rod" ),
		new( "objects/vehicles/human/civilian/cart_electric/cart_electric.vehi", "Electric Cart" ),
		new( "objects/vehicles/human/civilian/forklift/forklift.vehi", "Forklift" ),
		new( "objects/vehicles/human/civilian/pickup/pickup.vehi", "Pickup" ),
		new( "objects/vehicles/human/civilian/truck_cab_large/truck_cab_large.vehi", "Truck Cab", "bed_long", "truck_cab_large" ),
		new( "objects/vehicles/human/civilian/oni_van/oni_van.vehi", "ONI Van" ),
	];

	public static string HavokPrefabPath( HavokEntry entry ) => PrefabPath( entry.PrefabName ?? entry.Tag );

	// Resolves a placed vehicle's prefab path, picking the matching variant entry when the game registers variants separately.
	public static string PrefabPathFor( string game, string file, string variant )
	{
		if ( !string.IsNullOrEmpty( variant ) )
		{
			var entries = game.ToLowerInvariant() switch
			{
				"halo2" => Halo2,
				"halo3" => Halo3,
				"halo3odst" => Halo3Odst,
				"haloreach" => HaloReach,
				_ => null,
			};
			if ( entries is not null )
			{
				foreach ( var entry in entries )
				{
					if ( string.Equals( Name( entry.Tag ), file, StringComparison.OrdinalIgnoreCase )
						&& string.Equals( entry.Variant, variant, StringComparison.OrdinalIgnoreCase ) )
						return HavokPrefabPath( entry );
				}
			}
		}
		return PrefabPath( file );
	}

	public static void RegisterHavok( MountContext context, string gameIdent, HavokEntry entry, string previewModel, bool listed )
	{
		var loader = new HavokVehiclePrefabLoader( gameIdent, entry, previewModel );
		if ( listed ) loader.Tags.Add( "item" );
		context.Add( ResourceType.PrefabFile, HavokPrefabPath( entry ), loader );
	}

	// Index tag IDs during the mount scan so Halo 2 can close each map until a vehicle actually needs it.
	public sealed class HavokSources
	{
		public sealed record Source( string MapPath, uint TagId, string PreviewModel, bool Preferred );
		readonly Dictionary<string, Source> _tags = new( StringComparer.OrdinalIgnoreCase );

		public void Add( string path, string mapPath, uint tagId, string previewModel, bool preferred )
		{
			var key = path.Replace( '\\', '/' ) + ".vehi";
			if ( !_tags.TryGetValue( key, out var found ) || (preferred && !found.Preferred) )
				_tags[key] = new( mapPath, tagId, previewModel, preferred );
		}

		public Source Find( string path )
		{
			var key = path.Replace( '\\', '/' );
			return _tags.GetValueOrDefault( key.EndsWith( ".vehi", StringComparison.OrdinalIgnoreCase ) ? key : key + ".vehi" );
		}

		public void Register( MountContext context, string gameIdent, HavokEntry[] entries, HashSet<string> unlisted = null )
		{
			var registered = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
			foreach ( var entry in entries )
			{
				if ( Find( entry.Tag ) is not { PreviewModel: not null } source ) continue;
				RegisterHavok( context, gameIdent, entry, source.PreviewModel, listed: true );
				registered.Add( HavokPrefabPath( entry ) );
			}

			foreach ( var (tag, source) in _tags )
			{
				var name = Name( tag );
				if ( source.PreviewModel is null || (unlisted is not null && !unlisted.Contains( name )) ) continue;
				var entry = new HavokEntry( tag, name.Replace( '_', ' ' ) );
				if ( registered.Add( HavokPrefabPath( entry ) ) )
					RegisterHavok( context, gameIdent, entry, source.PreviewModel, listed: false );
			}
		}
	}

	// entities/vehicles/<the vehicle tag's name>.prefab
	public static string PrefabPath( string vehicleTag ) => $"entities/vehicles/{Name( vehicleTag )}.prefab";

	// The tag's path as the cache files name it: backslashes, no class extension.
	public static string CachePath( string vehicleTag ) => System.IO.Path.ChangeExtension( vehicleTag, null ).Replace( '/', '\\' );

	static string Name( string vehicleTag ) => System.IO.Path.GetFileNameWithoutExtension( vehicleTag.Replace( '\\', '/' ) ).Replace( ' ', '_' );

	// A vehicle outside the list (the campaign's), for a map's placed vehicles; not listed in spawn menus.
	public static Entry Unlisted( string vehicleTag ) => new( vehicleTag, Name( vehicleTag ).Replace( '_', ' ' ) );

	public static void Register( MountContext context, Entry entry, string previewModel, bool listed )
	{
		var loader = new VehiclePrefabLoader( entry, previewModel );
		if ( listed ) loader.Tags.Add( "item" );
		context.Add( ResourceType.PrefabFile, PrefabPath( entry.Tag ), loader );
	}
}

sealed class HavokVehiclePrefabLoader( string gameIdent, SandboxVehicles.HavokEntry entry, string previewModel ) : ResourceLoader<BaseGameMount>
{
	PrefabFile _prefab;

	protected override Task<object> LoadAsync()
	{
		// A blocking main-thread PrefabFile.Load (Sandbox's spawner) never finished awaiting the preview model.
		if ( EngineInternals.IsCallbackBatchOpen() || ThreadSafe.IsMainThread )
			return Task.FromResult<object>( BuildPrefab() );

		return LoadPreparedPrefabAsync();
	}

	async Task<object> LoadPreparedPrefabAsync()
	{
		try
		{
			await MccMount.LoadPreparedModelAsync( previewModel );
		}
		catch ( Exception )
		{
		}

		if ( !ThreadSafe.IsMainThread )
			await GameTask.MainThread();

		return BuildPrefab();
	}

	PrefabFile BuildPrefab()
	{
		var builder = new PrefabBuilder().WithName( Path ).WithMetadata( "Title", entry.Title ).WithMetadata( "PreviewModel", previewModel );
		using ( builder.Scope() )
		{
			Game.ActiveScene.Enabled = false;
			var root = new GameObject( true, System.IO.Path.GetFileNameWithoutExtension( Path ) );
			root.NetworkMode = NetworkMode.Object;
			root.Tags.Add( HavokVehicle.Tag );
			root.Tags.Add( "removable" );
			var vehicle = root.AddComponent<HavokVehicle>();
			vehicle.GameIdent = gameIdent;
			vehicle.VehicleTag = entry.Tag;
			vehicle.Variant = entry.Variant ?? "";
		}
		return _prefab = builder.Create();
	}

	protected override void Shutdown()
	{
		PrefabBuilder.Destroy( _prefab );
		base.Shutdown();
	}
}

// One vehicle's prefab: a networked object with the vehicle component naming its tag; the component builds the rest when it wakes.
sealed class VehiclePrefabLoader( SandboxVehicles.Entry entry, string previewModel ) : ResourceLoader<BaseGameMount>
{
	PrefabFile _prefab;

	protected override Task<object> LoadAsync()
	{
		// Avoid yielding inside a scene deserialization callback batch where SyncContext.RunBlocking would pump the main thread queue.
		if ( EngineInternals.IsCallbackBatchOpen() )
			return Task.FromResult<object>( BuildPrefab() );

		return LoadPreparedPrefabAsync();
	}

	async Task<object> LoadPreparedPrefabAsync()
	{
		try
		{
			await MccMount.LoadPreparedModelAsync( previewModel );
		}
		catch ( Exception )
		{
		}

		if ( !ThreadSafe.IsMainThread )
			await GameTask.MainThread();

		return BuildPrefab();
	}

	PrefabFile BuildPrefab()
	{
		var builder = new PrefabBuilder().WithName( Path ).WithMetadata( "Title", entry.Title ).WithMetadata( "PreviewModel", previewModel );
		using ( builder.Scope() )
		{
			// Nothing wakes while it's built, so the prefab holds only what's set here.
			Game.ActiveScene.Enabled = false;
			var root = new GameObject( true, System.IO.Path.GetFileNameWithoutExtension( Path ) );
			root.NetworkMode = NetworkMode.Object;
			root.Tags.Add( HaloVehicle.Tag );
			root.Tags.Add( "removable" );
			root.AddComponent<HaloVehicle>().VehicleTag = entry.Tag;
		}
		return _prefab = builder.Create();
	}

	protected override void Shutdown()
	{
		PrefabBuilder.Destroy( _prefab );
		base.Shutdown();
	}
}
