using Blam.Halo1.Tags;
using Sandbox.Rendering;

namespace Sandbox.Mounting.Blam.Halo1;

/// <summary>
/// A mesh's index buffer rewritten with the pieces drawn: the caller fills <see cref="Building"/>
/// from the whole set and hands over how much of it to draw. Nothing is uploaded unless it changed.
/// </summary>
sealed class VisibleIndices( Mesh mesh, int[] indices )
{
	readonly int[] _drawn = (int[])indices.Clone();
	int _count = indices.Length;
	int _version;

	/// <summary>Every index, as the mesh was built.</summary>
	public int[] All { get; } = indices;

	/// <summary>Where the indices to draw are put together.</summary>
	public int[] Building { get; } = new int[indices.Length];

	/// <summary>Index count drawn now; 0 hides the renderer.</summary>
	public int Count => _count;

	// Incremented whenever Count or Drawn changes so Borealis index buffers upload only on change.
	public int Version => _version;

	// The active slice of indices to draw on the GPU.
	public ReadOnlySpan<int> Drawn => _drawn.AsSpan( 0, _count );

	/// <summary>Draws the first <paramref name="count"/> indices of <see cref="Building"/>.</summary>
	public void Draw( int count ) => Draw( Building, count );

	public void DrawAll() => Draw( All, All.Length );

	void Draw( int[] source, int count )
	{
		if ( count == _count && source.AsSpan( 0, count ).SequenceEqual( _drawn.AsSpan( 0, count ) ) )
			return;

		_count = count;
		_version++;
		if ( count == 0 )
			return;

		Array.Copy( source, _drawn, count );
		if ( !Borealis.Active )
		{
			mesh.SetIndexBufferData( _drawn.AsSpan( 0, count ), 0 );
			mesh.SetIndexRange( 0, count );
		}
	}
}

// Model-level immutable vertex data paired with its VisibleIndices so each live scene can allocate its own Borealis GPU buffers.
internal interface IVisibleGeometry
{
	VisibleIndices Indices { get; }
	IVisibleDraw CreateDraw( SceneWorld world );
}

// Per-scene Borealis GPU buffers and custom object drawing the current visible subset of a model; Draw( CommandList ) is a seam for rendering into a command list stage instead of the custom object.
internal interface IVisibleDraw : IDisposable
{
	IVisibleGeometry Geometry { get; }
	SceneCustomObject SceneObject { get; }
	int Count { get; }
	void SyncIndices();
	void SyncPlacement( ModelRenderer renderer );
	void SetVisible( bool visible );
	void Draw( CommandList commands );

	// The draw as a command list of its own, re-recorded whenever the visible subset changes, for a list to insert where Halo draws it.
	CommandList Commands { get; }

	// While listed the custom object stays out of the world and only Commands draws it.
	bool Listed { get; set; }
}

// Typed vertex source for Borealis GpuBuffer-backed partial index rendering of translucent BSP surfaces, detail objects, and decals.
internal sealed class VisibleGeometry<TVertex>( VisibleIndices indices, TVertex[] vertices, Material material, BBox bounds ) : IVisibleGeometry where TVertex : unmanaged
{
	public VisibleIndices Indices => indices;

	public IVisibleDraw CreateDraw( SceneWorld world )
	{
		if ( world is null || vertices is not { Length: > 0 } || indices.All.Length <= 0 || material is null )
			return null;

		return new VisibleDraw( this, world, vertices, material, bounds );
	}

	sealed class VisibleDraw : IVisibleDraw
	{
		readonly VisibleGeometry<TVertex> _geometry;
		readonly VisibleIndices _indicesSource;
		readonly Material _material;
		readonly BBox _bounds;
		GpuBuffer<TVertex> _vertices;
		GpuBuffer<int> _indices;
		SceneCustomObject _object;
		Transform? _syncedTransform;
		int _uploadedVersion = -1;
		int _drawCount;
		bool _visible;
		bool _listed;
		CommandList _commands;

		// The hidden renderer's scene object, whose per-object attributes (mirror reflections, lighting) the draw passes on.
		SceneObject _source;

		public VisibleDraw( VisibleGeometry<TVertex> geometry, SceneWorld world, TVertex[] vertices, Material material, BBox bounds )
		{
			_geometry = geometry;
			_indicesSource = geometry.Indices;
			_material = material;
			_bounds = bounds;

			_vertices = new GpuBuffer<TVertex>( vertices.Length, GpuBuffer.UsageFlags.Vertex, "halo1 visible vertices" );
			_vertices.SetData( vertices );
			_indices = new GpuBuffer<int>( _indicesSource.All.Length, GpuBuffer.UsageFlags.Index, "halo1 visible indices" );

			_object = new SceneCustomObject( world ) { RenderOverride = _ => Render() };
			_object.Flags.IsOpaque = false;
			_object.Flags.IsTranslucent = true;
			_object.Flags.CastShadows = false;
			_object.Flags.WantsFrameBufferCopy = FrameCopyReaders.Reads( material );
			_object.Bounds = bounds;
			_object.RenderingEnabled = false;
		}

		public IVisibleGeometry Geometry => _geometry;
		public SceneCustomObject SceneObject => _object;
		public int Count => _drawCount;

		public void SyncIndices()
		{
			var version = _indicesSource.Version;
			if ( _uploadedVersion == version )
				return;

			_uploadedVersion = version;
			_drawCount = _indicesSource.Count;
			if ( _drawCount > 0 && _indices is { IsValid: true } )
				_indices.SetData( _indicesSource.Drawn );

			UpdateRenderingEnabled();
			RecordCommands();
		}

		public void SyncPlacement( ModelRenderer renderer )
		{
			if ( _object is null || !_object.IsValid() || !renderer.IsValid() )
				return;

			if ( _source != renderer.SceneObject )
			{
				_source = renderer.SceneObject;
				RecordCommands();
			}

			var transform = renderer.WorldTransform;
			if ( _syncedTransform != transform )
			{
				_syncedTransform = transform;
				_object.Transform = transform;
				_object.Bounds = _bounds.Transform( transform );
			}

			_object.Tags.SetFrom( renderer.GameObject.Tags );
		}

		public void SetVisible( bool visible )
		{
			var changed = _visible != visible;
			_visible = visible;
			UpdateRenderingEnabled();
			if ( changed )
				RecordCommands();
		}

		public CommandList Commands
		{
			get
			{
				if ( _commands is null )
				{
					_commands = new CommandList( "halo1 visible draw" );
					RecordCommands();
				}
				return _commands;
			}
		}

		public bool Listed
		{
			get => _listed;
			set
			{
				if ( _listed == value )
					return;

				_listed = value;
				UpdateRenderingEnabled();
			}
		}

		void RecordCommands()
		{
			if ( _commands is null )
				return;

			_commands.Reset();
			if ( _visible )
				Draw( _commands );
		}

		public void Draw( CommandList commands )
		{
			if ( _drawCount > 0 && _vertices is { IsValid: true } && _indices is { IsValid: true } )
				commands.DrawIndexed( _vertices, _indices, _material, 0, _drawCount, SourceAttributes );
		}

		RenderAttributes SourceAttributes => _source is { } source && source.IsValid() ? source.Attributes : null;

		void UpdateRenderingEnabled()
		{
			if ( _object is null || !_object.IsValid() )
				return;

			var enabled = _visible && _drawCount > 0 && !_listed;
			if ( _object.RenderingEnabled != enabled )
				_object.RenderingEnabled = enabled;
		}

		void Render()
		{
			if ( _drawCount <= 0 || Graphics.LayerType != SceneLayerType.Translucent || _vertices is not { IsValid: true } || _indices is not { IsValid: true } )
				return;

			Graphics.Draw( _vertices, _indices, _material, 0, _drawCount, SourceAttributes );
		}

		public void Dispose()
		{
			_object?.Delete();
			_object = null;
			_commands?.Reset();
			_vertices?.Dispose();
			_vertices = null;
			_indices?.Dispose();
			_indices = null;
			_drawCount = 0;
			_visible = false;
		}
	}
}

/// <summary>
/// One mesh of a structure BSP's detail objects, drawn as Halo draws them: those of the 8 world
/// unit cells around the camera's, the camera's own included (three by three by three).
/// </summary>
/// <param name="cells">Each cell's coordinates and its run of the mesh's indices, which hold the cells one after another.</param>
sealed class DetailObjectCells( VisibleIndices indices, (int X, int Y, int Z, int First, int Count)[] cells, IVisibleGeometry geometry = null )
{
	(int X, int Y, int Z)? _around;

	public IVisibleGeometry Geometry { get; } = geometry;

	/// <summary>Index count drawn now; 0 hides the renderer.</summary>
	public int Count => indices.Count;

	/// <summary>The cell a point (world units) is in, as Halo rounds it.</summary>
	public static (int X, int Y, int Z) CellOf( System.Numerics.Vector3 point ) => (Cell( point.X ), Cell( point.Y ), Cell( point.Z ));

	static int Cell( float coordinate ) => (int)Math.Round( (double)(coordinate * (1 / DetailObjects.CellSize) - 0.5f), MidpointRounding.ToEven );

	/// <summary>Draws the objects of the cells around this one.</summary>
	public void ShowAround( (int X, int Y, int Z) camera )
	{
		if ( _around == camera )
			return;
		_around = camera;

		var count = 0;
		foreach ( var (x, y, z, first, length) in cells )
		{
			if ( Math.Abs( x - camera.X ) > 1 || Math.Abs( y - camera.Y ) > 1 || Math.Abs( z - camera.Z ) > 1 )
				continue;

			Array.Copy( indices.All, first, indices.Building, count, length );
			count += length;
		}

		indices.Draw( count );
	}

	public void DrawAll()
	{
		_around = null;
		indices.DrawAll();
	}
}

/// <summary>
/// One mesh of a level's decals, drawn as Halo draws them: those in the clusters the view draws.
/// </summary>
/// <param name="clusters">For each BSP, the cluster each of the mesh's quads is in (-1 for none).</param>
sealed class DecalClusters( VisibleIndices indices, IReadOnlyList<(BspDrawing Bsp, int[] Clusters)> clusters, IVisibleGeometry geometry = null )
{
	const int IndicesPerQuad = 6;

	BspDrawing _shownFor;
	int _shownVersion = -1;

	public IVisibleGeometry Geometry { get; } = geometry;

	/// <summary>Index count drawn now; 0 hides the renderer.</summary>
	public int Count => indices.Count;

	/// <summary>Draws the quads in the clusters a BSP's view draws (see <see cref="BspDrawing.ClustersDrawn"/>).</summary>
	public void Show( BspDrawing bsp )
	{
		if ( bsp == _shownFor && bsp.ClustersVersion == _shownVersion )
			return;
		_shownFor = bsp;
		_shownVersion = bsp.ClustersVersion;

		int[] quadClusters = null;
		for ( var i = 0; i < clusters.Count; i++ )
		{
			if ( clusters[i].Bsp == bsp )
				quadClusters = clusters[i].Clusters;
		}

		var count = 0;
		if ( quadClusters is not null )
		{
			var drawn = bsp.ClustersDrawn;
			for ( var quad = 0; quad < quadClusters.Length; quad++ )
			{
				var cluster = quadClusters[quad];
				if ( cluster < 0 || !drawn[cluster] )
					continue;

				Array.Copy( indices.All, quad * IndicesPerQuad, indices.Building, count, IndicesPerQuad );
				count += IndicesPerQuad;
			}
		}

		indices.Draw( count );
	}

	public void DrawAll()
	{
		_shownFor = null;
		indices.DrawAll();
	}
}
