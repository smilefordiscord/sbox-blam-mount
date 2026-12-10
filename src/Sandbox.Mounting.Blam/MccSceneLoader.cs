namespace Sandbox.Mounting.Blam;

// Base for every mount's map scene loaders: the map's name and picture from MCC's menus, the models a build makes kept with the last scenes built, the level's Source visibility and its player starts.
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

	// Models built in code only exist while something holds on to them: the last two scenes built of a game keep theirs, so a map's models are let go once two others were built since.
	const int KeptScenes = 2;
	static readonly Queue<List<Model>> Kept = new();

	// The models of the scene being built.
	protected List<Model> Models { get; private set; } = new();

	// Starts a scene build's models, kept with the last scenes built.
	protected void KeepModels()
	{
		Models = new List<Model>();
		lock ( Kept )
		{
			Kept.Enqueue( Models );
			while ( Kept.Count > KeptScenes )
				Kept.Dequeue();
		}
	}

	// Keeps the models of a scene that belongs to another (a map's sky scene) with the last scene built.
	protected static void KeepWithLastScene( List<Model> models )
	{
		lock ( Kept )
		{
			if ( Kept.Count > 0 )
				Kept.Last().AddRange( models );
			else
				Kept.Enqueue( models );
		}
	}

	// Lets go of every kept model, when the mount shuts down.
	internal static void ForgetModels()
	{
		lock ( Kept )
			Kept.Clear();
	}

	// The map path of the level's Source visibility (see SourceVisibility), built once per version of the map file and set of BSPs; null if it can't be built.
	protected string PackageVisibility( string name, IEnumerable<int> bsps, Func<(byte[] Visibility, string Stats)> build )
	{
		var file = new FileInfo( mapPath );
		var identity = $"{file.Length}|{file.LastWriteTimeUtc.Ticks}|{string.Join( ',', bsps )}";
		return SourceVisibility.Package( name, identity, build, Host.Logger );
	}

	// Starts preparing the listed model paths on workers with bounded concurrency for this scene build.
	protected ModelPrewarm StartModelPrewarm( IEnumerable<string> paths ) =>
		Host is { } host ? ModelPrewarm.Start( host.RegisteredMount, paths ) : null;

	// Formats a prewarm summary for scene build timing logs.
	protected static string FormatPrewarm( ModelPrewarm prewarm ) =>
		prewarm is null ? "prewarmed 0 models" : $"prewarmed {prewarm.Prepared}/{prewarm.Queued} models in {prewarm.ElapsedMilliseconds:0} ms";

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
