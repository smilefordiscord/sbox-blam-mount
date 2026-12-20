using Sandbox.Internal;
using Blam.Visibility;

namespace Sandbox.Mounting.Blam;

// Gives mounted levels Source 2's network visibility: a map holding only a world_visibility.vvis built from Halo's clusters goes on a MapInstance, so a host sends each client only the networked objects its view can reach, as in a compiled Hammer map.
// The maps are written once per level under the mount folder's Assets/maps/halo/; s&box gives a mount's assets only to the menu, so that folder is mounted into a game's files before a map loads from it.
static class SourceVisibility
{
	// Bumped whenever what the maps hold changes, so old ones are built again.
	const int Version = 5;

	// The object a scene's map is named under (as its child's name).
	public const string MarkerName = "halo world visibility";
	public const string MarkerTag = "halo_world_visibility";

	static readonly object Gate = new();
	static BaseFileSystem _assets;

	// The Assets folder of the folder the engine loaded the mount from (mounts/blam/), made on first use; null without the hook.
	static BaseFileSystem Assets( BaseGameMount mount )
	{
		lock ( Gate )
		{
			if ( _assets is null && EngineInternals.MountFolder( mount ) is { } folder )
			{
				folder.CreateDirectory( "Assets/maps/halo" );
				_assets = folder.CreateSubSystem( "Assets" );
			}
			return _assets;
		}
	}

	// Makes the maps findable by maps/halo/<name>.vpk in the current context's files (a game's, which lack mount assets); false if they can't be.
	public static bool MountMaps()
	{
		BaseFileSystem assets;
		lock ( Gate )
			assets = _assets;
		return EngineInternals.MountFileSystem( FileSystem.Mounted, assets );
	}

	// The map path (maps/halo/<name>.vpk) of a level's visibility, building it first if this version of it isn't on disk yet; null if it can't be built.
	public static string Package( BaseGameMount mount, string name, string identity, Func<(byte[] Visibility, string Stats)> build, Sandbox.Diagnostics.Logger logger )
	{
		var folder = Assets( mount )?.GetFullPath( "maps/halo" );
		if ( folder is null )
			return null;

		var hash = Convert.ToHexString( System.Security.Cryptography.SHA1.HashData( System.Text.Encoding.UTF8.GetBytes( $"{Version}|{identity}" ) ) )[..8].ToLowerInvariant();
		var file = $"{name}_{hash}";
		var mapPath = $"maps/halo/{file}.vpk";
		var path = Path.Combine( folder, $"{file}.vpk" );
		if ( File.Exists( path ) )
			return mapPath;

		try
		{
			var watch = System.Diagnostics.Stopwatch.StartNew();
			var (visibility, stats) = build();
			if ( visibility is null )
				return null;

			System.IO.Directory.CreateDirectory( folder );
			var temporary = path + ".tmp";
			File.WriteAllBytes( temporary, WorldVisibilityPackage.Build( $"halo/{file}", visibility ) );
			File.Move( temporary, path, true );
			logger.Info( $"{name}: built Source visibility in {watch.ElapsedMilliseconds} ms ({stats})" );

			// Older versions of this level's map, and the per-BSP maps CE levels had before; one still open in a running scene stays until next time.
			foreach ( var old in System.IO.Directory.GetFiles( folder, $"{name}_*.vpk" ) )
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

	// Watching for game scenes with a marker and no loader yet; editor scenes never network, and every mount's levels have one.
	static readonly SceneFeature Feature = SceneFeature.Of<VisibilityMapLoader>( "halo world visibility map", null, scene => scene.FindAllWithTag( MarkerTag ).Any(), "Couldn't add Halo world visibility", editorScenes: false );

	static void Watch() => SceneWatcher.Watch( Feature );
}

// Puts the visibility map a scene's marker names on a MapInstance, the only place s&box's network culling (Scene.IsBBoxVisibleToConnection) reads map visibility from; gone with the marker.
sealed class VisibilityMapLoader : Component, IPreRenderSubscriber, IUpdateSubscriber
{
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
		if ( !SourceVisibility.MountMaps() )
		{
			log.Warning( $"Couldn't give this game the level's visibility {mapPath}" );
			return;
		}

		// MapInstance only loads a map itself together with its physics and map scene, which these maps don't have (a warning each), so the map is handed to it as the engine's own MapVisibilityTests do.
		SceneMap map = null;
		if ( EngineInternals.CanGiveMapToInstance )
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

		EngineInternals.GiveMapToInstance( _instance, map );
		_instance.Enabled = true;

		// What the engine read, so the log shows it took the map.
		log.Info( $"Halo network visibility: {mapPath}, {EngineInternals.ClusterCount( map )} clusters" );
	}
}
