using System;
using System.Numerics;
using Blam.Halo3;
using Blam.Halo3.Tags;
using Xunit;

namespace Blam.Tests.Tier1;

// Reach preplaced decal UV clipping and Reach decorator sun visibility / shader types.
public sealed class ReachDecalAndDecoratorTests
{
	[Fact]
	public void PreplacedDecalClipClipsUnclippedTrianglesToUnitSquareAndMapsSprite()
	{
		// Quad covering [-1, 2] x [-1, 2] in both XY and UV, split into 2 triangles: only [0, 1] x [0, 1] should remain.
		var vertices = new GeometryVertices
		{
			Count = 4,
			Positions = [new( -1, -1, 0 ), new( 2, -1, 0 ), new( 2, 2, 0 ), new( -1, 2, 0 )],
			TexCoords = [new( -1, -1 ), new( 2, -1 ), new( 2, 2 ), new( -1, 2 )],
			Normals = [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ],
			Tangents = [Vector3.UnitX, Vector3.UnitX, Vector3.UnitX, Vector3.UnitX],
			Binormals = [Vector3.UnitY, Vector3.UnitY, Vector3.UnitY, Vector3.UnitY],
		};
		var decal = new PreplacedDecal( 0, null, 0, 0, Vector3.Zero, new Vector2( 0.25f, 0.5f ), new Vector2( 0.5f, 0.25f ), vertices, [0, 1, 2, 0, 2, 3] );
		var clipped = PreplacedDecals.Clip( decal );

		Assert.True( clipped.Count >= 6 && clipped.Count % 3 == 0 );
		var area = 0f;
		for ( var i = 0; i < clipped.Count; i += 3 )
		{
			var (a, b, c) = (clipped[i], clipped[i + 1], clipped[i + 2]);
			area += 0.5f * Vector3.Cross( b.Position - a.Position, c.Position - a.Position ).Length();
		}
		Assert.Equal( 1f, area, 4 );
		foreach ( var v in clipped )
		{
			Assert.InRange( v.Position.X, -1e-5f, 1 + 1e-5f );
			Assert.InRange( v.Position.Y, -1e-5f, 1 + 1e-5f );
			Assert.InRange( v.TexCoord.X, 0.25f - 1e-5f, 0.75f + 1e-5f );
			Assert.InRange( v.TexCoord.Y, 0.50f - 1e-5f, 0.75f + 1e-5f );
		}
	}

	[Fact]
	public void PreplacedDecalClipDropsTrianglesCompletelyOutsideUnitSquare()
	{
		var vertices = new GeometryVertices
		{
			Count = 3,
			Positions = [new( 2, 2, 0 ), new( 3, 2, 0 ), new( 2, 3, 0 )],
			TexCoords = [new( 2, 2 ), new( 3, 2 ), new( 2, 3 )],
		};
		var decal = new PreplacedDecal( 0, null, 0, 0, Vector3.Zero, Vector2.Zero, Vector2.One, vertices, [0, 1, 2] );
		Assert.Empty( PreplacedDecals.Clip( decal ) );
	}

	[Fact]
	public void ReachDecoratorSunCoversAllSevenShaderTypes()
	{
		var sun = new DecoratorSun( Vector3.UnitZ, new Vector3( 2f, 3f, 4f ) );
		var baseLight = new Vector3( 0.2f, 0.3f, 0.4f );
		var color1 = new Vector3( 1f, 0.5f, 0.25f );
		var lit = new DecoratorInstance( Vector3.Zero, Quaternion.Identity, 0, baseLight, 0.5f, SunVisibility: 1f, Color: color1 );
		var shaded = lit with { SunVisibility = 0f };
		var normal = Vector3.Normalize( new Vector3( 1, 0, 1 ) );
		var ndotl = normal.Z;

		// 0 wind_billboard, 1 static_billboard, 4 underwater: flat 0.65 / pi term when sunVis > 0.
		var flatExpected = baseLight + sun.Color * color1 * (0.65f / MathF.PI);
		foreach ( var sh in new[] { 0, 1, 4 } )
		{
			AssertClose( flatExpected, sun.LightReach( sh, lit, normal, normal, 1f, 0f ) );
			AssertClose( baseLight, sun.LightReach( sh, shaded, normal, normal, 1f, 0f ) );
		}

		// 2 mesh, 3 far_object: N.L / pi term using vertex normal.
		var meshExpected = baseLight + sun.Color * color1 * (ndotl / MathF.PI);
		foreach ( var sh in new[] { 2, 3 } )
		{
			AssertClose( meshExpected, sun.LightReach( sh, lit, normal, -Vector3.UnitZ, 1f, 0f ) );
			AssertClose( baseLight, sun.LightReach( sh, lit, -Vector3.UnitZ, Vector3.UnitZ, 1f, 0f ) );
		}

		// 5 volume, 6 wind_volume: radial offset for N.L / pi, then scaled by contrast.x + contrast.y * saturate(cos).
		var volumeBase = baseLight + sun.Color * color1 * (ndotl / MathF.PI);
		var contrastFactor = 1.0f - 0.8f * ndotl;
		foreach ( var sh in new[] { 5, 6 } )
		{
			AssertClose( volumeBase * contrastFactor, sun.LightReach( sh, lit, -Vector3.UnitZ, normal * 3f, 1.0f, -0.8f ) );
			AssertClose( baseLight * contrastFactor, sun.LightReach( sh, shaded, -Vector3.UnitZ, normal * 3f, 1.0f, -0.8f ) );
		}
	}

	[Fact]
	public void Halo3DecoratorSunUnchanged()
	{
		var sun = new DecoratorSun( Vector3.UnitZ, new Vector3( 1f, 0.8f, 0.6f ) );
		var instance = new DecoratorInstance( Vector3.Zero, Quaternion.Identity, 0, new Vector3( 0.5f, 0.5f, 0.5f ), Wind: 0.5f );

		AssertClose( instance.Light, sun.Light( 0, instance, Vector3.UnitZ, Vector3.UnitZ ) );
		AssertClose( instance.Light + sun.Color * 0.5f, sun.Light( DecoratorSetTag.SunShader, instance, Vector3.UnitZ, Vector3.UnitZ ) );
		AssertClose( instance.Light * 1.1f, sun.Light( DecoratorSetTag.ShadedShader, instance, Vector3.UnitZ, Vector3.UnitZ ) );
	}

	[Fact]
	public void ReachDecoratorSetAndLensFlareOffsetsAreConfigured()
	{
		var h3 = Gen3Game.Halo3.Offsets.DecoratorSet;
		Assert.Equal( 0.3f, h3.AlphaCutoff );
		Assert.False( h3.ReachShaders );
		Assert.Equal( -1, h3.Contrast );

		var reach = Gen3Game.HaloReach.Offsets.DecoratorSet;
		Assert.Equal( 0x60, reach.RenderFlags );
		Assert.Equal( 0x61, reach.RenderShader );
		Assert.Equal( 0x84, reach.Contrast );
		Assert.Equal( 0xB0, reach.MaxValidLod );
		Assert.Equal( 0.5f, reach.AlphaCutoff );
		Assert.True( reach.ReachShaders );

		var lens = Gen3Game.HaloReach.Offsets.LensFlare;
		Assert.True( lens.ReflectionFlagsIsByte );
		Assert.Equal( 0x2, lens.ReflectionBitmapIndex );
		Assert.Equal( 0x4, lens.ReflectionRotationOffset );
		Assert.Equal( 0x8, lens.ReflectionAxisOffset );
	}

	static void AssertClose( Vector3 expected, Vector3 actual )
	{
		Assert.Equal( expected.X, actual.X, 4 );
		Assert.Equal( expected.Y, actual.Y, 4 );
		Assert.Equal( expected.Z, actual.Z, 4 );
	}
}
