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
			// The engine turns a navmesh on for every mounted scene; nothing walks in the sky scene.
			Game.ActiveScene.NavMesh.IsEnabled = false;
			KeepModels();
			var skyPrewarm = StartModelPrewarm( ScenarioObjectsBuilder.CollectModelPaths( cache, sky: true ) );
			try
			{
				ScenarioObjectsBuilder.BuildSkyScene( Host, cache, Models );
			}
			finally
			{
				skyPrewarm?.Finish();
			}
			return;
		}

		var buildStart = System.Diagnostics.Stopwatch.GetTimestamp();
		KeepModels();
		var probes = StartProbes( cancel => Halo3ProbeVolume.Prepare( Host, cache, cancel ) );
		// Decode placed objects' models on workers while BSP geometry and decals build.
		var prewarm = StartModelPrewarm( ScenarioObjectsBuilder.CollectModelPaths( cache ) );
		try
		{
			// Level geometry and collision (StructureBspBuilder.cs).
			var lapStart = System.Diagnostics.Stopwatch.GetTimestamp();
			StructureBspBuilder.Build( Host, cache, Models );
			WaterVolumeTriggers.Build( Host, cache );
			var bspMs = System.Diagnostics.Stopwatch.GetElapsedTime( lapStart ).TotalMilliseconds;

			// The scenario's decals laid onto the level (Halo3DecalBuilder.cs).
			lapStart = System.Diagnostics.Stopwatch.GetTimestamp();
			Halo3DecalBuilder.Build( Host, cache, Models );
			var decalsMs = System.Diagnostics.Stopwatch.GetElapsedTime( lapStart ).TotalMilliseconds;

			// Objects, multiplayer spawns and objects, the sky (ScenarioObjectsBuilder.cs).
			lapStart = System.Diagnostics.Stopwatch.GetTimestamp();
			ScenarioObjectsBuilder.Build( Host, cache, Models );
			var objectsMs = System.Diagnostics.Stopwatch.GetElapsedTime( lapStart ).TotalMilliseconds;

			// Static lens flares and light volumes of the placed objects and effect scenery (Halo3FlareBuilder.cs).
			lapStart = System.Diagnostics.Stopwatch.GetTimestamp();
			Halo3FlareBuilder.Build( Host, cache, Models );
			var flaresMs = System.Diagnostics.Stopwatch.GetElapsedTime( lapStart ).TotalMilliseconds;

			// Sound scenery and cluster background sounds (LevelSounds.cs).
			lapStart = System.Diagnostics.Stopwatch.GetTimestamp();
			LevelSounds.Build( Host, cache );
			var soundsMs = System.Diagnostics.Stopwatch.GetElapsedTime( lapStart ).TotalMilliseconds;

			// Effect scenery and objects' effects at rest (Halo3Effects.cs). h3-effects
			lapStart = System.Diagnostics.Stopwatch.GetTimestamp();
			LevelEffects.Build( Host, cache, Models );
			var effectsMs = System.Diagnostics.Stopwatch.GetElapsedTime( lapStart ).TotalMilliseconds;

			// Screen effects + weather: bloom from the camera fx, weather by camera cluster (Halo3SceneUpkeep.cs).
			Halo3SceneUpkeep.Mark( cache );
			AddPostProcessing();

			// Source 2 visibility for the level (see SourceVisibility), built the first time on this thread: it reads the BSPs' tag resources.
			lapStart = System.Diagnostics.Stopwatch.GetTimestamp();
			AddVisibility( () => BuildVisibility( cache ), cache.Name );
			var visibilityMs = System.Diagnostics.Stopwatch.GetElapsedTime( lapStart ).TotalMilliseconds;

			lapStart = System.Diagnostics.Stopwatch.GetTimestamp();
			AddProbes( probes, Halo3ProbeVolume.ObjectName, $"halo3/{cache.Name}/light_probes", cache.Name );
			var probesMs = System.Diagnostics.Stopwatch.GetElapsedTime( lapStart ).TotalMilliseconds;

			var totalMs = System.Diagnostics.Stopwatch.GetElapsedTime( buildStart ).TotalMilliseconds;
			Host.Logger.Info( $"{cache.Name} scene built in {totalMs:0} ms: bsp {bspMs:0}, decals {decalsMs:0}, objects {objectsMs:0}, flares {flaresMs:0}, sounds {soundsMs:0}, effects {effectsMs:0}, visibility {visibilityMs:0}, probes {probesMs:0} ({FormatPrewarm( prewarm )})" );
		}
		catch
		{
			CancelProbes( probes );
			throw;
		}
		finally
		{
			prewarm?.Finish();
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
