using Blam.Halo3;
using Xunit;

namespace Blam.Tests.Tier1;

public sealed class Halo3ProjectileTests
{
	[Theory]
	[InlineData( "immediately", true, true, true )]
	[InlineData( "after first bounce off floor", false, false, true )]
	[InlineData( "after first bounce off any surface", false, true, true )]
	[InlineData( "when at rest", false, false, false )]
	public void TimersRespectContactType( string start, bool flying, bool wall, bool floor )
	{
		var p = new WeaponProjectile { DetonationTimerStarts = start };
		Assert.Equal( flying, p.StartsTimer( false, false, false ) );
		Assert.Equal( wall, p.StartsTimer( true, false, false ) );
		Assert.Equal( floor, p.StartsTimer( true, true, false ) );
		Assert.True( p.StartsTimer( true, false, true ) );
		Assert.Equal( 0, p.Fuse( 0, false ) );
		p.Timer = [4, 2];
		p.ProjectileFlags = ["detonation maximum time if attached"];
		Assert.Equal( 2.5f, p.Fuse( 0.75f, false ) );
		Assert.Equal( 4, p.Fuse( 0.75f, true ) );
	}

	[Fact]
	public void ResponsesUseParentMaterialAndFilterByContactConditions()
	{
		var rule = new WeaponProjectile.Response {
			MaterialName = "metal", DefaultResponse = "impact (detonate)", PotentialResponse = "bounce",
			ChanceFraction = 0.5f, Between = [0, 40], And = [5, 10], ResponseFlags = ["never against units"]
		};
		var fallback = new WeaponProjectile.Response { MaterialName = "default_material" };
		var p = new WeaponProjectile { MaterialResponses = [fallback, rule] };
		Assert.Same( rule, p.Material( "steel", _ => "metal" ) );
		Assert.Same( fallback, p.Material( "circular", x => x ) );
		Assert.Same( fallback, p.Material( null, _ => null ) );
		Assert.Equal( "bounce", rule.Select( false, false, 5, 40, 0.49f ) );
		Assert.Equal( rule.DefaultResponse, rule.Select( false, false, 4, 40, 0 ) );
		Assert.Equal( rule.DefaultResponse, rule.Select( false, false, 8, 41, 0 ) );
		Assert.Equal( rule.DefaultResponse, rule.Select( false, false, 8, 35, 0.5f ) );
		Assert.Equal( rule.DefaultResponse, rule.Select( true, true, 8, 35, 0 ) );
	}

	[Fact]
	public void SpeedChangesOnlyInsideTheAccelerationRange()
	{
		var projectile = new WeaponProjectile { InitialVelocity = 40, FinalVelocity = 20, AccelerationRange = [2, 8] };
		Assert.Equal( 40, projectile.Speed( 1 ) );
		Assert.Equal( 30, projectile.Speed( 5 ) );
		Assert.Equal( 20, projectile.Speed( 10 ) );
		projectile.AccelerationRange = [0, 0];
		Assert.Equal( 40, projectile.Speed( 10 ) );
	}

	[Fact]
	public void FalloffRequiresTheFlagAndClampsToTheAirDamageRange()
	{
		var projectile = new WeaponProjectile { AirDamageRange = [2, 6] };
		Assert.Equal( 1, projectile.DamageScale( 10 ) );
		projectile.ProjectileFlags = ["damage scales based on distance"];
		Assert.Equal( 1, projectile.DamageScale( 1 ) );
		Assert.Equal( 0.75f, projectile.DamageScale( 3 ) );
		Assert.Equal( 0, projectile.DamageScale( 10 ) );
		projectile.AirDamageRange = [2, 2];
		Assert.Equal( 1, projectile.DamageScale( 2 ) );
	}

	[Fact]
	public void ConeSamplesEveryRingAndSectorOnce()
	{
		var cone = new WeaponProjectile.Cone { YawCount = 3, PitchCount = 5, DistributionExponent = 1, Spread = 7.5f };
		var samples = Enumerable.Range( 0, cone.Count ).Select( i => cone.Sample( i, 0.5f, 0.5f ) ).ToArray();
		Assert.Equal( 15, samples.Distinct().Count() );
		Assert.Equal( 5, samples.Select( s => s.Radius ).Distinct().Count() );
		Assert.Equal( 3, samples.Select( s => s.Azimuth ).Distinct().Count() );
		Assert.All( samples, s =>
		{
			Assert.InRange( s.Radius, 0, cone.Spread );
			Assert.InRange( s.Azimuth, 0, MathF.Tau );
		} );
		cone.DistributionExponent = 0;
		Assert.Equal( cone.Spread, cone.Sample( 0, 0.5f, 0.5f ).Radius );
	}

	[Fact]
	public void ReachResponsesFilterByTetherStateAndOrder()
	{
		var p = new WeaponProjectile
		{
			MaterialResponse =
			[
				new() { GlobalMaterialName = "default_material", Response = "impact (detonate)", ChanceFraction = 1, ResponseFlags = ["only against units (except giants)", "only when not tethered"] },
				new() { GlobalMaterialName = "default_material", Response = "bounce", ChanceFraction = 1, ParallelFriction = 0.42f, PerpendicularFriction = 0.42f },
			]
		};
		Assert.Equal( "impact (detonate)", p.MatchResponse( "hard_metal", _ => "default_material", true, true, false, 10, 80, 0, tethered: false ).Action );
		var tethered = p.MatchResponse( "hard_metal", _ => "default_material", true, true, false, 10, 80, 0, tethered: true );
		Assert.Equal( "bounce", tethered.Action );
		Assert.Equal( 0.42f, tethered.ParallelFriction );
	}
}
