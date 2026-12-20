using System.Threading;
using Blam.Halo3;
using Blam.Halo3.Tags;

namespace Sandbox.Mounting.Blam.Halo3;

// Builds the scene of a Halo 3 map: its structure BSPs (geometry, instances, collision), the scenario's objects and spawns, and the sky; or (sky) the map's sky scene, which its 3D skybox draws.
sealed class ScenarioSceneLoader( string mapPath, MccMaps maps, bool sky = false ) : MccSceneLoader<Gen3Mount>( mapPath, maps )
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

		// Everything in a scene comes from the scenario; without a reader for this game's the scene stays empty.
		if ( !Host.Reads( Gen3Parts.Scenario ) )
		{
			if ( !sky )
				Host.Logger.Warning( $"{cache.Name}: no {Host.Title} scenario reader yet, so the scene stays empty" );
			return;
		}

		if ( sky )
		{
			// The engine turns a navmesh on for every mounted scene; nothing walks in the sky scene.
			Game.ActiveScene.NavMesh.IsEnabled = false;
			// The sky is a placed object.
			if ( !Host.Reads( Gen3Parts.Objects ) )
				return;
			KeepModels();
			var skyPrewarm = StartModelPrewarm( ScenarioObjectsBuilder.CollectModelPaths( Host, cache, sky: true ) );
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

		// Parts whose readers don't cover this game yet are left out (Gen3Profile.Pending).
		var bsp = Host.Reads( Gen3Parts.StructureBsp );
		var objects = Host.Reads( Gen3Parts.Objects );
		var effects = Host.Reads( Gen3Parts.Effects );
		if ( Host.Profile.Pending != Gen3Parts.None )
			Host.Logger.Info( $"{cache.Name}: skipping {Host.Profile.Pending & ~Gen3Parts.Shaders} (no {Host.Title} readers yet)" );
		var probes = bsp ? StartProbes( cancel => Halo3ProbeVolume.Prepare( Host, cache, cancel ) ) : null;

		// The scenario plan, read once for every builder that places objects (null if it can't be read: ScenarioObjectsBuilder.Build reports it).
		ScenarioPlan plan = null;
		try
		{
			plan = ScenarioObjectsBuilder.Plan( cache );
		}
		catch ( Exception )
		{
		}

		// Decode placed objects' models and the scene's textures on workers while BSP geometry and decals build.
		var prewarm = objects ? StartModelPrewarm( ScenarioObjectsBuilder.CollectModelPaths( Host, cache, plan: plan ) ) : null;
		var textures = bsp && Host.Reads( Gen3Parts.Shaders ) ? StartTexturePrewarm( cache, objects ? ScenarioObjectsBuilder.CollectRenderModels( plan ) : [] ) : Task.FromResult<ModelPrewarm>( null );

		// The level's and the decals' CPU work starts on workers now; their builds below make the materials, models and objects on this thread.
		var cancelPrepare = new CancellationTokenSource();
		StructureBspBuilder.Prepared level = null;
		Task<List<Halo3DecalBuilder.PreparedBsp>> decals = null;
		try
		{
			if ( bsp )
			{
				level = StructureBspBuilder.Start( Host, cache, plan, cancelPrepare.Token );
				decals = Halo3DecalBuilder.Start( Host, cache, cancelPrepare.Token );
			}

			// Level geometry and collision (StructureBspBuilder.cs).
			var lapStart = System.Diagnostics.Stopwatch.GetTimestamp();
			if ( bsp )
			{
				StructureBspBuilder.Build( Host, cache, Models, level );
				WaterVolumeTriggers.Build( Host, cache );
			}
			var bspMs = System.Diagnostics.Stopwatch.GetElapsedTime( lapStart ).TotalMilliseconds;

			// The scenario's decals laid onto the level (Halo3DecalBuilder.cs).
			lapStart = System.Diagnostics.Stopwatch.GetTimestamp();
			if ( bsp )
				Halo3DecalBuilder.Build( Host, cache, Models, decals );
			var decalsMs = System.Diagnostics.Stopwatch.GetElapsedTime( lapStart ).TotalMilliseconds;

			// Objects, multiplayer spawns and objects, the sky (ScenarioObjectsBuilder.cs).
			lapStart = System.Diagnostics.Stopwatch.GetTimestamp();
			if ( objects )
				ScenarioObjectsBuilder.Build( Host, cache, Models, plan );
			var objectsMs = System.Diagnostics.Stopwatch.GetElapsedTime( lapStart ).TotalMilliseconds;

			// Static lens flares and light volumes of the placed objects and effect scenery (Halo3FlareBuilder.cs).
			lapStart = System.Diagnostics.Stopwatch.GetTimestamp();
			if ( objects && effects )
				Halo3FlareBuilder.Build( Host, cache, Models );
			var flaresMs = System.Diagnostics.Stopwatch.GetElapsedTime( lapStart ).TotalMilliseconds;

			// Sound scenery and cluster background sounds (LevelSounds.cs), filtered to the scene's active BSPs.
			lapStart = System.Diagnostics.Stopwatch.GetTimestamp();
			LevelSounds.Build( Host, cache, new ScenarioStructureBsps( cache ).SceneBsps.Select( b => b.Index ).ToHashSet() );
			var soundsMs = System.Diagnostics.Stopwatch.GetElapsedTime( lapStart ).TotalMilliseconds;

			// Effect scenery and objects' effects at rest (Halo3Effects.cs). h3-effects
			lapStart = System.Diagnostics.Stopwatch.GetTimestamp();
			if ( effects )
				Host.Effects.Build( cache, Models );
			var effectsMs = System.Diagnostics.Stopwatch.GetElapsedTime( lapStart ).TotalMilliseconds;

			// Screen effects + weather: bloom from the camera fx, weather by camera cluster (Halo3SceneUpkeep.cs).
			if ( bsp )
				Halo3SceneUpkeep.Mark( cache );
			AddPostProcessing();

			// Source 2 visibility for the level (see SourceVisibility), built the first time on this thread: it reads the BSPs' tag resources.
			lapStart = System.Diagnostics.Stopwatch.GetTimestamp();
			if ( bsp )
				AddVisibility( () => BuildVisibility( cache ), cache.Name );
			var visibilityMs = System.Diagnostics.Stopwatch.GetElapsedTime( lapStart ).TotalMilliseconds;

			lapStart = System.Diagnostics.Stopwatch.GetTimestamp();
			if ( probes is not null )
				AddProbes( probes, Halo3ProbeVolume.ObjectName, Host.BuiltName( $"{cache.Name}/light_probes" ), cache.Name );
			var probesMs = System.Diagnostics.Stopwatch.GetElapsedTime( lapStart ).TotalMilliseconds;

			var totalMs = System.Diagnostics.Stopwatch.GetElapsedTime( buildStart ).TotalMilliseconds;
			var texturePrewarm = textures.IsCompletedSuccessfully ? textures.Result : null;
			var texturesPrewarmed = texturePrewarm is null ? "0 textures" : $"{texturePrewarm.Prepared}/{texturePrewarm.Queued} textures in {texturePrewarm.ElapsedMilliseconds:0} ms";
			Host.Logger.Info( $"{cache.Name} scene built in {totalMs:0} ms: bsp {bspMs:0}, decals {decalsMs:0}, objects {objectsMs:0}, flares {flaresMs:0}, sounds {soundsMs:0}, effects {effectsMs:0}, visibility {visibilityMs:0}, probes {probesMs:0} ({FormatPrewarm( prewarm )}, prewarmed {texturesPrewarmed})" );
		}
		catch
		{
			CancelProbes( probes );
			throw;
		}
		finally
		{
			// Whatever is still laid out for nothing stops at its next BSP; its result or failure is dropped.
			cancelPrepare.Cancel();
			level?.Observe();
			if ( decals is not null )
				_ = decals.ContinueWith( static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default );
			prewarm?.Finish();
			_ = textures.ContinueWith( static t =>
			{
				if ( t.IsCompletedSuccessfully )
					t.Result?.Finish();
				else
					_ = t.Exception;
			}, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default );
		}
	}

	// Collects and starts preparing the scene's textures on a worker (the collection reads tags too), alongside the model prewarm.
	Task<ModelPrewarm> StartTexturePrewarm( CacheFile cache, List<TagEntry> renderModels )
	{
		var host = Host;
		if ( host is null )
			return Task.FromResult<ModelPrewarm>( null );
		var mount = host.RegisteredMount;
		return Task.Run( () => host.Read( () => ModelPrewarm.Start( mount, ScenarioObjectsBuilder.CollectTexturePaths( host, cache, renderModels ), ModelPrewarm.TextureConcurrency ) ) );
	}

	string BuildVisibility( CacheFile cache )
	{
		var scenario = new ScenarioStructureBsps( cache );
		var references = scenario.SceneBsps.Where( b => b.Bsp is not null && b.Lightmap is not null ).ToList();
		return PackageVisibility( $"{Host.Ident}_{cache.Name.ToLowerInvariant()}", references.Select( r => r.Index ), () =>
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
