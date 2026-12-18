namespace Sandbox.Mounting.Blam;

// The frame behind what a game's sprites (what) draw over, for halo1_sprite.shader's gamma space blend: grabbed for a view's first draw, and again for a draw over a place a draw of the view changed since the last grab (up to a few times a view, as Halo CE's runtime does); elsewhere the last grab is bound again.
sealed class FrameBehind( string what, string attribute, int maxGrabsPerView, Func<Sandbox.Diagnostics.Logger> logger )
{
	readonly object _lock = new();
	Texture _behind;

	// One copy per frame size, kept: views of different sizes (a game view and the editor's) grab in turn every frame, and a copy replaced and collected while draws recorded with it wait on the GPU is read freed, which faults the GPU.
	readonly Dictionary<(ImageFormat Format, Vector2 Size), Texture> _bySize = new();
	(double Stamp, Vector3 Position, Rotation Rotation, Rect Viewport) _view;
	readonly List<Rect?> _drawnSinceGrab = new();
	int _grabsThisView;
	bool _copyFailed;

	// Binds the frame behind a draw about to cover rect (see ScreenRect); stamp tells one frame's views from the next's.
	public void Bind( Rect? rect, double stamp )
	{
		lock ( _lock )
		{
			var view = (stamp, Graphics.CameraPosition, Graphics.CameraRotation, Graphics.Viewport);
			var sameView = _view == view;
			var reuse = !_copyFailed && _behind is not null && sameView
				&& (_grabsThisView >= maxGrabsPerView || !_drawnSinceGrab.Any( r => Overlap( r, rect ) ));
			if ( reuse )
			{
				Graphics.Attributes.Set( attribute, _behind );
			}
			else
			{
				var grabbed = Graphics.GrabFrameTexture( attribute );
				_drawnSinceGrab.Clear();
				_grabsThisView = sameView ? _grabsThisView + 1 : 1;
				_view = view;
				if ( !_copyFailed )
				{
					try
					{
						var frame = grabbed.ColorTarget;
						var key = (frame.ImageFormat, frame.Size);
						if ( !_bySize.TryGetValue( key, out _behind ) )
							_bySize[key] = _behind = Texture.CreateRenderTarget( $"{what.ToLowerInvariant()} behind", frame.ImageFormat, frame.Size );
						Graphics.CopyTexture( frame, _behind );
					}
					catch ( Exception e )
					{
						// Then every draw grabs its own, as it would without this.
						_copyFailed = true;
						_behind = null;
						logger()?.Warning( $"Couldn't keep the frame behind {what}: {e.Message}" );
					}
				}
			}

			_drawnSinceGrab.Add( rect );
		}
	}

	// Where a box is on screen, as the tangents of its angles right and up from the view direction (enough to tell whether two overlap), clipping edges against the near plane (local.x = 1), or null if no corner is in front of it.
	public static Rect? ScreenRect( BBox box )
	{
		var position = Graphics.CameraPosition;
		var inverse = Graphics.CameraRotation.Inverse;
		Span<Vector3> corners = stackalloc Vector3[8];
		float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
		var inFront = 0;
		for ( var i = 0; i < 8; i++ )
		{
			var corner = new Vector3( (i & 1) == 0 ? box.Mins.x : box.Maxs.x, (i & 2) == 0 ? box.Mins.y : box.Maxs.y, (i & 4) == 0 ? box.Mins.z : box.Maxs.z );
			var local = inverse * (corner - position);
			corners[i] = local;
			if ( local.x < 1f )
				continue;

			inFront++;
			var x = -local.y / local.x;
			var y = local.z / local.x;
			minX = MathF.Min( minX, x );
			maxX = MathF.Max( maxX, x );
			minY = MathF.Min( minY, y );
			maxY = MathF.Max( maxY, y );
		}

		if ( inFront == 0 )
			return null;

		if ( inFront < 8 )
		{
			for ( var i = 0; i < 8; i++ )
			{
				var a = corners[i];
				var aIn = a.x >= 1f;
				for ( var bit = 1; bit <= 4; bit <<= 1 )
				{
					if ( (i & bit) != 0 )
						continue;
					var b = corners[i | bit];
					if ( aIn == (b.x >= 1f) )
						continue;

					var t = (1f - a.x) / (b.x - a.x);
					var x = -(a.y + (b.y - a.y) * t);
					var y = a.z + (b.z - a.z) * t;
					minX = MathF.Min( minX, x );
					maxX = MathF.Max( maxX, x );
					minY = MathF.Min( minY, y );
					maxY = MathF.Max( maxY, y );
				}
			}
		}

		return new Rect( minX, minY, maxX - minX, maxY - minY );
	}

	static bool Overlap( Rect? a, Rect? b ) =>
		a is not { } x || b is not { } y || (x.Left < y.Right && y.Left < x.Right && x.Top < y.Bottom && y.Top < x.Bottom);
}
