using System;

namespace Blam.Vehicles;

using Quaternion = System.Numerics.Quaternion;
using Vector3 = System.Numerics.Vector3;

// A ray hit (Fraction along the segment) or a closest-point hit (Distance from the query centre to the surface). Velocity is the hit body's at the point.
public readonly record struct VehicleTraceHit( bool Hit, float Fraction, float Distance, Vector3 Position, Vector3 Normal,
	Vector3 ContactVelocity, bool IsDynamicBody );

// The world as the vehicle code sees it, in world units. The vehicle itself must be excluded.
public interface IVehiclePhysicsWorld
{
	VehicleTraceHit Raycast( Vector3 start, Vector3 end );

	// The closest surface within radius of centre whose normal z is above minimumNormalZ, as Halo's friction-point sphere query.
	VehicleTraceHit ClosestPoint( Vector3 center, float radius, float minimumNormalZ );
}

// Position is the model origin. Velocities are world space, linear at the centre of mass.
public struct HavokVehicleBodyState
{
	public Vector3 Position;
	public Quaternion Rotation;
	public Vector3 LinearVelocity;
	public Vector3 AngularVelocity;

	public HavokVehicleBodyState() => Rotation = Quaternion.Identity;

	public Vector3 Forward => Vector3.Transform( Vector3.UnitX, Rotation );
	public Vector3 Left => Vector3.Transform( Vector3.UnitY, Rotation );
	public Vector3 Up => Vector3.Transform( Vector3.UnitZ, Rotation );

	public Vector3 CenterOfMass( HavokVehicleDefinition definition ) => Position + Vector3.Transform( definition.CenterOfMass, Rotation );

	// What Havok does between vehicle ticks for a body with no contacts: phmo damping (when the rules say so), then position and rotation about the centre of mass.
	public static void Integrate( ref HavokVehicleBodyState body, HavokVehicleDefinition definition, float dt )
	{
		var rules = HavokVehicleRules.For( definition.Game );
		if ( rules.BodyDamping )
		{
			body.LinearVelocity *= MathF.Max( 0f, 1f - dt * definition.LinearDamping );
			body.AngularVelocity *= MathF.Max( 0f, 1f - dt * definition.AngularDamping );
		}

		var center = body.CenterOfMass( definition ) + body.LinearVelocity * dt;
		var angle = body.AngularVelocity.Length() * dt;
		if ( angle > 1e-9f )
			body.Rotation = Quaternion.Normalize( Quaternion.CreateFromAxisAngle( Vector3.Normalize( body.AngularVelocity ), angle ) * body.Rotation );
		body.Position = center - Vector3.Transform( definition.CenterOfMass, body.Rotation );
	}
}

// Inertia as Halo stores it: principal moments along axes given by a rotation in model space.
public readonly struct VehicleInertia( Vector3 moments, Quaternion axes )
{
	readonly Vector3 inverse = new( Inverse( moments.X ), Inverse( moments.Y ), Inverse( moments.Z ) );

	public Vector3 Moments => moments;

	static float Inverse( float value ) => value > 1e-6f ? 1f / value : 0f;

	// The world inverse inertia tensor times a vector, for a body at the given rotation.
	public Vector3 InverseTimes( Quaternion body, Vector3 value ) => Apply( body, value, inverse );

	public Vector3 Times( Quaternion body, Vector3 value ) => Apply( body, value, moments );

	Vector3 Apply( Quaternion body, Vector3 value, Vector3 scale )
	{
		var frame = Quaternion.Normalize( body * axes );
		var local = Vector3.Transform( value, Quaternion.Conjugate( frame ) ) * scale;
		return Vector3.Transform( local, frame );
	}

	// One diagonal element of the tensor in the vehicle's frame (0 forward, 1 left, 2 up).
	public float Local( int axis ) => Component( axes, axis );

	// One diagonal element of the tensor in world axes (0 x, 1 y, 2 z).
	public float World( Quaternion body, int axis ) => Component( Quaternion.Normalize( body * axes ), axis );

	float Component( Quaternion frame, int axis )
	{
		var total = 0f;
		for ( var i = 0; i < 3; i++ )
		{
			var principal = Vector3.Transform( i == 0 ? Vector3.UnitX : i == 1 ? Vector3.UnitY : Vector3.UnitZ, frame );
			var along = axis == 0 ? principal.X : axis == 1 ? principal.Y : principal.Z;
			total += (i == 0 ? moments.X : i == 1 ? moments.Y : moments.Z) * along * along;
		}
		return total;
	}
}
