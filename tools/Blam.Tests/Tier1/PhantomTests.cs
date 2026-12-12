using System.Numerics;
using Xunit;

namespace Blam.Tests.Tier1;

public sealed class PhantomTests
{
	[Fact]
	public void FromTagDecodesHalo3HighFlagsAndCratesBit()
	{
		var raw = (1u << 2) | (1u << 6) | (1u << 15) | (1u << 25) | (1u << 30) | (1u << 31);
		float[] floats = [0, 0, 0, 0, 25, 25, 30, 10, 0, 0];

		var h3 = PhantomType.FromTag( raw, halo3: true, "out", "", floats );
		Assert.True( (h3.Flags & PhantomFlags.NegatesGravity) != 0 );
		Assert.True( (h3.Flags & PhantomFlags.IgnoresVehicles) != 0 );
		Assert.True( (h3.Flags & PhantomFlags.IgnoresCrates) != 0 );
		Assert.True( (h3.Flags & PhantomFlags.DisableLinearDamping) != 0 );
		Assert.True( (h3.Flags & PhantomFlags.LatchingDisabled) != 0 );
		Assert.True( (h3.Flags & PhantomFlags.MirroredAxis) != 0 );

		// Halo 2 puts IgnoresCrates on bit 16 and doesn't use H3 bits 30/31.
		var h2 = PhantomType.FromTag( (1u << 16) | (1u << 25) | (1u << 30) | (1u << 31), halo3: false, "up", "", floats );
		Assert.True( (h2.Flags & PhantomFlags.IgnoresCrates) != 0 );
		Assert.True( (h2.Flags & PhantomFlags.DisableLinearDamping) != 0 );
		Assert.False( (h2.Flags & PhantomFlags.LatchingDisabled) != 0 );
		Assert.False( (h2.Flags & PhantomFlags.MirroredAxis) != 0 );
	}

	[Fact]
	public void DirectionAcceleratesAndBrakesOverspeedStages()
	{
		// Matches Guardian's multi-stage man cannon: stage 2/3 have lower DirectionMaxVelocity than stage 1's launch speed.
		var stage2 = new PhantomType( PhantomFlags.NegatesGravity | PhantomFlags.LatchingDisabled, "out2", "",
			0, 0, 0, 0, 0, 0, DirectionAcceleration: 5.4f, DirectionMaxVelocity: 5.4f, 0, 0 );

		const float dt = 1f / 60f;
		var vel = new Vector3( 11.2f, 0, 0 );
		var dv = stage2.Accelerate( Vector3.Zero, Vector3.UnitX, Vector3.Zero, vel, dt );

		// Must actively brake toward 5.4 wu/s at rate 5.4 wu/s^2, not ignore overspeed.
		Assert.InRange( dv.X, -(5.4f * dt) - 1e-4f, -(5.4f * dt) + 1e-4f );
		Assert.Equal( 0f, dv.Y, 4 );
		Assert.Equal( 0f, dv.Z, 4 );
	}

	[Fact]
	public void AxisPullsOntoBeamWithoutSlingshotAndDampsTransverseSpeed()
	{
		// Matches Narrows / Waterfall man cannon stage 1: strong axis acceleration (60 wu/s^2, max 60 wu/s) with Hooke's law 0.
		var cannon = new PhantomType( PhantomFlags.LatchingDisabled, "out", "",
			0, 0, 0, 0, AxisAcceleration: 60f, AxisMaxVelocity: 60f, DirectionAcceleration: 30f, DirectionMaxVelocity: 15f, 0, 0 );

		const float dt = 1f / 60f;
		var pos = new Vector3( 0.25f, 0f, 0f );
		var vel = new Vector3( 0f, 2f, 0f ); // initial sideways + off-axis offset while beam points along +Z
		var maxX = 0f;

		for ( var i = 0; i < 60; i++ )
		{
			vel += cannon.Accelerate( Vector3.Zero, Vector3.UnitZ, pos, vel, dt );
			pos += vel * dt;
			maxX = MathF.Max( maxX, MathF.Abs( pos.X ) );
		}

		// Converges smoothly onto the beam axis (X ~= 0, Y velocity damped to 0) and reaches 15 wu/s along +Z.
		Assert.True( maxX <= 0.30f, $"Off-axis overshoot {maxX}" );
		Assert.InRange( MathF.Abs( pos.X ), 0f, 0.02f );
		Assert.InRange( MathF.Abs( vel.X ), 0f, 0.2f );
		Assert.InRange( MathF.Abs( vel.Y ), 0f, 0.05f );
		Assert.InRange( vel.Z, 14.5f, 15.05f );
	}

	[Fact]
	public void MirroredAxisFlipsDirectionAcrossMarkerPlane()
	{
		// Matches Snowbound / Epitaph shield doors (bit 31 MirroredAxis).
		var shield = new PhantomType( PhantomFlags.MirroredAxis, "out", "",
			0, 0, 0, 0, 0, 0, DirectionAcceleration: 400f, DirectionMaxVelocity: 3f, 0, 0 );

		const float dt = 1f / 60f;
		var dvFront = shield.Accelerate( Vector3.Zero, Vector3.UnitX, new Vector3( 0.1f, 0, 0 ), Vector3.Zero, dt );
		var dvBack = shield.Accelerate( Vector3.Zero, Vector3.UnitX, new Vector3( -0.1f, 0, 0 ), Vector3.Zero, dt );

		Assert.True( dvFront.X > 0f );
		Assert.True( dvBack.X < 0f );
	}

	[Fact]
	public void UseAccelerationAsForceScalesByMass()
	{
		var forceType = new PhantomType( PhantomFlags.UseAccelerationAsForce | PhantomFlags.NegatesGravity, "ball", "",
			0, 0, CenterAcceleration: 1000f, CenterMaxVelocity: 10f, 0, 0, 0, 0, 0, 0 );

		const float dt = 1f / 60f;
		var dvLight = forceType.Accelerate( Vector3.Zero, Vector3.UnitZ, new Vector3( 5f, 0, 0 ), Vector3.Zero, dt, mass: 10f );
		var dvHeavy = forceType.Accelerate( Vector3.Zero, Vector3.UnitZ, new Vector3( 5f, 0, 0 ), Vector3.Zero, dt, mass: 100f );

		Assert.True( MathF.Abs( dvLight.X ) > MathF.Abs( dvHeavy.X ) * 5f );
	}
}
