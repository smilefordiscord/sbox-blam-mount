using System.Runtime.CompilerServices;
using Blam.Vehicles;
using HaloShared;
using Point = System.Numerics.Vector3;

namespace HaloWeapons;

// The world as Halo's vehicle code queries it: everything solid but the vehicle, its riders and live players, with the hit surface and any dynamic body.
public sealed class HavokVehicleWorld( Scene scene, GameObject vehicle ) : IVehiclePhysicsWorld
{
	static readonly string[] Ignored = ["trigger", "projectile", "viewmodel", "player", "playercontroller"];

	// Each shape's triangles in its body's space, built once from the engine's triangulation.
	static readonly ConditionalWeakTable<PhysicsShape, VehicleTriangleMesh> Meshes = new();

	const float CellSize = 64f;

	public VehicleTraceHit Raycast( Point start, Point end )
	{
		var hit = Run( scene.Trace.Ray( start * WorldUnits.WorldScale, end * WorldUnits.WorldScale ) );
		return hit.Hit && !hit.StartedSolid ? Convert( hit.Body, hit.HitPosition, hit.Normal, hit.Fraction, WorldUnits.ToWorldUnits( hit.Distance ), hit.Surface ) : default;
	}

	// Havok's sphere closest-point query: every mesh triangle within reach is its own candidate, a convex shape gives its one closest point, and the closest candidate whose normal z is above minimumNormalZ wins.
	public VehicleTraceHit ClosestPoint( Point center, float radius, float minimumNormalZ )
	{
		var c = (Vector3)center * WorldUnits.WorldScale;
		var r = WorldUnits.ToInches( radius );
		var found = false;
		var best = default( (PhysicsBody Body, Vector3 Point, Vector3 Normal, float Distance) );
		foreach ( var overlap in Filter( scene.Trace.Sphere( r, c, c ) ).RunAll() )
		{
			if ( overlap.Shape is not { } shape || overlap.Body is not { } body || !body.IsValid() ) continue;
			var transform = body.Transform;
			var convex = !shape.IsMeshShape && !shape.IsHeightfieldShape;
			var nearest = default( (Vector3 Point, Vector3 Normal, float Distance) );
			var any = false;
			Meshes.GetValue( shape, Build ).Query( (Point)transform.PointToLocal( c ), r / transform.UniformScale, hit =>
			{
				var point = transform.PointToWorld( (Vector3)hit.Point );
				var normal = transform.NormalToWorld( (Vector3)hit.Normal ).Normal;
				var distance = (c - point).Length;
				// A convex shape touches once, at its closest point, which then passes the normal test or not; each mesh triangle is its own candidate.
				if ( !convex && normal.z <= minimumNormalZ ) return;
				if ( any && distance >= nearest.Distance ) return;
				nearest = (point, normal, distance);
				any = true;
			} );
			if ( !any || nearest.Normal.z <= minimumNormalZ || nearest.Distance > r || (found && nearest.Distance >= best.Distance) ) continue;
			best = (body, nearest.Point, nearest.Normal, nearest.Distance);
			found = true;
		}
		if ( !found ) return default;

		// The engine's triangles carry no surface, so a short ray onto the closest point reads it.
		var probe = Run( scene.Trace.Ray( c, best.Point - best.Normal ) );
		var surface = probe.Hit && probe.Body == best.Body ? probe.Surface : null;
		return Convert( best.Body, best.Point, best.Normal, best.Distance / r, WorldUnits.ToWorldUnits( best.Distance ), surface );
	}

	static VehicleTriangleMesh Build( PhysicsShape shape )
	{
		shape.Triangulate( out var positions, out var indices );
		var vertices = new Point[positions.Length];
		for ( var i = 0; i < positions.Length; i++ ) vertices[i] = positions[i];
		var triangles = new int[indices.Length];
		for ( var i = 0; i < indices.Length; i++ ) triangles[i] = (int)indices[i];
		return new VehicleTriangleMesh( vertices, triangles, CellSize );
	}

	SceneTrace Filter( SceneTrace trace ) => trace.IgnoreGameObjectHierarchy( vehicle ).WithoutTags( Ignored );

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
