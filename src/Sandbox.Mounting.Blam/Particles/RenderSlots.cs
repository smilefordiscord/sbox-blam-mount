namespace Sandbox.Mounting.Blam;

// Transparent draw objects kept between frames: slot i draws whatever is i-th this frame (render( i ) on the render side), bounds are only set when they change, and slots past what a frame needs turn off and go once unused for a while (a new object's first frame draws on the main thread).
sealed class RenderSlots( Action<int> render, float life = 10, bool overlay = false )
{
	sealed class Slot
	{
		public SceneCustomObject Object;
		public bool On;
		public BBox Bounds;
	}

	readonly List<Slot> _slots = new();

	// When every slot was last in use.
	float _full;

	public int Count => _slots.Count;

	// Puts the first count slots where bounds( i ) says this frame (now in seconds); the rest are off.
	public void Place( SceneWorld world, int count, Func<int, BBox> bounds, float now )
	{
		for ( var i = 0; i < count; i++ )
		{
			if ( i == _slots.Count )
				_slots.Add( new Slot() );

			var slot = _slots[i];
			if ( slot.Object is null || !slot.Object.IsValid() )
			{
				slot.Object = NewObject( world, i );
				slot.On = false;
			}

			var box = bounds( i );
			if ( !slot.On || slot.Bounds.Mins != box.Mins || slot.Bounds.Maxs != box.Maxs )
			{
				slot.Bounds = box;
				slot.Object.Bounds = box;
			}

			if ( !slot.On )
			{
				slot.On = true;
				slot.Object.RenderingEnabled = true;
			}
		}

		for ( var i = count; i < _slots.Count; i++ )
		{
			var slot = _slots[i];
			if ( slot.On && slot.Object.IsValid() )
				slot.Object.RenderingEnabled = false;
			slot.On = false;
		}

		if ( count >= _slots.Count )
		{
			_full = now;
		}
		else if ( now - _full > life )
		{
			for ( var i = _slots.Count - 1; i >= count; i-- )
			{
				_slots[i].Object?.Delete();
				_slots.RemoveAt( i );
			}

			_full = now;
		}
	}

	public void Clear()
	{
		foreach ( var slot in _slots )
			slot.Object?.Delete();
		_slots.Clear();
	}

	SceneCustomObject NewObject( SceneWorld world, int index )
	{
		var so = new SceneCustomObject( world ) { RenderOverride = _ => render( index ) };
		so.Flags.IsOpaque = false;
		so.Flags.IsTranslucent = true;
		so.Flags.CastShadows = false;
		if ( overlay )
		{
			so.Flags.OverlayLayer = true;
			so.Flags.ExcludeGameLayer = false;
		}
		so.RenderingEnabled = false;
		return so;
	}
}
