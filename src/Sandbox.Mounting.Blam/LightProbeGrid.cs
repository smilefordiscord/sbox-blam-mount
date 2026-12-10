using System.Runtime.InteropServices;
using System.Threading;

namespace Sandbox.Mounting.Blam;

// An s&box light probe volume over a level, each probe the light a game lights an object with there: what lights things the Halo shaders don't draw (a game's own models, s&box's primitives).
static class LightProbeGrid
{
	// A probe's light on its six faces (+X, +Y, +Z, -X, -Y, -Z) as s&box takes it (colour = albedo x light), and the height of the floor it was sampled from.
	public readonly record struct Probe( Vector3[] Faces, float Floor );

	// CPU-side volume texture bytes prepared off the main thread, ready to upload into a LightProbeVolume.
	public sealed record Prepared( int Width, int Height, int Depth, int Found, BBox Bounds, byte[] Irradiance, byte[] Indices, byte[] Scalars, long ElapsedMilliseconds );

	// Floors within this (game world units) of each other are one floor.
	const float SameFloor = 0.25f;

	// Cells either side a probe's light is averaged over along x and y, probes over the same floor only: Halo lights an object with one sample, at its centre, so the light shouldn't change faster across an object than across a body's width (a downlight's pool hard against a wall lit a box's near edge as if the light were beside it).
	const int BlurCells = 2;

	public static readonly System.Numerics.Vector3[] Axes = [System.Numerics.Vector3.UnitX, System.Numerics.Vector3.UnitY, System.Numerics.Vector3.UnitZ, -System.Numerics.Vector3.UnitX, -System.Numerics.Vector3.UnitY, -System.Numerics.Vector3.UnitZ];

	// Samples, blurs, fills and packs the probe volume bytes off the main thread over min..max (game world units); null if nothing was sampled.
	public static Prepared Prepare( System.Numerics.Vector3 min, System.Numerics.Vector3 max, float worldScale, float spacing, int maxCells, int maxLayers, Func<System.Numerics.Vector3, System.Numerics.Vector3, Probe?> sample, CancellationToken cancel = default )
	{
		var size = max - min;
		if ( size.X <= 0 || size.Y <= 0 || size.Z <= 0 )
			return null;
		int Cells( float extent, int most ) => Math.Clamp( (int)MathF.Ceiling( extent / spacing ), 1, most );
		var (nx, ny, nz) = (Cells( size.X, maxCells ), Cells( size.Y, maxCells ), Cells( size.Z, maxLayers ));
		var cell = new System.Numerics.Vector3( size.X / nx, size.Y / ny, size.Z / nz );

		var watch = System.Diagnostics.Stopwatch.StartNew();
		var count = nx * ny * nz;
		var probes = new Vector3[count][];
		var floors = new float[count];
		var found = 0;
		System.Threading.Tasks.Parallel.For( 0, nz, new ParallelOptions { CancellationToken = cancel }, z =>
		{
			for ( var y = 0; y < ny; y++ )
			for ( var x = 0; x < nx; x++ )
			{
				cancel.ThrowIfCancellationRequested();
				var p = min + new System.Numerics.Vector3( x + 0.5f, y + 0.5f, z + 0.5f ) * cell;
				if ( sample( p, cell ) is not { } probe )
					continue;
				var i = (z * ny + y) * nx + x;
				probes[i] = probe.Faces;
				floors[i] = probe.Floor;
				Interlocked.Increment( ref found );
			}
		} );
		if ( found == 0 )
			return null;
		Blur( probes, floors, nx, ny, 1, cancel );
		Blur( probes, floors, nx, ny, nx, cancel );
		Fill( probes, nx, ny, nz, cancel );
		cancel.ThrowIfCancellationRequested();

		// Six faces stacked along z (+X, +Y, +Z, -X, -Y, -Z), as sbox/light_probe_volume.slangh reads them.
		var irradiance = new Half[count * 6 * 4];
		for ( var f = 0; f < 6; f++ )
		for ( var i = 0; i < count; i++ )
		{
			var v = probes[i]?[f] ?? Vector3.Zero;
			var at = (f * count + i) * 4;
			(irradiance[at], irradiance[at + 1], irradiance[at + 2], irradiance[at + 3]) = ((Half)v.x, (Half)v.y, (Half)v.z, (Half)1);
		}

		// No baked lights: every index empty, every scale nothing.
		var indices = new byte[count * 4];
		Array.Fill( indices, (byte)255 );
		var scalars = new byte[count * 8];

		return new Prepared( nx, ny, nz, found, new BBox( (Vector3)min * worldScale, (Vector3)max * worldScale ), MemoryMarshal.AsBytes( irradiance.AsSpan() ).ToArray(), indices, scalars, watch.ElapsedMilliseconds );
	}

	// Uploads prepared probe data into named volume textures on the main thread and adds the LightProbeVolume to the active build scene.
	public static Texture[] Upload( Prepared prepared, string name, string texturePrefix, Action<string> log )
	{
		if ( prepared is null )
			return null;

		var texture = Texture.CreateVolume( prepared.Width, prepared.Height, prepared.Depth * 6, ImageFormat.RGBA16161616F )
			.WithName( $"{texturePrefix}/irradiance" ).WithStaticUsage().WithData( prepared.Irradiance ).Finish();
		var indicesTexture = Texture.CreateVolume( prepared.Width, prepared.Height, prepared.Depth, ImageFormat.RGBA8888 )
			.WithName( $"{texturePrefix}/indices" ).WithStaticUsage().WithData( prepared.Indices ).Finish();
		var scalarsTexture = Texture.CreateVolume( prepared.Width, prepared.Height, prepared.Depth, ImageFormat.RGBA16161616F )
			.WithName( $"{texturePrefix}/scalars" ).WithStaticUsage().WithData( prepared.Scalars ).Finish();
		if ( texture is null || texture.IsError || indicesTexture is null || indicesTexture.IsError || scalarsTexture is null || scalarsTexture.IsError )
		{
			texture?.Dispose();
			indicesTexture?.Dispose();
			scalarsTexture?.Dispose();
			return null;
		}

		var go = new GameObject( true, name );
		var volume = go.AddComponent<LightProbeVolume>( false );
		volume.Bounds = prepared.Bounds;
		volume.Texture = texture;
		volume.IndicesTexture = indicesTexture;
		volume.ScalarsTexture = scalarsTexture;
		volume.Enabled = true;
		var count = prepared.Width * prepared.Height * prepared.Depth;
		log?.Invoke( $"light probe volume {prepared.Width}x{prepared.Height}x{prepared.Depth}, {prepared.Found} of {count} probes sampled, {prepared.ElapsedMilliseconds} ms" );
		return [texture, indicesTexture, scalarsTexture];
	}

	// Whether two samples' floors are one floor.
	public static bool OnSameFloor( float a, float b ) => MathF.Abs( a - b ) <= SameFloor;

	// Averages each probe's light with its neighbours' along one axis (stride 1 = x, nx = y), over the same floor only.
	static void Blur( Vector3[][] probes, float[] floors, int nx, int ny, int stride, CancellationToken cancel )
	{
		var source = (Vector3[][])probes.Clone();
		var length = stride == 1 ? nx : ny;
		for ( var i = 0; i < probes.Length; i++ )
		{
			if ( (i & 1023) == 0 )
				cancel.ThrowIfCancellationRequested();
			if ( source[i] is null )
				continue;
			var along = stride == 1 ? i % nx : i / nx % ny;
			var sum = new Vector3[6];
			var n = 0;
			for ( var d = -BlurCells; d <= BlurCells; d++ )
			{
				var at = along + d;
				if ( at < 0 || at >= length || source[i + d * stride] is not { } q || !OnSameFloor( floors[i + d * stride], floors[i] ) )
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

	// Probes with nothing under them take their sampled neighbours' mean, spreading outward until every one has light.
	static void Fill( Vector3[][] probes, int nx, int ny, int nz, CancellationToken cancel )
	{
		for ( var pass = 0; pass < nx + ny + nz; pass++ )
		{
			cancel.ThrowIfCancellationRequested();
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
