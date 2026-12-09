using System.Threading;

namespace Sandbox.Mounting.Blam;

/// <summary>
/// Base for a game inside Halo: The Master Chief Collection. MCC is a single Steam app, and each
/// game lives in its own folder inside it, so each game is its own mount.
/// </summary>
public abstract class MccMount : BaseGameMount
{
	public const long MccAppId = 976730;

	// s&box units per Halo world unit (WorldUnits), the same for every game so levels match a player of the same size.
	public const float WorldScale = global::Blam.WorldUnits.SboxScale;

	public override long? SteamAppId => MccAppId;

	/// <summary>
	/// The game's folder inside the MCC install, e.g. <c>halo1</c>.
	/// </summary>
	protected abstract string GameFolder { get; }

	/// <summary>
	/// Full path to <see cref="GameFolder"/>, set when MCC and this game are installed.
	/// </summary>
	protected string GameDirectory { get; private set; }

	// The mount's logger, for loaders to report problems with.
	internal Sandbox.Diagnostics.Logger Logger => Log;

	protected override void Initialize( InitializeContext context )
	{
		EngineInternals.Report( Log );

		if ( !context.IsAppInstalled( MccAppId ) )
			return;

		var mccDirectory = InstallPath( context.GetFileSystem( MccAppId ) );
		if ( string.IsNullOrEmpty( mccDirectory ) )
			return;

		// MCC lets each game be uninstalled separately.
		var gameDirectory = System.IO.Path.Combine( mccDirectory, GameFolder );
		if ( !System.IO.Directory.Exists( gameDirectory ) )
			return;

		GameDirectory = gameDirectory;
		IsInstalled = true;
	}

	int _readers;
	int _closed;

	// Set from the start of a shutdown, after which loads and cache opens throw instead of reading files that are about to close.
	internal bool IsClosed => Volatile.Read( ref _closed ) != 0;

	// Every mount's scene features are watched from here until it shuts down (see SceneWatcher).
	protected sealed override Task Mount( MountContext context )
	{
		Volatile.Write( ref _closed, 0 );
		SetCurrent( true );
		SceneWatcher.Hold( this );
		return MountGame( context );
	}

	protected abstract Task MountGame( MountContext context );

	// Makes this the mounted instance of its game, or stops being it.
	private protected abstract void SetCurrent( bool current );

	// Runs a read of the game's files (a resource load); shutdown waits for these before closing the files.
	internal T Read<T>( Func<T> read )
	{
		Interlocked.Increment( ref _readers );
		try
		{
			ThrowIfClosed();
			return read();
		}
		finally
		{
			Interlocked.Decrement( ref _readers );
		}
	}

	internal void ThrowIfClosed()
	{
		if ( IsClosed )
			throw new ObjectDisposedException( GetType().Name );
	}

	// Stops the scene features and the game's own upkeep first, then waits for loads still reading the files before closing them: a load reading unmapped memory would crash, so after 10 s the files are leaked instead.
	protected sealed override void Shutdown()
	{
		Interlocked.Exchange( ref _closed, 1 );
		SceneWatcher.Release( this );
		ShutdownGame();

		var readersDone = SpinWait.SpinUntil( () => Volatile.Read( ref _readers ) == 0, 10_000 );

		// Loaders reach the mount through Current, so it goes only once they're done or given up on.
		SetCurrent( false );

		if ( !readersDone )
		{
			Log.Warning( $"{Title} loads were still reading the maps at shutdown; their files stay open" );
			return;
		}

		CloseFiles();
	}

	// Stops what the game runs (effect libraries, sounds, scene caches) without closing its files.
	protected abstract void ShutdownGame();

	// Closes the game's files once nothing reads them.
	protected abstract void CloseFiles();

	// Tag paths use backslashes, e.g. levels\test\bloodgulch\bitmaps\grass.
	internal static string ResourcePath( string tagPath ) => tagPath.Replace( '\\', '/' );

	// The resource name of one bitmap in a bitmap tag: sprite sheets, animated textures and lightmaps hold several, and the ones after the first get an index suffix.
	internal static string TextureName( string tagPath, int index ) =>
		index == 0 ? ResourcePath( tagPath ) : $"{ResourcePath( tagPath )}_{index}";

	// The resource name of one frame of a bitmap tag's sequence, <tag path>/<sequence>_<frame>: a sprite sequence's frame is its sprite cropped to its own texture, another's its bitmap (first bitmap + frame).
	// The tag path becomes a folder, so these can't collide with whole bitmap names, and games compute them from what HUD tags store.
	internal static string FrameTextureName( string tagPath, int sequence, int frame ) => $"{ResourcePath( tagPath )}/{sequence}_{frame}";

	// Mounts get their game as a read-only file system without its path, but the map readers open its files on disk, so the path is read from the folder under it.
	static string InstallPath( BaseFileSystem files )
	{
		if ( files is null )
			return null;

		var path = files.GetFullPath( "/" );
		if ( !string.IsNullOrEmpty( path ) )
			return path;

		return EngineInternals.InnerFileSystem( files )?.ConvertPathToInternal( Zio.UPath.Root );
	}

	// Leaves only these models (resource names) in spawn menus, which list every model that isn't DeveloperOnly; the variants games use (camouflaged, first person, in parts) stay in the asset browser.
	protected void ShowInSpawnMenus( IEnumerable<string> models )
	{
		var shown = models.Select( x => $"mount://{Ident}/{x.Replace( '\\', '/' ).Trim( '/' )}" ).Select( x => x.EndsWith( ".vmdl" ) ? x : $"{x}.vmdl" ).ToHashSet( StringComparer.OrdinalIgnoreCase );
		// Resources register with the mount the engine knows, the dev loader's when this build runs under it.
		var registered = Directory.Get( Ident ) ?? this;
		foreach ( var model in registered.GetAll( ResourceType.Model ) )
		{
			if ( !shown.Contains( model.Path ) )
				model.Flags |= ResourceFlags.DeveloperOnly;
		}
	}
}

// A game's mount, which its loaders reach through Current: ResourceLoader.Host is the development reload stub during development.
public abstract class MccMount<TSelf> : MccMount where TSelf : MccMount<TSelf>
{
	// The mounted instance, set from mounting until its loads are done at shutdown.
	internal static TSelf Current { get; private set; }

	private protected sealed override void SetCurrent( bool current )
	{
		if ( current )
			Current = (TSelf)this;
		else if ( Current == this )
			Current = null;
	}
}

// A mount's open files by path, each opened once on first use and kept until the mount closes; a failed open is forgotten so the next use tries again.
sealed class CacheFiles<T>( MccMount mount ) where T : class, IDisposable
{
	readonly Dictionary<string, Lazy<T>> _files = new( StringComparer.OrdinalIgnoreCase );

	public T Get( string path, Func<string, T> open )
	{
		mount.ThrowIfClosed();

		Lazy<T> file;
		lock ( _files )
		{
			if ( !_files.TryGetValue( path, out file ) )
				_files[path] = file = new Lazy<T>( () => open( path ) );
		}

		try
		{
			return file.Value;
		}
		catch
		{
			lock ( _files )
			{
				if ( _files.TryGetValue( path, out var current ) && current == file )
					_files.Remove( path );
			}
			throw;
		}
	}

	public void Close()
	{
		lock ( _files )
		{
			foreach ( var file in _files.Values.Where( f => f.IsValueCreated ) )
				file.Value.Dispose();
			_files.Clear();
		}
	}
}

// Base for every mount's resource loaders: Host is the mounted game, and each load counts as a read of its files, which shutdown waits for.
abstract class MccLoader<TMount> : ResourceLoader<BaseGameMount> where TMount : MccMount<TMount>
{
	public new TMount Host => MccMount<TMount>.Current;

	// Loaders building scene objects (models, prefabs) build on the main thread.
	protected virtual bool BuildsOnMainThread => false;

	protected override Task<object> LoadAsync()
	{
		// On the main thread, build right here: awaiting would make a blocking caller pump the main thread queue in the middle of whatever it's doing.
		if ( !BuildsOnMainThread || ThreadSafe.IsMainThread )
			return Task.FromResult( ReadLoad() );

		return LoadOnMainThread();
	}

	async Task<object> LoadOnMainThread()
	{
		await GameTask.MainThread();
		return ReadLoad();
	}

	object ReadLoad() => Host is { } host ? host.Read( Load ) : throw new ObjectDisposedException( typeof( TMount ).Name );
}
