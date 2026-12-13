using Blam.Vehicles;
using HaloShared;
using Point = System.Numerics.Vector3;

namespace HaloWeapons;

public sealed class HavokVehicleWorld( Scene scene, GameObject vehicle ) : IVehiclePhysicsWorld
{
	public VehicleTraceHit Raycast( Point start, Point end ) =>
		Trace( scene.Trace.Ray( start * WorldUnits.WorldScale, end * WorldUnits.WorldScale ) );

	public VehicleTraceHit Spherecast( Point start, Point end, float radius ) =>
		Trace( scene.Trace.Sphere( WorldUnits.ToInches( radius ), start * WorldUnits.WorldScale, end * WorldUnits.WorldScale ) );

	VehicleTraceHit Trace( SceneTrace trace )
	{
		var hit = trace.IgnoreGameObjectHierarchy( vehicle )
			.WithoutTags( "trigger", "projectile", "debris", "ragdoll", "viewmodel", "player", "playercontroller" ).Run();
		if ( !hit.Hit ) return new( false, 1, WorldUnits.ToWorldUnits( hit.Distance ), hit.EndPosition / WorldUnits.WorldScale, default, default, false );

		var body = hit.GameObject?.GetComponentInParent<Rigidbody>();
		var moving = body.IsValid() && body.MotionEnabled;
		var velocity = moving ? body.GetVelocityAtPoint( hit.HitPosition ) : Vector3.Zero;
		return new( true, hit.Fraction, WorldUnits.ToWorldUnits( hit.Distance ), hit.HitPosition / WorldUnits.WorldScale,
			hit.Normal, velocity / WorldUnits.WorldScale, moving );
	}
}
