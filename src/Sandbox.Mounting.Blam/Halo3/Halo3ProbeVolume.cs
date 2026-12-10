using System.Threading;
using Blam.Halo3;

namespace Sandbox.Mounting.Blam.Halo3;

// Lights what isn't drawn by halo3_shader (a game's own objects, s&box's primitives) with the map's baked light: an s&box light probe volume over the lightmapped BSPs (LightProbeGrid), each probe what Halo 3 lights an object with there (the lightmap under it, its dominant light included, LightmapSampler.ToProbe).
static class Halo3ProbeVolume
{
	public const string ObjectName = "halo3 light probes";

	// Probe spacing (world units) and the most probes along each axis.
	const float Spacing = 0.5f;
	const int MaxCells = 160;
	const int MaxLayers = 64;

	// Samples and packs the map's light probe volume off the main thread for ScenarioSceneLoader to upload.
	public static LightProbeGrid.Prepared Prepare( Halo3Mount host, CacheFile cache, CancellationToken cancel )
	{
		if ( host is null || cache is null || LightmapSampler.For( cache ) is not { BspCount: > 0 } sampler )
			return null;

		// Halo's lit colour x is c * 2^stops / white point before its tone curve (halo3_shader's H3FinishColor); s&box's is albedo * light, so the light goes in at that scale.
		var scale = MathF.Pow( 2, Halo3Materials.CameraExposure( cache ) ) / 1.4938016f;

		var min = new System.Numerics.Vector3( float.MaxValue );
		var max = new System.Numerics.Vector3( float.MinValue );
		foreach ( var (a, b) in sampler.Extents )
		{
			min = System.Numerics.Vector3.Min( min, a );
			max = System.Numerics.Vector3.Max( max, b );
		}

		return LightProbeGrid.Prepare( min, max, Halo3Mount.WorldScale, Spacing, MaxCells, MaxLayers, ( p, cell ) =>
		{
			host.ThrowIfClosed();
			if ( SampleCell( sampler, p, cell, max.Z - min.Z + 1 ) is not var (c, floor) )
				return null;
			var faces = new Vector3[6];
			for ( var f = 0; f < 6; f++ )
			{
				var e = LightmapSample.IrradianceToward( c, LightProbeGrid.Axes[f] );
				faces[f] = new Vector3( MathF.Max( e.X, 0 ), MathF.Max( e.Y, 0 ), MathF.Max( e.Z, 0 ) ) * scale;
			}
			return new LightProbeGrid.Probe( faces, floor );
		}, cancel );
	}

	// The lightmap's light over a cell rather than at its centre (2 x 2 samples, those on the centre's floor): a point sample can land on a lit edge's few texels and give its whole column their light.
	static (System.Numerics.Vector3[] Coefficients, float Floor)? SampleCell( LightmapSampler sampler, System.Numerics.Vector3 p, System.Numerics.Vector3 cell, float maxDrop )
	{
		if ( sampler.Sample( p, maxDrop ) is not { } centre )
			return null;
		var sum = new System.Numerics.Vector3[9];
		var n = 0;
		for ( var k = 0; k < 4; k++ )
		{
			var at = p + new System.Numerics.Vector3( (k & 1) == 0 ? -0.25f : 0.25f, (k & 2) == 0 ? -0.25f : 0.25f, 0 ) * cell;
			if ( sampler.Sample( at, maxDrop ) is not { } sample || !LightProbeGrid.OnSameFloor( sample.Position.Z, centre.Position.Z ) )
				continue;
			var c = sample.ToProbe().Coefficients;
			for ( var j = 0; j < 9; j++ )
				sum[j] += c[j];
			n++;
		}
		if ( n == 0 )
			return (centre.ToProbe().Coefficients.ToArray(), centre.Position.Z);
		for ( var j = 0; j < 9; j++ )
			sum[j] /= n;
		return (sum, centre.Position.Z);
	}
}
