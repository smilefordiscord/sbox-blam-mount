using System.Numerics;
using Blam.Gen3;
using Blam.Gen3.Tags;
using Xunit;

namespace Blam.Tests.Tier1;

public sealed class SoftCeilingAndFogBlendTests
{
	static SoftCeilingTriangle MakeWall( Vector3 normal, float distance, Vector3 v0, Vector3 v1, Vector3 v2, SoftCeilingFlags flags = SoftCeilingFlags.None, string name = "wall" )
	{
		normal = Vector3.Normalize( normal );
		var center = (v0 + v1 + v2) / 3f;
		var radius = MathF.Max( Vector3.Distance( center, v0 ), MathF.Max( Vector3.Distance( center, v1 ), Vector3.Distance( center, v2 ) ) );
		return new SoftCeilingTriangle( name, flags, normal, distance, center, radius, v0, v1, v2 );
	}

	[Fact]
	public void AccelerationCeilingPushesPenetratingBipedBackWithDamping()
	{
		// Barrier at x = 0 with normal +X (playable side x > 0, forbidden side x < 0).
		var wall = MakeWall( Vector3.UnitX, 0f, new Vector3( 0, -5, -5 ), new Vector3( 0, 5, -5 ), new Vector3( 0, 0, 5 ) );
		var reachParams = new SoftCeilingParameters( 45f, 10f, 2f, 4f, 20f, 13f, 1f );
		var ceilings = new SoftCeilings( reachParams, [wall], [] );

		// Playable side (+0.5) must not push.
		Assert.False( ceilings.EvaluateAcceleration( new Vector3( 0.5f, 0, 0 ), new Vector3( 0.5f, 0, 0 ), Vector3.Zero, 1f / 30f, isBiped: true, wasInside: false, out _, out _ ) );

		// Penetrating 0.5 wu behind the plane (-0.5) with low tangential velocity (below minTangentVel = 4).
		var dt = 1f / 30f;
		var vel = new Vector3( -2f, 2f, 0f );
		Assert.True( ceilings.EvaluateAcceleration( new Vector3( -0.5f, 0, 0 ), new Vector3( -0.4f, 0, 0 ), vel, dt, isBiped: true, wasInside: false, out var newVel, out var pushNormal ) );
		Assert.Equal( 1f, pushNormal.X, 4 );
		// Pushed X = (-2 + dt * 45 * 0.5) * (1 - dt * 10); Y below minTangentVel=4 has 0 tangent damping.
		var expectedX = (-2f + dt * 45f * 0.5f) * (1f - dt * 10f);
		Assert.Equal( expectedX, newVel.X, 4 );
		Assert.Equal( 2f, newVel.Y, 4 );

		// Above minTangentVel=4, tangential damping applies.
		var fastTan = new Vector3( 0f, 6f, 0f );
		Assert.True( ceilings.EvaluateAcceleration( new Vector3( -0.5f, 0, 0 ), new Vector3( -0.5f, 0, 0 ), fastTan, dt, isBiped: true, wasInside: false, out var newFast, out _ ) );
		Assert.Equal( 6f * (1f - dt * 2f), newFast.Y, 4 );
	}

	[Fact]
	public void AccelerationCeilingRespectsIgnoreFlagsAndVehicleParameters()
	{
		var vehicleOnly = MakeWall( Vector3.UnitX, 0f, new Vector3( 0, -5, -5 ), new Vector3( 0, 5, -5 ), new Vector3( 0, 0, 5 ), SoftCeilingFlags.IgnoreBipeds );
		var ceilings = new SoftCeilings( SoftCeilingParameters.Halo3Defaults, [vehicleOnly], [] );

		var dt = 1f / 30f;
		// Ignored for bipeds, active for vehicles with Halo 3 vehicle constants (accel=20, normDamp=4, tanDamp=1).
		Assert.False( ceilings.EvaluateAcceleration( new Vector3( -0.5f, 0, 0 ), new Vector3( -0.5f, 0, 0 ), Vector3.Zero, dt, isBiped: true, wasInside: false, out _, out _ ) );
		Assert.True( ceilings.EvaluateAcceleration( new Vector3( -0.5f, 0, 0 ), new Vector3( -0.5f, 0, 0 ), new Vector3( 0, 5f, 0 ), dt, isBiped: false, wasInside: false, out var newVel, out _ ) );
		Assert.Equal( (dt * 20f * 0.5f) * (1f - dt * 4f), newVel.X, 4 );
		Assert.Equal( 5f * (1f - dt * 1f), newVel.Y, 4 );
	}

	[Fact]
	public void AccelerationCeilingResolvesTwoPlaneCornerCrease()
	{
		var wallX = MakeWall( Vector3.UnitX, 0f, new Vector3( 0, -5, -5 ), new Vector3( 0, 5, -5 ), new Vector3( 0, 0, 5 ) );
		var wallY = MakeWall( Vector3.UnitY, 0f, new Vector3( -5, 0, -5 ), new Vector3( 5, 0, -5 ), new Vector3( 0, 0, 5 ) );
		var ceilings = new SoftCeilings( SoftCeilingParameters.Halo3Defaults, [wallX, wallY], [] );

		Assert.True( ceilings.EvaluateAcceleration( new Vector3( -0.4f, -0.4f, 0 ), new Vector3( -0.4f, -0.4f, 0 ), Vector3.Zero, 1f / 30f, isBiped: true, wasInside: false, out _, out var pushNormal ) );
		Assert.True( pushNormal.X > 0.65f && pushNormal.Y > 0.65f );
	}

	[Fact]
	public void SlipSurfaceDetectsWithinThresholdAndSlidesDownhill()
	{
		// Downward-facing slip triangle (common on Reach maps) should still detect and flip normal upward.
		var slipTri = MakeWall( new Vector3( 0, 0, -1f ), 0f, new Vector3( -2, -2, 0 ), new Vector3( 2, -2, 0 ), new Vector3( 0, 2, 0 ) );
		var ceilings = new SoftCeilings( SoftCeilingParameters.Halo3Defaults, [], [slipTri] );

		Assert.True( ceilings.TryEvaluateSlip( new Vector3( 0, 0, 0.15f ), out var normal ) );
		Assert.True( normal.Z > 0.99f );
		Assert.False( ceilings.TryEvaluateSlip( new Vector3( 0, 0, 0.25f ), out _ ) );

		// On a 45-degree slope leaning toward +X, uphill (-X) velocity is stripped and downhill (+X) velocity increases.
		var slopeNormal = Vector3.Normalize( new Vector3( 1f, 0f, 1f ) );
		var gravity = new Vector3( 0f, 0f, -800f );
		var slid = SoftCeilings.ComputeSlipVelocity( new Vector3( -100f, 0f, 100f ), slopeNormal, gravity, 0.05f );
		Assert.True( slid.X > 0f );
		Assert.True( slid.Z < 0f );
	}

	[Fact]
	public void AtmosphereDumplingInterpolatesBetweenInnerAndOuterPolygons()
	{
		var inner = new[] { new Vector2( -1, -1 ), new Vector2( 1, -1 ), new Vector2( 1, 1 ), new Vector2( -1, 1 ) };
		var outer = new[] { new Vector2( -3, -3 ), new Vector2( 3, -3 ), new Vector2( 3, 3 ), new Vector2( -3, 3 ) };
		var dumpling = new AtmosphereDumpling( inner, outer, minZ: -5f, maxZ: 5f, Vector3.Zero, sphereRadiusSquared: 100f, fogIndex: 2 );

		Assert.Equal( 1f, dumpling.Evaluate( new Vector3( 0, 0, 0 ) ), 4 );
		Assert.Equal( 0.5f, dumpling.Evaluate( new Vector3( 2, 0, 0 ) ), 4 );
		Assert.Equal( 0f, dumpling.Evaluate( new Vector3( 4, 0, 0 ) ), 4 );
		Assert.Equal( 0f, dumpling.Evaluate( new Vector3( 0, 0, 6 ) ), 4 );
	}

	[Fact]
	public void ReachFogBlendWeightsByLayerThicknessAndFadesCleanlyToZeroThickness()
	{
		var outdoor = new AtmosphereFogTag(
			DistanceBias: -10f,
			DepthFadeFactor: 0.2f,
			Sky: new FogLayer( 0f, 100f, 0.4f, 500f, new Vector3( 0.2f, 0.4f, 0.8f ) ),
			Ground: new FogLayer( -20f, 40f, 1.0f, 100f, new Vector3( 0.5f, 0.5f, 0.5f ) ),
			LightDirection: new Vector3( 0, 0, 1 ),
			LightColor: new Vector3( 2, 1, 0.5f ),
			LightIntensity: 1f,
			LightAngularFalloff: 10f,
			LightDepthFalloff: 2f,
			LightDepthBias: 0.1f );
		// Indoor clear fog (zero thickness and intensity, as on Reach m50).
		var indoor = new AtmosphereFogTag(
			DistanceBias: 0f,
			DepthFadeFactor: 0f,
			Sky: new FogLayer( 0f, 0f, 0f, 0f, Vector3.Zero ),
			Ground: new FogLayer( 0f, 0f, 0f, 0f, Vector3.Zero ),
			LightDirection: Vector3.Zero,
			LightColor: Vector3.Zero,
			LightIntensity: 0f,
			LightAngularFalloff: 0f,
			LightDepthFalloff: 0f,
			LightDepthBias: 0f );

		var blended = FogBlending.BlendReachFog( [outdoor, indoor], [0.5f, 0.5f] );
		Assert.Equal( -5f, blended.DistanceBias, 4 );
		Assert.Equal( 0.2f, blended.Sky.Thickness, 4 );
		// Color stays outdoor's color instead of darkening toward black when blending with a 0-thickness layer.
		Assert.Equal( 0.2f, blended.Sky.Color.X, 4 );
		Assert.Equal( 0.8f, blended.Sky.Color.Z, 4 );
		Assert.Equal( 100f, blended.Sky.Height, 4 );
		Assert.Equal( 0.5f, blended.Ground.Thickness, 4 );
		Assert.Equal( 0.5f, blended.LightIntensity, 4 );
		Assert.Equal( 2f, blended.LightColor.X, 4 );
	}

	[Fact]
	public void PortalGraphAndWeightSmootherBlendHalo3ClustersSmoothly()
	{
		var c0 = new AtmosphereCluster( 0, 0, new Vector3( -10, -10, -10 ), new Vector3( 0, 10, 10 ), 0, -1 );
		var c1 = new AtmosphereCluster( 0, 1, new Vector3( 0, -10, -10 ), new Vector3( 10, 10, 10 ), 1, -1 );
		var portal = new[] { new Vector3( 0, -2, -2 ), new Vector3( 0, 2, -2 ), new Vector3( 0, 2, 2 ), new Vector3( 0, -2, 2 ) };
		var graph = new ClusterPortalGraph( [c0, c1], [(0, 0, 1, portal)] );
		var blend = new SkyAtmosphereBlend( MaxDistance: 10f, MinDistance: 2f, Falloff: 1f );

		var weights = new float[2];
		// At x = -6 in c0, distance to portal (x=0) is 6 -> c1 weight = (10-6)/(10-2) = 0.5; c0 weight = 1 -> normalized (2/3, 1/3).
		Assert.True( graph.ComputeWeights( c0, new Vector3( -6, 0, 0 ), blend, c => c.Atmosphere, weights ) );
		Assert.Equal( 2f / 3f, weights[0], 3 );
		Assert.Equal( 1f / 3f, weights[1], 3 );

		// Smoother snaps on initial sample, then smoothly ramps toward new target over time.
		var smoother = new FogWeightSmoother();
		var init = smoother.Step( [1f, 0f], 0.016f, 0.5f );
		Assert.Equal( 1f, init[0], 4 );
		var mid = smoother.Step( [0f, 1f], 0.5f, 0.5f );
		Assert.InRange( mid[1], 0.55f, 0.70f );
		Assert.Equal( 1f, mid[0] + mid[1], 4 );
		for ( var i = 0; i < 60; i++ )
			mid = smoother.Step( [0f, 1f], 0.1f, 0.5f );
		Assert.Equal( 1f, mid[1], 4 );
	}
}
