using System.Runtime.InteropServices;
using System.Threading;

namespace Sandbox.Mounting.Blam;

// An s&box light probe volume over a level, each probe the light a game lights an object with there: what lights things the Halo shaders don't draw (a game's own models, s&box's primitives).
static class LightProbeGrid
{
	// A probe's light on its six faces (+X, +Y, +Z, -X, -Y, -Z) as s&box takes it (colour = albedo x light), and the height of the floor it was sampled from.
	public readonly record struct Probe( Vector3[] Faces, float Floor );

	// Samples an entire vertical column of cells at (cx, cy) over z = 0..nz-1 (centre at minZ + (z + 0.5) * cellZ), writing 6 faces per filled layer into columnFaces (length nz * 6), its floor height into columnFloors (length nz) and 1 into columnFilled[z] (pre-cleared to 0).
	public delegate void ColumnSampler( float cx, float cy, float minZ, float cellZ, int nz, System.Numerics.Vector3 cell, Span<Vector3> columnFaces, Span<float> columnFloors, Span<byte> columnFilled );

	// CPU-side volume texture bytes prepared off the main thread, ready to upload into a LightProbeVolume.
	public sealed record Prepared( int Width, int Height, int Depth, int Found, BBox Bounds, byte[] Irradiance, byte[] Indices, byte[] Scalars, long ElapsedMilliseconds );

	// Floors within this (game world units) of each other are one floor.
	const float SameFloor = 0.25f;

	// Cells either side a probe's light is averaged over along x and y, probes over the same floor only: Halo lights an object with one sample, at its centre, so the light shouldn't change faster across an object than across a body's width (a downlight's pool hard against a wall lit a box's near edge as if the light were beside it).
	const int BlurCells = 2;

	public static readonly System.Numerics.Vector3[] Axes = [System.Numerics.Vector3.UnitX, System.Numerics.Vector3.UnitY, System.Numerics.Vector3.UnitZ, -System.Numerics.Vector3.UnitX, -System.Numerics.Vector3.UnitY, -System.Numerics.Vector3.UnitZ];

	static bool ComputeGrid( System.Numerics.Vector3 min, System.Numerics.Vector3 max, float spacing, int maxCells, int maxLayers, out int nx, out int ny, out int nz, out System.Numerics.Vector3 cell )
	{
		var size = max - min;
		if ( size.X <= 0 || size.Y <= 0 || size.Z <= 0 )
		{
			nx = ny = nz = 0;
			cell = default;
			return false;
		}
		int Cells( float extent, int most ) => Math.Clamp( (int)MathF.Ceiling( extent / spacing ), 1, most );
		nx = Cells( size.X, maxCells );
		ny = Cells( size.Y, maxCells );
		nz = Cells( size.Z, maxLayers );
		cell = new System.Numerics.Vector3( size.X / nx, size.Y / ny, size.Z / nz );
		return true;
	}

	// Samples, blurs, fills and packs the probe volume bytes off the main thread over min..max (game world units); null if nothing was sampled.
	public static Prepared Prepare( System.Numerics.Vector3 min, System.Numerics.Vector3 max, float worldScale, float spacing, int maxCells, int maxLayers, Func<System.Numerics.Vector3, System.Numerics.Vector3, Probe?> sample, CancellationToken cancel = default )
	{
		if ( !ComputeGrid( min, max, spacing, maxCells, maxLayers, out var nx, out var ny, out var nz, out var cell ) )
			return null;

		var watch = System.Diagnostics.Stopwatch.StartNew();
		var count = nx * ny * nz;
		var probes = new Vector3[count * 6];
		var filled = new byte[count];
		var floors = new float[count];
		var found = 0;
		System.Threading.Tasks.Parallel.For( 0, nz, new ParallelOptions { CancellationToken = cancel }, () => 0, ( z, _, localFound ) =>
		{
			var zBase = z * ny * nx;
			for ( var y = 0; y < ny; y++ )
			for ( var x = 0; x < nx; x++ )
			{
				cancel.ThrowIfCancellationRequested();
				var p = min + new System.Numerics.Vector3( x + 0.5f, y + 0.5f, z + 0.5f ) * cell;
				if ( sample( p, cell ) is not { } probe )
					continue;
				var i = zBase + y * nx + x;
				var dst = i * 6;
				for ( var f = 0; f < 6; f++ )
					probes[dst + f] = probe.Faces[f];
				floors[i] = probe.Floor;
				filled[i] = 2;
				localFound++;
			}
			return localFound;
		}, localFound => Interlocked.Add( ref found, localFound ) );
		return Finish( probes, filled, floors, nx, ny, nz, found, min, max, worldScale, watch, cancel );
	}

	// Samples each (x, y) column once across all Z layers (parallelized over y), blurs, fills and packs the probe volume bytes off the main thread; null if nothing was sampled.
	public static Prepared PrepareColumns( System.Numerics.Vector3 min, System.Numerics.Vector3 max, float worldScale, float spacing, int maxCells, int maxLayers, ColumnSampler sampleColumn, CancellationToken cancel = default )
	{
		if ( !ComputeGrid( min, max, spacing, maxCells, maxLayers, out var nx, out var ny, out var nz, out var cell ) )
			return null;

		var watch = System.Diagnostics.Stopwatch.StartNew();
		var count = nx * ny * nz;
		var probes = new Vector3[count * 6];
		var filled = new byte[count];
		var floors = new float[count];
		var strideZ = nx * ny;
		var found = 0;
		System.Threading.Tasks.Parallel.For( 0, ny, new ParallelOptions { CancellationToken = cancel },
			() => (Faces: new Vector3[nz * 6], Floors: new float[nz], Filled: new byte[nz], Found: 0),
			( y, _, local ) =>
			{
				var cy = min.Y + (y + 0.5f) * cell.Y;
				var rowBase = y * nx;
				var localFound = local.Found;
				for ( var x = 0; x < nx; x++ )
				{
					cancel.ThrowIfCancellationRequested();
					Array.Clear( local.Filled );
					var cx = min.X + (x + 0.5f) * cell.X;
					sampleColumn( cx, cy, min.Z, cell.Z, nz, cell, local.Faces, local.Floors, local.Filled );
					var xy = rowBase + x;
					for ( var z = 0; z < nz; z++ )
					{
						if ( local.Filled[z] == 0 )
							continue;
						var i = z * strideZ + xy;
						var src = z * 6;
						var dst = i * 6;
						probes[dst] = local.Faces[src];
						probes[dst + 1] = local.Faces[src + 1];
						probes[dst + 2] = local.Faces[src + 2];
						probes[dst + 3] = local.Faces[src + 3];
						probes[dst + 4] = local.Faces[src + 4];
						probes[dst + 5] = local.Faces[src + 5];
						floors[i] = local.Floors[z];
						filled[i] = 2;
						localFound++;
					}
				}
				return (local.Faces, local.Floors, local.Filled, localFound);
			},
			local => Interlocked.Add( ref found, local.Found ) );
		return Finish( probes, filled, floors, nx, ny, nz, found, min, max, worldScale, watch, cancel );
	}

	static Prepared Finish( Vector3[] probes, byte[] filled, float[] floors, int nx, int ny, int nz, int found, System.Numerics.Vector3 min, System.Numerics.Vector3 max, float worldScale, System.Diagnostics.Stopwatch watch, CancellationToken cancel )
	{
		if ( found == 0 )
			return null;
		var count = nx * ny * nz;
		var scratch = new Vector3[count * 6];
		BlurX( probes, scratch, filled, floors, nx, ny, nz, cancel );
		BlurY( scratch, probes, filled, floors, nx, ny, nz, cancel );
		Fill( probes, filled, nx, ny, nz, cancel );
		cancel.ThrowIfCancellationRequested();

		// Six faces stacked along z (+X, +Y, +Z, -X, -Y, -Z), as sbox/light_probe_volume.slangh reads them.
		var irradianceBytes = new byte[count * 6 * 4 * 2];
		var one = (Half)1;
		System.Threading.Tasks.Parallel.For( 0, 6, new ParallelOptions { CancellationToken = cancel }, f =>
		{
			var irradiance = MemoryMarshal.Cast<byte, Half>( irradianceBytes.AsSpan() );
			var faceBase = f * count;
			for ( var i = 0; i < count; i++ )
			{
				var v = probes[i * 6 + f];
				var at = (faceBase + i) * 4;
				irradiance[at] = (Half)v.x;
				irradiance[at + 1] = (Half)v.y;
				irradiance[at + 2] = (Half)v.z;
				irradiance[at + 3] = one;
			}
		} );

		// No baked lights: every index empty, every scale nothing.
		var indices = new byte[count * 4];
		Array.Fill( indices, (byte)255 );
		var scalars = new byte[count * 8];

		return new Prepared( nx, ny, nz, found, new BBox( (Vector3)min * worldScale, (Vector3)max * worldScale ), irradianceBytes, indices, scalars, watch.ElapsedMilliseconds );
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

	// Averages each probe's light with its neighbours' along X, over the same floor only.
	static void BlurX( Vector3[] source, Vector3[] dest, byte[] filled, float[] floors, int nx, int ny, int nz, CancellationToken cancel )
	{
		var strideZ = nx * ny;
		System.Threading.Tasks.Parallel.For( 0, nz, new ParallelOptions { CancellationToken = cancel }, z =>
		{
			var zBase = z * strideZ;
			for ( var y = 0; y < ny; y++ )
			{
				cancel.ThrowIfCancellationRequested();
				var row = zBase + y * nx;
				for ( var x = 0; x < nx; x++ )
				{
					var i = row + x;
					if ( filled[i] == 0 )
						continue;
					var floor = floors[i];
					Vector3 s0 = default, s1 = default, s2 = default, s3 = default, s4 = default, s5 = default;
					var n = 0;
					var x0 = Math.Max( 0, x - BlurCells );
					var x1 = Math.Min( nx - 1, x + BlurCells );
					for ( var xx = x0; xx <= x1; xx++ )
					{
						var j = row + xx;
						if ( filled[j] == 0 || !OnSameFloor( floors[j], floor ) )
							continue;
						var o = j * 6;
						s0 += source[o];
						s1 += source[o + 1];
						s2 += source[o + 2];
						s3 += source[o + 3];
						s4 += source[o + 4];
						s5 += source[o + 5];
						n++;
					}
					var dst = i * 6;
					dest[dst] = s0 / n;
					dest[dst + 1] = s1 / n;
					dest[dst + 2] = s2 / n;
					dest[dst + 3] = s3 / n;
					dest[dst + 4] = s4 / n;
					dest[dst + 5] = s5 / n;
				}
			}
		} );
	}

	// Averages each probe's light with its neighbours' along Y, over the same floor only.
	static void BlurY( Vector3[] source, Vector3[] dest, byte[] filled, float[] floors, int nx, int ny, int nz, CancellationToken cancel )
	{
		var strideZ = nx * ny;
		System.Threading.Tasks.Parallel.For( 0, nz, new ParallelOptions { CancellationToken = cancel }, z =>
		{
			var zBase = z * strideZ;
			for ( var y = 0; y < ny; y++ )
			{
				cancel.ThrowIfCancellationRequested();
				var y0 = Math.Max( 0, y - BlurCells );
				var y1 = Math.Min( ny - 1, y + BlurCells );
				var row = zBase + y * nx;
				for ( var x = 0; x < nx; x++ )
				{
					var i = row + x;
					if ( filled[i] == 0 )
						continue;
					var floor = floors[i];
					Vector3 s0 = default, s1 = default, s2 = default, s3 = default, s4 = default, s5 = default;
					var n = 0;
					for ( var yy = y0; yy <= y1; yy++ )
					{
						var j = zBase + yy * nx + x;
						if ( filled[j] == 0 || !OnSameFloor( floors[j], floor ) )
							continue;
						var o = j * 6;
						s0 += source[o];
						s1 += source[o + 1];
						s2 += source[o + 2];
						s3 += source[o + 3];
						s4 += source[o + 4];
						s5 += source[o + 5];
						n++;
					}
					var dst = i * 6;
					dest[dst] = s0 / n;
					dest[dst + 1] = s1 / n;
					dest[dst + 2] = s2 / n;
					dest[dst + 3] = s3 / n;
					dest[dst + 4] = s4 / n;
					dest[dst + 5] = s5 / n;
				}
			}
		} );
	}

	// Probes with nothing under them take their sampled neighbours' mean, spreading outward wave by wave (level-synchronous BFS) until every one has light.
	// state: 0 = empty, 1 = queued in frontier, 2 = filled.
	static void Fill( Vector3[] probes, byte[] state, int nx, int ny, int nz, CancellationToken cancel )
	{
		var strideZ = nx * ny;
		var frontier = new List<int>();
		var next = new List<int>();

		for ( var z = 0; z < nz; z++ )
		{
			cancel.ThrowIfCancellationRequested();
			var zBase = z * strideZ;
			for ( var y = 0; y < ny; y++ )
			{
				var row = zBase + y * nx;
				for ( var x = 0; x < nx; x++ )
				{
					var i = row + x;
					if ( state[i] != 2 )
						continue;
					if ( x > 0 && state[i - 1] == 0 ) { state[i - 1] = 1; frontier.Add( i - 1 ); }
					if ( x + 1 < nx && state[i + 1] == 0 ) { state[i + 1] = 1; frontier.Add( i + 1 ); }
					if ( y > 0 && state[i - nx] == 0 ) { state[i - nx] = 1; frontier.Add( i - nx ); }
					if ( y + 1 < ny && state[i + nx] == 0 ) { state[i + nx] = 1; frontier.Add( i + nx ); }
					if ( z > 0 && state[i - strideZ] == 0 ) { state[i - strideZ] = 1; frontier.Add( i - strideZ ); }
					if ( z + 1 < nz && state[i + strideZ] == 0 ) { state[i + strideZ] = 1; frontier.Add( i + strideZ ); }
				}
			}
		}

		while ( frontier.Count > 0 )
		{
			cancel.ThrowIfCancellationRequested();
			next.Clear();

			for ( var k = 0; k < frontier.Count; k++ )
			{
				var i = frontier[k];
				var z = i / strideZ;
				var rem = i - z * strideZ;
				var y = rem / nx;
				var x = rem - y * nx;

				Vector3 s0 = default, s1 = default, s2 = default, s3 = default, s4 = default, s5 = default;
				var n = 0;
				void Take( int j )
				{
					if ( state[j] != 2 )
						return;
					var o = j * 6;
					s0 += probes[o];
					s1 += probes[o + 1];
					s2 += probes[o + 2];
					s3 += probes[o + 3];
					s4 += probes[o + 4];
					s5 += probes[o + 5];
					n++;
				}
				if ( x > 0 ) Take( i - 1 );
				if ( x + 1 < nx ) Take( i + 1 );
				if ( y > 0 ) Take( i - nx );
				if ( y + 1 < ny ) Take( i + nx );
				if ( z > 0 ) Take( i - strideZ );
				if ( z + 1 < nz ) Take( i + strideZ );

				var dst = i * 6;
				probes[dst] = s0 / n;
				probes[dst + 1] = s1 / n;
				probes[dst + 2] = s2 / n;
				probes[dst + 3] = s3 / n;
				probes[dst + 4] = s4 / n;
				probes[dst + 5] = s5 / n;
			}

			for ( var k = 0; k < frontier.Count; k++ )
			{
				var i = frontier[k];
				state[i] = 2;
				var z = i / strideZ;
				var rem = i - z * strideZ;
				var y = rem / nx;
				var x = rem - y * nx;
				if ( x > 0 && state[i - 1] == 0 ) { state[i - 1] = 1; next.Add( i - 1 ); }
				if ( x + 1 < nx && state[i + 1] == 0 ) { state[i + 1] = 1; next.Add( i + 1 ); }
				if ( y > 0 && state[i - nx] == 0 ) { state[i - nx] = 1; next.Add( i - nx ); }
				if ( y + 1 < ny && state[i + nx] == 0 ) { state[i + nx] = 1; next.Add( i + nx ); }
				if ( z > 0 && state[i - strideZ] == 0 ) { state[i - strideZ] = 1; next.Add( i - strideZ ); }
				if ( z + 1 < nz && state[i + strideZ] == 0 ) { state[i + strideZ] = 1; next.Add( i + strideZ ); }
			}

			(frontier, next) = (next, frontier);
		}
	}
}
