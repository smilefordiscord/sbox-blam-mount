using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using Blam.Gen3.Tags;

namespace Blam.Gen3;

// Inside the namespace so these win over s&box's global vector types when this compiles into the mount.
using Vector3 = System.Numerics.Vector3;
using Vector4 = System.Numerics.Vector4;

// Reach's baked light as dual-vMF bundles (docs/reach/lighting-vmf.md §3), carried in the records Halo 3's SH light already travels in.
// A vMF LightProbe holds Coefficients[0] = lobe direction, [1] = lobe colour, [2] = ambient, [3] = (analytic visibility, bandwidth, gel blend), for an object lit from the lightmap under it [4] = its bounce light's direction and [5] = its intensity, the rest zero, and the analytic light (the sky's sun) as its dominant light.
// A vMF VertexLighting holds C0 = direction, C1 = lobe, C2 = ambient, C3 = (visibility, bandwidth, gel blend) and no intensity.
public static class ReachVmf
{
	// The analytic light id Reach gives a probe lit by the sky's sun; the low byte picks the sky.
	public const uint SkySunLight = 0xFFBEEF00;

	// Whether an analytic light id names a sky's sun; other non-zero ids are scenario lights, not resolved here.
	public static bool IsSkySun( uint id ) => (id & SkySunLight) == SkySunLight;

	// The size of a probe: 16 halves and the analytic light id.
	public const int ProbeSize = 0x24;

	// A probe from its four constants (c0 = direction, visibility; c1 = lobe, bandwidth; c3 = ambient) and the analytic light: without one the visibility and gel blend are 0, with one the gel blend is 1.
	public static LightProbe Probe( Vector4 c0, Vector4 c1, Vector4 c2, Vector4 c3, bool analytic, Vector3 sunDirection, Vector3 sunIntensity )
	{
		var visibility = analytic ? c0.W : 0;
		var gel = analytic ? 1f : 0f;
		var coefficients = new Vector3[9];
		coefficients[0] = new Vector3( c0.X, c0.Y, c0.Z );
		coefficients[1] = new Vector3( c1.X, c1.Y, c1.Z );
		coefficients[2] = new Vector3( c3.X, c3.Y, c3.Z );
		coefficients[3] = new Vector3( visibility, c1.W, gel );
		return analytic ? new LightProbe( sunDirection, sunIntensity, coefficients ) : new LightProbe( Vector3.Zero, Vector3.Zero, coefficients );
	}

	// A 0x24-byte probe (Lbsp instances, air, scenery, machines): 16 halves c0..c3, then the u32 analytic light id (0 none).
	public static (Vector4 C0, Vector4 C1, Vector4 C2, Vector4 C3, uint LightId) ReadProbe( TagView view, int field )
	{
		Vector4 C( int k ) => new( Half( view, field + 8 * k ), Half( view, field + 8 * k + 2 ), Half( view, field + 8 * k + 4 ), Half( view, field + 8 * k + 6 ) );
		return (C( 0 ), C( 1 ), C( 2 ), C( 3 ), view.U32( field + 0x20 ));
	}

	// A 0x24-byte probe as a vMF LightProbe whose analytic light is the sky's sun or a resolved stli scenario light, else none.
	public static LightProbe ReadProbe( TagView view, int field, LightProbe sky, ReachAnalyticLights lights = null, Vector3 position = default )
	{
		var (c0, c1, c2, c3, id) = ReadProbe( view, field );
		if ( IsSkySun( id ) && sky is not null )
			return Probe( c0, c1, c2, c3, true, sky.DominantDirection, sky.DominantIntensity );
		if ( id != 0 && lights?.Resolve( id, position ) is { } analytic )
			return Probe( c0, c1, c2, c3, true, analytic.Direction, analytic.Intensity );
		return Probe( c0, c1, c2, c3, false, Vector3.Zero, Vector3.Zero );
	}

	static float Half( TagView view, int field ) => (float)BitConverter.UInt16BitsToHalf( view.U16( field ) );

	// A probe as constant per-vertex lighting.
	public static VertexLighting Vertex( LightProbe probe )
	{
		var c = probe.Coefficients;
		return new VertexLighting( Vector3.Zero, c[0], c[1], c[2], c[3] );
	}

	// Format 6 per-vertex lighting with its buffer's HDR scale (Lbsp per-vertex buffer +0x02, a half): squared lobe and ambient times the scale, bandwidth 1, gel blend 1; the analytic visibility is 0 where the surface has no analytic light.
	public static VertexLighting[] PerVertex( IReadOnlyList<ReachVertexLighting> lit, float hdrScale, IReadOnlyList<Vector3> directions, bool analytic = true )
	{
		var result = new VertexLighting[lit.Count];
		for ( var i = 0; i < result.Length; i++ )
		{
			var v = lit[i];
			var direction = directions is not null && v.DirectionIndex < directions.Count ? directions[v.DirectionIndex] : Vector3.UnitZ;
			result[i] = new VertexLighting( Vector3.Zero, direction, v.Lobe * hdrScale, v.Ambient * hdrScale, new Vector3( analytic ? v.Visibility : 0, 1, 1 ) );
		}
		return result;
	}

	// What a lightmapped surface without an analytic light carries per vertex: Sh0.w = 1 tells halo3_shader's lightmap mode to leave the sun out.
	public static readonly VertexLighting NoAnalyticLight = new( new Vector3( 1, 0, 0 ), Vector3.Zero, Vector3.Zero, Vector3.Zero, Vector3.Zero );

	public const string DirectionTablePath = @"rasterizer\direction_lut_1002";
	public const string DiffusePowerPath = @"rasterizer\diffuse_power_specular\diffuse_power";

	// rasterizer\direction_lut_1002: 92 R16G16B16A16 snorm texels whose (A, B, G) is the per-vertex lobe direction; null when the map lacks it.
	public static Vector3[] Directions( CacheFile cache )
	{
		var tag = cache?.FindTag( DirectionTablePath, "bitm" );
		if ( tag is null || BitmapTag.ImagesOf( tag ).FirstOrDefault() is not { } image )
			return null;
		BitmapPixels pixels;
		try
		{
			pixels = BitmapPixels.Read( image );
		}
		catch ( BitmapUnavailableException )
		{
			return null;
		}
		var level = pixels.Levels[0][0].Span;
		var count = Math.Min( pixels.Width, level.Length / 8 );
		var result = new Vector3[count];
		for ( var i = 0; i < count; i++ )
		{
			var t = level[(i * 8)..];
			result[i] = new Vector3( Snorm( t, 3 ), Snorm( t, 2 ), Snorm( t, 1 ) );
		}
		return result;
	}

	static float Snorm( ReadOnlySpan<byte> texel, int channel ) => Math.Max( BinaryPrimitives.ReadInt16LittleEndian( texel[(2 * channel)..] ) / 32767f, -1 );

	// Reach's render_bounce_light_intensity: the bounce light off the surface under an object is its colour times this times the light that surface takes (docs/reach/lighting-vmf.md §9).
	public const float BounceIntensity = 10;

	// Reach's diffusetable at c = dot( lobe, n ) and the lobe's bandwidth, in halo3_shader's closed form (H3VmfTable, lighting-luts.md §2.1).
	public static float DiffuseTable( float c, float v )
	{
		var k = 1.29365f * MathF.Pow( MathF.Max( 1e-4f, 1.01781f - v ), -0.93514f ) - 0.81552f;
		var l = 1 / MathF.Tanh( k ) - 1 / k;
		var g1 = 1 - MathF.Tanh( 0.5f * k ) / k;
		var g0 = 1 / MathF.Sqrt( 4 + 1.5707963f * k - 1.818f * k / (1 + 0.54662f * k) );
		var invDen = 1.27234f * l / (1.7724539f * g0);
		var z = c * invDen;
		var z1 = invDen;
		var erfcZ = MathF.Tanh( 1.12837917f * z * (1 + 0.044715f * z * z) );
		var erfcZ1 = MathF.Tanh( 1.12837917f * z1 * (1 + 0.044715f * z1 * z1) );
		var hc = g0 * MathF.Exp( -z * z ) + l * c * erfcZ;
		var h1 = g0 * MathF.Exp( -z1 * z1 ) + l * erfcZ1;
		var g = g0 + (g1 - g0) * (hc - g0) / MathF.Max( 1e-6f, h1 - g0 );
		return 0.5f * (l * c + g);
	}

	// What a vMF probe's coefficients light a surface facing n with before its albedo, as Reach's static_sh shades it: the lobe through the diffuse table, a quarter of the ambient and the analytic light (visibility squared), over pi, plus the bounce light ([4] direction, [5] intensity) over pi.
	public static Vector3 IrradianceToward( ReadOnlySpan<Vector3> c, Vector3 sunDirection, Vector3 sunIntensity, Vector3 n )
	{
		var visibility = Math.Clamp( c[3].X, 0, 1 );
		var lobe = DiffuseTable( Math.Clamp( Vector3.Dot( Direction( c[0] ), n ), -1, 1 ), Math.Clamp( c[3].Y, 0, 1 ) ) * c[1] + 0.25f * c[2];
		var sun = MathF.Max( Vector3.Dot( Direction( sunDirection ), n ), 0 ) * Vector3.Max( sunIntensity, Vector3.Zero ) * (visibility * visibility);
		var bounce = MathF.Max( Vector3.Dot( c[4], n ), 0 ) * c[5];
		return (lobe + sun + bounce) / MathF.PI;
	}

	// The same for a vMF LightProbe, its dominant light the analytic light.
	public static Vector3 IrradianceToward( LightProbe probe, Vector3 n ) => IrradianceToward( probe.Coefficients, probe.DominantDirection, probe.DominantIntensity, n );

	static Vector3 Direction( Vector3 v ) => v.LengthSquared() > 1e-12f ? Vector3.Normalize( v ) : Vector3.Zero;
}
