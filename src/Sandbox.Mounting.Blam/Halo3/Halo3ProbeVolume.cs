using System.Runtime.InteropServices;
using Blam.Halo3;

namespace Sandbox.Mounting.Blam.Halo3;

// Lights what isn't drawn by halo3_shader (a game's own objects, s&box's primitives) with the map's baked light: an s&box light probe volume over the lightmapped BSPs, each probe what Halo 3 lights an object with there (the lightmap under it, its dominant light included, LightmapSampler.ToProbe).
static class Halo3ProbeVolume
{
	const string ObjectName = "halo3 light probes";

	// Probe spacing (world units) and the most probes along each axis.
	const float Spacing = 0.5f;
	const int MaxCells = 160;
	const int MaxLayers = 64;

	// Adds the volume to a live scene (once, from Halo3ObjectLighting.ApplyOnce).
	public static void Build( Scene scene, CacheFile cache, LightmapSampler sampler )
	{
		if ( scene is null || sampler is null || sampler.BspCount == 0 )
			return;

		// Halo's lit colour x is c * 2^stops / white point before its tone curve (halo3_shader's H3FinishColor); s&box's is albedo * light, so the light goes in at that scale.
		var scale = MathF.Pow( 2, Halo3Materials.CameraExposure( cache ) ) / 1.4938016f;

		var min = new System.Numerics.Vector3( float.MaxValue );
		var max = new System.Numerics.Vector3( float.MinValue );
		foreach ( var (a, b) in sampler.Extents )
		{
			min = System.Numerics.Vector3.Min( min, a );
			max = System.Numerics.Vector3.Max( max, b );
		}
		var size = max - min;
		if ( size.X <= 0 || size.Y <= 0 || size.Z <= 0 )
			return;
		int Cells( float extent, int most ) => Math.Clamp( (int)MathF.Ceiling( extent / Spacing ), 1, most );
		var (nx, ny, nz) = (Cells( size.X, MaxCells ), Cells( size.Y, MaxCells ), Cells( size.Z, MaxLayers ));
		var cell = new System.Numerics.Vector3( size.X / nx, size.Y / ny, size.Z / nz );

		var watch = System.Diagnostics.Stopwatch.StartNew();
		var count = nx * ny * nz;
		var probes = new Vector3[count][];
		var floors = new float[count];
		var found = 0;
		System.Threading.Tasks.Parallel.For( 0, nz, z =>
		{
			for ( var y = 0; y < ny; y++ )
			for ( var x = 0; x < nx; x++ )
			{
				var p = min + new System.Numerics.Vector3( x + 0.5f, y + 0.5f, z + 0.5f ) * cell;
				if ( SampleCell( sampler, p, cell, size.Z + 1 ) is not var (c, floor) )
					continue;
				var faces = new Vector3[6];
				for ( var f = 0; f < 6; f++ )
				{
					var e = LightmapSample.IrradianceToward( c, Axes[f] );
					faces[f] = new Vector3( MathF.Max( e.X, 0 ), MathF.Max( e.Y, 0 ), MathF.Max( e.Z, 0 ) ) * scale;
				}
				var i = (z * ny + y) * nx + x;
				probes[i] = faces;
				floors[i] = floor;
				System.Threading.Interlocked.Increment( ref found );
			}
		} );
		if ( found == 0 )
			return;
		Blur( probes, floors, nx, ny, nz, 1 );
		Blur( probes, floors, nx, ny, nz, nx );
		Fill( probes, nx, ny, nz );

		// Six faces stacked along z (+X, +Y, +Z, -X, -Y, -Z), as sbox/light_probe_volume.slangh reads them.
		var irradiance = new Half[count * 6 * 4];
		for ( var f = 0; f < 6; f++ )
		for ( var i = 0; i < count; i++ )
		{
			var v = probes[i]?[f] ?? Vector3.Zero;
			var at = (f * count + i) * 4;
			(irradiance[at], irradiance[at + 1], irradiance[at + 2], irradiance[at + 3]) = ((Half)v.x, (Half)v.y, (Half)v.z, (Half)1);
		}
		var texture = Texture.CreateVolume( nx, ny, nz * 6, ImageFormat.RGBA16161616F ).WithData( MemoryMarshal.AsBytes( irradiance.AsSpan() ).ToArray() ).Finish();

		// No baked lights: every index empty, every scale nothing.
		var indices = new byte[count * 4];
		Array.Fill( indices, (byte)255 );
		var indicesTexture = Texture.CreateVolume( nx, ny, nz, ImageFormat.RGBA8888 ).WithData( indices ).Finish();
		var scalarsTexture = Texture.CreateVolume( nx, ny, nz, ImageFormat.RGBA16161616F ).WithData( new byte[count * 8] ).Finish();

		var go = new GameObject( scene, true, ObjectName );
		go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.Hidden;
		var volume = go.AddComponent<LightProbeVolume>( false );
		volume.Bounds = new BBox( (Vector3)min * Halo3Mount.WorldScale, (Vector3)max * Halo3Mount.WorldScale );
		volume.Texture = texture;
		volume.IndicesTexture = indicesTexture;
		volume.ScalarsTexture = scalarsTexture;
		volume.Enabled = true;
		Halo3Mount.Current?.Logger.Info( $"{cache.Name}: light probe volume {nx}x{ny}x{nz}, {found} of {count} probes sampled, {watch.ElapsedMilliseconds} ms" );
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
			if ( sampler.Sample( at, maxDrop ) is not { } sample || MathF.Abs( sample.Position.Z - centre.Position.Z ) > SameFloor )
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

	// Floors within this (world units) of each other are one floor.
	const float SameFloor = 0.25f;

	// Cells either side a probe's light is averaged over along one axis (stride 1 = x, nx = y), probes over the same floor only: Halo lights an object with one sample, at its centre, so the light shouldn't change faster across an object than across a body's width (a downlight's pool hard against a wall lit a box's near edge as if the light were beside it).
	const int BlurCells = 2;

	static void Blur( Vector3[][] probes, float[] floors, int nx, int ny, int nz, int stride )
	{
		var source = (Vector3[][])probes.Clone();
		var length = stride == 1 ? nx : ny;
		for ( var i = 0; i < probes.Length; i++ )
		{
			if ( source[i] is null )
				continue;
			var along = stride == 1 ? i % nx : i / nx % ny;
			var sum = new Vector3[6];
			var n = 0;
			for ( var d = -BlurCells; d <= BlurCells; d++ )
			{
				var at = along + d;
				if ( at < 0 || at >= length || source[i + d * stride] is not { } q || MathF.Abs( floors[i + d * stride] - floors[i] ) > SameFloor )
					continue;
				for ( var f = 0; f < 6; f++ )
					sum[f] += q[f];
				n++;
			}
			for ( var f = 0; f < 6; f++ )
				sum[f] /= n;
			probes[i] = sum;
		}
	}

	static readonly System.Numerics.Vector3[] Axes = [System.Numerics.Vector3.UnitX, System.Numerics.Vector3.UnitY, System.Numerics.Vector3.UnitZ, -System.Numerics.Vector3.UnitX, -System.Numerics.Vector3.UnitY, -System.Numerics.Vector3.UnitZ];

	// Probes with no lightmap under them take their sampled neighbours' mean, spreading outward until every one has light.
	static void Fill( Vector3[][] probes, int nx, int ny, int nz )
	{
		for ( var pass = 0; pass < nx + ny + nz; pass++ )
		{
			var filled = new List<(int, Vector3[])>();
			for ( var z = 0; z < nz; z++ )
			for ( var y = 0; y < ny; y++ )
			for ( var x = 0; x < nx; x++ )
			{
				var i = (z * ny + y) * nx + x;
				if ( probes[i] is not null )
					continue;
				var sum = new Vector3[6];
				var n = 0;
				void Take( int xx, int yy, int zz )
				{
					if ( xx < 0 || yy < 0 || zz < 0 || xx >= nx || yy >= ny || zz >= nz || probes[(zz * ny + yy) * nx + xx] is not { } q )
						return;
					for ( var f = 0; f < 6; f++ )
						sum[f] += q[f];
					n++;
				}
				Take( x - 1, y, z ); Take( x + 1, y, z ); Take( x, y - 1, z ); Take( x, y + 1, z ); Take( x, y, z - 1 ); Take( x, y, z + 1 );
				if ( n == 0 )
					continue;
				for ( var f = 0; f < 6; f++ )
					sum[f] /= n;
				filled.Add( (i, sum) );
			}
			if ( filled.Count == 0 )
				return;
			foreach ( var (i, faces) in filled )
				probes[i] = faces;
		}
	}
}
