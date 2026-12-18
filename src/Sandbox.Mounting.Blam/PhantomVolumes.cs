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
			new BBox( Vector3.Min( bottom, top ), Vector3.Max( bottom, top ) ).Grow( radius ) );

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

	public sealed record Volume( Shape Shape, PhantomType Type, Transform? MarkerLocal = null );

	// A placed object with phantoms, and its volumes.
	readonly record struct Placed( ModelRenderer Renderer, Volume[] Volumes );

	// Per-step snapshot of an active placed object's transform, scale and union world bounds.
	readonly record struct ActivePlaced( Placed Placed, Transform Transform, float Scale, BBox Bounds );

	enum MoverKind
	{
		Player,
		Vehicle,
		Prop,
	}

	// Something that can be pushed: a player's body (Reach its radius), a vehicle, or a prop (its centre of mass).
	readonly record struct Mover( GameObject Object, PlayerController Player, Rigidbody Body, MoverKind Kind, float Mass, Vector3 Bottom, Vector3 Top, float Reach );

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
	readonly List<ActivePlaced> _activePlaced = new();
	readonly HashSet<Rigidbody> _playerBodies = new();
	readonly List<GameObject> _goneLaunched = new();
	readonly Dictionary<GameObject, RealTimeSince> _launched = new();
	readonly HashSet<GameObject> _latched = new();
	readonly HashSet<Volume> _occupied = new( ReferenceEqualityComparer.Instance );
	readonly List<(Placed Placed, Volume Volume, float Scale)> _hits = new();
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
			_latched.Clear();
			_sinceScan = ScanInterval;
		}

		if ( _table is not { Count: > 0 } || _sinceScan < ScanInterval )
			return;

		_sinceScan = 0;
		_placed.Clear();
		foreach ( var renderer in scene.GetAllComponents<ModelRenderer>() )
		{
			if ( renderer.Model?.ResourcePath is { } path && _table.TryGetValue( Key( path ), out var volumes ) )
				_placed.Add( new Placed( renderer, ResolveSwappedLiftPills( renderer, volumes ) ) );
		}
	}

	// Headlong's steam_lift phmo assigns material air_up (direction_up) to the horizontal top exit pill ("power_out")
	// and air_out (direction_out) to the vertical shaft pill ("power_up"), so the bottom shaft pushes sideways.
	// Detect a 2-pill lift whose marker directions are nearly perpendicular to their assigned pills yet aligned
	// with and closer to each other's pill, and swap their types cleanly without affecting valid lifts.
	static Volume[] ResolveSwappedLiftPills( ModelRenderer renderer, Volume[] volumes )
	{
		if ( volumes.Length != 2 )
			return volumes;

		var v0 = volumes[0];
		var v1 = volumes[1];
		if ( v0.Shape.Kind != ShapeKind.Pill || v1.Shape.Kind != ShapeKind.Pill )
			return volumes;
		if ( v0.Type.DirectionAcceleration == 0 || v1.Type.DirectionAcceleration == 0 )
			return volumes;
		if ( string.IsNullOrEmpty( v0.Type.Marker ) || string.IsNullOrEmpty( v1.Type.Marker )
			|| string.Equals( v0.Type.Marker, v1.Type.Marker, StringComparison.OrdinalIgnoreCase ) )
			return volumes;

		var d0 = v0.Shape.Top - v0.Shape.Bottom;
		var d1 = v1.Shape.Top - v1.Shape.Bottom;
		if ( d0.LengthSquared < 1e-4f || d1.LengthSquared < 1e-4f )
			return volumes;

		if ( !TryMarkerFrame( renderer, v0, out var o0, out var f0 )
			|| !TryMarkerFrame( renderer, v1, out var o1, out var f1 ) )
			return volumes;

		var transform = renderer.WorldTransform;
		var a0 = (transform.Rotation * d0).Normal;
		var a1 = (transform.Rotation * d1).Normal;
		var cur0 = MathF.Abs( a0.Dot( f0 ) );
		var cur1 = MathF.Abs( a1.Dot( f1 ) );
		var swap0 = MathF.Abs( a0.Dot( f1 ) );
		var swap1 = MathF.Abs( a1.Dot( f0 ) );
		if ( !(cur0 < 0.25f && cur1 < 0.25f && swap0 > 0.75f && swap1 > 0.75f) )
			return volumes;

		var b0 = transform.PointToWorld( v0.Shape.Bottom );
		var t0 = transform.PointToWorld( v0.Shape.Top );
		var b1 = transform.PointToWorld( v1.Shape.Bottom );
		var t1 = transform.PointToWorld( v1.Shape.Top );
		var curDist = o0.Distance( ClosestOnSegment( o0, b0, t0 ) ) + o1.Distance( ClosestOnSegment( o1, b1, t1 ) );
		var swapDist = o1.Distance( ClosestOnSegment( o1, b0, t0 ) ) + o0.Distance( ClosestOnSegment( o0, b1, t1 ) );
		if ( swapDist >= curDist )
			return volumes;

		return [v0 with { Type = v1.Type, MarkerLocal = v1.MarkerLocal }, v1 with { Type = v0.Type, MarkerLocal = v0.MarkerLocal }];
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

		// Precompute each active placed object's transform and world bounds once per step.
		_activePlaced.Clear();
		for ( var i = 0; i < _placed.Count; i++ )
		{
			var placed = _placed[i];
			if ( !placed.Renderer.IsValid() || !placed.Renderer.Active )
				continue;
			var transform = placed.Renderer.WorldTransform;
			var scale = transform.UniformScale;
			if ( scale <= 0 )
				continue;
			var placedBounds = default( BBox? );
			foreach ( var volume in placed.Volumes )
			{
				var box = volume.Shape.Bounds.Transform( transform );
				placedBounds = placedBounds is { } r ? r.AddBBox( box ) : box;
			}
			if ( placedBounds is { } bounds )
				_activePlaced.Add( new ActivePlaced( placed, transform, scale, bounds ) );
		}
		if ( _activePlaced.Count == 0 && _launched.Count == 0 && _latched.Count == 0 )
			return;

		_occupied.Clear();
		_playerBodies.Clear();

		foreach ( var player in scene.GetAllComponents<PlayerController>() )
		{
			if ( player.Body.IsValid() )
				_playerBodies.Add( player.Body );
			if ( player.IsProxy || !player.Body.IsValid() || !player.Body.MotionEnabled )
				continue;
			var up = player.WorldRotation.Up;
			var radius = player.BodyRadius * player.WorldScale.x;
			var bottom = player.WorldPosition + up * radius;
			var top = player.WorldPosition + up * MathF.Max( player.CurrentHeight * player.WorldScale.x - radius, radius );
			Push( new Mover( player.GameObject, player, player.Body, MoverKind.Player, 1f, bottom, top, radius ), gravity, worldScale, dt );
		}

		foreach ( var body in scene.GetAllComponents<Rigidbody>() )
		{
			if ( body.IsProxy || !body.MotionEnabled || body.PhysicsBody is not { IsValid: true } physics || _playerBodies.Contains( body ) )
				continue;
			var center = physics.MassCenter;
			if ( !NearAny( center ) && !_launched.ContainsKey( body.GameObject ) && !_latched.Contains( body.GameObject ) )
				continue;
			var kind = body.GameObject.Tags.Has( "halo_vehicle" ) || body.GameObject.Tags.Has( "vehicle" ) ? MoverKind.Vehicle : MoverKind.Prop;
			var mass = physics.Mass > 0.001f ? physics.Mass : 1f;
			Push( new Mover( body.GameObject, null, body, kind, mass, center, center, 0 ), gravity, worldScale, dt );
		}

		// Movers that went away.
		if ( _launched.Count > 0 )
		{
			_goneLaunched.Clear();
			foreach ( var g in _launched.Keys )
			{
				if ( !g.IsValid() )
					_goneLaunched.Add( g );
			}
			for ( var i = 0; i < _goneLaunched.Count; i++ )
				_launched.Remove( _goneLaunched[i] );
		}
		if ( _latched.Count > 0 )
			_latched.RemoveWhere( g => !g.IsValid() );

		if ( DebugDraw )
			Draw( scene );
	}

	bool NearAny( Vector3 point )
	{
		for ( var i = 0; i < _activePlaced.Count; i++ )
		{
			if ( _activePlaced[i].Bounds.Contains( point ) )
				return true;
		}
		return false;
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
				var color = _occupied.Contains( volume ) ? Color.Green : volume.Type.Moves ? Color.Cyan : Color.Magenta;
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
				var (origin, forward) = MarkerFrame( placed.Renderer, volume );
				overlay.Line( origin, origin + forward * 64, Color.Yellow, duration );
				overlay.Text( transform.PointToWorld( shape.Bounds.Center ), volume.Type.Marker, 14, TextFlag.Center, color, duration );
			}
		}
	}

	static bool Ignores( PhantomFlags flags, MoverKind kind ) => kind switch
	{
		MoverKind.Player => (flags & (PhantomFlags.IgnoresPlayers | PhantomFlags.IgnoresBipeds)) != 0,
		MoverKind.Vehicle => (flags & (PhantomFlags.IgnoresNonPlayers | PhantomFlags.IgnoresVehicles)) != 0,
		_ => (flags & (PhantomFlags.IgnoresNonPlayers | PhantomFlags.IgnoresCrates)) != 0,
	};

	void Push( in Mover mover, Vector3 gravity, float worldScale, float dt )
	{
		var velocity = mover.Body.Velocity;
		var change = Vector3.Zero;
		var inside = false;
		var negates = false;
		var center = (mover.Bottom + mover.Top) / 2;
		var isPlayer = mover.Player is not null;

		_hits.Clear();
		if ( _activePlaced.Count > 0 )
		{
			var moverBounds = new BBox( Vector3.Min( mover.Bottom, mover.Top ), Vector3.Max( mover.Bottom, mover.Top ) ).Grow( mover.Reach );
			for ( var i = 0; i < _activePlaced.Count; i++ )
			{
				var active = _activePlaced[i];
				if ( !active.Bounds.Overlaps( moverBounds ) )
					continue;
				var bottom = active.Transform.PointToLocal( mover.Bottom );
				var top = active.Transform.PointToLocal( mover.Top );
				var reach = mover.Reach / active.Scale;
				foreach ( var volume in active.Placed.Volumes )
				{
					if ( Ignores( volume.Type.Flags, mover.Kind ) )
						continue;
					if ( Inside( volume.Shape, bottom, top, reach ) )
						_hits.Add( (active.Placed, volume, active.Scale) );
				}
			}
		}

		// Halo 3 bit 30 (LatchingDisabled): a volume with this flag only activates if the mover touched a latching
		// volume (without bit 30, even a 0-acceleration entry pad) this step or remained latched from the previous step.
		var wasLatched = _latched.Contains( mover.Object );
		var latched = false;
		foreach ( var hit in _hits )
		{
			if ( (hit.Volume.Type.Flags & PhantomFlags.LatchingDisabled) == 0 )
			{
				latched = true;
				break;
			}
		}

		if ( _hits.Count > 0 && (latched || wasLatched) )
		{
			_latched.Add( mover.Object );
			foreach ( var hit in _hits )
			{
				var type = hit.Volume.Type;
				_occupied.Add( hit.Volume );
				if ( !type.Moves )
					continue;
				inside = true;
				negates |= (type.Flags & PhantomFlags.NegatesGravity) != 0;
				var (origin, forward) = MarkerFrame( hit.Placed.Renderer, hit.Volume );
				change += Accelerate( type, origin, forward, center, velocity + change, dt, worldScale * hit.Scale, mover.Mass );
			}
		}
		else
		{
			_latched.Remove( mover.Object );
		}

		if ( inside && (change.Length > 0 || negates) )
			_launched[mover.Object] = 0;
		else if ( !inside && _launched.TryGetValue( mover.Object, out var since ) && Landed( mover, velocity, since ) )
			_launched.Remove( mover.Object );

		// Off the ground before checking gravity: s&box's MoveModeWalk disables Body.Gravity and integrates split gravity
		// once ungrounded, so ungrounding first keeps the launch tick consistent with the rest of flight.
		if ( isPlayer && inside && (negates || change.Dot( mover.Player.WorldRotation.Up ) > 0) )
			mover.Player.PreventGrounding( 0.1f );

		// Inside a phantom that negates gravity nothing falls; elsewhere in one, or flying from one, things fall at Halo's gravity.
		// MoveModeWalk keeps Body.Gravity false while airborne and applies Scene.PhysicsWorld.Gravity * Body.GravityScale itself.
		var bodyGravity = gravity * mover.Body.GravityScale;
		var gravityLength = bodyGravity.Length;
		var usesGravity = isPlayer
			? mover.Body.Gravity || (!mover.Player.IsOnGround && mover.Player.Mode is not { AllowFalling: false })
			: mover.Body.Gravity;
		if ( usesGravity && gravityLength > 0 )
		{
			if ( inside && negates )
				change -= bodyGravity * dt;
			else if ( inside || _launched.ContainsKey( mover.Object ) )
				change -= bodyGravity * (1 - MathF.Min( PhantomType.Gravity * worldScale / gravityLength, 1 )) * dt;
		}

		if ( change.IsNearZeroLength )
			return;

		mover.Body.Velocity = velocity + change;
	}

	bool Landed( in Mover mover, Vector3 velocity, RealTimeSince since ) => mover.Player is { } player
		? (player.IsOnGround && since > 0.1f) || player.IsSwimming || player.IsClimbing
		: since > PropFlightTime || (since > 0.5f && velocity.Length < PropRestSpeed);

	// Whether a capsule (the segment and its reach, in the shape's model space) touches the shape, tested at points along it.
	static bool Inside( Shape shape, Vector3 bottom, Vector3 top, float reach )
	{
		var bounds = shape.Bounds.Grow( reach );
		if ( !bounds.Overlaps( new BBox( Vector3.Min( bottom, top ), Vector3.Max( bottom, top ) ) ) )
			return false;
		for ( var i = 0; i < Samples; i++ )
		{
			var p = Vector3.Lerp( bottom, top, i / (float)(Samples - 1) );
			if ( shape.Reaches( p, reach ) )
				return true;
		}
		return false;
	}

	// The velocity a phantom type adds this step (s&box units/s) to something at position going at velocity; scale is s&box units per world unit.
	static Vector3 Accelerate( PhantomType type, Vector3 origin, Vector3 forward, Vector3 position, Vector3 velocity, float dt, float scale, float mass )
	{
		var invScale = 1f / scale;
		var delta = type.Accelerate(
			ToNumerics( origin * invScale ),
			ToNumerics( forward ),
			ToNumerics( position * invScale ),
			ToNumerics( velocity * invScale ),
			dt,
			mass );
		return new Vector3( delta.X, delta.Y, delta.Z ) * scale;
	}

	static System.Numerics.Vector3 ToNumerics( Vector3 v ) => new( v.x, v.y, v.z );

	// A phantom volume's marker in the world: its position and forward. An empty name (or one the model lacks) is the object's origin and up.
	static (Vector3 Origin, Vector3 Forward) MarkerFrame( ModelRenderer renderer, Volume volume ) =>
		TryMarkerFrame( renderer, volume, out var origin, out var forward )
			? (origin, forward)
			: (renderer.WorldPosition, renderer.WorldRotation.Up);

	static bool TryMarkerFrame( ModelRenderer renderer, Volume volume, out Vector3 origin, out Vector3 forward )
	{
		var marker = volume.Type.Marker;
		if ( !string.IsNullOrEmpty( marker ) )
		{
			Transform? frame;
			if ( renderer is SkinnedModelRenderer skinned )
			{
				frame = skinned.GetAttachment( marker ) ?? skinned.GetAttachment( marker + "_marker" )
					?? (volume.MarkerLocal is { } baked ? renderer.WorldTransform.ToWorld( baked ) : (Transform?)null);
			}
			else if ( volume.MarkerLocal is { } baked )
			{
				frame = renderer.WorldTransform.ToWorld( baked );
			}
			else
			{
				frame = (renderer.Model.Attachments?.GetTransform( marker ) ?? renderer.Model.Attachments?.GetTransform( marker + "_marker" )) is { } local
					? renderer.WorldTransform.ToWorld( local ) : (Transform?)null;
			}

			if ( frame is { } f )
			{
				origin = f.Position;
				forward = f.Rotation.Forward;
				return true;
			}
		}

		origin = default;
		forward = default;
		return false;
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
