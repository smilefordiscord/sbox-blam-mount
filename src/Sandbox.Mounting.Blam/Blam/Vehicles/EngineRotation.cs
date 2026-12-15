using System;

namespace Blam.Vehicles;

using Matrix4x4 = System.Numerics.Matrix4x4;
using Quaternion = System.Numerics.Quaternion;
using Vector3 = System.Numerics.Vector3;

// The engine's rotation step as measured (docs/sbox/vehicle-host-fidelity.md): per substep an implicit gyroscopic update of w, which Havok lacks, then q += h/2 w q.
public static class EngineRotation
{
	// Substeps of one scene physics step: floor(step * 120) clamped 1..10 times the world's SubSteps, at least 4 in the native step.
	public static int Substeps( double stepLength, int worldSubSteps ) => Math.Max( 4, Math.Clamp( (int)Math.Floor( stepLength * 120.0 + 1e-6 ), 1, 10 ) * Math.Max( 1, worldSubSteps ) );

	// One engine step of a body with no forces or contacts.
	public static void Step( ref Quaternion rotation, ref Vector3 angularVelocity, in VehicleInertia inertia, float stepLength, int substeps )
	{
		var h = stepLength / substeps;
		for ( var i = 0; i < substeps; i++ )
		{
			angularVelocity = Gyroscopic( rotation, angularVelocity, inertia, h );
			rotation = Turn( rotation, angularVelocity, h );
		}
	}

	// The same step with no gyroscopic term: the angular velocity stays as it is, as Havok keeps it.
	public static Quaternion Coast( Quaternion rotation, Vector3 angularVelocity, float stepLength, int substeps )
	{
		var h = stepLength / substeps;
		for ( var i = 0; i < substeps; i++ ) rotation = Turn( rotation, angularVelocity, h );
		return rotation;
	}

	// The angular velocity to give the engine so its step ends at target; end is the angular velocity the engine will then report.
	public static Vector3 Drive( Quaternion rotation, Quaternion target, Vector3 angularVelocity, in VehicleInertia inertia, float stepLength, int substeps, out Vector3 end )
	{
		var written = angularVelocity;
		end = angularVelocity;
		for ( var i = 0; i < 4; i++ )
		{
			var q = rotation;
			end = written;
			Step( ref q, ref end, inertia, stepLength, substeps );
			var miss = RotationVector( Quaternion.Normalize( target * Quaternion.Conjugate( q ) ) );
			if ( miss.LengthSquared() < 1e-14f ) break;
			written += miss / stepLength;
		}
		return written;
	}

	static Quaternion Turn( Quaternion q, Vector3 w, float h )
	{
		var dq = new Quaternion( w, 0f ) * q;
		return Quaternion.Normalize( new Quaternion( q.X + 0.5f * h * dq.X, q.Y + 0.5f * h * dq.Y, q.Z + 0.5f * h * dq.Z, q.W + 0.5f * h * dq.W ) );
	}

	// w - (I + h (skew(w) I - skew(I w)))^-1 h (w x I w), in world axes.
	static Vector3 Gyroscopic( Quaternion rotation, Vector3 w, in VehicleInertia inertia, float h )
	{
		var ix = inertia.Times( rotation, Vector3.UnitX );
		var iy = inertia.Times( rotation, Vector3.UnitY );
		var iz = inertia.Times( rotation, Vector3.UnitZ );
		var iw = inertia.Times( rotation, w );
		var f = Vector3.Cross( w, iw ) * h;
		// Columns of skew(w) I are w x (I e_k); skew(I w) e_k is (I w) x e_k.
		var c0 = ix + (Vector3.Cross( w, ix ) - Vector3.Cross( iw, Vector3.UnitX )) * h;
		var c1 = iy + (Vector3.Cross( w, iy ) - Vector3.Cross( iw, Vector3.UnitY )) * h;
		var c2 = iz + (Vector3.Cross( w, iz ) - Vector3.Cross( iw, Vector3.UnitZ )) * h;
		var j = new Matrix4x4( c0.X, c0.Y, c0.Z, 0f, c1.X, c1.Y, c1.Z, 0f, c2.X, c2.Y, c2.Z, 0f, 0f, 0f, 0f, 1f );
		if ( !Matrix4x4.Invert( j, out var inverse ) ) return w;
		return w - Vector3.TransformNormal( f, inverse );
	}

	static Vector3 RotationVector( Quaternion q )
	{
		if ( q.W < 0f ) q = Quaternion.Negate( q );
		var axis = new Vector3( q.X, q.Y, q.Z );
		var s = axis.Length();
		if ( s < 1e-9f ) return axis * 2f;
		return axis * (2f * MathF.Atan2( s, q.W ) / s);
	}
}
