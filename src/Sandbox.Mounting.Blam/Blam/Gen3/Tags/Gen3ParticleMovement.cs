using System;

namespace Blam.Gen3.Tags;

// Inside the namespace so these win over s&box's global vector types when this compiles into the mount.
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;
using Vector4 = System.Numerics.Vector4;

// Shared Gen3 particle collider and Reach turbulence movement math verified against Reach's particle_update shader and movement runtime.
internal static class Gen3ParticleMovement
{
	public const int PhysicsType = 0;
	public const int ColliderType = 1;
	public const int SwarmType = 2;
	public const int WindType = 3;
	public const int TurbulenceType = 4;

	public const int CollideStructure = 0x2;
	public const int CollideMedia = 0x4;
	public const int CollideScenery = 0x8;
	public const int CollideVehicles = 0x10;
	public const int CollideBipeds = 0x20;
	public const int CollideAny = CollideStructure | CollideMedia | CollideScenery | CollideVehicles | CollideBipeds;

	public const int ColliderFriction = 0;
	public const int ColliderElasticity = 1;
	public const int ColliderPriorityScale = 2;
	public const int ColliderOffscreenPriority = 3;
	public const int ColliderPriorityNear = 5;
	public const int ColliderPriorityFar = 6;

	public const int TurbulenceAmplitude = 0;
	public const int TurbulenceUOffset = 1;
	public const int TurbulenceVOffset = 2;
	public const int TurbulenceUScale = 3;
	public const int TurbulenceVScale = 4;

	public const float FloorNormal = 0.8f;
	public const float RestSpeed = 0.25f;
	public const float SurfaceOffset = 0.005f;
	public const float ReachLookaheadTicks = 5f;
	public const float ReachHitFractionThreshold = 0.2f;

	// Packs Reach turbulence parameters 1..4 into m_turbulence_xform (x=uScale, y=vScale, z=uOffset, w=vOffset) using system inputs.
	public static Vector4 EvaluateTurbulenceXform( ParticleProperty uOffset, ParticleProperty vOffset, ParticleProperty uScale, ParticleProperty vScale, ReadOnlySpan<float> systemInputs ) =>
		new(
			uScale is null ? 1f : uScale.Evaluate( systemInputs, 1f ),
			vScale is null ? 1f : vScale.Evaluate( systemInputs, 1f ),
			uOffset is null ? 0f : uOffset.Evaluate( systemInputs, 0f ),
			vOffset is null ? 0f : vOffset.Evaluate( systemInputs, 0f ) );

	// Computes Reach GPU turbulence UV from particle emit time, correlation 5 (rnd2.x low16) and m_turbulence_xform.
	public static Vector2 TurbulenceUv( float emitTime, float correlation5, Vector4 xform ) =>
		new( emitTime * xform.X + xform.Z, correlation5 * xform.Y + xform.W );

	// Computes Reach GPU turbulence position delta from a [0,1] RGB texture sample, per-particle amplitude and dt.
	public static Vector3 TurbulenceDelta( Vector3 sampleRgb01, float amplitude, float dt ) =>
		(sampleRgb01 - new Vector3( 0.5f )) * (amplitude * dt);

	// Computes Reach's 5-tick collision lookahead ray delta including gravity curvature over the lookahead window.
	public static Vector3 ReachLookaheadDelta( Vector3 velocity, float gravityAccel, float dt )
	{
		var horizon = dt * ReachLookaheadTicks;
		var delta = velocity * horizon;
		delta.Z -= 0.5f * gravityAccel * horizon * (horizon - dt);
		return delta;
	}

	// Applies tangential friction and normal elasticity bounce response to velocity and angular velocity.
	public static (Vector3 Velocity, float AngularVelocity) Bounce( Vector3 velocity, float angularVelocity, Vector3 normal, float friction, float elasticity )
	{
		var f = Math.Clamp( friction, 0f, 1f );
		var e = Math.Clamp( elasticity, 0f, 1f );
		var into = normal * Vector3.Dot( velocity, normal );
		return ((velocity - into) * (1f - f) - into * e, angularVelocity * (1f - f));
	}

	// Computes Reach's collision priority score used by collider parameters 2, 3, 5 and 6.
	public static float CollisionPriority( float particleSize, float distance, float viewDot, float viewDotThreshold, float countdown, float dt,
		float priorityScale, float offscreenScale, float nearDistance, float farDistance )
	{
		var score = priorityScale * particleSize;
		if ( farDistance > nearDistance )
		{
			var weight = Math.Clamp( (farDistance - distance) / (farDistance - nearDistance), 0f, 1f );
			score *= weight;
			if ( viewDot < viewDotThreshold )
				score *= offscreenScale;
			if ( countdown > 0f )
				score *= countdown > dt ? 0.01f : 10f;
			else if ( countdown < 0f && -countdown > dt )
				score *= 0.01f;
		}
		return score;
	}
}
