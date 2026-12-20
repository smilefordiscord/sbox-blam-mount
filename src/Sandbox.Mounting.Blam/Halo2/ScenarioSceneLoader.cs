using Blam.Halo2;
using Blam.Halo2.Tags;

namespace Sandbox.Mounting.Blam.Halo2;

/// <summary>
/// Builds a scene for a Halo 2 map: every structure BSP as a static model with Halo's collision (surfaces named
/// after Halo 2's materials) and its open water, and a spawn point at each player starting location.
/// </summary>
sealed class ScenarioSceneLoader( string mapPath ) : MccSceneLoader<Halo2Mount>( mapPath, MccMaps.Halo2 )
{
	// The level's structure, which particles trace against.
	public const string LevelTag = "halo2_level";

	/// <summary>
	/// The open water (oceans), reflecting a cube rendered once from just above the water at the level's centre
	/// (<see cref="SceneUpkeep"/>), where Halo mirrored the scene in the plane every frame.
	/// </summary>
	void AddOpenWater( string name, Model openWater, WaterDefinition water, BBox levelBounds, int bspIndex )
	{
		Models.Add( openWater );
		var go = new GameObject( true, $"{name} open water" );
		var renderer = go.AddComponent<ModelRenderer>();
		renderer.Model = openWater;
		renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
		go.Tags.Add( SceneUpkeep.WaterTag );
		go.Tags.Add( BspSwitcher.BspTag( bspIndex ) );

		var probe = new GameObject( true, $"{name} open water reflection point" );
		probe.WorldPosition = new Vector3( levelBounds.Center.x, levelBounds.Center.y, (water.Height + ReflectionHeight) * Halo2Mount.WorldScale );
		probe.Tags.Add( SceneUpkeep.ProbeTag );
	}

	/// <summary>
	/// The BSP's placed decals and its decorators (grass, rocks, debris, stains): see <see cref="DecalModels"/>.
	/// </summary>
	void AddDecalsAndDecorators( string name, string modelName, StructureBspTag bsp, ScenarioTag scenario, IReadOnlyList<DecoratorSetTag> decoratorSets, int bspIndex )
	{
		var decorators = new StructureDecorators( bsp, decoratorSets );

		if ( DecalModels.BuildDecals( modelName, bsp, scenario.DecalPalette, decorators ) is { } decals )
		{
			Models.Add( decals );
			var go = new GameObject( true, $"{name} decals" );
			var renderer = go.AddComponent<ModelRenderer>();
			renderer.Model = decals;
			renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
			go.Tags.Add( SceneUpkeep.DecalTag );
			go.Tags.Add( BspSwitcher.BspTag( bspIndex ) );
		}

		var aggregates = DecalModels.BuildDecorators( modelName, bsp, decorators, bspIndex );
		if ( aggregates.Count == 0 )
			return;

		var parent = new GameObject( true, $"{name} decorators" );
		parent.Tags.Add( BspSwitcher.BspTag( bspIndex ) );
		foreach ( var (model, fragments) in aggregates )
		{
			Models.Add( model );
			var aggregate = new GameObject( parent, true, System.IO.Path.GetFileNameWithoutExtension( model.Name ) ).AddComponent<AggregateRenderer>();
			aggregate.Model = model;
			aggregate.Fragments = fragments;
			aggregate.RenderType = ModelRenderer.ShadowRenderType.Off;
		}
	}

	/// <summary>
	/// The colour Halo clears the frame to: the sky's clear colour when it uses one, else black.
	/// </summary>
	static Vector3 SkyClearColor( ScenarioTag scenario )
	{
		var skyTag = scenario.Skies.FirstOrDefault( s => s.Class == SkyTag.Class && s.Address != 0 );
		var sky = skyTag is null ? null : new SkyTag( skyTag );
		return sky is { UseClearColor: true } ? (Vector3)sky.ClearColor : Vector3.Zero;
	}

	/// <summary>
	/// The sky's atmospheric fog as s&amp;box's gradient fog, which the Halo 2 shaders read and apply Halo's way (see
	/// HaloFog in halo2_opaque.shader): MCC fogs by view depth, from nothing at the start distance to the maximum
	/// density at the opaque distance along a smoothstep (its gradient bitmap, rasterizer\gradients), blending in
	/// gamma space, and leaves the sky alone. s&amp;box's own shaders get its usual fog from the same values.
	/// </summary>
	/// <remarks>
	/// The fog of the first sky, the one the sky model comes from; campaign levels pick a sky per cluster. Not drawn
	/// yet: the secondary fog (only Gemini's second sky has one in multiplayer) and the sky fog over the sky
	/// (Backwash, High Plains).
	/// </remarks>
	static void BuildFog( ScenarioTag scenario )
	{
		var skyTag = scenario.Skies.FirstOrDefault( s => s.Class == SkyTag.Class && s.Address != 0 );
		if ( skyTag is null || new SkyTag( skyTag ).AtmosphericFog is not { MaximumDensity: > 0 } fog )
			return;

		// Halo's colours are gamma space and GradientFog takes linear; the shaders turn it back.
		// GradientFog still sets the gradient fog constants the shaders read; the new Fog component doesn't.
#pragma warning disable CS0618
		var gradient = new GameObject( true, "fog" ).AddComponent<GradientFog>();
#pragma warning restore CS0618
		gradient.Color = new Color( SrgbToLinear( fog.Color.X ), SrgbToLinear( fog.Color.Y ), SrgbToLinear( fog.Color.Z ), Math.Clamp( fog.MaximumDensity, 0, 1 ) );
		gradient.StartDistance = fog.StartDistance * Halo2Mount.WorldScale;
		gradient.EndDistance = MathF.Max( fog.OpaqueDistance, fog.StartDistance + 0.01f ) * Halo2Mount.WorldScale;
		gradient.FalloffExponent = 2;
		gradient.VerticalFalloffExponent = 0;
		gradient.Height = 1000000;
		gradient.WorldPosition = Vector3.Down * 500000;
	}

	static float SrgbToLinear( float c ) =>
		c <= 0.04045f ? c / 12.92f : MathF.Pow( (c + 0.055f) / 1.055f, 2.4f );

	/// <summary>
	/// How high above the open water its reflection is rendered from (world units): about eye height over the sea.
	/// </summary>
	const float ReflectionHeight = 3;

	// The level's visibility map, built once per version of the map file (see SourceVisibility).
	string BuildVisibility( CacheFile cache, List<(int Index, StructureBspTag Bsp)> bsps ) =>
		PackageVisibility( $"halo2_{cache.Name.ToLowerInvariant()}", bsps.Select( b => b.Index ),
			() => (global::Blam.Halo2.WorldVisibility.Build( bsps.Select( b => b.Bsp ).ToList(), Halo2Mount.WorldScale, out var stats ), stats) );

	protected override void BuildScene()
	{
		var buildStart = System.Diagnostics.Stopwatch.GetTimestamp();
		KeepModels();
		var cache = Host.GetCache( MapPath );
		var mapName = System.IO.Path.GetFileNameWithoutExtension( MapPath );
		var probes = StartProbes( cancel => ObjectLightProbes.Prepare( Host, cache, mapName, cancel ) );
		Task<string> visibility = null;
		// Decode placed objects' models on workers while BSP geometry, decals and visibility build.
		var prewarm = StartModelPrewarm( ScenarioObjectsBuilder.CollectModelPaths( cache ) );
		try
		{
			var scenario = new ScenarioTag( cache.Scenario );
			var globals = cache.Globals is null ? null : new GlobalsTag( cache.Globals );
			var decoratorSets = scenario.DecoratorPalette.Select( t => t is null || t.Class != DecoratorSetTag.Class ? null : new DecoratorSetTag( t ) ).ToList();

			// Source 2 visibility for the level, built off the main thread the first time while the rest builds.
			var visibilityBsps = scenario.StructureBsps.Where( r => r.Bsp is not null ).Select( r => (r.Index, Bsp: new StructureBspTag( r.Bsp )) ).ToList();
			visibility = Task.Run( () => BuildVisibility( cache, visibilityBsps ) );

			var lapStart = System.Diagnostics.Stopwatch.GetTimestamp();
			var builtBsps = new List<StructureBspTag>();
			foreach ( var reference in scenario.StructureBsps )
			{
				if ( reference.Bsp is null )
					continue;

				var name = Halo2Mount.ResourcePath( reference.Bsp.Path );
				var bsp = new StructureBspTag( reference.Bsp );
				builtBsps.Add( bsp );
				var lightmap = reference.Lightmap is null ? null : new LightmapTag( reference.Lightmap );

				// Transparent surfaces are objects of their own, so they sort with everything else (see BuildTransparent).
				foreach ( var transparent in StructureBspModel.BuildTransparent( $"halo2/{name}.vmdl", bsp ) )
				{
					Models.Add( transparent );
					var transparentRenderer = new GameObject( true, $"{System.IO.Path.GetFileName( name )} transparent" ).AddComponent<ModelRenderer>();
					transparentRenderer.Model = transparent;
					transparentRenderer.RenderType = ModelRenderer.ShadowRenderType.Off;
					transparentRenderer.GameObject.Tags.Add( BspSwitcher.BspTag( reference.Index ) );
				}

				var parts = StructureBspModel.Build( $"halo2/{name}.vmdl", bsp, lightmap, globals, reference.Index );
				if ( parts is null )
					continue;

				if ( StructureBspModel.BuildOpenWater( $"halo2/{name}.vmdl", bsp, SkyClearColor( scenario ) ) is { } openWater )
					AddOpenWater( System.IO.Path.GetFileName( name ), openWater, bsp.WaterDefinitions[0], parts.Bounds, reference.Index );

				Models.Add( parts.Collision );

				var go = new GameObject( true, System.IO.Path.GetFileName( name ) );
				go.Tags.Add( LevelTag );
				go.Tags.Add( "world" );
				go.Tags.Add( BspSwitcher.BspTag( reference.Index ) );
				// The opaque level draws as aggregates, resident and culled per fragment on the GPU.
				foreach ( var (model, fragments) in parts.Aggregates )
				{
					Models.Add( model );
					var aggregate = new GameObject( go, true, System.IO.Path.GetFileNameWithoutExtension( model.Name ) ).AddComponent<AggregateRenderer>();
					aggregate.Model = model;
					aggregate.Fragments = fragments;
					// The level's shadows are baked into its lightmaps; only objects cast into the sun's shadow map (Halo2SunLight).
					aggregate.RenderType = ModelRenderer.ShadowRenderType.Off;
				}

				var collider = go.AddComponent<ModelCollider>();
				collider.Model = parts.Collision;
				collider.Static = true;
				if ( parts.OpenCollision is not null )
					Models.Add( parts.OpenCollision );
				AcousticCollision.Add( go, parts.OpenCollision );

				AddDecalsAndDecorators( System.IO.Path.GetFileName( name ), $"halo2/{name}.vmdl", bsp, scenario, decoratorSets, reference.Index );
			}
			WaterVolumes.Build( Host, builtBsps );
			var bspMs = System.Diagnostics.Stopwatch.GetElapsedTime( lapStart ).TotalMilliseconds;

			lapStart = System.Diagnostics.Stopwatch.GetTimestamp();
			AddVisibility( visibility, cache.Name );
			var visibilityMs = System.Diagnostics.Stopwatch.GetElapsedTime( lapStart ).TotalMilliseconds;

			// Objects, multiplayer spawns and flags, and the sky (Halo2/ScenarioObjectsBuilder.cs).
			lapStart = System.Diagnostics.Stopwatch.GetTimestamp();
			ScenarioObjectsBuilder.Build( Host, cache, scenario, Models, globals?.TeleporterRechargeTime ?? 0 );
			var objectsMs = System.Diagnostics.Stopwatch.GetElapsedTime( lapStart ).TotalMilliseconds;

			// The sky's suns' lens flares (Halo2/LensFlareModels.cs).
			if ( LensFlareModels.AddSuns( $"halo2/{cache.Name}/sun_flares.vmdl", scenario ) is { } suns )
				Models.Add( suns );

			// Sound scenery, objects' looping sounds, cluster background sounds (Halo2/LevelSounds.cs).
			lapStart = System.Diagnostics.Stopwatch.GetTimestamp();
			LevelSounds.Build( Host, cache, scenario );
			var soundsMs = System.Diagnostics.Stopwatch.GetElapsedTime( lapStart ).TotalMilliseconds;

			// The sky's and the open water's draw order, the water's reflection, the weather.
			SceneUpkeep.Mark( MapPath );
			SceneUpkeep.Watch();
			HaloMotionBlurScene.Watch();
			Halo2SunLight.Build( scenario, builtBsps );
			BuildFog( scenario );
			AddPostProcessing();

			LevelStarts.AddPlayerStarts( scenario.PlayerStartingLocations.Select( s => (s.Position, s.Facing) ) );
			if ( scenario.PlayerStartingLocations.Count > 0 )
				LevelStarts.AddMapPreview( scenario.PlayerStartingLocations[0].Position, scenario.PlayerStartingLocations[0].Facing );

			lapStart = System.Diagnostics.Stopwatch.GetTimestamp();
			AddProbes( probes, ObjectLightProbes.ObjectName, $"halo2/{mapName}/light_probes", cache.Name );
			var probesMs = System.Diagnostics.Stopwatch.GetElapsedTime( lapStart ).TotalMilliseconds;

			var totalMs = System.Diagnostics.Stopwatch.GetElapsedTime( buildStart ).TotalMilliseconds;
			Host.Logger.Info( $"{mapName} scene built in {totalMs:0} ms: bsp {bspMs:0}, visibility {visibilityMs:0}, objects {objectsMs:0}, sounds {soundsMs:0}, probes {probesMs:0} ({FormatPrewarm( prewarm )})" );
		}
		catch
		{
			CancelProbes( probes );
			_ = visibility?.ContinueWith( static task => _ = task.Exception, TaskContinuationOptions.OnlyOnFaulted );
			throw;
		}
		finally
		{
			prewarm?.Finish();
		}
	}
}
