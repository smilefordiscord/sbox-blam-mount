using System.Reflection;
using Blam.Visibility;
using Sandbox.Internal;

namespace Sandbox.Mounting.Blam;

// Gives mounted levels Source 2's network visibility: a map holding only a world_visibility.vvis built from Halo's clusters goes on a MapInstance, so a host sends each client only the networked objects its view can reach, as in a compiled Hammer map.
// The maps are written once per level under mounts/blam/Assets/maps/halo/, which the engine searches like any assets folder.
static class SourceVisibility
{
	// Bumped whenever what the maps hold changes, so old ones are built again.
	const int Version = 5;

	// The object a scene's map is named under (as its child's name).
	public const string MarkerName = "halo world visibility";
	public const string MarkerTag = "halo_world_visibility";

	static string Folder
	{
		get
		{
			var root = System.IO.Directory.Exists( "mounts/blam" ) ? "mounts/blam" : "mount/blam";
			return Path.Combine( Environment.CurrentDirectory, root, "Assets", "maps", "halo" );
		}
	}

	// The map path (maps/halo/<name>.vpk) of a level's visibility, building it first if this version of it isn't on disk yet; null if it can't be built.
	public static string Package( string name, string identity, Func<(byte[] Visibility, string Stats)> build, Sandbox.Diagnostics.Logger logger )
	{
		var hash = Convert.ToHexString( System.Security.Cryptography.SHA1.HashData( System.Text.Encoding.UTF8.GetBytes( $"{Version}|{identity}" ) ) )[..8].ToLowerInvariant();
		var file = $"{name}_{hash}";
		var mapPath = $"maps/halo/{file}.vpk";
		var path = Path.Combine( Folder, $"{file}.vpk" );
		if ( File.Exists( path ) )
			return mapPath;

		try
		{
			var watch = System.Diagnostics.Stopwatch.StartNew();
			var (visibility, stats) = build();
			if ( visibility is null )
				return null;

			System.IO.Directory.CreateDirectory( Folder );
			var temporary = path + ".tmp";
			File.WriteAllBytes( temporary, WorldVisibilityPackage.Build( $"halo/{file}", visibility ) );
			File.Move( temporary, path, true );
			logger.Info( $"{name}: built Source visibility in {watch.ElapsedMilliseconds} ms ({stats})" );

			// Older versions of this level's map, and the per-BSP maps CE levels had before; one still open in a running scene stays until next time.
			foreach ( var old in System.IO.Directory.GetFiles( Folder, $"{name}_*.vpk" ) )
			{
				var oldName = Path.GetFileNameWithoutExtension( old );
				var sameLevel = oldName.Length == file.Length || oldName.StartsWith( $"{name}_bsp", StringComparison.OrdinalIgnoreCase );
				if ( sameLevel && !string.Equals( old, path, StringComparison.OrdinalIgnoreCase ) )
				{
					try { File.Delete( old ); } catch ( IOException ) { } catch ( UnauthorizedAccessException ) { }
				}
			}
			return mapPath;
		}
		catch ( Exception e )
		{
			logger.Warning( e, $"{name}: couldn't build Source visibility: {e.Message}" );
			return null;
		}
	}

	// Names a scene's visibility map for the component that hands it to the engine; the whole level's, since every client sees from somewhere else.
	public static void AddMarker( string mapPath )
	{
		if ( mapPath is null )
			return;

		var marker = new GameObject( true, MarkerName );
		marker.Tags.Add( MarkerTag );
		new GameObject( marker, true, mapPath );
		Watch();
	}

	// Watching for scenes with a marker and no loader yet (see ClusterVisibility).

	static readonly object WatchLock = new();
	static System.Threading.Timer _watchTimer;
	static int _scanQueued;
	static readonly PropertyInfo AllScenesProperty = typeof( Scene ).GetProperty( "_all", BindingFlags.NonPublic | BindingFlags.Static );
	const string LoaderName = "halo world visibility map";

	static void Watch()
	{
		lock ( WatchLock )
			_watchTimer ??= new System.Threading.Timer( _ => QueueScan(), null, 0, 500 );
	}

	static void QueueScan()
	{
		if ( System.Threading.Interlocked.Exchange( ref _scanQueued, 1 ) == 1 )
			return;
		MainThread.Queue( Scan );
	}

	static void Scan()
	{
		_scanQueued = 0;
		try
		{
			var scenes = AllScenesProperty?.GetValue( null ) is System.Collections.IEnumerable all ? all.OfType<Scene>().ToList() : Scene.All.ToList();
			foreach ( var scene in scenes )
			{
				// Editor scenes never network.
				if ( !scene.IsValid() || scene.IsEditor || scene.Children.Any( g => g.Name == LoaderName ) || !scene.FindAllWithTag( MarkerTag ).Any() )
					continue;

				using ( scene.Push() )
				{
					var go = new GameObject( true, LoaderName );
					go.Flags |= GameObjectFlags.Hidden | GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;

					// As in ClusterVisibility: the game's type library doesn't know mount types.
					go.Flags |= GameObjectFlags.Deserializing;
					var loader = go.Components.Create<VisibilityMapLoader>( false );
					go.Flags &= ~GameObjectFlags.Deserializing;
					loader.Flags |= ComponentFlags.Hidden | ComponentFlags.NotSaved | ComponentFlags.NotNetworked;
					loader.Enabled = true;
				}
			}
		}
		catch ( Exception e )
		{
			GlobalGameNamespace.Log.Warning( e, $"Couldn't add Halo world visibility: {e.Message}" );
		}
	}
}

// Puts the visibility map a scene's marker names on a MapInstance, the only place s&box's network culling (Scene.IsBBoxVisibleToConnection) reads map visibility from; gone with the marker.
sealed class VisibilityMapLoader : Component, IPreRenderSubscriber, IUpdateSubscriber
{
	// MapInstance only loads a map itself together with its physics and map scene, which these maps don't have (a warning each), so the map is handed to it as the engine's own MapVisibilityTests do.
	static readonly FieldInfo LoadedMapField = typeof( MapInstance ).GetField( "loadedMap", BindingFlags.NonPublic | BindingFlags.Instance );
	static readonly PropertyInfo VisibilityProperty = typeof( SceneMap ).GetProperty( "Visibility", BindingFlags.NonPublic | BindingFlags.Instance );

	MapInstance _instance;
	string _loaded;
	RealTimeSince _checked;

	protected override void OnEnabled()
	{
		_checked = 1;
	}

	// IUpdateSubscriber and IPreRenderSubscriber are what get these called for a mount component; a dedicated server never renders.
	protected override void OnUpdate() => Refresh();

	protected override void OnPreRender() => Refresh();

	protected override void OnDisabled()
	{
		Attach( null );
		_loaded = null;
	}

	void Refresh()
	{
		if ( _checked < 0.5f )
			return;
		_checked = 0;

		var wanted = Scene.FindAllWithTag( SourceVisibility.MarkerTag ).FirstOrDefault( go => go.Name == SourceVisibility.MarkerName )?.Children.FirstOrDefault()?.Name;
		if ( wanted == _loaded )
			return;

		_loaded = wanted;
		Attach( wanted );
	}

	void Attach( string mapPath )
	{
		// Unloading the old instance deletes its map.
		if ( _instance.IsValid() )
			_instance.Destroy();
		_instance = null;
		if ( mapPath is null )
			return;

		var log = GlobalGameNamespace.Log;
		SceneMap map = null;
		if ( LoadedMapField is not null )
		{
			map = new SceneMap( Scene.SceneWorld, mapPath );
			if ( !map.IsValid )
			{
				log.Warning( $"Couldn't load the level's visibility {mapPath}" );
				return;
			}
		}

		_instance = GameObject.Components.Create<MapInstance>( false );
		_instance.Flags |= ComponentFlags.Hidden | ComponentFlags.NotSaved | ComponentFlags.NotNetworked;
		if ( map is null )
		{
			// The engine changed: let MapInstance load it the long way.
			_instance.MapName = mapPath;
			_instance.Enabled = true;
			log.Info( $"Halo network visibility: {mapPath} (loading through MapInstance)" );
			return;
		}

		LoadedMapField.SetValue( _instance, map );
		_instance.Enabled = true;

		// What the engine read, so the log shows it took the map; four of its clusters are its own (everywhere, outside, sky, sun).
		var clusters = "?";
		try
		{
			if ( VisibilityProperty?.GetValue( map ) is { } visibility && visibility.GetType().GetProperty( "ClusterCount" )?.GetValue( visibility ) is int count )
				clusters = (count - 4).ToString();
			else if ( VisibilityProperty is not null )
				clusters = "no";
		}
		catch ( TargetInvocationException )
		{
		}
		log.Info( $"Halo network visibility: {mapPath}, {clusters} clusters" );
	}
}
