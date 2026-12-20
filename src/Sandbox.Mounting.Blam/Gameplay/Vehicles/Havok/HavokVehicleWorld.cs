using System.Runtime.CompilerServices;
using Blam.Vehicles;
using HaloShared;
using Point = System.Numerics.Vector3;

namespace HaloWeapons;

// The world as Halo's vehicle code queries it: everything solid but the vehicle, its riders and live players, with the hit surface and any dynamic body.
// Level meshes are Havok's landscape: Halo 3's polygons sink by their vertices' soft-surface depth, and closest-point queries see a shell of landscapeShell wu around them that rays don't.
public sealed class HavokVehicleWorld( Scene scene, GameObject vehicle, float landscapeShell ) : IVehiclePhysicsWorld
{
	// Halo 3 instances without the collidable flag have no Havok shape: vehicles drive through them.
	static readonly string[] Ignored = ["trigger", "projectile", "viewmodel", "player", "playercontroller", Sandbox.Mounting.Blam.WalkThroughCollision.Tag];

	// Each shape's triangles in its body's space, built once from the engine's triangulation; Sunk when a Halo 3 soft surface lowered any vertex.
	sealed record ShapeMesh( VehicleTriangleMesh Mesh, bool Sunk );
	static readonly ConditionalWeakTable<PhysicsShape, ShapeMesh> Meshes = new();

	const float CellSize = 64f;
	readonly List<GameObject> _ignored = new();

	// Excludes a coupled cab or trailer hierarchy from wheel and ground queries.
	public void Ignore( GameObject other )
	{
		if ( other.IsValid() && !_ignored.Contains( other ) ) _ignored.Add( other );
	}

	public VehicleTraceHit Raycast( Point start, Point end )
	{
		var from = (Vector3)start * WorldUnits.WorldScale;
		var to = (Vector3)end * WorldUnits.WorldScale;
		var hit = Run( scene.Trace.Ray( from, to ) );
		if ( !hit.Hit || hit.StartedSolid ) return default;
		// The engine's ray meets the BSP polygon; Havok's meets it sunk, so the ray goes again through the sunk copy.
		if ( Sandbox.Mounting.Blam.Gen3.Gen3SoftSurfaces.Any && hit.Shape is { IsMeshShape: true } shape && hit.Body is { } body && Meshes.GetValue( shape, Build ) is { Sunk: true } sunk )
		{
			var transform = body.Transform;
			var localFrom = (Point)transform.PointToLocal( from );
			var localTo = (Point)transform.PointToLocal( to );
			if ( !sunk.Mesh.Raycast( localFrom, localTo, out var low ) ) return default;
			var fraction = low.Distance / Point.Distance( localFrom, localTo );
			var position = from + (to - from) * fraction;
			return Convert( body, position, transform.NormalToWorld( (Vector3)low.Normal ).Normal, fraction, WorldUnits.ToWorldUnits( (to - from).Length * fraction ), hit.Surface );
		}
		return Convert( hit.Body, hit.HitPosition, hit.Normal, hit.Fraction, WorldUnits.ToWorldUnits( hit.Distance ), hit.Surface );
	}

	// Havok's sphere closest-point query: every mesh triangle within reach is its own candidate, a convex shape gives its one closest point, and the closest candidate whose normal z is above minimumNormalZ wins.
	public VehicleTraceHit ClosestPoint( Point center, float radius, float minimumNormalZ )
	{
		var c = (Vector3)center * WorldUnits.WorldScale;
		var r = WorldUnits.ToInches( radius );
		var shell = WorldUnits.ToInches( landscapeShell );
		var found = false;
		var best = default( (PhysicsBody Body, Vector3 Point, Vector3 Normal, float Distance) );
		foreach ( var overlap in Filter( scene.Trace.Sphere( r + shell, c, c ) ).RunAll() )
		{
			if ( overlap.Shape is not { } shape || overlap.Body is not { } body || !body.IsValid() ) continue;
			var transform = body.Transform;
			var convex = !shape.IsMeshShape && !shape.IsHeightfieldShape;
			var skin = shape.IsMeshShape ? shell : 0f;
			var localCenter = (Point)transform.PointToLocal( c );
			var localUp = (Point)(transform.Rotation.Inverse * Vector3.Up).Normal;
			var localRadius = (r + skin) / transform.UniformScale;
			// A convex shape touches once, at its closest point, which then passes the normal test or not; each mesh triangle is its own candidate.
			if ( !Meshes.GetValue( shape, Build ).Mesh.Closest( localCenter, localRadius, localUp, minimumNormalZ, requireNormalZ: !convex, out var hit ) )
				continue;

			var worldPoint = transform.PointToWorld( (Vector3)hit.Point );
			var normal = transform.NormalToWorld( (Vector3)hit.Normal ).Normal;
			var point = worldPoint + normal * skin;
			var distance = (c - worldPoint).Length - skin;
			if ( normal.z <= minimumNormalZ || distance > r || distance < 0f || (found && distance >= best.Distance) ) continue;
			best = (body, point, normal, distance);
			found = true;
		}
		if ( !found ) return default;

		// The engine's triangles carry no surface, so a short ray onto the closest point reads it.
		var probe = Run( scene.Trace.Ray( c, best.Point - best.Normal * (1f + shell) ) );
		var surface = probe.Hit && probe.Body == best.Body ? probe.Surface : null;
		return Convert( best.Body, best.Point, best.Normal, best.Distance / r, WorldUnits.ToWorldUnits( best.Distance ), surface );
	}

	static ShapeMesh Build( PhysicsShape shape )
	{
		shape.Triangulate( out var positions, out var indices );
		var vertices = new Point[positions.Length];
		var sunk = false;
		var sinks = shape.IsMeshShape && Sandbox.Mounting.Blam.Gen3.Gen3SoftSurfaces.Any;
		for ( var i = 0; i < positions.Length; i++ )
		{
			vertices[i] = positions[i];
			// Havok lowers a Halo 3 structure vertex straight down by its sink, found by the position the level model was built with.
			var depth = sinks ? Sandbox.Mounting.Blam.Gen3.Gen3SoftSurfaces.At( positions[i] ) : 0f;
			if ( depth == 0f ) continue;
			vertices[i].Z -= WorldUnits.ToInches( depth );
			sunk = true;
		}
		var triangles = new int[indices.Length];
		for ( var i = 0; i < indices.Length; i++ ) triangles[i] = (int)indices[i];
		return new ShapeMesh( new VehicleTriangleMesh( vertices, triangles, CellSize ), sunk );
	}

	SceneTrace Filter( SceneTrace trace )
	{
		trace = trace.IgnoreGameObjectHierarchy( vehicle ).WithoutTags( Ignored );
		foreach ( var other in _ignored )
			if ( other.IsValid() ) trace = trace.IgnoreGameObjectHierarchy( other );
		return trace;
	}

	SceneTraceResult Run( SceneTrace trace ) => Filter( trace ).Run();

	static VehicleTraceHit Convert( PhysicsBody physics, Vector3 position, Vector3 normal, float fraction, float distance, Surface surface )
	{
		var body = physics?.Component switch { Rigidbody rigidbody => rigidbody, Collider collider => collider.Rigidbody, _ => null } ?? physics?.GameObject?.GetComponentInParent<Rigidbody>();
		var dynamic = body.IsValid() && body.MotionEnabled && body.PhysicsBody is { BodyType: PhysicsBodyType.Dynamic };
		var velocity = body.IsValid() ? body.GetVelocityAtPoint( position ) : Vector3.Zero;
		var moving = dynamic || velocity.LengthSquared > 0.01f;
		return new VehicleTraceHit( true, fraction, distance, (Point)(position / WorldUnits.WorldScale), (Point)normal, (Point)(velocity / WorldUnits.WorldScale), moving,
			dynamic ? body : null, surface?.ResourceName );
	}
}
