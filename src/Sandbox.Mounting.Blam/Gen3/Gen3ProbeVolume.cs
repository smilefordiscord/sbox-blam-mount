using System.Threading;
using Blam.Gen3;

namespace Sandbox.Mounting.Blam.Gen3;

// Lights what isn't drawn by halo3_shader (a game's own objects, s&box's primitives) with the map's baked light: an s&box light probe volume over the lightmapped BSPs (LightProbeGrid), each probe what Halo 3 lights an object with there (the lightmap under it, its dominant light included, LightmapSampler.ToProbe); Reach's vMF object light, its analytic light and bounce included.
static class Gen3ProbeVolume
{
	public const string ObjectName = "halo3 light probes";

	// Probe spacing (world units) and the most probes along each axis.
	const float Spacing = 0.5f;
	const int MaxCells = 160;
	const int MaxLayers = 64;

	// Samples and packs the map's light probe volume off the main thread for ScenarioSceneLoader to upload.
	public static LightProbeGrid.Prepared Prepare( Gen3Mount host, CacheFile cache, CancellationToken cancel, uint? bspMask = null )
	{
		if ( host is null || cache is null || LightmapSampler.For( cache ) is not { BspCount: > 0 } sampler )
			return null;

		var extents = sampler.ExtentsFor( bspMask ).ToList();
		if ( extents.Count == 0 )
			return null;

		// Halo's lit colour x is c * 2^stops / white point before its tone curve (halo3_shader's H3FinishColor); s&box's is albedo * light, so the light goes in at that scale.
		var scale = MathF.Pow( 2, host.Materials.CameraExposure( cache ) ) / 1.4938016f;

		var min = new System.Numerics.Vector3( float.MaxValue );
		var max = new System.Numerics.Vector3( float.MinValue );
		foreach ( var (a, b) in extents )
		{
			min = System.Numerics.Vector3.Min( min, a );
			max = System.Numerics.Vector3.Max( max, b );
		}

		var maxDrop = max.Z - min.Z + 1;
		using var threadScratch = new ThreadLocal<ColumnScratch>( static () => new ColumnScratch() );
		return LightProbeGrid.PrepareColumns( min, max, Halo3Mount.WorldScale, Spacing, MaxCells, MaxLayers, ( cx, cy, minZ, cellZ, nz, cell, columnFaces, columnFloors, columnFilled ) =>
		{
			host.ThrowIfClosed();
			SampleColumn( sampler, cx, cy, minZ, cellZ, nz, cell, maxDrop, scale, threadScratch.Value, columnFaces, columnFloors, columnFilled );
		}, cancel );
	}

	// Per hit: the 9 L2 coefficients of its probe, or for Reach's vMF light the 6 faces' irradiance (both average linearly over a cell's sub-samples).
	sealed class HitCache
	{
		public readonly List<LightmapSample> Hits = new();
		public System.Numerics.Vector3[] Coeffs = [];
		public byte[] Computed = [];

		public void Reset()
		{
			var count = Hits.Count;
			if ( count == 0 )
				return;
			if ( Coeffs.Length < count * 9 )
				Coeffs = new System.Numerics.Vector3[count * 9];
			if ( Computed.Length < count )
				Computed = new byte[count];
			Array.Clear( Computed, 0, count );
		}

		public ReadOnlySpan<System.Numerics.Vector3> CoeffsOf( int index )
		{
			var offset = index * 9;
			if ( Computed[index] == 0 )
			{
				var hit = Hits[index];
				if ( hit.Vmf )
				{
					for ( var f = 0; f < 6; f++ )
						Coeffs[offset + f] = hit.IrradianceToward( LightProbeGrid.Axes[f] );
					Coeffs[offset + 6] = Coeffs[offset + 7] = Coeffs[offset + 8] = System.Numerics.Vector3.Zero;
				}
				else
					hit.WriteProbeCoefficients( Coeffs.AsSpan( offset, 9 ) );
				Computed[index] = 1;
			}
			return Coeffs.AsSpan( offset, 9 );
		}
	}

	sealed class ColumnScratch
	{
		public readonly HitCache Centre = new();
		public readonly HitCache[] Corners = [new(), new(), new(), new()];
	}

	// The lightmap's light over each Z layer of a cell column (2 x 2 sub-cell samples, those on the centre's floor): each vertical line is intersected and decoded once per (x, y) column instead of once per Z layer.
	static void SampleColumn( LightmapSampler sampler, float cx, float cy, float minZ, float cellZ, int nz, System.Numerics.Vector3 cell, float maxDrop, float scale, ColumnScratch scratch, Span<Vector3> columnFaces, Span<float> columnFloors, Span<byte> columnFilled )
	{
		sampler.SampleColumn( cx, cy, scratch.Centre.Hits );
		var centreCount = scratch.Centre.Hits.Count;
		if ( centreCount == 0 )
			return;
		scratch.Centre.Reset();

		var dx = 0.25f * cell.X;
		var dy = 0.25f * cell.Y;
		for ( var k = 0; k < 4; k++ )
		{
			var atX = cx + ((k & 1) == 0 ? -dx : dx);
			var atY = cy + ((k & 2) == 0 ? -dy : dy);
			sampler.SampleColumn( atX, atY, scratch.Corners[k].Hits );
			scratch.Corners[k].Reset();
		}

		var ci = 0;
		Span<int> ki = stackalloc int[4];
		Span<int> hk = stackalloc int[4];
		Span<System.Numerics.Vector3> sum = stackalloc System.Numerics.Vector3[9];
		Span<Vector3> lastFaces = stackalloc Vector3[6];
		var hasLast = false;
		int lastCi = -1, lastH0 = -1, lastH1 = -1, lastH2 = -1, lastH3 = -1;

		var centreHits = scratch.Centre.Hits;
		for ( var z = nz - 1; z >= 0; z-- )
		{
			var pz = minZ + (z + 0.5f) * cellZ;
			while ( ci < centreCount && pz - centreHits[ci].Position.Z < -0.05f )
				ci++;
			if ( ci >= centreCount )
				break;
			var centreFloor = centreHits[ci].Position.Z;
			if ( pz - centreFloor > maxDrop )
				continue;

			for ( var k = 0; k < 4; k++ )
			{
				var cornerHits = scratch.Corners[k].Hits;
				var cornerCount = cornerHits.Count;
				var idx = ki[k];
				while ( idx < cornerCount && pz - cornerHits[idx].Position.Z < -0.05f )
					idx++;
				ki[k] = idx;
				hk[k] = idx < cornerCount && pz - cornerHits[idx].Position.Z <= maxDrop && LightProbeGrid.OnSameFloor( cornerHits[idx].Position.Z, centreFloor ) ? idx : -1;
			}

			var dst = z * 6;
			if ( hasLast && ci == lastCi && hk[0] == lastH0 && hk[1] == lastH1 && hk[2] == lastH2 && hk[3] == lastH3 )
			{
				for ( var f = 0; f < 6; f++ )
					columnFaces[dst + f] = lastFaces[f];
				columnFloors[z] = centreFloor;
				columnFilled[z] = 1;
				continue;
			}

			sum.Clear();
			var n = 0;
			for ( var k = 0; k < 4; k++ )
			{
				if ( hk[k] < 0 )
					continue;
				var c = scratch.Corners[k].CoeffsOf( hk[k] );
				for ( var j = 0; j < 9; j++ )
					sum[j] += c[j];
				n++;
			}

			if ( n > 0 )
			{
				for ( var j = 0; j < 9; j++ )
					sum[j] /= n;
			}
			var coeffs = n == 0 ? scratch.Centre.CoeffsOf( ci ) : (ReadOnlySpan<System.Numerics.Vector3>)sum;

			for ( var f = 0; f < 6; f++ )
			{
				var e = sampler.IsVmf ? coeffs[f] : LightmapSample.IrradianceToward( coeffs, LightProbeGrid.Axes[f] );
				var face = new Vector3( MathF.Max( e.X, 0 ), MathF.Max( e.Y, 0 ), MathF.Max( e.Z, 0 ) ) * scale;
				lastFaces[f] = face;
				columnFaces[dst + f] = face;
			}

			columnFloors[z] = centreFloor;
			columnFilled[z] = 1;
			lastCi = ci;
			lastH0 = hk[0];
			lastH1 = hk[1];
			lastH2 = hk[2];
			lastH3 = hk[3];
			hasLast = true;
		}
	}
}
