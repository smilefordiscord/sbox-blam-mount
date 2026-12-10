namespace Sandbox.Mounting.Blam;

// The random numbers a particle world draws from.
sealed class ParticleRandom
{
	readonly Random _random = new();

	public float Next() => _random.NextSingle();

	// Between lower and upper, in either order.
	public float Range( float lower, float upper ) => lower + (upper - lower) * Next();

	// A whole number in [lower, upper), or lower if that's empty.
	public int RangeInt( int lower, int upper ) => upper > lower ? _random.Next( lower, upper ) : lower;

	// A random direction, uniform over the sphere.
	public Vector3 Direction()
	{
		var z = Range( -1, 1 );
		var a = Next() * MathF.PI * 2;
		var r = MathF.Sqrt( MathF.Max( 0, 1 - z * z ) );
		return new Vector3( r * MathF.Cos( a ), r * MathF.Sin( a ), z );
	}
}

// The effect roots a particle world has seen: prefabs and scenes only carry engine components, so a root is an enabled TemporaryEffect tagged with the game's root tag, and the world starts what its token names.
// A one-shot root that has played out plays again only once it's been turned off and on (a game's pool); only the root's own switch counts unless a game says otherwise, so hiding what carries it (a view model while zoomed) leaves it played.
sealed class EffectRoots( string rootTag, bool replayWhenInactive = false )
{
	readonly List<TemporaryEffect> _markers = new();
	readonly HashSet<GameObject> _notEffects = new();
	readonly HashSet<GameObject> _finished = new();
	readonly List<GameObject> _replayable = new();

	// Starts the roots spawned since the last frame: playing says whether the world already runs one, start starts one (false if it names nothing that plays).
	public void Discover( Scene scene, int frame, Func<GameObject, bool> playing, Func<GameObject, bool> start )
	{
		_markers.Clear();
		scene.GetAll( _markers );
		foreach ( var marker in _markers )
		{
			var go = marker.GameObject;
			if ( go is null || playing( go ) || _notEffects.Contains( go ) || _finished.Contains( go ) )
				continue;

			if ( !go.Tags.Has( rootTag, false ) || !start( go ) )
				_notEffects.Add( go );
		}

		foreach ( var root in _finished )
		{
			if ( !root.IsValid() || !(replayWhenInactive ? root.Active : root.Enabled) )
				_replayable.Add( root );
		}
		foreach ( var root in _replayable )
			_finished.Remove( root );
		_replayable.Clear();

		if ( frame % 300 == 0 )
			_notEffects.RemoveWhere( g => !g.IsValid() );
	}

	// A root that has played out.
	public void Finished( GameObject root ) => _finished.Add( root );

	// A root that turned out to start nothing.
	public void NotAnEffect( GameObject root ) => _notEffects.Add( root );
}

// Tracks how fast what carries an effect moves (world units per second), from where it was when last measured, for effects passing their velocity on.
sealed class EffectCarrier
{
	public GameObject Object;
	public Vector3 Position;
	public float Time = -1;
	public Vector3 Velocity;

	// Faster than this (world units per second) is a jump (a teleport, a respawn), not movement.
	const float MaximumSpeed = 50;

	public void Measure( float now )
	{
		if ( !Object.IsValid() )
		{
			Velocity = Vector3.Zero;
			return;
		}

		var position = Object.WorldPosition / MccMount.WorldScale;
		var elapsed = now - Time;
		if ( Time >= 0 && elapsed > 1e-4f )
		{
			var velocity = (position - Position) / elapsed;
			Velocity = velocity.Length <= MaximumSpeed ? velocity : Vector3.Zero;
		}

		if ( Time < 0 || elapsed > 1e-4f )
		{
			Position = position;
			Time = now;
		}
	}

	// What a game says the carrier moves at, until it has been seen moving: an effect's first particles come before a second measure.
	public void Seed( Vector3 velocity )
	{
		if ( velocity.Length <= MaximumSpeed )
			Velocity = velocity;
	}
}

// The child a game drives an effect through: Halo's effect scales A and B in its local x and y.
static class EffectControls
{
	public static GameObject Find( GameObject root, string name )
	{
		foreach ( var child in root.Children )
		{
			if ( child.Name == name )
				return child;
		}

		return null;
	}

	// Scales A and B (1 and 1 without controls).
	public static (float A, float B) Scales( GameObject controls )
	{
		if ( controls is null || !controls.IsValid() )
			return (1, 1);

		var p = controls.LocalPosition;
		return (Math.Clamp( p.x, 0, 1 ), Math.Clamp( p.y, 0, 1 ));
	}

	// The child through which a game gives what carries an effect its velocity as it spawns: world units per second in its local position.
	public const string VelocityName = "halo velocity";

	// Zero without one.
	public static Vector3 Velocity( GameObject root ) => Find( root, VelocityName ) is { } v && v.IsValid() ? v.LocalPosition : Vector3.Zero;
}

// Index buffers of quads (two triangles over each four vertices), shared by every sprite and weather draw.
static class QuadIndices
{
	// The most quads one draw of a particle world holds.
	public const int MaxQuadsPerDraw = 16384;

	// Indices for MaxQuadsPerDraw quads, only ever read.
	public static readonly ushort[] Shared = Make( MaxQuadsPerDraw );

	public static ushort[] Make( int quads )
	{
		var indices = new ushort[quads * 6];
		for ( var i = 0; i < quads; i++ )
		{
			var v = (ushort)(i * 4);
			indices[i * 6] = v;
			indices[i * 6 + 1] = (ushort)(v + 1);
			indices[i * 6 + 2] = (ushort)(v + 2);
			indices[i * 6 + 3] = v;
			indices[i * 6 + 4] = (ushort)(v + 2);
			indices[i * 6 + 5] = (ushort)(v + 3);
		}
		return indices;
	}
}
