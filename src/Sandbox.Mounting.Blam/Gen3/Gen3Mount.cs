using Blam.Gen3;
using Blam.Gen3.TagData;
using Blam.Gen3.Tags;
using Blam.Vehicles;
using HaloWeapons;

namespace Sandbox.Mounting.Blam.Gen3;

// A game that stores its maps as MCC Gen3 caches; each game is a sealed mount that supplies its profile.
public abstract class Gen3Mount : MccMount
{
	// Each sealed mount's profile; a property, not a field, because the engine's base constructor already reads Ident.
	internal abstract Gen3Profile Profile { get; }

	public override string Ident => Profile.Ident;
	public override string Title => Profile.Title;
	protected override string GameFolder => Profile.GameFolder;

	internal Gen3Game Game => Profile.Game;

	readonly CacheFiles<CacheFile> _caches;
	readonly Dictionary<string, HaloShared.HaloSkeleton> _skeletons = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<string, TerminalData> _terminals = new( StringComparer.OrdinalIgnoreCase );
	Gen3Models _models;
	SandboxVehicles.HavokSources _vehicles;
	string _bodyModel;
	string _eliteBodyModel;
	internal Gen3CombatData Combat { get; private set; }
	internal FirstPersonViews FirstPerson { get; private set; }

	internal Gen3Sounds Sounds { get; }
	internal Gen3Surfaces Surfaces { get; }
	internal Gen3Materials Materials { get; }
	internal Gen3ParticleLibrary Particles { get; }
	internal LevelEffects Effects { get; }
	FontPackage _iconFont;
	bool _iconFontLoaded;

	// Reach's icon_x3 font package for PUA weapon silhouettes, loaded lazily once per mount.
	internal FontPackage IconFont
	{
		get
		{
			if ( _iconFontLoaded || IsClosed ) return _iconFont;
			lock ( _skeletons )
			{
				if ( _iconFontLoaded ) return _iconFont;
				_iconFontLoaded = true;
				var path = System.IO.Path.Combine( MapsDirectory, "fonts", "font_package_icon_x3.bin" );
				if ( File.Exists( path ) )
				{
					try { _iconFont = new FontPackage( path ); }
					catch ( Exception e ) { Log.Warning( e, $"{Title}: couldn't read {path}: {e.Message}" ); }
				}
				return _iconFont;
			}
		}
	}

	// This mount's shared.map / campaign.map and inflated pages, replaced after a close.
	volatile ResourceStore _store = new();

	static int _orphansSwept;

	private protected Gen3Mount()
	{
		_caches = new( this );
		Sounds = new( this );
		Surfaces = new( this );
		Materials = new( this );
		Particles = new( this );
		Effects = new( this );
	}

	// The active mount serving a game, or null.
	internal static Gen3Mount Find( string ident ) => string.IsNullOrEmpty( ident ) ? null : Find<Gen3Mount>( ident );

	// The active mount a cache file belongs to, or null.
	internal static Gen3Mount Of( CacheFile cache ) => cache is null ? null : Find( cache.Game.Ident );

	// Every active Gen3 mount, Halo 3 first.
	internal static IEnumerable<Gen3Mount> Active => Gen3Game.All.Select( g => Find( g.Ident ) ).Where( m => m is not null );

	// The first active Gen3 mount, whose logger reports for what the games share (particles, the scene upkeep).
	internal static Gen3Mount First => Active.FirstOrDefault();

	internal void RegisterTerminal( string key, TerminalData data )
	{
		if ( string.IsNullOrEmpty( key ) || data is null ) return;
		lock ( _terminals ) _terminals[key] = data;
	}

	internal TerminalData TerminalFor( string key )
	{
		if ( string.IsNullOrEmpty( key ) ) return null;
		lock ( _terminals ) return _terminals.GetValueOrDefault( key );
	}

	// Whether this game's readers cover a part of the pipeline (Gen3Profile.Pending).
	internal bool Reads( Gen3Parts part ) => (Profile.Pending & part) == 0;

	internal string MapsDirectory => System.IO.Path.Combine( GameDirectory, "maps" );
	internal string FmodDirectory => System.IO.Path.Combine( GameDirectory, "fmod", "pc" );
	protected override Task MountGame( MountContext context )
	{
		if ( _store.IsClosed )
			_store = new ResourceStore();

		// Page temp files a crashed or killed editor left behind, once per process.
		if ( System.Threading.Interlocked.Exchange( ref _orphansSwept, 1 ) == 0 )
		{
			Task.Run( () =>
			{
				var freed = global::Blam.IO.ScratchMemory.DeleteOrphans();
				if ( freed > 0 )
					Log.Info( $"Deleted {freed / 1048576} MiB of page temp files left by closed editors" );
			} );
		}

		if ( !System.IO.Directory.Exists( MapsDirectory ) )
		{
			Log.Warning( $"Couldn't find {MapsDirectory}" );
			return Task.CompletedTask;
		}

		// Every map holds all its own tags; the first map with a tag provides it.
		var registered = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		Surfaces.Clear();
		var models = new Gen3Models();
		var playerModels = new PlayerModels( Profile.PlayerModelTitles );
		var firstPerson = new FirstPersonViews( Ident, Profile.Weapons );
		var sandboxWeapons = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		var fallbackWeapons = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
		var animationData = new Gen3AnimationData();
		var tagData = new TagDataResources( Profile.SandboxSource );
		FirstPerson = firstPerson;
		Combat = new( firstPerson, Ident );
		_vehicles = new();
		_bodyModel = null;
		_eliteBodyModel = null;
		foreach ( var mapPath in System.IO.Directory.EnumerateFiles( MapsDirectory, "*.map" ).Where( Profile.MapFile ).Order( StringComparer.OrdinalIgnoreCase ) )
		{
			try
			{
				var opened = CacheFile.Open( mapPath, Game, _store );
				var keepOpen = false;
				try
				{
					if ( !opened.HasTags )
						continue;

					var cache = opened;
					var sandboxSource = Profile.SandboxSource( cache );
					if ( sandboxSource )
					{
						// Gen3CombatData.Collect retains TagEntry references into sandbox source caches, so keep those maps in _caches while disposing the others immediately after scanning.
						var kept = _caches.Get( mapPath, _ => opened );
						if ( ReferenceEquals( kept, opened ) )
							keepOpen = true;
						else
							cache = kept;
					}

					// Each part reads its own tags, so one that fails only loses that part of the map.
					void Step( string what, MountContext context, Action<MountContext> read )
					{
						try
						{
							read( context );
						}
						catch ( Exception e )
						{
							Log.Warning( e, $"{cache.Name}: skipping {what}: {e.Message}" );
						}
					}

					var objects = Reads( Gen3Parts.Objects );
					Step( "textures", context, c => Gen3Textures.Register( c, cache, registered ) );
					Step( "models", context, _ => models.Find( cache ) );
					if ( objects )
					{
						Step( "vehicles", context, _ => FindVehicles( cache, sandboxSource ) );
						Step( "player models", context, _ => playerModels.Find( cache ) );
					}
					Step( "animations", context, _ => animationData.Collect( cache ) );
					if ( objects )
						Step( "tag data", context, _ => tagData.Collect( cache ) );
					Step( "sounds", context, c => Sounds.Register( c, cache, registered ) );
					if ( objects )
						Step( "surfaces", context, c => Surfaces.Register( c, cache, registered ) );
					if ( Reads( Gen3Parts.Effects ) )
						Step( "effects", context, c => Gen3Effects.Register( this, c, cache, registered ) ); // h3-effects
					if ( objects )
					{
						Step( "barrels", context, _ => ExplosiveBarrelCatalog.AddRange( global::Blam.Gen3.ExplosiveBarrelReader.Read( cache ), preferred: sandboxSource ) );
						Step( "props", context, _ => DestructiblePropCatalog.AddRange( global::Blam.Gen3.DestructiblePropReader.Read( cache ), preferred: sandboxSource ) );
					}
					context.Add( ResourceType.Scene, $"maps/{cache.Name}", new ScenarioSceneLoader( mapPath, Profile.Maps ) );
					foreach ( var sub in Profile.ZoneSetScenes )
					{
						if ( sub.Matches( cache.Name ) )
							context.Add( ResourceType.Scene, $"maps/{sub.SceneKey}", new ScenarioSceneLoader( mapPath, Profile.Maps, zoneSet: sub ) );
					}
					// Sky scenes are sub-scenes for Skybox3D, marked DeveloperOnly so map pickers only list the playable maps.
					context.Add( ResourceType.Scene, ScenarioObjectsBuilder.SkyScenePath( cache ), new ScenarioSceneLoader( mapPath, Profile.Maps, sky: true ) { Flags = ResourceFlags.DeveloperOnly } );
					if ( sandboxSource && objects )
					{
						_bodyModel ??= HlmtPath( PlayerRepresentation.SpartanModel( cache ) );
						_eliteBodyModel ??= HlmtPath( PlayerRepresentation.EliteModel( cache ) );
						Step( "first-person views", context, _ => firstPerson.Collect( cache ) );
						Step( "sandbox weapons", context, c => RegisterSandboxWeapons( c, cache, sandboxWeapons ) );
						Step( "combat data", context, _ => Combat.Collect( cache ) );
					}
					else if ( objects )
					{
						Step( "fallback weapons", context, _ => FindFallbackWeapons( cache, sandboxWeapons, fallbackWeapons ) );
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

		if ( Reads( Gen3Parts.Objects ) )
			CollectFallbackWeapons( context, firstPerson, sandboxWeapons, fallbackWeapons );
		CollectVehicleCombat();

		models.Register( context );
		_models = models;
		if ( Reads( Gen3Parts.Objects ) )
		{
			playerModels.Register( context, Ident );
			firstPerson.Register( context );
		}
		animationData.Register( context );
		if ( Reads( Gen3Parts.Objects ) )
		{
			tagData.Register( context );
			Profile.RegisterEquipment( context, Ident );
			HavokVehicleCatalog.RegisterReader( Ident, ReadVehicleDefinition );
			DeviceCatalog.RegisterReader( Ident, ReadDevices );
			_vehicles.Register( context, Ident, Profile.Vehicles, unlisted: new( Profile.UnlistedVehicles, StringComparer.OrdinalIgnoreCase ) );
		}
		if ( Profile.Pending != Gen3Parts.None )
			Log.Info( $"{Title}: no readers yet for {Profile.Pending}; every map skips those parts until they land" );
		ShowInSpawnMenus( models.Paths );
		IsMounted = true;
		return Task.CompletedTask;
	}

	// Use the same maps as game.json. The prefab preview comes from the weapon's own hlmt.
	void RegisterSandboxWeapons( MountContext context, CacheFile cache, HashSet<string> registered )
	{
		foreach ( var entry in Profile.Weapons )
		{
			if ( registered.Contains( entry.Tag ) )
				continue;

			var tag = cache.FindTag( SandboxWeapons.CachePath( entry.Tag ), "weap" );
			if ( tag is null || !TagExport.CanExport( tag ) || new ObjectTag( tag ).Model is not { Address: not 0, Path.Length: > 0 } model
				|| new ModelTag( model ).RenderModel is not { } renderModel
				|| !RenderGeometry.IsRenderModelLive( renderModel ) )
				continue;

			ResourceLoader<BaseGameMount> icon = WeaponGlyph.Find( tag ) is { } glyph
				? new WeaponIconLoader( cache.FilePath, glyph )
				: Game.Offsets.HudInterface.ReachHud && WeaponGlyph.FindReachCodePoint( tag ) is { } codePoint
					? new ReachWeaponIconLoader( codePoint ) : null;
			SandboxWeapons.Register<Gen3Weapon>( context, entry, ModelPath( model.Path ), icon, setup: weapon => weapon.GameIdent = Ident );
			registered.Add( entry.Tag );
		}
	}

	// Records the first non-sandbox map holding a listed weapon with live geometry (e.g. Reach's machinegun_turret_jorge).
	void FindFallbackWeapons( CacheFile cache, HashSet<string> registered, Dictionary<string, string> fallbacks )
	{
		foreach ( var entry in Profile.Weapons )
		{
			if ( registered.Contains( entry.Tag ) || fallbacks.ContainsKey( entry.Tag ) )
				continue;

			var tag = cache.FindTag( SandboxWeapons.CachePath( entry.Tag ), "weap" );
			if ( tag is null || !TagExport.CanExport( tag ) || new ObjectTag( tag ).Model is not { Address: not 0, Path.Length: > 0 } model
				|| new ModelTag( model ).RenderModel is not { } renderModel
				|| !RenderGeometry.IsRenderModelLive( renderModel ) )
				continue;

			fallbacks[entry.Tag] = cache.FilePath;
		}
	}

	// Registers listed weapons absent from sandbox source maps so sandbox sources keep priority for everything they hold.
	void CollectFallbackWeapons( MountContext context, FirstPersonViews firstPerson, HashSet<string> registered, Dictionary<string, string> fallbacks )
	{
		var maps = Profile.Weapons
			.Where( e => !registered.Contains( e.Tag ) && fallbacks.ContainsKey( e.Tag ) )
			.Select( e => fallbacks[e.Tag] )
			.Distinct( StringComparer.OrdinalIgnoreCase );
		foreach ( var mapPath in maps )
		{
			try
			{
				var cache = GetCache( mapPath );
				firstPerson.Collect( cache );
				RegisterSandboxWeapons( context, cache, registered );
				Combat.Collect( cache );
			}
			catch ( Exception e )
			{
				Log.Warning( e, $"Couldn't read fallback weapon data from {mapPath}: {e.Message}" );
			}
		}
	}

	// A listed vehicle no sandbox source holds (ODST's Shade) takes its weapons, projectiles and HUDs from the map that supplies it; the sandbox sources' copies stay first.
	void CollectVehicleCombat()
	{
		var maps = Profile.Vehicles.Select( v => _vehicles.Find( v.Tag ) ).Where( s => s is { Preferred: false } ).Select( s => s.MapPath ).Distinct( StringComparer.OrdinalIgnoreCase );
		foreach ( var mapPath in maps )
		{
			try
			{
				Combat.Collect( GetCache( mapPath ) );
			}
			catch ( Exception e )
			{
				Log.Warning( e, $"Couldn't read vehicle combat data from {mapPath}: {e.Message}" );
			}
		}
	}

	// Include child turrets in the index even when they have no standalone prefab. The sandbox source maps' copies win.
	void FindVehicles( CacheFile cache, bool preferred )
	{
		if ( cache.Type is not (CacheType.Multiplayer or CacheType.Campaign) ) return;
		foreach ( var tag in cache.TagsOf( "vehi" ) )
		{
			if ( tag.Address == 0 || string.IsNullOrEmpty( tag.Path ) ) continue;
			var preview = new ObjectTag( tag ).Model is { Address: not 0, Path.Length: > 0 } model ? ModelPath( model.Path ) : null;
			_vehicles.Add( tag.Path, cache.FilePath, tag.Id, preview, preferred );
		}
	}

	// A map's doors, switches, elevators and bridges (DeviceCatalog).
	global::Blam.DeviceMapData ReadDevices( string mapName )
	{
		if ( !IsActive || IsClosed )
			return null;

		try
		{
			return Read( () => GetMap( mapName ) is { } cache ? global::Blam.Gen3.DeviceReader.Read( cache ) : null );
		}
		catch ( Exception e )
		{
			Logger.Warning( e, $"DeviceCatalog: couldn't read {Game.Title} devices for {mapName}: {e.Message}" );
			return null;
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
			return global::Blam.Gen3.VehicleReader.Read( tag, variant );
		} );
	}

	// The game's third-person player model (hlmt) from matg player representation, or null.
	internal string BodyModelPath( bool elite = false ) => elite && _eliteBodyModel is not null ? _eliteBodyModel : _bodyModel;

	static string HlmtPath( TagEntry tag ) => tag is { Address: not 0, Path.Length: > 0 } ? $"{ResourcePath( tag.Path )}.hlmt" : null;

	// The resource path of an object model (an hlmt's path).
	internal string ModelPath( string tagPath ) => $"mount://{Ident}/{ResourcePath( tagPath )}.vmdl";

	internal string TexturePath( string tagPath, int index = 0 ) => $"mount://{Ident}/{TextureName( tagPath, index )}.vtex";

	// A sound tag's event (Gen3Sounds).
	internal string SoundPath( string tagPath ) => $"mount://{Ident}/{ResourcePath( tagPath )}.sound";

	// An effect tag's prefab (Gen3Effects).
	internal string EffectPrefabPath( string tagPath, bool looping ) => $"mount://{Ident}/{Gen3Effects.PrefabName( tagPath, looping )}";

	// The name of something built in code for a map, <ident>/<name>, so games don't share it.
	internal string BuiltName( string name ) => $"{Ident}/{name}";

	// An opened cache file, kept open (memory-mapped) for loaders.
	internal CacheFile GetCache( string mapPath ) => _caches.Get( mapPath, path => CacheFile.Open( path, Game, _store ) );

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
		FirstPerson = null;
		_models = null;
		_bodyModel = null;
		_eliteBodyModel = null;
		lock ( _skeletons )
			_skeletons.Clear();
		lock ( _terminals )
			_terminals.Clear();
		ExplosiveBarrelCatalog.Clear( Ident );
		DestructiblePropCatalog.Clear( Ident );
		DeviceCatalog.Clear( Ident );
		Sounds.Shutdown();
		Materials.Clear();
		Particles.Clear(); // h3-effects
		Effects.Clear();
		ForgetSceneModels();
	}

	protected override void CloseFiles()
	{
		_caches.Close();
		_vehicles = null;
		_iconFont = null;
		_iconFontLoaded = false;
		_store.Dispose();
	}
}
