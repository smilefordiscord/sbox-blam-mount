using System;
using System.Buffers.Binary;
using System.Numerics;
using Blam.Gen3.Tags;
using Xunit;

namespace Blam.Tests.Tier1;

// Tests Reach particle turbulence UV/xform, RuntimeConstant override, Periodic unclamped GameTime, and collider lookahead/bounce/priority math.
public sealed class Gen3ParticleMovementTests
{
	static byte[] ScalarBlob( byte type, byte flags, float min, float max, byte[] curve = null )
	{
		curve ??= [];
		var data = new byte[0x20 + curve.Length];
		data[0] = type;
		data[1] = flags;
		BinaryPrimitives.WriteSingleLittleEndian( data.AsSpan( 0x4 ), min );
		BinaryPrimitives.WriteSingleLittleEndian( data.AsSpan( 0x8 ), max );
		BinaryPrimitives.WriteUInt32LittleEndian( data.AsSpan( 0x1C ), (uint)curve.Length );
		curve.CopyTo( data, 0x20 );
		return data;
	}

	static byte[] PeriodicSlideBlob( float frequency, float phase = 0f, float min = 0f, float max = 1f )
	{
		var curve = new byte[20];
		curve[0] = 6;
		BinaryPrimitives.WriteSingleLittleEndian( curve.AsSpan( 4 ), frequency );
		BinaryPrimitives.WriteSingleLittleEndian( curve.AsSpan( 8 ), phase );
		BinaryPrimitives.WriteSingleLittleEndian( curve.AsSpan( 12 ), 0f );
		BinaryPrimitives.WriteSingleLittleEndian( curve.AsSpan( 16 ), 1f );
		return ScalarBlob( Gen3Function.Periodic, 0x30, min, max, curve );
	}

	[Fact]
	public void RuntimeConstantOverridesZeroFunctionBlobAndIsNotPerParticle()
	{
		var zeroConst = new Gen3Function( ScalarBlob( Gen3Function.Constant, 0x34, 0f, 0f ) );
		var prop = ParticleProperty.WithRuntimeConstant( ParticleInput.ParticleAge, 0, 0, 0, zeroConst, 0.3f );
		var inputs = new float[Gen3ParticleInputs.Count];

		Assert.False( prop.IsEmpty );
		Assert.True( prop.HasRuntimeConstant );
		Assert.Equal( 0.3f, prop.Evaluate( inputs, 1f ), 5 );
		Assert.False( prop.Uses( ParticleInput.ParticleAge ) );
		Assert.False( Gen3ParticleInputs.UsesPerParticle( prop, isReach: true ) );
	}

	[Fact]
	public void PeriodicFunctionDoesNotClampGameTimePastOne()
	{
		var slide = new Gen3Function( PeriodicSlideBlob( frequency: 0.3f ) );
		var identity = new Gen3Function( ScalarBlob( Gen3Function.Identity, 0x30, 0f, 10f ) );

		// At t = 4.5 s, frac(4.5 * 0.3) = frac(1.35) = 0.35; clamping x to 1 would freeze at 0.30.
		Assert.Equal( 0.35f, slide.Evaluate( 4.5f ), 4 );
		Assert.Equal( 0.75f, slide.Evaluate( 12.5f ), 4 );
		Assert.Equal( 10f, identity.Evaluate( 4.5f ), 4 );
	}

	[Fact]
	public void TurbulenceXformUvAndDeltaMatchReachParticleUpdateShader()
	{
		var zeroConst = new Gen3Function( ScalarBlob( Gen3Function.Constant, 0x34, 0f, 0f ) );
		var uOffset = new ParticleProperty( ParticleInput.GameTime, 0, 0, 0, new Gen3Function( PeriodicSlideBlob( 1f ) ) );
		var vOffset = ParticleProperty.WithRuntimeConstant( ParticleInput.GameTime, 0, 0, 0, zeroConst, 0.25f );
		var uScale = ParticleProperty.WithRuntimeConstant( ParticleInput.ParticleAge, 0, 0, 0, zeroConst, 0.3f );
		var vScale = ParticleProperty.WithRuntimeConstant( ParticleInput.ParticleAge, 0, 0, 0, zeroConst, 5f );

		var sysInputs = new float[Gen3ParticleInputs.Count];
		Gen3ParticleInputs.WriteSystem( sysInputs, isReach: true, 0f, 0f, 0f, 0f, 0f, 0f, 1f, gameTime: 3.4f, 1f, 1f, 0f );

		var xform = Gen3ParticleMovement.EvaluateTurbulenceXform( uOffset, vOffset, uScale, vScale, sysInputs );
		Assert.Equal( 0.3f, xform.X, 5 );
		Assert.Equal( 5f, xform.Y, 5 );
		Assert.Equal( 0.4f, xform.Z, 4 );
		Assert.Equal( 0.25f, xform.W, 5 );

		var uv = Gen3ParticleMovement.TurbulenceUv( emitTime: 2f, correlation5: 0.6f, xform );
		Assert.Equal( 2f * 0.3f + 0.4f, uv.X, 4 );
		Assert.Equal( 0.6f * 5f + 0.25f, uv.Y, 4 );

		var delta = Gen3ParticleMovement.TurbulenceDelta( new Vector3( 0.75f, 0.25f, 0.5f ), amplitude: 2f, dt: 0.1f );
		Assert.Equal( 0.05f, delta.X, 5 );
		Assert.Equal( -0.05f, delta.Y, 5 );
		Assert.Equal( 0f, delta.Z, 5 );
	}

	[Fact]
	public void ReachLookaheadAndBounceMatchMovementEquations()
	{
		var dt = 1f / 30f;
		var g = 4.17126f;
		var vel = new Vector3( 3f, -1f, 2f );
		var lookahead = Gen3ParticleMovement.ReachLookaheadDelta( vel, g, dt );
		var horizon = 5f * dt;
		Assert.Equal( vel.X * horizon, lookahead.X, 5 );
		Assert.Equal( vel.Y * horizon, lookahead.Y, 5 );
		Assert.Equal( vel.Z * horizon - 0.5f * g * horizon * (horizon - dt), lookahead.Z, 5 );

		var (bounced, ang) = Gen3ParticleMovement.Bounce( new Vector3( 4f, 0f, -10f ), angularVelocity: 2f, Vector3.UnitZ, friction: 0.25f, elasticity: 0.4f );
		Assert.Equal( 3f, bounced.X, 5 );
		Assert.Equal( 0f, bounced.Y, 5 );
		Assert.Equal( 4f, bounced.Z, 5 );
		Assert.Equal( 1.5f, ang, 5 );
	}

	[Fact]
	public void ReachCollisionPriorityUsesDistanceOffscreenAndCountdownWeights()
	{
		var dt = 1f / 30f;
		var nearOnScreen = Gen3ParticleMovement.CollisionPriority( 1f, distance: 2f, viewDot: 1f, viewDotThreshold: 0.5f, countdown: dt * 0.5f, dt, 1f, 0f, 2f, 10f );
		var midOnScreen = Gen3ParticleMovement.CollisionPriority( 1f, distance: 6f, viewDot: 1f, viewDotThreshold: 0.5f, countdown: 0f, dt, 0.5f, 0f, 2f, 10f );
		var offScreen = Gen3ParticleMovement.CollisionPriority( 1f, distance: 2f, viewDot: 0f, viewDotThreshold: 0.5f, countdown: 0f, dt, 1f, 0f, 2f, 10f );

		Assert.Equal( 10f, nearOnScreen, 5 );
		Assert.Equal( 0.25f, midOnScreen, 5 );
		Assert.Equal( 0f, offScreen, 5 );
	}
}
