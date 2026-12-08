using Blam;

namespace Sandbox.Mounting.Blam;

// Halo 2's and Halo 3's phantoms: shapes in an object's physics model that push what's inside them by their phantom type (gravity lifts, man cannons, jump pads; Blam/PhantomType.cs).
// A scene's upkeep keeps one for its map. Keep finds the placed objects whose model has phantoms (by model path, from the table the game's builder reads out of the map) and Step pushes the local players and the props this peer simulates, every physics step.
// Anything a phantom pushes falls at Halo's gravity until it lands: s&box's is nearly twice Halo's, and a man cannon's arc, made for Halo's, would come down halfway.
sealed class PhantomVolumes
{
	public enum ShapeKind
	{
		Sphere,
		Pill,
		Box,
		Hull,
	}

	// A phantom's shape in its model's space (s&box units): a sphere's Center and Radius, a pill's Bottom, Top and Radius, a box's Center, Rotation and HalfExtents (Radius its shell), a hull's outward Planes (Radius its shell).
	public sealed record Shape( ShapeKind Kind, Vector3 Center, Rotation Rotation, Vector3 HalfExtents, float Radius, Vector3 Bottom, Vector3 Top, Plane[] Planes, BBox Bounds )
	{
		public static Shape Sphere( Vector3 center, float radius ) =>
			new( ShapeKind.Sphere, center, Rotation.Identity, default, radius, default, default, [], BBox.FromPositionAndSize( center, radius * 2 ) );

		public static Shape Pill( Vector3 bottom, Vector3 top, float radius ) => new( ShapeKind.Pill, (bottom + top) / 2, Rotation.Identity, default, radius, bottom, top, [],
			BBox.FromPoints( [bottom, top] ).Grow( radius ) );

		public static Shape Box( Vector3 center, Rotation rotation, Vector3 halfExtents, float shell )
		{
			var bounds = BBox.FromPoints( Enumerable.Range( 0, 8 ).Select( i =>
				center + rotation * new Vector3( (i & 1) == 0 ? -halfExtents.x : halfExtents.x, (i & 2) == 0 ? -halfExtents.y : halfExtents.y, (i & 4) == 0 ? -halfExtents.z : halfExtents.z ) ) );
			return new( ShapeKind.Box, center, rotation, halfExtents, shell, default, default, [], bounds.Grow( shell ) );
		}

		// Null when the points don't enclose a volume.
		public static Shape Hull( IReadOnlyList<Vector3> points, float shell )
		{
			var planes = HullPlanes( points );
			return planes.Length < 4 ? null : new( ShapeKind.Hull, BBox.FromPoints( points ).Center, Rotation.Identity, default, shell, default, default, planes,
				BBox.FromPoints( points ).Grow( shell ) );
		}

		// Whether a point (model space) is within reach of the shape.
		public bool Reaches( Vector3 p, float reach )
		{
			reach += Radius;
			switch ( Kind )
			{
				case ShapeKind.Sphere:
					return p.Distance( Center ) <= reach;
				case ShapeKind.Pill:
					return p.Distance( ClosestOnSegment( p, Bottom, Top ) ) <= reach;
				case ShapeKind.Box:
					var local = Rotation.Inverse * (p - Center);
					return MathF.Abs( local.x ) <= HalfExtents.x + reach && MathF.Abs( local.y ) <= HalfExtents.y + reach && MathF.Abs( local.z ) <= HalfExtents.z + reach;
				default:
					foreach ( var plane in Planes )
					{
						if ( plane.GetDistance( p ) > reach )
							return false;
					}
					return true;
			}
		}
	}

	public sealed record Volume( Shape Shape, PhantomType Type );

	// A placed object with phantoms, and its volumes.
	readonly record struct Placed( ModelRenderer Renderer, Volume[] Volumes );

	// Something that can be pushed: a player's body (Reach its radius) or a prop (its centre of mass).
	readonly record struct Mover( GameObject Object, PlayerController Player, Rigidbody Body, Vector3 Bottom, Vector3 Top, float Reach );

	[ConVar( "halo_phantoms_debug", Help = "Draws Halo 2's and 3's gravity lift and man cannon volumes (their physics models' phantoms) in play, each with its marker's push direction: green while something is in it." )]
	public static bool DebugDraw { get; set; }

	const int Samples = 5;
	const float ScanInterval = 2;

	// How long a pushed prop keeps falling at Halo's gravity, and how slow it must go to stop sooner; a player stops when it lands.
	const float PropFlightTime = 8;
	const float PropRestSpeed = 30;

	// Each map's table (model path to volumes) is read once.
	static readonly Dictionary<string, Dictionary<string, Volume[]>> Tables = new( StringComparer.OrdinalIgnoreCase );

	readonly List<Placed> _placed = new();
	readonly Dictionary<GameObject, RealTimeSince> _launched = new();
	readonly HashSet<Volume> _occupied = new( ReferenceEqualityComparer.Instance );
	Dictionary<string, Volume[]> _table;
	string _map;
	RealTimeSince _sinceScan;

	// Follows the scene's map; build reads its table (keys: model resource paths) the first time any scene shows it.
	public void Keep( Scene scene, string map, Func<Dictionary<string, Volume[]>> build )
	{
		if ( !string.Equals( map, _map, StringComparison.OrdinalIgnoreCase ) )
		{
			_map = map;
			_table = map is null ? null : Table( map, build );
			_placed.Clear();
			_launched.Clear();
			_sinceScan = ScanInterval;
		}

		if ( _table is not { Count: > 0 } || _sinceScan < ScanInterval )
			return;

		_sinceScan = 0;
		_placed.Clear();
		foreach ( var renderer in scene.GetAllComponents<ModelRenderer>() )
		{
			if ( renderer.Model?.ResourcePath is { } path && _table.TryGetValue( Key( path ), out var volumes ) )
				_placed.Add( new Placed( renderer, volumes ) );
		}
	}

	static Dictionary<string, Volume[]> Table( string map, Func<Dictionary<string, Volume[]>> build )
	{
		lock ( Tables )
		{
			if ( Tables.TryGetValue( map, out var table ) )
				return table;
		}

		// The builder logs its own failures and returns what it could read.
		var built = build()?.ToDictionary( p => Key( p.Key ), p => p.Value, StringComparer.OrdinalIgnoreCase ) ?? new( StringComparer.OrdinalIgnoreCase );
		lock ( Tables )
			Tables[map] = built;
		return built;
	}

	// A model path as the table keys it: no compiled suffix, forward slashes.
	public static string Key( string path )
	{
		path = path.Replace( '\\', '/' );
		return path.EndsWith( "_c", StringComparison.OrdinalIgnoreCase ) ? path[..^2] : path;
	}

	// One physics step: worldScale is s&box units per world unit.
	public void Step( Scene scene, float worldScale )
	{
		if ( scene.IsEditor || _placed.Count == 0 )
			return;

		var dt = Time.Delta;
		var gravity = scene.PhysicsWorld.Gravity;
		if ( dt <= 0 )
			return;

		// Where the phantoms reach this step, to leave out props nowhere near one.
		var reach = default( BBox? );
		foreach ( var placed in _placed )
		{
			if ( !placed.Renderer.IsValid() )
				continue;
			foreach ( var volume in placed.Volumes )
			{
				var box = volume.Shape.Bounds.Transform( placed.Renderer.WorldTransform );
				reach = reach is { } r ? r.AddBBox( box ) : box;
			}
		}
		if ( reach is not { } near )
			return;

		_occupied.Clear();

		foreach ( var player in scene.GetAllComponents<PlayerController>() )
		{
			if ( player.IsProxy || !player.Body.IsValid() || !player.Body.MotionEnabled )
				continue;
			var up = player.WorldRotation.Up;
			var radius = player.BodyRadius * player.WorldScale.x;
			var bottom = player.WorldPosition + up * radius;
			var top = player.WorldPosition + up * MathF.Max( player.CurrentHeight * player.WorldScale.x - radius, radius );
			Push( new Mover( player.GameObject, player, player.Body, bottom, top, radius ), near, gravity, worldScale, dt );
		}

		foreach ( var body in scene.GetAllComponents<Rigidbody>() )
		{
			if ( body.IsProxy || !body.MotionEnabled || body.PhysicsBody is not { IsValid: true } physics || body.GetComponent<PlayerController>() is not null )
				continue;
			var center = physics.MassCenter;
			if ( !near.Contains( center ) && !_launched.ContainsKey( body.GameObject ) )
				continue;
			Push( new Mover( body.GameObject, null, body, center, center, 0 ), near, gravity, worldScale, dt );
		}

		// Movers that went away.
		if ( _launched.Count > 0 )
		{
			foreach ( var gone in _launched.Keys.Where( g => !g.IsValid() ).ToList() )
				_launched.Remove( gone );
		}

		if ( DebugDraw )
			Draw( scene );
	}

	// Each volume's shape (a hull as its bounds), and a line along its marker's push.
	void Draw( Scene scene )
	{
		var overlay = DebugOverlaySystem.Get( scene );
		const float duration = 0.05f;
		foreach ( var placed in _placed )
		{
			if ( !placed.Renderer.IsValid() )
				continue;
			var transform = placed.Renderer.WorldTransform;
			foreach ( var volume in placed.Volumes )
			{
				var shape = volume.Shape;
				var color = _occupied.Contains( volume ) ? Color.Green : Color.Cyan;
				switch ( shape.Kind )
				{
					case ShapeKind.Sphere:
						overlay.Sphere( new Sphere( shape.Center, shape.Radius ), color, duration, transform );
						break;
					case ShapeKind.Pill:
						overlay.Capsule( new Capsule( shape.Bottom, shape.Top, shape.Radius ), color, duration, transform );
						break;
					case ShapeKind.Box:
						overlay.Box( new BBox( -shape.HalfExtents, shape.HalfExtents ), color, duration, transform.ToWorld( new Transform( shape.Center, shape.Rotation ) ) );
						break;
					default:
						overlay.Box( shape.Bounds, color, duration, transform );
						break;
				}
				var (origin, forward) = MarkerFrame( placed.Renderer, volume.Type.Marker );
				overlay.Line( origin, origin + forward * 64, Color.Yellow, duration );
				overlay.Text( transform.PointToWorld( shape.Bounds.Center ), volume.Type.Marker, 14, TextFlag.Center, color, duration );
			}
		}
	}

	void Push( in Mover mover, BBox near, Vector3 gravity, float worldScale, float dt )
	{
		var velocity = mover.Body.Velocity;
		var change = Vector3.Zero;
		var inside = false;
		var negates = false;
		var center = (mover.Bottom + mover.Top) / 2;
		var isPlayer = mover.Player is not null;

		if ( near.Grow( mover.Reach ).Overlaps( BBox.FromPoints( [mover.Bottom, mover.Top] ) ) )
		{
			foreach ( var placed in _placed )
			{
				if ( !placed.Renderer.IsValid() || !placed.Renderer.Active )
					continue;
				var transform = placed.Renderer.WorldTransform;
				var scale = transform.UniformScale;
				var bottom = transform.PointToLocal( mover.Bottom );
				var top = transform.PointToLocal( mover.Top );
				var reach = mover.Reach / scale;
				foreach ( var volume in placed.Volumes )
				{
					var type = volume.Type;
					if ( isPlayer ? (type.Flags & (PhantomFlags.IgnoresPlayers | PhantomFlags.IgnoresBipeds)) != 0
						: (type.Flags & (PhantomFlags.IgnoresNonPlayers | PhantomFlags.IgnoresCrates)) != 0 )
						continue;
					if ( !Inside( volume.Shape, bottom, top, reach ) )
						continue;

					inside = true;
					_occupied.Add( volume );
					negates |= (type.Flags & PhantomFlags.NegatesGravity) != 0;
					var (origin, forward) = MarkerFrame( placed.Renderer, type.Marker );
					change += Accelerate( type, origin, forward, center, velocity + change, dt, worldScale * scale );
				}
			}
		}

		if ( inside && change.Length > 0 )
			_launched[mover.Object] = 0;
		else if ( !inside && _launched.TryGetValue( mover.Object, out var since ) && Landed( mover, velocity, since ) )
			_launched.Remove( mover.Object );

		// Inside a phantom that negates gravity nothing falls; elsewhere in one, or flying from one, things fall at Halo's gravity.
		var gravityLength = gravity.Length;
		if ( mover.Body.Gravity && gravityLength > 0 )
		{
			if ( inside && negates )
				change -= gravity * dt;
			else if ( inside || _launched.ContainsKey( mover.Object ) )
				change -= gravity * (1 - MathF.Min( PhantomType.Gravity * worldScale / gravityLength, 1 )) * dt;
		}

		if ( change.IsNearZeroLength )
			return;

		// Off the ground: the controller would snap a player standing in a lift back down to it.
		if ( isPlayer && change.Dot( mover.Player.WorldRotation.Up ) > 0 && inside )
			mover.Player.PreventGrounding( 0.1f );
		mover.Body.Velocity = velocity + change;
	}

	bool Landed( in Mover mover, Vector3 velocity, RealTimeSince since ) => mover.Player is { } player
		? player.IsOnGround && since > 0.1f
		: since > PropFlightTime || (since > 0.5f && velocity.Length < PropRestSpeed);

	// Whether a capsule (the segment and its reach, in the shape's model space) touches the shape, tested at points along it.
	static bool Inside( Shape shape, Vector3 bottom, Vector3 top, float reach )
	{
		var bounds = shape.Bounds.Grow( reach );
		if ( !bounds.Overlaps( BBox.FromPoints( [bottom, top] ) ) )
			return false;
		for ( var i = 0; i < Samples; i++ )
		{
			var p = Vector3.Lerp( bottom, top, i / (float)(Samples - 1) );
			if ( shape.Reaches( p, reach ) )
				return true;
		}
		return false;
	}

	// The velocity a phantom type adds this step to something at position going at velocity; scale is s&box units per world unit.
	static Vector3 Accelerate( PhantomType type, Vector3 origin, Vector3 forward, Vector3 position, Vector3 velocity, float dt, float scale )
	{
		var change = Vector3.Zero;
		void Toward( Vector3 direction, float acceleration, float maxVelocity )
		{
			if ( acceleration < 0 )
			{
				direction = -direction;
				acceleration = -acceleration;
			}
			var speed = (velocity + change).Dot( direction );
			if ( speed < maxVelocity )
				change += direction * MathF.Min( acceleration * scale * dt, maxVelocity - speed );
		}

		// A spring's speed falls off near its target: no faster than Hooke's law e times the distance (world units per second per world unit).
		float Limit( float maxVelocity, float distance ) => type.HookesLawE > 0 ? MathF.Min( maxVelocity, type.HookesLawE * distance ) : maxVelocity;

		var dead = type.DeadRadius * scale;
		var offset = position - origin;
		var radial = offset - forward * offset.Dot( forward );
		var axisDistance = radial.Length;

		if ( type.DirectionAcceleration != 0 )
			Toward( forward, type.DirectionAcceleration, type.DirectionMaxVelocity * scale );

		if ( type.AxisAcceleration != 0 && axisDistance > MathF.Max( dead, 0.01f ) )
			Toward( -radial / axisDistance, type.AxisAcceleration, Limit( type.AxisMaxVelocity * scale, axisDistance ) );

		var centerDistance = offset.Length;
		if ( type.CenterAcceleration != 0 && centerDistance > MathF.Max( dead, 0.01f ) )
			Toward( -offset / centerDistance, type.CenterAcceleration, Limit( type.CenterMaxVelocity * scale, centerDistance ) );

		if ( type.OrbitAcceleration != 0 && axisDistance > 0.01f )
			Toward( forward.Cross( radial / axisDistance ), type.OrbitAcceleration, type.OrbitMaxVelocity * scale );

		return change;
	}

	// A phantom type's marker in the world: its position and forward. An empty name (or one the model lacks) is the object's origin and up.
	static (Vector3 Origin, Vector3 Forward) MarkerFrame( ModelRenderer renderer, string marker )
	{
		if ( !string.IsNullOrEmpty( marker ) )
		{
			var frame = renderer is SkinnedModelRenderer skinned
				? skinned.GetAttachment( marker ) ?? skinned.GetAttachment( marker + "_marker" )
				: (renderer.Model.Attachments?.GetTransform( marker ) ?? renderer.Model.Attachments?.GetTransform( marker + "_marker" )) is { } local
					? renderer.WorldTransform.ToWorld( local ) : (Transform?)null;
			if ( frame is { } f )
				return (f.Position, f.Rotation.Forward);
		}
		return (renderer.WorldPosition, renderer.WorldRotation.Up);
	}

	// A convex hull's face planes, normals outward: every plane through three of the points with all the points behind it.
	static Plane[] HullPlanes( IReadOnlyList<Vector3> points )
	{
		var n = Math.Min( points.Count, 64 );
		var size = n == 0 ? 0 : BBox.FromPoints( points.Take( n ) ).Size.Length;
		var epsilon = MathF.Max( size * 1e-4f, 1e-4f );
		var planes = new List<Plane>();
		for ( var i = 0; i < n; i++ )
			for ( var j = i + 1; j < n; j++ )
				for ( var k = j + 1; k < n; k++ )
				{
					var normal = (points[j] - points[i]).Cross( points[k] - points[i] );
					if ( normal.Length < epsilon * epsilon )
						continue;
					normal = normal.Normal;
					var d = normal.Dot( points[i] );
					int front = 0, back = 0;
					for ( var m = 0; m < n && (front == 0 || back == 0); m++ )
					{
						var s = normal.Dot( points[m] ) - d;
						if ( s > epsilon ) front++;
						else if ( s < -epsilon ) back++;
					}
					if ( front > 0 && back > 0 )
						continue;
					if ( front > 0 )
					{
						normal = -normal;
						d = -d;
					}
					if ( !planes.Any( p => p.Normal.Dot( normal ) > 0.9999f && MathF.Abs( p.Distance - d ) < epsilon ) )
						planes.Add( new Plane( normal, d ) );
				}
		return planes.ToArray();
	}

	static Vector3 ClosestOnSegment( Vector3 p, Vector3 a, Vector3 b )
	{
		var ab = b - a;
		var length = ab.LengthSquared;
		return length <= 0 ? a : a + ab * Math.Clamp( (p - a).Dot( ab ) / length, 0, 1 );
	}
}
