using System.Runtime.InteropServices;
using Blam.Halo2;
using Blam.Halo2.Tags;

namespace Sandbox.Mounting.Blam.Halo2;

/// <summary>
/// A render model vertex: <see cref="HaloVertex"/> plus what Halo 2's PRT shaders light it with.
/// </summary>
[StructLayout( LayoutKind.Sequential )]
struct Halo2ModelVertex
{
	[VertexLayout.Position] public Vector3 Position;
	[VertexLayout.Normal] public Vector3 Normal;
	[VertexLayout.Tangent] public Vector4 Tangent;
	[VertexLayout.TexCoord( 0 )] public Vector2 TexCoord;
	[VertexLayout.TexCoord( 1 )] public Vector2 LightmapTexCoord;

	/// <summary>
	/// The lightmap's incoming light direction (world space) of baked scenery (<see cref="ModelLighting.Baked"/>),
	/// zero elsewhere.
	/// </summary>
	[VertexLayout.TexCoord( 4 )] public Vector3 IncidentLight;

	/// <summary>
	/// The lightmap colour of baked scenery and of the few sections lit per vertex, which the prt_lightmap and
	/// prt_scarab templates add to the PRT light (zero elsewhere).
	/// </summary>
	[VertexLayout.TexCoord( 5 )] public Vector3 LightmapColor;

	/// <summary>
	/// The vertex's radiance transfer, 9 spherical harmonic coefficients in model space (<see cref="RenderModelPrt"/>):
	/// what the PRT templates dot the object's light into. Vertices the PRT data doesn't cover get an unshadowed
	/// surface's (<see cref="SphericalHarmonics.CosineTransfer"/>).
	/// </summary>
	[VertexLayout.TexCoord( 6 )] public Vector3 PrtTransferA;
	[VertexLayout.TexCoord( 7 )] public Vector3 PrtTransferB;
	[VertexLayout.TexCoord( 8 )] public Vector3 PrtTransferC;
}

/// <summary>
/// <see cref="Halo2ModelVertex"/> plus up to four nodes a render model vertex is weighted to.
/// </summary>
[StructLayout( LayoutKind.Sequential )]
struct Halo2SkinnedVertex
{
	[VertexLayout.Position] public Vector3 Position;
	[VertexLayout.Normal] public Vector3 Normal;
	[VertexLayout.Tangent] public Vector4 Tangent;
	[VertexLayout.TexCoord( 0 )] public Vector2 TexCoord;
	[VertexLayout.TexCoord( 1 )] public Vector2 LightmapTexCoord;
	[VertexLayout.TexCoord( 4 )] public Vector3 IncidentLight;
	[VertexLayout.TexCoord( 5 )] public Vector3 LightmapColor;
	[VertexLayout.TexCoord( 6 )] public Vector3 PrtTransferA;
	[VertexLayout.TexCoord( 7 )] public Vector3 PrtTransferB;
	[VertexLayout.TexCoord( 8 )] public Vector3 PrtTransferC;

	[VertexLayout.BlendIndices] public Color32 BlendIndices;
	[VertexLayout.BlendWeight] public Color32 BlendWeights;
}

/// <summary>
/// Turns a Halo 2 render model into an s&amp;box model: every region's permutations at their highest level of
/// detail, a skeleton from its nodes in their default pose with the vertices skinned to it, markers as
/// attachments, and one mesh per material of each section.
/// </summary>
/// <remarks>
/// <para>Models are built per <c>hlmt</c> (model tag), the way the Halo CE mount builds per gbxmodel: the
/// <c>hlmt</c> is what objects point at, and it holds the variants (which permutation each region shows,
/// and which ones it may hide) besides the render model, collision, animations and physics. Regions with a
/// choice to make become body groups (<see cref="ModelPermutations.Groups"/>): one choice per permutation, named
/// after it, and "none" where a variant may hide the region, the model's default variant's choice first (the
/// one s&amp;box shows by default), so game code picks <c>SetBodyGroup( "head", "johnson" )</c> and the scene sets
/// each placed object's picks the same way. Every LOD distance is pinned out of reach: body group choices only go
/// to LOD 0.</para>
///
/// <para>Render model vertices are already in model space in the default pose, for every geometry class,
/// so skinning them to the default pose leaves the model as it is without a skeleton: rigid sections go
/// to their rigid node, rigid boned and skinned vertices to their nodes through the section's node map.
/// Single node models (most scenery) stay static meshes.</para>
///
/// <para>Collision: the drawn geometry as a trace mesh, and as the physics mesh for models with a collision
/// model, so objects Halo lets you walk through stay non-solid. Default choices only. A crate's model has Halo's
/// own physics and collision models instead (<see cref="PhysicsModelBodies"/>).</para>
/// </remarks>
static class RenderModelBuilder
{
	/// <summary>
	/// A section's baked lighting (<see cref="LightmapTag.SceneryLighting"/>): incident directions and colours per
	/// vertex, either one empty when there are none.
	/// </summary>
	public delegate (ArraySegment<System.Numerics.Vector3> IncidentDirections, ArraySegment<System.Numerics.Vector3> Colors) SectionLighting( int section, int vertexCount );

	/// <summary>LOD switch distance no view reaches.</summary>
	public const float NeverSwitchDistance = 1e7f;

	// Precomputed geometry, skeleton, animations, markers, variant colours and collision ready to commit on the main thread.
	public sealed class Prepared
	{
		public string Name;
		public string MaterialBase;
		public RenderModelTag Model;
		public ModelLighting Lighting;
		public bool VariantColors;
		public bool Camouflaged;
		public bool Skinned;
		public bool Grouped;
		public IReadOnlyList<string> Functions;
		public List<PreparedChoice> Choices;
		public List<Vector3> CollisionVertices;
		public List<int> CollisionIndices;
		public PreparedVariantColors Variants;
		public string[] Bones;
		public Transform[] Pose;
		public List<Halo2ModelAnimations.PreparedAnimation> Animations;
		public List<PreparedMarker> Markers;
		public PhysicsModelPlan Physics;
		public PhysicsModelBodies.PreparedTraceMesh PhysicsTrace;
		public CollisionHulls.Prepared CollisionHulls;
		public bool FallbackCollisionMesh;
		public List<Vector3[]> MeshHulls;
		public float Scale;
	}

	// One region choice's decoded parts ready to turn into meshes on the main thread.
	public sealed record PreparedChoice( RenderModelTag Model, RegionChoices Group, int Choice, string ChoiceName, List<PreparedPart> Parts );
	public sealed record PreparedPart( int MaterialIndex, List<Halo2SkinnedVertex> Vertices, List<Halo2ModelVertex> Unskinned, List<int> Indices, BBox Bounds );
	public readonly record struct PreparedMarker( string Name, Vector3 Position, Rotation Rotation, string Bone );
	public sealed record PreparedVariantColors( HashSet<int> TintedIndices, System.Numerics.Vector3?[] DefaultColors, List<(string Name, string Key, System.Numerics.Vector3?[] Colors)> Variants );

	// Decodes a Halo 2 render model, its animations, markers, variant colours and collision into plain data off the main thread.
	public static Prepared Prepare( string name, RenderModelTag model, ModelTag hlmt, float scale, ModelLighting lighting, bool collision = true,
		SectionLighting baked = null, string materialBase = null, (int Region, int Material)? layer = null,
		bool variantColors = false, bool camouflaged = false, PhysicsModelPlan physics = null, bool meshHulls = false )
	{
		var skinned = HasSkeleton( model ) || Halo2ModelAnimations.NeedsSkeleton( model, hlmt );
		var groups = BodyGroups( model, hlmt ).ToDictionary( g => g.Region );
		var defaults = hlmt is null ? null : ModelPermutations.Likeliest( model, ModelPermutations.DefaultVariant( hlmt ) );
		var collisionVertices = new List<Vector3>();
		var collisionIndices = new List<int>();
		materialBase ??= System.IO.Path.ChangeExtension( name, null );
		var functions = lighting == ModelLighting.Object ? ShaderFunctions.Slots( model.Materials ) : null;
		var choicesList = new List<PreparedChoice>();
		var hasAnyPart = false;

		for ( var r = 0; r < model.Regions.Count; r++ )
		{
			if ( layer is { } only && only.Region != r )
				continue;

			var region = model.Regions[r];
			groups.TryGetValue( r, out var group );

			// Regions without a choice show the default variant's permutation (the first, or none).
			var shown = defaults?[r] ?? 0;
			var choices = group?.Permutations ?? (shown >= 0 && shown < region.Permutations.Count ? [shown] : []);
			ModelParts.PrepareRegion( choicesList, model, region, choices, group, skinned,
				( permutation, section ) => ReadVertices( section, model, scale, permutation.HighestSection, permutation.HighestLevel,
					baked?.Invoke( permutation.HighestSection, section.VertexCount ) ?? default ),
				layer?.Material,
				( choice, vertices, indices ) =>
				{
					hasAnyPart = true;
					if ( choice == 0 && collision )
					{
						var collisionBase = collisionVertices.Count;
						collisionVertices.AddRange( vertices.Select( v => v.Position ) );
						collisionIndices.AddRange( indices.Select( i => collisionBase + i ) );
					}
				} );
		}

		if ( !hasAnyPart && collisionIndices.Count == 0 )
			return null;

		var variants = variantColors && hlmt is not null ? PrepareVariantColors( model, hlmt ) : null;
		var pose = DefaultPose( model, scale );
		string[] bones = null;
		List<Halo2ModelAnimations.PreparedAnimation> animations = null;
		if ( skinned )
		{
			bones = global::Blam.UniqueBoneNames.Of( model.Nodes.Select( n => n.Name ) );
			animations = Halo2ModelAnimations.Prepare( model, hlmt, scale );
		}

		var markers = PrepareMarkers( model, bones, pose, scale );

		var animated = skinned && animations is { Count: > 0 };
		if ( physics is null && animated && bones is not null && hlmt is not null && IsMachineModel( hlmt ) && PhysicsModelPlan.For( hlmt ) is { Bodies.Count: > 0 } machinePhysics
			&& machinePhysics.Bodies.Any( b => b.Shapes.Count > 0 && b.RenderNode >= 0 && b.RenderNode < bones.Length ) )
		{
			physics = machinePhysics;
		}

		PhysicsModelBodies.PreparedTraceMesh physicsTrace = null;
		CollisionHulls.Prepared collisionHulls = null;
		var fallbackCollisionMesh = false;
		List<Vector3[]> preparedMeshHulls = null;
		if ( physics is not null )
		{
			if ( CollisionModelTag.IsCollisionModel( hlmt.CollisionModel ) )
				physicsTrace = PhysicsModelBodies.PrepareTraceMesh( new CollisionModelTag( hlmt.CollisionModel ), model, pose, scale );
		}
		else if ( collisionIndices.Count > 0 )
		{
			if ( CollisionModelTag.IsCollisionModel( hlmt?.CollisionModel ) )
				collisionHulls = PrepareCollisionHulls( new CollisionModelTag( hlmt.CollisionModel ), model, bones, pose, scale, allowMeshFallback: !animated );

			if ( collisionHulls is null && hlmt?.CollisionModel is { Address: not 0 } )
				fallbackCollisionMesh = true;
			else if ( collisionHulls is null && meshHulls )
				preparedMeshHulls = PrepareMeshHulls( model, defaults, scale );
		}

		return new Prepared
		{
			Name = name,
			MaterialBase = materialBase,
			Model = model,
			Lighting = lighting,
			VariantColors = variantColors,
			Camouflaged = camouflaged,
			Skinned = skinned,
			Grouped = groups.Count > 0,
			Functions = functions,
			Choices = choicesList,
			CollisionVertices = collisionVertices,
			CollisionIndices = collisionIndices,
			Variants = variants,
			Bones = bones,
			Pose = pose,
			Animations = animations,
			Markers = markers,
			Physics = physics,
			PhysicsTrace = physicsTrace,
			CollisionHulls = collisionHulls,
			FallbackCollisionMesh = fallbackCollisionMesh,
			MeshHulls = preparedMeshHulls,
			Scale = scale,
		};
	}

	// Creates materials, meshes, physics bodies and the final s&box Model on the main thread from prepared data.
	public static Model BuildPrepared( Prepared prepared, Dictionary<int, Material> materials = null )
	{
		var builder = Model.Builder.WithName( prepared.Name );
		materials ??= new Dictionary<int, Material>();
		var allVertices = new List<Halo2SkinnedVertex>();
		var parts = new ModelParts( builder, prepared.MaterialBase, prepared.Lighting, prepared.VariantColors, prepared.Camouflaged, prepared.Grouped )
		{
			Functions = prepared.Functions,
		};

		foreach ( var choice in prepared.Choices )
		{
			parts.AddPreparedChoice( materials, choice, prepared.Skinned,
				( index, vertices, drawn ) =>
				{
					if ( index == 0 && prepared.Skinned && drawn )
						allVertices.AddRange( vertices );
				} );
		}

		if ( parts.Count == 0 && prepared.CollisionIndices.Count == 0 )
			return null;

		if ( prepared.Grouped )
		{
			for ( var lod = 1; lod < 8; lod++ )
				builder.WithLodDistance( lod, NeverSwitchDistance );
		}

		List<Material> variantMaterials = null;
		if ( prepared.Variants is not null )
			variantMaterials = ApplyVariantColors( builder, prepared.Model, prepared.Variants, materials, parts.Used, prepared.MaterialBase, prepared.Lighting, prepared.Camouflaged, parts.Functions );

		if ( prepared.Skinned )
		{
			AddBones( builder, prepared.Model.Nodes, prepared.Bones, prepared.Pose, allVertices );
			Halo2ModelAnimations.Apply( builder, prepared.Animations );
		}

		ApplyMarkers( builder, prepared.Markers );

		if ( prepared.Physics is not null )
		{
			PhysicsModelBodies.AddPrepared( builder, prepared.Physics, prepared.Bones, prepared.Pose, prepared.Scale, prepared.PhysicsTrace );
		}
		else if ( prepared.CollisionIndices.Count > 0 )
		{
			if ( prepared.CollisionHulls is not null )
				CollisionHulls.Apply( builder, prepared.CollisionHulls, m => ThreadSafe.IsMainThread ? Halo2Surfaces.Get( m ) : null );
			else if ( prepared.FallbackCollisionMesh )
				builder.AddCollisionMesh( prepared.CollisionVertices, prepared.CollisionIndices );
			else if ( prepared.MeshHulls is not null )
				ApplyMeshHulls( builder, prepared.MeshHulls );
			builder.AddTraceMesh( prepared.CollisionVertices, prepared.CollisionIndices );
		}

		var built = builder.Create().HoldMaterials( variantMaterials is null ? parts.Used : parts.Used.Concat( variantMaterials ) );
		if ( prepared.Lighting == ModelLighting.Object )
			MovingObjectLights.RegisterModel( built, prepared.Name, firstPerson: false );
		return built;
	}

	/// <param name="name">The model's resource name; materials are named below it.</param>
	/// <param name="hlmt">The model tag the render model came from, for its variants and collision model; null for a bare render model (the sky).</param>
	/// <param name="scale">s&amp;box units per world unit.</param>
	/// <param name="baked">For <see cref="ModelLighting.Baked"/>: each section's lighting.</param>
	/// <param name="materials">Materials by the model's material index, to share between models built the same
	/// way (one per baked placement); filled as they're made.</param>
	/// <param name="materialBase">The resource name materials are named below (default: <paramref name="name"/>'s).</param>
	/// <param name="layer">Only this region's parts with this material (one of <see cref="Layers"/>); null for all.</param>
	/// <param name="variantColors">Give the model's variants' change colours (<see cref="AddVariantColors"/>).</param>
	/// <param name="camouflaged">The camouflaged variant (<see cref="CamoModelLoader"/>): opaque templates get
	/// halo2_opaque_camo.shader.</param>
	/// <param name="physics">Halo's physics for the model (<see cref="PhysicsModelBodies"/>) in place of the drawn geometry's collision.</param>
	public static Model Build( string name, RenderModelTag model, ModelTag hlmt, float scale, ModelLighting lighting, bool collision = true,
		SectionLighting baked = null, Dictionary<int, Material> materials = null, string materialBase = null, (int Region, int Material)? layer = null,
		bool variantColors = false, bool camouflaged = false, PhysicsModelPlan physics = null, bool meshHulls = false ) =>
		Prepare( name, model, hlmt, scale, lighting, collision, baked, materialBase, layer, variantColors, camouflaged, physics, meshHulls ) is { } prepared
			? BuildPrepared( prepared, materials )
			: null;

	// A biped's model refitted onto s&box's human skeleton as a player model (see PlayerBody), or null when its skeleton doesn't fit.
	public static Model BuildPlayer( string name, RenderModelTag model, ModelTag hlmt, float scale, Sandbox.Diagnostics.Logger log, string defaultVariant = null )
	{
		var pose = DefaultPose( model, scale );
		var body = PlayerBody.Create( model.Nodes.Select( n => n.Name ).ToArray(), model.Nodes.Select( n => n.Parent ).ToArray(), pose, log );
		if ( body is null )
			return null;

		var variant = hlmt is null ? null : !string.IsNullOrEmpty( defaultVariant ) ? hlmt.FindVariant( defaultVariant ) : ModelPermutations.DefaultVariant( hlmt );
		var defaults = hlmt is null ? null : ModelPermutations.Likeliest( model, variant );
		var materialBase = System.IO.Path.ChangeExtension( name, null );
		var functions = ShaderFunctions.Slots( model.Materials );
		var choicesList = new List<PreparedChoice>();

		for ( var r = 0; r < model.Regions.Count; r++ )
		{
			var region = model.Regions[r];
			var shown = defaults?[r] ?? 0;
			if ( shown < 0 || shown >= region.Permutations.Count )
				continue;

			ModelParts.PrepareRegion( choicesList, model, region, [shown], null, skinned: true,
				( permutation, section ) =>
				{
					var vertices = ReadVertices( section, model, scale, permutation.HighestSection, permutation.HighestLevel, default );
					for ( var i = 0; i < vertices.Count; i++ )
					{
						var v = vertices[i];
						(v.Position, v.Normal, v.Tangent, v.BlendIndices, v.BlendWeights) = body.Refit( v.Position, v.Normal, v.Tangent, v.BlendIndices, v.BlendWeights );
						vertices[i] = v;
					}
					return vertices;
				} );
		}

		var builder = Model.Builder.WithName( name );
		var materials = new Dictionary<int, Material>();
		var allVertices = new List<Halo2SkinnedVertex>();
		var parts = new ModelParts( builder, materialBase, ModelLighting.Object, named: hlmt is not null, camouflaged: false, grouped: false )
		{
			Functions = functions,
		};

		foreach ( var choice in choicesList )
		{
			parts.AddPreparedChoice( materials, choice, skinned: true, ( _, vertices, drawn ) =>
			{
				if ( drawn )
					allVertices.AddRange( vertices );
			} );
		}

		if ( parts.Count == 0 )
			return null;

		List<Material> variantMaterials = null;
		if ( hlmt is not null && PrepareVariantColors( model, hlmt, defaultVariant ) is { } variantColors )
			variantMaterials = ApplyVariantColors( builder, model, variantColors, materials, parts.Used, materialBase, ModelLighting.Object, functions: functions );

		AddBones( builder, body.BoneParents, body.BoneNames, body.BonePose, allVertices );
		body.AddAttachments( builder );
		body.AddHitboxes( builder );
		body.AddPhysics( builder );

		var built = builder.Create().HoldMaterials( variantMaterials is null ? parts.Used : parts.Used.Concat( variantMaterials ) );
		MovingObjectLights.RegisterModel( built, name, firstPerson: false );
		return built;
	}

	static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CacheFile, HashSet<uint>> MachineModels = new();
	static readonly HashSet<string> RegisteredMachineModels = new( StringComparer.OrdinalIgnoreCase );

	// Records a model path used by a machine tag (mach), including models in shared.map referenced by map-local machines.
	public static void MarkMachineModel( string resourcePath )
	{
		if ( string.IsNullOrEmpty( resourcePath ) )
			return;
		lock ( RegisteredMachineModels )
			RegisteredMachineModels.Add( resourcePath );
	}

	// Whether any machine tag (mach) uses this hlmt: moving devices (Zanzibar's wheel and blades, Terminal's train, Ivory Tower's elevator) use their author-crafted Havok phmo shapes instead of fragmented collision BSPs.
	static bool IsMachineModel( ModelTag hlmt )
	{
		if ( hlmt?.Tag is not { } tag )
			return false;

		if ( !string.IsNullOrEmpty( tag.Path ) )
		{
			var path = Halo2Mount.ResourcePath( tag.Path );
			lock ( RegisteredMachineModels )
			{
				if ( RegisteredMachineModels.Contains( path ) )
					return true;
			}
		}

		if ( tag.Cache is not { } cache )
			return false;

		var set = MachineModels.GetValue( cache, static c =>
		{
			var ids = new HashSet<uint>();
			foreach ( var entry in c.Tags )
			{
				if ( entry.Class == MachineTag.Class && entry.Address != 0 && ObjectTag.IsObject( entry ) && new ObjectTag( entry ).Model is { Address: not 0 } m )
					ids.Add( m.Id );
			}
			return ids;
		} );
		return set.Contains( tag.Id );
	}

	// Prepares Halo's collision model off the main thread as per-node bodies with fixed joints when skinned, or one model-space body without a skeleton.
	static CollisionHulls.Prepared PrepareCollisionHulls( CollisionModelTag collision, RenderModelTag model, string[] bones, Transform[] pose, float scale, bool allowMeshFallback = true )
	{
		var bsps = collision.Regions.Select( r => r.Permutations.FirstOrDefault() ).Where( p => p is not null ).SelectMany( p => p.Bsps ).Where( b => b.Bsp.Surfaces.Count > 0 ).ToList();
		if ( bsps.Count == 0 )
			return null;

		var materials = collision.ReadMaterials();
		string MaterialOf( CollisionSurface surface ) => surface.Material >= 0 && surface.Material < materials.Count ? materials[surface.Material] : "";
		var surfaces = new CollisionHulls.SurfaceSlots( StringComparer.OrdinalIgnoreCase );
		var anyMaterial = bsps.Any( b => b.Bsp.Surfaces.Any( s => !string.IsNullOrEmpty( MaterialOf( s ) ) ) );

		// The render node a collision node's BSP moves with, -1 if none matches by name.
		int RenderNode( int node )
		{
			var name = node >= 0 && node < collision.Nodes.Count ? collision.Nodes[node] : null;
			var renderNode = model.Nodes.FirstOrDefault( n => string.Equals( n.Name, name, StringComparison.OrdinalIgnoreCase ) )?.Index ?? -1;
			return renderNode >= 0 && renderNode < pose.Length ? renderNode : collision.Nodes.Count == 1 && pose.Length == 1 ? 0 : -1;
		}

		var preparedBodies = new List<CollisionHulls.PreparedBody>();
		var bodies = new Dictionary<int, int>();
		foreach ( var group in bsps.GroupBy( b => bones is null ? -1 : Math.Max( RenderNode( b.Node ), 0 ) ) )
		{
			var counts = new Dictionary<string, int>( StringComparer.OrdinalIgnoreCase );
			foreach ( var (_, bsp) in group )
			{
				foreach ( var surface in bsp.Surfaces )
				{
					var material = MaterialOf( surface );
					if ( !string.IsNullOrEmpty( material ) )
						counts[material] = counts.GetValueOrDefault( material ) + 1;
				}
			}

			var mainMaterial = counts.Count > 0 ? counts.MaxBy( c => c.Value ).Key : null;
			var bindPose = group.Key >= 0 ? pose[group.Key] : Transform.Zero;
			bodies[group.Key] = bodies.Count;

			var shapes = new List<CollisionHulls.PreparedShape>();
			foreach ( var (node, bsp) in group )
			{
				var renderNode = RenderNode( node );
				var nodePose = renderNode >= 0 ? pose[renderNode] : Transform.Zero;
				Vector3 ToBody( System.Numerics.Vector3 p ) => bindPose.PointToLocal( nodePose.PointToWorld( (Vector3)p * scale ) );
				shapes.Add( CollisionHulls.PrepareShape( bsp.ConvexPieces( CollisionHulls.MaximumHalfEdges ), ToBody, () =>
				{
					var indices = new List<uint>();
					var triangleSurfaces = new List<byte>();
					foreach ( var surface in bsp.Surfaces )
					{
						var material = MaterialOf( surface );
						for ( var i = 1; i + 1 < surface.Corners.Length; i++ )
						{
							indices.AddRange( [(uint)surface.Corners[0], (uint)surface.Corners[i], (uint)surface.Corners[i + 1]] );
							if ( anyMaterial )
								triangleSurfaces.Add( surfaces.Add( material ) );
						}
					}
					return (bsp.Vertices.Select( ToBody ).ToArray(), indices.ToArray(), triangleSurfaces.ToArray());
				}, allowMeshFallback: allowMeshFallback ) );
			}

			preparedBodies.Add( new CollisionHulls.PreparedBody( group.Key >= 0 ? bones[group.Key] : null, group.Key >= 0 ? bindPose : null, mainMaterial, shapes ) );
		}

		var joints = bones is not null ? CollisionHulls.PlanJoints( n => model.Nodes[n].Parent, model.Nodes.Count, bodies, pose ) : [];
		return new CollisionHulls.Prepared( preparedBodies, surfaces.Materials, joints );
	}

	// Collects fallback hull point clouds from each drawn default permutation part off the main thread.
	static List<Vector3[]> PrepareMeshHulls( RenderModelTag model, int[] defaults, float scale )
	{
		var hulls = new List<Vector3[]>();
		for ( var r = 0; r < model.Regions.Count; r++ )
		{
			var region = model.Regions[r];
			var shown = defaults?[r] ?? 0;
			if ( shown < 0 || shown >= region.Permutations.Count )
				continue;

			var permutation = region.Permutations[shown];
			if ( model.GetSection( permutation.HighestSection ) is not { IsEmpty: false } section )
				continue;

			foreach ( var part in section.Parts )
			{
				if ( !part.IsDrawn )
					continue;

				var used = new HashSet<int>();
				foreach ( var (a, b, c) in section.Triangles( part ) )
				{
					used.Add( a );
					used.Add( b );
					used.Add( c );
				}
				if ( used.Count < 4 )
					continue;

				var points = used.Select( i => (Vector3)section.Positions[i] * scale ).ToArray();
				var size = BBox.FromPoints( points ).Size;
				if ( size.x < 0.05f || size.y < 0.05f || size.z < 0.05f )
					continue;

				hulls.Add( points );
			}
		}

		return hulls.Count > 0 ? hulls : null;
	}

	static void ApplyMeshHulls( ModelBuilder builder, List<Vector3[]> hulls )
	{
		var simplify = new PhysicsBodyBuilder.HullSimplify { Method = PhysicsBodyBuilder.SimplifyMethod.QEM, MaxVerts = 32, MaxEdges = 96 };
		var body = builder.AddBody();
		foreach ( var points in hulls )
			body.AddHull( points, simplify: simplify );
	}

	/// <summary>
	/// A model's drawn parts in the order Halo draws them, as (region, material) pairs: region by region, and within
	/// a region's first permutation each material where its first part is. For <see cref="Build"/>'s layer.
	/// </summary>
	public static IEnumerable<(int Region, int Material)> Layers( RenderModelTag model )
	{
		foreach ( var region in model.Regions )
		{
			var permutation = region.Permutations.FirstOrDefault();
			if ( permutation is null || model.GetSection( permutation.HighestSection ) is not { IsEmpty: false } section )
				continue;

			foreach ( var material in section.Parts.Where( p => p.IsDrawn ).Select( p => p.Material ).Distinct() )
				yield return (region.Index, material);
		}
	}

	// Reads variant change colour tables and tinted shader indices off the main thread.
	public static PreparedVariantColors PrepareVariantColors( RenderModelTag model, ModelTag hlmt, string defaultVariant = null )
	{
		var owner = ModelPermutations.ModelOwner( hlmt.Tag );
		if ( owner is null || owner.ChangeColors.Count == 0 || hlmt.Variants.Count == 0 )
			return null;

		var tintedIndices = new HashSet<int>();
		for ( var i = 0; i < model.Materials.Count; i++ )
		{
			if ( model.Materials[i] is { Address: not 0 } shader && shader.Class == ShaderTag.Class
				&& (OpaqueMaterial.UsesChangeColors( new ShaderTag( shader ) ) || TransparentMaterial.UsesChangeColors( new ShaderTag( shader ) )) )
				tintedIndices.Add( i );
		}

		if ( tintedIndices.Count == 0 )
			return null;

		var defaultName = !string.IsNullOrEmpty( defaultVariant ) ? hlmt.FindVariant( defaultVariant )?.Name : ModelPermutations.DefaultVariant( hlmt )?.Name;
		var defaultColors = owner.InitialChangeColors( defaultName, System.Numerics.Vector3.Zero );
		var variants = new List<(string Name, string Key, System.Numerics.Vector3?[] Colors)>();
		var names = new HashSet<string>( StringComparer.OrdinalIgnoreCase ) { "default" };
		foreach ( var variant in hlmt.Variants )
		{
			if ( string.IsNullOrEmpty( variant.Name ) || !names.Add( variant.Name ) )
				continue;

			var colors = owner.InitialChangeColors( variant.Name, System.Numerics.Vector3.Zero );
			var key = string.Join( ";", colors.Select( c => c?.ToString() ?? "-" ) );
			variants.Add( (variant.Name, key, colors) );
		}

		return new PreparedVariantColors( tintedIndices, defaultColors, variants );
	}

	// Commits prepared variant change colours and material groups on the main thread, returning the variant material copies made.
	public static List<Material> ApplyVariantColors( ModelBuilder builder, RenderModelTag model, PreparedVariantColors prepared, Dictionary<int, Material> materials, List<Material> used,
		string materialBase, ModelLighting lighting, bool camouflaged = false, IReadOnlyList<string> functions = null )
	{
		var tinted = materials
			.Where( m => m.Value is not null && used.Contains( m.Value ) && prepared.TintedIndices.Contains( m.Key ) )
			.DistinctBy( m => m.Value )
			.ToList();
		if ( tinted.Count == 0 )
			return null;

		foreach ( var (_, material) in tinted )
			OpaqueMaterial.SetVariantChangeColors( material, prepared.DefaultColors, picked: false );

		// Variants with the same colours share their materials.
		var copies = new Dictionary<string, Material[]>();
		var made = new List<Material>();
		builder.AddMaterialGroup( "default" ).AddMaterials( used.ToArray() );
		foreach ( var (variantName, key, colors) in prepared.Variants )
		{
			if ( !copies.TryGetValue( key, out var group ) )
			{
				copies[key] = group = used.ToArray();
				foreach ( var (index, material) in tinted )
				{
					var shader = model.Materials[index];
					var copy = ModelMaterials.Create( $"{materialBase}/{Halo2Mount.ResourcePath( shader.Path )}_{variantName}.vmat", new ShaderTag( shader ), lighting, named: true, camouflaged: camouflaged,
						functions: functions );
					if ( copy is null )
						continue;

					OpaqueMaterial.SetVariantChangeColors( copy, colors, picked: true );
					group[used.IndexOf( material )] = copy;
					made.Add( copy );
				}
			}

			builder.AddMaterialGroup( variantName ).AddMaterials( group );
		}

		return made;
	}

	/// <summary>
	/// The change colours of the model's variants (an elite's rank: minor blue, major red, zealot gold; Johnson's
	/// dress uniform), for the materials whose templates use them: the default variant's in its materials, for
	/// objects without colours of their own (models a game spawns), and a material group per variant, named after it,
	/// whose copies set that variant's over the object's own. Colours come from the first object using the model
	/// (<see cref="ModelPermutations.ModelOwner"/>), each picked as MCC would for an object created at the origin.
	/// </summary>
	public static void AddVariantColors( ModelBuilder builder, RenderModelTag model, ModelTag hlmt, Dictionary<int, Material> materials, List<Material> used,
		string materialBase, ModelLighting lighting, bool camouflaged = false, IReadOnlyList<string> functions = null )
	{
		if ( PrepareVariantColors( model, hlmt ) is { } prepared )
			ApplyVariantColors( builder, model, prepared, materials, used, materialBase, lighting, camouflaged, functions );
	}

	/// <summary>
	/// The regions that become body groups, with their choices (<see cref="ModelPermutations.Groups"/>), the default
	/// variant's first.
	/// </summary>
	public static IReadOnlyList<RegionChoices> BodyGroups( RenderModelTag model, ModelTag hlmt ) =>
		ModelPermutations.Groups( model, hlmt, hlmt is null ? null : ModelPermutations.DefaultVariant( hlmt ) );

	/// <summary>
	/// The name of a region's body group choice: its permutation's name, or "none" (-1).
	/// </summary>
	public static string ChoiceName( RenderModelRegion region, int permutation ) =>
		permutation < 0 ? NoChoice : string.IsNullOrEmpty( region.Permutations[permutation].Name ) ? $"{permutation}" : region.Permutations[permutation].Name;

	/// <summary>The body group choice of a region that shows nothing.</summary>
	public const string NoChoice = "none";

	/// <summary>
	/// The body group, with one choice, of the parts of a model with body groups that are always drawn. No Halo 2
	/// render model has a region named so.
	/// </summary>
	public const string FixedGroup = "model";

	/// <summary>
	/// Shows a permutation (-1: none) of a body group on a renderer by its choice's name: models built from another
	/// map's copy of the tag may have their choices in another order, or not have the one asked for (left as it is).
	/// </summary>
	public static void SetChoice( ModelRenderer renderer, RenderModelRegion region, int permutation )
	{
		var name = ChoiceName( region, permutation );
		if ( renderer.Model?.Parts.Get( region.Name )?.Choices.Any( c => c.Name == name ) == true )
			renderer.SetBodyGroup( region.Name, name );
	}

	/// <summary>
	/// Models with more than one node get a skeleton, if their nodes come after their parents (bones have
	/// to), as Halo's tools always write them.
	/// </summary>
	static bool HasSkeleton( RenderModelTag model )
	{
		if ( model.Nodes.Count < 2 || model.Nodes.Count > 255 )
			return false;

		for ( var i = 0; i < model.Nodes.Count; i++ )
		{
			if ( model.Nodes[i].Parent >= i )
				return false;
		}

		return true;
	}

	static Rotation ToRotation( System.Numerics.Quaternion q ) => new( q.X, q.Y, q.Z, q.W );

	/// <summary>
	/// The nodes' default pose in model space (s&amp;box units).
	/// </summary>
	public static Transform[] DefaultPose( RenderModelTag model, float scale ) =>
		model.DefaultPose().Select( p => new Transform( (Vector3)p.Translation * scale, ToRotation( p.Rotation ) ) ).ToArray();

	/// <param name="sectionIndex">The section's index in the model and <paramref name="level"/> the level of detail
	/// it's drawn at, which pick its PRT data.</param>
	/// <param name="baked">The section's baked lighting, or empty.</param>
	public static List<Halo2SkinnedVertex> ReadVertices( GeometrySection section, RenderModelTag model, float scale, int sectionIndex, int level,
		(ArraySegment<System.Numerics.Vector3> IncidentDirections, ArraySegment<System.Numerics.Vector3> Colors) baked )
	{
		var transfer = model.HasPrt ? model.Prt?.Transfer( sectionIndex, level, section.VertexCount ) : null;
		const int n = RenderModelPrt.CoefficientCount;

		var nodeCount = Math.Max( 1, model.Nodes.Count );
		int Node( int raw )
		{
			var node = section.NodeMap is { } map ? raw < map.Length ? map[raw] : 0 : raw;
			return node < nodeCount ? node : 0;
		}

		var rigidNode = section.RigidNode >= 0 && section.RigidNode < nodeCount ? section.RigidNode : 0;
		var vertices = new List<Halo2SkinnedVertex>( section.VertexCount );
		for ( var i = 0; i < section.VertexCount; i++ )
		{
			var normal = section.Normals?[i] ?? System.Numerics.Vector3.UnitZ;
			var tangent = section.Tangents?[i] ?? System.Numerics.Vector3.UnitX;
			var binormal = section.Binormals?[i] ?? System.Numerics.Vector3.UnitY;

			var indices = new Color32( (byte)rigidNode, 0, 0, 0 );
			var weights = new Color32( 255, 0, 0, 0 );
			if ( section.NodeIndices is { } nodes && section.NodeWeights is { } w )
			{
				// Weights are out of 255 and sum to 254-256; the first takes up the difference.
				int w0 = w[i * 4], w1 = w[i * 4 + 1], w2 = w[i * 4 + 2], w3 = w[i * 4 + 3];
				w0 = Math.Clamp( 255 - w1 - w2 - w3, 0, 255 );
				indices = new Color32( (byte)Node( nodes[i * 4] ), (byte)Node( nodes[i * 4 + 1] ), (byte)Node( nodes[i * 4 + 2] ), (byte)Node( nodes[i * 4 + 3] ) );
				weights = new Color32( (byte)w0, (byte)w1, (byte)w2, (byte)w3 );
			}

			ReadOnlySpan<float> t = transfer is null ? SphericalHarmonics.CosineTransfer( normal ) : transfer.AsSpan( i * n, n );
			vertices.Add( new Halo2SkinnedVertex
			{
				Position = (Vector3)section.Positions[i] * scale,
				Normal = normal,
				Tangent = HaloVertex.Tangent4( normal, tangent, binormal ),
				TexCoord = section.TexCoords?[i] ?? default,
				IncidentLight = baked.IncidentDirections.Array is null ? default : (Vector3)baked.IncidentDirections[i],
				LightmapColor = baked.Colors.Array is not null ? (Vector3)baked.Colors[i] : section.VertexColors?[i] ?? default,
				PrtTransferA = new Vector3( t[0], t[1], t[2] ),
				PrtTransferB = new Vector3( t[3], t[4], t[5] ),
				PrtTransferC = new Vector3( t[6], t[7], t[8] ),
				BlendIndices = indices,
				BlendWeights = weights,
			} );
		}

		return vertices;
	}

	public static Halo2ModelVertex Unskinned( Halo2SkinnedVertex v ) => new()
	{
		Position = v.Position,
		Normal = v.Normal,
		Tangent = v.Tangent,
		TexCoord = v.TexCoord,
		IncidentLight = v.IncidentLight,
		LightmapColor = v.LightmapColor,
		PrtTransferA = v.PrtTransferA,
		PrtTransferB = v.PrtTransferB,
		PrtTransferC = v.PrtTransferC,
	};

	public static Mesh EmptyMesh( string name, Material material )
	{
		var mesh = new Mesh( name, material );
		mesh.CreateVertexBuffer( 3, new List<HaloVertex> { default, default, default } );
		mesh.CreateIndexBuffer( 3, new List<int> { 0, 1, 2 } );
		mesh.Bounds = new BBox( Vector3.Zero, Vector3.Zero );
		return mesh;
	}

	/// <summary>
	/// Adds the nodes as bones, parents first, each bounded by the vertices it moves (a skinned model's
	/// render bounds are its bones' bounds in their current pose).
	/// </summary>
	public static void AddBones( ModelBuilder builder, IReadOnlyList<RenderModelNode> nodes, string[] names, Transform[] pose, List<Halo2SkinnedVertex> vertices ) =>
		AddBones( builder, nodes.Select( n => n.Parent ).ToArray(), names, pose, vertices );

	public static void AddBones( ModelBuilder builder, IReadOnlyList<int> parents, string[] names, Transform[] pose, List<Halo2SkinnedVertex> vertices )
	{
		var bounds = new BBox?[names.Length];
		void Include( int bone, int weight, Vector3 position )
		{
			if ( weight == 0 || bone >= names.Length )
				return;

			var point = pose[bone].PointToLocal( position );
			bounds[bone] = bounds[bone] is { } box ? box.AddPoint( point ) : new BBox( point, point );
		}

		foreach ( var v in vertices )
		{
			Include( v.BlendIndices.r, v.BlendWeights.r, v.Position );
			Include( v.BlendIndices.g, v.BlendWeights.g, v.Position );
			Include( v.BlendIndices.b, v.BlendWeights.b, v.Position );
			Include( v.BlendIndices.a, v.BlendWeights.a, v.Position );
		}

		for ( var i = 0; i < names.Length; i++ )
		{
			var parent = parents[i];
			builder.AddBone( names[i], pose[i].Position, pose[i].Rotation, bounds[i] ?? new BBox( Vector3.Zero, Vector3.Zero ), parent < 0 ? null : names[parent] );
		}
	}

	// Collects attachment names and transforms from a render model without touching ModelBuilder.
	public static List<PreparedMarker> PrepareMarkers( RenderModelTag model, string[] bones, Transform[] pose, float scale, HashSet<string> taken = null )
	{
		taken ??= new HashSet<string>( bones ?? [], StringComparer.OrdinalIgnoreCase );
		var counts = new Dictionary<string, int>( StringComparer.OrdinalIgnoreCase );
		var markers = new List<PreparedMarker>();
		foreach ( var marker in model.Markers )
		{
			if ( string.IsNullOrEmpty( marker.Name ) )
				continue;

			var n = counts.GetValueOrDefault( marker.Name );
			counts[marker.Name] = n + 1;
			var name = n == 0 ? marker.Name : $"{marker.Name}_{n}";
			if ( !taken.Add( name ) && !taken.Add( name = $"{name}_marker" ) )
				continue;

			var node = marker.Node >= 0 && marker.Node < pose.Length ? marker.Node : 0;
			var local = new Transform( (Vector3)marker.Translation * scale, ToRotation( marker.Rotation ) );
			if ( bones is not null )
			{
				markers.Add( new PreparedMarker( name, local.Position, local.Rotation, bones[node] ) );
			}
			else
			{
				var world = pose.Length > 0 ? pose[node].ToWorld( local ) : local;
				markers.Add( new PreparedMarker( name, world.Position, world.Rotation, null ) );
			}
		}

		return markers;
	}

	// Commits prepared markers as attachments to a ModelBuilder.
	public static void ApplyMarkers( ModelBuilder builder, IReadOnlyList<PreparedMarker> markers )
	{
		foreach ( var marker in markers )
		{
			if ( marker.Bone is not null )
				builder.AddAttachment( marker.Name, marker.Position, marker.Rotation, marker.Bone );
			else
				builder.AddAttachment( marker.Name, marker.Position, marker.Rotation );
		}
	}

	/// <summary>
	/// Markers as attachments, on their node's bone (or placed by the node's default pose in a model
	/// without a skeleton). Markers sharing a name (a weapon's several muzzle flashes) are numbered from
	/// the second on: <c>muzzle_flash</c>, <c>muzzle_flash_1</c>...
	/// </summary>
	// A marker named like a bone (the chief's head marker, which H2's first person camera rule measures) is <name>_marker, since an attachment can't share a bone's name.
	// bones holds each node's bone name (null without a skeleton), taken the names in use (default: the bones'), filled as markers are added.
	public static void AddMarkers( ModelBuilder builder, RenderModelTag model, string[] bones, Transform[] pose, float scale, HashSet<string> taken = null ) =>
		ApplyMarkers( builder, PrepareMarkers( model, bones, pose, scale, taken ) );
}

// Render models' drawn parts as meshes of a model being built: a mesh per section and material, each material made once per shader.
// A template's other passes are copies of the mesh, added in Halo's order: z prepass, the material's pass, the later ones.
sealed class ModelParts( ModelBuilder builder, string materialBase, ModelLighting lighting, bool named, bool camouflaged, bool grouped )
{
	// The model's function slots, which its materials' parameters follow while a game plays (DrivenParameters); null for none.
	public IReadOnlyList<string> Functions { get; init; }

	// The materials in the order meshes first use them, as material groups list them.
	public List<Material> Used { get; } = new();

	// The meshes added with a material of their own (not counting placeholders and extra passes).
	public int Count { get; private set; }

	readonly Dictionary<(uint Model, int Index), (Material Prepass, List<Material> After)> _extraPasses = new();
	Material _placeholder;

	// Decodes a region's choices into plain vertex and index lists off the main thread.
	public static void PrepareRegion( List<RenderModelBuilder.PreparedChoice> output, RenderModelTag model, RenderModelRegion region, IReadOnlyList<int> choices, RegionChoices group,
		bool skinned, Func<RenderModelPermutation, GeometrySection, List<Halo2SkinnedVertex>> read, int? onlyMaterial = null,
		Action<int, List<Halo2SkinnedVertex>, List<int>> decoded = null )
	{
		for ( var choice = 0; choice < choices.Count; choice++ )
		{
			var permutation = choices[choice] >= 0 ? region.Permutations[choices[choice]] : null;
			var choiceName = RenderModelBuilder.ChoiceName( region, choices[choice] );
			var section = permutation is null ? null : model.GetSection( permutation.HighestSection );
			var preparedParts = new List<RenderModelBuilder.PreparedPart>();

			if ( section is not null && !section.IsEmpty )
			{
				var vertices = read( permutation, section );
				List<Halo2ModelVertex> unskinned = null;
				foreach ( var parts in section.Parts.Where( p => p.IsDrawn ).GroupBy( p => p.Material ) )
				{
					if ( onlyMaterial is { } only && only != parts.Key )
						continue;

					var indices = new List<int>();
					foreach ( var part in parts )
					{
						// Halo 2 winds front faces counter-clockwise, as s&box does.
						foreach ( var (a, b, c) in section.Triangles( part ) )
						{
							indices.Add( a );
							indices.Add( b );
							indices.Add( c );
						}
					}

					if ( indices.Count == 0 )
						continue;

					if ( !skinned && unskinned is null )
						unskinned = vertices.Select( RenderModelBuilder.Unskinned ).ToList();

					var bounds = BBox.FromPoints( indices.Select( i => vertices[i].Position ) );
					preparedParts.Add( new RenderModelBuilder.PreparedPart( parts.Key, vertices, unskinned, indices, bounds ) );
					decoded?.Invoke( choice, vertices, indices );
				}
			}

			output.Add( new RenderModelBuilder.PreparedChoice( model, group, choice, choiceName, preparedParts ) );
		}
	}

	// Creates materials and meshes for one prepared region choice on the main thread.
	public void AddPreparedChoice( Dictionary<int, Material> materials, RenderModelBuilder.PreparedChoice choice, bool skinned,
		Action<int, List<Halo2SkinnedVertex>, bool> drawn = null )
	{
		var added = 0;
		foreach ( var part in choice.Parts )
		{
			var material = MaterialFor( choice.Model, materials, part.MaterialIndex );
			drawn?.Invoke( choice.Choice, part.Vertices, material is not null );
			if ( material is null )
				continue;

			Mesh MeshWith( Material m )
			{
				var mesh = new Mesh( choice.ChoiceName, m );
				if ( skinned )
					mesh.CreateVertexBuffer( part.Vertices.Count, part.Vertices );
				else
					mesh.CreateVertexBuffer( part.Unskinned.Count, part.Unskinned );

				mesh.CreateIndexBuffer( part.Indices.Count, part.Indices );
				mesh.Bounds = part.Bounds;
				return mesh;
			}

			var (prepass, after) = ExtraPassesFor( choice.Model, part.MaterialIndex );
			if ( prepass is not null )
				AddMesh( MeshWith( prepass ), prepass, choice.Group, choice.Choice );
			AddMesh( MeshWith( material ), material, choice.Group, choice.Choice );
			foreach ( var pass in after )
				AddMesh( MeshWith( pass ), pass, choice.Group, choice.Choice );
			added++;
			Count++;
		}

		// Every choice of a body group needs a mesh, or the choices after it would shift: a
		// permutation with nothing drawable (or none) gets one degenerate triangle.
		if ( added == 0 && choice.Group is not null )
		{
			_placeholder ??= Material.Create( $"{materialBase}/empty.vmat", OpaqueMaterial.ShaderPath, anonymous: !named );
			AddMesh( RenderModelBuilder.EmptyMesh( choice.ChoiceName, _placeholder ), _placeholder, choice.Group, choice.Choice );
		}
	}

	// A region's choices (permutation indices, -1 for none), each at its highest level of detail; group is the region's body group, or null.
	// read gives a permutation's section's vertices, onlyMaterial keeps one material's parts.
	// drawn sees every choice's vertices and each material's indices, and whether that material is drawn.
	public void AddRegion( RenderModelTag model, Dictionary<int, Material> materials, RenderModelRegion region, IReadOnlyList<int> choices, RegionChoices group,
		bool skinned, Func<RenderModelPermutation, GeometrySection, List<Halo2SkinnedVertex>> read, int? onlyMaterial = null,
		Action<int, List<Halo2SkinnedVertex>, List<int>, bool> drawn = null )
	{
		var prepared = new List<RenderModelBuilder.PreparedChoice>( choices.Count );
		PrepareRegion( prepared, model, region, choices, group, skinned, read, onlyMaterial );
		foreach ( var choice in prepared )
		{
			var partIndex = 0;
			AddPreparedChoice( materials, choice, skinned, ( index, vertices, isDrawn ) =>
			{
				drawn?.Invoke( index, vertices, choice.Parts[partIndex++].Indices, isDrawn );
			} );
		}
	}

	// The material for a model's material index, filling materials (by index) as they're made.
	Material MaterialFor( RenderModelTag model, Dictionary<int, Material> materials, int index )
	{
		if ( materials.TryGetValue( index, out var material ) )
			return material;

		var shaderTag = index >= 0 && index < model.Materials.Count ? model.Materials[index] : null;
		if ( shaderTag is not null && shaderTag.Class == ShaderTag.Class && shaderTag.Address != 0 )
		{
			// One material per shader: render models list some at several indices (the marine's teeth, packs).
			var same = materials.FirstOrDefault( m => m.Value is not null && m.Key >= 0 && m.Key < model.Materials.Count && model.Materials[m.Key]?.Id == shaderTag.Id );
			material = same.Value ?? ModelMaterials.Create( $"{materialBase}/{Halo2Mount.ResourcePath( shaderTag.Path )}.vmat", new ShaderTag( shaderTag ), lighting, named: named, camouflaged: camouflaged,
				functions: Functions );
		}

		return materials[index] = material;
	}

	// A material index's extra passes (Halo2Materials.ExtraPasses), drawn with copies of its meshes.
	(Material Prepass, List<Material> After) ExtraPassesFor( RenderModelTag model, int index )
	{
		if ( !_extraPasses.TryGetValue( (model.Tag.Id, index), out var extra ) )
		{
			var shaderTag = model.Materials[index];
			_extraPasses[(model.Tag.Id, index)] = extra = Halo2Materials.ExtraPasses( $"{materialBase}/{Halo2Mount.ResourcePath( shaderTag.Path )}.vmat", new ShaderTag( shaderTag ),
				lighting != ModelLighting.Unlit, named: named, functions: Functions );
		}

		return extra;
	}

	void AddMesh( Mesh mesh, Material material, RegionChoices group, int choice )
	{
		if ( !Used.Contains( material ) )
			Used.Add( material );

		// In a model with body groups, the parts that are always drawn go in a group of their own: s&box gives a
		// mesh outside every group all of them, which takes over every choice's mask and name (none switches).
		if ( group is null )
		{
			if ( grouped )
				builder.AddMesh( mesh, RenderModelBuilder.FixedGroup, 0 );
			else
				builder.AddMesh( mesh );
			return;
		}

		builder.AddMesh( mesh, group.Name, choice );
	}
}

/// <summary>
/// Loads a model tag (<c>hlmt</c>) as a model resource, <c>mount://halo2/&lt;hlmt path&gt;.vmdl</c>. Models
/// build on the main thread, like the Halo CE mount's.
/// </summary>
// Physics: the model with Halo's physics (PhysicsModelBodies), <hlmt path>_physics.vmdl for crates', bipeds' and phmo weapons' models.
sealed class RenderModelLoader( string mapPath, uint tagId, bool physics = false, bool meshHulls = false ) : Halo2Loader
{
	protected override bool PreparesOffMainThread => true;

	sealed record State( TagEntry Tag, RenderModelBuilder.Prepared Model );

	protected override object Prepare()
	{
		var cache = Host.GetCache( mapPath );
		var tag = cache.GetTag( tagId );
		if ( tag is null || tag.Class != ModelTag.Class )
			return null;

		var hlmt = new ModelTag( tag );
		if ( hlmt.RenderModel is not { Address: not 0 } renderModel || renderModel.Class != RenderModelTag.Class )
			return null;

		try
		{
			var prepared = RenderModelBuilder.Prepare( Path, new RenderModelTag( renderModel ), hlmt, Halo2Mount.WorldScale, ModelLighting.Object, variantColors: true,
				physics: physics ? PhysicsModelPlan.For( hlmt ) : null, meshHulls: meshHulls );
			return prepared is null ? null : new State( tag, prepared );
		}
		catch ( Exception e )
		{
			Host.Logger.Warning( e, $"Couldn't build {tag}: {e.Message}" );
			return null;
		}
	}

	protected override object Build( object prepared )
	{
		var state = (State)prepared;
		try
		{
			return RenderModelBuilder.BuildPrepared( state.Model );
		}
		catch ( Exception e )
		{
			Host.Logger.Warning( e, $"Couldn't build {state.Tag}: {e.Message}" );
			return null;
		}
	}
}
