using Blam.Halo3;
using Blam.Halo3.Tags;

namespace Sandbox.Mounting.Blam.Halo3;

// Builds the scene of a Halo 3 map: its structure BSPs (geometry, instances, collision), the scenario's objects and spawns, and the sky; or (sky) the map's sky scene, which its 3D skybox draws.
sealed class ScenarioSceneLoader( string mapPath, bool sky = false ) : MccSceneLoader<Halo3Mount>( mapPath, MccMaps.Halo3 )
{
	public override string Title => sky ? null : base.Title;

	protected override Texture GetThumbnail() => sky ? null : base.GetThumbnail();

	// A map's scene loads its sky scene first: the 3D skybox it builds (ScenarioObjectsBuilder.BuildSky) can only refer to a loaded scene file.
	protected override async Task<object> LoadAsync()
	{
		if ( !sky && Host.GetCache( MapPath ) is { } cache )
			await ResourceLibrary.LoadAsync<SceneFile>( $"mount://{Host.Ident}/{ScenarioObjectsBuilder.SkyScenePath( cache )}.scene" );
		return await base.LoadAsync();
	}

	protected override void BuildScene()
	{
		var cache = Host.GetCache( MapPath );
		if ( sky )
		{
			KeepModels();
			ScenarioObjectsBuilder.BuildSkyScene( Host, cache, Models );
			return;
		}

		KeepModels();
		var probes = StartProbes( cancel => Halo3ProbeVolume.Prepare( Host, cache, cancel ) );
		try
		{
			// Level geometry and collision (StructureBspBuilder.cs).
			StructureBspBuilder.Build( Host, cache, Models );

			// The scenario's decals laid onto the level (Halo3DecalBuilder.cs).
			Halo3DecalBuilder.Build( Host, cache, Models );

			// Objects, multiplayer spawns and objects, the sky (ScenarioObjectsBuilder.cs).
			ScenarioObjectsBuilder.Build( Host, cache, Models );

			// Static lens flares and light volumes of the placed objects and effect scenery (Halo3FlareBuilder.cs).
			Halo3FlareBuilder.Build( Host, cache, Models );

			// Sound scenery and cluster background sounds (LevelSounds.cs).
			LevelSounds.Build( Host, cache );

			// Effect scenery and objects' effects at rest (Halo3Effects.cs). h3-effects
			LevelEffects.Build( Host, cache, Models );

			// Screen effects + weather: bloom from the camera fx, weather by camera cluster (Halo3SceneUpkeep.cs).
			Halo3SceneUpkeep.Mark( cache );

			// Source 2 visibility for the level (see SourceVisibility), built the first time on this thread: it reads the BSPs' tag resources.
			AddVisibility( () => BuildVisibility( cache ), cache.Name );

			AddProbes( probes, Halo3ProbeVolume.ObjectName, $"halo3/{cache.Name}/light_probes", cache.Name );
		}
		catch
		{
			CancelProbes( probes );
			throw;
		}
	}

	string BuildVisibility( CacheFile cache )
	{
		var scenario = new ScenarioStructureBsps( cache );
		var references = scenario.SceneBsps.Where( b => b.Bsp is not null && b.Lightmap is not null ).ToList();
		return PackageVisibility( $"halo3_{cache.Name.ToLowerInvariant()}", references.Select( r => r.Index ), () =>
		{
			var bsps = references.Select( r =>
			{
				var tag = new StructureBspTag( r.Bsp );
				return new global::Blam.Halo3.WorldVisibility.Bsp( r.Index, tag, tag.LoadResources()?.Collision );
			} ).ToList();
			return (global::Blam.Halo3.WorldVisibility.Build( bsps, ZoneSetVisibility.Read( cache ), Halo3Mount.WorldScale, out var stats ), stats);
		} );
	}
}
