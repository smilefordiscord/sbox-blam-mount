using System.Numerics;
using System.Runtime.InteropServices;
using Blam.Vehicles;

namespace Blam.Tests.Support;

// A stand-in for Havok's hull contacts on the flat plain the recordings were made on: hull points at or about to cross the landscape's shell are held out by a sequential-impulse solve with Havok's default solver settings (4 iterations, tau 0.6) and the shapes' own friction. The game's solver is not modelled; this only gives drops and landings a floor.
public static class HullGroundContact
{
	const int Iterations = 4;
	const float Tau = 0.6f;

	struct Contact
	{
		public Vector3 Arm;
		public float Distance;
		public float Friction;
		public float Normal;
		public Vector2 Tangent;
	}

	public static void Solve( ref HavokVehicleBodyState body, HavokVehicleDefinition definition, VehicleInertia inertia, float surface, float dt )
	{
		if ( definition.HullShapes.Count == 0 || definition.Mass <= 0f ) return;
		var center = body.CenterOfMass( definition );
		var points = new List<(Vector3 Point, float Friction)>();
		foreach ( var shape in definition.HullShapes )
		{
			switch ( shape.Kind )
			{
				case HavokHullShapeKind.Sphere:
					points.Add( (ToWorld( body, shape.Center ) - Vector3.UnitZ * shape.Radius, shape.Friction) );
					break;
				case HavokHullShapeKind.Capsule:
					points.Add( (ToWorld( body, shape.Bottom ) - Vector3.UnitZ * shape.Radius, shape.Friction) );
					points.Add( (ToWorld( body, shape.Top ) - Vector3.UnitZ * shape.Radius, shape.Friction) );
					break;
				default:
					foreach ( var point in shape.Points ) points.Add( (ToWorld( body, point ), shape.Friction) );
					break;
			}
		}
		var contacts = new List<Contact>();
		foreach ( var (point, friction) in points )
		{
			var arm = point - center;
			var approach = Velocity( body, arm ).Z;
			var distance = point.Z - surface;
			if ( distance < 0f || distance + approach * dt < 0f ) contacts.Add( new Contact { Arm = arm, Distance = distance, Friction = friction } );
		}
		if ( contacts.Count == 0 ) return;

		var inverseMass = 1f / definition.Mass;
		var span = CollectionsMarshal.AsSpan( contacts );
		for ( var iteration = 0; iteration < Iterations; iteration++ )
		{
			for ( var i = 0; i < span.Length; i++ )
			{
				ref var c = ref span[i];
				var target = c.Distance < 0f ? -Tau * c.Distance / dt : -c.Distance / dt;
				var normal = Vector3.UnitZ;
				var speed = Velocity( body, c.Arm ).Z;
				var impulse = (target - speed) / EffectiveMass( inertia, body.Rotation, inverseMass, c.Arm, normal );
				var total = MathF.Max( c.Normal + impulse, 0f );
				Apply( ref body, inertia, inverseMass, c.Arm, normal * (total - c.Normal) );
				c.Normal = total;

				var slip = Velocity( body, c.Arm );
				for ( var axis = 0; axis < 2; axis++ )
				{
					var direction = axis == 0 ? Vector3.UnitX : Vector3.UnitY;
					var along = axis == 0 ? slip.X : slip.Y;
					var change = -along / EffectiveMass( inertia, body.Rotation, inverseMass, c.Arm, direction );
					var limit = c.Friction * c.Normal;
					var before = axis == 0 ? c.Tangent.X : c.Tangent.Y;
					var after = Math.Clamp( before + change, -limit, limit );
					Apply( ref body, inertia, inverseMass, c.Arm, direction * (after - before) );
					if ( axis == 0 ) c.Tangent.X = after;
					else c.Tangent.Y = after;
				}
			}
		}
	}

	static Vector3 ToWorld( in HavokVehicleBodyState body, Vector3 local ) => body.Position + Vector3.Transform( local, body.Rotation );

	static Vector3 Velocity( in HavokVehicleBodyState body, Vector3 arm ) => body.LinearVelocity + Vector3.Cross( body.AngularVelocity, arm );

	static float EffectiveMass( VehicleInertia inertia, Quaternion rotation, float inverseMass, Vector3 arm, Vector3 direction ) =>
		inverseMass + Vector3.Dot( Vector3.Cross( inertia.InverseTimes( rotation, Vector3.Cross( arm, direction ) ), arm ), direction );

	static void Apply( ref HavokVehicleBodyState body, VehicleInertia inertia, float inverseMass, Vector3 arm, Vector3 impulse )
	{
		body.LinearVelocity += impulse * inverseMass;
		body.AngularVelocity += inertia.InverseTimes( body.Rotation, Vector3.Cross( arm, impulse ) );
	}
}
