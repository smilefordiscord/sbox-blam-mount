namespace Sandbox.Mounting.Blam;

// The sun's shadow casters for the shaders that stop a shadow near its caster instead of letting it fall through floors onto whatever is below: the nearest 256 objects' bounding spheres (and half extents when the shader takes them), on the scene's render attributes each frame.
// A game says how it sees a renderer (sphereOf, null for none this frame), with what it keeps per model when the renderers are looked up again (shapeOf).
sealed class ShadowCasters<TShape>( string name, string extentsAttribute, Func<Model, TShape> shapeOf, Func<ModelRenderer, TShape, Vector4?> sphereOf ) where TShape : class
{
	const string CastersAttribute = "HaloShadowCasters";
	const string CountAttribute = "HaloShadowCasterCount";

	// The most casters the shaders look through: they take the strongest, so only which are nearest matters, not their order.
	const int MaximumCasters = 256;

	// How many frames the renderers found are used for before looking again.
	const int RefreshFrames = 30;

	readonly List<(ModelRenderer Renderer, Model Model, TShape Shape)> _renderers = new();
	Vector4[] _casters = new Vector4[MaximumCasters];
	Vector4[] _extents = new Vector4[MaximumCasters];
	float[] _distances = new float[MaximumCasters];
	GpuBuffer<Vector4> _buffer;
	GpuBuffer<Vector4> _extentBuffer;
	int _framesUntilRefresh;

	public void Upload( Scene scene, Vector3 eye )
	{
		if ( --_framesUntilRefresh <= 0 )
		{
			_renderers.Clear();
			foreach ( var renderer in scene.GetAllComponents<ModelRenderer>() )
			{
				if ( renderer.RenderType != ModelRenderer.ShadowRenderType.Off )
					_renderers.Add( (renderer, renderer.Model, renderer.Model is { } model ? shapeOf( model ) : null) );
			}
			_framesUntilRefresh = RefreshFrames;
		}

		var count = 0;
		foreach ( var (renderer, found, foundShape) in _renderers )
		{
			if ( !renderer.IsValid() || !renderer.Active || renderer.RenderType == ModelRenderer.ShadowRenderType.Off || renderer.Model is not { } model )
				continue;
			if ( sphereOf( renderer, model == found ? foundShape : shapeOf( model ) ) is not { } sphere || sphere.w <= 0 )
				continue;

			if ( count == _casters.Length )
			{
				Array.Resize( ref _casters, count * 2 );
				Array.Resize( ref _extents, count * 2 );
				Array.Resize( ref _distances, count * 2 );
			}
			_casters[count] = sphere;
			if ( extentsAttribute is not null )
				_extents[count] = new Vector4( renderer.Bounds.Size * 0.5f, 0 );
			_distances[count] = ((Vector3)sphere).DistanceSquared( eye );
			count++;
		}

		if ( count > MaximumCasters )
		{
			SelectNearest( count, MaximumCasters );
			count = MaximumCasters;
		}

		if ( _buffer is null || _buffer.ElementCount < Math.Max( count, 1 ) )
		{
			_buffer?.Dispose();
			_extentBuffer?.Dispose();
			_buffer = new GpuBuffer<Vector4>( Math.Max( count, 64 ), GpuBuffer.UsageFlags.Structured, name );
			_extentBuffer = extentsAttribute is null ? null : new GpuBuffer<Vector4>( Math.Max( count, 64 ), GpuBuffer.UsageFlags.Structured, name + " extents" );
		}

		if ( count > 0 )
		{
			_buffer.SetData( _casters.AsSpan( 0, count ) );
			_extentBuffer?.SetData( _extents.AsSpan( 0, count ) );
		}

		scene.RenderAttributes.Set( CastersAttribute, _buffer );
		if ( extentsAttribute is not null )
			scene.RenderAttributes.Set( extentsAttribute, _extentBuffer );
		scene.RenderAttributes.Set( CountAttribute, count );
	}

	// Takes the casters off the scene: the shaders' count of -1 is "none given".
	public void Clear( Scene scene )
	{
		scene.RenderAttributes.Set( CountAttribute, -1 );
		scene.RenderAttributes.Set( CastersAttribute, (GpuBuffer)null );
		if ( extentsAttribute is not null )
			scene.RenderAttributes.Set( extentsAttribute, (GpuBuffer)null );
		_buffer?.Dispose();
		_buffer = null;
		_extentBuffer?.Dispose();
		_extentBuffer = null;
		_renderers.Clear();
	}

	// Moves the nearest of the first count casters to the front.
	void SelectNearest( int count, int nearest )
	{
		var low = 0;
		var high = count - 1;
		while ( low < high )
		{
			var pivot = _distances[(low + high) >> 1];
			var i = low;
			var j = high;
			while ( i <= j )
			{
				while ( _distances[i] < pivot )
					i++;
				while ( _distances[j] > pivot )
					j--;
				if ( i <= j )
				{
					(_distances[i], _distances[j]) = (_distances[j], _distances[i]);
					(_casters[i], _casters[j]) = (_casters[j], _casters[i]);
					(_extents[i], _extents[j]) = (_extents[j], _extents[i]);
					i++;
					j--;
				}
			}

			if ( nearest - 1 <= j )
				high = j;
			else if ( nearest - 1 >= i )
				low = i;
			else
				return;
		}
	}
}
