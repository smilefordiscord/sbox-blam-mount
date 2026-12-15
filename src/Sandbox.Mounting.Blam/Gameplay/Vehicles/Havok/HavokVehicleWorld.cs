using Blam.Vehicles;
using HaloShared;
using Point = System.Numerics.Vector3;

namespace HaloWeapons;

// The world as Halo's vehicle code queries it: everything solid but the vehicle, its riders and live players, with the hit surface and any dynamic body.
public sealed class HavokVehicleWorld( Scene scene, GameObject vehicle ) : IVehiclePhysicsWorld
{
	static readonly string[] Ignored = ["trigger", "projectile", "viewmodel", "player", "playercontroller"];

	public VehicleTraceHit Raycast( Point start, Point end )
	{
		var hit = Run( scene.Trace.Ray( start * WorldUnits.WorldScale, end * WorldUnits.WorldScale ) );
		return hit.Hit && !hit.StartedSolid ? Convert( hit, hit.HitPosition, hit.Normal, hit.Fraction, WorldUnits.ToWorldUnits( hit.Distance ) ) : default;
	}

	// The engine has no closest-point query against meshes, so a sphere comes down onto the surface and the touch is refined to the true closest point on a face.
	public VehicleTraceHit ClosestPoint( Point center, float radius, float minimumNormalZ )
	{
		var c = (Vector3)center * WorldUnits.WorldScale;
		var r = WorldUnits.ToInches( radius );
		var sweep = Run( scene.Trace.Sphere( r, c + Vector3.Up * r, c ) );
		if ( !sweep.Hit || sweep.StartedSolid )
		{
			// Sunk below a surface: the ray straight down finds the face the wheel is in.
			var down = Run( scene.Trace.Ray( c + Vector3.Up * r, c - Vector3.Up * r ) );
			if ( !down.Hit || down.StartedSolid || down.Normal.z <= minimumNormalZ ) return default;
			var depth = Vector3.Dot( c - down.HitPosition, down.Normal );
			return Convert( down, c - down.Normal * depth, down.Normal, depth / r, WorldUnits.ToWorldUnits( depth ) );
		}

		// A face's closest point lies along its normal; when a ray that way misses the face the touch was on an edge or corner, which is its own closest point.
		var normal = sweep.Normal;
		var planeDistance = Vector3.Dot( c - sweep.HitPosition, normal );
		var foot = c - normal * planeDistance;
		var face = planeDistance > 0 ? Run( scene.Trace.Ray( c, foot - normal * 0.5f ) ) : default;
		Vector3 closest;
		if ( face.Hit && !face.StartedSolid && face.HitPosition.Distance( foot ) < 0.5f )
			closest = foot;
		else
		{
			closest = sweep.HitPosition;
			var offset = c - closest;
			if ( offset.Length > 0.001f ) normal = offset.Normal;
		}
		var distance = (c - closest).Length;
		if ( distance > r || normal.z <= minimumNormalZ ) return default;
		return Convert( sweep, closest, normal, distance / r, WorldUnits.ToWorldUnits( distance ) );
	}

	SceneTraceResult Run( SceneTrace trace ) => trace.IgnoreGameObjectHierarchy( vehicle ).WithoutTags( Ignored ).Run();

	static VehicleTraceHit Convert( in SceneTraceResult hit, Vector3 position, Vector3 normal, float fraction, float distance )
	{
		var body = hit.Collider?.Rigidbody ?? hit.GameObject?.GetComponentInParent<Rigidbody>();
		var dynamic = body.IsValid() && body.MotionEnabled && body.PhysicsBody is { BodyType: PhysicsBodyType.Dynamic };
		var velocity = body.IsValid() ? body.GetVelocityAtPoint( position ) : Vector3.Zero;
		var moving = dynamic || velocity.LengthSquared > 0.01f;
		return new VehicleTraceHit( true, fraction, distance, (Point)(position / WorldUnits.WorldScale), (Point)normal, (Point)(velocity / WorldUnits.WorldScale), moving,
			dynamic ? body : null, hit.Surface?.ResourceName );
	}
}
