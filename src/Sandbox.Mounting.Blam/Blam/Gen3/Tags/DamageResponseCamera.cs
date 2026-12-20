using System;

namespace Blam.Gen3.Tags;

// Inside the namespace so these win over s&box's global vector types when this compiles into the mount.
using Vector2 = System.Numerics.Vector2;

// Per-game layout of damage_response_definition (drdf) classes; defaults are Halo 3 and ODST.
public sealed record DamageResponseOffsets
{
	public int ClassSize { get; init; } = 0xC0;

	// Offset of Reach's camera_shake (csdt) tag reference inside a drdf class, or -1 where impulse and shake sit inline.
	public int CameraShakeReference { get; init; } = -1;
}

// A damage response's (drdf) camera impulse and camera shake, inline in Halo 3/ODST (+0x8C..+0xBC) or via Reach's camera_shake (csdt) tag.
public sealed record DamageResponseCamera( float ImpulseDuration, int ImpulseFadeFunction, float ImpulseRotation, float ImpulsePushback, Vector2 ImpulseJitter,
	float ShakeDuration, int ShakeFalloffFunction, float ShakeRandomTranslation, float ShakeRandomRotation, int ShakeWobbleFunction, float ShakeWobblePeriod, float ShakeWobbleWeight )
{
	static readonly TagClass CameraShakeClass = new( "csdt" );

	// The class that applies: "all" (type 2), else "shielded" (0) over "unshielded" (1); null for none.
	public static DamageResponseCamera Read( TagEntry drdf )
	{
		if ( drdf is null || drdf.Address == 0 )
			return null;
		if ( drdf.Class == CameraShakeClass )
			return ReadCameraShake( drdf.Data );

		var at = drdf.Cache.Game.Offsets.DamageResponse;
		TagView chosen = default;
		foreach ( var c in drdf.Data.Block( 0x0, at.ClassSize ) )
		{
			var type = c.I16( 0x0 );
			if ( type == 2 ) { chosen = c; break; }
			if ( chosen.IsNull || type == 0 ) chosen = c;
		}
		if ( chosen.IsNull )
			return null;

		if ( at.CameraShakeReference >= 0 )
		{
			var shake = chosen.Reference( at.CameraShakeReference );
			return shake is { Address: not 0 } ? ReadCameraShake( shake.Data ) : null;
		}

		return new DamageResponseCamera( chosen.F32( 0x8C ), chosen.I16( 0x90 ), chosen.F32( 0x94 ), chosen.F32( 0x98 ), chosen.Vec2( 0x9C ),
			chosen.F32( 0xA4 ), chosen.I16( 0xA8 ), chosen.F32( 0xAC ), chosen.F32( 0xB0 ), chosen.I16( 0xB4 ), chosen.F32( 0xB8 ), chosen.F32( 0xBC ) );
	}

	// Reach camera_shake (csdt): impulse (+0x00 duration, +0x04 curve, +0x18 rot, +0x1C push, +0x20 jitter) and shake (+0x28 duration, +0x2C curve, +0x40 trans, +0x44 rot, +0x48 wobble period, +0x4C weight, +0x50 wave).
	internal static DamageResponseCamera ReadCameraShake( TagView d )
	{
		if ( d.IsNull )
			return null;

		return new DamageResponseCamera( d.F32( 0x00 ), FadeIndex( d, 0x04 ), d.F32( 0x18 ), d.F32( 0x1C ), d.Vec2( 0x20 ),
			d.F32( 0x28 ), FadeIndex( d, 0x2C ), d.F32( 0x40 ), d.F32( 0x44 ), d.I16( 0x50 ), d.F32( 0x48 ), d.F32( 0x4C ) );
	}

	// Maps a Reach camera_shake Gen3Function fade curve onto the closest TransitionFunction index (0 linear, 1 late, 2 very late, 3 early, 4 very early, 6 zero, 7 one).
	internal static int FadeIndex( TagView d, int offset )
	{
		var bytes = d.Data( offset );
		if ( bytes.Length < 0x20 )
			return 0;

		var fn = new Gen3Function( bytes.ToArray() );
		if ( fn.IsEmpty )
			return 0;

		var mid = Math.Clamp( fn.Evaluate( 0.5f ), 0f, 1f );
		var end = Math.Clamp( fn.Evaluate( 0.95f ), 0f, 1f );
		var start = Math.Clamp( fn.Evaluate( 0.05f ), 0f, 1f );
		if ( mid >= 0.95f && end >= 0.95f ) return 7;
		if ( mid <= 0.05f && start <= 0.05f ) return 6;
		if ( mid >= 0.78f ) return 2;
		if ( mid >= 0.60f ) return 1;
		if ( mid <= 0.15f ) return 4;
		if ( mid <= 0.37f ) return 3;
		return 0;
	}
}
