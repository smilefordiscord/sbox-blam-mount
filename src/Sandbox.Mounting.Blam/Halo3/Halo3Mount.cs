using Blam.Halo3;
using Blam.Halo3.TagData;
using Blam.Halo3.Tags;
using HaloWeapons;

namespace Sandbox.Mounting.Blam.Halo3;

// Halo 3, from halo3/maps in MCC.
public sealed class Halo3Mount : MccMount<Halo3Mount>
{
	public override string Ident => "halo3";
	public override string Title => "Halo 3";
	protected override string GameFolder => "halo3";

	readonly CacheFiles<CacheFile> _caches;
	internal Halo3CombatData Combat { get; private set; }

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
		var playerModels = new PlayerModels();
		var firstPerson = new FirstPersonViews();
		var sandboxWeapons = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		var animationData = new Halo3AnimationData();
		var tagData = new TagDataResources();
		Combat = new();
		foreach ( var mapPath in System.IO.Directory.EnumerateFiles( MapsDirectory, "*.map" ).Order() )
		{
			try
			{
				var cache = GetCache( mapPath );
				if ( !cache.HasTags )
					continue;

				Halo3Textures.Register( context, cache, registered );
				models.Find( cache );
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
			catch ( Exception e )
			{
				Log.Warning( e, $"Skipping {mapPath}: {e.Message}" );
			}
		}

		models.Register( context );
		playerModels.Register( context, Ident );
		firstPerson.Register( context );
		animationData.Register( context );
		tagData.Register( context );
		SandboxEquipment.RegisterHalo3( context );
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
				|| cache.Resources.Get( renderModel.Data.U32( RenderGeometry.RenderModelOffset + 0x7C ) ) is null )
				continue;

			var icon = WeaponGlyph.Find( tag ) is { } glyph ? new WeaponIconLoader( cache.FilePath, glyph ) : null;
			SandboxWeapons.Register<Halo3Weapon>( context, entry, ModelPath( model.Path ), icon );
			registered.Add( entry.Tag );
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
		Combat = null;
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
		ResourceFiles.Close();
	}
}
