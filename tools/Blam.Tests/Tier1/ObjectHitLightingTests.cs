using System.Numerics;
using Blam.Gen3;
using Blam.Gen3.Tags;
using Xunit;

namespace Blam.Tests.Tier1;

// An object resting on another takes that object's light (ObjectHitLighting), on synthetic probes and volume samples.
public sealed class ObjectHitLightingTests
{
	static Vector3[] Coefficients( float scale ) =>
		Enumerable.Range( 0, 9 ).Select( k => new Vector3( 0.1f * (k + 1), 0.05f * (k + 1), 0.02f * (k + 1) ) * scale ).ToArray();

	[Fact]
	public void OcclusionIsTheWeightedFirstTransferTerm()
	{
		// One sample: its term times 2 sqrt(pi), whatever the distance.
		Assert.Equal( 0.2f * 3.545f, ObjectHitLighting.Occlusion( [(Vector3.Zero, 0.2f)], new Vector3( 0.5f, 0, 0 ) )!.Value, 5 );

		// Two samples weighted by exp(-5 d): halfway between them is their mean.
		(Vector3, float)[] two = [(new Vector3( -0.5f, 0, 0 ), 0.05f), (new Vector3( 0.5f, 0, 0 ), 0.25f)];
		Assert.Equal( 0.15f * 3.545f, ObjectHitLighting.Occlusion( two, Vector3.Zero )!.Value, 1e-4f );

		// Nearer one sample its term weighs more.
		var w0 = MathF.Exp( -5 * 0.2f );
		var w1 = MathF.Exp( -5 * 0.8f );
		Assert.Equal( (w0 * 0.05f + w1 * 0.25f) / (w0 + w1) * 3.545f, ObjectHitLighting.Occlusion( two, new Vector3( -0.3f, 0, 0 ) )!.Value, 1e-4f );

		// A sample 1 wu or more away doesn't count.
		Assert.Equal( 0.05f * 3.545f, ObjectHitLighting.Occlusion( two, new Vector3( -0.6f, 0, 0 ) )!.Value, 1e-4f );
	}

	[Fact]
	public void OcclusionIsClampedAndDropsFarHits()
	{
		Assert.Equal( 0.1f, ObjectHitLighting.Occlusion( [(Vector3.Zero, 0.001f)], Vector3.Zero ) );
		Assert.Equal( 1f, ObjectHitLighting.Occlusion( [(Vector3.Zero, 0.9f)], Vector3.Zero ) );
		Assert.Null( ObjectHitLighting.Occlusion( [(Vector3.Zero, 0.5f)], new Vector3( 1.01f, 0, 0 ) ) );
		Assert.NotNull( ObjectHitLighting.Occlusion( [(Vector3.Zero, 0.5f)], new Vector3( 0.99f, 0, 0 ) ) );
		Assert.Null( ObjectHitLighting.Occlusion( [], Vector3.Zero ) );
	}

	[Fact]
	public void Halo3TakesTheHitObjectsProbe()
	{
		var hit = new LightProbe( Vector3.Normalize( new Vector3( 1, 2, 3 ) ), new Vector3( 2, 1.5f, 1 ), Coefficients( 1 ) );
		Assert.Same( hit, ObjectHitLighting.Probe( hit, null, false, null ) );

		var scaled = ObjectHitLighting.Probe( hit, 0.5f, false, null );
		for ( var k = 0; k < 9; k++ )
			Assert.Equal( hit.Coefficients[k] * 0.5f, scaled.Coefficients[k] );
		var refit = LightProbe.FromCoefficients( Coefficients( 0.5f ) );
		Assert.Equal( refit.DominantDirection, scaled.DominantDirection );
		Assert.Equal( refit.DominantIntensity, scaled.DominantIntensity );
		Assert.Equal( 0.1f, hit.Coefficients[0].X, 6 );
	}

	[Fact]
	public void ReachScalesLobeAmbientAndVisibilityAndTakesSkyZerosSun()
	{
		Vector3[] c = [new( 0, 0, 1 ), new( 1, 0.8f, 0.6f ), new( 0.2f, 0.2f, 0.3f ), new( 0.9f, 0.7f, 0.1f ), new( 0, 0, -1 ), new( 0.3f, 0.3f, 0.3f ), Vector3.Zero, Vector3.Zero, Vector3.Zero];
		var hit = new LightProbe( new Vector3( 0, 1, 0 ), new Vector3( 5, 5, 5 ), c );
		var sky = new LightProbe( Vector3.Normalize( new Vector3( 1, 0, 1 ) ), new Vector3( 3, 2, 1 ), [] );

		var copied = ObjectHitLighting.Probe( hit, null, true, sky );
		Assert.Equal( c, copied.Coefficients );
		Assert.Equal( sky.DominantDirection, copied.DominantDirection );
		Assert.Equal( sky.DominantIntensity, copied.DominantIntensity );

		var scaled = ObjectHitLighting.Probe( hit, 0.25f, true, sky );
		Assert.Equal( c[0], scaled.Coefficients[0] );
		Assert.Equal( c[1] * 0.25f, scaled.Coefficients[1] );
		Assert.Equal( c[2] * 0.25f, scaled.Coefficients[2] );
		Assert.Equal( new Vector3( 0.9f * 0.25f, 0.7f, 0.1f ), scaled.Coefficients[3] );
		Assert.Equal( Vector3.Zero, scaled.Coefficients[4] );
		Assert.Equal( Vector3.Zero, scaled.Coefficients[5] );

		// The hit object's own probe is left as it was.
		Assert.Equal( new Vector3( 1, 0.8f, 0.6f ), hit.Coefficients[1] );

		var noSky = ObjectHitLighting.Probe( hit, null, true, null );
		Assert.Equal( Vector3.Zero, noSky.DominantIntensity );
	}
}
