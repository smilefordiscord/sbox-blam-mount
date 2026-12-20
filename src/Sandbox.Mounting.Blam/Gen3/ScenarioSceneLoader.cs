using System.Threading;
using Blam.Gen3;
using Blam.Gen3.Tags;

namespace Sandbox.Mounting.Blam.Gen3;

// Builds the scene of a Gen3 map: its structure BSPs (geometry, instances, collision), the scenario's objects and spawns, and the sky; or (sky) the map's sky scene, which its 3D skybox draws.
sealed class ScenarioSceneLoader( string mapPath, MccMaps maps, bool sky = false, ZoneSetScene zoneSet = null )
	: MccSceneLoader<Gen3Mount>( mapPath, maps, zoneSet?.SceneKey )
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

		var sceneKey = zoneSet?.SceneKey ?? cache.Name;
		var scenarioBsps = new ScenarioStructureBsps( cache );
		var resolvedZoneSet = zoneSet?.Resolve( scenarioBsps );
		if ( zoneSet is not null && resolvedZoneSet is null )
			Host.Logger.Warning( $"{sceneKey}: zone set '{zoneSet.ZoneSetName}' wasn't found in {cache.Name}; falling back to whole-map BSP mask" );
		var bspMask = scenarioBsps.BspMaskFor( zoneSet );
		var bspIndices = BspIndicesOf( bspMask );

		// Parts whose readers don't cover this game yet are left out (Gen3Profile.Pending).
		var bsp = Host.Reads( Gen3Parts.StructureBsp );
		var objects = Host.Reads( Gen3Parts.Objects );
		var effects = Host.Reads( Gen3Parts.Effects );
		if ( Host.Profile.Pending != Gen3Parts.None )
			Host.Logger.Info( $"{sceneKey}: skipping {Host.Profile.Pending & ~Gen3Parts.Shaders} (no {Host.Title} readers yet)" );
		var probes = bsp ? StartProbes( cancel => Gen3ProbeVolume.Prepare( Host, cache, cancel, zoneSet is not null ? bspMask : null ) ) : null;

		// The scenario plan, read once for every builder that places objects (null if it can't be read: ScenarioObjectsBuilder.Build reports it).
		ScenarioPlan plan = null;
		if ( objects )
		{
			try
			{
				plan = ScenarioObjectsBuilder.Plan( cache, (ushort)bspMask, zoneSet );
			}
			catch ( Exception )
			{
			}
		}

		// Decode placed objects' models and the scene's textures on workers while BSP geometry and decals build.
		var prewarm = objects ? StartModelPrewarm( ScenarioObjectsBuilder.CollectModelPaths( Host, cache, plan: plan ) ) : null;
		var textures = bsp && Host.Reads( Gen3Parts.Shaders ) ? StartTexturePrewarm( cache, objects ? ScenarioObjectsBuilder.CollectRenderModels( plan ) : [], bspMask ) : Task.FromResult<ModelPrewarm>( null );

		// The level's and the decals' CPU work starts on workers now; their builds below make the materials, models and objects on this thread.
		var cancelPrepare = new CancellationTokenSource();
		StructureBspBuilder.Prepared level = null;
		Task<List<Gen3DecalBuilder.PreparedBsp>> decals = null;
		try
		{
			if ( bsp )
			{
				level = StructureBspBuilder.Start( Host, cache, plan, cancelPrepare.Token, bspMask );
				decals = Gen3DecalBuilder.Start( Host, cache, cancelPrepare.Token, bspMask );
			}

			// Level geometry and collision (StructureBspBuilder.cs).
			var lapStart = System.Diagnostics.Stopwatch.GetTimestamp();
			if ( bsp )
			{
				// Only games that kill outside their safe zones (Reach's 4-byte safe zone triggers, as HaloMapHazards) make them the playable space.
				BBox? playable = null;
				try
				{
					if ( cache.Game.Offsets.Scenario.SafeZoneTriggerSize >= 4 )
						playable = LevelNavMesh.PlayableBounds( global::Blam.Gen3.KillVolumes.Read( cache ).SafeZones );
				}
				catch ( Exception e )
				{
					Host.Logger.Warning( $"{sceneKey}: couldn't read safe zones for the navmesh bounds: {e.Message}" );
				}
				StructureBspBuilder.Build( Host, cache, Models, level, playable );
				WaterVolumeTriggers.Build( Host, cache, bspMask );
			}
			var bspMs = System.Diagnostics.Stopwatch.GetElapsedTime( lapStart ).TotalMilliseconds;

			// The scenario's decals laid onto the level (Gen3DecalBuilder.cs).
			lapStart = System.Diagnostics.Stopwatch.GetTimestamp();
			if ( bsp )
				Gen3DecalBuilder.Build( Host, cache, Models, decals );
			var decalsMs = System.Diagnostics.Stopwatch.GetElapsedTime( lapStart ).TotalMilliseconds;

			// Objects, multiplayer spawns and objects, the sky (ScenarioObjectsBuilder.cs).
			lapStart = System.Diagnostics.Stopwatch.GetTimestamp();
			if ( objects )
				ScenarioObjectsBuilder.Build( Host, cache, Models, plan );
			else
				ScenarioMultiplayer.BuildPlayerStarts( Host, cache, (ushort)bspMask, zoneSet );
			var objectsMs = System.Diagnostics.Stopwatch.GetElapsedTime( lapStart ).TotalMilliseconds;

			// Static lens flares and light volumes of the placed objects and effect scenery (Gen3FlareBuilder.cs).
			lapStart = System.Diagnostics.Stopwatch.GetTimestamp();
			if ( objects && effects )
				Gen3FlareBuilder.Build( Host, cache, Models, plan, sceneKey );
			var flaresMs = System.Diagnostics.Stopwatch.GetElapsedTime( lapStart ).TotalMilliseconds;

			// Sound scenery, placed-object looping sounds and cluster background sounds (LevelSounds.cs), filtered to the scene's active BSPs.
			lapStart = System.Diagnostics.Stopwatch.GetTimestamp();
			LevelSounds.Build( Host, cache, bspIndices, plan );
			var soundsMs = System.Diagnostics.Stopwatch.GetElapsedTime( lapStart ).TotalMilliseconds;

			// Effect scenery and objects' effects at rest (Gen3Effects.cs). h3-effects
			lapStart = System.Diagnostics.Stopwatch.GetTimestamp();
			if ( effects && objects )
				Host.Effects.Build( cache, Models, plan );
			var effectsMs = System.Diagnostics.Stopwatch.GetElapsedTime( lapStart ).TotalMilliseconds;

			// Screen effects + weather: bloom from the camera fx, weather by camera cluster (Gen3SceneUpkeep.cs).
			if ( bsp )
				Gen3SceneUpkeep.Mark( cache, zoneSet );
			AddPostProcessing();

			// Source 2 visibility for the level (see SourceVisibility), built the first time on this thread: it reads the BSPs' tag resources.
			lapStart = System.Diagnostics.Stopwatch.GetTimestamp();
			if ( bsp )
				AddVisibility( () => BuildVisibility( cache, scenarioBsps, bspMask, resolvedZoneSet, sceneKey ), sceneKey );
			var visibilityMs = System.Diagnostics.Stopwatch.GetElapsedTime( lapStart ).TotalMilliseconds;

			lapStart = System.Diagnostics.Stopwatch.GetTimestamp();
			if ( probes is not null )
				AddProbes( probes, Gen3ProbeVolume.ObjectName, Host.BuiltName( $"{sceneKey}/light_probes" ), sceneKey );
			var probesMs = System.Diagnostics.Stopwatch.GetElapsedTime( lapStart ).TotalMilliseconds;

			var totalMs = System.Diagnostics.Stopwatch.GetElapsedTime( buildStart ).TotalMilliseconds;
			var texturePrewarm = textures.IsCompletedSuccessfully ? textures.Result : null;
			var texturesPrewarmed = texturePrewarm is null ? "0 textures" : $"{texturePrewarm.Prepared}/{texturePrewarm.Queued} textures in {texturePrewarm.ElapsedMilliseconds:0} ms";
			Host.Logger.Info( $"{sceneKey} scene built in {totalMs:0} ms: bsp {bspMs:0}, decals {decalsMs:0}, objects {objectsMs:0}, flares {flaresMs:0}, sounds {soundsMs:0}, effects {effectsMs:0}, visibility {visibilityMs:0}, probes {probesMs:0} ({FormatPrewarm( prewarm )}, prewarmed {texturesPrewarmed})" );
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
	Task<ModelPrewarm> StartTexturePrewarm( CacheFile cache, List<TagEntry> renderModels, uint bspMask )
	{
		var host = Host;
		if ( host is null )
			return Task.FromResult<ModelPrewarm>( null );
		var mount = host.RegisteredMount;
		return Task.Run( () => host.Read( () => ModelPrewarm.Start( mount, ScenarioObjectsBuilder.CollectTexturePaths( host, cache, renderModels, bspMask ), ModelPrewarm.TextureConcurrency ) ) );
	}

	static HashSet<int> BspIndicesOf( uint bspMask )
	{
		if ( bspMask == 0 )
			return null;
		var indices = new HashSet<int>();
		for ( var b = 0; b < 32; b++ )
		{
			if ( (bspMask & 1u << b) != 0 )
				indices.Add( b );
		}
		return indices;
	}

	string BuildVisibility( CacheFile cache, ScenarioStructureBsps scenario, uint bspMask, ScenarioZoneSet resolvedZoneSet, string sceneKey )
	{
		var references = scenario.BspsInMask( bspMask ).Where( b => b.Bsp is not null && b.Lightmap is not null ).ToList();
		return PackageVisibility( $"{Host.Ident}_{sceneKey.ToLowerInvariant()}", references.Select( r => r.Index ), () =>
		{
			var bsps = references.Select( r =>
			{
				var tag = new StructureBspTag( r.Bsp );
				return new global::Blam.Gen3.WorldVisibility.Bsp( r.Index, tag, tag.LoadResources()?.Collision );
			} ).ToList();
			return (global::Blam.Gen3.WorldVisibility.Build( bsps, ZoneSetVisibility.ReadFor( cache, resolvedZoneSet ), Halo3Mount.WorldScale, out var stats ), stats);
		} );
	}
}
