using System;
using System.Collections.Generic;
using Blam.Halo3.TagData;

namespace Blam.Halo3;

// How to find the multiplayer Spartan among matg's player representations; defaults are Halo 3's.
public sealed record PlayerRepresentationOffsets
{
	// Halo 3 and ODST tag each representation's model (+0x04, 0 Spartan) and class (+0x05, 1 multiplayer); Reach has neither and lists its Spartan first.
	public bool ModelAndClass { get; init; } = true;

	public int FirstPersonHands { get; init; } = 0x08;
}

internal static class PlayerRepresentation
{
	// matg player representations include the campaign Chief and Forge monitor too.
	public static TagView Spartan( CacheFile cache )
	{
		if ( cache.Globals is not { Address: not 0 } globals ) return default;
		var players = cache.Layouts.Globals.Field( "player representation" );
		var rule = cache.Game.Offsets.PlayerRepresentation;
		foreach ( var player in globals.Data.Block( players.Offset, players.Struct.Size ) )
			if ( !rule.ModelAndClass || (player.U8( 4 ) == 0 && player.U8( 5 ) == 1) ) // model Spartan, class multiplayer
				return player;
		return default;
	}

	// The multiplayer Spartan's first-person arms (a render model), or null.
	public static TagEntry SpartanArms( CacheFile cache ) =>
		Spartan( cache ) is { IsNull: false } player ? player.Reference( cache.Game.Offsets.PlayerRepresentation.FirstPersonHands ) : null;

	// The multiplayer Spartan's biped, or null.
	public static TagEntry SpartanUnit( CacheFile cache ) =>
		Spartan( cache ) is { IsNull: false } player ? player.Reference( cache.Layouts.Globals.Field( "player representation" ).Struct.Offset( "third person unit" ) ) : null;
}

// The multiplayer Spartan's vitality and the two columns of the damage table that affect it.
// Stun times are seconds, velocities fractions of full vitality per second, width in world units.
public sealed class PlayerDamage
{
	public float MaximumVitality { get; }
	public float MaximumShieldVitality { get; }
	public float StunTime { get; }
	public float ShieldStunTime { get; }
	public float HealthRechargeVelocity { get; }
	public float ShieldRechargeVelocity { get; }
	public float RechargeFraction { get; }
	public string BodyMaterial { get; }
	public string ShieldMaterial { get; }
	public float AutoaimWidth { get; }

	readonly Dictionary<string, float> _body = new();
	readonly Dictionary<string, float> _shield = new();

	public float BodyMultiplier( string general, string specific ) => Multiplier( _body, general ) * Multiplier( _body, specific );
	public float ShieldMultiplier( string general, string specific ) => Multiplier( _shield, general ) * Multiplier( _shield, specific );

	// Sandbox exposes one health pool. As in the other mounts, its top portion represents the shield.
	// Only a hit reaching the body can count as a headshot.
	public (float Damage, bool Headshot, string Material) Hit( float health, float maximum, float points, string general, string specific, bool head,
		bool onlyHurtsShields = false, bool skipsShields = false )
	{
		var total = MaximumVitality + MaximumShieldVitality;
		var shield = MathF.Max( 0, health / maximum * total - MaximumVitality );
		var material = !skipsShields && shield > 0 ? ShieldMaterial : BodyMaterial;
		var taken = 0f;
		if ( !skipsShields && shield > 0 )
		{
			var scale = ShieldMultiplier( general, specific );
			if ( scale <= 0 ) return (0, false, material);
			taken = MathF.Min( points * scale, shield );
			points -= taken / scale;
		}
		if ( onlyHurtsShields ) return (taken * maximum / total, false, material);
		var body = MathF.Max( 0, points ) * BodyMultiplier( general, specific );
		if ( head && body > 0.0001f ) return (health + 1, true, material);
		return ((taken + body) * maximum / total, false, material);
	}

	static float Multiplier( Dictionary<string, float> column, string damage ) =>
		damage is not null && column.TryGetValue( damage, out var value ) ? value : 1;

	public static PlayerDamage Read( CacheFile cache )
	{
		if ( PlayerRepresentation.SpartanUnit( cache ) is not { Address: not 0 } unit ) return null;
		if ( unit.Data.Reference( cache.Layouts.ObjectDefinition.Offset( "model" ) ) is not { Address: not 0 } model ) return null;
		var info = model.Data.Element( 0x88, 0xA4, 0 ); // hlmt new damage info
		if ( info.IsNull || !(info.F32( 0xC ) > 0) ) return null;
		return new PlayerDamage( cache.Globals.Data, unit.Data, info );
	}

	PlayerDamage( TagView globals, TagView unit, TagView info )
	{
		AutoaimWidth = unit.F32( unit.Cache.Layouts.Biped.Offset( "autoaim width" ) );
		BodyMaterial = info.StringId( 0x4 ); // the Spartan's indirect, body and head materials agree
		MaximumVitality = info.F32( 0xC );
		StunTime = info.F32( 0x14 );
		RechargeFraction = info.F32( 0x1C );
		MaximumShieldVitality = info.F32( 0x20 );
		ShieldMaterial = info.StringId( 0x24 );
		ShieldStunTime = info.F32( 0x2C );
		ShieldRechargeVelocity = info.F32( 0x84 );
		HealthRechargeVelocity = info.F32( 0x88 );

		// matg damage table 0 is the normal one. The second is for the Tilt skull.
		var table = globals.Element( 0x3EC, 0xC, 0 );
		if ( table.IsNull ) return;
		foreach ( var material in globals.Block( 0x464, 0x170 ) )
		{
			var name = material.StringId( 0 );
			if ( name != BodyMaterial && name != ShieldMaterial ) continue;
			var general = material.StringId( 0xC );
			var specific = material.StringId( 0x10 );
			foreach ( var group in table.Block( 0, 0x10 ) )
			{
				var damage = group.StringId( 0 );
				if ( string.IsNullOrEmpty( damage ) ) continue;
				var scale = 1f;
				foreach ( var modifier in group.Block( 4, 8 ) )
				{
					var armor = modifier.StringId( 0 );
					if ( !string.IsNullOrEmpty( armor ) && (armor == general || armor == specific) )
						scale *= modifier.F32( 4 );
				}
				if ( name == BodyMaterial ) _body[damage] = scale;
				if ( name == ShieldMaterial ) _shield[damage] = scale;
			}
		}
	}
}
