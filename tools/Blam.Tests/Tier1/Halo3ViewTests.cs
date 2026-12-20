using Blam.Halo3;
using Blam.Halo3.Tags;
using Xunit;

namespace Blam.Tests.Tier1;

public sealed class Halo3ViewTests
{
	[Theory]
	[InlineData( 49.097f, 38.774f )]
	[InlineData( 57.886f, 39.620f )]
	public void WeaponProjection( float worldVertical, float weaponVertical )
	{
		var scale = FirstPersonWeapon.ViewSpread( worldVertical );
		var effective = MathF.Atan( MathF.Tan( worldVertical * MathF.PI / 360 ) / scale ) * 360 / MathF.PI;
		Assert.InRange( MathF.Abs( effective - weaponVertical ), 0, 0.01f );
	}

	[Fact]
	public void ReachWeaponProjectionUses78DegreeReference()
	{
		// At Reach's 78 deg reference FOV (49.04 deg vertical), weapon vertical FOV is 49.04 * (0.6908 / 0.785) = 43.15 deg.
		var worldVertical = 0.785f * 2f * MathF.Atan( 0.75f * MathF.Tan( 39f * MathF.PI / 180f ) ) * 180f / MathF.PI;
		var scale = FirstPersonWeapon.ViewSpread( worldVertical, Gen3Game.HaloReach.ReferenceFovDegrees );
		var effective = MathF.Atan( MathF.Tan( worldVertical * MathF.PI / 360f ) / scale ) * 360f / MathF.PI;
		var expected = worldVertical * (0.6908f / 0.785f);
		Assert.InRange( MathF.Abs( effective - expected ), 0, 0.01f );
	}

	[Fact]
	public void ReachHudAnimationSamplesPositionAndMilliradians()
	{
		var anim = new HudAnimation( 2, false, 1000f, [], [], [(0f, 0.4f), (50f, 1.0f), (1000f, 1.0f)], [] )
		{
			Position = [(0f, 0f, 0f), (50f, -27f, 0f), (1000f, -27f, 0f)],
			IsReach = true,
		};
		var t = anim.SampleTimeMs( 0.025f, 0f );
		Assert.InRange( t, 24.99f, 25.01f );
		var (px, py) = anim.SamplePosition( t );
		Assert.InRange( px, -13.51f, -13.49f );
		Assert.Equal( 0f, py );
		Assert.InRange( anim.SampleAlpha( t ), 0.69f, 0.71f );

		var zero = anim with { InputSlot = 3 };
		Assert.Equal( 0f, zero.SampleTimeMs( 1f, 500f ) );
	}

	[Theory]
	[InlineData( 0 )]
	[InlineData( 3 )]
	public void SharedEffectsAreVisibleToBothCameras( int mode )
	{
		Assert.True( EffectTag.VisibleInCamera( mode, true ) );
		Assert.True( EffectTag.VisibleInCamera( mode, false ) );
	}
}
