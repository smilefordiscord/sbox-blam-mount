using System.Runtime.InteropServices;
using Blam.Gen3;
using Blam.Gen3.Tags;

namespace Sandbox.Mounting.Blam.Gen3;

// Gen3Vertex plus the four nodes a render model vertex is weighted to; the Halo 3 shaders take both.
[StructLayout( LayoutKind.Sequential )]
struct Gen3SkinnedVertex
{
	[VertexLayout.Position] public Vector3 Position;
	[VertexLayout.Normal] public Vector3 Normal;
	[VertexLayout.Tangent] public Vector4 Tangent;
	[VertexLayout.TexCoord( 0 )] public Vector2 TexCoord;
	[VertexLayout.TexCoord( 1 )] public Vector2 LightmapTexCoord;
	[VertexLayout.TexCoord( 4 )] public Vector4 Sh0;
	[VertexLayout.TexCoord( 5 )] public Vector4 Sh1;
	[VertexLayout.TexCoord( 6 )] public Vector4 Sh2;
	[VertexLayout.TexCoord( 7 )] public Vector4 Sh3;
	[VertexLayout.BlendIndices] public Color32 BlendIndices;
	[VertexLayout.BlendWeight] public Color32 BlendWeights;

	public Gen3Vertex Unskinned => new()
	{
		Position = Position,
		Normal = Normal,
		Tangent = Tangent,
		TexCoord = TexCoord,
		LightmapTexCoord = LightmapTexCoord,
		Sh0 = Sh0,
		Sh1 = Sh1,
		Sh2 = Sh2,
		Sh3 = Sh3,
	};
}

// Turns a Halo 3 render model (from an hlmt) into an s&box model, as Halo2/RenderModelBuilder: a skeleton from its nodes in their default pose with the vertices skinned to it, markers as attachments, one mesh per material of each permutation's meshes.
// Contract for placing objects: every region is a body group named after the region, its choices the region's permutations in render model order, each named after its permutation (its index when unnamed).
static class RenderModelBuilder
{
	// LOD switch distance no view reaches: body group choices only go to LOD 0.
	const float NeverSwitchDistance = 1e7f;

	// Precomputed geometry, decals, skeleton, animations, markers and collision ready to commit on the main thread.
	public sealed class Prepared
	{
		public string Name;
		public string MaterialBase;
		public RenderModelTag Model;
		public bool Skinned;
		public float SkyScale;
		public List<PreparedRegion> Regions;
		public string[] Bones;
		public Transform[] Pose;
		public List<Gen3ModelAnimations.PreparedAnimation> Animations;
		public List<PreparedMarker> Markers;
		public PhysicsModelPlan Physics;
		public PhysicsModelBodies.PreparedTraceMesh PhysicsTrace;
		public CollisionHulls.Prepared Collision;
		public bool HasCollisionModel;
		public float Scale;
	}

	public sealed record PreparedRegion( string Name, bool Hideable, List<PreparedChoice> Choices );
	public sealed record PreparedChoice( int Index, string Name, List<PreparedMaterialPart> Parts );
	public enum PreparedDecalKind { None, Albedo, Surface }
	public sealed record PreparedPiece( int Surface, Gen3SkinnedVertex[] Vertices, Gen3Vertex[] Unskinned, List<int> Indices, BBox Bounds );
	public sealed record PreparedDefaultMesh( int Index, Vector3[] Positions, BBox?[] BoneBounds );
	public sealed record PreparedMaterialPart( int MaterialIndex, Gen3Lighting Lighting, PreparedDecalKind DecalKind, PreparedPiece Main, List<PreparedPiece> Pieces, PreparedDefaultMesh DefaultMesh, List<int> CollisionIndices );
	public readonly record struct PreparedMarker( string Name, Vector3 Position, Rotation Rotation, string Bone );

	// Reuse the source-to-local map across pieces. A stamp avoids clearing the whole mesh for each
	// small part, and the reverse map lets us allocate just the referenced vertices in draw order.
	sealed class VertexRemap
	{
		int[] _stamp = [], _local = [], _source = [];
		int _generation;

		public PreparedPiece Compact( int surface, List<Gen3SkinnedVertex> vertices, List<int> indices, bool skinned )
		{
			if ( _stamp.Length < vertices.Count )
			{
				_stamp = new int[vertices.Count];
				_local = new int[vertices.Count];
				_source = new int[vertices.Count];
			}
			_generation++;
			var count = 0;
			var bounds = BBox.FromPoints( indices.Select( i => vertices[i].Position ) );
			for ( var i = 0; i < indices.Count; i++ )
			{
				var index = indices[i];
				if ( _stamp[index] != _generation )
				{
					_stamp[index] = _generation;
					_source[count] = index;
					_local[index] = count++;
				}
				indices[i] = _local[index];
			}

			if ( skinned )
			{
				var compact = new Gen3SkinnedVertex[count];
				for ( var i = 0; i < count; i++ )
					compact[i] = vertices[_source[i]];
				return new PreparedPiece( surface, compact, null, indices, bounds );
			}
			else
			{
				var compact = new Gen3Vertex[count];
				for ( var i = 0; i < count; i++ )
					compact[i] = vertices[_source[i]].Unskinned;
				return new PreparedPiece( surface, null, compact, indices, bounds );
			}
		}
	}

	sealed record DecodedMesh( List<Gen3SkinnedVertex> Vertices, Gen3Lighting Lighting );

	// Decodes a Halo 3 render model, its decal splits, animations, markers and collision/physics bodies off the main thread.
	public static Prepared Prepare( string name, RenderModelTag model, ModelTag hlmt, float scale, float skyScale = 0, PhysicsModelPlan physics = null, int maxChoicesPerRegion = 0, bool defaultPermutationsOnly = false )
	{
		var geometry = model.Geometry();
		if ( !geometry.Load() )
			return null;

		var skinned = HasSkeleton( model ) || Gen3ModelAnimations.NeedsSkeleton( model, hlmt );
		var materialBase = System.IO.Path.ChangeExtension( name, null );
		var compression = geometry.Compression.Count > 0 ? geometry.Compression[0] : GeometryCompression.Identity;
		var pose = DefaultPose( model, scale );
		var hideable = HideableRegions( model, hlmt );
		var perRegion = ChoicesPerRegion( model, hideable );
		if ( maxChoicesPerRegion > 0 )
			perRegion = Math.Min( perRegion, maxChoicesPerRegion );
		var remap = new VertexRemap();
		var decoded = new DecodedMesh[geometry.Meshes.Count];
		var defaults = new PreparedDefaultMesh[geometry.Meshes.Count];

		DecodedMesh Decode( int m )
		{
			if ( decoded[m] is { } cached )
				return cached;
			var mesh = geometry.Meshes[m];
			if ( geometry.Vertices( mesh, compression ) is not { Count: > 0 } source )
				return null;
			var vertices = ReadVertices( geometry, mesh, source, model.Nodes.Count, scale );
			var colors = skyScale > 0 ? VertexColors( geometry, mesh, source.Count ) : null;
			var prt = AmbientPrt( geometry, mesh, source.Count );
			for ( var v = 0; (colors is not null || prt is not null) && v < vertices.Count; v++ )
			{
				var vertex = vertices[v];
				if ( colors is not null )
					vertex.Sh0 = new Vector4( colors[v].X, colors[v].Y, colors[v].Z, 0 );
				if ( prt is not null )
					vertex.Sh1.w = 1 - prt[v];
				vertices[v] = vertex;
			}
			return decoded[m] = new DecodedMesh( vertices, colors is null ? Gen3Lighting.Probe : Gen3Lighting.VertexColor );
		}

		var surfaces = skyScale > 0 ? null : SurfaceTriangles( model, geometry, perRegion, Decode );
		var regions = new List<PreparedRegion>( model.Regions.Count );
		var hasAnyPart = false;
		foreach ( var region in model.Regions )
		{
			IEnumerable<int> selectedIndices;
			if ( defaultPermutationsOnly )
			{
				var defaultIndex = -1;
				for ( var p = 0; p < region.Permutations.Count; p++ )
				{
					if ( string.Equals( region.Permutations[p].Name, "default", StringComparison.OrdinalIgnoreCase ) )
					{
						defaultIndex = p;
						break;
					}
				}
				selectedIndices = defaultIndex >= 0 ? [defaultIndex] : [];
			}
			else
			{
				selectedIndices = Enumerable.Range( 0, Math.Min( region.Permutations.Count, perRegion ) );
			}

			var choices = new List<PreparedChoice>();
			foreach ( var choice in selectedIndices )
			{
				var permutation = region.Permutations[choice];
				var choiceName = ChoiceName( region, choice );
				var preparedParts = new List<PreparedMaterialPart>();

				for ( var m = Math.Max( 0, permutation.Mesh ); permutation.Mesh >= 0 && m < permutation.Mesh + permutation.MeshCount && m < geometry.Meshes.Count; m++ )
				{
					var mesh = geometry.Meshes[m];
					if ( Decode( m ) is not { } decodedMesh )
						continue;

					var vertices = decodedMesh.Vertices;
					foreach ( var parts in mesh.Parts.Where( p => p.IsDrawn ).GroupBy( p => p.Material ) )
					{
						var indices = new List<int>();
						foreach ( var part in parts )
						{
							foreach ( var (a, b, c) in geometry.Triangles( mesh, part ) )
							{
								if ( a >= vertices.Count || b >= vertices.Count || c >= vertices.Count )
									continue;
								indices.Add( a );
								indices.Add( b );
								indices.Add( c );
							}
						}

						if ( indices.Count == 0 )
							continue;

						// Only successful materials contribute at commit time. Keep original indices (including
						// unsplit decals) and the full default mesh's bounds, even for unreferenced vertices.
						PreparedDefaultMesh defaultMesh = null;
						if ( choices.Count == 0 )
						{
							defaultMesh = defaults[m] ??= new PreparedDefaultMesh( m, vertices.Select( v => v.Position ).ToArray(),
								skinned ? BoneBounds( pose, vertices ) : null );
						}

						var decalKind = PreparedDecalKind.None;
						List<PreparedPiece> pieces = null;
						if ( surfaces is not null && IsAlbedoDecal( model, parts.Key ) )
						{
							decalKind = PreparedDecalKind.Albedo;
							pieces = new List<PreparedPiece>();
							foreach ( var (surface, piece) in AlbedoPieces( indices, vertices, surfaces ) )
							{
								// Projected corners already have a one-to-one index stream.
								pieces.Add( new PreparedPiece( surface, skinned ? piece.ToArray() : null,
									skinned ? null : piece.Select( v => v.Unskinned ).ToArray(),
									Enumerable.Range( 0, piece.Count ).ToList(), BBox.FromPoints( piece.Select( v => v.Position ) ) ) );
							}
						}
						else if ( surfaces is not null && IsSurfaceDecal( model, parts.Key ) )
						{
							decalKind = PreparedDecalKind.Surface;
							pieces = new List<PreparedPiece>();
							foreach ( var (surface, pieceIndices) in SplitBySurface( indices, vertices, surfaces ) )
								pieces.Add( remap.Compact( surface, vertices, pieceIndices, skinned ) );
						}

						// Albedo decals still need their unprojected fallback if material creation fails.
						var main = decalKind == PreparedDecalKind.Surface ? null
							: remap.Compact( -1, vertices, defaultMesh is null ? indices : new List<int>( indices ), skinned );
						preparedParts.Add( new PreparedMaterialPart( parts.Key, decodedMesh.Lighting, decalKind, main, pieces,
							defaultMesh, defaultMesh is null ? null : indices ) );
						hasAnyPart = true;
					}
				}

				choices.Add( new PreparedChoice( choice, choiceName, preparedParts ) );
			}

			regions.Add( new PreparedRegion( region.Name, hideable.Contains( region.Index ), choices ) );
		}

		if ( !hasAnyPart )
			return null;

		string[] bones = null;
		List<Gen3ModelAnimations.PreparedAnimation> animations = null;
		if ( skinned )
		{
			bones = global::Blam.UniqueBoneNames.Of( model.Nodes.Select( n => n.Name ) );
			animations = Gen3ModelAnimations.Prepare( model, hlmt, scale );
		}

		var markers = PrepareMarkers( model, bones, pose, scale );

		var animated = skinned && animations is { Count: > 0 };
		CollisionHulls.Prepared preparedCollision = null;
		PhysicsModelBodies.PreparedTraceMesh physicsTrace = null;

		// Keep animated machines (Zanzibar's wheel, Docks' bridge...) on their per-bone fixed-joint phmo shapes.
		if ( physics is null && animated && hlmt?.PhysicsModel is { } machinePhmoTag && IsMachineModel( hlmt ) && PhysicsModelTag.For( machinePhmoTag ) is { } machinePhmo )
			preparedCollision = PreparePhysicsModelBodies( model, machinePhmo, bones, pose, scale );

		// Bipeds (ragdolls), simulated/jointed crates, and phmo-only blockers with no collision model (Reach nut_blockers) use Havok phmo bodies.
		if ( physics is null && preparedCollision is null && hlmt?.PhysicsModel is not null && (IsBipedModel( hlmt ) || IsCrateModel( hlmt ) || hlmt.CollisionModel is null) )
		{
			var candidate = PhysicsModelPlan.For( hlmt );
			if ( candidate is { Bodies.Count: > 0 } && (IsBipedModel( hlmt ) || candidate.Simulated || candidate.HasJoints || hlmt.CollisionModel is null) )
				physics = candidate;
		}

		if ( physics is not null )
		{
			if ( hlmt?.CollisionModel is { } collTag )
				physicsTrace = PhysicsModelBodies.PrepareTraceMesh( new CollisionModelTag( collTag ), model, pose, scale );
		}
		else if ( preparedCollision is null && hlmt?.CollisionModel is { } collisionTag && CollisionBsps( new CollisionModelTag( collisionTag ), model, hlmt ) is { Count: > 0 } bsps )
		{
			preparedCollision = PrepareCollisionBodies( model, bsps, bones, pose, scale, BodyPhysics( hlmt, bones is not null ), allowMeshFallback: !animated );
		}

		return new Prepared
		{
			Name = name,
			MaterialBase = materialBase,
			Model = model,
			Skinned = skinned,
			SkyScale = skyScale,
			Regions = regions,
			Bones = bones,
			Pose = pose,
			Animations = animations,
			Markers = markers,
			Physics = physics,
			PhysicsTrace = physicsTrace,
			Collision = preparedCollision,
			HasCollisionModel = hlmt?.CollisionModel is not null,
			Scale = scale,
		};
	}

	// Creates materials, meshes, physics bodies and the final s&box Model on the main thread from prepared data.
	public static Model BuildPrepared( Prepared prepared, List<Model> skyLayers = null )
	{
		var model = prepared.Model;
		var mount = Gen3Mount.Of( model.Tag.Cache );
		var builder = Model.Builder.WithName( prepared.Name );
		var materials = new Dictionary<(int, Gen3Lighting, int), Material>();
		var boneBounds = prepared.Skinned ? new BBox?[prepared.Bones.Length] : null;
		var meshOffsets = new Dictionary<int, int>();
		var collisionVertices = new List<Vector3>();
		var collisionIndices = new List<int>();
		Material placeholder = null;
		Material firstHalo3Material = null;
		Material Placeholder() => placeholder ??= firstHalo3Material ?? EmptyPlaceholderMaterial();
		var meshCount = 0;

		// A sky's translucent meshes, each made a model of its own (skyLayers).
		var skyMeshes = new List<(Mesh Mesh, Material Material)>();

		// surface: for a pre-lighting decal, the material index of the surface under it, whose lighting terms it takes.
		Material MaterialFor( int index, Gen3Lighting lighting = Gen3Lighting.Probe, int surface = -1 )
		{
			if ( materials.TryGetValue( (index, lighting, surface), out var material ) )
				return material;

			var shader = index >= 0 && index < model.Materials.Count ? model.Materials[index] : null;
			var under = surface >= 0 ? model.Materials[surface] : null;
			if ( shader is { Address: not 0 } )
			{
				// One material per shader: render models list some at several indices.
				var same = materials.FirstOrDefault( m => m.Value is not null && m.Key.Item2 == lighting && model.Materials[m.Key.Item1]?.Id == shader.Id && (m.Key.Item3 < 0 ? null : model.Materials[m.Key.Item3])?.Id == under?.Id );
				var suffix = lighting == Gen3Lighting.Probe ? "" : $"_{lighting.ToString().ToLowerInvariant()}";
				if ( under is not null )
					suffix += $"_on_{System.IO.Path.GetFileName( Halo3Mount.ResourcePath( under.Path ) )}";
				material = same.Value ?? mount?.Materials.Create( $"{prepared.MaterialBase}/{Halo3Mount.ResourcePath( shader.Path )}{suffix}.vmat", shader, lighting, skyScale: prepared.SkyScale, surface: under );
			}

			return materials[(index, lighting, surface)] = material;
		}

		// A surface's material with a multiply decal in its albedo, the decal's uv in the second uv set.
		var albedoMaterials = new Dictionary<(int, int), Material>();
		Material AlbedoMaterial( int decal, int surface )
		{
			if ( albedoMaterials.TryGetValue( (decal, surface), out var material ) )
				return material;
			var under = model.Materials[surface];
			var baseName = $"{prepared.MaterialBase}/{Halo3Mount.ResourcePath( under.Path )}";
			material = under is { Address: not 0 } ? mount?.Materials.Create( $"{baseName}_with_{System.IO.Path.GetFileName( Halo3Mount.ResourcePath( model.Materials[decal].Path ) )}.vmat", under, Gen3Lighting.Probe, albedoDecal: model.Materials[decal] ) : null;
			return albedoMaterials[(decal, surface)] = material;
		}

		foreach ( var region in prepared.Regions )
		{
			foreach ( var choice in region.Choices )
			{
				var added = 0;
				foreach ( var part in choice.Parts )
				{
					if ( MaterialFor( part.MaterialIndex, part.Lighting ) is not { } partMaterial )
						continue;

					void AddPiece( Material material, PreparedPiece data )
					{
						if ( firstHalo3Material is null && material.Shader?.ResourcePath is Gen3Materials.ShaderPath or Gen3Materials.TransparentShaderPath or Gen3Materials.TerrainShaderPath or Gen3Materials.WaterShaderPath or Gen3Materials.FurShaderPath )
							firstHalo3Material = material;
						var drawn = new Mesh( choice.Name, material );
						if ( prepared.Skinned )
							drawn.CreateVertexBuffer( data.Vertices.Length, data.Vertices.AsSpan() );
						else
							drawn.CreateVertexBuffer( data.Unskinned.Length, data.Unskinned.AsSpan() );
						drawn.CreateIndexBuffer( data.Indices.Count, data.Indices );
						drawn.Bounds = data.Bounds;
						if ( skyLayers is not null && material.Shader?.ResourcePath is Gen3Materials.TransparentShaderPath or Gen3Materials.WaterShaderPath )
							skyMeshes.Add( (drawn, material) );
						else
							builder.AddMesh( drawn, region.Name, choice.Index );
						added++;
						meshCount++;
					}

					if ( part.DecalKind == PreparedDecalKind.Albedo )
					{
						foreach ( var piece in part.Pieces )
						{
							var albedo = piece.Surface >= 0 ? AlbedoMaterial( part.MaterialIndex, piece.Surface ) : null;
							if ( albedo is null )
							{
								AddPiece( partMaterial, part.Main );
								break;
							}

							AddPiece( albedo, piece );
						}
					}
					else if ( part.DecalKind == PreparedDecalKind.Surface )
					{
						foreach ( var piece in part.Pieces )
						{
							var material = piece.Surface < 0 ? partMaterial : MaterialFor( part.MaterialIndex, part.Lighting, piece.Surface ) ?? partMaterial;
							AddPiece( material, piece );
						}
					}
					else
					{
						AddPiece( partMaterial, part.Main );
					}

					if ( part.DefaultMesh is { } source )
					{
						if ( !meshOffsets.TryGetValue( source.Index, out var first ) )
						{
							first = collisionVertices.Count;
							meshOffsets.Add( source.Index, first );
							collisionVertices.AddRange( source.Positions );
							if ( prepared.Skinned )
								MergeBounds( boneBounds, source.BoneBounds );
						}
						foreach ( var index in part.CollisionIndices )
							collisionIndices.Add( first + index );
					}
				}

				// Every choice needs a mesh, or the choices after it would shift: an empty permutation gets one degenerate triangle.
				if ( added == 0 )
					builder.AddMesh( EmptyMesh( choice.Name, Placeholder() ), region.Name, choice.Index );
			}

			// After the permutations: s&box shows a group's first choice by default.
			if ( region.Hideable )
				builder.AddMesh( EmptyMesh( NoChoice, Placeholder() ), region.Name, region.Choices.Count );
		}

		foreach ( var (mesh, material) in skyMeshes )
			skyLayers.Add( Model.Builder.WithName( $"{prepared.MaterialBase}_layer{skyLayers.Count}.vmdl" ).AddMesh( mesh ).Create().HoldMaterial( material ) );

		if ( meshCount == 0 )
			return null;

		for ( var lod = 1; lod < 8; lod++ )
			builder.WithLodDistance( lod, NeverSwitchDistance );

		if ( prepared.Skinned )
		{
			AddBones( builder, model.Nodes.Select( n => n.Parent ).ToArray(), prepared.Bones, prepared.Pose, boneBounds );
			Gen3ModelAnimations.Apply( builder, prepared.Animations );
		}

		ApplyMarkers( builder, prepared.Markers );

		if ( prepared.Physics is not null )
			PhysicsModelBodies.AddPrepared( builder, prepared.Physics, prepared.Bones, prepared.Pose, prepared.Scale, prepared.PhysicsTrace, mount?.Surfaces );
		else if ( prepared.Collision is not null )
			CollisionHulls.Apply( builder, prepared.Collision, material => mount?.Surfaces.Get( material ) );
		else if ( prepared.HasCollisionModel && collisionIndices.Count > 0 )
			builder.AddCollisionMesh( collisionVertices, collisionIndices );

		// Skip render-mesh trace fallback on phmo-only models (invisible walls have a tiny placeholder quad).
		if ( prepared.PhysicsTrace is not { Indices.Count: > 0 } && (prepared.Physics is null || prepared.HasCollisionModel) && collisionIndices.Count > 0 )
			builder.AddTraceMesh( collisionVertices, collisionIndices );

		var held = new List<Material>( materials.Values );
		held.AddRange( albedoMaterials.Values );
		if ( placeholder is not null )
			held.Add( placeholder );
		return builder.Create().HoldMaterials( held );
	}

	// Builds a lightweight skeleton and marker table directly from tag headers (no geometry pages, textures, animations or physics).
	public static HaloShared.HaloSkeleton BuildSkeleton( string name, RenderModelTag model, float scale )
	{
		if ( !HasSkeleton( model ) )
			return null;

		var pose = DefaultPose( model, scale );
		var boneNames = global::Blam.UniqueBoneNames.Of( model.Nodes.Select( n => n.Name ) );
		var bones = new HaloShared.HaloSkeleton.Bone[boneNames.Length];
		for ( var i = 0; i < bones.Length; i++ )
			bones[i] = new HaloShared.HaloSkeleton.Bone( boneNames[i], model.Nodes[i].Parent, pose[i] );

		var markers = new Dictionary<string, HaloShared.HaloSkeleton.Marker>( StringComparer.OrdinalIgnoreCase );
		foreach ( var m in PrepareMarkers( model, boneNames, pose, scale ) )
		{
			if ( m.Bone is not null )
				markers.TryAdd( m.Name, new HaloShared.HaloSkeleton.Marker( m.Bone, new Transform( m.Position, m.Rotation ) ) );
		}

		return new HaloShared.HaloSkeleton( name, bones, markers );
	}

	// skyScale > 0 builds a sky for a 3D skybox drawn that many times larger: meshes with a vertex colour stream (slot 2, the sky's baked light: MCC draws them with static_per_vertex_color) are lit by it (Gen3Lighting.VertexColor, colour in Sh0), and the fog measures distances that many times larger.
	// A sky's translucent layers come back in skyLayers as models of their own, the returned model holds the rest: s&box sorts translucent objects, not a model's meshes, by the camera's distance to their bounds, so each layer sorts by where it is (Valhalla's ring, an arc thousands of units out, draws before the cloud layers around the camera, as in MCC).
	public static Model Build( string name, RenderModelTag model, ModelTag hlmt, float scale, float skyScale = 0, List<Model> skyLayers = null, PhysicsModelPlan physics = null ) =>
		Prepare( name, model, hlmt, scale, skyScale, physics ) is { } prepared ? BuildPrepared( prepared, skyLayers ) : null;

	// A biped's model refitted onto s&box's human skeleton as a player model (see PlayerBody), or null when its skeleton doesn't fit or geometry is stripped.
	public static Model BuildPlayer( string name, RenderModelTag model, ModelTag hlmt, float scale, Sandbox.Diagnostics.Logger log, string defaultVariant = null )
	{
		var geometry = model.Geometry();
		if ( !geometry.Load() )
			return null;

		var pose = DefaultPose( model, scale );
		var body = PlayerBody.Create( model.Nodes.Select( n => n.Name ).ToArray(), model.Nodes.Select( n => n.Parent ).ToArray(), pose, log );
		if ( body is null )
			return null;

		var compression = geometry.Compression.Count > 0 ? geometry.Compression[0] : GeometryCompression.Identity;
		var chosen = ChooseDefaultPermutations( model, hlmt, defaultVariant );
		var materialBase = System.IO.Path.ChangeExtension( name, null );
		var mount = Gen3Mount.Of( model.Tag.Cache );
		var builder = Model.Builder.WithName( name );
		var materials = new Dictionary<int, Material>();
		var bonePose = body.BonePose;
		var boneBounds = new BBox?[bonePose.Length];
		var remap = new VertexRemap();
		var refitted = new List<Gen3SkinnedVertex>[geometry.Meshes.Count];
		var meshCount = 0;

		Material MaterialFor( int index )
		{
			if ( materials.TryGetValue( index, out var material ) )
				return material;

			var shader = index >= 0 && index < model.Materials.Count ? model.Materials[index] : null;
			if ( shader is { Address: not 0 } )
			{
				var same = materials.FirstOrDefault( m => m.Value is not null && model.Materials[m.Key]?.Id == shader.Id );
				material = same.Value ?? mount?.Materials.Create( $"{materialBase}/{Halo3Mount.ResourcePath( shader.Path )}.vmat", shader, Gen3Lighting.Probe );
			}

			return materials[index] = material;
		}

		for ( var r = 0; r < model.Regions.Count; r++ )
		{
			var region = model.Regions[r];
			var permIndex = chosen[r];
			if ( permIndex < 0 || permIndex >= region.Permutations.Count )
				continue;

			var permutation = region.Permutations[permIndex];
			for ( var m = Math.Max( 0, permutation.Mesh ); permutation.Mesh >= 0 && m < permutation.Mesh + permutation.MeshCount && m < geometry.Meshes.Count; m++ )
			{
				var mesh = geometry.Meshes[m];
				var vertices = refitted[m];
				var source = vertices is null ? geometry.Vertices( mesh, compression ) : null;
				var vertexCount = vertices?.Count ?? source?.Count ?? 0;
				if ( vertexCount == 0 )
					continue;

				foreach ( var parts in mesh.Parts.Where( p => p.IsDrawn ).GroupBy( p => p.Material ) )
				{
					if ( MaterialFor( parts.Key ) is not { } material )
						continue;

					var indices = new List<int>();
					foreach ( var part in parts )
					{
						foreach ( var (a, b, c) in geometry.Triangles( mesh, part ) )
						{
							if ( a >= vertexCount || b >= vertexCount || c >= vertexCount )
								continue;
							indices.Add( a );
							indices.Add( b );
							indices.Add( c );
						}
					}

					if ( indices.Count == 0 )
						continue;

					if ( vertices is null )
					{
						vertices = ReadVertices( geometry, mesh, source, model.Nodes.Count, scale );
						var prt = AmbientPrt( geometry, mesh, source.Count );
						for ( var v = 0; v < vertices.Count; v++ )
						{
							var vertex = vertices[v];
							if ( prt is not null )
								vertex.Sh1.w = 1 - prt[v];
							(vertex.Position, vertex.Normal, vertex.Tangent, vertex.BlendIndices, vertex.BlendWeights) =
								body.Refit( vertex.Position, vertex.Normal, vertex.Tangent, vertex.BlendIndices, vertex.BlendWeights );
							vertices[v] = vertex;
						}
						refitted[m] = vertices;
						MergeBounds( boneBounds, BoneBounds( bonePose, vertices ) );
					}

					var piece = remap.Compact( -1, vertices, indices, true );
					var drawn = new Mesh( material );
					drawn.CreateVertexBuffer( piece.Vertices.Length, piece.Vertices.AsSpan() );
					drawn.CreateIndexBuffer( piece.Indices.Count, piece.Indices );
					drawn.Bounds = piece.Bounds;
					builder.AddMesh( drawn );
					meshCount++;
				}
			}
		}

		if ( meshCount == 0 )
			return null;

		AddBones( builder, body.BoneParents, body.BoneNames, bonePose, boneBounds );
		body.AddAttachments( builder );
		body.AddHitboxes( builder );
		body.AddPhysics( builder );

		return builder.Create().HoldMaterials( materials.Values.Where( m => m is not null ) );
	}

	// Picks each render model region's likeliest permutation for the named (or default) variant; -1 hides the region.
	static int[] ChooseDefaultPermutations( RenderModelTag model, ModelTag hlmt, string defaultVariant )
	{
		var chosen = new int[model.Regions.Count];
		if ( hlmt is null )
			return chosen;

		var variant = new ObjectModel( hlmt.Tag ).FindVariant( defaultVariant );
		if ( variant is null )
			return chosen;

		foreach ( var region in variant.Regions )
		{
			if ( region.RenderModelRegion < 0 || region.RenderModelRegion >= chosen.Length || region.Permutations.Count == 0 )
				continue;

			var pick = region.Permutations[0];
			foreach ( var permutation in region.Permutations )
			{
				if ( permutation.Probability > pick.Probability )
					pick = permutation;
			}

			chosen[region.RenderModelRegion] = pick.RenderModelPermutation;
		}

		return chosen;
	}

	// A collision BSP to build, the node it moves with (-1 for none) and each of its surfaces' global material name (null for none).
	sealed record NodeCollision( int Node, CollisionBsp Bsp, string[] Materials );

	sealed record ObjectModelSets( HashSet<uint> Machines, HashSet<uint> Bipeds, HashSet<uint> Crates );
	static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CacheFile, ObjectModelSets> ObjectModels = new();

	static ObjectModelSets ModelSetsOf( ModelTag hlmt )
	{
		if ( hlmt?.Tag?.Cache is not { } cache )
			return null;

		return ObjectModels.GetValue( cache, static c =>
		{
			var machines = new HashSet<uint>();
			var bipeds = new HashSet<uint>();
			var crates = new HashSet<uint>();
			void Collect( string group, HashSet<uint> dest )
			{
				foreach ( var tag in c.TagsOf( group ) )
				{
					if ( tag.Address != 0 && ObjectTag.IsObject( tag ) && new ObjectTag( tag ).Model is { } m )
						dest.Add( m.Id );
				}
			}
			Collect( "mach", machines );
			Collect( "bipd", bipeds );
			Collect( "bloc", crates );
			return new ObjectModelSets( machines, bipeds, crates );
		} );
	}

	// Whether any machine tag (mach) in this model's map uses this hlmt: moving devices (Zanzibar's wheel, Docks' bridge, Lockout's radar bar) use their author-crafted Havok phmo shapes instead of fragmented collision BSPs.
	static bool IsMachineModel( ModelTag hlmt ) => ModelSetsOf( hlmt )?.Machines.Contains( hlmt.Tag.Id ) == true;

	// Whether any biped tag (bipd) in this model's map uses this hlmt (for articulated ragdolls).
	static bool IsBipedModel( ModelTag hlmt ) => ModelSetsOf( hlmt )?.Bipeds.Contains( hlmt.Tag.Id ) == true;

	// Whether any crate tag (bloc) in this model's map uses this hlmt (for simulated / jointed Havok crates).
	static bool IsCrateModel( ModelTag hlmt ) => ModelSetsOf( hlmt )?.Crates.Contains( hlmt.Tag.Id ) == true;

	// Decodes an animated model's Halo 3 physics model (phmo) solid shapes into per-bone convex bodies off the main thread.
	// Bungie authored clean, thick Havok shapes in phmo for moving machines (Zanzibar's 54-shape wheel vs 199 BSP slivers, Docks' bridge, Isolation's flood door); returns null if no bodies match the render skeleton.
	static CollisionHulls.Prepared PreparePhysicsModelBodies( RenderModelTag model, PhysicsModelTag phmo, string[] bones, Transform[] pose, float scale )
	{
		if ( bones is null )
			return null;

		var bodyShapes = phmo.ReadBodyShapes();
		if ( bodyShapes.Count == 0 )
			return null;

		int RenderNode( int node )
		{
			if ( node < 0 )
				return -1;
			var name = node < phmo.Nodes.Count ? phmo.Nodes[node] : null;
			if ( !string.IsNullOrEmpty( name ) )
				return model.Nodes.FirstOrDefault( n => string.Equals( n.Name, name, StringComparison.OrdinalIgnoreCase ) )?.Index ?? -1;
			return node < model.Nodes.Count ? node : -1;
		}

		var chosen = bodyShapes.GroupBy( b => b.Body.Region )
			.SelectMany( r => r.Where( b => b.Body.Permutation == r.Min( c => c.Body.Permutation ) ) )
			.Select( b => (RenderNode: RenderNode( b.Body.Node ), Entry: b) )
			.Where( x => x.RenderNode >= 0 && x.RenderNode < bones.Length )
			.ToList();
		if ( chosen.Count == 0 )
			return null;

		var preparedBodies = new List<CollisionHulls.PreparedBody>();
		var bodies = new Dictionary<int, int>();
		foreach ( var group in chosen.GroupBy( x => x.RenderNode ) )
		{
			var node = group.Key;
			var firstBody = group.First().Entry.Body;
			var mass = group.Sum( x => x.Entry.Body.Mass );
			var rigid = new CollisionHulls.BodyMass( mass, firstBody.LinearDamping, firstBody.AngularDamping );

			var spheres = new List<Sphere>();
			var capsules = new List<Capsule>();
			var boxes = new List<CollisionHulls.PreparedBox>();
			var hulls = new List<Vector3[]>();
			var materialCounts = new Dictionary<string, int>( StringComparer.OrdinalIgnoreCase );

			foreach ( var (_, entry) in group )
			{
				foreach ( var shape in entry.Shapes )
				{
					if ( !string.IsNullOrEmpty( shape.Material ) )
						materialCounts[shape.Material] = materialCounts.GetValueOrDefault( shape.Material ) + 1;

					switch ( shape.Kind )
					{
						case PhysicsPhantomShapeKind.Sphere:
							spheres.Add( new Sphere( (Vector3)shape.Center * scale, shape.Radius * scale ) );
							break;

						case PhysicsPhantomShapeKind.Pill:
							var bottom = (Vector3)shape.Bottom * scale;
							var top = (Vector3)shape.Top * scale;
							if ( bottom.Distance( top ) < 0.01f )
								spheres.Add( new Sphere( (bottom + top) * 0.5f, shape.Radius * scale ) );
							else
								capsules.Add( new Capsule( bottom, top, shape.Radius * scale ) );
							break;

						case PhysicsPhantomShapeKind.Box:
							var half = ((Vector3)shape.HalfExtents + Vector3.One * shape.Radius) * scale;
							var rot = new Rotation( shape.Rotation.X, shape.Rotation.Y, shape.Rotation.Z, shape.Rotation.W );
							boxes.Add( new CollisionHulls.PreparedBox( half, new Transform( (Vector3)shape.Center * scale, rot.Normal ) ) );
							break;

						case PhysicsPhantomShapeKind.Hull:
							if ( shape.Points.Count >= 4 )
								hulls.Add( shape.Points.Select( p => (Vector3)p * scale ).ToArray() );
							break;
					}
				}
			}

			if ( spheres.Count == 0 && capsules.Count == 0 && boxes.Count == 0 && hulls.Count == 0 )
				continue;

			var mainMaterial = materialCounts.Count > 0 ? materialCounts.MaxBy( c => c.Value ).Key : null;
			var preparedShape = new CollisionHulls.PreparedShape(
				hulls.Count > 0 ? hulls : null, null, null, null,
				spheres.Count > 0 ? spheres : null,
				capsules.Count > 0 ? capsules : null,
				boxes.Count > 0 ? boxes : null );

			bodies[node] = bodies.Count;
			preparedBodies.Add( new CollisionHulls.PreparedBody( bones[node], pose[node], mainMaterial, [preparedShape], rigid ) );
		}

		if ( preparedBodies.Count == 0 )
			return null;

		var joints = CollisionHulls.PlanJoints( n => model.Nodes[n].Parent, model.Nodes.Count, bodies, pose );
		return new CollisionHulls.Prepared( preparedBodies, [], joints );
	}

	// Decodes per-node collision BSP convex pieces, fallback meshes, surface areas and joint frames off the main thread.
	static CollisionHulls.Prepared PrepareCollisionBodies( RenderModelTag model, List<NodeCollision> bsps, string[] bones, Transform[] pose, float scale, Dictionary<int, PhysicsRigidBody> physics, bool allowMeshFallback = true )
	{
		var surfaces = new CollisionHulls.SurfaceSlots( StringComparer.Ordinal );
		var preparedBodies = new List<CollisionHulls.PreparedBody>();
		var bodies = new Dictionary<int, int>();
		foreach ( var node in bsps.GroupBy( b => bones is null ? -1 : Math.Max( b.Node, 0 ) ) )
		{
			var bindPose = node.Key >= 0 ? pose[node.Key] : Transform.Zero;
			var areas = new Dictionary<string, float>();
			foreach ( var bsp in node )
			{
				foreach ( var (surface, i) in bsp.Bsp.Surfaces.Select( ( s, i ) => (s, i) ) )
				{
					if ( bsp.Materials[i] is { } material )
						areas[material] = areas.GetValueOrDefault( material ) + Area( bsp.Bsp, surface );
				}
			}

			var mainMaterial = areas.Count > 0 ? areas.MaxBy( a => a.Value ).Key : null;
			CollisionHulls.BodyMass? rigid = physics.TryGetValue( node.Key, out var r ) ? new CollisionHulls.BodyMass( r.Mass, r.LinearDamping, r.AngularDamping ) : null;
			bodies[node.Key] = bodies.Count;

			var shapes = new List<CollisionHulls.PreparedShape>();
			foreach ( var bsp in node )
			{
				var nodePose = bsp.Node >= 0 ? pose[bsp.Node] : Transform.Zero;
				Vector3 ToBody( System.Numerics.Vector3 p ) => bindPose.PointToLocal( nodePose.PointToWorld( (Vector3)p * scale ) );
				shapes.Add( CollisionHulls.PrepareShape( bsp.Bsp.ConvexPieces( CollisionHulls.MaximumHalfEdges ), ToBody, () =>
				{
					var indices = new List<uint>();
					var triangleSurfaces = new List<byte>();
					for ( var s = 0; s < bsp.Bsp.Surfaces.Count; s++ )
					{
						var corners = bsp.Bsp.Surfaces[s].Corners;
						for ( var i = 1; i + 1 < corners.Length; i++ )
						{
							indices.AddRange( [(uint)corners[0], (uint)corners[i], (uint)corners[i + 1]] );
							triangleSurfaces.Add( surfaces.Add( bsp.Materials[s] ) );
						}
					}
					return (bsp.Bsp.Vertices.Select( ToBody ).ToArray(), indices.ToArray(), triangleSurfaces.ToArray());
				}, allowMeshFallback: allowMeshFallback ) );
			}

			preparedBodies.Add( new CollisionHulls.PreparedBody( node.Key >= 0 ? bones[node.Key] : null, node.Key >= 0 ? bindPose : null, mainMaterial, shapes, rigid ) );
		}

		var joints = bones is not null ? CollisionHulls.PlanJoints( n => model.Nodes[n].Parent, model.Nodes.Count, bodies, pose ) : [];
		return new CollisionHulls.Prepared( preparedBodies, surfaces.Materials, joints );
	}

	// The physics model's mass and damping for each node's body, keyed as AddCollisionBodies groups them (-1 without a skeleton): of each region the first permutation's rigid bodies, as CollisionBsps builds the first permutation's collision.
	static Dictionary<int, PhysicsRigidBody> BodyPhysics( ModelTag hlmt, bool skeleton )
	{
		var result = new Dictionary<int, PhysicsRigidBody>();
		if ( hlmt.PhysicsModel is not { } tag || PhysicsModelTag.For( tag ) is not { } phmo )
			return result;

		var chosen = phmo.RigidBodies.GroupBy( b => b.Region ).SelectMany( r => r.Where( b => b.Permutation == r.Min( c => c.Permutation ) ) );
		foreach ( var node in chosen.GroupBy( b => skeleton ? Math.Max( b.Node, 0 ) : -1 ) )
			result[node.Key] = node.First() with { Mass = node.Sum( b => b.Mass ) };
		return result;
	}

	static float Area( CollisionBsp bsp, CollisionSurface surface )
	{
		var area = 0f;
		for ( var i = 1; i + 1 < surface.Corners.Length; i++ )
		{
			var a = bsp.Vertices[surface.Corners[0]];
			area += System.Numerics.Vector3.Cross( bsp.Vertices[surface.Corners[i]] - a, bsp.Vertices[surface.Corners[i + 1]] - a ).Length() / 2;
		}
		return area;
	}

	// Each collision region's permutation named like the render region's first permutation (else its first): its BSPs with their nodes and surfaces' global material names.
	static List<NodeCollision> CollisionBsps( CollisionModelTag collision, RenderModelTag model, ModelTag hlmt )
	{
		var result = new List<NodeCollision>();
		var globalMaterials = hlmt.GlobalMaterials();
		foreach ( var region in collision.Regions )
		{
			var shown = model.Regions.FirstOrDefault( r => r.Name == region.Name )?.Permutations.FirstOrDefault()?.Name;
			var permutation = region.Permutations.FirstOrDefault( p => p.Name == shown ) ?? region.Permutations.FirstOrDefault();
			if ( permutation is null )
				continue;

			foreach ( var bsp in permutation.Bsps )
			{
				if ( bsp.Bsp.Surfaces.Count == 0 )
					continue;

				var materials = bsp.Bsp.Surfaces.Select( s =>
					s.Material >= 0 && s.Material < collision.Materials.Count && globalMaterials.TryGetValue( collision.Materials[s.Material], out var global ) ? global : null ).ToArray();
				result.Add( new NodeCollision( bsp.Node >= 0 && bsp.Node < model.Nodes.Count ? bsp.Node : -1, bsp.Bsp, materials ) );
			}
		}

		return result;
	}

	const int MaxChoices = 64;

	// The most choices each region may have so all fit in s&box's 64 (a hideable region's "none" included).
	static int ChoicesPerRegion( RenderModelTag model, HashSet<int> hideable )
	{
		for ( var limit = model.Regions.Select( r => r.Permutations.Count ).DefaultIfEmpty( 0 ).Max(); limit > 1; limit-- )
		{
			if ( model.Regions.Sum( r => Math.Min( r.Permutations.Count, limit ) + (hideable.Contains( r.Index ) ? 1 : 0) ) <= MaxChoices )
				return limit;
		}
		return 1;
	}

	// The body group choice of a region a variant hides.
	public const string NoChoice = "none";

	// Render model regions some variant or damage-destroyed state of the hlmt hides (a permutation the render model doesn't have, or a region destroyed by damage).
	static HashSet<int> HideableRegions( RenderModelTag model, ModelTag hlmt )
	{
		var result = new HashSet<int>();
		if ( hlmt is null )
			return result;
		foreach ( var variant in new ObjectModel( hlmt.Tag ).Variants )
		{
			foreach ( var region in variant.Regions )
			{
				if ( region.RenderModelRegion >= 0 && region.Permutations.Any( p => p.RenderModelPermutation < 0 ) )
					result.Add( region.RenderModelRegion );
			}
		}

		// Regions that a damage instant response transitions to Destroyed (state >= 4) need a "none" body group choice
		// when the render model has no destroyed permutation (e.g. Zanzibar main_crane's pin and awning_def's support).
		void MarkByName( string name )
		{
			if ( string.IsNullOrEmpty( name ) )
				return;
			for ( var i = 0; i < model.Regions.Count; i++ )
			{
				if ( string.Equals( model.Regions[i].Name, name, StringComparison.OrdinalIgnoreCase ) )
				{
					result.Add( model.Regions[i].Index );
					return;
				}
			}
		}

		foreach ( var (region, state) in hlmt.RegionStateResponses() )
		{
			if ( state >= (int)global::Blam.DestructibleRegionDamageState.Destroyed )
				MarkByName( region );
		}

		return result;
	}

	// A region's body group choice name: its permutation's name, or its index when unnamed.
	public static string ChoiceName( RenderModelRegion region, int permutation ) =>
		string.IsNullOrEmpty( region.Permutations[permutation].Name ) ? $"{permutation}" : region.Permutations[permutation].Name;

	// Models with more than one node get a skeleton, if their nodes come after their parents.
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

	// The nodes' default pose in model space (s&box units).
	// (materials agent) A mesh's vertex colours (slot 2, format 14: three floats), or null.
	static System.Numerics.Vector3[] VertexColors( RenderGeometry geometry, GeometryMesh mesh, int count )
	{
		var slot = mesh.VertexBuffers.Length > GeometryMesh.SlotVertexColor ? mesh.VertexBuffers[GeometryMesh.SlotVertexColor] : -1;
		if ( geometry.Buffer( slot ) is not { } buffer || buffer.Stride != 12 || buffer.Count < count )
			return null;
		var floats = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>( buffer.Data.Span );
		var colors = new System.Numerics.Vector3[count];
		for ( var i = 0; i < count; i++ )
			colors[i] = new System.Numerics.Vector3( floats[i * 3], floats[i * 3 + 1], floats[i * 3 + 2] );
		return colors;
	}

	// A mesh's ambient PRT (slot 3, format 9: a float per vertex, the visibility's L0 SH coefficient) as the factor MCC scales an object's probe light by: the value over the L0 basis constant, 1 unoccluded (Orbital's ad screen backings, 0.1 in their recess). Null without one; linear and quadratic PRT aren't read.
	static float[] AmbientPrt( RenderGeometry geometry, GeometryMesh mesh, int count )
	{
		var slot = mesh.PrtType == 1 && mesh.VertexBuffers.Length > GeometryMesh.SlotPrt ? mesh.VertexBuffers[GeometryMesh.SlotPrt] : -1;
		if ( geometry.Buffer( slot ) is not { Format: 9, Stride: 4 } buffer || buffer.Count < count )
			return null;
		var floats = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>( buffer.Data.Span );
		var result = new float[count];
		for ( var i = 0; i < count; i++ )
			result[i] = Math.Max( floats[i] / 0.282095f, 0 );
		return result;
	}

	public static Transform[] DefaultPose( RenderModelTag model, float scale ) =>
		model.DefaultPose().Select( p => new Transform( (Vector3)p.Translation * scale, new Rotation( p.Rotation.X, p.Rotation.Y, p.Rotation.Z, p.Rotation.W ) ) ).ToArray();

	// Render model vertices are model space in the default pose: rigid meshes go to their rigid node, skinned vertices to their nodes through the mesh's node map.
	// A pre-lighting decal shader (Gen3Materials.LitAsSurface).
	static bool IsSurfaceDecal( RenderModelTag model, int index ) => index >= 0 && index < model.Materials.Count && model.Materials[index] is { Address: not 0 } shader
		&& Gen3Materials.LitAsSurface( ShaderTag.Get( shader ) );

	// A multiply decal shader drawn in its surface's albedo (Gen3Materials.IsAlbedoDecal).
	static bool IsAlbedoDecal( RenderModelTag model, int index ) => index >= 0 && index < model.Materials.Count && model.Materials[index] is { Address: not 0 } shader
		&& Gen3Materials.IsAlbedoDecal( ShaderTag.Get( shader ) );

	// Keep source indices instead of copying three entire skinned vertices per triangle.
	readonly record struct SurfaceTriangle( List<Gen3SkinnedVertex> Vertices, int I0, int I1, int I2, int Material )
	{
		public Gen3SkinnedVertex VA => Vertices[I0];
		public Gen3SkinnedVertex VB => Vertices[I1];
		public Gen3SkinnedVertex VC => Vertices[I2];
		public Vector3 A => Vertices[I0].Position;
		public Vector3 B => Vertices[I1].Position;
		public Vector3 C => Vertices[I2].Position;
	}

	// Every opaque, non-decal triangle of the model's chosen permutations, in source order.
	static SurfaceTree SurfaceTriangles( RenderModelTag model, RenderGeometry geometry, int perRegion, Func<int, DecodedMesh> decode )
	{
		if ( !Enumerable.Range( 0, model.Materials.Count ).Any( i => IsSurfaceDecal( model, i ) || IsAlbedoDecal( model, i ) ) )
			return null;

		var chosenMeshes = new HashSet<int>();
		foreach ( var region in model.Regions )
		{
			var choiceCount = Math.Min( region.Permutations.Count, perRegion );
			for ( var choice = 0; choice < choiceCount; choice++ )
			{
				var permutation = region.Permutations[choice];
				for ( var m = Math.Max( 0, permutation.Mesh ); permutation.Mesh >= 0 && m < permutation.Mesh + permutation.MeshCount && m < geometry.Meshes.Count; m++ )
					chosenMeshes.Add( m );
			}
		}

		var opaque = new Dictionary<int, bool>();
		bool IsOpaque( int index )
		{
			if ( opaque.TryGetValue( index, out var known ) )
				return known;
			var tag = index >= 0 && index < model.Materials.Count && model.Materials[index] is { Address: not 0 } shader ? ShaderTag.Get( shader ) : null;
			return opaque[index] = tag?.Definition is not null && tag.Kind is not ("decal" or "fur_stencil") && Gen3MaterialModes.Option( tag, "blend_mode" ) is null or "opaque";
		}

		var triangles = new List<SurfaceTriangle>();
		foreach ( var m in chosenMeshes )
		{
			var mesh = geometry.Meshes[m];
			var parts = mesh.Parts.Where( p => p.IsDrawn && IsOpaque( p.Material ) ).ToList();
			if ( parts.Count == 0 || decode( m ) is not { } source )
				continue;
			var vertices = source.Vertices;
			foreach ( var part in parts )
			{
				foreach ( var (a, b, c) in geometry.Triangles( mesh, part ) )
				{
					if ( a >= vertices.Count || b >= vertices.Count || c >= vertices.Count )
						continue;
					triangles.Add( new SurfaceTriangle( vertices, a, b, c, part.Material ) );
				}
			}
		}
		return triangles.Count > 0 ? new SurfaceTree( triangles ) : null;
	}

	// A flat AABB tree. Partition an indirection array so the original triangle ordinal is always
	// available for ties, regardless of which subtree is nearest a decal's centre.
	sealed class SurfaceTree
	{
		const int LeafSize = 8;
		readonly record struct Node( BBox Bounds, int First, int Count, int Right );

		readonly List<SurfaceTriangle> _triangles;
		readonly int[] _order;
		readonly List<Node> _nodes;

		public SurfaceTree( List<SurfaceTriangle> triangles )
		{
			_triangles = triangles;
			_order = Enumerable.Range( 0, triangles.Count ).ToArray();
			_nodes = new List<Node>( 1 + triangles.Count * 3 / LeafSize );
			var boxes = new BBox[triangles.Count];
			for ( var i = 0; i < triangles.Count; i++ )
			{
				var t = triangles[i];
				boxes[i] = new BBox( t.A, t.B ).AddPoint( t.C );
			}
			Build( boxes, 0, triangles.Count );
		}

		int Build( BBox[] boxes, int first, int count )
		{
			var index = _nodes.Count;
			var end = first + count;
			var bounds = boxes[_order[first]];
			for ( var i = first + 1; i < end; i++ )
				bounds = bounds.AddBBox( boxes[_order[i]] );

			if ( count <= LeafSize )
			{
				_nodes.Add( new Node( bounds, first, count, -1 ) );
				return index;
			}

			var size = bounds.Size;
			var axis = size.x >= size.y ? 0 : 1;
			if ( size.z > size[axis] )
				axis = 2;
			var pivot = bounds.Center[axis];
			var middle = first;
			for ( var i = first; i < end; i++ )
			{
				if ( boxes[_order[i]].Center[axis] < pivot )
				{
					(_order[middle], _order[i]) = (_order[i], _order[middle]);
					middle++;
				}
			}
			// Bound recursion depth even for coincident boxes or an isolated outlier.
			if ( Math.Min( middle - first, end - middle ) < count / 4 )
				middle = first + count / 2;

			_nodes.Add( default );
			var left = Build( boxes, first, middle - first );
			var right = Build( boxes, middle, end - middle );
			_nodes[index] = new Node( bounds, left, 0, right );
			return index;
		}

		public SurfaceTriangle? Nearest( Vector3 p )
		{
			var best = float.MaxValue;
			var hit = -1;
			Search( 0, p, ref best, ref hit );
			return hit >= 0 ? _triangles[hit] : null;
		}

		static float LowerBound( Vector3 p, BBox bounds ) =>
			p.DistanceSquared( Vector3.Clamp( p, bounds.Mins, bounds.Maxs ) );

		void Search( int index, Vector3 p, ref float best, ref int hit )
		{
			var node = _nodes[index];
			if ( node.Count == 0 )
			{
				var left = node.First;
				var right = node.Right;
				var a = LowerBound( p, _nodes[left].Bounds );
				var b = LowerBound( p, _nodes[right].Bounds );
				if ( b < a )
				{
					(left, right) = (right, left);
					(a, b) = (b, a);
				}

				// An equal bound can still hold an earlier triangle.
				if ( a <= best )
					Search( left, p, ref best, ref hit );
				if ( b <= best )
					Search( right, p, ref best, ref hit );
				return;
			}

			for ( var i = node.First; i < node.First + node.Count; i++ )
			{
				var ordinal = _order[i];
				var t = _triangles[ordinal];
				var d = p.DistanceSquared( ClosestPoint( p, t.A, t.B, t.C ) );
				if ( d < best || (d == best && ordinal < hit) )
				{
					best = d;
					hit = ordinal;
				}
			}
		}
	}

	// A multiply decal's triangles grouped by the material of the opaque triangle nearest each one's centre, each vertex moved onto that triangle's plane with its uv, normal, tangent and skinning, its own uv kept in the second set.
	static List<(int Surface, List<Gen3SkinnedVertex> Vertices)> AlbedoPieces( List<int> indices, List<Gen3SkinnedVertex> vertices, SurfaceTree surfaces )
	{
		var groups = new Dictionary<int, List<Gen3SkinnedVertex>>();
		for ( var t = 0; t + 2 < indices.Count; t += 3 )
		{
			var p = (vertices[indices[t]].Position + vertices[indices[t + 1]].Position + vertices[indices[t + 2]].Position) / 3;
			var nearest = surfaces.Nearest( p );
			var material = nearest is { } hit ? hit.Material : -1;
			if ( !groups.TryGetValue( material, out var list ) )
				groups[material] = list = new List<Gen3SkinnedVertex>();
			for ( var k = 0; k < 3; k++ )
			{
				var v = vertices[indices[t + k]];
				if ( nearest is { } s )
				{
					var (u, w0, w1) = Barycentric( v.Position, s.A, s.B, s.C );
					// On the surface's plane and skinned as its first vertex, so the copy lies exactly over it (the decal's own mesh floats a little off it, and lost or won the depth test by chance).
					v.Position = s.A * u + s.B * w0 + s.C * w1;
					v.BlendIndices = s.VA.BlendIndices;
					v.BlendWeights = s.VA.BlendWeights;
					v.LightmapTexCoord = v.TexCoord;
					v.TexCoord = s.VA.TexCoord * u + s.VB.TexCoord * w0 + s.VC.TexCoord * w1;
					v.Normal = (s.VA.Normal * u + s.VB.Normal * w0 + s.VC.Normal * w1).Normal;
					var tangent = ((Vector3)s.VA.Tangent * u + (Vector3)s.VB.Tangent * w0 + (Vector3)s.VC.Tangent * w1).Normal;
					v.Tangent = new Vector4( tangent, s.VA.Tangent.w );
				}
				list.Add( v );
			}
		}
		return groups.Select( g => (g.Key, g.Value) ).ToList();
	}

	// p's barycentric weights on triangle abc's plane (outside the triangle too, so a uv continues across it).
	static (float U, float V, float W) Barycentric( Vector3 p, Vector3 a, Vector3 b, Vector3 c )
	{
		var v0 = b - a;
		var v1 = c - a;
		var v2 = p - a;
		float d00 = v0.Dot( v0 ), d01 = v0.Dot( v1 ), d11 = v1.Dot( v1 ), d20 = v2.Dot( v0 ), d21 = v2.Dot( v1 );
		var denom = d00 * d11 - d01 * d01;
		if ( MathF.Abs( denom ) < 1e-12f )
			return (1, 0, 0);
		var v = (d11 * d20 - d01 * d21) / denom;
		var w = (d00 * d21 - d01 * d20) / denom;
		return (1 - v - w, v, w);
	}

	// A decal's triangles grouped by the material of the opaque triangle nearest each one's centre.
	static List<(int Surface, List<int> Indices)> SplitBySurface( List<int> indices, List<Gen3SkinnedVertex> vertices, SurfaceTree surfaces )
	{
		var groups = new Dictionary<int, List<int>>();
		for ( var t = 0; t + 2 < indices.Count; t += 3 )
		{
			var p = (vertices[indices[t]].Position + vertices[indices[t + 1]].Position + vertices[indices[t + 2]].Position) / 3;
			var nearest = surfaces.Nearest( p );
			var material = nearest is { } hit ? hit.Material : -1;
			if ( !groups.TryGetValue( material, out var list ) )
				groups[material] = list = new List<int>();
			list.Add( indices[t] );
			list.Add( indices[t + 1] );
			list.Add( indices[t + 2] );
		}
		return groups.Select( g => (g.Key, g.Value) ).ToList();
	}

	// The point of triangle abc nearest p (Ericson, Real-Time Collision Detection 5.1.5).
	static Vector3 ClosestPoint( Vector3 p, Vector3 a, Vector3 b, Vector3 c )
	{
		var ab = b - a;
		var ac = c - a;
		var ap = p - a;
		float d1 = ab.Dot( ap ), d2 = ac.Dot( ap );
		if ( d1 <= 0 && d2 <= 0 )
			return a;
		var bp = p - b;
		float d3 = ab.Dot( bp ), d4 = ac.Dot( bp );
		if ( d3 >= 0 && d4 <= d3 )
			return b;
		var vc = d1 * d4 - d3 * d2;
		if ( vc <= 0 && d1 >= 0 && d3 <= 0 )
			return a + ab * (d1 / (d1 - d3));
		var cp = p - c;
		float d5 = ab.Dot( cp ), d6 = ac.Dot( cp );
		if ( d6 >= 0 && d5 <= d6 )
			return c;
		var vb = d5 * d2 - d1 * d6;
		if ( vb <= 0 && d2 >= 0 && d6 <= 0 )
			return a + ac * (d2 / (d2 - d6));
		var va = d3 * d6 - d5 * d4;
		if ( va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0 )
			return b + (c - b) * ((d4 - d3) / ((d4 - d3) + (d5 - d6)));
		var denom = 1 / (va + vb + vc);
		return a + ab * (vb * denom) + ac * (vc * denom);
	}

	static List<Gen3SkinnedVertex> ReadVertices( RenderGeometry geometry, GeometryMesh mesh, GeometryVertices source, int nodeCount, float scale )
	{
		nodeCount = Math.Max( 1, nodeCount );
		var map = mesh.Index < geometry.NodeMaps.Count ? geometry.NodeMaps[mesh.Index] : Array.Empty<byte>();
		int Node( int raw )
		{
			var node = map.Length > 0 ? raw < map.Length ? map[raw] : 0 : raw;
			return node < nodeCount ? node : 0;
		}

		var rigidNode = mesh.RigidNode >= 0 && mesh.RigidNode < nodeCount ? mesh.RigidNode : 0;
		var vertices = new List<Gen3SkinnedVertex>( source.Count );
		for ( var i = 0; i < source.Count; i++ )
		{
			var normal = source.Normals[i];
			var tangent = source.Tangents?[i] ?? System.Numerics.Vector3.UnitX;
			var binormal = source.Binormals?[i] ?? System.Numerics.Vector3.UnitY;

			var indices = new Color32( (byte)rigidNode, 0, 0, 0 );
			var weights = new Color32( 255, 0, 0, 0 );
			if ( source.NodeIndices is { } nodes && source.NodeWeights is { } w )
			{
				// Weights are out of 255 and sum to 254-256; the first takes up the difference.
				int w1 = w[i * 4 + 1], w2 = w[i * 4 + 2], w3 = w[i * 4 + 3];
				var w0 = Math.Clamp( 255 - w1 - w2 - w3, 0, 255 );
				indices = new Color32( (byte)Node( nodes[i * 4] ), (byte)Node( nodes[i * 4 + 1] ), (byte)Node( nodes[i * 4 + 2] ), (byte)Node( nodes[i * 4 + 3] ) );
				weights = new Color32( (byte)w0, (byte)w1, (byte)w2, (byte)w3 );
			}

			vertices.Add( new Gen3SkinnedVertex
			{
				Position = (Vector3)source.Positions[i] * scale,
				Normal = normal,
				Tangent = Gen3Vertex.Tangent4( normal, tangent, binormal ),
				TexCoord = source.TexCoords[i],
				BlendIndices = indices,
				BlendWeights = weights,
			} );
		}

		return vertices;
	}

	static Material _emptyPlaceholder;

	// Placeholder material for degenerate empty-choice/hidden-region meshes: uses halo3_shader so Gen3ObjectRecords.IsHalo3Renderer stays true and the renderer stays GPU-resident.
	static Material EmptyPlaceholderMaterial() =>
		_emptyPlaceholder ??= Material.Create( "halo3/empty_placeholder.vmat", Gen3Materials.ShaderPath ) ?? Material.Load( "materials/dev/reflectivity_30.vmat" );

	static Mesh EmptyMesh( string name, Material material )
	{
		var mesh = new Mesh( name, material );
		mesh.CreateVertexBuffer( 3, new List<Gen3Vertex> { default, default, default } );
		mesh.CreateIndexBuffer( 3, new List<int> { 0, 1, 2 } );
		mesh.Bounds = new BBox( Vector3.Zero, Vector3.Zero );
		return mesh;
	}

	static BBox?[] BoneBounds( Transform[] pose, List<Gen3SkinnedVertex> vertices )
	{
		var bounds = new BBox?[pose.Length];
		void Include( int bone, int weight, Vector3 position )
		{
			if ( weight == 0 || bone >= pose.Length )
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

		return bounds;
	}

	static void MergeBounds( BBox?[] bounds, BBox?[] source )
	{
		for ( var i = 0; i < source.Length; i++ )
		{
			if ( source[i] is { } box )
				bounds[i] = bounds[i]?.AddBBox( box ) ?? box;
		}
	}

	// Adds the nodes as bones, parents first, each bounded by the vertices it moves.
	static void AddBones( ModelBuilder builder, IReadOnlyList<int> parents, string[] names, Transform[] pose, BBox?[] bounds )
	{
		for ( var i = 0; i < names.Length; i++ )
		{
			var parent = parents[i];
			builder.AddBone( names[i], pose[i].Position, pose[i].Rotation, bounds[i] ?? new BBox( Vector3.Zero, Vector3.Zero ), parent < 0 ? null : names[parent] );
		}
	}

	// Collects attachment names and transforms from a render model without touching ModelBuilder.
	static List<PreparedMarker> PrepareMarkers( RenderModelTag model, string[] bones, Transform[] pose, float scale )
	{
		var taken = new HashSet<string>( bones ?? [], StringComparer.OrdinalIgnoreCase );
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
			var local = new Transform( (Vector3)marker.Translation * scale, new Rotation( marker.Rotation.X, marker.Rotation.Y, marker.Rotation.Z, marker.Rotation.W ) );
			if ( bones is not null )
				markers.Add( new PreparedMarker( name, local.Position, local.Rotation, bones[node] ) );
			else
			{
				var world = pose.Length > 0 ? pose[node].ToWorld( local ) : local;
				markers.Add( new PreparedMarker( name, world.Position, world.Rotation, null ) );
			}
		}

		return markers;
	}

	static void ApplyMarkers( ModelBuilder builder, IReadOnlyList<PreparedMarker> markers )
	{
		foreach ( var marker in markers )
		{
			if ( marker.Bone is not null )
				builder.AddAttachment( marker.Name, marker.Position, marker.Rotation, marker.Bone );
			else
				builder.AddAttachment( marker.Name, marker.Position, marker.Rotation );
		}
	}
}

// Loads a model tag (hlmt) as mount://halo3/<hlmt path>.vmdl, preparing geometry and animations off the main thread from the first of its maps whose render model geometry isn't stripped.
sealed class RenderModelLoader( IReadOnlyList<(string MapPath, uint TagId)> sources ) : Gen3Loader
{
	protected override bool PreparesOffMainThread => true;

	sealed record State( int Index, TagEntry Tag, RenderModelBuilder.Prepared Model );

	// The hlmt for variants, collision, physics and animations; without an object reader for the game the model is its render geometry alone.
	ModelTag ObjectParts( TagEntry hlmt ) => Host.Reads( Gen3Parts.Objects ) ? new ModelTag( hlmt ) : null;

	protected override object Prepare()
	{
		for ( var i = 0; i < sources.Count; i++ )
		{
			var (mapPath, tagId) = sources[i];
			var tag = Host.GetCache( mapPath ).GetTag( tagId );
			if ( tag is null || new ModelTag( tag ).RenderModel is not { } renderModel )
				continue;

			try
			{
				if ( RenderModelBuilder.Prepare( Path, new RenderModelTag( renderModel ), ObjectParts( tag ), Halo3Mount.WorldScale ) is { } prepared )
					return new State( i, tag, prepared );
			}
			catch ( Exception e )
			{
				Host.Logger.Warning( e, $"Couldn't build {tag}: {e.Message}" );
			}
		}

		return null;
	}

	protected override object Build( object prepared )
	{
		var state = (State)prepared;
		try
		{
			if ( RenderModelBuilder.BuildPrepared( state.Model ) is { } model )
				return model;
		}
		catch ( Exception e )
		{
			Host.Logger.Warning( e, $"Couldn't build {state.Tag}: {e.Message}" );
		}

		// If the prepared source had no supported materials or failed during build, fall back to any remaining maps.
		for ( var i = state.Index + 1; i < sources.Count; i++ )
		{
			var (mapPath, tagId) = sources[i];
			var tag = Host.GetCache( mapPath ).GetTag( tagId );
			if ( tag is null || new ModelTag( tag ).RenderModel is not { } renderModel )
				continue;

			try
			{
				if ( RenderModelBuilder.Build( Path, new RenderModelTag( renderModel ), ObjectParts( tag ), Halo3Mount.WorldScale ) is { } model )
					return model;
			}
			catch ( Exception e )
			{
				Host.Logger.Warning( e, $"Couldn't build {tag}: {e.Message}" );
			}
		}

		return null;
	}
}
