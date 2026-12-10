using Blam.Halo3;

namespace Sandbox.Mounting.Blam.Halo3;

// Halo 3, from halo3/maps in MCC.
public sealed class Halo3Mount : MccMount<Halo3Mount>
{
	public override string Ident => "halo3";
	public override string Title => "Halo 3";
	protected override string GameFolder => "halo3";

	readonly CacheFiles<CacheFile> _caches;

	public Halo3Mount() => _caches = new( this );

	internal string MapsDirectory => System.IO.Path.Combine( GameDirectory, "maps" );
	internal string FmodDirectory => System.IO.Path.Combine( GameDirectory, "fmod", "pc" );
	protected override Task MountGame( MountContext context )
	{
		ResourceFiles.Open();

		if ( !System.IO.Directory.Exists( MapsDirectory ) )
		{
			Log.Warning( $"Couldn't find {MapsDirectory}" );
			return Task.CompletedTask;
		}

		// Every map holds all its own tags; the first map with a tag provides it.
		var registered = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		Halo3Surfaces.Clear();
		var models = new Halo3Models();
		var animationData = new Halo3AnimationData();
		var tagData = new TagDataResources();
		foreach ( var mapPath in System.IO.Directory.EnumerateFiles( MapsDirectory, "*.map" ).Order() )
		{
			try
			{
				var cache = GetCache( mapPath );
				if ( !cache.HasTags )
					continue;

				Halo3Textures.Register( context, cache, registered );
				models.Find( cache );
				animationData.Collect( cache );
				tagData.Collect( cache );
				Halo3Sounds.Register( context, cache, registered );
				Halo3Surfaces.Register( context, cache, registered );
				Halo3Effects.Register( context, cache, registered ); // h3-effects
				context.Add( ResourceType.Scene, $"maps/{cache.Name}", new ScenarioSceneLoader( mapPath ) );
				context.Add( ResourceType.Scene, ScenarioObjectsBuilder.SkyScenePath( cache ), new ScenarioSceneLoader( mapPath, sky: true ) );
			}
			catch ( Exception e )
			{
				Log.Warning( e, $"Skipping {mapPath}: {e.Message}" );
			}
		}

		models.Register( context );
		animationData.Register( context );
		tagData.Register( context );
		ShowInSpawnMenus( models.Paths );
		HideSkyScenes();
		IsMounted = true;
		return Task.CompletedTask;
	}

	// Sky scenes are sub-scenes for Skybox3D; mark them DeveloperOnly so map pickers only list the playable maps.
	void HideSkyScenes()
	{
		var prefix = $"mount://{Ident}/skies/";
		var registered = Directory.Get( Ident ) ?? this;
		foreach ( var scene in registered.GetAll( ResourceType.Scene ) )
		{
			if ( scene.Path.StartsWith( prefix, StringComparison.OrdinalIgnoreCase ) )
				scene.Flags |= ResourceFlags.DeveloperOnly;
		}
	}

	// The resource path of an object model (an hlmt's path).
	internal static string ModelPath( string tagPath ) => $"mount://halo3/{ResourcePath( tagPath )}.vmdl";

	internal static string TexturePath( string tagPath, int index = 0 ) => $"mount://halo3/{TextureName( tagPath, index )}.vtex";

	// An opened cache file, kept open (memory-mapped) for loaders.
	internal CacheFile GetCache( string mapPath ) => _caches.Get( mapPath, CacheFile.Open );

	internal CacheFile GetMap( string name )
	{
		var path = System.IO.Path.Combine( MapsDirectory, $"{name}.map" );
		return File.Exists( path ) ? GetCache( path ) : null;
	}

	protected override void ShutdownGame()
	{
		Halo3Sounds.Shutdown();
		Halo3Materials.Clear();
		Halo3Effects.Shutdown(); // h3-effects
		ScenarioSceneLoader.ForgetModels();
	}

	protected override void CloseFiles()
	{
		_caches.Close();
		ResourceFiles.Close();
	}
}
