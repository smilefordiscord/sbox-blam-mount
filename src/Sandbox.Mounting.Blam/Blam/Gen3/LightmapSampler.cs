using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Blam.Gen3.Tags;

namespace Blam.Gen3;

// Inside the namespace so these win over s&box's global vector types when this compiles into the mount.
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;
using Vector4 = System.Numerics.Vector4;

// One point of a BSP's per-pixel lightmap: the L1 SH (c0..c3, RGB, Halo's order) and the dominant light intensity, decoded as halo3_shader decodes them (lighting.md §2).
// Reach (Vmf): the vMF bundle in ReachVmf's layout (C0 lobe direction, C1 lobe colour, C2 ambient, C3 analytic visibility, bandwidth, gel blend), Intensity and Sun the analytic light (zero for none).
// Normal and Albedo: the surface the sample was taken on, for the light it bounces back up (ToProbe).
public readonly record struct LightmapSample( Vector3 C0, Vector3 C1, Vector3 C2, Vector3 C3, Vector3 Intensity, Vector3 Position, int Bsp )
{
	public Vector3 Normal { get; init; } = Vector3.UnitZ;
	public Vector3 Albedo { get; init; } = new( 0.5f );
	public bool Vmf { get; init; }
	public Vector3 Sun { get; init; }

	static readonly Vector3 Luma = new( 0.212656f, 0.715158f, 0.072186f );

	// The dominant light's direction (toward the light): the luminance-weighted L1, as every probe stores it; Reach's analytic light.
	public Vector3 DominantDirection
	{
		get
		{
			if ( Vmf )
				return Sun;
			var d = new Vector3( -Vector3.Dot( C3, Luma ), -Vector3.Dot( C1, Luma ), Vector3.Dot( C2, Luma ) );
			var len = d.Length();
			return len > 1e-6f ? d / len : Vector3.UnitZ;
		}
	}

	// The light the surface under an object bounces back up at it, as Halo 3 adds it to a lightmap sample: the sample's irradiance at the surface normal over pi, times the surface's colour and 1.5, as a directional light from the surface (its SH projection scaled by 16 pi / 17).
	public const float GroundBounce = 1.5f;
	const float DirectionalScale = 2.956793f;

	// The L2 probe MCC lights a dynamic object with: this sample's L1, the dominant light's own L2 projection and the bounce off the surface; Reach's vMF probe with its bounce light (WriteVmfCoefficients).
	public LightProbe ToProbe()
	{
		var c = new Vector3[9];
		WriteProbeCoefficients( c, out var d );
		return new LightProbe( d, Intensity, c );
	}

	// Writes the 9 L2 probe coefficients (ToProbe().Coefficients) directly into c without allocating.
	public void WriteProbeCoefficients( Span<Vector3> c ) => WriteProbeCoefficients( c, out _ );

	void WriteProbeCoefficients( Span<Vector3> c, out Vector3 d )
	{
		if ( Vmf )
		{
			WriteVmfCoefficients( c );
			d = Sun;
			return;
		}
		d = DominantDirection;
		var i = Intensity;
		c[0] = C0;
		c[1] = C1;
		c[2] = C2;
		c[3] = C3;
		// Halo's convention flips the terms odd in x or y (lighting.md §4.1: c1 ~ -y, c3 ~ -x).
		c[4] = 1.092548f * d.X * d.Y * i;
		c[5] = -1.092548f * d.Y * d.Z * i;
		c[6] = 0.315392f * (3 * d.Z * d.Z - 1) * i;
		c[7] = -1.092548f * d.X * d.Z * i;
		c[8] = 0.546274f * (d.X * d.X - d.Y * d.Y) * i;

		var n = Normal;
		var bounce = Vector3.Max( Irradiance( c, n ), Vector3.Zero ) * Albedo * GroundBounce * DirectionalScale;
		var bn = -n;
		c[0] += bounce * 0.282095f;
		c[1] += bounce * (-0.488603f * bn.Y);
		c[2] += bounce * (0.488603f * bn.Z);
		c[3] += bounce * (-0.488603f * bn.X);
		c[4] += bounce * (1.092548f * bn.X * bn.Y);
		c[5] += bounce * (-1.092548f * bn.Y * bn.Z);
		c[6] += bounce * (0.315392f * (3 * bn.Z * bn.Z - 1));
		c[7] += bounce * (-1.092548f * bn.X * bn.Z);
		c[8] += bounce * (0.546274f * (bn.X * bn.X - bn.Y * bn.Y));
	}

	// Reach's probe for an object lit from this sample, as its object lighting builds it: the bundle, and a bounce light up from the surface (toward -Normal) of the surface's colour times ReachVmf.BounceIntensity times the light the surface takes from the lobe and the analytic light (N.L each, the visibility once), over pi.
	void WriteVmfCoefficients( Span<Vector3> c )
	{
		c[0] = C0;
		c[1] = C1;
		c[2] = C2;
		c[3] = C3;
		var n = Normal;
		var ground = MathF.Max( Vector3.Dot( n, C0 ), 0 ) * C1 + MathF.Max( Vector3.Dot( n, Sun ), 0 ) * C3.X * Intensity;
		c[4] = -n;
		c[5] = Albedo * ReachVmf.BounceIntensity * ground / MathF.PI;
		c[6] = c[7] = c[8] = Vector3.Zero;
	}

	// Irradiance over pi toward n of the probe ToProbe makes, as halo3_shader's diffuse takes it (Reach: ReachVmf.IrradianceToward, the analytic light included).
	public Vector3 IrradianceToward( Vector3 n )
	{
		Span<Vector3> c = stackalloc Vector3[9];
		WriteProbeCoefficients( c, out var d );
		return Vmf ? ReachVmf.IrradianceToward( c, d, Intensity, n ) : Irradiance( c, n );
	}

	// Irradiance over pi toward n from L2 coefficients in Halo's convention, as halo3_shader's diffuse takes it.
	public static Vector3 IrradianceToward( Vector3[] c, Vector3 n ) => Irradiance( c.AsSpan(), n );

	// Irradiance over pi toward n from L2 coefficients in Halo's convention, span overload.
	public static Vector3 IrradianceToward( ReadOnlySpan<Vector3> c, Vector3 n ) => Irradiance( c, n );

	// Irradiance over pi in direction n from L2 coefficients in Halo's convention (Halo 3's SH evaluation: bands weighted 1, 2/3, 1/4).
	static Vector3 Irradiance( ReadOnlySpan<Vector3> c, Vector3 n )
	{
		float x = n.X, y = n.Y, z = n.Z;
		return c[0] * 0.282095f
			+ (c[2] * z - c[1] * y - c[3] * x) * 0.325735f
			+ (c[4] * (x * y) - c[5] * (y * z) - c[7] * (x * z)) * 0.273137f
			+ c[6] * ((3 * z * z - 1) * 0.078848f)
			+ c[8] * ((x * x - y * y) * 0.136568f);
	}
}

// Samples a scenario's per-pixel lightmaps on the CPU, for lighting objects that have no baked probe the way MCC lights them: from the lightmap under the object (lighting.md §4.3, "lightmap_pointsample").
// Every scene BSP's cluster meshes and per-pixel lit instances go in, binned by their XY footprint, so a ray straight down finds its surface quickly.
// Reach's vMF light (docs/reach/lighting-vmf.md §9): its per-vertex and probe lit surfaces go in too, as Reach's object lighting takes the nearest vertex's or the probe's light at the hit.
public sealed class LightmapSampler
{
	static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CacheFile, Lazy<LightmapSampler>> Cache = new();

	// A map's sampler (built once, kept with the cache file); null for a map without lightmaps.
	public static LightmapSampler For( CacheFile cache )
	{
		if ( cache is null || cache.Scenario is null )
			return null;
		var sampler = Cache.GetValue( cache, c => new Lazy<LightmapSampler>( () => new LightmapSampler( c ) ) ).Value;
		return sampler._bsps.Count == 0 ? null : sampler;
	}

	sealed class Atlas
	{
		public int Width, Height;
		public byte[][] Lightprobe = new byte[8][];
		public byte[][] Intensity = new byte[2][];
		public float[] Scales;
	}

	// Reach's lightmap: the BC5 direction map (HDR exponent, analytic visibility), the 3-slice BC3 intensity array and the compress constant.
	sealed class VmfAtlas
	{
		public int Width, Height;
		public byte[] Direction;
		public byte[][] Intensity = new byte[3][];
		public float Scale;
	}

	enum VmfKind { PerPixel, PerVertex, Probe }

	// How a Reach cluster or instance is lit: its kind, the probe of a probe lit instance and its analytic light (zero for none).
	sealed record VmfSurface( VmfKind Kind, LightProbe Probe, Vector3 SunDirection, Vector3 SunIntensity );

	sealed class Bsp
	{
		public int Index;
		public Atlas Atlas;
		public List<Vector3> Vertices = new();
		public List<Vector2> TexCoords = new();
		public List<Vector2> SurfaceUv = new();
		public List<int> Indices = new();
		public List<int> Materials = new();
		public IReadOnlyList<TagEntry> Shaders;
		// The XY bins as flat arrays (sorted cell keys, each key's start in CellTriangles), built once by Freeze from the binned pairs; a list per cell came to ~20M objects on forge_halo.
		public List<(long Key, int Triangle)> Binned = new();
		public long[] CellKeys = [];
		public int[] CellStarts = [0];
		public int[] CellTriangles = [];

		public void Freeze()
		{
			// Triangles were binned in order, so sorting by key then triangle keeps each cell's triangles in their original order.
			Binned.Sort();
			var keys = new List<long>();
			var starts = new List<int>();
			CellTriangles = new int[Binned.Count];
			for ( var i = 0; i < Binned.Count; i++ )
			{
				if ( keys.Count == 0 || keys[^1] != Binned[i].Key )
				{
					keys.Add( Binned[i].Key );
					starts.Add( i );
				}
				CellTriangles[i] = Binned[i].Triangle;
			}
			starts.Add( Binned.Count );
			CellKeys = keys.ToArray();
			CellStarts = starts.ToArray();
			Binned = null;
		}

		public ReadOnlySpan<int> TrianglesIn( (int X, int Y) cell )
		{
			var i = Array.BinarySearch( CellKeys, CellKey( cell.X, cell.Y ) );
			return i < 0 ? ReadOnlySpan<int>.Empty : CellTriangles.AsSpan( CellStarts[i], CellStarts[i + 1] - CellStarts[i] );
		}
		public Vector3 Min = new( float.MaxValue ), Max = new( float.MinValue );

		// Reach: the lightmap, each triangle's surface (index into Surfaces) and each vertex's per-vertex light.
		public VmfAtlas Vmf;
		public List<VmfSurface> Surfaces;
		public List<int> TriangleSurfaces;
		public List<VertexLighting> VertexLight;
	}

	// Cell size of the XY bins, world units.
	const float CellSize = 2;

	readonly List<Bsp> _bsps = new();

	public int BspCount => _bsps.Count;

	// Whether the map's light is Reach's vMF (samples are Vmf).
	public bool IsVmf { get; }

	// Each sampled BSP's box, world units.
	public IEnumerable<(Vector3 Min, Vector3 Max)> Extents => _bsps.Select( b => (b.Min, b.Max) );

	// Each sampled BSP's box for BSPs in bspMask (all sampled BSPs when null), world units.
	public IEnumerable<(Vector3 Min, Vector3 Max)> ExtentsFor( uint? bspMask ) =>
		bspMask is not { } mask ? Extents : _bsps.Where( b => b.Index < 32 && (mask & 1u << b.Index) != 0 ).Select( b => (b.Min, b.Max) );
	public int TriangleCount => _bsps.Sum( b => b.Indices.Count / 3 );

	LightmapSampler( CacheFile cache )
	{
		IsVmf = cache.Game.StaticLighting == Gen3StaticLighting.DualVmf;
		var vmf = IsVmf ? new VmfScene( cache ) : null;
		_objectHitSun = vmf?.AnalyticOf( ReachVmf.SkySunLight, default );
		foreach ( var reference in new ScenarioStructureBsps( cache ).SceneBsps )
		{
			if ( reference.Bsp is null || reference.Lightmap is null )
				continue;
			try
			{
				if ( (vmf is null ? Build( cache, reference ) : BuildVmf( reference, vmf )) is { } bsp )
				{
					bsp.Freeze();
					_bsps.Add( bsp );
				}
			}
			catch ( Exception )
			{
				// A BSP whose geometry or lightmap can't be read isn't sampled; objects on it keep their fallback light.
			}
		}
	}

	static Bsp Build( CacheFile cache, ScenarioStructureBsp reference )
	{
		var lightmapBsp = new LightmapBspTag( reference.Lightmap );
		var sh = new LightmapBspSh( reference.Lightmap );
		if ( ReadAtlas( sh ) is not { } atlas )
			return null;

		var geometry = lightmapBsp.Geometry();
		if ( !geometry.Load() )
			return null;

		var structure = new StructureBspTag( reference.Bsp );
		var bsp = new Bsp { Index = reference.Index, Atlas = atlas, Shaders = structure.Materials };

		foreach ( var cluster in structure.Clusters )
		{
			if ( cluster.Mesh < 0 || cluster.Mesh >= geometry.Meshes.Count )
				continue;
			var mesh = geometry.Meshes[cluster.Mesh];
			if ( geometry.Buffer( mesh.VertexBuffers[GeometryMesh.SlotLightmapTexCoord] ) is not { Format: 4 } uv )
				continue;
			Add( bsp, geometry, mesh, null, null, RenderGeometry.DecodeLightmapTexCoords( uv ) );
		}

		if ( structure.LoadResources() is { } resources )
		{
			foreach ( var instance in structure.Instances )
			{
				if ( instance.NotForRender || instance.Definition < 0 || instance.Definition >= resources.Definitions.Count || instance.Index >= lightmapBsp.Instances.Count )
					continue;
				var lit = lightmapBsp.Instances[instance.Index];
				if ( lit.LightprobeTexture < 0 || instance.LightmapTexCoords < 0 || instance.LightmapTexCoords >= geometry.PerInstanceLightmapTexCoords.Count )
					continue;
				if ( geometry.Buffer( geometry.PerInstanceLightmapTexCoords[instance.LightmapTexCoords] ) is not { Format: 4 } uv )
					continue;
				var definition = resources.Definitions[instance.Definition];
				if ( definition.Mesh < 0 || definition.Mesh >= geometry.Meshes.Count )
					continue;
				var compression = definition.Compression >= 0 && definition.Compression < geometry.Compression.Count ? geometry.Compression[definition.Compression] : GeometryCompression.Identity;
				Add( bsp, geometry, geometry.Meshes[definition.Mesh], compression, instance, RenderGeometry.DecodeLightmapTexCoords( uv ) );
			}
		}

		return bsp.Indices.Count == 0 ? null : bsp;
	}

	// What Reach's BSP light needs from the scenario: the per-vertex direction table, each sky's sun, and the stli scenario analytic lights.
	sealed class VmfScene
	{
		public readonly IReadOnlyList<Vector3> Directions;
		public readonly ReachAnalyticLights Lights;
		readonly ScenarioTag _scenario;
		readonly Dictionary<int, LightProbe> _skies = new();

		public VmfScene( CacheFile cache )
		{
			Directions = ReachVmf.Directions( cache );
			Lights = ReachAnalyticLights.For( cache );
			_scenario = new ScenarioTag( cache.Scenario );
		}

		// A BSP's clusters take its default sky's sun (none where it has no default sky).
		public LightProbe BspSky( int bsp ) => bsp >= 0 && bsp < _scenario.StructureBspDefaultSkies.Count && _scenario.StructureBspDefaultSkies[bsp] >= 0 ? Sky( _scenario.StructureBspDefaultSkies[bsp] & 0xFF ) : null;

		// The sky or stli analytic light an id names at world position at, or null.
		public LightProbe AnalyticOf( uint id, Vector3 at )
		{
			if ( ReachVmf.IsSkySun( id ) )
				return Sky( (int)(id & 0xFF) );
			if ( id != 0 && Lights?.Resolve( id, at ) is { } stli )
				return new LightProbe( stli.Direction, stli.Intensity, [] );
			return null;
		}

		LightProbe Sky( int index )
		{
			if ( _scenario.Skies.Count == 0 )
				return null;
			index %= _scenario.Skies.Count;
			if ( _skies.TryGetValue( index, out var sky ) )
				return sky;
			try
			{
				var obj = _scenario.Skies[index].Object;
				if ( ObjectTag.IsObject( obj ) && new ObjectTag( obj ).Model is { Address: not 0 } hlmt && new ObjectModel( hlmt ).RenderModel is { } mode )
					sky = new RenderModelTag( mode ).VmfLighting();
			}
			catch ( Exception )
			{
				// A sky whose model can't be read gives no analytic light.
			}
			return _skies[index] = sky;
		}
	}

	// A Reach BSP: clusters and instances lit as BspSurfaceLighting lights them for the level (per pixel from the lightmap, per vertex, or by an instance's probe), each with its analytic light.
	static Bsp BuildVmf( ScenarioStructureBsp reference, VmfScene scene )
	{
		var lightmapBsp = new LightmapBspTag( reference.Lightmap );
		var geometry = lightmapBsp.Geometry();
		if ( !geometry.Load() )
			return null;

		var structure = new StructureBspTag( reference.Bsp );
		var bspSky = scene.BspSky( reference.Index );
		var bake = new VmfBake( scene.Directions, bspSky, scene.Lights );
		var bsp = new Bsp
		{
			Index = reference.Index,
			Shaders = structure.Materials,
			Vmf = ReadVmfAtlas( new LightmapBspSh( reference.Lightmap ) ),
			Surfaces = new List<VmfSurface>(),
			TriangleSurfaces = new List<int>(),
			VertexLight = new List<VertexLighting>(),
		};

		void AddSurface( GeometryMesh mesh, GeometryCompression? compression, StructureInstance instance, DecalSurfaceLighting kind, Vector2[] uv, VertexLighting[] light, LightProbe sky )
		{
			var count = geometry.Vertices( mesh, compression )?.Count ?? 0;
			VmfSurface surface;
			if ( kind == DecalSurfaceLighting.PerPixel && uv is not null && bsp.Vmf is not null )
				surface = new VmfSurface( VmfKind.PerPixel, null, Sun( light is null ? sky : null ), Intensity( light is null ? sky : null ) );
			else if ( kind == DecalSurfaceLighting.PerVertex && light is { Length: 1 } && count > 1 )
			{
				// An instance lit by its probe comes as one constant entry.
				var probe = lightmapBsp.VmfProbe( lightmapBsp.Instances[instance.Index].Probe, sky, scene.Lights, instance.BoundingCenter );
				if ( probe is null )
					return;
				surface = new VmfSurface( VmfKind.Probe, probe, probe.DominantDirection, probe.DominantIntensity );
			}
			else if ( kind == DecalSurfaceLighting.PerVertex && light is not null )
				surface = new VmfSurface( VmfKind.PerVertex, null, Sun( sky ), Intensity( sky ) );
			else
				return;
			bsp.Surfaces.Add( surface );
			Add( bsp, geometry, mesh, compression, instance, uv ?? new Vector2[count], surface.Kind == VmfKind.PerVertex ? light : null, bsp.Surfaces.Count - 1 );
		}

		for ( var c = 0; c < structure.Clusters.Count; c++ )
		{
			var cluster = structure.Clusters[c];
			if ( cluster.Mesh < 0 || cluster.Mesh >= geometry.Meshes.Count )
				continue;
			var mesh = geometry.Meshes[cluster.Mesh];
			var (kind, uv, light) = BspSurfaceLighting.Cluster( geometry, mesh, lightmapBsp, c, bake );
			AddSurface( mesh, null, null, kind, uv, light, bspSky );
		}

		if ( structure.LoadResources() is { } resources )
		{
			foreach ( var instance in structure.Instances )
			{
				if ( instance.NotForRender || instance.Definition < 0 || instance.Definition >= resources.Definitions.Count || instance.Index >= lightmapBsp.Instances.Count )
					continue;
				var definition = resources.Definitions[instance.Definition];
				if ( definition.Mesh < 0 || definition.Mesh >= geometry.Meshes.Count )
					continue;
				var compression = definition.Compression >= 0 && definition.Compression < geometry.Compression.Count ? geometry.Compression[definition.Compression] : GeometryCompression.Identity;
				var analytic = scene.AnalyticOf( lightmapBsp.InstanceAnalyticLight( instance.Index ), instance.BoundingCenter );
				var (kind, uv, light) = BspSurfaceLighting.Instance( geometry, lightmapBsp, instance, bake with { Sky = analytic } );
				AddSurface( geometry.Meshes[definition.Mesh], compression, instance, kind, uv, light, analytic );
			}
		}

		return bsp.Indices.Count == 0 ? null : bsp;
	}

	static Vector3 Sun( LightProbe sky ) => sky?.DominantDirection ?? Vector3.Zero;
	static Vector3 Intensity( LightProbe sky ) => sky?.DominantIntensity ?? Vector3.Zero;

	static void Add( Bsp bsp, RenderGeometry geometry, GeometryMesh mesh, GeometryCompression? compression, StructureInstance instance, Vector2[] texCoords, VertexLighting[] vertexLight = null, int surface = -1 )
	{
		if ( geometry.Vertices( mesh, compression ) is not { Count: > 0 } source || texCoords.Length < source.Count )
			return;

		var first = bsp.Vertices.Count;
		for ( var i = 0; i < source.Count; i++ )
		{
			var p = instance is null ? source.Positions[i] : instance.Transform( source.Positions[i] );
			bsp.Vertices.Add( p );
			bsp.TexCoords.Add( texCoords[i] );
			bsp.VertexLight?.Add( vertexLight is not null && i < vertexLight.Length ? vertexLight[i] : default );
			bsp.SurfaceUv.Add( source.TexCoords is { } uvs && i < uvs.Length ? uvs[i] : Vector2.Zero );
			bsp.Min = Vector3.Min( bsp.Min, p );
			bsp.Max = Vector3.Max( bsp.Max, p );
		}

		foreach ( var part in mesh.Parts.Where( p => p.IsDrawn && !p.IsTransparent ) )
		{
			foreach ( var (a, b, c) in geometry.Triangles( mesh, part ) )
			{
				if ( a >= source.Count || b >= source.Count || c >= source.Count )
					continue;
				var t = bsp.Indices.Count / 3;
				bsp.Indices.Add( first + a );
				bsp.Indices.Add( first + b );
				bsp.Indices.Add( first + c );
				bsp.Materials.Add( part.Material );
				bsp.TriangleSurfaces?.Add( surface );
				Bin( bsp, t, bsp.Vertices[first + a], bsp.Vertices[first + b], bsp.Vertices[first + c] );
			}
		}
	}

	static void Bin( Bsp bsp, int triangle, Vector3 a, Vector3 b, Vector3 c )
	{
		int x0 = Cell( Math.Min( a.X, Math.Min( b.X, c.X ) ) ), x1 = Cell( Math.Max( a.X, Math.Max( b.X, c.X ) ) );
		int y0 = Cell( Math.Min( a.Y, Math.Min( b.Y, c.Y ) ) ), y1 = Cell( Math.Max( a.Y, Math.Max( b.Y, c.Y ) ) );
		// A huge triangle (a sky plane) would land in thousands of cells; it's left out, as nothing stands on one.
		if ( (x1 - x0 + 1) * (y1 - y0 + 1) > 4096 )
			return;
		for ( var y = y0; y <= y1; y++ )
		for ( var x = x0; x <= x1; x++ )
		{
			bsp.Binned.Add( (CellKey( x, y ), triangle) );
		}
	}

	static int Cell( float v ) => (int)MathF.Floor( v / CellSize );

	static long CellKey( int x, int y ) => (long)x << 32 | (uint)y;

	// Reach's analytic light for a sample that hit another object: sky 0's sun.
	readonly LightProbe _objectHitSun;

	// The light of an object whose ray hit another object first (ObjectHitLighting).
	public LightProbe ObjectHit( LightProbe hit, float? occlusion ) => ObjectHitLighting.Probe( hit, occlusion, IsVmf, _objectHitSun );

	// What Halo 3 samples for an object without a baked probe: one ray straight down from the top of its bounding sphere (centre, radius at least 0.05), 10 x max(radius, 0.4) long.
	public LightmapSample? SampleObject( Vector3 center, float radius )
	{
		radius = MathF.Max( radius, 0.05f );
		return Sample( center + new Vector3( 0, 0, radius ), 10 * MathF.Max( radius, 0.4f ) );
	}

	readonly record struct RawHit( float Z, int Order, Bsp Bsp, int Triangle, float U, float V, float W );

	// The lightmap of the nearest surface straight below a point (within maxDrop world units; a surface up to 0.05 above it counts, for an origin resting on the ground), or null.
	public LightmapSample? Sample( Vector3 position, float maxDrop = 20 )
	{
		var bestDrop = float.MaxValue;
		var bestZ = 0f;
		Bsp bestBsp = null;
		var bestTriangle = -1;
		var bestOrder = -1;
		float bestU = 0, bestV = 0, bestW = 0;
		var cell = (Cell( position.X ), Cell( position.Y ));
		var order = 0;
		foreach ( var bsp in _bsps )
		{
			if ( position.X < bsp.Min.X || position.X > bsp.Max.X || position.Y < bsp.Min.Y || position.Y > bsp.Max.Y )
				continue;
			var triangles = bsp.TrianglesIn( cell );
			for ( var k = 0; k < triangles.Length; k++ )
			{
				var t = triangles[k];
				int ia = bsp.Indices[t * 3], ib = bsp.Indices[t * 3 + 1], ic = bsp.Indices[t * 3 + 2];
				Vector3 a = bsp.Vertices[ia], b = bsp.Vertices[ib], c = bsp.Vertices[ic];
				if ( !Barycentric( position.X, position.Y, a, b, c, out var u, out var v, out var w ) )
					continue;
				var z = u * a.Z + v * b.Z + w * c.Z;
				var drop = position.Z - z;
				if ( drop < -0.05f || drop > maxDrop )
					continue;
				var hitOrder = order++;
				if ( drop >= bestDrop )
					continue;
				bestDrop = drop;
				bestZ = z;
				bestBsp = bsp;
				bestTriangle = t;
				bestOrder = hitOrder;
				bestU = u;
				bestV = v;
				bestW = w;
			}
		}
		if ( bestBsp is null )
			return null;

		if ( TryFinishSample( bestBsp, bestTriangle, position.X, position.Y, bestZ, bestU, bestV, bestW ) is { } fast )
			return fast;

		// Rare fallback: the closest triangle's lightmap texel was unused (alpha 0); sort remaining candidates by drop and take the first valid one.
		var candidates = new List<(float Drop, int Order, float Z, Bsp Bsp, int Triangle, float U, float V, float W)>();
		order = 0;
		foreach ( var bsp in _bsps )
		{
			if ( position.X < bsp.Min.X || position.X > bsp.Max.X || position.Y < bsp.Min.Y || position.Y > bsp.Max.Y )
				continue;
			var triangles = bsp.TrianglesIn( cell );
			for ( var k = 0; k < triangles.Length; k++ )
			{
				var t = triangles[k];
				int ia = bsp.Indices[t * 3], ib = bsp.Indices[t * 3 + 1], ic = bsp.Indices[t * 3 + 2];
				Vector3 a = bsp.Vertices[ia], b = bsp.Vertices[ib], c = bsp.Vertices[ic];
				if ( !Barycentric( position.X, position.Y, a, b, c, out var u, out var v, out var w ) )
					continue;
				var z = u * a.Z + v * b.Z + w * c.Z;
				var drop = position.Z - z;
				if ( drop < -0.05f || drop > maxDrop )
					continue;
				var hitOrder = order++;
				if ( hitOrder == bestOrder )
					continue;
				candidates.Add( (drop, hitOrder, z, bsp, t, u, v, w) );
			}
		}
		candidates.Sort( static ( a, b ) =>
		{
			var cmp = a.Drop.CompareTo( b.Drop );
			return cmp != 0 ? cmp : a.Order.CompareTo( b.Order );
		} );
		for ( var i = 0; i < candidates.Count; i++ )
		{
			var c = candidates[i];
			if ( TryFinishSample( c.Bsp, c.Triangle, position.X, position.Y, c.Z, c.U, c.V, c.W ) is { } valid )
				return valid;
		}
		return null;
	}

	// All valid lightmap surface hits along the vertical column at (x, y), sorted by Position.Z descending (each unique surface decoded once). Safe to call from several threads.
	public void SampleColumn( float x, float y, List<LightmapSample> results )
	{
		results.Clear();
		var raw = _columnScratch ??= new List<RawHit>();
		raw.Clear();

		var cell = (Cell( x ), Cell( y ));
		var order = 0;
		foreach ( var bsp in _bsps )
		{
			if ( x < bsp.Min.X || x > bsp.Max.X || y < bsp.Min.Y || y > bsp.Max.Y )
				continue;
			var triangles = bsp.TrianglesIn( cell );
			for ( var k = 0; k < triangles.Length; k++ )
			{
				var t = triangles[k];
				int ia = bsp.Indices[t * 3], ib = bsp.Indices[t * 3 + 1], ic = bsp.Indices[t * 3 + 2];
				Vector3 a = bsp.Vertices[ia], b = bsp.Vertices[ib], c = bsp.Vertices[ic];
				if ( !Barycentric( x, y, a, b, c, out var u, out var v, out var w ) )
					continue;
				var z = u * a.Z + v * b.Z + w * c.Z;
				raw.Add( new RawHit( z, order++, bsp, t, u, v, w ) );
			}
		}

		if ( raw.Count == 0 )
			return;

		raw.Sort( static ( a, b ) =>
		{
			var cmp = b.Z.CompareTo( a.Z );
			return cmp != 0 ? cmp : a.Order.CompareTo( b.Order );
		} );

		var hasLast = false;
		var lastZ = 0f;
		for ( var i = 0; i < raw.Count; i++ )
		{
			var hit = raw[i];
			if ( hasLast && hit.Z == lastZ )
				continue;
			if ( TryFinishSample( hit.Bsp, hit.Triangle, x, y, hit.Z, hit.U, hit.V, hit.W ) is not { } sample )
				continue;
			results.Add( sample );
			lastZ = hit.Z;
			hasLast = true;
		}
	}

	[ThreadStatic] static List<RawHit> _columnScratch;

	LightmapSample? TryFinishSample( Bsp bsp, int triangle, float x, float y, float z, float u, float v, float w )
	{
		int i0 = bsp.Indices[triangle * 3], i1 = bsp.Indices[triangle * 3 + 1], i2 = bsp.Indices[triangle * 3 + 2];
		var uv = u * bsp.TexCoords[i0] + v * bsp.TexCoords[i1] + w * bsp.TexCoords[i2];
		if ( (bsp.Surfaces is null ? Decode( bsp.Atlas, uv ) : DecodeVmf( bsp, triangle, uv, u, v, w, i0, i1, i2 )) is not { } sample )
			return null;

		// The surface's normal and colour, for the light it bounces up.
		var normal = Vector3.Cross( bsp.Vertices[i1] - bsp.Vertices[i0], bsp.Vertices[i2] - bsp.Vertices[i0] );
		normal = normal.LengthSquared() > 1e-12f ? Vector3.Normalize( normal ) : Vector3.UnitZ;
		if ( normal.Z < 0 )
			normal = -normal;
		var surfaceUv = u * bsp.SurfaceUv[i0] + v * bsp.SurfaceUv[i1] + w * bsp.SurfaceUv[i2];
		var material = bsp.Materials[triangle];
		var shader = material >= 0 && material < bsp.Shaders.Count ? bsp.Shaders[material] : null;
		var albedo = SurfaceColor( shader, surfaceUv ) ?? new Vector3( 0.5f );
		// Reach takes a non-terrain surface's base map times its albedo colour.
		if ( sample.Vmf && ResolveShader( shader ) is { IsTerrain: false } surface )
			albedo *= surface.AlbedoColor;
		return sample with { Position = new Vector3( x, y, z ), Bsp = bsp.Index, Normal = normal, Albedo = albedo };
	}

	// Reach's light at a hit as its object lighting takes it: the lightmap texel (point sampled, bilinear), the nearest vertex's per-vertex light (its visibility linear, as the CPU decodes it), or the instance's probe; with the surface's analytic light.
	static LightmapSample? DecodeVmf( Bsp bsp, int triangle, Vector2 uv, float u, float v, float w, int i0, int i1, int i2 )
	{
		var surface = bsp.Surfaces[bsp.TriangleSurfaces[triangle]];
		Vector3 direction, lobe, ambient;
		float bandwidth, visibility;
		switch ( surface.Kind )
		{
			case VmfKind.PerPixel:
				if ( DecodeVmf( bsp.Vmf, uv ) is not { } texel )
					return null;
				(direction, bandwidth, lobe, ambient, visibility) = texel;
				if ( surface.SunIntensity == Vector3.Zero )
					visibility = 0;
				break;
			case VmfKind.PerVertex:
				var nearest = v < w ? (w >= u ? i2 : i0) : (v >= u ? i1 : i0);
				var light = bsp.VertexLight[nearest];
				(direction, bandwidth, lobe, ambient, visibility) = (light.C0, 1, light.C1, light.C2, MathF.Sqrt( MathF.Max( light.C3.X, 0 ) ));
				break;
			default:
				var c = surface.Probe.Coefficients;
				(direction, bandwidth, lobe, ambient, visibility) = (c[0], c[3].Y, c[1], c[2], c[3].X);
				break;
		}
		return new LightmapSample( direction, lobe, ambient, new Vector3( visibility, bandwidth, visibility ), surface.SunIntensity, Vector3.Zero, -1 ) { Vmf = true, Sun = surface.SunDirection };
	}

	// A Reach lightmap texel at a texcoord, bilinear over the 4 nearest texels (texels without a lobe direction, the atlas's gutters, are left out), decoded as lighting-vmf.md §3.1 decodes it: bandwidth the direction's length (at most 1), HDR scale the compress constant times 2^(-9 x).
	static (Vector3 Direction, float Bandwidth, Vector3 Lobe, Vector3 Ambient, float Visibility)? DecodeVmf( VmfAtlas atlas, Vector2 uv )
	{
		var x = uv.X * atlas.Width - 0.5f;
		var y = uv.Y * atlas.Height - 0.5f;
		var x0 = (int)MathF.Floor( x );
		var y0 = (int)MathF.Floor( y );
		var fx = x - x0;
		var fy = y - y0;
		Span<float> weights = [ (1 - fx) * (1 - fy), fx * (1 - fy), (1 - fx) * fy, fx * fy ];
		Vector4 s0 = default, s1 = default, s2 = default;
		Vector2 d = default;
		var total = 0f;
		for ( var k = 0; k < 4; k++ )
		{
			if ( weights[k] <= 0 )
				continue;
			var tx = Math.Clamp( x0 + (k & 1), 0, atlas.Width - 1 );
			var ty = Math.Clamp( y0 + (k >> 1), 0, atlas.Height - 1 );
			var a = Dxt5Texel( atlas.Intensity[0], atlas.Width, tx, ty );
			var b = Dxt5Texel( atlas.Intensity[1], atlas.Width, tx, ty );
			var c = Dxt5Texel( atlas.Intensity[2], atlas.Width, tx, ty );
			if ( new Vector3( a.W, b.W, c.W ) * 2 - Vector3.One is var raw && raw.LengthSquared() < 1 / 4096f )
				continue;
			s0 += a * weights[k];
			s1 += b * weights[k];
			s2 += c * weights[k];
			d += Bc5Texel( atlas.Direction, atlas.Width, tx, ty ) * weights[k];
			total += weights[k];
		}
		if ( total <= 0 )
			return null;
		s0 /= total;
		s1 /= total;
		s2 /= total;
		d /= total;
		var direction = new Vector3( s0.W, s1.W, s2.W ) * 2 - Vector3.One;
		var length = direction.Length();
		var scale = atlas.Scale * MathF.Exp( -6.238325f * d.X );
		var lobe = (new Vector3( s0.X, s0.Y, s0.Z ) + 2 * new Vector3( s1.X, s1.Y, s1.Z ) - Vector3.One) * scale;
		return (length > 1e-6f ? direction / length : Vector3.UnitZ, MathF.Min( length, 1 ), lobe, new Vector3( s2.X, s2.Y, s2.Z ) * scale, d.Y);
	}

	// One texel of a BC5 layer as its two unorm channels.
	static Vector2 Bc5Texel( byte[] layer, int width, int x, int y )
	{
		var blocksX = Math.Max( 1, width / 4 );
		var offset = ((y >> 2) * blocksX + (x >> 2)) * 16;
		if ( layer is null || offset + 16 > layer.Length )
			return Vector2.Zero;
		var texel = (y & 3) * 4 + (x & 3);
		return new Vector2( Bc4Value( layer.AsSpan( offset, 8 ), texel ), Bc4Value( layer.AsSpan( offset + 8, 8 ), texel ) );
	}

	// One value of a BC4 (DXT5 alpha) block, unorm.
	static float Bc4Value( ReadOnlySpan<byte> block, int texel )
	{
		int a0 = block[0], a1 = block[1];
		var bits = (ulong)block[2] | (ulong)block[3] << 8 | (ulong)block[4] << 16 | (ulong)block[5] << 24 | (ulong)block[6] << 32 | (ulong)block[7] << 40;
		var ai = (int)(bits >> (3 * texel)) & 7;
		float value = ai switch
		{
			0 => a0,
			1 => a1,
			_ when a0 > a1 => ((8 - ai) * a0 + (ai - 1) * a1) / 7f,
			6 => 0,
			7 => 255,
			_ => ((6 - ai) * a0 + (ai - 1) * a1) / 5f,
		};
		return value / 255f;
	}

	sealed class SurfaceShader
	{
		public readonly bool IsTerrain;
		public readonly Lazy<DecalAlbedo.Image> Blend;
		public readonly Lazy<DecalAlbedo.Image>[] TerrainMaps;
		public readonly Lazy<DecalAlbedo.Image> BaseMap;
		public readonly Vector3 AlbedoColor;

		public SurfaceShader( ShaderTag tag )
		{
			var color = tag.Vector( "albedo_color", Vector4.One );
			AlbedoColor = new Vector3( color.X, color.Y, color.Z );
			if ( tag.Kind == "terrain" )
			{
				IsTerrain = true;
				var blendTex = tag.Texture( "blend_map" );
				Blend = blendTex is null ? null : new Lazy<DecalAlbedo.Image>( () => DecalAlbedo.Image.Load( blendTex ) );
				TerrainMaps = new Lazy<DecalAlbedo.Image>[4];
				for ( var m = 0; m < 4; m++ )
				{
					if ( tag.Option( $"material_{m}" ) is null or "off" )
						continue;
					var tex = tag.Texture( $"base_map_m_{m}" );
					if ( tex is not null )
						TerrainMaps[m] = new Lazy<DecalAlbedo.Image>( () => DecalAlbedo.Image.Load( tex ) );
				}
			}
			else
			{
				var baseTex = tag.Texture( "base_map" );
				BaseMap = baseTex is null ? null : new Lazy<DecalAlbedo.Image>( () => DecalAlbedo.Image.Load( baseTex ) );
			}
		}
	}

	readonly ConcurrentDictionary<TagEntry, SurfaceShader> _shaders = new();

	SurfaceShader ResolveShader( TagEntry shader )
	{
		if ( shader is null )
			return null;
		if ( _shaders.TryGetValue( shader, out var surface ) )
			return surface;
		return _shaders.GetOrAdd( shader, static s =>
			ShaderTag.Get( s ) is { Definition: not null } tag ? new SurfaceShader( tag ) : null );
	}

	// The surface colour Halo 3 bounces light with: its base map's texel under the sample (a terrain's materials' base maps by its blend map's weights), raw.
	Vector3? SurfaceColor( TagEntry shader, Vector2 uv )
	{
		if ( ResolveShader( shader ) is not { } surface )
			return null;
		if ( surface.IsTerrain )
		{
			if ( surface.Blend?.Value is not { } blend )
				return null;
			var w = blend.Sample( uv );
			var sum = Vector3.Zero;
			var total = 0f;
			for ( var m = 0; m < 4; m++ )
			{
				var weight = m switch { 0 => w.X, 1 => w.Y, 2 => w.Z, _ => w.W };
				if ( weight <= 0 || surface.TerrainMaps[m]?.Value is not { } map )
					continue;
				var t = map.Sample( uv );
				sum += new Vector3( t.X, t.Y, t.Z ) * weight;
				total += weight;
			}
			return total > 1e-4f ? sum / total : null;
		}
		if ( surface.BaseMap?.Value is not { } image )
			return null;
		var texel = image.Sample( uv );
		return new Vector3( texel.X, texel.Y, texel.Z );
	}

	// Barycentric weights of a point's XY in a triangle's XY, true when inside.
	static bool Barycentric( float px, float py, Vector3 a, Vector3 b, Vector3 c, out float u, out float v, out float w )
	{
		var v0 = new Vector2( b.X - a.X, b.Y - a.Y );
		var v1 = new Vector2( c.X - a.X, c.Y - a.Y );
		var v2 = new Vector2( px - a.X, py - a.Y );
		var denominator = v0.X * v1.Y - v1.X * v0.Y;
		u = v = w = 0;
		if ( MathF.Abs( denominator ) < 1e-12f )
			return false;
		v = (v2.X * v1.Y - v1.X * v2.Y) / denominator;
		w = (v0.X * v2.Y - v2.X * v0.Y) / denominator;
		u = 1 - v - w;
		const float e = -1e-4f;
		return u >= e && v >= e && w >= e;
	}

	// The atlas texel pairs at a lightmap texcoord, bilinear over the 4 nearest texels (texels with alpha 0 are unused and left out).
	static LightmapSample? Decode( Atlas atlas, Vector2 uv )
	{
		var x = uv.X * atlas.Width - 0.5f;
		var y = uv.Y * atlas.Height - 0.5f;
		var x0 = (int)MathF.Floor( x );
		var y0 = (int)MathF.Floor( y );
		var fx = x - x0;
		var fy = y - y0;
		Span<float> weights = [ (1 - fx) * (1 - fy), fx * (1 - fy), (1 - fx) * fy, fx * fy ];
		Span<Vector3> sum = stackalloc Vector3[5];
		Span<Vector3> texel = stackalloc Vector3[5];
		var total = 0f;
		for ( var k = 0; k < 4; k++ )
		{
			var tx = Math.Clamp( x0 + (k & 1), 0, atlas.Width - 1 );
			var ty = Math.Clamp( y0 + (k >> 1), 0, atlas.Height - 1 );
			if ( weights[k] <= 0 )
				continue;
			var ok = true;
			for ( var pair = 0; pair < 5 && ok; pair++ )
			{
				var layers = pair < 4 ? atlas.Lightprobe : atlas.Intensity;
				var l = pair < 4 ? pair * 2 : 0;
				var a = Dxt5Texel( layers[l], atlas.Width, tx, ty );
				var b = Dxt5Texel( layers[l + 1], atlas.Width, tx, ty );
				if ( a.W == 0 && b.W == 0 )
					ok = false;
				var rgb = new Vector3( a.X + b.X, a.Y + b.Y, a.Z + b.Z ) * 2 - new Vector3( 2 );
				texel[pair] = rgb * (a.W * b.W * atlas.Scales[pair]);
			}
			if ( !ok )
				continue;
			for ( var pair = 0; pair < 5; pair++ )
				sum[pair] += texel[pair] * weights[k];
			total += weights[k];
		}
		if ( total <= 0 )
			return null;
		return new LightmapSample( sum[0] / total, sum[1] / total, sum[2] / total, sum[3] / total, Vector3.Max( sum[4] / total, Vector3.Zero ), Vector3.Zero, -1 );
	}

	// One texel of a DXT5 (BC3) layer as unorm rgba.
	static Vector4 Dxt5Texel( byte[] layer, int width, int x, int y )
	{
		var blocksX = Math.Max( 1, width / 4 );
		var offset = ((y >> 2) * blocksX + (x >> 2)) * 16;
		if ( layer is null || offset + 16 > layer.Length )
			return Vector4.Zero;
		var block = layer.AsSpan( offset, 16 );
		var texel = (y & 3) * 4 + (x & 3);

		int a0 = block[0], a1 = block[1];
		var bits = (ulong)block[2] | (ulong)block[3] << 8 | (ulong)block[4] << 16 | (ulong)block[5] << 24 | (ulong)block[6] << 32 | (ulong)block[7] << 40;
		var ai = (int)(bits >> (3 * texel)) & 7;
		float alpha = ai switch
		{
			0 => a0,
			1 => a1,
			_ when a0 > a1 => ((8 - ai) * a0 + (ai - 1) * a1) / 7f,
			6 => 0,
			7 => 255,
			_ => ((6 - ai) * a0 + (ai - 1) * a1) / 5f,
		};

		var c0 = Rgb565( block[8] | block[9] << 8 );
		var c1 = Rgb565( block[10] | block[11] << 8 );
		var ci = (block[12 + (texel >> 2)] >> (2 * (texel & 3))) & 3;
		var rgb = ci switch
		{
			0 => c0,
			1 => c1,
			2 => (2 * c0 + c1) / 3,
			_ => (c0 + 2 * c1) / 3,
		};
		return new Vector4( rgb, alpha / 255f );
	}

	static Vector3 Rgb565( int v ) => new( ((v >> 11) & 31) / 31f, ((v >> 5) & 63) / 63f, (v & 31) / 31f );

	// The two arrays' level 0 layers (8 lightprobe, 2 intensity) and the five decode scales; null when either is missing or isn't DXT5.
	static Atlas ReadAtlas( LightmapBspSh sh )
	{
		if ( sh.LightprobeArray is null || sh.IntensityArray is null )
			return null;
		var lp = BitmapPixels.Read( new BitmapTag( sh.LightprobeArray ).Images[0] );
		var intensity = BitmapPixels.Read( new BitmapTag( sh.IntensityArray ).Images[0] );
		if ( lp.Format is not (DxgiFormat.BC3Unorm or DxgiFormat.BC3UnormSrgb) || intensity.Format is not (DxgiFormat.BC3Unorm or DxgiFormat.BC3UnormSrgb) )
			return null;
		if ( lp.Layers < 8 || intensity.Layers < 2 || lp.Width != intensity.Width || lp.Height != intensity.Height || lp.Width < 4 )
			return null;
		var atlas = new Atlas { Width = lp.Width, Height = lp.Height, Scales = sh.Scales };
		for ( var k = 0; k < 8; k++ )
			atlas.Lightprobe[k] = lp.Levels[k][0].ToArray();
		for ( var k = 0; k < 2; k++ )
			atlas.Intensity[k] = intensity.Levels[k][0].ToArray();
		return atlas;
	}

	// log2 of the geometric mean luminance of a Reach map's lightmap irradiance (averaged over the six axis normals, as Halo 3's DC term averages over all of them), one texel per 4x4 block on a sparse grid, unused atlas space left out; null without readable lightmaps.
	public static float? MeanLog2VmfIrradiance( CacheFile cache )
	{
		if ( cache?.Scenario is null )
			return null;
		ReadOnlySpan<Vector3> normals = [ Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ ];
		var scene = new VmfScene( cache );
		Span<Vector3> c = stackalloc Vector3[6];
		double sum = 0;
		long count = 0;
		foreach ( var reference in new ScenarioStructureBsps( cache ).SceneBsps )
		{
			if ( reference.Lightmap is null )
				continue;
			VmfAtlas atlas;
			try
			{
				atlas = ReadVmfAtlas( new LightmapBspSh( reference.Lightmap ) );
			}
			catch ( Exception )
			{
				continue;
			}
			if ( atlas is null )
				continue;
			var sky = scene.BspSky( reference.Index );
			var sunDirection = Sun( sky );
			var sunIntensity = Intensity( sky );
			var blocksX = atlas.Width / 4;
			var blocksY = atlas.Height / 4;
			var step = Math.Max( 1, Math.Min( blocksX, blocksY ) / 64 );
			for ( var by = 0; by < blocksY; by += step )
			{
				for ( var bx = 0; bx < blocksX; bx += step )
				{
					var uv = new Vector2( (bx * 4 + 0.5f) / atlas.Width, (by * 4 + 0.5f) / atlas.Height );
					if ( DecodeVmf( atlas, uv ) is not { } texel )
						continue;
					c[0] = texel.Direction;
					c[1] = texel.Lobe;
					c[2] = texel.Ambient;
					c[3] = new Vector3( texel.Visibility, texel.Bandwidth, 0 );
					var irradiance = Vector3.Zero;
					foreach ( var n in normals )
						irradiance += ReachVmf.IrradianceToward( c, sunDirection, sunIntensity, n );
					var luminance = Vector3.Dot( irradiance / normals.Length, new Vector3( 0.212656f, 0.715158f, 0.072186f ) );
					// The atlas's unused space holds a constant light of 2^-13 or less.
					if ( luminance < 1 / 4096f )
						continue;
					sum += Math.Log2( luminance );
					count++;
				}
			}
		}
		return count == 0 ? null : (float)(sum / count);
	}

	// Reach's lightmap: the 2D BC5 direction map (in IntensityArray's place) and the 3-slice BC3 intensity array (in LightprobeArray's), level 0, and the compress constant; null when either is missing or another format.
	static VmfAtlas ReadVmfAtlas( LightmapBspSh sh )
	{
		if ( sh.LightprobeArray is null || sh.IntensityArray is null )
			return null;
		try
		{
			var intensity = BitmapPixels.Read( new BitmapTag( sh.LightprobeArray ).Images[0] );
			var direction = BitmapPixels.Read( new BitmapTag( sh.IntensityArray ).Images[0] );
			if ( intensity.Format is not (DxgiFormat.BC3Unorm or DxgiFormat.BC3UnormSrgb) || direction.Format != DxgiFormat.BC5Unorm )
				return null;
			if ( intensity.Layers < 3 || intensity.Width != direction.Width || intensity.Height != direction.Height || intensity.Width < 4 )
				return null;
			var atlas = new VmfAtlas { Width = intensity.Width, Height = intensity.Height, Scale = sh.Scales[0], Direction = direction.Levels[0][0].ToArray() };
			for ( var k = 0; k < 3; k++ )
				atlas.Intensity[k] = intensity.Levels[k][0].ToArray();
			return atlas;
		}
		catch ( BitmapUnavailableException )
		{
			return null;
		}
	}
}
