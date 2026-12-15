using Blam.Vehicles;
using HaloShared;
using Point = System.Numerics.Vector3;

namespace HaloWeapons;

public sealed class HavokVehicleWorld( Scene scene, GameObject vehicle ) : IVehiclePhysicsWorld
{
	public VehicleTraceHit Raycast( Point start, Point end ) =>
		Trace( scene.Trace.Ray( start * WorldUnits.WorldScale, end * WorldUnits.WorldScale ), out _ );

	// Halo asks Havok for the closest surface to the sphere; a sphere swept down from one radius above stands in for that query.
	public VehicleTraceHit ClosestPoint( Point center, float radius, float minimumNormalZ )
	{
		var from = center + new Point( 0, 0, radius );
		var hit = Trace( scene.Trace.Sphere( WorldUnits.ToInches( radius ), from * WorldUnits.WorldScale, center * WorldUnits.WorldScale ), out var started );
		if ( !hit.Hit || started ) hit = Trace( scene.Trace.Ray( center * WorldUnits.WorldScale, (center - new Point( 0, 0, radius )) * WorldUnits.WorldScale ), out _ );
		if ( !hit.Hit || hit.Normal.Z <= minimumNormalZ ) return default;
		var distance = Point.Dot( center - hit.Position, hit.Normal );
		if ( distance > radius ) return default;
		return hit with { Distance = distance, Fraction = distance / radius };
	}

	VehicleTraceHit Trace( SceneTrace trace, out bool startedSolid )
	{
		var hit = trace.IgnoreGameObjectHierarchy( vehicle )
			.WithoutTags( "trigger", "projectile", "debris", "ragdoll", "viewmodel", "player", "playercontroller" ).Run();
		startedSolid = hit.StartedSolid;
		if ( !hit.Hit ) return new( false, 1, WorldUnits.ToWorldUnits( hit.Distance ), hit.EndPosition / WorldUnits.WorldScale, default, default, false );

		var body = hit.GameObject?.GetComponentInParent<Rigidbody>();
		var moving = body.IsValid() && body.MotionEnabled;
		var velocity = moving ? body.GetVelocityAtPoint( hit.HitPosition ) : Vector3.Zero;
		return new( true, hit.Fraction, WorldUnits.ToWorldUnits( hit.Distance ), hit.HitPosition / WorldUnits.WorldScale,
			hit.Normal, velocity / WorldUnits.WorldScale, moving );
	}
}
