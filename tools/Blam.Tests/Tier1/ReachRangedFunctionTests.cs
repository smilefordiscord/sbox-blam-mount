using Blam.Gen3.Tags;
using Xunit;

namespace Blam.Tests.Tier1;

// Reach's object function "ranged interpolation name" (+0x10): the value that blends a range curve's first curve into its range curve.
public sealed class ReachRangedFunctionTests
{
	// spartans.bipd / elite.bipd `light_frequency` (20_sword_slayer): periodic range curve, 0.8 at range 0 and 0.25 at range 1 for input 1.
	static readonly Gen3Function LightFrequency = new( Convert.FromHexString( "03350000000000000000803F000000000000000048E1FA3E0000003F280000000200000000004040000000009A99193ECDCC4C3F020000000000003F000000000000803E9A99993E" ) );

	static ObjectFunctionSet Spartan( string ranged ) => new( [
		new ObjectFunctionSet.Function( 0, "one", "light_frequency", "body_vitality", 0, LightFrequency, "" ) { RangedName = ranged },
	] );

	[Fact]
	public void CurveIsARangeCurve()
	{
		Assert.True( LightFrequency.IsRange );
		Assert.Equal( 0.8f, LightFrequency.Evaluate( 1, 0 ), 4 );
		Assert.Equal( 0.25f, LightFrequency.Evaluate( 1, 1 ), 4 );
	}

	[Theory]
	[InlineData( 1f, 0.25f )]
	[InlineData( 0.5f, 0.525f )]
	[InlineData( 0f, 0.8f )]
	public void RangedNameIsTheRangeInput( float shields, float expected )
	{
		float? Input( string name ) => name switch { "shield_vitality" => shields, "body_vitality" => 1, _ => null };
		var functions = Spartan( "shield_vitality" );
		Assert.Equal( expected, functions.Value( "light_frequency", Input ), 4 );
		var (value, active) = functions.Evaluate( "light_frequency", Input );
		Assert.Equal( expected, value, 4 );
		Assert.True( active );
	}

	[Fact]
	public void RangeInputIsClamped()
	{
		// An overshield reads above 1 and still takes the range curve alone.
		float? Input( string name ) => name switch { "shield_vitality" => 3, "body_vitality" => 1, _ => null };
		Assert.Equal( 0.25f, Spartan( "shield_vitality" ).Value( "light_frequency", Input ), 4 );
	}

	[Fact]
	public void RangedNameCanNameAFunction()
	{
		var functions = new ObjectFunctionSet( [
			new ObjectFunctionSet.Function( 0, "one", "light_frequency", "", 0, LightFrequency, "" ) { RangedName = "half_shields" },
			new ObjectFunctionSet.Function( 0, "shield_vitality", "half_shields", "", 0, Gen3Function.Empty, "" ),
		] );
		float? Input( string name ) => name == "shield_vitality" ? 0.5f : null;
		Assert.Equal( 0.525f, functions.Value( "light_frequency", Input ), 4 );
		Assert.Equal( 0.525f, functions.Evaluate( "light_frequency", Input ).Value, 4 );
	}

	[Fact]
	public void WithoutARangedNameTheRangeInputIsZero()
	{
		float? Input( string name ) => name switch { "shield_vitality" => 1, "body_vitality" => 1, _ => null };
		var functions = Spartan( "" );
		Assert.Equal( 0.8f, functions.Value( "light_frequency", Input ), 4 );
		Assert.Equal( 0.8f, functions.Evaluate( "light_frequency", Input ).Value, 4 );
	}

	[Fact]
	public void TurnOffWithStillApplies()
	{
		float? Input( string name ) => name switch { "shield_vitality" => 1, "body_vitality" => 0, _ => null };
		Assert.Equal( (0f, false), Spartan( "shield_vitality" ).Evaluate( "light_frequency", Input ) );
	}
}
