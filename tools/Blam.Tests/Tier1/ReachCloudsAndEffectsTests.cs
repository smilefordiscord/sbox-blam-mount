using System;
using System.Numerics;
using Blam.Gen3.Tags;
using Xunit;

namespace Blam.Tests.Tier1;

public sealed class ReachCloudsAndEffectsTests
{
	[Fact]
	public void SkyCloudsProjectionMatchesSunRayAndScrollDirection()
	{
		var clouds = new SkyClouds( 600f, 6f, 0f, null );
		var sun = Vector3.Normalize( new Vector3( 0.5f, -0.25f, 0.8f ) );
		var (row0, row1) = clouds.Projection( sun, 10f );

		Assert.Equal( 1f / 600f, row0.X, 6 );
		Assert.Equal( 0f, row0.Y, 6 );
		Assert.Equal( -(sun.X / sun.Z) / 600f, row0.Z, 6 );
		Assert.Equal( 60f / 600f, row0.W, 5 );

		Assert.Equal( 0f, row1.X, 6 );
		Assert.Equal( 1f / 600f, row1.Y, 6 );
		Assert.Equal( -(sun.Y / sun.Z) / 600f, row1.Z, 6 );
		Assert.Equal( 0f, row1.W, 5 );

		// A point displaced along the sun ray projects to the exact same UV on z = 0.
		var basePt = new Vector4( 120f, -45f, 30f, 1f );
		var shifted = new Vector4( basePt.X + sun.X * 50f, basePt.Y + sun.Y * 50f, basePt.Z + sun.Z * 50f, 1f );
		Assert.Equal( Vector4.Dot( basePt, row0 ), Vector4.Dot( shifted, row0 ), 1e-5f );
		Assert.Equal( Vector4.Dot( basePt, row1 ), Vector4.Dot( shifted, row1 ), 1e-5f );
	}

	[Fact]
	public void SkyCloudsProjectionClampsSmallScaleAndRotatesDirection()
	{
		var clouds = new SkyClouds( 0.25f, 4f, 90f, null );
		var (row0, row1) = clouds.Projection( Vector3.UnitZ, 2f );
		Assert.Equal( 1f, row0.X, 6 );
		Assert.Equal( 0f, row0.W, 5 );
		Assert.Equal( 8f, row1.W, 5 );
	}

	[Fact]
	public void WaterRippleCurvesMatchReachEasingFunctions()
	{
		Assert.Equal( 0.25f, WaterRippleTag.EvaluateCurve( 0, 0.25f ), 5 );
		Assert.Equal( 0.5f, WaterRippleTag.EvaluateCurve( 1, 0.25f ), 5 );
		Assert.Equal( MathF.Sqrt( 0.5f ), WaterRippleTag.EvaluateCurve( 2, 0.25f ), 5 );
		Assert.Equal( 0.0625f, WaterRippleTag.EvaluateCurve( 3, 0.25f ), 5 );
		Assert.Equal( 0.00390625f, WaterRippleTag.EvaluateCurve( 4, 0.25f ), 5 );
		Assert.Equal( 0f, WaterRippleTag.EvaluateCurve( 5, 0.25f ), 5 );
		Assert.Equal( 1f, WaterRippleTag.EvaluateCurve( 6, 0.25f ), 5 );
		Assert.Equal( 0f, WaterRippleTag.EvaluateCurve( 99, 0.25f ), 5 );
	}
}
