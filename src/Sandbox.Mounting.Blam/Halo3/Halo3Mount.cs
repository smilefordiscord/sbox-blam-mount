using Blam.Halo3;
using Blam.Halo3.TagData;
using Blam.Halo3.Tags;
using Blam.Vehicles;
using HaloWeapons;

namespace Sandbox.Mounting.Blam.Halo3;

// Halo 3, from halo3/maps in MCC.
public sealed class Halo3Mount : MccMount<Halo3Mount>
{
	public override string Ident => "halo3";
	public override string Title => "Halo 3";
	protected override string GameFolder => "halo3";

	readonly CacheFiles<CacheFile> _caches;
	readonly Dictionary<string, HaloShared.HaloSkeleton> _skeletons = new( StringComparer.OrdinalIgnoreCase );
	Halo3Models _models;
	SandboxVehicles.HavokSources _vehicles;
	internal Halo3CombatData Combat { get; private set; }

	internal static Gen3Game Gen3 => Gen3Game.Halo3;

	// This mount's shared.map / campaign.map and inflated pages, replaced after a close.
	ResourceStore _store = new();

	public Halo3Mount() => _caches = new( this );

	internal string MapsDirectory => System.IO.Path.Combine( GameDirectory, "maps" );
	internal string FmodDirectory => System.IO.Path.Combine( GameDirectory, "fmod", "pc" );
	protected override Task MountGame( MountContext context )
	{
		if ( _store.IsClosed )
			_store = new ResourceStore();

		if ( !System.IO.Directory.Exists( MapsDirectory ) )
		{
			Log.Warning( $"Couldn't find {MapsDirectory}" );
			return Task.CompletedTask;
		}

		// Every map holds all its own tags; the first map with a tag provides it.
		var registered = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		Halo3Surfaces.Clear();
		var models = new Halo3Models();
		var playerModels = new PlayerModels();
		var firstPerson = new FirstPersonViews();
		var sandboxWeapons = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		var animationData = new Halo3AnimationData();
		var tagData = new TagDataResources();
		Combat = new();
		_vehicles = new();
		foreach ( var mapPath in System.IO.Directory.EnumerateFiles( MapsDirectory, "*.map" ).Order() )
		{
			try
			{
				var opened = CacheFile.Open( mapPath, Gen3, _store );
				var keepOpen = false;
				try
				{
					if ( !opened.HasTags )
						continue;

					var cache = opened;
					if ( cache.Type == CacheType.Multiplayer )
					{
						// Halo3CombatData.Collect retains TagEntry references into multiplayer caches, so keep multiplayer maps in _caches while disposing campaign/menu/shared maps immediately after scanning.
						var kept = _caches.Get( mapPath, _ => opened );
						if ( ReferenceEquals( kept, opened ) )
							keepOpen = true;
						else
							cache = kept;
					}

					Halo3Textures.Register( context, cache, registered );
					models.Find( cache );
					FindVehicles( cache );
					playerModels.Find( cache );
					animationData.Collect( cache );
					tagData.Collect( cache );
					Halo3Sounds.Register( context, cache, registered );
					Halo3Surfaces.Register( context, cache, registered );
					Halo3Effects.Register( context, cache, registered ); // h3-effects
					ExplosiveBarrelCatalog.AddRange( global::Blam.Halo3.ExplosiveBarrelReader.Read( cache ), preferred: cache.Type == CacheType.Multiplayer );
					DestructiblePropCatalog.AddRange( global::Blam.Halo3.DestructiblePropReader.Read( cache ), preferred: cache.Type == CacheType.Multiplayer );
					context.Add( ResourceType.Scene, $"maps/{cache.Name}", new ScenarioSceneLoader( mapPath ) );
					// Sky scenes are sub-scenes for Skybox3D, marked DeveloperOnly so map pickers only list the playable maps.
					context.Add( ResourceType.Scene, ScenarioObjectsBuilder.SkyScenePath( cache ), new ScenarioSceneLoader( mapPath, sky: true ) { Flags = ResourceFlags.DeveloperOnly } );
					if ( cache.Type == CacheType.Multiplayer )
					{
						firstPerson.Collect( cache );
						RegisterSandboxWeapons( context, cache, sandboxWeapons );
						Combat.Collect( cache );
					}
				}
				finally
				{
					if ( !keepOpen )
						opened.Dispose();
				}
			}
			catch ( Exception e )
			{
				Log.Warning( e, $"Skipping {mapPath}: {e.Message}" );
			}
		}

		models.Register( context );
		_models = models;
		playerModels.Register( context, Ident );
		firstPerson.Register( context );
		animationData.Register( context );
		tagData.Register( context );
		SandboxEquipment.RegisterHalo3( context );
		HavokVehicleCatalog.RegisterReader( Ident, ReadVehicleDefinition );
		_vehicles.Register( context, Ident, SandboxVehicles.Halo3, unlisted: new( StringComparer.OrdinalIgnoreCase )
		{
			"warthog_snow", "warthog_gauss_snow", "mongoose_snow", "ghost_snow", "scorpion_snow",
			"hornet_lite", "machinegun_turret", "plasma_cannon", "missile_pod",
		} );
		ShowInSpawnMenus( models.Paths );
		IsMounted = true;
		return Task.CompletedTask;
	}

	// Use the same multiplayer maps as game.json. The prefab preview comes from the weapon's own hlmt.
	static void RegisterSandboxWeapons( MountContext context, CacheFile cache, HashSet<string> registered )
	{
		foreach ( var entry in SandboxWeapons.Halo3 )
		{
			if ( registered.Contains( entry.Tag ) )
				continue;

			var tag = cache.FindTag( SandboxWeapons.CachePath( entry.Tag ), "weap" );
			if ( tag is null || !TagExport.CanExport( tag ) || new ObjectTag( tag ).Model is not { Address: not 0, Path.Length: > 0 } model
				|| new ModelTag( model ).RenderModel is not { } renderModel
				|| !RenderGeometry.IsRenderModelLive( renderModel ) )
				continue;

			var icon = WeaponGlyph.Find( tag ) is { } glyph ? new WeaponIconLoader( cache.FilePath, glyph ) : null;
			SandboxWeapons.Register<Halo3Weapon>( context, entry, ModelPath( model.Path ), icon );
			registered.Add( entry.Tag );
		}
	}

	// Include child turrets in the index even when they have no standalone prefab.
	void FindVehicles( CacheFile cache )
	{
		if ( cache.Type is not (CacheType.Multiplayer or CacheType.Campaign) ) return;
		foreach ( var tag in cache.TagsOf( "vehi" ) )
		{
			if ( tag.Address == 0 || string.IsNullOrEmpty( tag.Path ) ) continue;
			var preview = new ObjectTag( tag ).Model is { Address: not 0, Path.Length: > 0 } model ? ModelPath( model.Path ) : null;
			_vehicles.Add( tag.Path, cache.FilePath, tag.Id, preview, preferred: cache.Type == CacheType.Multiplayer );
		}
	}

	// A vehicle's object functions, which its attachments' scales read.
	internal ObjectFunctionSet ReadVehicleFunctions( string tagPath )
	{
		if ( string.IsNullOrEmpty( tagPath ) || IsClosed ) return null;
		return Read( () => _vehicles?.Find( tagPath ) is { } source ? new ObjectFunctionSet( GetCache( source.MapPath ).GetTag( source.TagId ) ) : null );
	}

	internal HavokVehicleDefinition ReadVehicleDefinition( string tagPath, string variant = null )
	{
		if ( string.IsNullOrEmpty( tagPath ) || IsClosed ) return null;
		return Read( () =>
		{
			if ( _vehicles?.Find( tagPath ) is not { } source ) return null;
			var tag = GetCache( source.MapPath ).GetTag( source.TagId );
			return global::Blam.Halo3.VehicleReader.Read( tag, variant );
		} );
	}

	// The resource path of an object model (an hlmt's path).
	internal static string ModelPath( string tagPath ) => $"mount://halo3/{ResourcePath( tagPath )}.vmdl";

	internal static string TexturePath( string tagPath, int index = 0 ) => $"mount://halo3/{TextureName( tagPath, index )}.vtex";

	// An opened cache file, kept open (memory-mapped) for loaders.
	internal CacheFile GetCache( string mapPath ) => _caches.Get( mapPath, path => CacheFile.Open( path, Gen3, _store ) );

	internal CacheFile GetMap( string name )
	{
		var path = System.IO.Path.Combine( MapsDirectory, $"{name}.map" );
		return File.Exists( path ) ? GetCache( path ) : null;
	}

	// Reads only a model tag's skeleton and markers from tag headers (no resource pages, geometry, textures or animations).
	internal HaloShared.HaloSkeleton LoadSkeleton( string hlmtTagPath )
	{
		if ( string.IsNullOrEmpty( hlmtTagPath ) || IsClosed )
			return null;

		var path = ResourcePath( hlmtTagPath );
		var dot = path.LastIndexOf( '.' );
		if ( dot > path.LastIndexOf( '/' ) )
			path = path[..dot];

		lock ( _skeletons )
		{
			if ( _skeletons.TryGetValue( path, out var cached ) )
				return cached;
		}

		var sources = _models?.Sources( path );
		if ( sources is not { Count: > 0 } )
			return null;

		HaloShared.HaloSkeleton skeleton = null;
		try
		{
			skeleton = Read( () =>
			{
				foreach ( var (mapPath, tagId) in sources )
				{
					var tag = GetCache( mapPath ).GetTag( tagId );
					if ( tag is null || new ModelTag( tag ).RenderModel is not { } renderModel )
						continue;
					if ( RenderModelBuilder.BuildSkeleton( ModelPath( path ), new RenderModelTag( renderModel ), WorldScale ) is { } built )
						return built;
				}
				return null;
			} );
		}
		catch ( Exception e )
		{
			Log.Warning( e, $"Couldn't read skeleton for {hlmtTagPath}: {e.Message}" );
		}

		lock ( _skeletons )
			_skeletons[path] = skeleton;
		return skeleton;
	}

	protected override void ShutdownGame()
	{
		HavokVehicleCatalog.Clear( Ident );
		Combat = null;
		_models = null;
		lock ( _skeletons )
			_skeletons.Clear();
		FirstPersonViews.Clear();
		ExplosiveBarrelCatalog.Clear( Ident );
		DestructiblePropCatalog.Clear( Ident );
		DeviceCatalog.Clear( Ident );
		Halo3Sounds.Shutdown();
		Halo3Materials.Clear();
		Halo3Effects.Shutdown(); // h3-effects
		ScenarioSceneLoader.ForgetModels();
	}

	protected override void CloseFiles()
	{
		_caches.Close();
		_vehicles = null;
		_store.Dispose();
	}
}
