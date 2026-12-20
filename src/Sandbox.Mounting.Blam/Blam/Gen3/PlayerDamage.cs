using System;
using System.Collections.Generic;
using System.Linq;
using Blam.Gen3.TagData;

namespace Blam.Gen3;

internal static class PlayerRepresentation
{
	// matg player representations include the campaign Chief and Forge monitor too.
	public static TagView Spartan( CacheFile cache )
	{
		if ( cache.Globals is not { Address: not 0 } globals ) return default;
		var players = cache.Layouts.Globals.Field( "player representation" );
		var byModelAndClass = cache.Game.Offsets.Globals.PlayerRepresentationModelAndClass;
		foreach ( var player in globals.Data.Block( players.Offset, players.Struct.Size ) )
			if ( !byModelAndClass || (player.U8( 4 ) == 0 && player.U8( 5 ) == 1) ) // model Spartan, class multiplayer
				return player;
		return default;
	}

	// The multiplayer Spartan's first-person arms (a render model), or null.
	public static TagEntry SpartanArms( CacheFile cache ) =>
		Spartan( cache ) is { IsNull: false } player ? player.Reference( cache.Game.Offsets.Globals.PlayerRepresentationFirstPersonHands ) : null;

	// Reach's second player representation's first-person arms (Elite hands), or null on Halo 3 and ODST.
	public static TagEntry EliteArms( CacheFile cache )
	{
		if ( cache.Globals is not { Address: not 0 } globals || cache.Game.Offsets.Globals.PlayerRepresentationModelAndClass )
			return null;
		var players = cache.Layouts.Globals.Field( "player representation" );
		var elite = globals.Data.Element( players.Offset, players.Struct.Size, 1 );
		return elite.IsNull ? null : elite.Reference( cache.Game.Offsets.Globals.PlayerRepresentationFirstPersonHands );
	}

	// The multiplayer Spartan's biped, or null.
	public static TagEntry SpartanUnit( CacheFile cache ) =>
		Spartan( cache ) is { IsNull: false } player ? player.Reference( cache.Layouts.Globals.Field( "player representation" ).Struct.Offset( "third person unit" ) ) : null;

	// The multiplayer Spartan's third-person model (hlmt), or null.
	public static TagEntry SpartanModel( CacheFile cache ) => ModelOf( SpartanUnit( cache ) );

	// Reach's second player representation is the multiplayer Elite; Halo 3 and ODST keep their single player skeleton.
	public static TagEntry EliteModel( CacheFile cache )
	{
		if ( cache.Globals is not { Address: not 0 } globals || cache.Game.Offsets.Globals.PlayerRepresentationModelAndClass )
			return null;
		var players = cache.Layouts.Globals.Field( "player representation" );
		var elite = globals.Data.Element( players.Offset, players.Struct.Size, 1 );
		return elite.IsNull ? null : ModelOf( elite.Reference( players.Struct.Offset( "third person unit" ) ) );
	}

	static TagEntry ModelOf( TagEntry unit ) =>
		unit is { Address: not 0 } ? unit.Data.Reference( unit.Cache.Layouts.ObjectDefinition.Offset( "model" ) ) : null;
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
		var at = cache.Game.Offsets.Model;
		var vitality = at.DamageModel >= 0 ? Sections( model.Data.At( at.DamageModel ) ) : Info( model.Data.Element( at.DamageInfo, 0xA4, 0 ) );
		if ( vitality is not { Body: > 0 } v ) return null;
		return new PlayerDamage( cache.Globals.Data, unit.Data, v );
	}

	readonly record struct Vitality( float Body, float Shield, float StunTime, float ShieldStunTime, float HealthRecharge, float ShieldRecharge, float RechargeFraction, string BodyMaterial, string ShieldMaterial );

	// Halo 3's new damage info (0xA4).
	static Vitality? Info( TagView info ) => info.IsNull ? null :
		new Vitality( info.F32( 0xC ), info.F32( 0x20 ), info.F32( 0x14 ), info.F32( 0x2C ), info.F32( 0x88 ), info.F32( 0x84 ), info.F32( 0x1C ), info.StringId( 0x4 ), info.StringId( 0x24 ) );

	// Reach's damage sections (0xC0: name, vitality percentage 0x8, shield material 0xC, stun time 0x10, recharge time 0x18, recharge fractions 0x28) share the model's vitality; the one with a shield material is the shield.
	// Health recharges in steps up to each fraction; the first, the highest, stands for all of them.
	static Vitality? Sections( TagView model )
	{
		var maximum = model.F32( 0x4 );
		TagView body = default, shield = default;
		foreach ( var section in model.Block( 0x14, 0xC0 ) )
		{
			if ( string.IsNullOrEmpty( section.StringId( 0xC ) ) )
				body = body.IsNull ? section : body;
			else
				shield = shield.IsNull ? section : shield;
		}
		if ( body.IsNull ) return null;

		static float Velocity( TagView section ) => section.IsNull || !(section.F32( 0x18 ) > 0) ? 0 : 1 / section.F32( 0x18 );
		var fraction = body.Element( 0x28, 4, 0 ) is { IsNull: false } f ? f.F32( 0 ) : 1;
		return new Vitality( maximum * body.F32( 0x8 ), shield.IsNull ? 0 : maximum * shield.F32( 0x8 ), body.F32( 0x10 ), shield.IsNull ? 0 : shield.F32( 0x10 ),
			Velocity( body ), Velocity( shield ), fraction, model.StringId( 0x8 ), shield.IsNull ? null : shield.StringId( 0xC ) );
	}

	PlayerDamage( TagView globals, TagView unit, Vitality v )
	{
		AutoaimWidth = unit.F32( unit.Cache.Layouts.Biped.Offset( "autoaim width" ) );
		BodyMaterial = v.BodyMaterial; // the Spartan's indirect, body and head materials agree
		MaximumVitality = v.Body;
		StunTime = v.StunTime;
		RechargeFraction = v.RechargeFraction;
		MaximumShieldVitality = v.Shield;
		ShieldMaterial = v.ShieldMaterial;
		ShieldStunTime = v.ShieldStunTime;
		ShieldRechargeVelocity = v.ShieldRecharge;
		HealthRechargeVelocity = v.HealthRecharge;

		// matg damage table 0 is the normal one. The second is for the Tilt skull.
		var at = globals.Cache.Game.Offsets.Globals;
		var table = globals.Element( at.Move( 0x3EC ), 0xC, 0 );
		if ( table.IsNull ) return;
		var materials = globals.Block( at.Move( 0x464 ), at.MaterialSize );
		foreach ( var material in materials )
		{
			var name = material.StringId( 0 );
			if ( name != BodyMaterial && name != ShieldMaterial ) continue;
			var general = Armor( materials, material, 0xC );
			var specific = Armor( materials, material, 0x10 );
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

	// A material's general (0xC) or specific (0x10) armor; an empty one comes from its parents (Reach's Spartan materials name only their specific armor).
	static string Armor( IReadOnlyList<TagView> materials, TagView material, int field )
	{
		for ( var depth = 0; depth < 8 && !material.IsNull; depth++ )
		{
			if ( material.StringId( field ) is { Length: > 0 } armor )
				return armor;
			var parent = material.StringId( 4 );
			material = string.IsNullOrEmpty( parent ) ? default : materials.FirstOrDefault( m => m.StringId( 0 ) == parent );
		}
		return null;
	}
}
