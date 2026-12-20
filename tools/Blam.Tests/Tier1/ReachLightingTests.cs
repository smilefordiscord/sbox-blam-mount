using System;
using System.Buffers.Binary;
using System.Numerics;
using Blam.Gen3;
using Blam.Gen3.Tags;
using Blam.Tests.Support;
using Xunit;

namespace Blam.Tests.Tier1;

// Reach's vMF light records, fog table constants and composite grading against the worked 20_sword_slayer numbers in docs/reach/fog-composite.md §6.
public sealed class ReachLightingTests
{
	static readonly AtmosphereFogTag SwordSlayerFog = new( -15, 0.008f,
		new FogLayer( 0, 5555, 0.15f, 1414, new Vector3( 0.198378f, 0.333432f, 0.336222f ) ),
		new FogLayer( -30, 60, 40, 30, new Vector3( 0.255070f, 0.349270f, 0.361349f ) ),
		new Vector3( -0.195043f, -0.232443f, 0.622129f ), new Vector3( 6.51624f, 4.87375f, 2.98980f ), 1, 30, 2, 0 );

	[Fact]
	public void FogConstantsMatchSwordSlayerMidAtrium()
	{
		var c = ReachFogConstants.Build( SwordSlayerFog, 27.4f );
		Assert.Equal( 2.486f, c.Lut0.Z, 2 );
		Assert.Equal( 5555f, c.Lut0.W, 2 );
		Assert.Equal( 3.083476f, c.Lut1.X, 3 );
		Assert.Equal( 7.656807f, c.Lut1.Y, 3 );
		Assert.Equal( 27.4f, c.Lut1.Z, 3 );
		Assert.Equal( 30f, c.Lut1.W, 3 );
		Assert.Equal( 0.130603f, c.Lut2.X, 4 );
		Assert.Equal( 1.624558f, c.Lut2.Y, 3 );
		Assert.Equal( 1.51750, c.Fog0.W, 1e-4 );
		Assert.Equal( -0.51901, c.Fog1.W, 1e-4 );
		Assert.Equal( 0.0015f, c.Atm0.W, 6 );
		Assert.Equal( 0.4f, c.Atm2.W, 6 );
		Assert.True( c.HasFogLight );
	}

	[Fact]
	public void FogEvaluatesSwordSlayerAcrossTheAtrium()
	{
		var camera = new Vector3( 0, 0, 27.4f );
		var c = ReachFogConstants.Build( SwordSlayerFog, camera.Z );

		var (near, nearT) = c.Evaluate( new Vector3( 10, 0, 27.4f ), camera );
		Assert.Equal( 1f, nearT, 3 );
		Assert.True( near.Length() < 1e-3f );

		var (across, acrossT) = c.Evaluate( new Vector3( 30, 0, 27.4f ), camera );
		// The doc's inscatter is the table's (half floats, 256 texels), within 2e-4 of the function itself.
		Assert.Equal( 0.9668, acrossT, 2e-4 );
		Assert.Equal( 0.0073, across.X, 2e-4 );
		Assert.Equal( 0.0113, across.Y, 2e-4 );
		Assert.Equal( 0.0115, across.Z, 2e-4 );

		var (_, farT) = c.Evaluate( new Vector3( 80, 0, 27.4f ), camera );
		Assert.Equal( 0.8869, farT, 2e-4 );
	}

	[Fact]
	public void GradingMatrixIsSwordSlayersSquareRootedTint()
	{
		var grading = ReachGrading.Neutral.Add( ReachGrading.Neutral with { TintMultiply = new Vector3( 0.896269f, 0.913099f, 1 ), AdditiveNoise = 0.022f }, 1 );
		var m = grading.ColorMatrix();
		Assert.Equal( 1f, grading.Gamma, 6 );
		Assert.Equal( 0.022f, grading.AdditiveNoise, 6 );
		var expected = new[] { new Vector4( 0.946715f, 0, 0, 0 ), new Vector4( 0, 0.955562f, 0, 0 ), new Vector4( 0, 0, 1, 0 ) };
		for ( var r = 0; r < 3; r++ )
			Assert.True( Vector4.Distance( expected[r], m[r] ) < 1e-4f, $"row {r}: {m[r]}" );
	}

	[Fact]
	public void GradingTakesTheWeakestTintAndStrongestValues()
	{
		var a = ReachGrading.Neutral with { TintMultiply = new Vector3( 0.5f, 1, 1 ), GammaIncrease = 0.2f };
		var b = ReachGrading.Neutral with { TintMultiply = new Vector3( 1, 0.25f, 1 ), GammaIncrease = 0.1f };
		var g = ReachGrading.Neutral.Add( a, 1 ).Add( b, 0.5f );
		Assert.Equal( new Vector3( 0.5f, 0.625f, 1 ), g.TintMultiply );
		Assert.Equal( 1.2f, g.Gamma, 5 );
	}

	[Fact]
	public void VmfProbeWithoutAnalyticLightHasNoVisibilityOrSun()
	{
		var probe = ReachVmf.Probe( new Vector4( 0, 0, 1, 0.8f ), new Vector4( 1, 2, 3, 0.6f ), Vector4.Zero, new Vector4( 0.1f, 0.2f, 0.3f, 0 ), false, Vector3.UnitX, Vector3.One );
		Assert.Equal( Vector3.UnitZ, probe.Coefficients[0] );
		Assert.Equal( new Vector3( 1, 2, 3 ), probe.Coefficients[1] );
		Assert.Equal( new Vector3( 0.1f, 0.2f, 0.3f ), probe.Coefficients[2] );
		Assert.Equal( new Vector3( 0, 0.6f, 0 ), probe.Coefficients[3] );
		Assert.Equal( Vector3.Zero, probe.DominantIntensity );

		var lit = ReachVmf.Probe( new Vector4( 0, 0, 1, 0.8f ), new Vector4( 1, 2, 3, 0.6f ), Vector4.Zero, Vector4.Zero, true, Vector3.UnitX, Vector3.One );
		Assert.Equal( new Vector3( 0.8f, 0.6f, 1 ), lit.Coefficients[3] );
		Assert.Equal( Vector3.UnitX, lit.DominantDirection );
	}

	[Fact]
	public void PerVertexVmfScalesLobeAndAmbientAndLooksUpTheDirection()
	{
		var directions = new[] { Vector3.UnitZ, Vector3.UnitX };
		var lit = ReachVmf.PerVertex( [new ReachVertexLighting( 1, 4f / 9f, new Vector3( 1, 0.5f, 0 ), new Vector3( 0.25f, 0, 1 ) )], 2, directions );
		Assert.Equal( Vector3.UnitX, lit[0].C0 );
		Assert.Equal( new Vector3( 2, 1, 0 ), lit[0].C1 );
		Assert.Equal( new Vector3( 0.5f, 0, 2 ), lit[0].C2 );
		Assert.Equal( new Vector3( 4f / 9f, 1, 1 ), lit[0].C3 );
		Assert.Equal( Vector3.Zero, lit[0].Intensity );

		var unlit = ReachVmf.PerVertex( [new ReachVertexLighting( 1, 1, Vector3.One, Vector3.One )], 1, directions, analytic: false );
		Assert.Equal( new Vector3( 0, 1, 1 ), unlit[0].C3 );
	}

	[Fact]
	public void SkySunIdsAreTheBeefWordWithAnySkyIndex()
	{
		Assert.True( ReachVmf.IsSkySun( ReachVmf.SkySunLight ) );
		Assert.True( ReachVmf.IsSkySun( 0xFFBEEF01 ) );
		Assert.False( ReachVmf.IsSkySun( 0 ) );
		Assert.False( ReachVmf.IsSkySun( 0xFF000072 ) );
		Assert.Equal( 1f, ReachVmf.NoAnalyticLight.Intensity.X );
	}

	[Fact]
	public void ClusterFogPicksItsPaletteEntryElseTheFirst()
	{
		var interior = SwordSlayerFog with { DistanceBias = 0 };
		AtmosphereFogTag[] palette = [SwordSlayerFog, interior];
		Assert.Same( interior, AtmosphereFogTag.ForCluster( palette, 1 ) );
		Assert.Same( SwordSlayerFog, AtmosphereFogTag.ForCluster( palette, 0 ) );
		Assert.Same( SwordSlayerFog, AtmosphereFogTag.ForCluster( palette, -1 ) );
		Assert.Same( SwordSlayerFog, AtmosphereFogTag.ForCluster( palette, 2 ) );
		Assert.Same( interior, AtmosphereFogTag.ForCluster( [null, interior], -1 ) );
		Assert.Null( AtmosphereFogTag.ForCluster( [], 0 ) );
	}

	[Fact]
	public void TransientReachScreenEffectComposesOnTopOfGlobalGrading()
	{
		var global = ReachGrading.Neutral.Add( ReachGrading.Neutral with
		{
			ExposureBoost = 0.5f,
			TintMultiply = new Vector3( 0.896269f, 0.913099f, 1 ),
			AdditiveNoise = 0.022f,
		}, 1 );

		var flash = new ScreenEffect
		{
			Name = "grenade_flash",
			Flags = 0,
			MaximumDistance = 5f,
			DistanceFalloff = ConstantFunction( 0.5f ),
			Lifetime = 0.35f,
			TimeFalloff = ConstantFunction( 1f ),
			AngleFalloff = ConstantFunction( 1f ),
			ExposureBoost = 10f,
			ContrastEnhance = 1f,
			GammaEnhance = 2f,
			ColorFilter = new Vector3( 0.81f, 0.33f, 0.08f ),
		};
		flash.SetReachFields( delay: 0.1f, reachEnabled: true, exposureDarken: 0.4f, darknessNoise: 0.2f, additiveNoise: 0.01f );

		// Before delay and after delay + lifetime: ignored.
		Assert.Equal( global, global.AddElement( flash, 2f, 0f, 0.05f, attached: false ) );
		Assert.Equal( global, global.AddElement( flash, 2f, 0f, 0.5f, attached: false ) );

		// Beyond maximum distance without allow-outside or global flag: ignored.
		Assert.Equal( global, global.AddElement( flash, 6f, 0f, 0.2f, attached: false ) );

		// Inside delay..delay+lifetime and radius: weight 0.5 folds into global by max/min.
		var composed = global.AddElement( flash, 2f, 0f, 0.2f, attached: false );
		Assert.Equal( 5f, composed.ExposureBoost, 5 );
		Assert.Equal( 0.2f, composed.ExposureDarken, 5 );
		Assert.Equal( 4.8f, composed.ExposureStops, 5 );
		Assert.Equal( 0.5f, composed.Contrast, 5 );
		Assert.Equal( 2f, composed.Gamma, 5 );
		Assert.Equal( 0.1f, composed.DarknessNoise, 5 );
		Assert.Equal( 0.022f, composed.AdditiveNoise, 5 );
		Assert.Equal( 0.896269f, composed.TintMultiply.X, 5 );
		Assert.Equal( 0.665f, composed.TintMultiply.Y, 5 );
		Assert.Equal( 0.54f, composed.TintMultiply.Z, 5 );

		// Matrix carries both the combined tint and contrast (c^2 = 0.25, scale = 2, offset = -0.25).
		var m = composed.ColorMatrix();
		Assert.Equal( MathF.Sqrt( 0.896269f ) * 2f, m[0].X, 4 );
		Assert.Equal( MathF.Sqrt( 0.665f ) * 2f, m[1].Y, 4 );
		Assert.Equal( MathF.Sqrt( 0.54f ) * 2f, m[2].Z, 4 );
		Assert.Equal( -0.25f, m[0].W, 5 );
	}

	[Fact]
	public void ReachScreenEffectRespectsEnableAndCameraFlags()
	{
		var disabled = new ScreenEffect
		{
			MaximumDistance = 5f,
			DistanceFalloff = ConstantFunction( 1f ),
			Lifetime = 1f,
			TimeFalloff = ConstantFunction( 1f ),
			AngleFalloff = ConstantFunction( 1f ),
			ExposureBoost = 4f,
			ColorFilter = new Vector3( 0.2f, 0.2f, 0.2f ),
		};
		disabled.SetReachFields( 0, reachEnabled: false, 0, 0, 0 );
		Assert.Equal( ReachGrading.Neutral, ReachGrading.Neutral.AddElement( disabled, 1f, 0f, 0.1f, attached: false ) );

		// Bit 5 (0x20) ignores radius and distance/angle falloffs.
		var globalFlag = new ScreenEffect
		{
			Flags = 0x20,
			MaximumDistance = 1f,
			DistanceFalloff = ConstantFunction( 0f ),
			Lifetime = 0f,
			TimeFalloff = ConstantFunction( 1f ),
			AngleFalloff = ConstantFunction( 0f ),
			ColorFilter = new Vector3( 0.5f, 1f, 1f ),
		};
		globalFlag.SetReachFields( 0, reachEnabled: true, 0, 0, 0 );
		Assert.Equal( 0.5f, ReachGrading.Neutral.AddElement( globalFlag, 100f, 3f, 0.1f, attached: false ).TintMultiply.X, 5 );

		// Bit 3 (0x08) requires an attached first-person view.
		var fpOnly = new ScreenEffect
		{
			Flags = 0x08,
			MaximumDistance = 5f,
			DistanceFalloff = ConstantFunction( 1f ),
			Lifetime = 1f,
			TimeFalloff = ConstantFunction( 1f ),
			AngleFalloff = ConstantFunction( 1f ),
			ExposureBoost = 2f,
			ColorFilter = Vector3.One,
		};
		fpOnly.SetReachFields( 0, reachEnabled: true, 0, 0, 0 );
		Assert.Equal( 0f, ReachGrading.Neutral.AddElement( fpOnly, 0f, 0f, 0.1f, attached: false, firstPerson: false ).ExposureBoost, 5 );
		Assert.Equal( 0f, ReachGrading.Neutral.AddElement( fpOnly, 0f, 0f, 0.1f, attached: true, firstPerson: false ).ExposureBoost, 5 );
		Assert.Equal( 2f, ReachGrading.Neutral.AddElement( fpOnly, 0f, 0f, 0.1f, attached: true, firstPerson: true ).ExposureBoost, 5 );
	}

	[Fact]
	public void ReachScreenEffectRoutesFirstThirdPersonUnattachedAndOwnerFlags()
	{
		ScreenEffect Make( uint flags, float maxDistance = 5f )
		{
			var e = new ScreenEffect
			{
				Flags = flags,
				MaximumDistance = maxDistance,
				DistanceFalloff = ConstantFunction( 1f ),
				Lifetime = 1f,
				TimeFalloff = ConstantFunction( 1f ),
				AngleFalloff = ConstantFunction( 1f ),
				ExposureBoost = 2f,
				ColorFilter = Vector3.One,
			};
			e.SetReachFields( 0, reachEnabled: true, 0, 0, 0 );
			return e;
		}

		// First person (0x08, e.g. health_pickup and coop_teleport): local attached owner in 1P only.
		var fp = Make( 0x08 );
		Assert.Equal( 2f, ReachGrading.Neutral.AddElement( fp, 0f, 0f, 0.1f, attached: true, firstPerson: true, ownedByLocal: true ).ExposureBoost, 5 );
		Assert.Equal( 0f, ReachGrading.Neutral.AddElement( fp, 0f, 0f, 0.1f, attached: true, firstPerson: false, ownedByLocal: true ).ExposureBoost, 5 );
		Assert.Equal( 0f, ReachGrading.Neutral.AddElement( fp, 0f, 0f, 0.1f, attached: true, firstPerson: true, ownedByLocal: false ).ExposureBoost, 5 );
		Assert.Equal( 0f, ReachGrading.Neutral.AddElement( fp, 0f, 0f, 0.1f, attached: false, firstPerson: true, ownedByLocal: true ).ExposureBoost, 5 );

		// Third person (0x10): local attached owner in 3P only.
		var tp = Make( 0x10 );
		Assert.Equal( 0f, ReachGrading.Neutral.AddElement( tp, 0f, 0f, 0.1f, attached: true, firstPerson: true, ownedByLocal: true ).ExposureBoost, 5 );
		Assert.Equal( 2f, ReachGrading.Neutral.AddElement( tp, 0f, 0f, 0.1f, attached: true, firstPerson: false, ownedByLocal: true ).ExposureBoost, 5 );
		Assert.Equal( 0f, ReachGrading.Neutral.AddElement( tp, 0f, 0f, 0.1f, attached: true, firstPerson: false, ownedByLocal: false ).ExposureBoost, 5 );

		// Unattached (0x04): unattached instances and viewers other than the attached owner.
		var unattached = Make( 0x04 );
		Assert.Equal( 2f, ReachGrading.Neutral.AddElement( unattached, 0f, 0f, 0.1f, attached: false, firstPerson: true, ownedByLocal: false ).ExposureBoost, 5 );
		Assert.Equal( 2f, ReachGrading.Neutral.AddElement( unattached, 0f, 0f, 0.1f, attached: true, firstPerson: true, ownedByLocal: false ).ExposureBoost, 5 );
		Assert.Equal( 0f, ReachGrading.Neutral.AddElement( unattached, 0f, 0f, 0.1f, attached: true, firstPerson: true, ownedByLocal: true ).ExposureBoost, 5 );
		Assert.Equal( 0f, ReachGrading.Neutral.AddElement( unattached, 0f, 0f, 0.1f, attached: true, firstPerson: false, ownedByLocal: true ).ExposureBoost, 5 );

		// Only affects attached object (0x40) with no view bits: attached owner in 1P or 3P, never other viewers.
		var ownerOnly = Make( 0x40 );
		Assert.Equal( 2f, ReachGrading.Neutral.AddElement( ownerOnly, 0f, 0f, 0.1f, attached: true, firstPerson: true, ownedByLocal: true ).ExposureBoost, 5 );
		Assert.Equal( 2f, ReachGrading.Neutral.AddElement( ownerOnly, 0f, 0f, 0.1f, attached: true, firstPerson: false, ownedByLocal: true ).ExposureBoost, 5 );
		Assert.Equal( 0f, ReachGrading.Neutral.AddElement( ownerOnly, 0f, 0f, 0.1f, attached: true, firstPerson: true, ownedByLocal: false ).ExposureBoost, 5 );
		Assert.Equal( 0f, ReachGrading.Neutral.AddElement( ownerOnly, 0f, 0f, 0.1f, attached: false, firstPerson: true, ownedByLocal: true ).ExposureBoost, 5 );

		// Reach object_spawn_bipeds[0] (0x4A: outside radius | first person | owner only).
		var spawn = Make( 0x4A, maxDistance: 1f );
		Assert.Equal( 2f, ReachGrading.Neutral.AddElement( spawn, 50f, 0f, 0.1f, attached: true, firstPerson: true, ownedByLocal: true ).ExposureBoost, 5 );
		Assert.Equal( 0f, ReachGrading.Neutral.AddElement( spawn, 50f, 0f, 0.1f, attached: true, firstPerson: false, ownedByLocal: true ).ExposureBoost, 5 );
		Assert.Equal( 0f, ReachGrading.Neutral.AddElement( spawn, 50f, 0f, 0.1f, attached: true, firstPerson: true, ownedByLocal: false ).ExposureBoost, 5 );

		// Reach sniper_vision / night_vision / body_damage / out_of_bounds (0x78: 1P | 3P | no falloffs | owner only).
		var visor = Make( 0x78, maxDistance: 1f );
		Assert.Equal( 2f, ReachGrading.Neutral.AddElement( visor, 50f, 3f, 0.1f, attached: true, firstPerson: true, ownedByLocal: true ).ExposureBoost, 5 );
		Assert.Equal( 2f, ReachGrading.Neutral.AddElement( visor, 50f, 3f, 0.1f, attached: true, firstPerson: false, ownedByLocal: true ).ExposureBoost, 5 );
		Assert.Equal( 0f, ReachGrading.Neutral.AddElement( visor, 0f, 0f, 0.1f, attached: true, firstPerson: true, ownedByLocal: false ).ExposureBoost, 5 );
		Assert.Equal( 0f, ReachGrading.Neutral.AddElement( visor, 0f, 0f, 0.1f, attached: false, firstPerson: true, ownedByLocal: true ).ExposureBoost, 5 );

		// Halo 3 uses 0x04 (first person) and 0x08 (third person); unflagged Halo 3 effects stay unrestricted.
		var h3Unflagged = new ScreenEffect { Flags = 0 };
		Assert.True( h3Unflagged.MatchesView( attached: false, firstPerson: false, ownedByLocal: false ) );
		var h3Fp = new ScreenEffect { Flags = 0x04 };
		Assert.True( h3Fp.MatchesView( attached: true, firstPerson: true, ownedByLocal: true ) );
		Assert.False( h3Fp.MatchesView( attached: true, firstPerson: false, ownedByLocal: true ) );
		Assert.False( h3Fp.MatchesView( attached: true, firstPerson: true, ownedByLocal: false ) );
		var h3Tp = new ScreenEffect { Flags = 0x08 };
		Assert.True( h3Tp.MatchesView( attached: true, firstPerson: false, ownedByLocal: true ) );
		Assert.False( h3Tp.MatchesView( attached: true, firstPerson: true, ownedByLocal: true ) );

		// ODST carries Reach's u16 flag bits in the lower word (e.g. 0x30008 = FirstPerson).
		var odstFp = new ScreenEffect { Flags = 0x30008 };
		odstFp.SetOdstFields( "", "", Gen3Function.Empty, 0f, null );
		Assert.True( odstFp.MatchesView( attached: true, firstPerson: true, ownedByLocal: true ) );
		Assert.False( odstFp.MatchesView( attached: true, firstPerson: false, ownedByLocal: true ) );
		Assert.False( odstFp.MatchesView( attached: true, firstPerson: true, ownedByLocal: false ) );
	}

	[Fact]
	public void FurStencilMaterialModeMapsToStencilBuilder()
	{
		Assert.Equal( "stencil", Gen3MaterialModes.Builder( "fur_stencil" ) );
		Assert.Equal( "standard", Gen3MaterialModes.Builder( "fur" ) );
		Assert.Equal( 12, Gen3MaterialModes.AlbedoMode( "fur_multilayer" ) );
	}

	[Fact]
	public void ScreenEffectReachFieldsDoNotChangeSnapshotHash()
	{
		var a = new ScreenEffect { Name = "test", ExposureBoost = 3.5f, Desaturation = 0.5f, GammaEnhance = 0.35f, ColorFilter = new Vector3( 0.8f, 0.5f, 0.2f ) };
		var b = new ScreenEffect { Name = "test", ExposureBoost = 3.5f, Desaturation = 0.5f, GammaEnhance = 0.35f, ColorFilter = new Vector3( 0.8f, 0.5f, 0.2f ) };
		b.SetReachFields( 0.25f, true, 0.5f, 0.1f, 0.022f );

		Assert.Equal( StableHasher.Hash( a ), StableHasher.Hash( b ) );
		Assert.Equal( 0.25f, b.GetDelay() );
		Assert.True( b.IsReachEnabled() );
	}

	static Gen3Function ConstantFunction( float value )
	{
		var bytes = new byte[0x20];
		bytes[0] = Gen3Function.Constant;
		BinaryPrimitives.WriteSingleLittleEndian( bytes.AsSpan( 4 ), value );
		BinaryPrimitives.WriteSingleLittleEndian( bytes.AsSpan( 8 ), value );
		return new Gen3Function( bytes );
	}
}
