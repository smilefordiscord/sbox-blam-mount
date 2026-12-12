using System.Runtime.InteropServices;

namespace Sandbox.Mounting.Blam;

// Lens flare reflections as halo2_lens_flare.shader draws them, each a quad the shader builds on screen around its flare, grouped into one mesh per bitmap image (Halo 2's and Halo 3's flares).
sealed class LensFlareMeshes
{
	[StructLayout( LayoutKind.Sequential )]
	public struct Vertex
	{
		[VertexLayout.Position] public Vector3 Position;
		[VertexLayout.TexCoord( 0 )] public Vector4 Corner;
		[VertexLayout.TexCoord( 1 )] public Vector4 Sprite;
		[VertexLayout.TexCoord( 2 )] public Vector4 Axis;
		[VertexLayout.TexCoord( 3 )] public Vector4 Fade;
		[VertexLayout.TexCoord( 4 )] public Vector4 Color;
		[VertexLayout.TexCoord( 5 )] public Vector4 Extra;
	}

	readonly Dictionary<(string Bitmap, int Index), (List<Vertex> Vertices, BBox Bounds)> _meshes = new();

	public int Count => _meshes.Count;

	// One reflection with image index of the bitmap's images (wrapped into range), visible to anything that sees box.
	public void Add( string bitmapPath, int index, int images, Vertex vertex, BBox box )
	{
		var key = (bitmapPath, ((index % images) + images) % images);
		if ( !_meshes.TryGetValue( key, out var mesh ) )
			mesh = (new List<Vertex>(), box);

		foreach ( var (x, y) in new[] { (-1f, 1f), (1f, 1f), (1f, -1f), (-1f, -1f) } )
		{
			vertex.Corner = new Vector4( x, y, vertex.Corner.z, vertex.Corner.w );
			mesh.Vertices.Add( vertex );
		}

		_meshes[key] = (mesh.Vertices, mesh.Bounds.AddBBox( box ));
	}

	// The model of every mesh whose material (for a bitmap and image) the game makes; null for none.
	public Model Build( string name, Func<string, int, Material> material )
	{
		if ( _meshes.Count == 0 )
			return null;

		var builder = Model.Builder.WithName( name );
		var held = new List<Material>();
		foreach ( var ((bitmapPath, index), (vertices, bounds)) in _meshes )
		{
			if ( material( bitmapPath, index ) is not { } made )
				continue;

			held.Add( made );
			var indices = new List<int>( vertices.Count / 4 * 6 );
			for ( var i = 0; i < vertices.Count; i += 4 )
				indices.AddRange( [i, i + 1, i + 2, i, i + 2, i + 3] );

			var mesh = new Mesh( made );
			mesh.CreateVertexBuffer( vertices.Count, vertices );
			mesh.CreateIndexBuffer( indices.Count, indices );
			mesh.Bounds = bounds;
			builder.AddMesh( mesh );
		}

		return builder.Create().HoldMaterials( held );
	}
}
