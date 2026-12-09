namespace Sandbox.Mounting.Blam;

// A view the probe was drawn in (s&box units), with its frustum when the engine gave one.
struct SeenView
{
	public Vector3 Position;
	public Vector3 Forward;
	public Frustum Frustum;
	public bool HasFrustum;
	public long Time;
	public int Frame;
}

// The views that drew a scene lately, found by an object every view draws (the editor's included), for a particle world's LOD and culling.
sealed class ParticleViews
{
	// The views seen lately (world units): a system's LOD is the nearest view's.
	public readonly List<Vector3> Cameras = new();

	// The views a snapshot culls against (s&box units); empty when it can't tell, and then nothing is culled.
	public readonly List<SeenView> CullViews = new();

	SceneCustomObject _probe;
	readonly object _viewLock = new();
	readonly List<SeenView> _views = new();

	// Views seen within this long (seconds) of the newest count.
	const float ViewLife = 0.5f;
	const int MaxViews = 16;

	static bool _noFrustum;

	// Counts updates, so views drawn in one frame are told from the same view a frame on.
	int _viewFrame;

	public void Start( SceneWorld world )
	{
		Stop();
		_probe = new SceneCustomObject( world ) { RenderOverride = _ => See() };
		_probe.Flags.IsOpaque = false;
		_probe.Flags.IsTranslucent = true;
		_probe.Flags.CastShadows = false;
		_probe.Bounds = new BBox( new Vector3( -1e7f ), new Vector3( 1e7f ) );
	}

	public void Stop()
	{
		_probe?.Delete();
		_probe = null;
	}

	void See()
	{
		var seen = new SeenView
		{
			Position = Graphics.CameraPosition,
			Forward = Graphics.CameraRotation.Forward,
			Time = System.Diagnostics.Stopwatch.GetTimestamp(),
			Frame = _viewFrame,
		};

		if ( !_noFrustum )
		{
			try
			{
				seen.Frustum = Graphics.Frustum;
				var f = seen.Frustum;
				seen.HasFrustum = f.LeftPlane.Normal.LengthSquared > 0.25f && f.RightPlane.Normal.LengthSquared > 0.25f && f.TopPlane.Normal.LengthSquared > 0.25f
					&& f.BottomPlane.Normal.LengthSquared > 0.25f && f.FarPlane.Normal.LengthSquared > 0.25f;

				// Only a frustum the view's own line of sight is inside is trusted.
				var ahead = seen.Position + seen.Forward * 16;
				seen.HasFrustum &= f.LeftPlane.GetDistance( ahead ) > 0 && f.RightPlane.GetDistance( ahead ) > 0 && f.TopPlane.GetDistance( ahead ) > 0 && f.BottomPlane.GetDistance( ahead ) > 0;
			}
			catch
			{
				_noFrustum = true;
			}
		}

		lock ( _viewLock )
		{
			// The same view a frame on (near where it was, facing about the same way) replaces itself; views drawn in one frame (cube faces, reflections, two cameras) stay apart.
			var oldest = -1;
			for ( var i = 0; i < _views.Count; i++ )
			{
				var view = _views[i];
				if ( view.Frame != seen.Frame && view.Position.DistanceSquared( seen.Position ) < MccMount.WorldScale * MccMount.WorldScale && view.Forward.Dot( seen.Forward ) > 0.7f )
				{
					_views[i] = seen;
					return;
				}

				if ( oldest < 0 || view.Time < _views[oldest].Time )
					oldest = i;
			}

			if ( _views.Count < MaxViews )
				_views.Add( seen );
			else
				_views[oldest] = seen;
		}
	}

	// This frame's views, once per frame before the world's update; the scene's camera when no view drew it lately.
	public void Update( Scene scene )
	{
		Cameras.Clear();
		CullViews.Clear();
		lock ( _viewLock )
		{
			_viewFrame++;

			// Views seen within ViewLife of the newest (an editor that only redraws now and then keeps its last view, rather than falling back to the scene's camera somewhere else).
			long newest = 0;
			foreach ( var view in _views )
				newest = Math.Max( newest, view.Time );
			var oldest = newest - (long)(ViewLife * System.Diagnostics.Stopwatch.Frequency);
			for ( var i = _views.Count - 1; i >= 0; i-- )
			{
				if ( _views[i].Time < oldest )
					_views.RemoveAt( i );
			}

			foreach ( var view in _views )
			{
				Cameras.Add( view.Position / MccMount.WorldScale );
				CullViews.Add( view );
			}
		}

		if ( Cameras.Count == 0 && scene.Camera is { } camera )
			Cameras.Add( camera.WorldPosition / MccMount.WorldScale );
	}
}
