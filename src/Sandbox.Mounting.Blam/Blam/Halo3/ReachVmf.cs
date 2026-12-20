using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using Blam.Halo3.Tags;

namespace Blam.Halo3;

// Inside the namespace so these win over s&box's global vector types when this compiles into the mount.
using Vector3 = System.Numerics.Vector3;
using Vector4 = System.Numerics.Vector4;

// Reach's baked light as dual-vMF bundles (docs/reach/lighting-vmf.md §3), carried in the records Halo 3's SH light already travels in.
// A vMF LightProbe holds Coefficients[0] = lobe direction, [1] = lobe colour, [2] = ambient, [3] = (analytic visibility, bandwidth, gel blend), the rest zero, and the analytic light (the sky's sun) as its dominant light.
// A vMF VertexLighting holds C0 = direction, C1 = lobe, C2 = ambient, C3 = (visibility, bandwidth, gel blend) and no intensity.
public static class ReachVmf
{
	// The analytic light id Reach gives a probe lit by the sky's sun; the low byte picks the sky.
	public const uint SkySunLight = 0xFFBEEF00;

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

	static float Half( TagView view, int field ) => (float)BitConverter.UInt16BitsToHalf( view.U16( field ) );

	// A probe as constant per-vertex lighting.
	public static VertexLighting Vertex( LightProbe probe )
	{
		var c = probe.Coefficients;
		return new VertexLighting( Vector3.Zero, c[0], c[1], c[2], c[3] );
	}

	// Format 6 per-vertex lighting with its buffer's HDR scale (Lbsp per-vertex buffer +0x02, a half): squared lobe and ambient times the scale, bandwidth 1, gel blend 1.
	public static VertexLighting[] PerVertex( IReadOnlyList<ReachVertexLighting> lit, float hdrScale, IReadOnlyList<Vector3> directions )
	{
		var result = new VertexLighting[lit.Count];
		for ( var i = 0; i < result.Length; i++ )
		{
			var v = lit[i];
			var direction = v.DirectionIndex < directions.Count ? directions[v.DirectionIndex] : Vector3.UnitZ;
			result[i] = new VertexLighting( Vector3.Zero, direction, v.Lobe * hdrScale, v.Ambient * hdrScale, new Vector3( v.Visibility, 1, 1 ) );
		}
		return result;
	}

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
}
