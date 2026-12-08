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
		var found = 0;
		for ( var z = 0; z < nz; z++ )
		for ( var y = 0; y < ny; y++ )
		for ( var x = 0; x < nx; x++ )
		{
			var p = min + new System.Numerics.Vector3( x + 0.5f, y + 0.5f, z + 0.5f ) * cell;
			if ( sampler.Sample( p, size.Z + 1 ) is not { } sample )
				continue;
			var c = sample.ToProbe().Coefficients;
			var faces = new Vector3[6];
			for ( var f = 0; f < 6; f++ )
			{
				var e = LightmapSample.IrradianceToward( c, Axes[f] );
				faces[f] = new Vector3( MathF.Max( e.X, 0 ), MathF.Max( e.Y, 0 ), MathF.Max( e.Z, 0 ) ) * scale;
			}
			probes[(z * ny + y) * nx + x] = faces;
			found++;
		}
		if ( found == 0 )
			return;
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
