namespace Sandbox.Mounting.Blam;

// Level geometry as s&box draws compiled scenes: a material's fragments (a cluster's or an instance's triangles) packed into aggregate models that AggregateRenderer draws and the GPU culls per fragment.
static class AggregateModels
{
	// Triangles one fragment of an aggregate draws, with only the vertices they use.
	public readonly record struct AggregateFragment<T>( T[] Vertices, int[] Indices, BBox Bounds ) where T : unmanaged;

	// A material's fragments as aggregate models (name_0.vmdl, name_1.vmdl...), each holding as many as AggregateRenderer.MaxFragments and maxVertices allow.
	public static List<(Model, List<AggregateFragmentInfo>)> Aggregates<T>( string name, Material material, List<AggregateFragment<T>> fragments, int maxVertices ) where T : unmanaged
	{
		var aggregates = new List<(Model, List<AggregateFragmentInfo>)>();
		var start = 0;
		while ( start < fragments.Count )
		{
			var count = 0;
			var vertexCount = 0;
			while ( start + count < fragments.Count && count < AggregateRenderer.MaxFragments && (count == 0 || vertexCount + fragments[start + count].Vertices.Length <= maxVertices) )
				vertexCount += fragments[start + count++].Vertices.Length;
			aggregates.Add( Aggregate( $"{name}_{aggregates.Count}.vmdl", material, fragments.GetRange( start, count ) ) );
			start += count;
		}
		return aggregates;
	}

	// One mesh of a material's fragments, each its own draw call (the first the mesh's range, the rest sub meshes), as s&box's scene compiler builds an aggregate.
	static (Model, List<AggregateFragmentInfo>) Aggregate<T>( string name, Material material, List<AggregateFragment<T>> fragments ) where T : unmanaged
	{
		var vertices = new T[fragments.Sum( f => f.Vertices.Length )];
		var indices = new int[fragments.Sum( f => f.Indices.Length )];
		var infos = new List<AggregateFragmentInfo>( fragments.Count );
		var bounds = fragments[0].Bounds;
		int vertex = 0, index = 0;
		foreach ( var fragment in fragments )
		{
			fragment.Vertices.CopyTo( vertices, vertex );
			fragment.Indices.CopyTo( indices, index );
			vertex += fragment.Vertices.Length;
			index += fragment.Indices.Length;
			infos.Add( new AggregateFragmentInfo( fragment.Bounds ) );
			bounds = bounds.AddBBox( fragment.Bounds );
		}

		var mesh = new Mesh( material );
		mesh.CreateVertexBuffer( vertices.Length, vertices );
		mesh.CreateIndexBuffer( indices.Length, indices );
		mesh.Bounds = bounds;
		mesh.SetVertexRange( 0, fragments[0].Vertices.Length );
		mesh.SetIndexRange( 0, fragments[0].Indices.Length );
		vertex = fragments[0].Vertices.Length;
		index = fragments[0].Indices.Length;
		for ( var i = 1; i < fragments.Count; i++ )
		{
			mesh.AddSubMesh( material, index, fragments[i].Indices.Length, vertex, fragments[i].Vertices.Length );
			vertex += fragments[i].Vertices.Length;
			index += fragments[i].Indices.Length;
		}
		return (Model.Builder.WithName( name ).AddMesh( mesh ).Create().HoldMaterial( material ), infos);
	}
}
