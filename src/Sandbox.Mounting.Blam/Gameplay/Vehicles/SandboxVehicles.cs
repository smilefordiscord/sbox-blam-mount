using Sandbox.Mounting.Blam;

namespace HaloWeapons;

// Halo CE's vehicles as entity prefabs tagged "item", which Sandbox lists under the game's name in its spawn menu's entities.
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
