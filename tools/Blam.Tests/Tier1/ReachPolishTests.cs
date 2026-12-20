using Blam.Gen3;
using Blam.Gen3.Tags;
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
}
