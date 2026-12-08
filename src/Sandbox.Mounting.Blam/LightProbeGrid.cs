using System.Runtime.InteropServices;

namespace Sandbox.Mounting.Blam;

// An s&box light probe volume over a level, each probe the light a game lights an object with there: what lights things the Halo shaders don't draw (a game's own models, s&box's primitives).
static class LightProbeGrid
{
	// A probe's light on its six faces (+X, +Y, +Z, -X, -Y, -Z) as s&box takes it (colour = albedo x light), and the height of the floor it was sampled from.
	public readonly record struct Probe( Vector3[] Faces, float Floor );

	// Floors within this (game world units) of each other are one floor.
	const float SameFloor = 0.25f;

	// Cells either side a probe's light is averaged over along x and y, probes over the same floor only: Halo lights an object with one sample, at its centre, so the light shouldn't change faster across an object than across a body's width (a downlight's pool hard against a wall lit a box's near edge as if the light were beside it).
	const int BlurCells = 2;

	public static readonly System.Numerics.Vector3[] Axes = [System.Numerics.Vector3.UnitX, System.Numerics.Vector3.UnitY, System.Numerics.Vector3.UnitZ, -System.Numerics.Vector3.UnitX, -System.Numerics.Vector3.UnitY, -System.Numerics.Vector3.UnitZ];

	// Samples a probe at every cell's centre over min..max (game world units, at most maxCells along x and y, maxLayers along z) and adds the volume to the scene as a hidden, unsaved object; null if nothing was sampled.
	public static GameObject Build( Scene scene, string name, System.Numerics.Vector3 min, System.Numerics.Vector3 max, float worldScale, float spacing, int maxCells, int maxLayers, Func<System.Numerics.Vector3, System.Numerics.Vector3, Probe?> sample, Action<string> log )
	{
		var size = max - min;
		if ( scene is null || size.X <= 0 || size.Y <= 0 || size.Z <= 0 )
			return null;
		int Cells( float extent, int most ) => Math.Clamp( (int)MathF.Ceiling( extent / spacing ), 1, most );
		var (nx, ny, nz) = (Cells( size.X, maxCells ), Cells( size.Y, maxCells ), Cells( size.Z, maxLayers ));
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
				if ( sample( p, cell ) is not { } probe )
					continue;
				var i = (z * ny + y) * nx + x;
				probes[i] = probe.Faces;
				floors[i] = probe.Floor;
				System.Threading.Interlocked.Increment( ref found );
			}
		} );
		if ( found == 0 )
			return null;
		Blur( probes, floors, nx, ny, 1 );
		Blur( probes, floors, nx, ny, nx );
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

		var go = new GameObject( scene, true, name );
		go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.Hidden;
		var volume = go.AddComponent<LightProbeVolume>( false );
		volume.Bounds = new BBox( (Vector3)min * worldScale, (Vector3)max * worldScale );
		volume.Texture = texture;
		volume.IndicesTexture = indicesTexture;
		volume.ScalarsTexture = scalarsTexture;
		volume.Enabled = true;
		log?.Invoke( $"light probe volume {nx}x{ny}x{nz}, {found} of {count} probes sampled, {watch.ElapsedMilliseconds} ms" );
		return go;
	}

	// Whether two samples' floors are one floor.
	public static bool OnSameFloor( float a, float b ) => MathF.Abs( a - b ) <= SameFloor;

	// Averages each probe's light with its neighbours' along one axis (stride 1 = x, nx = y), over the same floor only.
	static void Blur( Vector3[][] probes, float[] floors, int nx, int ny, int stride )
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
