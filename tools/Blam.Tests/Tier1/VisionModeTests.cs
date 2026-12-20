using System;
using System.Buffers.Binary;
using System.Numerics;
using Blam.Halo3;
using Blam.Halo3.Tags;
using Blam.Tests.Support;
using Xunit;

namespace Blam.Tests.Tier1;

public sealed class VisionModeTests
{
	[Fact]
	public void OffsetsGateVisrToOdstAndLeaveHalo3Off()
	{
		var h3 = Gen3Game.Halo3.Offsets.VisionMode;
		Assert.True( h3.RasterizerDefault < 0 );
		Assert.True( h3.ScenarioEffect < 0 );
		Assert.True( h3.ScenarioVisionMode < 0 );
		Assert.True( h3.ScenarioScavengerHunt < 0 );

		var odst = Gen3Game.Halo3Odst.Offsets.VisionMode;
		Assert.Equal( 0x88, odst.RasterizerDefault );
		Assert.Equal( 0x7B4, odst.ScenarioEffect );
		Assert.Equal( 0x7D4, odst.ScenarioVisionMode );
		Assert.Equal( 0x7F0, odst.ScenarioScavengerHunt );
	}

	[Fact]
	public void PingParamsAndClockRampAndWrapLikeOdst()
	{
		var ping = new VisionPingParams( 30f, 10f, 30f, 5f, 0f );
		Assert.Equal( 60f, ping.CycleDistance, 4 );
		Assert.Equal( 6f, ping.CycleTime, 4 );

		var state = new VisionModeState { Enabled = true };
		// 0 -> 1 ramp in 0.20s.
		state.Step( 0.10f, ping );
		Assert.Equal( 0.5f, state.Intensity, 4 );
		state.Step( 0.10f, ping );
		Assert.Equal( 1.0f, state.Intensity, 4 );

		// Initial sweep ceiling grows from 0 toward maxDistance during first cycle.
		var v0 = state.PingVector( ping, 30f );
		Assert.True( v0.Y > 0f && v0.Y < 30f );
		Assert.Equal( -1f / 30f, v0.Z, 5 );

		// Advance past 6.0s: wraps to 1 + frac so sweep ceiling stays clamped at maxDistance.
		var wrapped = false;
		for ( var i = 0; i < 60; i++ )
			wrapped |= state.Step( 0.10f, ping );
		Assert.True( wrapped );
		Assert.True( state.PingTime >= 1f && state.PingTime < 2f );
		var v1 = state.PingVector( ping, 30f );
		Assert.Equal( 30f, v1.Y, 4 );

		// Turn off: 1 -> 0 ramp in 0.80s, then ping resets to 0.
		state.Enabled = false;
		state.Step( 0.20f, ping );
		Assert.Equal( 0.75f, state.Intensity, 4 );
		for ( var i = 0; i < 10; i++ )
			state.Step( 0.10f, ping );
		Assert.Equal( 0f, state.Intensity, 4 );
		Assert.Equal( 0f, state.PingTime, 4 );
	}

	[Fact]
	public void OverbrightnessCompressesDistanceBelowOnePointFiveStops()
	{
		Assert.Equal( 30f, VisionModeState.EffectiveMaxDistance( 30f, 2.5f, -6f ), 4 );
		Assert.Equal( 30f, VisionModeState.EffectiveMaxDistance( 30f, 1.5f, -6f ), 4 );
		Assert.Equal( 5f, VisionModeState.EffectiveMaxDistance( 30f, -6f, -6f ), 4 );

		var mid = VisionModeState.EffectiveMaxDistance( 30f, -2.25f, -6f );
		Assert.Equal( 17.5f, mid, 3 );
	}

	[Fact]
	public void ScreenEffectOdstFieldsDoNotChangeSnapshotHash()
	{
		var a = new ScreenEffect { Name = "test", ExposureBoost = 3.5f, Desaturation = 0.5f, GammaEnhance = 0.35f, ColorFilter = new Vector3( 0.687f, 1f, 0.692f ) };
		var b = new ScreenEffect { Name = "test", ExposureBoost = 3.5f, Desaturation = 0.5f, GammaEnhance = 0.35f, ColorFilter = new Vector3( 0.687f, 1f, 0.692f ) };
		b.SetOdstFields( "flashlight_intensity", "", ConstantFunction( 1f ), 1f, null );

		Assert.Equal( StableHasher.Hash( a ), StableHasher.Hash( b ) );
		Assert.Equal( "flashlight_intensity", b.GetInputVariable() );
		Assert.Equal( 1f, b.GetVisionMode() );
		Assert.Equal( 1f, b.GetObjectFalloff().Evaluate( 0.5f, 0f ) );
	}

	[Fact]
	public void PlacementNameAndBipedAllegianceClassifyCleanly()
	{
		Assert.Equal( "sh_h100_000_001", VisionModeTag.ExtractPlacementName( "helmet_clue (sh_h100_000_001)" ) );
		Assert.Equal( "plain_name", VisionModeTag.ExtractPlacementName( "plain_name" ) );

		Assert.Equal( VisionModeTag.CategoryEnemy, VisionModeTag.ClassifyBipedName( "brute_captain (sq_brutes_0)" ) );
		Assert.Equal( VisionModeTag.CategoryEnemy, VisionModeTag.ClassifyBipedName( "jackal_sniper" ) );
		Assert.Equal( VisionModeTag.CategoryAlly, VisionModeTag.ClassifyBipedName( "odst_recon" ) );
		Assert.Equal( VisionModeTag.CategoryAlly, VisionModeTag.ClassifyBipedName( "civilian_police" ) );
		Assert.Equal( VisionModeTag.CategoryItem, VisionModeTag.ClassifyBipedName( "unknown_biped" ) );
	}

	static Halo3Function ConstantFunction( float value )
	{
		var bytes = new byte[0x20];
		bytes[0] = Halo3Function.Constant;
		BinaryPrimitives.WriteSingleLittleEndian( bytes.AsSpan( 4 ), value );
		BinaryPrimitives.WriteSingleLittleEndian( bytes.AsSpan( 8 ), value );
		return new Halo3Function( bytes );
	}
}
