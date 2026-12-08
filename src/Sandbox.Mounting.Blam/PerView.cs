namespace Sandbox.Mounting.Blam;

// Keeps up to four per-view states keyed by viewport size and nearest camera, stepping each at most once per engine frame and dropping views unused for 60 frames.
sealed class PerView<T> where T : class
{
	const int Capacity = 4;
	const ulong UnusedFrames = 60;
	const float MinForwardDot = 0.5f;
	// A view drawn again in the same frame (another pass, or one from the previous frame's camera) can be a frame's movement or turn away; within this fraction of the match distance and this turn it is still the same view.
	const float SameEyeFraction = 0.1f;
	const float SameForwardDot = 0.98f;

	struct Slot
	{
		public T State;
		public Vector3 Eye;
		public Vector3 Forward;
		public Vector2 Viewport;
		public ulong LastFrame;
	}

	readonly Slot[] _slots = new Slot[Capacity];
	readonly Func<T> _create;
	readonly float _maxDistanceSquared;
	readonly float _sameEyeDistanceSquared;

	// Most recently stepped state, for callers that place shared bounds from the last active view.
	public T Latest { get; private set; }

	public PerView( Func<T> create, float maxDistance )
	{
		_create = create;
		_maxDistanceSquared = maxDistance * maxDistance;
		_sameEyeDistanceSquared = _maxDistanceSquared * SameEyeFraction * SameEyeFraction;
	}

	// Returns the state for this view, setting stepNow the first time that state is asked for in the current frame.
	public T Get( Vector3 eye, Vector3 forward, Vector2 viewport, out bool stepNow )
	{
		var frame = Application.FrameCount;
		var bestUnclaimed = -1;
		var bestUnclaimedDistSq = float.MaxValue;
		var bestSameFrame = -1;
		var bestSameFrameDistSq = float.MaxValue;

		for ( var i = 0; i < Capacity; i++ )
		{
			ref var slot = ref _slots[i];
			if ( slot.State is null )
				continue;

			if ( frame > slot.LastFrame && frame - slot.LastFrame > UnusedFrames )
			{
				if ( ReferenceEquals( Latest, slot.State ) )
					Latest = null;
				slot = default;
				continue;
			}

			if ( !SameViewport( slot.Viewport, viewport ) )
				continue;

			var distSq = eye.DistanceSquared( slot.Eye );
			var dot = forward.Dot( slot.Forward );

			if ( slot.LastFrame == frame )
			{
				if ( distSq <= _sameEyeDistanceSquared && dot > SameForwardDot && distSq < bestSameFrameDistSq )
				{
					bestSameFrame = i;
					bestSameFrameDistSq = distSq;
				}
			}
			else if ( distSq <= _maxDistanceSquared && dot > MinForwardDot && distSq < bestUnclaimedDistSq )
			{
				bestUnclaimed = i;
				bestUnclaimedDistSq = distSq;
			}
		}

		if ( bestSameFrame >= 0 )
		{
			stepNow = false;
			return _slots[bestSameFrame].State;
		}

		if ( bestUnclaimed >= 0 )
		{
			ref var slot = ref _slots[bestUnclaimed];
			slot.Eye = eye;
			slot.Forward = forward;
			slot.LastFrame = frame;
			Latest = slot.State;
			stepNow = true;
			return slot.State;
		}

		var index = PickSlotForNew();
		var created = _create();
		_slots[index] = new Slot
		{
			State = created,
			Eye = eye,
			Forward = forward,
			Viewport = viewport,
			LastFrame = frame,
		};
		Latest = created;
		stepNow = true;
		return created;
	}

	public void Clear()
	{
		Array.Clear( _slots );
		Latest = null;
	}

	int PickSlotForNew()
	{
		var oldest = 0;
		var oldestFrame = ulong.MaxValue;
		for ( var i = 0; i < Capacity; i++ )
		{
			if ( _slots[i].State is null )
				return i;

			if ( _slots[i].LastFrame < oldestFrame )
			{
				oldestFrame = _slots[i].LastFrame;
				oldest = i;
			}
		}

		if ( ReferenceEquals( Latest, _slots[oldest].State ) )
			Latest = null;
		return oldest;
	}

	static bool SameViewport( Vector2 a, Vector2 b ) =>
		MathF.Abs( a.x - b.x ) < 0.5f && MathF.Abs( a.y - b.y ) < 0.5f;
}
