using Blam.Gen3;
using Blam.Gen3.Tags;
using Blam.Vehicles;
using Xunit;

namespace Blam.Tests.Tier1;

public sealed class ReachPolishTests
{
	[Fact]
	public void StructureBspLightingInfoGatesToReachOnly()
	{
		Assert.True( Gen3Game.Halo3.Offsets.Scenario.StructureBspLightingInfo < 0 );
		Assert.True( Gen3Game.Halo3Odst.Offsets.Scenario.StructureBspLightingInfo < 0 );
		Assert.Equal( 0x20, Gen3Game.HaloReach.Offsets.Scenario.StructureBspLightingInfo );
	}

	[Fact]
	public void SnapshottedReadersGainNoPublicProperties()
	{
		Assert.Null( typeof( FirstPersonWeapon ).GetProperty( "FunctionOverlays" ) );
		Assert.Null( typeof( ScenarioTag ).GetProperty( "StructureBspLightingInfo" ) );
	}

	[Fact]
	public void TagClassesMatchReachDefinitions()
	{
		Assert.Equal( "gldf", CheapLightTag.Class.ToString() );
		Assert.Equal( "term", TerminalTag.Class.ToString() );
		Assert.False( CheapLightTag.IsCheapLight( null ) );
		Assert.Null( TerminalTag.ReadReach( null ) );
		Assert.Null( ReachAnalyticLights.For( null ) );
	}

	[Fact]
	public void DamageResponseOffsetsRouteReachToCameraShake()
	{
		Assert.Equal( 0xC0, Gen3Game.Halo3.Offsets.DamageResponse.ClassSize );
		Assert.Equal( -1, Gen3Game.Halo3.Offsets.DamageResponse.CameraShakeReference );
		Assert.Equal( 0xC0, Gen3Game.Halo3Odst.Offsets.DamageResponse.ClassSize );
		Assert.Equal( -1, Gen3Game.Halo3Odst.Offsets.DamageResponse.CameraShakeReference );
		Assert.Equal( 0x84, Gen3Game.HaloReach.Offsets.DamageResponse.ClassSize );
		Assert.Equal( 0x58, Gen3Game.HaloReach.Offsets.DamageResponse.CameraShakeReference );
		Assert.Null( DamageResponseCamera.Read( null ) );
	}

	[Fact]
	public void VehicleRulesLookupIgnoresCase()
	{
		Assert.Same( HavokVehicleRules.Halo2, HavokVehicleRules.For( "Halo2" ) );
		Assert.Same( HavokVehicleRules.Reach, HavokVehicleRules.For( "HaloReach" ) );
		Assert.Same( HavokVehicleRules.Halo3, HavokVehicleRules.For( "Halo3" ) );
		Assert.Same( HavokVehicleRules.Halo3, HavokVehicleRules.For( "Halo3Odst" ) );
	}

	[Fact]
	public void DefensiveReaderHelpersRejectNullOrOutOfRangeInputs()
	{
		Assert.Equal( 0f, ScenarioTag.SoftSurfaceMaximumSink( null, 0 ) );
		Assert.Equal( 0f, ScenarioTag.SoftSurfaceMaximumSink( null, -1 ) );
		Assert.Equal( 0f, ScenarioTag.SoftSurfaceMaximumSink( null, 6 ) );
		Assert.False( RenderGeometry.IsRenderModelLive( null ) );
		Assert.Equal( 0, BitmapTag.ImageCount( default ) );
	}
}
