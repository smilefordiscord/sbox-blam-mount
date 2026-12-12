using System.Threading;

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

	// The code-built models and probe volume textures of this scene, kept alive while its SceneFile registration lives.
	protected List<Model> Models { get; private set; } = new();
	readonly HashSet<Texture> _probeTextures = new();

	// Starts a fresh model list for this scene build, releasing any earlier build's models first.
	protected void KeepModels()
	{
		OnSceneUnloaded();
		Models = new List<Model>();
		lock ( Loaded )
			Loaded.Add( this );
	}

	// Releases this scene's code-built models and probe textures once its SceneFile registration is destroyed or fails to build.
	protected override void OnSceneUnloaded()
	{
		Models = new List<Model>();
		if ( _probeTextures.Count > 0 )
		{
			if ( ThreadSafe.IsMainThread && !LiveScenes.Any( scene => scene.IsValid() && scene.GetComponentsInChildren<LightProbeVolume>( true ).Any( UsesProbeTexture ) ) )
			{
				foreach ( var texture in _probeTextures )
					texture.Dispose();
			}
			_probeTextures.Clear();
		}
		lock ( Loaded )
			Loaded.Remove( this );
	}

	bool UsesProbeTexture( LightProbeVolume volume ) =>
		_probeTextures.Contains( volume.Texture ) || _probeTextures.Contains( volume.IndicesTexture ) || _probeTextures.Contains( volume.ScalarsTexture );

	// A background light probe grid build and its cancellation source.
	protected sealed class ProbeBuild( Task<LightProbeGrid.Prepared> task, CancellationTokenSource cancel )
	{
		int _done;
		internal Task<LightProbeGrid.Prepared> Task => task;
		internal CancellationTokenSource CancelSource => cancel;
		internal bool Claim() => Interlocked.Exchange( ref _done, 1 ) == 0;
	}

	// Starts light probe CPU sampling on a worker under the mount's read guard so shutdown waits for it.
	protected ProbeBuild StartProbes( Func<CancellationToken, LightProbeGrid.Prepared> prepare )
	{
		if ( Application.IsHeadless || Host is not { } host )
			return null;
		var cancel = new CancellationTokenSource();
		var token = cancel.Token;
		var task = Task.Run( () => host.Read( () => prepare( token ) ), token );
		return new ProbeBuild( task, cancel );
	}

	// Waits for the background probe build, uploads its volume textures on the main thread, and keeps them alive for this scene.
	protected void AddProbes( ProbeBuild build, string objectName, string texturePrefix, string mapName )
	{
		if ( build is null || !build.Claim() )
			return;
		LightProbeGrid.Prepared prepared;
		try
		{
			prepared = build.Task.GetAwaiter().GetResult();
		}
		catch ( OperationCanceledException )
		{
			if ( Host?.IsClosed == true )
				throw;
			return;
		}
		catch ( Exception e )
		{
			if ( Host?.IsClosed == true )
				throw;
			Host?.Logger.Warning( e, $"{mapName}: couldn't build the light probes: {e.Message}" );
			return;
		}
		finally
		{
			build.CancelSource.Dispose();
		}

		if ( LightProbeGrid.Upload( prepared, objectName, texturePrefix, message => Host?.Logger.Info( $"{mapName}: {message}" ) ) is { } textures )
		{
			foreach ( var texture in textures )
				_probeTextures.Add( texture );
		}
	}

	// Cancels an in-flight probe build on scene failure and disposes its cancellation source once the worker exits.
	protected static void CancelProbes( ProbeBuild build )
	{
		if ( build is null || !build.Claim() )
			return;
		build.CancelSource.Cancel();
		_ = build.Task.ContinueWith( static ( task, state ) =>
		{
			_ = task.Exception;
			((CancellationTokenSource)state).Dispose();
		}, build.CancelSource, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default );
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

	// Neutralises s&box's default post-processing (Sandbox's AgX tonemapping, auto exposure, bloom and vignette on its system camera, and the editor camera's auto exposure):
	// Halo's shaders and post passes already output finished display-referred linear sRGB, and Sandbox's DefaultTonemapping disables its own Tonemapping whenever an infinite PostProcessVolume provides one.
	// Priority 0 stays below Sandbox's local post-processing menu (Priority = int.MaxValue), so player-toggled effects still work.
	protected static void AddPostProcessing()
	{
		var go = new GameObject( false, "post processing" );
		var volume = go.AddComponent<PostProcessVolume>();
		volume.SceneVolume = new Sandbox.Volumes.SceneVolume { Type = Sandbox.Volumes.SceneVolume.VolumeTypes.Infinite };
		volume.Priority = 0;
		volume.BlendWeight = 1f;
		volume.BlendDistance = 0f;

		var tonemapping = go.AddComponent<Tonemapping>();
		tonemapping.Mode = Tonemapping.TonemappingMode.Linear;
		tonemapping.AutoExposureEnabled = false;
		tonemapping.MinimumExposure = 1f;
		tonemapping.MaximumExposure = 1f;
		tonemapping.ExposureCompensation = 0f;

		var bloom = go.AddComponent<Bloom>();
		bloom.Strength = 0f;

		var vignette = go.AddComponent<Vignette>();
		vignette.Intensity = 0f;

		go.Enabled = true;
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
