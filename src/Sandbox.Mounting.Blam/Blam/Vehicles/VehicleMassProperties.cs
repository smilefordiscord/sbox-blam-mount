using System;
using System.Collections.Generic;
using System.Linq;

namespace Blam.Vehicles;

using Quaternion = System.Numerics.Quaternion;
using Vector3 = System.Numerics.Vector3;

// One physics-model body in model space: principal moments along Axes about Center. BoxInertia: Havok's box motion, which keeps only the tensor's diagonal in the body frame.
public readonly record struct VehicleMassPart( int Id, bool Simulated, float Mass, Vector3 Center, Vector3 Moments, Quaternion Axes,
	float LinearDamping, float AngularDamping, bool BoxInertia = false );

public readonly record struct VehicleMass( float Mass, Vector3 Center, Vector3 Moments, Quaternion Axes, float LinearDamping, float AngularDamping,
	IReadOnlyList<int> Parts );

// The rigid body the vehicle code reads: the heaviest simulated body plus every simulated body rigidly constrained to it, as Havok holds them as one.
public static class VehicleMassProperties
{
	public static VehicleMass? Merge( IReadOnlyList<VehicleMassPart> parts, IEnumerable<(int A, int B)> rigidLinks )
	{
		var candidates = parts.Where( p => p.Mass > 0f ).ToList();
		if ( candidates.Count == 0 ) return null;
		var chassis = candidates.OrderByDescending( p => p.Simulated ).ThenByDescending( p => p.Mass ).First();

		var links = rigidLinks.ToList();
		var merged = new List<VehicleMassPart> { chassis };
		var seen = new HashSet<int> { chassis.Id };
		for ( var i = 0; i < merged.Count; i++ )
		{
			var id = merged[i].Id;
			foreach ( var (a, b) in links )
			{
				var other = a == id ? b : b == id ? a : int.MinValue;
				if ( other == int.MinValue || seen.Contains( other ) ) continue;
				var part = candidates.FirstOrDefault( p => p.Id == other );
				if ( part.Mass <= 0f || part.Simulated != chassis.Simulated ) continue;
				seen.Add( other );
				merged.Add( part );
			}
		}

		var mass = merged.Sum( p => p.Mass );
		var center = merged.Aggregate( Vector3.Zero, ( sum, p ) => sum + p.Center * p.Mass ) / mass;
		Span<double> tensor = stackalloc double[9];
		foreach ( var part in merged )
		{
			Span<Vector3> axes = [Vector3.Transform( Vector3.UnitX, part.Axes ), Vector3.Transform( Vector3.UnitY, part.Axes ), Vector3.Transform( Vector3.UnitZ, part.Axes )];
			Span<float> moments = [part.Moments.X, part.Moments.Y, part.Moments.Z];
			var d = part.Center - center;
			var dd = d.LengthSquared();
			for ( var r = 0; r < 3; r++ )
			{
				for ( var c = 0; c < 3; c++ )
				{
					var value = 0.0;
					for ( var k = 0; k < 3; k++ ) value += moments[k] * Get( axes[k], r ) * Get( axes[k], c );
					value += part.Mass * ((r == c ? dd : 0f) - Get( d, r ) * Get( d, c ));
					tensor[r * 3 + c] += value;
				}
			}
		}

		if ( chassis.BoxInertia )
			return new VehicleMass( mass, center, new Vector3( (float)tensor[0], (float)tensor[4], (float)tensor[8] ), Quaternion.Identity, chassis.LinearDamping, chassis.AngularDamping,
				merged.Select( p => p.Id ).ToList() );
		var (principal, rotation) = Halo3.Tags.PhysicsModelPlan.PrincipalInertia(
			new Vector3( (float)tensor[0], (float)tensor[1], (float)tensor[2] ),
			new Vector3( (float)tensor[3], (float)tensor[4], (float)tensor[5] ),
			new Vector3( (float)tensor[6], (float)tensor[7], (float)tensor[8] ) );
		return new VehicleMass( mass, center, principal, rotation, chassis.LinearDamping, chassis.AngularDamping, merged.Select( p => p.Id ).ToList() );
	}

	static float Get( Vector3 v, int axis ) => axis == 0 ? v.X : axis == 1 ? v.Y : v.Z;
}
