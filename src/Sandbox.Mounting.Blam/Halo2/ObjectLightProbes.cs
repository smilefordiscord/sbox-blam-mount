using System.Threading;
using Blam.Halo2;
using Blam.Halo2.Tags;

namespace Sandbox.Mounting.Blam.Halo2;

// Lights what Halo 2's shaders don't draw (a game's own models, such as Sandbox's view models, and s&box's primitives) with the map's baked light: a light probe volume (LightProbeGrid), each probe the light Halo 2 gives a biped standing there (ObjectLight from the lightmap under it).
// Without it a Halo 2 map has no light for them at all (no sun or ambient light; the level's light is in its lightmaps), and they drew nearly black.
static class ObjectLightProbes
{
	public const string ObjectName = "halo2 light probes";

	// Probe spacing (world units) and the most probes along each axis.
	const float Spacing = 0.5f;
	const int MaxCells = 160;
	const int MaxLayers = 64;

	// Samples and packs the map's light probe volume off the main thread for ScenarioSceneLoader to upload.
	public static LightProbeGrid.Prepared Prepare( Halo2Mount host, CacheFile cache, string map, CancellationToken cancel )
	{
		if ( host is null || cache is null || MovingObjectLights.LevelOf( host, cache, map ) is not { } level )
			return null;
		if ( level.Sampler.Bounds is not { } bounds )
			return null;

		var element = level.Lighting?.For( ObjectType.Biped );
		using var threadScratch = new ThreadLocal<ColumnScratch>( static () => new ColumnScratch() );
		return LightProbeGrid.PrepareColumns( bounds.Min, bounds.Max, Halo2Mount.WorldScale, Spacing, MaxCells, MaxLayers, ( cx, cy, minZ, cellZ, nz, cell, columnFaces, columnFloors, columnFilled ) =>
		{
			host.ThrowIfClosed();
			SampleColumn( level.Sampler, element, cx, cy, minZ, cellZ, nz, cell, threadScratch.Value, columnFaces, columnFloors, columnFilled );
		}, cancel );
	}

	sealed class HitCache
	{
		public readonly List<ObjectLightingSampler.ColumnHit> Hits = new();
		public Vector3[] Faces = [];
		public byte[] Computed = [];

		public void Reset()
		{
			var count = Hits.Count;
			if ( count == 0 )
				return;
			if ( Faces.Length < count * 6 )
				Faces = new Vector3[count * 6];
			if ( Computed.Length < count )
				Computed = new byte[count];
			Array.Clear( Computed, 0, count );
		}

		public ReadOnlySpan<Vector3> FacesOf( int index, GlobalLightingElement element )
		{
			var offset = index * 6;
			if ( Computed[index] == 0 )
			{
				ComputeFaces( Faces.AsSpan( offset, 6 ), ObjectLight.Evaluate( element, Hits[index].Sample.Value ) );
				Computed[index] = 1;
			}
			return Faces.AsSpan( offset, 6 );
		}
	}

	sealed class ColumnScratch
	{
		public readonly HitCache Centre = new();
		public readonly HitCache[] Corners = [new(), new(), new(), new()];
	}

	// The light over each Z layer of a cell column (2 x 2 sub-cell samples, those on the centre's floor), as Halo3ProbeVolume's: each vertical line is intersected and sampled once per (x, y) column.
	static void SampleColumn( ObjectLightingSampler sampler, GlobalLightingElement element, float cx, float cy, float minZ, float cellZ, int nz, System.Numerics.Vector3 cell, ColumnScratch scratch, Span<Vector3> columnFaces, Span<float> columnFloors, Span<byte> columnFilled )
	{
		sampler.SampleColumn( cx, cy, scratch.Centre.Hits );
		var centreHits = scratch.Centre.Hits;
		var centreCount = centreHits.Count;
		var anyLit = false;
		for ( var i = 0; i < centreCount; i++ )
		{
			if ( centreHits[i].Sample.HasValue )
			{
				anyLit = true;
				break;
			}
		}
		if ( !anyLit )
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
		Span<Vector3> lastFaces = stackalloc Vector3[6];
		var hasLast = false;
		int lastCi = -1, lastH0 = -1, lastH1 = -1, lastH2 = -1, lastH3 = -1;

		for ( var z = nz - 1; z >= 0; z-- )
		{
			var originZ = minZ + (z + 0.5f) * cellZ + 0.01f;
			while ( ci < centreCount && centreHits[ci].Floor > originZ )
				ci++;
			if ( ci >= centreCount )
				break;
			var centreHit = centreHits[ci];
			if ( originZ - centreHit.Floor > 10f || !centreHit.Sample.HasValue )
				continue;

			var centreFloor = centreHit.Floor;
			for ( var k = 0; k < 4; k++ )
			{
				var cornerHits = scratch.Corners[k].Hits;
				var cornerCount = cornerHits.Count;
				var idx = ki[k];
				while ( idx < cornerCount && cornerHits[idx].Floor > originZ )
					idx++;
				ki[k] = idx;
				hk[k] = idx < cornerCount && originZ - cornerHits[idx].Floor <= 10f && cornerHits[idx].Sample.HasValue && LightProbeGrid.OnSameFloor( cornerHits[idx].Floor, centreFloor ) ? idx : -1;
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

			Vector3 s0 = default, s1 = default, s2 = default, s3 = default, s4 = default, s5 = default;
			var n = 0;
			for ( var k = 0; k < 4; k++ )
			{
				if ( hk[k] < 0 )
					continue;
				var cf = scratch.Corners[k].FacesOf( hk[k], element );
				s0 += cf[0]; s1 += cf[1]; s2 += cf[2]; s3 += cf[3]; s4 += cf[4]; s5 += cf[5];
				n++;
			}

			if ( n == 0 )
			{
				var cf = scratch.Centre.FacesOf( ci, element );
				s0 = cf[0]; s1 = cf[1]; s2 = cf[2]; s3 = cf[3]; s4 = cf[4]; s5 = cf[5];
				n = 1;
			}

			lastFaces[0] = s0 / n;
			lastFaces[1] = s1 / n;
			lastFaces[2] = s2 / n;
			lastFaces[3] = s3 / n;
			lastFaces[4] = s4 / n;
			lastFaces[5] = s5 / n;
			for ( var f = 0; f < 6; f++ )
				columnFaces[dst + f] = lastFaces[f];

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

	// Evaluates a light's six faces: the light halo2_opaque gives a flat surface facing each way (its ObjectLight), doubled and clamped as the shader's colour (min( 2 albedo light, 1 )), taken to linear for s&box's albedo x light.
	static void ComputeFaces( Span<Vector3> faces, ObjectLight light )
	{
		for ( var f = 0; f < 6; f++ )
		{
			var n = LightProbeGrid.Axes[f];
			var lit = Saturate( Saturate( System.Numerics.Vector3.Dot( n, light.ToDirect ) ) * light.Direct + Saturate( System.Numerics.Vector3.Dot( n, light.ToIndirect ) ) * light.Indirect )
				+ Saturate( light.Ambient );
			faces[f] = new Vector3( ToLinear( 2 * lit.X ), ToLinear( 2 * lit.Y ), ToLinear( 2 * lit.Z ) );
		}
	}

	static float Saturate( float v ) => Math.Clamp( v, 0, 1 );

	static System.Numerics.Vector3 Saturate( System.Numerics.Vector3 v ) => System.Numerics.Vector3.Clamp( v, System.Numerics.Vector3.Zero, System.Numerics.Vector3.One );

	static float ToLinear( float gamma )
	{
		gamma = Saturate( gamma );
		return gamma <= 0.04045f ? gamma / 12.92f : MathF.Pow( (gamma + 0.055f) / 1.055f, 2.4f );
	}
}
