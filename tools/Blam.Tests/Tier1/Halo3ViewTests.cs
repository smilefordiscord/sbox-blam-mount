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

	[Theory]
	[InlineData( 0 )]
	[InlineData( 3 )]
	public void SharedEffectsAreVisibleToBothCameras( int mode )
	{
		Assert.True( EffectTag.VisibleInCamera( mode, true ) );
		Assert.True( EffectTag.VisibleInCamera( mode, false ) );
	}
}
