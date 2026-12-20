using System.Collections.Concurrent;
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

	/// <summary>
	/// Root directory of the MCC install containing every installed game folder.
	/// </summary>
	internal string MccDirectory => string.IsNullOrEmpty( GameDirectory ) ? null : System.IO.Path.GetDirectoryName( GameDirectory );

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
		Interlocked.Increment( ref _generation );
		Volatile.Write( ref _closed, 0 );
		_mounted = false;
		SceneWatcher.Hold( this );
		MovingGeometry.Watch();
		var mounting = MountGame( context );
		if ( !mounting.IsCompleted )
			return ActivateAfter( mounting );
		if ( mounting.IsCompletedSuccessfully )
			Activate();
		return mounting;
	}

	async Task ActivateAfter( Task mounting )
	{
		await mounting;
		Activate();
	}

	// Runtime code finds the mount only once its index is complete, never half-built or failed.
	void Activate()
	{
		if ( _mounted && !IsClosed )
			Volatile.Write( ref _active, 1 );
	}

	protected abstract Task MountGame( MountContext context );

	bool _mounted;

	// The engine's IsMounted reads true for the whole of indexing, so MountGame's success is noted here too.
	public new bool IsMounted
	{
		get => base.IsMounted;
		protected set
		{
			base.IsMounted = value;
			_mounted = value;
		}
	}

	int _active;

	// True from a successful mount until its shutdown is over, the window in which the game's runtime code uses the mount.
	internal bool IsActive => Volatile.Read( ref _active ) != 0;

	// The active mount registered under ident, for runtime code that knows only which game it serves; null once shutdown starts, so loaders reach their mount through Host.
	internal static T Find<T>( string ident ) where T : MccMount => Directory.Get( ident ) is T { IsActive: true, IsClosed: false } mount ? mount : null;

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

	int _generation;

	// Which mounting of the game this is, so a texture stream made by an earlier one stops reading (BeginRead).
	internal int Generation => Volatile.Read( ref _generation );

	// Read for a scope rather than a delegate, for a texture's mip source, whose request can't be captured; ObjectDisposedException once that mounting has shut down.
	internal ReadScope BeginRead( int generation )
	{
		Interlocked.Increment( ref _readers );
		if ( IsClosed || generation != Generation )
		{
			Interlocked.Decrement( ref _readers );
			throw new ObjectDisposedException( GetType().Name );
		}
		return new ReadScope( this );
	}

	internal readonly struct ReadScope( MccMount mount ) : IDisposable
	{
		public void Dispose() => Interlocked.Decrement( ref mount._readers );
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
		try
		{
			SceneWatcher.Release( this );
			ShutdownGame();
		}
		catch ( Exception e )
		{
			Log.Warning( e, $"{Title}: couldn't stop everything at shutdown: {e.Message}" );
		}

		var readersDone = SpinWait.SpinUntil( () => Volatile.Read( ref _readers ) == 0, 10_000 );
		Volatile.Write( ref _active, 0 );

		if ( !readersDone )
		{
			Log.Warning( $"{Title} loads were still reading the maps at shutdown; their files stay open" );
			return;
		}

		CloseFiles();
	}

	// Scene loaders currently holding code-built models, so shutdown can let go of them all.
	readonly HashSet<ISceneModels> _sceneModels = new();

	// A loader that builds after shutdown started isn't kept, since ForgetSceneModels may already have run.
	internal void KeepSceneModels( ISceneModels loader )
	{
		lock ( _sceneModels )
		{
			if ( !IsClosed )
				_sceneModels.Add( loader );
		}
	}

	internal void DropSceneModels( ISceneModels loader )
	{
		lock ( _sceneModels )
			_sceneModels.Remove( loader );
	}

	// Lets go of every scene loader's kept models when the mount shuts down.
	protected void ForgetSceneModels()
	{
		ISceneModels[] loaders;
		lock ( _sceneModels )
		{
			loaders = _sceneModels.ToArray();
			_sceneModels.Clear();
		}
		foreach ( var loader in loaders )
			Release( loader );
	}

	void Release( ISceneModels loader )
	{
		try
		{
			loader.Release();
		}
		catch ( Exception e )
		{
			Log.Warning( e, $"{Title}: couldn't release a scene's models: {e.Message}" );
		}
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

	// The mount registered with the engine, where resource loaders live.
	internal BaseGameMount RegisteredMount => Directory.Get( Ident ) ?? this;

	// Looks up a registered loader by its full mount:// resource path.
	internal static ResourceLoader FindLoaderByPath( string path )
	{
		const string prefix = "mount://";
		if ( string.IsNullOrEmpty( path ) || !path.StartsWith( prefix, StringComparison.OrdinalIgnoreCase ) )
			return null;

		var slash = path.IndexOf( '/', prefix.Length );
		if ( slash <= prefix.Length )
			return null;

		return Directory.Get( path[prefix.Length..slash] )?.GetByPath( path );
	}

	// Prepares and loads a mounted model off the main thread when its loader supports it.
	internal static Task<object> LoadPreparedModelAsync( string path ) =>
		FindLoaderByPath( path ) is IPreparedLoader { CanPrepare: true } loader ? loader.LoadPreparedAsync() : Task.FromResult<object>( null );

	// Leaves only these models (resource names) in spawn menus, which list every model that isn't DeveloperOnly; the variants games use (camouflaged, first person, in parts) stay in the asset browser.
	protected void ShowInSpawnMenus( IEnumerable<string> models )
	{
		var shown = models.Select( x => $"mount://{Ident}/{x.Replace( '\\', '/' ).Trim( '/' )}" ).Select( x => x.EndsWith( ".vmdl" ) ? x : $"{x}.vmdl" ).ToHashSet( StringComparer.OrdinalIgnoreCase );
		foreach ( var model in RegisteredMount.GetAll( ResourceType.Model ) )
		{
			if ( !shown.Contains( model.Path ) )
				model.Flags |= ResourceFlags.DeveloperOnly;
		}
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

// Non-generic handle for loaders that can prepare data off the main thread.
internal interface IPreparedLoader
{
	bool CanPrepare { get; }
	bool IsBuilt { get; }
	Task<object> LoadPreparedAsync();
	Task<object> RunPrepareOnWorker();
	void ReleasePrepared( Task<object> pending );
}

// Runs Prepare on workers with bounded concurrency for a batch of model (or texture) paths and releases unclaimed results when finished.
sealed class ModelPrewarm : IDisposable
{
	// Workers for a batch of models: half the cores, at least the 4 it always had and at most 8.
	public static readonly int MaxConcurrency = Math.Clamp( Environment.ProcessorCount / 2, 4, 8 );

	// Workers for a scene's textures, beside its models' (most are 2D images that only read their tags and stream their mips later).
	public static readonly int TextureConcurrency = Math.Max( 2, MaxConcurrency / 2 );

	readonly List<IPreparedLoader> _loaders;
	readonly CancellationTokenSource _cancel = new();
	readonly Task _workers;
	readonly ConcurrentBag<(IPreparedLoader Loader, Task<object> Task)> _started = new();
	readonly long _startStamp;
	long _endStamp;
	int _nextIndex = -1;
	int _prepared;
	int _finished;

	public int Queued => _loaders.Count;
	public int Prepared => Volatile.Read( ref _prepared );

	public double ElapsedMilliseconds
	{
		get
		{
			var end = Volatile.Read( ref _endStamp );
			return System.Diagnostics.Stopwatch.GetElapsedTime( _startStamp, end != 0 ? end : System.Diagnostics.Stopwatch.GetTimestamp() ).TotalMilliseconds;
		}
	}

	ModelPrewarm( List<IPreparedLoader> loaders, int maxConcurrency )
	{
		_loaders = loaders;
		_startStamp = System.Diagnostics.Stopwatch.GetTimestamp();

		var workerCount = Math.Min( Math.Max( 1, maxConcurrency ), loaders.Count );
		var tasks = new Task[workerCount];
		var token = _cancel.Token;
		for ( var i = 0; i < workerCount; i++ )
			tasks[i] = Task.Run( () => RunWorker( token ) );

		_workers = Task.WhenAll( tasks ).ContinueWith( static ( _, state ) =>
		{
			var self = (ModelPrewarm)state;
			Interlocked.CompareExchange( ref self._endStamp, System.Diagnostics.Stopwatch.GetTimestamp(), 0 );
		}, this, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default );
	}

	public static ModelPrewarm Start( BaseGameMount mount, IEnumerable<string> paths ) => Start( mount, paths, MaxConcurrency );

	public static ModelPrewarm Start( BaseGameMount mount, IEnumerable<string> paths, int maxConcurrency )
	{
		if ( mount is null || paths is null )
			return null;

		var loaders = new List<IPreparedLoader>();
		var seen = new HashSet<IPreparedLoader>( ReferenceEqualityComparer.Instance );
		foreach ( var path in paths )
		{
			if ( string.IsNullOrEmpty( path ) )
				continue;

			if ( mount.GetByPath( path ) is IPreparedLoader loader && loader.CanPrepare && !loader.IsBuilt && seen.Add( loader ) )
				loaders.Add( loader );
		}

		return loaders.Count == 0 ? null : new ModelPrewarm( loaders, maxConcurrency );
	}

	public static ModelPrewarm Start( IEnumerable<string> paths )
	{
		if ( paths is null )
			return null;

		var loaders = new List<IPreparedLoader>();
		var seen = new HashSet<IPreparedLoader>( ReferenceEqualityComparer.Instance );
		foreach ( var path in paths )
		{
			if ( MccMount.FindLoaderByPath( path ) is IPreparedLoader loader && loader.CanPrepare && !loader.IsBuilt && seen.Add( loader ) )
				loaders.Add( loader );
		}

		return loaders.Count == 0 ? null : new ModelPrewarm( loaders, MaxConcurrency );
	}

	void RunWorker( CancellationToken token )
	{
		while ( !token.IsCancellationRequested )
		{
			var index = Interlocked.Increment( ref _nextIndex );
			if ( index >= _loaders.Count )
				return;

			var loader = _loaders[index];
			var task = loader.RunPrepareOnWorker();
			if ( task is null )
				continue;

			_started.Add( (loader, task) );
			if ( task.IsCompletedSuccessfully )
				Interlocked.Increment( ref _prepared );
		}
	}

	// Stops queuing further models, observes any faulted tasks and releases unclaimed prepared payloads.
	public void Finish()
	{
		if ( Interlocked.Exchange( ref _finished, 1 ) != 0 )
			return;

		Interlocked.CompareExchange( ref _endStamp, System.Diagnostics.Stopwatch.GetTimestamp(), 0 );
		_cancel.Cancel();
		_ = _workers.ContinueWith( static ( task, state ) =>
		{
			_ = task.Exception;
			var self = (ModelPrewarm)state;
			while ( self._started.TryTake( out var entry ) )
			{
				_ = entry.Task.Exception;
				entry.Loader.ReleasePrepared( entry.Task );
			}

			self._cancel.Dispose();
		}, this, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default );
	}

	public void Dispose() => Finish();
}

// Base for every mount's resource loaders: Host is the mount that registered the loader (the engine sets it in MountContext.Add), and each load counts as a read of its files, which shutdown waits for.
abstract class MccLoader<TMount> : ResourceLoader<BaseGameMount>, IPreparedLoader where TMount : MccMount
{
	readonly object _prepareLock = new();
	Task<object> _prepared;
	volatile WeakReference<object> _built;
	int _building;
	int _shutdown;

	public new TMount Host => (TMount)base.Host;

	// Loaders building scene objects (models, prefabs) build on the main thread; a prepared loader whose Build is safe anywhere (textures) builds on the thread that loads it.
	protected virtual bool BuildsOnMainThread => PreparesOffMainThread;

	// True for loaders that decode off the main thread in Prepare and create engine objects on the main thread in Build.
	protected virtual bool PreparesOffMainThread => false;

	// Reads tags and decodes into plain data on any thread; returning null skips Build.
	protected virtual object Prepare() => null;

	// Creates the engine resource on the main thread from what Prepare returned.
	protected virtual object Build( object prepared ) => null;

	bool CanPrepare => PreparesOffMainThread && Volatile.Read( ref _shutdown ) == 0 && Host is { IsClosed: false };
	bool IsBuilt => _built?.TryGetTarget( out var cached ) == true && (cached is not IValid valid || valid.IsValid);

	bool IPreparedLoader.CanPrepare => CanPrepare;
	bool IPreparedLoader.IsBuilt => IsBuilt;

	// Prepares off the main thread before loading on the main thread, so async callers avoid stalling the main thread on tag reads and decoding.
	internal async Task<object> LoadPreparedAsync()
	{
		if ( Volatile.Read( ref _shutdown ) != 0 || Host is not { IsClosed: false } )
			return null;

		if ( !PreparesOffMainThread || IsBuilt )
			return await LoadResourceAsync();

		var pending = StartPrepare();
		try
		{
			if ( await pending.ConfigureAwait( false ) is null )
				return null;

			if ( Volatile.Read( ref _shutdown ) != 0 || Host is not { IsClosed: false } )
				return null;

			return await LoadResourceAsync();
		}
		finally
		{
			ClearPrepared( pending );
		}
	}

	Task<object> IPreparedLoader.LoadPreparedAsync() => LoadPreparedAsync();

	// Loads through the engine resource path for models so shutdown invalidation and OnMounted hooks run.
	async Task<object> LoadResourceAsync()
	{
		if ( !ThreadSafe.IsMainThread )
			await GameTask.MainThread();

		if ( Volatile.Read( ref _shutdown ) != 0 || Host is not { IsClosed: false } )
			return null;

		if ( Type == ResourceType.Model )
			return await Model.LoadAsync( Path );

		return await GetOrCreate();
	}

	protected override Task<object> LoadAsync()
	{
		if ( PreparesOffMainThread )
		{
			// On the main thread, build right here: awaiting would make a blocking caller pump the main thread queue in the middle of whatever it's doing.
			if ( ThreadSafe.IsMainThread )
			{
				Interlocked.Increment( ref _building );
				try
				{
					var pending = TakePrepared();
					var prepared = pending is not null ? pending.GetAwaiter().GetResult() : Read( Prepare );
					return Task.FromResult( prepared is null ? null : BuildAndRemember( prepared ) );
				}
				finally
				{
					Interlocked.Decrement( ref _building );
				}
			}

			return LoadPreparedOffMainThread();
		}

		// On the main thread, build right here: awaiting would make a blocking caller pump the main thread queue in the middle of whatever it's doing.
		if ( !BuildsOnMainThread || ThreadSafe.IsMainThread )
			return Task.FromResult( Read( Load ) );

		return LoadOnMainThread();
	}

	async Task<object> LoadOnMainThread()
	{
		await GameTask.MainThread();
		return Read( Load );
	}

	async Task<object> LoadPreparedOffMainThread()
	{
		var pending = TakePrepared();
		var prepared = pending is not null ? await pending.ConfigureAwait( false ) : Read( Prepare );
		if ( prepared is null )
			return null;

		if ( BuildsOnMainThread )
			await GameTask.MainThread();
		return BuildAndRemember( prepared );
	}

	Task<object> StartPrepare()
	{
		lock ( _prepareLock )
			return _prepared ??= Task.Run( () => Read( Prepare ) );
	}

	// Runs Prepare on the calling worker thread, publishing its task so a concurrent main-thread load joins it.
	Task<object> IPreparedLoader.RunPrepareOnWorker()
	{
		if ( !CanPrepare || IsBuilt || Volatile.Read( ref _building ) != 0 )
			return null;

		TaskCompletionSource<object> source;
		lock ( _prepareLock )
		{
			if ( _prepared is not null || Volatile.Read( ref _shutdown ) != 0 || Volatile.Read( ref _building ) != 0 || IsBuilt )
				return null;

			source = new TaskCompletionSource<object>( TaskCreationOptions.RunContinuationsAsynchronously );
			_prepared = source.Task;
		}

		try
		{
			source.TrySetResult( Read( Prepare ) );
		}
		catch ( Exception e )
		{
			source.TrySetException( e );
		}

		return source.Task;
	}

	void IPreparedLoader.ReleasePrepared( Task<object> pending ) => ClearPrepared( pending );

	Task<object> TakePrepared()
	{
		lock ( _prepareLock )
		{
			var pending = _prepared;
			_prepared = null;
			return pending;
		}
	}

	void ClearPrepared( Task<object> pending )
	{
		lock ( _prepareLock )
		{
			if ( ReferenceEquals( _prepared, pending ) )
				_prepared = null;
		}
	}

	object BuildAndRemember( object prepared )
	{
		var result = Read( () => Build( prepared ) );
		if ( result is not null )
			_built = new WeakReference<object>( result );
		return result;
	}

	T Read<T>( Func<T> read ) => Host is { } host ? host.Read( read ) : throw new ObjectDisposedException( typeof( TMount ).Name );

	protected override void Shutdown()
	{
		Volatile.Write( ref _shutdown, 1 );
		Task<object> pending;
		lock ( _prepareLock )
		{
			pending = _prepared;
			_prepared = null;
		}

		Observe( pending );
		_built = null;
	}

	static void Observe( Task task )
	{
		if ( task is null )
			return;

		if ( task.IsFaulted )
		{
			_ = task.Exception;
			return;
		}

		if ( !task.IsCompleted )
		{
			_ = task.ContinueWith( static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default );
		}
	}
}
