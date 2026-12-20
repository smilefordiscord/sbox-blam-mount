using System.Threading;
using Blam.Gen3;
using Blam.Gen3.Tags;
using static Sandbox.Mounting.Blam.AggregateModels;

namespace Sandbox.Mounting.Blam.Gen3;

// The level geometry of a scenario's structure BSPs: cluster meshes, instanced geometry placed by its instances, and Halo's collision with surfaces per global material.
// Every BSP some zone set loads goes in the scene (all BSPs share one world frame; multiplayer maps have one). Vertices come from each BSP's Lbsp, whose lighting picks each mesh's Gen3Lighting (lighting.md §1.3).
// The tag reads, vertices, collision and decorators are laid out on workers (Start); materials, models and objects are made on the main thread (Build), BSP by BSP as each is ready.
static class StructureBspBuilder
{
	// Decorators (grass, ferns, rocks; Gen3Materials draws their dctr sets); they're heavy (Valhalla 1.5 M triangles, 010_jungle more), so this switches them off.
	public static bool BuildDecorators = true;

	// How many BSPs are laid out at once (campaign maps have several).
	static int Parallelism => Math.Clamp( Environment.ProcessorCount / 2, 1, 4 );

	public static void Build( Gen3Mount mount, CacheFile cache, List<Model> models ) => Build( mount, cache, models, Start( mount, cache ) );

	// Starts laying out the level on workers, each read inside the mount's Read so shutdown waits for it. plan: the scene's scenario plan, for the decorators' sun (read here, on the calling thread).
	public static Prepared Start( Gen3Mount mount, CacheFile cache, ScenarioPlan plan = null, CancellationToken cancel = default, uint? bspMask = null )
	{
		var sun = BuildDecorators ? DecoratorSunOf( mount, cache, plan ) : null;
		var header = Task.Run( () => mount.Read( () => PrepareLevel( mount, cache, sun, bspMask, cancel ) ), cancel );
		return new Prepared( header );
	}

	// The level being laid out: Header once every BSP is read and the triangles they share are found, then each BSP's own task.
	internal sealed class Prepared( Task<Level> header )
	{
		public Task<Level> Header { get; } = header;

		// Keeps a failed or abandoned layout from reporting an unobserved exception.
		public void Observe()
		{
			_ = Header.ContinueWith( static t =>
			{
				if ( t.IsCompletedSuccessfully )
				{
					foreach ( var bsp in t.Result.Bsps )
						_ = bsp?.ContinueWith( static b => _ = b.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default );
				}
				else
					_ = t.Exception;
			}, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default );
		}
	}

	internal sealed record Level( ScenarioStructureBsps Scenario, ScenarioStructureBsp[] References, Task<PreparedBsp>[] Bsps );

	// playable: the level's playable space (LevelNavMesh.PlayableBounds), whose outside collision is kept off the navmesh; null keeps it all.
	public static void Build( Gen3Mount mount, CacheFile cache, List<Model> models, Prepared prepared, BBox? playable = null )
	{
		var level = prepared.Header.GetAwaiter().GetResult();
		for ( var i = 0; i < level.Bsps.Length; i++ )
		{
			var reference = level.References[i];
			try
			{
				var bsp = level.Bsps[i].GetAwaiter().GetResult();
				level.Bsps[i] = null;
				BuildBsp( mount, cache, bsp, models, playable );
			}
			catch ( Exception e )
			{
				level.Bsps[i] = null;
				mount.Logger.Warning( e, $"Couldn't build {reference.Bsp}: {e.Message}" );
			}
		}
	}

	static Level PrepareLevel( Gen3Mount mount, CacheFile cache, DecoratorSun? sun, uint? bspMask, CancellationToken cancel )
	{
		var scenario = new ScenarioStructureBsps( cache );
		var materialNames = Gen3Surfaces.MaterialNames( cache );
		// Every BSP's geometry first, to find the triangles several draw (see SharedTriangles).
		var loaded = new List<Loaded>();
		foreach ( var reference in bspMask is { } mask ? scenario.BspsInMask( mask ) : scenario.SceneBsps )
		{
			cancel.ThrowIfCancellationRequested();
			if ( reference.Bsp is null || reference.Lightmap is null )
				continue;
			try
			{
				var bsp = new StructureBspTag( reference.Bsp );
				var lightmapBsp = new LightmapBspTag( reference.Lightmap );
				var geometry = lightmapBsp.Geometry();
				if ( !geometry.Load() )
				{
					mount.Logger.Warning( $"{reference.Bsp}: its lightmap BSP's geometry is stripped" );
					continue;
				}
				var resources = bsp.LoadResources();
				if ( resources?.Collision is { } collision )
					Gen3SoftSurfaces.Add( collision, Gen3SoftSurfaces.VehicleMaximum( cache ), Halo3Mount.WorldScale );
				loaded.Add( new Loaded( reference, bsp, lightmapBsp, geometry, resources ) );
			}
			catch ( Exception e )
			{
				mount.Logger.Warning( e, $"Couldn't load {reference.Bsp}: {e.Message}" );
			}
		}

		var dropped = new Dictionary<int, HashSet<SharedTriangles.Key>>();
		try
		{
			dropped = SharedTriangles.Find( loaded.Select( l => new SharedTriangles.Source( l.Reference.Index, l.Bsp, l.Geometry, l.Resources?.Collision, l.Resources?.Definitions ) ).ToList(), out var shared );
			if ( shared > 0 )
				mount.Logger.Info( $"{cache.Name}: {shared} triangles drawn by more than one BSP, each now by the one it faces into" );
		}
		catch ( Exception e )
		{
			mount.Logger.Warning( e, $"{cache.Name}: couldn't look for triangles BSPs share: {e.Message}" );
		}

		var vmf = Vmf( cache, new ScenarioTag( cache.Scenario ) );

		// The scene loads every BSP, so seams two of them close are open, as in Halo while both are loaded (120_halo's Warthog run door).
		var openSeams = StructureSeams.Shared( loaded.Select( l => l.Bsp.Seams ) );

		var gate = new SemaphoreSlim( Parallelism );
		var bsps = new Task<PreparedBsp>[loaded.Count];
		for ( var i = 0; i < loaded.Count; i++ )
		{
			var one = loaded[i];
			var droppedHere = dropped.GetValueOrDefault( one.Reference.Index );
			bsps[i] = Task.Run( async () =>
			{
				await gate.WaitAsync( cancel ).ConfigureAwait( false );
				try
				{
					return mount.Read( () => PrepareBsp( scenario, one, droppedHere, openSeams, materialNames, sun, vmf ) );
				}
				finally
				{
					gate.Release();
				}
			}, cancel );
		}

		return new Level( scenario, loaded.Select( l => l.Reference ).ToArray(), bsps );
	}

	// The baked cube map dynamic environment maps reflect: a cluster's own (its first), an instance's own or else the nearest of the cluster it sits in.
	// The index names a scenario cube map point and, as far as the maps show, the image of the same number in the BSP's cubemaps bitmap; a few maps (Construct, Zanzibar) have fewer images than points, where an index past the images takes the nearest point's image that is within them (unverified against MCC).
	internal static Func<StructureCubemap, Gen3Cubemap> Cubemaps( ScenarioStructureBsps scenario, ScenarioStructureBsp reference )
	{
		var images = reference.Cubemaps is null ? 0 : BitmapTag.ImagesOf( reference.Cubemaps ).Count;
		var points = scenario.CubemapPoints;
		return cubemap =>
		{
			if ( cubemap is null || images == 0 )
				return null;
			var index = cubemap.Index;
			if ( index < 0 || index >= images )
			{
				index = -1;
				var best = float.MaxValue;
				for ( var k = 0; k < Math.Min( images, points.Count ); k++ )
				{
					var d = System.Numerics.Vector3.DistanceSquared( points[k], cubemap.Position );
					if ( d < best )
						(best, index) = (d, k);
				}
				if ( index < 0 )
					return null;
			}
			return new Gen3Cubemap( reference.Cubemaps, index );
		};
	}

	internal static StructureCubemap InstanceCubemap( StructureBspTag bsp, StructureInstance instance ) =>
		instance.Cubemaps.FirstOrDefault() ?? bsp.ClusterAt( instance.BoundingCenter )?.Cubemaps.MinBy( c => System.Numerics.Vector3.DistanceSquared( c.Position, instance.BoundingCenter ) );

	// The name StructureBspBuilder gives a level material (shared with the decals drawn on it, Gen3DecalBuilder); cubemap is null for a shader that doesn't reflect one (Gen3Materials.UsesDynamicCubemap).
	internal static string MaterialName( string modelName, TagEntry shader, Gen3Lighting lighting, Gen3Cubemap cubemap ) =>
		$"{modelName}/{Halo3Mount.ResourcePath( shader.Path )}_{lighting.ToString().ToLowerInvariant()}{(cubemap is null ? "" : $"_cube{cubemap.Index}")}.vmat";

	// The sun the decorators are lit by, from the shown sky's model (MCC takes the camera cluster's sky; multiplayer maps have one).
	static DecoratorSun? DecoratorSunOf( Gen3Mount mount, CacheFile cache, ScenarioPlan plan )
	{
		try
		{
			if ( plan is null )
			{
				var scenario = new ScenarioTag( cache.Scenario );
				plan = new ScenarioPlan( scenario, ScenarioObjectsBuilder.ShownBspMask( scenario ) );
			}
			return plan.Sky is { } sky && plan.Model( plan.Object( sky.Object )?.Model )?.RenderModel is { } mode ? DecoratorSun.FromSkyModel( mode ) : null;
		}
		catch ( Exception e )
		{
			mount.Logger.Warning( e, $"Couldn't read {cache.Name}'s decorator sun: {e.Message}" );
			return null;
		}
	}

	sealed record Loaded( ScenarioStructureBsp Reference, StructureBspTag Bsp, LightmapBspTag LightmapBsp, RenderGeometry Geometry, StructureBspResources Resources );

	// A drawn group of a cluster's or instance's mesh (one BSP material, opaque or transparent) with only the vertices its triangles use; Water when it carries water parameters and is tessellated.
	internal sealed record PreparedPart( int Material, Gen3Lighting Lighting, Gen3Cubemap Cubemap, bool Transparent, bool Water, Gen3Vertex[] Vertices, int[] Indices, BBox Bounds, AnalyticLight? AnalyticLight = null );

	internal sealed record PreparedBsp( ScenarioStructureBsp Reference, StructureBspTag Bsp, List<PreparedPart> Parts, CollisionLists Collision, List<PreparedDecoratorSet> Decorators );

	internal sealed record CollisionLists( List<Vector3> Vertices, List<int> Indices, List<string> Materials, List<bool> Open, List<bool> WalkThrough );

	// One BSP's CPU work: every cluster's and instance's groups, the collision and the decorators. Any thread.
	static PreparedBsp PrepareBsp( ScenarioStructureBsps scenario, Loaded loaded, HashSet<SharedTriangles.Key> dropped, HashSet<int> openSeams, List<string> materialNames, DecoratorSun? sun, VmfBake vmf )
	{
		var (reference, bsp, lightmapBsp, geometry, resources) = loaded;
		var wetness = bsp.Tag.Cache.Game.StaticLighting == Gen3StaticLighting.DualVmf ? WetnessBspTag.ForBsp( bsp.Tag.Cache, reference.Index ) : null;
		var layout = new LevelLayout( bsp, geometry, wetness ) { Dropped = dropped };
		var Cubemap = Cubemaps( scenario, reference );

		foreach ( var cluster in bsp.Clusters )
		{
			if ( cluster.Mesh < 0 || cluster.Mesh >= geometry.Meshes.Count )
				continue;

			var mesh = geometry.Meshes[cluster.Mesh];
			var (lighting, lightmapTexCoords, vertexLighting) = BspSurfaceLighting.Cluster( geometry, mesh, lightmapBsp, cluster.Index, vmf );
			layout.Add( cluster.Mesh, mesh, -1, null, null, LightingOf( lighting ), lightmapTexCoords, vertexLighting, Cubemap( cluster.Cubemaps.FirstOrDefault() ), clusterIndex: cluster.Index );
		}

		if ( resources is not null )
		{
			foreach ( var instance in bsp.Instances )
			{
				if ( instance.NotForRender || instance.Definition < 0 || instance.Definition >= resources.Definitions.Count )
					continue;

				var definition = resources.Definitions[instance.Definition];
				if ( definition.Mesh < 0 || definition.Mesh >= geometry.Meshes.Count )
					continue;

				var mesh = geometry.Meshes[definition.Mesh];
				var compressed = definition.Compression >= 0 && definition.Compression < geometry.Compression.Count;
				var compression = compressed ? geometry.Compression[definition.Compression] : GeometryCompression.Identity;
				var (lighting, lightmapTexCoords, vertexLighting) = BspSurfaceLighting.Instance( geometry, lightmapBsp, instance, vmf );
				var analytic = QuantizeAnalytic( BspSurfaceLighting.InstanceAnalyticLight( lightmapBsp, instance, vmf ) );
				layout.Add( definition.Mesh, mesh, compressed ? definition.Compression : -1, compression, instance, LightingOf( lighting ), lightmapTexCoords, vertexLighting, Cubemap( InstanceCubemap( bsp, instance ) ), analytic );
			}
		}

		var collision = Collision( bsp, resources, openSeams, materialNames );
		var decorators = BuildDecorators ? PrepareDecorators( bsp, sun ) : null;
		return new PreparedBsp( reference, bsp, layout.Parts, collision, decorators );
	}

	// Quantizes a point stli light direction lightly so nearby indoor instances share materials.
	static AnalyticLight? QuantizeAnalytic( AnalyticLight? light )
	{
		if ( light is not { } al ) return null;
		static float Q( float v ) => MathF.Round( v * 20f ) * 0.05f;
		var d = new System.Numerics.Vector3( Q( al.Direction.X ), Q( al.Direction.Y ), Q( al.Direction.Z ) );
		if ( d.LengthSquared() > 1e-6f ) d = System.Numerics.Vector3.Normalize( d );
		return new AnalyticLight( d, al.Intensity );
	}

	// One BSP's objects from its layout: the collision and opaque aggregates under the BSP's object, then its decorators, then its transparent parts. Main thread.
	static void BuildBsp( Gen3Mount mount, CacheFile cache, PreparedBsp prepared, List<Model> models, BBox? playable )
	{
		var reference = prepared.Reference;
		var path = Halo3Mount.ResourcePath( reference.Bsp.Path );
		var name = System.IO.Path.GetFileName( path );
		var lightmap = Gen3Lightmap.ForBsp( mount, reference.Lightmap );
		var builder = new LevelBuilder( mount, mount.BuiltName( path ), prepared.Bsp, lightmap );
		foreach ( var part in prepared.Parts )
			builder.Add( part );

		var (collision, farCollision, openCollision, walkThrough, aggregates) = builder.Create( prepared.Collision, playable );
		if ( collision is not null || farCollision is not null || openCollision is not null || walkThrough is not null || aggregates.Count > 0 )
		{
			var go = new GameObject( true, name );
			go.Tags.Add( ZoneSetSwitcher.BspTag( reference.Index ) );
			if ( collision is not null )
			{
				go.Tags.Add( "world" );
				models.Add( collision );
				var collider = go.AddComponent<ModelCollider>();
				collider.Model = collision;
				collider.Static = true;
			}
			if ( farCollision is not null )
			{
				models.Add( farCollision );
				var far = new GameObject( go, true, "far collision" );
				far.Tags.Add( "world" );
				far.Tags.Add( LevelNavMesh.ExcludedTag );
				var farCollider = far.AddComponent<ModelCollider>();
				farCollider.Model = farCollision;
				farCollider.Static = true;
			}
			if ( openCollision is not null )
				models.Add( openCollision );
			AcousticCollision.Add( go, openCollision );
			if ( walkThrough is not null )
				models.Add( walkThrough );
			WalkThroughCollision.Add( go, walkThrough );

			// The opaque level as s&box draws compiled scenes: an aggregate per material, each cluster's and instance's triangles a fragment that the GPU culls on its own (by the view and by what's in front of it) and draws in one indirect draw.
			foreach ( var (model, fragments) in aggregates )
			{
				models.Add( model );
				var aggregate = new GameObject( go, true, System.IO.Path.GetFileNameWithoutExtension( model.Name ) ).AddComponent<AggregateRenderer>();
				aggregate.Model = model;
				aggregate.Fragments = fragments;
				// The level's shadows are baked into its lightmaps; only objects cast into the sun's shadow map (Gen3SunLight).
				aggregate.RenderType = ModelRenderer.ShadowRenderType.Off;
			}
		}

		if ( prepared.Decorators is not null )
			AddDecorators( mount, mount.BuiltName( path ), name, prepared.Decorators, lightmap, models, reference.Index );

		// Transparent parts are models of their own so they sort back to front with everything else (as Halo2/StructureBspModel.BuildTransparent).
		foreach ( var transparent in builder.Transparent )
		{
			models.Add( transparent );
			var transparentRenderer = new GameObject( true, $"{name} transparent" ).AddComponent<ModelRenderer>();
			transparentRenderer.GameObject.Tags.Add( ZoneSetSwitcher.BspTag( reference.Index ) );
			transparentRenderer.Model = transparent;
			transparentRenderer.RenderType = ModelRenderer.ShadowRenderType.Off;
		}
	}

	// A decorator set's instances laid out: each group (a cluster's instances) a fragment, each instance a copy of its type's subpart of the set's model.
	internal sealed record PreparedDecoratorSet( int Set, TagEntry Tag, DecoratorSetTag SetTag, List<AggregateFragment<DecoratorVertex>> Fragments );

	sealed record DecoratorModel( GeometryMesh Mesh, GeometryVertices Vertices, ushort[] Indices );

	// The BSP's decorators, null when it has none. Any thread.
	// Light = E / pi with only the L0 term: c0 = light / 0.282095, per vertex where the set's render shader adds the sun (DecoratorSun.Light).
	static List<PreparedDecoratorSet> PrepareDecorators( StructureBspTag bsp, DecoratorSun? sun )
	{
		if ( StructureBspDecorators.Load( bsp ) is not { Groups.Count: > 0 } decorators )
			return null;

		var sets = new List<PreparedDecoratorSet>();
		foreach ( var bySet in decorators.Groups.GroupBy( g => g.Set ) )
		{
			var setTag = decorators.Sets.ElementAtOrDefault( bySet.Key );
			var set = setTag is null ? null : new DecoratorSetTag( setTag );
			if ( DecoratorModelOf( set ) is not { } s )
				continue;
			var renderShader = set.RenderShader;
			var reach = set.UsesReachShaders();
			var contrast = set.Contrast();
			var sunLit = sun is not null && (reach || renderShader is DecoratorSetTag.SunShader or DecoratorSetTag.ShadedShader);
			var light = sun.GetValueOrDefault();

			var fragments = new List<AggregateFragment<DecoratorVertex>>();
			var vertices = new List<DecoratorVertex>();
			var indices = new List<int>();
			var bounds = new BBox( Vector3.Zero, Vector3.Zero );
			// Each type's subpart as its vertices in first use and its triangles over them, the same for every instance of the type.
			var types = new (int[] Vertices, int[] Indices)?[s.Mesh.Subparts.Length];

			DecoratorGroup current = null;
			void EndFragment()
			{
				if ( indices.Count > 0 )
					fragments.Add( new AggregateFragment<DecoratorVertex>( vertices.ToArray(), indices.ToArray(), bounds ) );
				vertices.Clear();
				indices.Clear();
			}

			foreach ( var group in bySet )
			{
				foreach ( var instance in group.Instances )
				{
					if ( group != current )
					{
						EndFragment();
						current = group;
					}

					if ( instance.Type >= s.Mesh.Subparts.Length )
						continue;

					var (used, triangles) = types[instance.Type] ??= TypeLayout( s, instance.Type );
					var orientation = instance.Orientation;
					var center = (Vector3)instance.Position * Halo3Mount.WorldScale;
					var sh0 = new Vector4( (Vector3)instance.Light / 0.282095f, 0 );
					var first = vertices.Count;
					foreach ( var i in used )
					{
						var world = instance.Transform( s.Vertices.Positions[i] );
						var position = (Vector3)world * Halo3Mount.WorldScale;
						var normal = System.Numerics.Vector3.Transform( s.Vertices.Normals[i], orientation );
						bounds = vertices.Count == 0 ? new BBox( position, position ) : bounds.AddPoint( position );
						Vector4 vertexSh0;
						Color32 sunShare = default;
						if ( !sunLit )
						{
							vertexSh0 = sh0;
						}
						else if ( reach )
						{
							var (ambient, sunTerm) = light.LightReachSplit( renderShader, instance, normal, world - instance.Position, contrast.Offset, contrast.Scale );
							var total = ambient + sunTerm;
							vertexSh0 = new Vector4( (Vector3)total / 0.282095f, 0 );
							static byte Share( float sVal, float tVal ) => tVal > 1e-5f ? (byte)Math.Clamp( (int)MathF.Round( sVal / tVal * 255f ), 0, 255 ) : (byte)0;
							sunShare = new Color32( Share( sunTerm.X, total.X ), Share( sunTerm.Y, total.Y ), Share( sunTerm.Z, total.Z ), 255 );
						}
						else
						{
							vertexSh0 = new Vector4( (Vector3)light.Light( renderShader, instance, normal, world - instance.Position ) / 0.282095f, 0 );
						}
						vertices.Add( new DecoratorVertex
						{
							Position = position,
							Normal = normal,
							Tangent = new Color32( 255, 0, 0, 255 ),
							TexCoord = s.Vertices.TexCoords[i],
							Center = new Vector2( center.x, center.y ),
							Sh0 = vertexSh0,
							DecalTexCoords = sunShare,
						} );
					}
					foreach ( var k in triangles )
						indices.Add( first + k );
				}
			}

			EndFragment();
			if ( fragments.Count > 0 )
				sets.Add( new PreparedDecoratorSet( bySet.Key, setTag, set, fragments ) );
		}
		return sets;
	}

	static (int[] Vertices, int[] Indices) TypeLayout( DecoratorModel s, int type )
	{
		var subpart = s.Mesh.Subparts[type];
		var count = s.Vertices.Count;
		var remap = new int[count];
		Array.Fill( remap, -1 );
		var used = new List<int>();
		var triangles = new List<int>();
		int Vertex( int i )
		{
			if ( remap[i] < 0 )
			{
				remap[i] = used.Count;
				used.Add( i );
			}
			return remap[i];
		}
		foreach ( var (a, b, c) in RenderGeometry.Triangles( s.Indices, subpart.IndexStart, subpart.IndexCount, s.Mesh.IndexBufferType ) )
		{
			if ( a >= count || b >= count || c >= count )
				continue;
			triangles.Add( Vertex( a ) );
			triangles.Add( Vertex( b ) );
			triangles.Add( Vertex( c ) );
		}
		return (used.ToArray(), triangles.ToArray());
	}

	static DecoratorModel DecoratorModelOf( DecoratorSetTag set )
	{
		if ( set is not { RenderModel: { } renderModel } )
			return null;

		var model = new RenderModelTag( renderModel );
		var geometry = model.Geometry();
		var instanceMesh = model.InstanceMeshIndex();
		if ( !geometry.Load() || instanceMesh < 0 || instanceMesh >= geometry.Meshes.Count )
			return null;

		var mesh = geometry.Meshes[instanceMesh];
		if ( geometry.Vertices( mesh, DecoratorSetTag.ModelCompression( geometry ) ) is not { Count: > 0 } vertices )
			return null;
		return new DecoratorModel( mesh, vertices, geometry.Indices( mesh ) );
	}

	// The BSP's decorators, batched: aggregates per decorator set (one material), each of its groups (a cluster's instances) a fragment the GPU culls on its own, each instance a copy of its type's subpart of the set's model, lit by its own light as constant SH.
	// The material's g_vDecoratorFade is the set's fade distances as MCC draws them (DecoratorSetTag.MccFade): halo3_shader fades an instance's alpha from the first to the second (horizontally from the camera, by the instance's position in LightmapTexCoord) and drops its vertices once the fade is below the cutoff.
	static void AddDecorators( Gen3Mount mount, string modelName, string name, List<PreparedDecoratorSet> sets, Gen3Lightmap lightmap, List<Model> models, int bspIndex )
	{
		var parent = new GameObject( true, $"{name} decorators" );
		parent.Tags.Add( ZoneSetSwitcher.BspTag( bspIndex ) );
		foreach ( var set in sets )
		{
			var material = mount.Materials.Create( $"{modelName}/{Halo3Mount.ResourcePath( set.Tag.Path )}.vmat", set.Tag, Gen3Lighting.PerVertex, lightmap );
			if ( material is null )
				continue;

			var (fadeStart, fadeEnd) = set.SetTag.MccFade();
			if ( fadeEnd > fadeStart && (fadeStart > 0 || set.SetTag.UsesReachShaders()) )
				material.SetParam( "g_vDecoratorFade", new Vector2( fadeStart, fadeEnd ) * Halo3Mount.WorldScale );

			var part = 0;
			foreach ( var (model, infos) in Aggregates( $"{modelName}_decorators_{set.Set}", material, set.Fragments, DecoratorMeshVertices ) )
			{
				models.Add( model );
				var aggregate = new GameObject( parent, true, $"{System.IO.Path.GetFileName( set.Tag.Path )} {part++}" ).AddComponent<AggregateRenderer>();
				aggregate.Model = model;
				aggregate.Fragments = infos;
				aggregate.RenderType = ModelRenderer.ShadowRenderType.Off;
			}
		}
	}

	// Vertices per decorator mesh; a set with more gets several aggregates.
	public const int DecoratorMeshVertices = 1 << 20;

	// The vertex of decorator meshes: Gen3Vertex's layout with the parts decorators don't use packed small (80 bytes, not 144); LightmapTexCoord carries the instance's position (x, y) for the distance cull.
	[System.Runtime.InteropServices.StructLayout( System.Runtime.InteropServices.LayoutKind.Sequential )]
	internal struct DecoratorVertex
	{
		[VertexLayout.Position] public Vector3 Position;
		[VertexLayout.Normal] public Vector3 Normal;
		[VertexLayout.Tangent] public Color32 Tangent;
		[VertexLayout.TexCoord( 0 )] public Vector2 TexCoord;
		[VertexLayout.TexCoord( 1 )] public Vector2 Center;
		[VertexLayout.TexCoord( 4 )] public Vector4 Sh0;
		[VertexLayout.TexCoord( 5 )] public Color32 Sh1;
		[VertexLayout.TexCoord( 6 )] public Color32 Sh2;
		[VertexLayout.TexCoord( 7 )] public Color32 Sh3;
		// Gen3Vertex's decal u/v, always zero: halo3_shader reads them in every unskinned draw.
		[VertexLayout.TexCoord( 8 )] public Color32 DecalTexCoords;
		[VertexLayout.TexCoord( 9 )] public Color32 DecalTexCoord2;
	}

	// Reach's inputs to its BSP light: the per-vertex direction table and the sky's lighting (its sun the analytic light); null where the map's light isn't vMF.
	internal static VmfBake Vmf( CacheFile cache, ScenarioTag scenario )
	{
		if ( cache.Game.StaticLighting != Gen3StaticLighting.DualVmf )
			return null;
		LightProbe sky = null;
		try
		{
			sky = ScenarioObjectsBuilder.SkyLighting( scenario );
		}
		catch ( Exception )
		{
			// Without a readable sky model nothing has an analytic light.
		}
		return new VmfBake( ReachVmf.Directions( cache ), sky, ReachAnalyticLights.For( cache ) );
	}

	// The lighting path of a cluster's or instance's lighting (BspSurfaceLighting).
	internal static Gen3Lighting LightingOf( DecalSurfaceLighting lighting ) => lighting switch
	{
		DecalSurfaceLighting.PerPixel => Gen3Lighting.PerPixel,
		DecalSurfaceLighting.PerVertex => Gen3Lighting.PerVertex,
		_ => Gen3Lighting.Unlit,
	};

	// The structure collision BSP and every instance's own that isn't render only (placed by the instance), with each triangle's global material name, whether sound passes through it (AcousticCollision: the structure's surfaces without a material, the sky's, or flagged invisible; instances' are all solid) and whether it's an instance without the collidable flag (WalkThroughCollision).
	// Structure faces closing an open seam are left out.
	static CollisionLists Collision( StructureBspTag bsp, StructureBspResources resources, HashSet<int> openSeams, List<string> materialNames )
	{
		var vertices = new List<Vector3>();
		var indices = new List<int>();
		var materials = new List<string>();
		var open = new List<bool>();
		var walkThrough = new List<bool>();
		if ( resources is null )
			return new CollisionLists( vertices, indices, materials, open, walkThrough );

		string MaterialName( int collisionMaterial )
		{
			if ( collisionMaterial < 0 || collisionMaterial >= bsp.CollisionMaterials.Count )
				return null;
			var global = bsp.CollisionMaterials[collisionMaterial].GlobalMaterial;
			return global >= 0 && global < materialNames.Count ? materialNames[global] : null;
		}

		bool IsOpenSeam( int collisionMaterial ) =>
			openSeams is { Count: > 0 } && collisionMaterial >= 0 && collisionMaterial < bsp.CollisionMaterials.Count && bsp.CollisionMaterials[collisionMaterial] is { ClosesSeam: true } material && openSeams.Contains( material.Seam );

		void Add( CollisionBsp collision, StructureInstance instance )
		{
			var surfaces = new List<CollisionSurface>();
			var triangles = collision.Triangles( surfaces );
			var first = vertices.Count;
			foreach ( var v in collision.Vertices )
				vertices.Add( (Vector3)(instance is null ? v : instance.Transform( v )) * Halo3Mount.WorldScale );

			// A mirroring instance turns its triangles inside out; keep them facing out.
			var mirrored = instance is { IsMirrored: true };
			for ( var i = 0; i + 2 < triangles.Count; i += 3 )
			{
				var surface = surfaces[i / 3];
				if ( instance is null && IsOpenSeam( surface.Material ) )
					continue;
				indices.Add( first + triangles[i] );
				indices.Add( first + triangles[mirrored ? i + 2 : i + 1] );
				indices.Add( first + triangles[mirrored ? i + 1 : i + 2] );
				materials.Add( MaterialName( surface.Material ) );
				open.Add( instance is null && ((surface.Flags & AcousticCollision.InvisibleFlag) != 0 || surface.Material < 0 || surface.Material >= bsp.CollisionMaterials.Count) );
				walkThrough.Add( instance is { Collidable: false } );
			}
		}

		if ( resources.Collision is not null )
			Add( resources.Collision, null );

		foreach ( var instance in bsp.Instances )
		{
			if ( !instance.RenderOnly && instance.Definition >= 0 && instance.Definition < resources.Definitions.Count )
				Add( resources.Definitions[instance.Definition].Collision, instance );
		}

		return new CollisionLists( vertices, indices, materials, open, walkThrough );
	}

	// Lays out a BSP's meshes on any thread: each drawn group of a cluster or placed instance with only the vertices it uses (tessellated where it's water), in the order Build makes their materials.
	sealed class LevelLayout( StructureBspTag bsp, RenderGeometry geometry, WetnessBspTag wetness = null )
	{
		public List<PreparedPart> Parts { get; } = new();

		// Triangles another BSP draws instead (see SharedTriangles).
		public HashSet<SharedTriangles.Key> Dropped { get; init; }

		// Decoded vertices per mesh and compression: placed instances of one definition share its mesh.
		readonly Dictionary<(int Mesh, int Compression), GeometryVertices> _decoded = new();

		// Whether a BSP material's shader blends, looked up once per material.
		readonly Dictionary<int, bool> _blended = new();
		bool BlendedMaterial( int index )
		{
			if ( index < 0 || index >= bsp.Materials.Count )
				return false;
			if ( !_blended.TryGetValue( index, out var blended ) )
				_blended[index] = blended = Gen3Materials.IsBlended( bsp.Materials[index] );
			return blended;
		}

		// A scratch map from a mesh vertex to its place in a part, valid where its stamp is the current part's.
		int[] _remap = [];
		int[] _stamp = [];
		int _part;

		// A cluster (instance null, world vertices) or a placed instance's mesh; vertexLighting has one entry per vertex, or a single one for the whole mesh; cubemap is the baked cube map its dynamic environment maps reflect.
		// compressionIndex: the instance definition's compression, -1 for the identity (clusters, and definitions without one).
		public void Add( int meshIndex, GeometryMesh mesh, int compressionIndex, GeometryCompression? compression, StructureInstance instance, Gen3Lighting lighting, System.Numerics.Vector2[] lightmapTexCoords, VertexLighting[] vertexLighting, Gen3Cubemap cubemap, AnalyticLight? analyticLight = null, int clusterIndex = -1 )
		{
			System.Numerics.Vector3 Place( System.Numerics.Vector3 p ) => instance?.Transform( p ) ?? p;
			if ( !_decoded.TryGetValue( (meshIndex, compressionIndex), out var source ) )
				_decoded[(meshIndex, compressionIndex)] = source = geometry.Vertices( mesh, compression );
			if ( source is not { Count: > 0 } )
				return;

			Gen3Vertex[] vertices = null;
			System.Numerics.Vector4[] water = null;
			var waterRead = false;
			var mirrored = instance is { IsMirrored: true };
			// Water parts (flag 8) draw as transparent whatever their type (Valhalla's are type 3, opaque non-shadowing): blended, with their per-vertex water parameters. So do parts whose shader blends.
			foreach ( var group in mesh.Parts.Where( p => p.IsDrawn ).GroupBy( p => (p.Material, p.IsTransparent || p.IsWater || BlendedMaterial( p.Material )) ) )
			{
				var (materialIndex, transparent) = group.Key;
				if ( materialIndex < 0 || materialIndex >= bsp.Materials.Count )
					continue;

				// Halo 3 winds front faces counter-clockwise, as s&box does.
				var indices = new List<int>();
				foreach ( var part in group )
				{
					foreach ( var (a, b, c) in geometry.Triangles( mesh, part ) )
					{
						if ( a >= source.Count || b >= source.Count || c >= source.Count )
							continue;
						if ( Dropped is { Count: > 0 } && Dropped.Contains( SharedTriangles.KeyOf( Place( source.Positions[a] ), Place( source.Positions[b] ), Place( source.Positions[c] ) ) ) )
							continue;
						indices.Add( a );
						indices.Add( mirrored ? c : b );
						indices.Add( mirrored ? b : c );
					}
				}

				// A material Build can't make drops the group there.
				if ( indices.Count == 0 || bsp.Materials[materialIndex] is null )
					continue;

				vertices ??= Vertices( source, instance, lightmapTexCoords, vertexLighting, wetness, clusterIndex );

				// Water carries its depth, global shape texture coordinate and displacement scale per vertex in Sh3 (unused with per-pixel lightmaps), for halo3_shader's water, and is tessellated for its displacement.
				// Only the mesh's water is: a dry transparent part beside it (all its parameters zero, not flagged water, its shader not displaced) draws as it is.
				if ( transparent && lighting != Gen3Lighting.PerVertex )
				{
					if ( !waterRead )
					{
						water = geometry.WaterParameters( mesh, vertices.Length );
						waterRead = true;
					}
					if ( water is not null && IsWater( group, indices, water, materialIndex ) )
					{
						var (tessellated, tessellatedIndices) = TessellateWater( vertices, water, indices );
						Parts.Add( new PreparedPart( materialIndex, lighting, cubemap, true, true, tessellated, tessellatedIndices, BoundsOf( tessellated ), analyticLight ) );
						continue;
					}
				}

				var (used, usedIndices) = Compact( vertices, indices );
				Parts.Add( new PreparedPart( materialIndex, lighting, cubemap, transparent, false, used, usedIndices, BoundsOf( used ), analyticLight ) );
			}
		}

		bool IsWater( IEnumerable<GeometryPart> parts, List<int> indices, System.Numerics.Vector4[] water, int materialIndex )
		{
			if ( parts.Any( p => p.IsWater ) )
				return true;
			foreach ( var i in indices )
			{
				if ( water[i] != System.Numerics.Vector4.Zero )
					return true;
			}
			return Gen3Materials.WaterDisplacementReach( bsp.Materials[materialIndex] ) > 0;
		}

		// The part's vertices in first use and its triangles over them.
		(Gen3Vertex[], int[]) Compact( Gen3Vertex[] vertices, List<int> indices )
		{
			if ( _remap.Length < vertices.Length )
			{
				_remap = new int[vertices.Length];
				_stamp = new int[vertices.Length];
				_part = 0;
			}
			var part = ++_part;
			var used = new List<Gen3Vertex>();
			var compacted = new int[indices.Count];
			for ( var i = 0; i < indices.Count; i++ )
			{
				var v = indices[i];
				if ( _stamp[v] != part )
				{
					_stamp[v] = part;
					_remap[v] = used.Count;
					used.Add( vertices[v] );
				}
				compacted[i] = _remap[v];
			}
			return (used.ToArray(), compacted);
		}

		// Every vertex of a compacted or tessellated part is used, so these are its triangles' bounds.
		static BBox BoundsOf( Gen3Vertex[] vertices ) => BBox.FromPoints( vertices.Select( v => v.Position ) );

		// Water triangles each split into WaterTessellation^2, as MCC's water draws them, so its vertex shader can displace the surface. A new vertex is shared by what it lies on in the source mesh: a corner by its vertex, an edge point by the edge's two vertices (computed from them in one order), an inner point by its triangle; shared edges can't crack, and vertices the source keeps apart at one position (lightmap and texture seams) stay apart.
		const int WaterTessellation = 15;

		// Points of one source triangle's grid, (n - i - j, i, j) / n for i + j <= n.
		const int GridPoints = (WaterTessellation + 1) * (WaterTessellation + 2) / 2;

		static int GridIndex( int i, int j ) => i * (WaterTessellation + 1) - i * (i - 1) / 2 + j;

		static (Gen3Vertex[], int[]) TessellateWater( Gen3Vertex[] vertices, System.Numerics.Vector4[] water, List<int> indices )
		{
			const int n = WaterTessellation;
			var triangles = indices.Count / 3;

			// Exactly what's made: each triangle's (n - 1)(n - 2) / 2 inner points, n - 1 per distinct edge and the distinct corners.
			var corners = new int[vertices.Length];
			Array.Fill( corners, -1 );
			var cornerCount = 0;
			var distinctEdges = new HashSet<(int, int)>();
			for ( var t = 0; t + 2 < indices.Count; t += 3 )
			{
				int a = indices[t], b = indices[t + 1], c = indices[t + 2];
				foreach ( var v in (ReadOnlySpan<int>)[a, b, c] )
				{
					if ( corners[v] == -1 )
					{
						corners[v] = -2;
						cornerCount++;
					}
				}
				distinctEdges.Add( (Math.Min( a, b ), Math.Max( a, b )) );
				distinctEdges.Add( (Math.Min( b, c ), Math.Max( b, c )) );
				distinctEdges.Add( (Math.Min( a, c ), Math.Max( a, c )) );
			}
			Array.Fill( corners, -1 );

			var output = new Gen3Vertex[triangles * (n - 1) * (n - 2) / 2 + distinctEdges.Count * (n - 1) + cornerCount];
			var outputCount = 0;
			var outputIndices = new int[triangles * n * n * 3];
			var written = 0;
			var edges = new Dictionary<(int, int, int), int>( distinctEdges.Count * (n - 1) );
			var grid = new int[GridPoints];

			// The vertex with its water parameters in Sh3.
			Gen3Vertex Source( int i )
			{
				var v = vertices[i];
				v.Sh3 = new Vector4( water[i].X, water[i].Y, water[i].Z, water[i].W );
				return v;
			}

			// The weighted sum of up to three source vertices, in the order given; the tangent keeps the first's sign.
			int Make( int count, int i0, float w0, int i1, float w1, int i2, float w2 )
			{
				var r = new Gen3Vertex();
				var tangent = Vector4.Zero;
				var normal = Vector3.Zero;
				for ( var k = 0; k < count; k++ )
				{
					var (i, weight) = k == 0 ? (i0, w0) : k == 1 ? (i1, w1) : (i2, w2);
					var v = Source( i );
					r.Position += v.Position * weight;
					normal += v.Normal * weight;
					tangent += v.Tangent * weight;
					r.TexCoord += v.TexCoord * weight;
					r.LightmapTexCoord += v.LightmapTexCoord * weight;
					r.Sh0 += v.Sh0 * weight;
					r.Sh1 += v.Sh1 * weight;
					r.Sh2 += v.Sh2 * weight;
					r.Sh3 += v.Sh3 * weight;
				}
				r.Normal = normal.Normal;
				r.Tangent = new Vector4( new Vector3( tangent.x, tangent.y, tangent.z ).Normal, vertices[i0].Tangent.w );
				if ( outputCount == output.Length )
					Array.Resize( ref output, Math.Max( 16, output.Length * 2 ) );
				output[outputCount] = r;
				return outputCount++;
			}

			// The point (n - i - j, i, j) / n of a triangle (corners a, b, c).
			int At( int a, int b, int c, int i, int j )
			{
				var g = GridIndex( i, j );
				if ( grid[g] >= 0 )
					return grid[g];

				int wa = n - i - j, wb = i, wc = j;
				int made;
				if ( wb == 0 && wc == 0 )
					made = corners[a] >= 0 ? corners[a] : corners[a] = Make( 1, a, 1, 0, 0, 0, 0 );
				else if ( wa == 0 && wc == 0 )
					made = corners[b] >= 0 ? corners[b] : corners[b] = Make( 1, b, 1, 0, 0, 0, 0 );
				else if ( wa == 0 && wb == 0 )
					made = corners[c] >= 0 ? corners[c] : corners[c] = Make( 1, c, 1, 0, 0, 0, 0 );
				else if ( wa == 0 || wb == 0 || wc == 0 )
				{
					// On an edge: by its two vertices, lower index first, and the higher one's weight.
					var (p, wp, q, wq) = wa == 0 ? (b, wb, c, wc) : wb == 0 ? (a, wa, c, wc) : (a, wa, b, wb);
					if ( p > q )
						(p, wp, q, wq) = (q, wq, p, wp);
					if ( !edges.TryGetValue( (p, q, wq), out made ) )
						edges[(p, q, wq)] = made = Make( 2, p, (float)wp / n, q, (float)wq / n, 0, 0 );
				}
				else
					// Inside: this triangle's own.
					made = Make( 3, a, (float)wa / n, b, (float)i / n, c, (float)j / n );
				return grid[g] = made;
			}

			for ( var t = 0; t + 2 < indices.Count; t += 3 )
			{
				int a = indices[t], b = indices[t + 1], c = indices[t + 2];
				Array.Fill( grid, -1 );
				for ( var i = 0; i < n; i++ )
				{
					for ( var j = 0; j < n - i; j++ )
					{
						outputIndices[written++] = At( a, b, c, i, j );
						outputIndices[written++] = At( a, b, c, i + 1, j );
						outputIndices[written++] = At( a, b, c, i, j + 1 );
						if ( j + 1 < n - i )
						{
							outputIndices[written++] = At( a, b, c, i + 1, j );
							outputIndices[written++] = At( a, b, c, i + 1, j + 1 );
							outputIndices[written++] = At( a, b, c, i, j + 1 );
						}
					}
				}
			}

			if ( outputCount != output.Length )
				Array.Resize( ref output, outputCount );
			return (output, written == outputIndices.Length ? outputIndices : outputIndices[..written]);
		}

		static Gen3Vertex[] Vertices( GeometryVertices source, StructureInstance instance, System.Numerics.Vector2[] lightmapTexCoords, VertexLighting[] vertexLighting, WetnessBspTag wetness, int clusterIndex )
		{
			var vertices = new Gen3Vertex[source.Count];
			for ( var i = 0; i < source.Count; i++ )
			{
				var position = source.Positions[i];
				var normal = source.Normals[i];
				var tangent = source.Tangents?[i] ?? System.Numerics.Vector3.UnitX;
				var binormal = source.Binormals?[i] ?? System.Numerics.Vector3.UnitY;
				if ( instance is not null )
				{
					position = instance.Transform( position );
					normal = System.Numerics.Vector3.Normalize( instance.TransformDirection( normal ) );
					tangent = System.Numerics.Vector3.Normalize( instance.TransformDirection( tangent ) );
					binormal = System.Numerics.Vector3.Normalize( instance.TransformDirection( binormal ) );
				}

				var vertex = new Gen3Vertex
				{
					Position = (Vector3)position * Halo3Mount.WorldScale,
					Normal = normal,
					Tangent = Gen3Vertex.Tangent4( normal, tangent, binormal ),
					TexCoord = source.TexCoords[i],
					LightmapTexCoord = lightmapTexCoords is not null && i < lightmapTexCoords.Length ? lightmapTexCoords[i] : default,
				};

				if ( vertexLighting is { Length: > 0 } )
				{
					var sh = vertexLighting[vertexLighting.Length == 1 ? 0 : Math.Min( i, vertexLighting.Length - 1 )];
					vertex.Sh0 = new Vector4( sh.C0, sh.Intensity.X );
					vertex.Sh1 = new Vector4( sh.C1, sh.Intensity.Y );
					vertex.Sh2 = new Vector4( sh.C2, sh.Intensity.Z );
					vertex.Sh3 = new Vector4( sh.C3, 0 );
				}

				// Reach stores per-vertex rain exposure in Sh3.z as dryness (0 wet, 1 sheltered) so unset vertices default to wet.
				if ( wetness is not null )
				{
					var wet = instance is not null ? wetness.InstanceVertex( instance.Index, i ) : wetness.ClusterVertex( clusterIndex, i );
					vertex.Sh3.z = 1f - wet;
				}

				vertices[i] = vertex;
			}

			return vertices;
		}
	}

	// Makes a BSP's materials and models on the main thread from its layout: opaque parts as fragments of an aggregate per material, transparent parts into models of their own, one material per render method, lighting and (where it's reflected) cube map.
	sealed class LevelBuilder( Gen3Mount mount, string modelName, StructureBspTag bsp, Gen3Lightmap lightmap )
	{
		readonly Dictionary<(int, Gen3Lighting, Gen3Cubemap, AnalyticLight?), Material> _materials = new();
		// Each material's triangles of a cluster or placed instance, with only the vertices they use.
		readonly Dictionary<Material, List<AggregateFragment<Gen3Vertex>>> _fragments = new();
		// The opaque parts drawn, for a level without Halo's collision.
		readonly List<PreparedPart> _opaque = new();

		public List<Model> Transparent { get; } = new();

		Material MaterialFor( int index, Gen3Lighting lighting, Gen3Cubemap cubemap, AnalyticLight? analyticLight )
		{
			var shader = bsp.Materials[index];
			if ( cubemap is not null && !Gen3Materials.UsesDynamicCubemap( shader ) )
				cubemap = null;
			if ( _materials.TryGetValue( (index, lighting, cubemap, analyticLight), out var material ) )
				return material;

			var matName = MaterialName( modelName, shader, lighting, cubemap );
			if ( analyticLight is not null )
				matName = matName.Replace( ".vmat", $"_al{_materials.Count}.vmat" );
			material = shader is null ? null : mount.Materials.Create( matName, shader, lighting, lightmap, cubemap: cubemap, analyticLight: analyticLight );
			return _materials[(index, lighting, cubemap, analyticLight)] = material;
		}

		public void Add( PreparedPart part )
		{
			if ( MaterialFor( part.Material, part.Lighting, part.Cubemap, part.AnalyticLight ) is not { } material )
				return;

			if ( part.Transparent )
			{
				var bounds = part.Bounds;
				var m = new Mesh( material );
				m.CreateVertexBuffer( part.Vertices.Length, part.Vertices );
				m.CreateIndexBuffer( part.Indices.Length, part.Indices );

				// Displaced water reaches past its flat mesh; s&box copies the frame for its refraction only within its bounds.
				if ( part.Water && Gen3Materials.WaterDisplacementReach( bsp.Materials[part.Material] ) is > 0 and var reach )
					bounds = bounds.Grow( reach * Halo3Mount.WorldScale );
				m.Bounds = bounds;

				Transparent.Add( Model.Builder.WithName( $"{modelName}_transparent_{Transparent.Count}.vmdl" ).AddMesh( m ).Create().HoldMaterial( material ) );
				return;
			}

			if ( !_fragments.TryGetValue( material, out var fragments ) )
				_fragments[material] = fragments = new();
			fragments.Add( new AggregateFragment<Gen3Vertex>( part.Vertices, part.Indices, part.Bounds ) );
			_opaque.Add( part );
		}

		// The level's collision model, Halo's collision or the drawn geometry when the BSP has none (null if neither has any), its part outside the playable space (null if none), the parts of Halo's that sound passes through and that only shots hit (null if none), and the opaque aggregates.
		public (Model Collision, Model FarCollision, Model OpenCollision, Model WalkThrough, List<(Model Model, List<AggregateFragmentInfo> Fragments)> Aggregates) Create( CollisionLists collision, BBox? playable )
		{
			var aggregates = new List<(Model, List<AggregateFragmentInfo>)>();
			foreach ( var (material, fragments) in _fragments )
				aggregates.AddRange( Aggregates( $"{modelName}_aggregate_{aggregates.Count}", material, fragments, int.MaxValue ) );

			var (vertices, indices, materials, open, walkThroughTriangles) = collision;
			Model openCollision = null;
			Model walkThrough = null;
			if ( indices.Count == 0 )
			{
				// Only now the drawn triangles: a level with Halo's collision never needs them.
				vertices = new List<Vector3>();
				indices = new List<int>();
				foreach ( var part in _opaque )
				{
					var first = vertices.Count;
					foreach ( var v in part.Vertices )
						vertices.Add( v.Position );
					foreach ( var i in part.Indices )
						indices.Add( first + i );
				}
				materials = Enumerable.Repeat<string>( null, indices.Count / 3 ).ToList();
			}
			else
			{
				var (walkIndices, walkMaterials) = AcousticCollision.Split( indices, materials, walkThroughTriangles );
				if ( walkIndices.Count > 0 )
				{
					open = open.Where( ( _, t ) => !walkThroughTriangles[t] ).ToList();
					var walkBuilder = Model.Builder.WithName( $"{modelName}_walk_through_collision.vmdl" );
					walkBuilder.AddCollisionMesh( vertices, walkIndices, mount.Surfaces.AddSurfaces( walkBuilder, walkMaterials ) );
					walkThrough = walkBuilder.Create();
				}

				var (openIndices, openMaterials) = AcousticCollision.Split( indices, materials, open );
				if ( openIndices.Count > 0 )
				{
					var openBuilder = Model.Builder.WithName( $"{modelName}_open_collision.vmdl" );
					openBuilder.AddCollisionMesh( vertices, openIndices, mount.Surfaces.AddSurfaces( openBuilder, openMaterials ) );
					openCollision = openBuilder.Create();
				}
			}
			if ( indices.Count == 0 )
				return (null, null, openCollision, walkThrough, aggregates);

			Model farCollision = null;
			if ( playable is { } bounds && LevelNavMesh.Split( vertices, indices, materials, bounds ) is { } split )
			{
				var farBuilder = Model.Builder.WithName( $"{modelName}_far_collision.vmdl" );
				farBuilder.AddCollisionMesh( vertices, split.Far, mount.Surfaces.AddSurfaces( farBuilder, split.FarMaterials ) );
				farBuilder.AddTraceMesh( vertices, split.Far );
				farCollision = farBuilder.Create();
				if ( split.Near.Count == 0 )
					return (null, farCollision, openCollision, walkThrough, aggregates);
				(indices, materials) = (split.Near, split.NearMaterials);
			}

			var builder = Model.Builder.WithName( $"{modelName}.vmdl" );
			builder.AddCollisionMesh( vertices, indices, mount.Surfaces.AddSurfaces( builder, materials ) );
			builder.AddTraceMesh( vertices, indices );
			return (builder.Create(), farCollision, openCollision, walkThrough, aggregates);
		}
	}
}
