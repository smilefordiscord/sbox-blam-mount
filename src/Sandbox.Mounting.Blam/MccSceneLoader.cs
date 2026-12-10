namespace Sandbox.Mounting.Blam;

// Base for every mount's map scene loaders: the map's name and picture from MCC's menus, the code-built models owned by each scene loader, the level's Source visibility and its player starts.
abstract class MccSceneLoader<TMount>( string mapPath, MccMaps maps ) : SceneLoader<BaseGameMount> where TMount : MccMount<TMount>
{
	public new TMount Host => MccMount<TMount>.Current;

	protected string MapPath => mapPath;

	public override string Title => maps.Title( mapPath );

	// MCC's own picture of the map, else the one s&box's mount_generatethumbs rendered (written to mounts/blam/Mounts/<ident>/thumbs/, which s&box itself only reads once compiled).
	protected override Texture GetThumbnail()
	{
		if ( maps.Picture( mapPath ) is { } picture )
			return picture;

		// s&box's working directory is its install folder.
		var path = System.IO.Path.Combine( Environment.CurrentDirectory, "mounts", "blam", "Mounts", base.Host.Ident, "thumbs", $"{RelativePath}.png" );
		if ( !File.Exists( path ) )
			return null;

		try
		{
			using var bitmap = Bitmap.CreateFromBytes( File.ReadAllBytes( path ) );
			return bitmap?.ToTexture();
		}
		catch ( Exception e )
		{
			Log.Warning( e, $"Couldn't load the thumbnail {path}: {e.Message}" );
			return null;
		}
	}

	// Loaders currently holding code-built models so mount shutdown can clear them all.
	static readonly HashSet<MccSceneLoader<TMount>> Loaded = new();

	// The code-built models of this scene, kept alive while its SceneFile registration lives.
	protected List<Model> Models { get; private set; } = new();

	// Starts a fresh model list for this scene build, releasing any earlier build's models first.
	protected void KeepModels()
	{
		OnSceneUnloaded();
		Models = new List<Model>();
		lock ( Loaded )
			Loaded.Add( this );
	}

	// Releases this scene's code-built models once its SceneFile registration is destroyed or fails to build.
	protected override void OnSceneUnloaded()
	{
		Models = new List<Model>();
		lock ( Loaded )
			Loaded.Remove( this );
	}

	// Lets go of every loader's kept models when the mount shuts down.
	internal static void ForgetModels()
	{
		MccSceneLoader<TMount>[] loaders;
		lock ( Loaded )
		{
			loaders = Loaded.ToArray();
			Loaded.Clear();
		}
		foreach ( var loader in loaders )
			loader.OnSceneUnloaded();
	}

	// The map path of the level's Source visibility (see SourceVisibility), built once per version of the map file and set of BSPs; null if it can't be built.
	protected string PackageVisibility( string name, IEnumerable<int> bsps, Func<(byte[] Visibility, string Stats)> build )
	{
		var file = new FileInfo( mapPath );
		var identity = $"{file.Length}|{file.LastWriteTimeUtc.Ticks}|{string.Join( ',', bsps )}";
		return SourceVisibility.Package( name, identity, build, Host.Logger );
	}

	// Names the level's visibility map for the scene, once its build (which may have run off the main thread) is done.
	protected void AddVisibility( Task<string> visibility, string mapName ) => AddVisibility( () => visibility.GetAwaiter().GetResult(), mapName );

	protected void AddVisibility( Func<string> visibility, string mapName )
	{
		try
		{
			SourceVisibility.AddMarker( visibility() );
		}
		catch ( Exception e )
		{
			Host.Logger.Warning( e, $"{mapName}: no Source visibility: {e.Message}" );
		}
	}
}

// Where players start in a level, for every mount.
static class LevelStarts
{
	// A spawn point at each player start, facing its yaw (radians).
	public static void AddPlayerStarts( IEnumerable<(System.Numerics.Vector3 Position, float Facing)> starts )
	{
		foreach ( var (position, facing) in starts )
		{
			var go = new GameObject( true, "player start" );
			go.WorldPosition = (Vector3)position * MccMount.WorldScale;
			go.WorldRotation = Rotation.FromYaw( facing.RadianToDegree() );
			go.AddComponent<SpawnPoint>();
		}
	}

	// s&box renders map thumbnails (mount_generatethumbs) from the object tagged map_preview, else from a spawn point, at floor level: this looks out from a player start at eye height instead.
	public static void AddMapPreview( System.Numerics.Vector3 position, float facing )
	{
		var go = new GameObject( true, "map preview" );
		go.WorldPosition = (Vector3)position * MccMount.WorldScale + Vector3.Up * 64;
		go.WorldRotation = Rotation.From( 10, facing.RadianToDegree(), 0 );
		go.Tags.Add( "map_preview" );
	}
}
