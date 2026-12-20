namespace Blam.Halo3.Tags;

// Inside the namespace so these win over s&box's global vector types when this compiles into the mount.
using Vector2 = System.Numerics.Vector2;

// A damage response's (drdf) camera impulse and camera shake, from one of its classes (+0x0, 0xC0 each). Rotations are radians; functions are TransitionFunction / WaveFunction indices.
public sealed record DamageResponseCamera( float ImpulseDuration, int ImpulseFadeFunction, float ImpulseRotation, float ImpulsePushback, Vector2 ImpulseJitter,
	float ShakeDuration, int ShakeFalloffFunction, float ShakeRandomTranslation, float ShakeRandomRotation, int ShakeWobbleFunction, float ShakeWobblePeriod, float ShakeWobbleWeight )
{
	// The class that applies: "all" (type 2), else "shielded" (0) over "unshielded" (1); null for none.
	public static DamageResponseCamera Read( TagEntry drdf )
	{
		if ( drdf is null || drdf.Address == 0 )
			return null;
		TagView chosen = default;
		foreach ( var c in drdf.Data.Block( 0x0, 0xC0 ) )
		{
			var type = c.I16( 0x0 );
			if ( type == 2 ) { chosen = c; break; }
			if ( chosen.IsNull || type == 0 ) chosen = c;
		}
		if ( chosen.IsNull )
			return null;

		return new DamageResponseCamera( chosen.F32( 0x8C ), chosen.I16( 0x90 ), chosen.F32( 0x94 ), chosen.F32( 0x98 ), chosen.Vec2( 0x9C ),
			chosen.F32( 0xA4 ), chosen.I16( 0xA8 ), chosen.F32( 0xAC ), chosen.F32( 0xB0 ), chosen.I16( 0xB4 ), chosen.F32( 0xB8 ), chosen.F32( 0xBC ) );
	}
}
