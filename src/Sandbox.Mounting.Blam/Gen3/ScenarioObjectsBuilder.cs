using Blam.Gen3;
using Blam.Gen3.Tags;

namespace Sandbox.Mounting.Blam.Gen3;

// The scenario's placed objects, multiplayer spawns and objects, and the sky; what goes in is ScenarioPlan's choice (Blam/Gen3/Tags/ScenarioTagPlan.cs).
static class ScenarioObjectsBuilder
{
	// What of the scenario goes into the scene; the scene build reads it once and hands it to each builder (its object and model lookups are cached, so main thread only).
	public static ScenarioPlan Plan( CacheFile cache, ushort? bspMask = null, ZoneSetScene zoneSet = null )
	{
		var scenario = new ScenarioTag( cache.Scenario );
		var mask = bspMask ?? (zoneSet is not null ? (ushort)new ScenarioStructureBsps( cache ).BspMaskFor( zoneSet ) : ShownBspMask( scenario ));
		return new ScenarioPlan( scenario, mask, zoneSet );
	}

	// Collects the mounted model paths that Build (or BuildSkyScene) loads for this scenario's placed objects and attachments.
	public static List<string> CollectModelPaths( Gen3Mount mount, CacheFile cache, bool sky = false, ScenarioPlan plan = null )
	{
		var paths = new List<string>();
		var seen = new HashSet<string>( StringComparer.OrdinalIgnoreCase );

		void AddModel( TagEntry hlmtTag )
		{
			if ( hlmtTag is null )
				return;

			var path = mount.ModelPath( hlmtTag.Path );
			if ( seen.Add( path ) )
				paths.Add( path );
		}

		try
		{
			plan ??= Plan( cache );
			foreach ( var planned in plan.Objects )
			{
				var placement = planned.Placement;
				if ( (sky ? placement.Sky < 0 : placement.Sky >= 0) || planned.Marker )
					continue;

				AddModel( planned.Model?.Tag );
				var frame = new ObjectFrame( placement.Position, placement.Orientation, placement.Scale );
				foreach ( var attached in AttachedObjects.For( placement.Object, frame, placement.Variant ?? planned.Object.DefaultVariant ) )
					AddModel( new ObjectTag( attached.Object ).Model );
			}
		}
		catch ( Exception )
		{
		}

		return paths;
	}

	// The render models of the placed objects and what they attach (not the sky's), whose shaders CollectTexturePaths reads. Main thread, as the plan is.
	public static List<TagEntry> CollectRenderModels( ScenarioPlan plan )
	{
		var renderModels = new List<TagEntry>();
		if ( plan is null )
			return renderModels;

		var seen = new HashSet<TagEntry>();
		void Add( TagEntry renderModel )
		{
			if ( renderModel is { Address: not 0 } && seen.Add( renderModel ) )
				renderModels.Add( renderModel );
		}

		try
		{
			foreach ( var planned in plan.Objects )
			{
				var placement = planned.Placement;
				if ( placement.Sky >= 0 || planned.Marker )
					continue;

				Add( planned.Model?.RenderModel );
				var frame = new ObjectFrame( placement.Position, placement.Orientation, placement.Scale );
				foreach ( var attached in AttachedObjects.For( placement.Object, frame, placement.Variant ?? planned.Object.DefaultVariant ) )
				{
					if ( new ObjectTag( attached.Object ).Model is { } hlmt )
						Add( plan.Model( hlmt )?.RenderModel );
				}
			}
		}
		catch ( Exception )
		{
		}

		return renderModels;
	}

	// The textures (mount paths) the scene's level, decals and objects load, lightmap arrays first, for prewarming on workers: the level's lightmaps and shaders, its baked cube maps, its decals' render methods and these render models' shaders. Any thread.
	public static List<string> CollectTexturePaths( Gen3Mount mount, CacheFile cache, IReadOnlyList<TagEntry> renderModels, uint? bspMask = null )
	{
		var paths = new List<string>();
		var seen = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		var shaders = new HashSet<TagEntry>();

		void AddPath( string path )
		{
			if ( path is not null && seen.Add( path ) )
				paths.Add( path );
		}

		void AddBitmap( TagEntry bitmap, int index )
		{
			if ( bitmap is { Address: not 0 } )
				AddPath( mount.TexturePath( bitmap.Path, Math.Max( 0, index ) ) );
		}

		void AddRenderMethod( ShaderTag tag )
		{
			foreach ( var texture in tag?.Textures ?? [] )
				AddBitmap( texture.Bitmap, texture.BitmapIndex );
		}

		void AddShader( TagEntry shader )
		{
			if ( shader is { Address: not 0 } && shaders.Add( shader ) )
				AddRenderMethod( ShaderTag.Get( shader ) );
		}

		try
		{
			var scenario = new ScenarioTag( cache.Scenario );
			var bsps = new ScenarioStructureBsps( cache );
			var references = (bspMask is { } mask ? bsps.BspsInMask( mask ) : bsps.SceneBsps).Where( r => r.Bsp is not null && r.Lightmap is not null ).ToList();
			foreach ( var reference in references )
			{
				if ( Gen3Lightmap.ForBsp( mount, reference.Lightmap ) is { } lightmap )
				{
					AddPath( lightmap.LightprobeArrayPath );
					AddPath( lightmap.IntensityArrayPath );
				}
			}

			var decalSystems = new HashSet<TagEntry>();
			foreach ( var reference in references )
			{
				var bsp = new StructureBspTag( reference.Bsp );
				foreach ( var shader in bsp.Materials )
					AddShader( shader );

				if ( reference.Cubemaps is { } cubemaps )
				{
					var images = BitmapTag.ImagesOf( cubemaps ).Count;
					for ( var i = 0; i < images; i++ )
						AddBitmap( cubemaps, i );
				}

				foreach ( var system in BspDecals.Read( bsp, scenario ).Select( d => d.Decal ).Concat( PreplacedDecals.Systems( bsp ) ) )
				{
					if ( system is not null && system.Class == DecalSystemTag.Class && decalSystems.Add( system ) )
					{
						foreach ( var entry in new DecalSystemTag( system ).Decals )
							AddRenderMethod( entry.RenderMethod );
					}
				}
			}

			foreach ( var renderModel in renderModels ?? [] )
			{
				foreach ( var shader in new RenderModelTag( renderModel ).Materials )
					AddShader( shader );
			}
		}
		catch ( Exception )
		{
		}

		return paths;
	}

	public static void Build( Gen3Mount mount, CacheFile cache, List<Model> models, ScenarioPlan plan = null )
	{
		try
		{
			plan ??= Plan( cache );
		}
		catch ( Exception e )
		{
			mount.Logger.Warning( e, $"{cache.Name}: couldn't read the scenario: {e.Message}" );
			return;
		}

		var lighting = Gen3ObjectLighting.For( plan );
		var scripted = Gen3LevelScript.AnimatedObjects( cache );
		var teleporterRechargeTime = plan.Scenario.IsMultiplayer ? ScenarioMultiplayer.TeleporterRechargeTime( cache ) : 0;
		var root = new GameObject( true, "objects" );
		GameObject multiplayerRoot = null;
		var placed = 0;
		var missing = 0;
		foreach ( var planned in plan.Objects )
		{
			var placement = planned.Placement;

			// Hung on the sky: drawn with it (BuildSkyScene).
			if ( placement.Sky >= 0 )
				continue;

			try
			{
				var parent = planned.Role is null ? root : multiplayerRoot ??= new GameObject( true, "multiplayer" );
				var go = planned.Marker ? Marker( placement, parent ) : Place( mount, planned, parent, scripted: !string.IsNullOrEmpty( placement.Name ) && scripted.Contains( placement.Name ) );
				if ( go is null )
				{
					missing++;
					continue;
				}

				if ( !planned.Marker )
				{
					lighting?.Light( go, placement );
					if ( LevelSounds.ObjectSoundKinds.Contains( placement.Kind ) && SoundPlacements.GetActiveObjectLoopingSounds( placement.Object ).Count > 0 )
						go.Tags.Add( LevelSounds.ObjectSoundTag( placement.Kind, placement.Index ) );
				}
				if ( placement.Kind != PlacementKind.Terminal || mount.Profile.Terminals )
					go.Tags.Add( Halo3Tag( placement.Kind.ToString() ) );
				else
					go.Tags.Add( Gen3Visr.ObjectiveTag );
				if ( placement.Kind == PlacementKind.Terminal && mount.Profile.Terminals && cache.Game.Ident == "haloreach"
					&& placement.Object is { Address: not 0 } termObj && TerminalTag.ReadReach( termObj ) is { } termData )
				{
					var key = $"datapad_{termData.TagName.ToLowerInvariant()}";
					mount.RegisterTerminal( key, termData );
					if ( key.IsValidTag() )
						go.Tags.Add( key );
				}
				if ( planned.Role is not null )
					ScenarioMultiplayer.TagObject( go, placement, planned.Role, teleporterRechargeTime );

				placed++;
			}
			catch ( Exception e )
			{
				mount.Logger.Warning( e, $"{cache.Name}: couldn't place {placement}: {e.Message}" );
			}
		}

		if ( missing > 0 )
			mount.Logger.Info( $"{cache.Name}: placed {placed} objects, {missing} without a model" );

		ScenarioMultiplayer.BuildSpawns( plan );
		BuildSky( mount, cache, plan );
		Gen3SunLight.Build( lighting );
	}

	// The BSPs whose objects are placed, a bit each.
	// TODO(geometry): keep this in step with the BSPs StructureBspBuilder shows (all of them, or one zone set's mask on campaign maps); every BSP for now.
	internal static ushort ShownBspMask( ScenarioTag scenario ) => ScenarioPlan.AllBsps( scenario );

	// scripted: the level's script plays animations on it (Gen3LevelScript).
	static GameObject Place( Gen3Mount mount, PlannedObject planned, GameObject parent, bool collide = true, bool scripted = false )
	{
		var placement = planned.Placement;
		var variant = placement.Variant ?? planned.Object.DefaultVariant;
		var go = PlaceObject( mount, planned.Model, variant, placement.Random, parent, Name( placement ), planned.Object, placement.DevicePosition, scripted );
		if ( go is null )
			return null;

		// Preserve placed vehicle variants so HaloMapItems spawns the matching variant prefab.
		if ( placement.Kind == PlacementKind.Vehicle && !string.IsNullOrEmpty( variant ) )
		{
			var variantTag = $"variant_{variant.ToLowerInvariant()}";
			if ( variantTag.IsValidTag() )
				go.Tags.Add( variantTag );
		}

		SetTransform( go, placement );

		var cratePlan = placement.Kind == PlacementKind.Crate && planned.Model?.PhysicsModel is { } phmo && PhysicsModelTag.For( phmo ) is { } phmoTag
			? PhysicsModelPlan.For( phmoTag, planned.Model.RenderModel is { Address: not 0 } rm ? new RenderModelTag( rm ) : null )
			: null;
		var simulated = cratePlan is { Simulated: true };
		var world = planned.Role is null && placement.Kind == PlacementKind.Scenery;
		if ( collide && ScenarioPlan.SolidKinds.Contains( placement.Kind ) )
		{
			List<string> fixedBones = null;
			List<WorldJoint> worldJoints = null;
			if ( simulated && cratePlan is not null && go.GetComponent<ModelRenderer>()?.Model is { } crateModel )
			{
				fixedBones = [];
				worldJoints = [];
				PhysicsModelBodies.CollectHeldBodies( cratePlan, crateModel, Halo3Mount.WorldScale, fixedBones, worldJoints );
			}
			ObjectColliders.Add( go, simulated, world: world, fixedBones: fixedBones, worldJoints: worldJoints, animated: scripted );
		}

		// Objects the variant attaches at markers (a Warthog's chaingun, a Scorpion's turret), children of the object so they share its probe.
		var frame = new ObjectFrame( placement.Position, placement.Orientation, placement.Scale );
		foreach ( var attached in AttachedObjects.For( placement.Object, frame, placement.Variant ?? planned.Object.DefaultVariant ) )
		{
			var childTag = new ObjectTag( attached.Object );
			var child = PlaceObject( mount, childTag.Model is null ? null : new ObjectModel( childTag.Model ), attached.Variant ?? childTag.DefaultVariant, salt => 0, go,
				System.IO.Path.GetFileName( attached.Object.Path ), childTag );
			if ( child is null )
				continue;

			child.WorldPosition = (Vector3)attached.Frame.Position * Halo3Mount.WorldScale;
			child.WorldRotation = Rotation.LookAt( (Vector3)attached.Frame.Forward, (Vector3)attached.Frame.Up );
			if ( attached.Frame.Scale != 1 )
				child.WorldScale = attached.Frame.Scale;
			child.Tags.Add( "attached" );
			if ( collide && ScenarioPlan.SolidKinds.Contains( placement.Kind ) )
				ObjectColliders.Add( child, simulated, attached: true, world: world );
		}

		return go;
	}

	// The model at the origin, showing a variant: each region's permutation through the model's body groups (Gen3Models: a body group per render model region, choice = permutation index). Null when there's no model.
	static GameObject PlaceObject( Gen3Mount mount, ObjectModel hlmt, string variant, Func<int, float> random, GameObject parent, string name, ObjectTag objectTag = null, float devicePosition = -1, bool scripted = false )
	{
		if ( hlmt is null )
			return null;

		var model = Model.Load( mount.ModelPath( hlmt.Tag.Path ) );
		if ( model is null || model.IsError )
			return null;

		var go = new GameObject( parent, true, name );

		// Animations (h3-animation): what the object plays when the level starts (Gen3ObjectAnimations; a plain ModelRenderer when nothing).
		var renderer = Gen3ObjectAnimations.AddRenderer( go, model, objectTag, hlmt, devicePosition, scripted );
		ApplyVariant( renderer, hlmt, variant, random );
		return go;
	}

	static void ApplyVariant( ModelRenderer renderer, ObjectModel hlmt, string variantName, Func<int, float> random )
	{
		var variant = hlmt.FindVariant( variantName );
		if ( variant is null )
			return;

		foreach ( var (region, _, permutation) in ObjectModel.Choose( variant, random ) )
		{
			if ( renderer.Model.Parts.Get( region ) is not { } part || part.Choices.Count == 0 )
				continue;

			// By name when the choices are named after the permutations (the model may come from another map's copy of the tag), else by index.
			var permutationName = PermutationName( variant, region, permutation );
			if ( permutationName is not null && part.Choices.Any( c => c.Name == permutationName ) )
				renderer.SetBodyGroup( region, permutationName );
			else if ( permutation >= 0 && permutation < part.Choices.Count )
				renderer.SetBodyGroup( region, permutation );
			else if ( permutation < 0 )
			{
				// A variant hiding a region: the model's empty last choice "none" (RenderModelBuilder.NoChoice).
				for ( var i = 0; i < part.Choices.Count; i++ )
				{
					if ( string.IsNullOrEmpty( part.Choices[i].Name ) || part.Choices[i].Name == "none" )
					{
						renderer.SetBodyGroup( region, i );
						break;
					}
				}
			}
		}
	}

	static string PermutationName( ObjectModel.Variant variant, string region, int permutation )
	{
		if ( permutation < 0 )
			return null;

		var listed = variant.Regions.FirstOrDefault( r => r.Name == region );
		return listed?.Permutations.FirstOrDefault( p => p.RenderModelPermutation == permutation )?.Name;
	}

	// The name of the variant FindVariant picks (the first when the name is empty or stale), which change colours are chosen by.
	static string VariantName( ObjectModel hlmt, string variant ) => hlmt?.FindVariant( variant )?.Name ?? variant;

	// Change colours: the placement's where it sets them, else the object's for its variant (a Spartan's olive, a crate's paint, the flag's white), on the object and the objects attached to it. Renderer attributes aren't saved with a mounted scene, so Gen3ObjectLighting.ApplyOnce calls this on the live scene.
	// records: where a renderer with a record (Gen3ObjectRecords) keeps them instead of its attributes.
	internal static void ApplyChangeColors( GameObject go, PlannedObject planned, Gen3ObjectRecords records = null )
	{
		var placement = planned.Placement;
		var variant = placement.Variant ?? planned.Object.DefaultVariant;
		SetChangeColors( go, planned.Object.InitialChangeColors( VariantName( planned.Model, variant ), placement.Position, placement.ActiveChangeColors, placement.ChangeColors ), records );

		var attachedChildren = go.Children.Where( c => c.Tags.Has( "attached" ) ).ToList();
		var next = 0;
		var frame = new ObjectFrame( placement.Position, placement.Orientation, placement.Scale );
		foreach ( var attached in AttachedObjects.For( placement.Object, frame, variant ) )
		{
			var name = System.IO.Path.GetFileName( attached.Object.Path );
			var index = attachedChildren.FindIndex( next, c => c.Name == name );
			if ( index < 0 )
				continue;
			next = index + 1;
			var childTag = new ObjectTag( attached.Object );
			SetChangeColors( attachedChildren[index], childTag.InitialChangeColors( VariantName( childTag.Model is null ? null : new ObjectModel( childTag.Model ), attached.Variant ?? childTag.DefaultVariant ), attached.Frame.Position ), records );
		}
	}

	// Colours neither the placement nor the object gives stay white, the shader's neutral. Halo's colours are gamma; halo3_shader works in linear.
	static void SetChangeColors( GameObject go, System.Numerics.Vector3?[] colors, Gen3ObjectRecords records )
	{
		if ( colors.All( c => c is null ) )
			return;
		var linear = new Vector4[4];
		for ( var k = 0; k < 4; k++ )
		{
			var c = k < colors.Length && colors[k] is { } given ? given : System.Numerics.Vector3.One;
			linear[k] = new Vector4( SrgbToLinear( c.X ), SrgbToLinear( c.Y ), SrgbToLinear( c.Z ), 1 );
		}
		foreach ( var renderer in go.GetComponents<ModelRenderer>() )
		{
			if ( records?.SetChangeColors( renderer, linear ) == true )
				continue;
			for ( var k = 0; k < 4; k++ )
				renderer.Attributes.Set( $"Halo3ChangeColor{k}", linear[k] );
			renderer.Attributes.Set( "Halo3HasChangeColors", 1f );
		}
	}

	static float SrgbToLinear( float c ) => c <= 0.04045f ? c / 12.92f : MathF.Pow( (c + 0.055f) / 1.055f, 2.4f );

	// A placement without a model to show: only its transform and name.
	static GameObject Marker( ScenarioPlacement placement, GameObject parent )
	{
		var go = new GameObject( parent, true, Name( placement ) );
		SetTransform( go, placement );
		return go;
	}

	// Halo's axes are s&box's (x forward, y left, z up); positions are world units.
	static void SetTransform( GameObject go, ScenarioPlacement placement )
	{
		go.WorldPosition = (Vector3)placement.Position * Halo3Mount.WorldScale;
		go.WorldRotation = Rotation.LookAt( (Vector3)placement.Forward, (Vector3)placement.Up );
		if ( placement.Scale != 1 )
			go.WorldScale = placement.Scale;
	}

	internal static string Name( ScenarioPlacement placement )
	{
		var file = System.IO.Path.GetFileName( placement.Object.Path );
		return string.IsNullOrEmpty( placement.Name ) ? file : $"{file} ({placement.Name})";
	}

	// SoundScenery → halo3_sound_scenery, Teleporter2Way → halo3_teleporter_2way.
	internal static string Halo3Tag( string name )
	{
		var s = new System.Text.StringBuilder( "halo3" );
		for ( var i = 0; i < name.Length; i++ )
		{
			var c = name[i];
			if ( i == 0 || (char.IsUpper( c ) || char.IsDigit( c )) && !char.IsDigit( name[i - 1] ) )
				s.Append( '_' );
			s.Append( char.ToLowerInvariant( c ) );
		}

		return s.ToString();
	}

	// The sky: a scenery object (scen → hlmt → mode) whose model is the world around the level in world units, at the origin (Blackout's ice floes 50-900 world units out, domes ~9,000).
	// It's drawn as s&box's 3D skybox, like MCC's own sky pass: after the level's opaque geometry where nothing covers it, with its own depth (so no far plane cuts it and its layers sort by their true distance) and its true parallax.
	// The sky scene (skies/<map>.scene, BuildSkyScene) holds the model this many times smaller; the skybox draws it this much larger again.
	public const float SkyboxScale = 64;

	public static string SkyScenePath( CacheFile cache ) => $"skies/{cache.Name}";

	// The shown sky's model lighting, what MCC lights the sky and any object with no lightmap under it with (RenderModelTag.Lighting, Reach's vMF form with its sun); null without a sky model.
	// spherical: the SH form whatever the game, for shaders that only read SH (Halo CE and Halo 2 models put on the map).
	public static LightProbe SkyLighting( ScenarioTag scenario, bool spherical = false ) => SkyLighting( new ScenarioPlan( scenario, ShownBspMask( scenario ) ), spherical );

	public static LightProbe SkyLighting( ScenarioPlan plan, bool spherical = false ) =>
		plan.Sky is { } sky && plan.Model( plan.Object( sky.Object )?.Model )?.RenderModel is { } mode ? SkyLighting( new RenderModelTag( mode ), spherical ) : null;

	static LightProbe SkyLighting( RenderModelTag model, bool spherical ) => (spherical ? null : model.VmfLighting()) ?? model.Lighting;

	static void BuildSky( Gen3Mount mount, CacheFile cache, ScenarioPlan plan )
	{
		if ( plan.Sky is null )
			return;

		var path = $"mount://{mount.Ident}/{SkyScenePath( cache )}.scene";
		if ( ResourceLibrary.Get<SceneFile>( path ) is not { } sceneFile )
		{
			mount.Logger.Warning( $"{cache.Name}: the sky scene {path} isn't there" );
			return;
		}

		var go = new GameObject( true, "sky" );
		go.Tags.Add( "sky" );
		go.WorldScale = SkyboxScale;
		go.AddComponent<Skybox3D>().SkyboxScene = sceneFile;
	}

	// The sky scene's contents: the sky model at 1 / SkyboxScale, lit by its vertex colours.
	public static void BuildSkyScene( Gen3Mount mount, CacheFile cache, List<Model> models )
	{
		ScenarioPlan plan;
		try
		{
			plan = Plan( cache, (ushort)new ScenarioStructureBsps( cache ).SceneBspMask );
		}
		catch ( Exception e )
		{
			mount.Logger.Warning( e, $"{cache.Name}: couldn't read the scenario: {e.Message}" );
			return;
		}
		if ( plan.Sky is not { } sky )
			return;

		try
		{
			var objectTag = plan.Object( sky.Object );
			var hlmt = plan.Model( objectTag.Model );
			if ( hlmt?.RenderModel is not { } renderModel )
			{
				mount.Logger.Info( $"{cache.Name}: the sky {sky.Object} has no model" );
				return;
			}

			// The opaque sky in one model, each translucent layer in its own (RenderModelBuilder.SkyLayer: s&box sorts objects, not meshes).
			var layers = new List<Model>();
			var model = RenderModelBuilder.Build( mount.BuiltName( $"{cache.Name}/{MccMount.ResourcePath( hlmt.Tag.Path )}__skybox.vmdl" ), new RenderModelTag( renderModel ), new ModelTag( hlmt.Tag ), Halo3Mount.WorldScale / SkyboxScale, SkyboxScale, layers );
			var root = new GameObject( true, System.IO.Path.GetFileName( sky.Object.Path ) );
			root.Tags.Add( "sky" );
			foreach ( var part in layers.Prepend( model ).Where( m => m is not null ) )
			{
				models.Add( part );
				var go = new GameObject( root, true, part.Name );
				var renderer = go.AddComponent<ModelRenderer>();
				renderer.Model = part;
				renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
			}
		}
		catch ( Exception e )
		{
			mount.Logger.Warning( e, $"{cache.Name}: couldn't build the sky {sky.Object}: {e.Message}" );
		}

		BuildSkyObjects( mount, cache, plan );
	}

	// Tags the objects BuildSkyObjects places (Gen3SceneUpkeep gives them the scene's fog and clock).
	public const string SkyObjectTag = "halo3_sky_object";

	// The objects hung on the sky's markers (Standoff's dishes, Midship's capital ships), hundreds of world units out: in the sky scene, so the skybox draws them with the sky (lit by its probe, fogged and animated by Gen3SceneUpkeep.ShareHdrWithSky).
	static void BuildSkyObjects( Gen3Mount mount, CacheFile cache, ScenarioPlan plan )
	{
		GameObject root = null;
		foreach ( var planned in plan.Objects )
		{
			if ( planned.Placement.Sky < 0 || planned.Marker )
				continue;

			try
			{
				root ??= new GameObject( true, "sky objects" );
				if ( Place( mount, planned, root, collide: false ) is { } go )
				{
					go.Tags.Add( "sky" );
					go.Tags.Add( SkyObjectTag );
					foreach ( var renderer in go.GetComponentsInChildren<ModelRenderer>( true, true ) )
						renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
				}
			}
			catch ( Exception e )
			{
				mount.Logger.Warning( e, $"{cache.Name}: couldn't place {planned.Placement} on the sky: {e.Message}" );
			}
		}

		// Placed in world units about the origin, then shrunk with everything else in the sky scene.
		if ( root is not null )
			root.WorldScale = 1 / SkyboxScale;
	}
}
