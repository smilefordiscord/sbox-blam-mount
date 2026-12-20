using System.Threading;
using Blam.Halo3;
using Blam.Halo3.Tags;

namespace Sandbox.Mounting.Blam.Halo3;

// The scenario's placed decals laid onto the level: per scene BSP, its runtime decals (the scenario decals in that BSP) projected onto its render triangles (DecalProjector), drawn with each decal's render method lit like the surface under it.
// Blended decals are merged into a few small models under "<bsp> decals" (DecalBatches: per grid cell, meshes in placement order wherever decals overlap), as s&box sorts translucent objects by the camera's distance to their bounds: one map-wide model had the camera inside its bounds and drew over every particle (Sandtrap's jump pad sand cut by the shaft's stone edge decal). Pre-lighting multiply decals, drawn as opaque copies of the surface, stay in one model per BSP. A decal listed by two BSPs goes in once, on the first that takes it.
// The projection is done on a worker (Start); materials and models are made on the main thread (Build).
static class Halo3DecalBuilder
{
	public static void Build( Gen3Mount mount, CacheFile cache, List<Model> models ) => Build( mount, cache, models, Start( mount, cache ) );

	// Starts projecting every BSP's decals on a worker, inside the mount's Read so shutdown waits for it.
	public static Task<List<PreparedBsp>> Start( Gen3Mount mount, CacheFile cache, CancellationToken cancel = default, uint? bspMask = null ) =>
		Task.Run( () => mount.Read( () => Prepare( mount, cache, bspMask, cancel ) ), cancel );

	public static void Build( Gen3Mount mount, CacheFile cache, List<Model> models, Task<List<PreparedBsp>> prepared )
	{
		var bsps = prepared.GetAwaiter().GetResult();
		var materials = new Dictionary<(DecalSystemEntry, Halo3Lighting, Halo3Lightmap, string), Material>();
		foreach ( var bsp in bsps )
		{
			try
			{
				BuildBsp( mount, cache, bsp, materials, models );
			}
			catch ( Exception e )
			{
				mount.Logger.Warning( e, $"Couldn't lay {bsp.Reference.Bsp}'s decals: {e.Message}" );
			}
		}
	}

	// A blended decal's piece: its material's key and name, its triangles, and each level triangle it covers with the bounds of what it puts there.
	internal sealed record PreparedPiece( DecalSystemEntry Decal, Halo3Lighting Lighting, string SurfaceTerms, TagEntry Surface, string MaterialName, List<Halo3Vertex> Vertices, List<(int Triangle, System.Numerics.Vector3 Min, System.Numerics.Vector3 Max)> Triangles );

	internal sealed record PreparedDecal( int Index, List<PreparedPiece> Pieces );

	// A region of a level triangle under pre-lighting multiply decals, drawn as the surface with up to three of them in its albedo.
	internal sealed record AlbedoRegion( int BspMaterial, Halo3Lighting Lighting, Halo3Cubemap Cubemap, List<DecalSystemEntry> Layers, List<Halo3Vertex> Vertices );

	internal sealed record PreparedBsp( ScenarioStructureBsp Reference, StructureBspTag Bsp, List<PreparedDecal> Decals, List<AlbedoRegion> Albedo );

	static List<PreparedBsp> Prepare( Gen3Mount mount, CacheFile cache, uint? bspMask, CancellationToken cancel )
	{
		var scenario = new ScenarioTag( cache.Scenario );
		var bsps = new ScenarioStructureBsps( cache );
		var placed = new HashSet<(TagEntry, System.Numerics.Vector3)>();
		var systems = new Dictionary<TagEntry, DecalSystemTag>();
		var vmf = StructureBspBuilder.Vmf( cache, scenario );
		var airProbes = vmf is null ? null : ScenarioLightmapProbes.For( scenario, vmf.Sky )?.AirProbes.Where( a => !a.Probe.IsZero ).ToList();
		var prepared = new List<PreparedBsp>();
		foreach ( var reference in bspMask is { } mask ? bsps.BspsInMask( mask ) : bsps.SceneBsps )
		{
			cancel.ThrowIfCancellationRequested();
			if ( reference.Bsp is null )
				continue;

			try
			{
				if ( PrepareBsp( mount, scenario, bsps, reference, placed, systems, vmf, airProbes ) is { } bsp )
					prepared.Add( bsp );
			}
			catch ( Exception e )
			{
				mount.Logger.Warning( e, $"Couldn't lay {reference.Bsp}'s decals: {e.Message}" );
			}
		}
		return prepared;
	}

	static PreparedBsp PrepareBsp( Gen3Mount mount, ScenarioTag scenario, ScenarioStructureBsps bsps, ScenarioStructureBsp reference, HashSet<(TagEntry, System.Numerics.Vector3)> placed, Dictionary<TagEntry, DecalSystemTag> systems, VmfBake vmf, List<AirProbe> airProbes )
	{
		var bsp = new StructureBspTag( reference.Bsp );
		DecalSystemTag SystemOf( TagEntry tag )
		{
			if ( !systems.TryGetValue( tag, out var system ) )
				systems[tag] = system = new DecalSystemTag( tag );
			return system;
		}

		var decals = BspDecals.Read( bsp, scenario );
		if ( decals.Count == 0 )
			return PreparePreplaced( mount, reference, bsp, SystemOf, vmf, airProbes );
		if ( reference.Lightmap is null )
			return null;

		decals.RemoveAll( d => d.Decal is null || d.Decal.Class != DecalSystemTag.Class || placed.Contains( (d.Decal, d.Position) ) );
		if ( decals.Count == 0 )
			return null;

		// Only the level triangles near a decal are kept.
		var regions = decals.Select( d => DecalProjector.Region( SystemOf( d.Decal ), d.Position, d.Scale ) ).ToList();
		var lightmapBsp = new LightmapBspTag( reference.Lightmap );
		if ( DecalSurfaces.Build( bsp, lightmapBsp, lightmapBsp.Geometry(), bsp.LoadResources(), regions, vmf ) is not { } surfaces )
			return null;

		var path = Halo3Mount.ResourcePath( reference.Bsp.Path );
		var projector = new DecalProjector( surfaces );
		var cubemapOf = StructureBspBuilder.Cubemaps( bsps, reference );
		var prepared = new List<PreparedDecal>();
		var albedoPieces = new List<(int Decal, PlacedDecal Piece)>();

		for ( var decalIndex = 0; decalIndex < decals.Count; decalIndex++ )
		{
			var decal = decals[decalIndex];
			var system = SystemOf( decal.Decal );

			var pieces = projector.Place( system, decal.Rotation, decal.Position, decal.Scale );
			if ( pieces.Count == 0 )
				continue;
			placed.Add( (decal.Decal, decal.Position) );
			var own = new List<PreparedPiece>();

			foreach ( var piece in pieces )
			{
				if ( Halo3Materials.IsAlbedoDecal( piece.Decal ) )
				{
					albedoPieces.Add( (decalIndex, piece) );
					continue;
				}

				// Lit with the terms of the BSP material it lies on (Halo3Materials.LightLike), one material per decal, lighting and surface terms.
				var lighting = Lighting( piece.Group );
				var surface = Halo3Materials.LitAsSurface( piece.Decal.RenderMethod ) && piece.Material >= 0 && piece.Material < bsp.Materials.Count ? bsp.Materials[piece.Material] : null;
				var terms = surface is null ? "" : Halo3Materials.SurfaceTermsKey( piece.Decal.RenderMethod, ShaderTag.Get( surface ) );
				var index = system.Decals.ToList().IndexOf( piece.Decal );
				var on = surface is null ? "" : $"_on_{System.IO.Path.GetFileName( Halo3Mount.ResourcePath( surface.Path ) )}";
				var name = $"{mount.BuiltName( path )}/decals/{MccMount.ResourcePath( system.Tag.Path )}_{index}_{lighting.ToString().ToLowerInvariant()}{on}.vmat";

				var vertices = new List<Halo3Vertex>( piece.Triangles.Count );
				foreach ( var v in piece.Triangles )
					vertices.Add( Vertex( v ) );
				// Without polygons a piece's own triangles go under level triangle -1, overlapping any such piece by bounds.
				var triangles = new List<(int Triangle, System.Numerics.Vector3 Min, System.Numerics.Vector3 Max)>();
				foreach ( var (triangle, points) in piece.Polygons ?? [(-1, piece.Triangles.ToArray())] )
				{
					var (min, max) = (new System.Numerics.Vector3( float.MaxValue ), new System.Numerics.Vector3( float.MinValue ));
					foreach ( var p in points )
						(min, max) = (System.Numerics.Vector3.Min( min, p.Position ), System.Numerics.Vector3.Max( max, p.Position ));
					triangles.Add( (triangle, min, max) );
				}
				own.Add( new PreparedPiece( piece.Decal, lighting, terms, surface, name, vertices, triangles ) );
			}

			if ( own.Count > 0 )
				prepared.Add( new PreparedDecal( decalIndex, own ) );
		}

		// Each level triangle under them split where they overlap, every region drawn once with all the decals over it in drawing order, as MCC multiplies each into the same albedo (one copy of the surface per decal z-fought where they overlapped).
		var albedo = new List<AlbedoRegion>();
		foreach ( var triangle in albedoPieces.SelectMany( a => a.Piece.Polygons.Select( p => (a.Decal, a.Piece, p.Triangle, p.Points) ) ).GroupBy( x => x.Triangle ) )
		{
			var (ia, ib, ic, groupIndex, bspMaterial) = surfaces.Triangles[triangle.Key];
			var (va, vb, vc) = (surfaces.Vertices[ia], surfaces.Vertices[ib], surfaces.Vertices[ic]);
			var group = surfaces.Groups[groupIndex];
			var lighting = Lighting( group );
			var cubemap = cubemapOf( group.Instance >= 0
				? StructureBspBuilder.InstanceCubemap( bsp, bsp.Instances[group.Instance] )
				: bsp.Clusters.FirstOrDefault( c => c.Mesh == group.Mesh )?.Cubemaps.FirstOrDefault() );
			var pieces = new List<(int Decal, System.Numerics.Vector2[] Polygon, DecalUvMap Uv, DecalSystemEntry Entry)>();
			foreach ( var x in triangle )
			{
				var st = x.Points.Select( q => Barycentric( q.Position, va.Position, vb.Position, vc.Position ) ).ToArray();
				if ( DecalUvMap.Fit( st, x.Points.Select( q => q.TexCoord ).ToArray() ) is { } uv )
					pieces.Add( (x.Decal, st, uv, x.Piece.Decal) );
			}
			foreach ( var region in DecalOverlay.Overlay( pieces.Select( ( x, n ) => (x.Decal, n, x.Polygon, x.Uv) ) ) )
			{
				var layers = region.Layers.Take( 3 ).ToList();
				var points = region.Polygon.Select( st => SurfaceVertex( va, vb, vc, st, layers.Select( l => l.Uv.At( st ) ).ToList() ) ).ToList();
				var vertices = new List<Halo3Vertex>();
				for ( var k = 1; k + 1 < points.Count; k++ )
				{
					vertices.Add( points[0] );
					vertices.Add( points[k] );
					vertices.Add( points[k + 1] );
				}
				albedo.Add( new AlbedoRegion( bspMaterial, lighting, cubemap, layers.Select( l => pieces[l.Piece].Entry ).ToList(), vertices ) );
			}
		}

		return prepared.Count == 0 && albedo.Count == 0 ? null : new PreparedBsp( reference, bsp, prepared, albedo );
	}

	// Reach's preplaced decals: strips already projected onto the BSP in sbsp +0x328/+0x334/+0x340, clipped to their 0..1 texture rectangle, lit by the nearest vMF air probe (or the sky's probe), and drawn through the same DecalBatches / CreateDecal path.
	static PreparedBsp PreparePreplaced( Gen3Mount mount, ScenarioStructureBsp reference, StructureBspTag bsp, Func<TagEntry, DecalSystemTag> systemOf, VmfBake vmf, List<AirProbe> airProbes )
	{
		var preplaced = PreplacedDecals.Read( bsp );
		if ( preplaced.Count == 0 )
			return null;

		LightProbe ProbeAt( System.Numerics.Vector3 point )
		{
			if ( airProbes is { Count: > 0 } )
				return airProbes.MinBy( a => System.Numerics.Vector3.DistanceSquared( a.Position, point ) ).Probe;
			return vmf?.Sky;
		}

		var path = Halo3Mount.ResourcePath( reference.Bsp.Path );
		var prepared = new List<PreparedDecal>();
		for ( var i = 0; i < preplaced.Count; i++ )
		{
			var decal = preplaced[i];
			if ( decal.DecalSystem is null || decal.DecalSystem.Class != DecalSystemTag.Class )
				continue;

			var system = systemOf( decal.DecalSystem );
			if ( decal.Definition < 0 || decal.Definition >= system.Decals.Count )
				continue;

			var clipped = PreplacedDecals.Clip( decal );
			if ( clipped.Count < 3 )
				continue;

			var entry = system.Decals[decal.Definition];
			var probe = ProbeAt( decal.Center );
			var lighting = probe is not null ? Halo3Lighting.PerVertex : Halo3Lighting.Flat;
			var light = probe is not null ? ReachVmf.Vertex( probe ) : default;
			var name = $"{mount.BuiltName( path )}/decals/{MccMount.ResourcePath( system.Tag.Path )}_{decal.Definition}_{lighting.ToString().ToLowerInvariant()}.vmat";
			var vertices = new List<Halo3Vertex>( clipped.Count );
			var (min, max) = (new System.Numerics.Vector3( float.MaxValue ), new System.Numerics.Vector3( float.MinValue ));
			foreach ( var v in clipped )
			{
				vertices.Add( Vertex( v with { Light = light } ) );
				(min, max) = (System.Numerics.Vector3.Min( min, v.Position ), System.Numerics.Vector3.Max( max, v.Position ));
			}
			prepared.Add( new PreparedDecal( i, [new PreparedPiece( entry, lighting, "", null, name, vertices, [(-1, min, max)] )] ) );
		}

		return prepared.Count == 0 ? null : new PreparedBsp( reference, bsp, prepared, [] );
	}

	static void BuildBsp( Gen3Mount mount, CacheFile cache, PreparedBsp prepared, Dictionary<(DecalSystemEntry, Halo3Lighting, Halo3Lightmap, string), Material> materials, List<Model> models )
	{
		var (reference, bsp, decals, albedo) = prepared;
		var path = Halo3Mount.ResourcePath( reference.Bsp.Path );
		var name = System.IO.Path.GetFileName( path );
		var lightmap = reference.Lightmap is null ? null : Halo3Lightmap.ForBsp( cache, reference.Lightmap );
		var meshes = new Dictionary<Material, List<Halo3Vertex>>();
		var blended = new List<(Material Material, List<Halo3Vertex> Vertices)>();
		var blendedPieces = new List<DecalBatches.Piece>();
		var materialIds = new Dictionary<Material, int>();

		// Pre-lighting multiply decals: drawn as the surface under them, its own material (as StructureBspBuilder names and makes it: lighting path, cube map) with up to three decals in its albedo, per BSP material, lighting, cube map and decals.
		var surfaceMaterials = new Dictionary<(int, Halo3Lighting, Halo3Cubemap, DecalSystemEntry, DecalSystemEntry, DecalSystemEntry), Material>();
		Material SurfaceMaterial( int bspMaterial, Halo3Lighting lighting, Halo3Cubemap cubemap, IReadOnlyList<DecalSystemEntry> layers )
		{
			if ( bspMaterial < 0 || bspMaterial >= bsp.Materials.Count || bsp.Materials[bspMaterial] is not { } shader )
				return null;
			// The level's own material reflects no cube map where its shader doesn't (Halo3Materials.UsesDynamicCubemap).
			if ( cubemap is not null && !Halo3Materials.UsesDynamicCubemap( shader ) )
				cubemap = null;
			var key = (bspMaterial, lighting, cubemap, layers.ElementAtOrDefault( 0 ), layers.ElementAtOrDefault( 1 ), layers.ElementAtOrDefault( 2 ));
			if ( surfaceMaterials.TryGetValue( key, out var material ) )
				return material;
			// A copy: Halo3Materials.Create shares the level's own material.
			var name = StructureBspBuilder.MaterialName( mount.BuiltName( path ), shader, lighting, cubemap );
			material = Halo3MaterialParams.CreateCopy( mount.Materials.Create( name, shader, lighting, lighting == Halo3Lighting.PerPixel ? lightmap : null, cubemap: cubemap ), name.Replace( ".vmat", $"_decal{surfaceMaterials.Count}.vmat" ) );
			if ( material is not null )
			{
				for ( var k = 0; k < layers.Count; k++ )
					mount.Materials.AddDecalAlbedo( material, k, layers[k] );
				Halo3MaterialParams.Commit( material );
			}
			return surfaceMaterials[key] = material;
		}

		foreach ( var decal in decals )
		{
			var own = new Dictionary<Material, (List<Halo3Vertex> Vertices, Dictionary<int, (System.Numerics.Vector3 Min, System.Numerics.Vector3 Max)> Triangles)>();
			foreach ( var piece in decal.Pieces )
			{
				var key = (piece.Decal, piece.Lighting, piece.Lighting == Halo3Lighting.PerPixel ? lightmap : null, piece.SurfaceTerms);
				if ( !materials.TryGetValue( key, out var material ) )
					materials[key] = material = mount.Materials.CreateDecal( piece.MaterialName, piece.Decal, piece.Lighting, lightmap, piece.Surface is null ? null : ShaderTag.Get( piece.Surface ) );
				if ( material is null )
					continue;

				if ( !own.TryGetValue( material, out var mine ) )
					own[material] = mine = (new List<Halo3Vertex>(), new Dictionary<int, (System.Numerics.Vector3 Min, System.Numerics.Vector3 Max)>());
				mine.Vertices.AddRange( piece.Vertices );
				foreach ( var (triangle, pieceMin, pieceMax) in piece.Triangles )
				{
					var (min, max) = mine.Triangles.TryGetValue( triangle, out var b ) ? b : (new System.Numerics.Vector3( float.MaxValue ), new System.Numerics.Vector3( float.MinValue ));
					mine.Triangles[triangle] = (System.Numerics.Vector3.Min( min, pieceMin ), System.Numerics.Vector3.Max( max, pieceMax ));
				}
			}

			// Each material's triangles of this decal, in the order its pieces came, for DecalBatches.
			foreach ( var (material, (vertices, triangles)) in own )
			{
				if ( vertices.Count < 3 || triangles.Count == 0 )
					continue;
				if ( !materialIds.TryGetValue( material, out var id ) )
					materialIds[material] = id = materialIds.Count;
				blendedPieces.Add( new DecalBatches.Piece( decal.Index, id, triangles.Values.Select( t => t.Min ).Aggregate( System.Numerics.Vector3.Min ), triangles.Values.Select( t => t.Max ).Aggregate( System.Numerics.Vector3.Max ), triangles ) );
				blended.Add( (material, vertices) );
			}
		}

		foreach ( var region in albedo )
		{
			if ( SurfaceMaterial( region.BspMaterial, region.Lighting, region.Cubemap, region.Layers ) is not { } material )
				continue;
			if ( !meshes.TryGetValue( material, out var vertices ) )
				meshes[material] = vertices = new List<Halo3Vertex>();
			vertices.AddRange( region.Vertices );
		}

		if ( meshes.Count == 0 && blended.Count == 0 )
			return;

		var root = new GameObject( true, $"{name} decals" );
		AddModel( root, $"{mount.BuiltName( path )}_decals.vmdl", meshes.Select( m => (m.Key, m.Value) ), models );
		var groups = DecalBatches.Group( blendedPieces, BlendedCell );
		for ( var k = 0; k < groups.Count; k++ )
		{
			var go = new GameObject( root, true, $"blended {k}" );
			AddModel( go, $"{mount.BuiltName( path )}_decal{k}.vmdl", groups[k].Select( b => (blended[b.Pieces[0]].Material, b.Pieces.SelectMany( i => blended[i].Vertices ).ToList()) ), models );
		}
	}

	// Blended decals merge per cell of this size in world units (Icebox's 405 decal objects make 103), kept small for the distance sort against particles.
	const float BlendedCell = 4;

	static void AddModel( GameObject go, string modelName, IEnumerable<(Material Material, List<Halo3Vertex> Vertices)> meshes, List<Model> models )
	{
		var builder = Model.Builder.WithName( modelName );
		var held = new List<Material>();
		var count = 0;
		foreach ( var (material, vertices) in meshes )
		{
			if ( vertices.Count < 3 )
				continue;
			held.Add( material );
			var mesh = new Mesh( material );
			mesh.CreateVertexBuffer( vertices.Count, vertices );
			mesh.CreateIndexBuffer( vertices.Count, Enumerable.Range( 0, vertices.Count ).ToList() );
			mesh.Bounds = BBox.FromPoints( vertices.Select( v => v.Position ) );
			builder.AddMesh( mesh );
			count++;
		}
		if ( count == 0 )
			return;

		var model = builder.Create().HoldMaterials( held );
		models.Add( model );
		var renderer = go.AddComponent<ModelRenderer>();
		renderer.Model = model;
		renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
	}

	static Halo3Lighting Lighting( DecalSurfaceGroup group ) => StructureBspBuilder.LightingOf( group.Lighting );

	// A point's (s, t) in a triangle: p = a + s (b - a) + t (c - a).
	static System.Numerics.Vector2 Barycentric( System.Numerics.Vector3 p, System.Numerics.Vector3 a, System.Numerics.Vector3 b, System.Numerics.Vector3 c )
	{
		var (e1, e2, d) = (b - a, c - a, p - a);
		var (d00, d01, d11) = (System.Numerics.Vector3.Dot( e1, e1 ), System.Numerics.Vector3.Dot( e1, e2 ), System.Numerics.Vector3.Dot( e2, e2 ));
		var (d20, d21) = (System.Numerics.Vector3.Dot( d, e1 ), System.Numerics.Vector3.Dot( d, e2 ));
		var den = d00 * d11 - d01 * d01;
		return den == 0 ? default : new System.Numerics.Vector2( (d11 * d20 - d01 * d21) / den, (d00 * d21 - d01 * d20) / den );
	}

	// The level surface at (s, t) of its triangle, with the decals' u/v over it (up to three).
	static Halo3Vertex SurfaceVertex( DecalSurfaceVertex a, DecalSurfaceVertex b, DecalSurfaceVertex c, System.Numerics.Vector2 st, List<System.Numerics.Vector2> uvs )
	{
		System.Numerics.Vector3 L3( System.Numerics.Vector3 x, System.Numerics.Vector3 y, System.Numerics.Vector3 z ) => x + st.X * (y - x) + st.Y * (z - x);
		System.Numerics.Vector2 L2( System.Numerics.Vector2 x, System.Numerics.Vector2 y, System.Numerics.Vector2 z ) => x + st.X * (y - x) + st.Y * (z - x);
		var normal = System.Numerics.Vector3.Normalize( L3( a.Normal, b.Normal, c.Normal ) );
		var light = new VertexLighting( L3( a.Light.Intensity, b.Light.Intensity, c.Light.Intensity ), L3( a.Light.C0, b.Light.C0, c.Light.C0 ), L3( a.Light.C1, b.Light.C1, c.Light.C1 ),
			L3( a.Light.C2, b.Light.C2, c.Light.C2 ), L3( a.Light.C3, b.Light.C3, c.Light.C3 ) );
		System.Numerics.Vector2 Uv( int k ) => k < uvs.Count ? uvs[k] : new System.Numerics.Vector2( -1, -1 );
		return new Halo3Vertex
		{
			Position = (Vector3)L3( a.Position, b.Position, c.Position ) * Halo3Mount.WorldScale,
			Normal = normal,
			Tangent = Halo3Vertex.Tangent4( normal, L3( a.Tangent, b.Tangent, c.Tangent ), L3( a.Binormal, b.Binormal, c.Binormal ) ),
			TexCoord = L2( a.TexCoord, b.TexCoord, c.TexCoord ),
			LightmapTexCoord = L2( a.LightmapTexCoord, b.LightmapTexCoord, c.LightmapTexCoord ),
			Sh0 = new Vector4( light.C0, light.Intensity.X ),
			Sh1 = new Vector4( light.C1, light.Intensity.Y ),
			Sh2 = new Vector4( light.C2, light.Intensity.Z ),
			Sh3 = new Vector4( light.C3, 0 ),
			DecalTexCoords = new Vector4( Uv( 0 ).X, Uv( 0 ).Y, Uv( 1 ).X, Uv( 1 ).Y ),
			DecalTexCoord2 = Uv( 2 ),
		};
	}

	static Halo3Vertex Vertex( DecalVertex v )
	{
		var vertex = new Halo3Vertex
		{
			Position = (Vector3)v.Position * Halo3Mount.WorldScale,
			Normal = v.Normal,
			Tangent = Halo3Vertex.Tangent4( v.Normal, v.Tangent, v.Binormal ),
			TexCoord = v.TexCoord,
			LightmapTexCoord = v.LightmapTexCoord,
			Sh0 = new Vector4( v.Light.C0, v.Light.Intensity.X ),
			Sh1 = new Vector4( v.Light.C1, v.Light.Intensity.Y ),
			Sh2 = new Vector4( v.Light.C2, v.Light.Intensity.Z ),
			Sh3 = new Vector4( v.Light.C3, 0 ),
		};
		return vertex;
	}
}
