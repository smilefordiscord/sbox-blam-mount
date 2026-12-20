using Halo2.Combat;
using Halo2.Data;
using HaloShared;
using Sandbox.Mounting.Blam.Gen3;

namespace HaloWeapons;

public sealed partial class Gen3Shots
{
	const string HammerImpact = "objects/weapons/melee/gravity_hammer/fx/gravity_hammer_impact.effe";

	internal bool Strike( Gen3Weapon weapon, Vector3 aim, bool primary = false, bool empty = false, float meleeScale = 1 )
	{
		var tag = weapon.Tag;
		if ( tag?.DamagePyramidAngles is not [var yaw, var pitch, ..] || tag.DamagePyramidDepth <= 0 ) return false;
		var source = new Source( weapon.Owner.GameObject, weapon.GameObject, weapon.WeaponTag, weapon.GameIdent );
		if ( DataOf( source ) is not { } data ) return false;
		var eye = weapon.EyePosition;
		var rotation = Rotation.LookAt( aim );
		var reach = WorldUnits.ToInches( tag.DamagePyramidDepth );
		SceneTraceResult closest = default;
		// Sample the strike cone and prefer a visible character over an adjacent prop.
		var character = false;
		for ( var y = -2; y <= 2; y++ )
			for ( var x = -2; x <= 2; x++ )
			{
				var dir = rotation * new Angles( pitch * y / 2, yaw * x / 2, 0 ).Forward;
				var hit = UnitTrace.Trace( Scene, eye, eye + dir * reach ).IgnoreGameObjectHierarchy( source.Attacker ).Run();
				if ( !hit.Hit ) continue;
				var unit = Halo2Unit.For( hit.GameObject ) is not null;
				if ( closest.Hit && (character && !unit || character == unit && closest.Distance <= hit.Distance) ) continue;
				closest = hit;
				character = unit;
			}

		var random = new HaloRandom( (int)HaloTick.Count );
		if ( closest.Hit )
		{
			var victim = Halo2Unit.For( closest.GameObject );
			var alive = victim is { IsAlive: true };
			var material = Surface( data, closest, victim );
			var damage = (empty ? tag.EmptyMeleeDamage : primary ? tag.LungeMeleeDamage : null)
				?? tag.FirstHitMeleeDamage ?? tag.PlayerMeleeDamage;
			var hadSound = Impact( data, tag.MaterialEffects, material, "melee", closest.HitPosition, closest.Normal, aim );
			if ( !hadSound && data.Damage( damage )?.Sound is { Length: > 0 } meleeSound )
				Gen3Weapon.Play( source.Game, meleeSound, closest.HitPosition + closest.Normal * 6f, closest.Normal );
			var backsmack = victim is not null && IsBacksmack( aim, victim );
			Damage( source, victim?.GameObject ?? closest.GameObject, damage, closest.HitPosition,
				aim, MathF.Max( 1f, meleeScale ), (int)random.NextUInt(), "melee", material, backsmack: backsmack );
			if ( Networking.IsHost && alive && !empty && tag.MeleeDamageReportingType == "energy sword"
				&& (!victim.IsValid || !victim.IsAlive) && weapon.IsValid() ) weapon.SwordKill();
		}

		if ( primary && !empty && tag.MeleeDamageReportingType == "gravity hammer" )
		{
			var point = closest.Hit ? closest.HitPosition + closest.Normal : eye + aim * reach;
			var normal = closest.Hit ? closest.Normal : -aim;
			// Reach names the impact in the weapon's melee block; Halo 3 leaves it to the hammer's one effect.
			var impact = tag.LungeMeleeExplosiveDamage ?? HammerImpact;
			Gen3Weapon.Play( source.Game, impact, point, normal );
			EffectParts( source, impact, point, normal, ref random, 0, 1 );
		}
		return closest.Hit;
	}

	static bool IsBacksmack( Vector3 aim, Halo2Unit victim )
	{
		var facing = (victim.Player?.EyeAngles.Forward ?? victim.GameObject.WorldRotation.Forward).WithZ( 0 );
		var strike = aim.WithZ( 0 );
		if ( facing.LengthSquared < 0.001f || strike.LengthSquared < 0.001f ) return false;
		// Halo 3 assassination cone: attacker facing within ~45 degrees of victim's facing from behind.
		return Vector3.Dot( facing.Normal, strike.Normal ) > 0.7f;
	}

	static string Surface( Gen3CombatData data, SceneTraceResult hit, Halo2Unit unit )
	{
		if ( unit is not null && data.Spartan is { } spartan )
		{
			var player = unit.Player;
			var maximum = player?.MaxHealth > 0 ? player.MaxHealth : 100;
			var health = player?.Health ?? unit.GameObject.GetComponentInParent<Sandbox.Npcs.BaseNpc>()?.Health ?? maximum;
			return health / maximum * (spartan.MaximumVitality + spartan.MaximumShieldVitality) > spartan.MaximumVitality
				? spartan.ShieldMaterial : spartan.BodyMaterial;
		}
		if ( hit.Surface?.ResourceName is not { Length: > 0 } name ) return null;
		if ( HaloGames.StripGen3SurfacePrefix( name ) is { } material ) return material;
		var lower = name.ToLowerInvariant();
		if ( lower.Contains( "concrete" ) || lower.Contains( "rock" ) || lower.Contains( "stone" ) || lower.Contains( "brick" ) || lower.Contains( "asphalt" ) || lower.Contains( "tile" ) || lower.Contains( "plaster" ) )
			return "hard_terrain_concrete";
		if ( lower.Contains( "metal" ) || lower.Contains( "steel" ) || lower.Contains( "iron" ) || lower.Contains( "grate" ) || lower.Contains( "chainlink" ) )
			return "hard_metal_thick";
		if ( lower.Contains( "sand" ) || lower.Contains( "gravel" ) )
			return "tough_terrain_sand";
		if ( lower.Contains( "dirt" ) || lower.Contains( "mud" ) || lower.Contains( "soil" ) || lower.Contains( "grass" ) || lower.Contains( "foliage" ) )
			return "tough_terrain_dirt";
		if ( lower.Contains( "wood" ) || lower.Contains( "plank" ) )
			return "tough_organic_wood";
		if ( lower.Contains( "glass" ) )
			return "brittle_glass";
		if ( lower.Contains( "water" ) )
			return "liquid_thin_water_shallow";
		if ( lower.Contains( "flesh" ) || lower.Contains( "blood" ) )
			return "soft_flesh";
		if ( lower.Contains( "snow" ) || lower.Contains( "ice" ) )
			return "tough_terrain_snow";
		if ( lower.Contains( "cloth" ) || lower.Contains( "carpet" ) || lower.Contains( "rubber" ) || lower.Contains( "plastic" ) )
			return "soft_organic_cloth";
		return null;
	}

	static bool Impact( Gen3CombatData data, string foot, string material, string action, Vector3 point, Vector3 normal, Vector3 velocity,
		string detonation = null )
	{
		if ( Application.IsDedicatedServer || foot is null ) return false;
		var kind = action switch
		{
			"fizzle" => 16, "overpenetrate" => 17, "attach" => 18, "bounce" => 19,
			"bounce (dud)" or "fizzle (ricochet)" => 20, "melee" => 22, _ => MaterialEffectsTag.ProjectileImpact
		};
		// Resolve sound and effect independently: many Halo 3 weapons author fizzle/overpenetrate VFX without
		// sound (or bounce_dud sound without VFX), falling back through bounce -> fizzle -> projectile_impact.
		static int FallbackKind( int k ) => k switch
		{
			20 => 19,
			19 => 16,
			16 or 17 => MaterialEffectsTag.ProjectileImpact,
			_ => -1
		};
		var (sound, effect) = data.Impact( foot, material, kind );
		for ( var fk = FallbackKind( kind ); fk >= 0 && (sound is null || effect is null); fk = FallbackKind( fk ) )
		{
			var (fs, fe) = data.Impact( foot, material, fk );
			sound ??= fs;
			effect ??= fe;
		}
		if ( (sound is null || effect is null) && string.IsNullOrEmpty( material ) )
		{
			var (cs, ce) = data.Impact( foot, "hard_terrain_concrete", kind );
			sound ??= cs;
			effect ??= ce;
			for ( var fk = FallbackKind( kind ); fk >= 0 && (sound is null || effect is null); fk = FallbackKind( fk ) )
			{
				var (fs, fe) = data.Impact( foot, "hard_terrain_concrete", fk );
				sound ??= fs;
				effect ??= fe;
			}
		}
		// Offset impact sounds slightly off the hit surface along the normal to avoid surface self-attenuation.
		var soundPos = point + (normal.LengthSquared > 0.001f ? normal.Normal : Vector3.Up) * 6f;
		// The laser's material response and ground detonation reference the same impact.
		if ( effect?.Tag != detonation ) Gen3Weapon.Play( data.Game, effect?.Tag, point, normal, velocity );
		if ( effect?.SecondaryTag != detonation && effect?.SecondaryTag != effect?.Tag )
			Gen3Weapon.Play( data.Game, effect?.SecondaryTag, point, normal, velocity );
		Gen3Weapon.Play( data.Game, sound?.Tag, soundPos, normal );
		Gen3Weapon.Play( data.Game, sound?.SecondaryTag, soundPos, normal );
		return sound?.Tag is not null || sound?.SecondaryTag is not null;
	}

	bool Visible( Vector3 from, Vector3 to, GameObject target )
	{
		var hit = Scene.Trace.Ray( from, to ).WithoutTags( Halo2Unit.NotLevel ).IgnoreGameObjectHierarchy( target ).Run();
		return !hit.Hit || hit.Fraction > 0.99f;
	}

	void Area( Source source, string damage, Vector3 origin, Vector3 normal, float scale, int seed )
	{
		if ( !Networking.IsHost || !(scale > 0) || DataOf( source )?.Damage( damage ) is not { CutoffRadius: > 0 } tag ) return;
		var cutoff = WorldUnits.ToInches( tag.CutoffRadius );
		void Apply( GameObject target, Vector3 point, Vector3 center )
		{
			var distance = origin.Distance( point );
			if ( distance > cutoff ) return;
			var direction = (center - origin).Normal;
			var amount = scale;
			if ( tag.DamageOuterConeAngle > 0 )
			{
				var angle = MathF.Acos( Math.Clamp( Vector3.Dot( normal, direction ), -1, 1 ) ).RadianToDegree();
				if ( angle >= tag.DamageOuterConeAngle ) return;
				if ( angle > tag.DamageInnerConeAngle )
					amount *= (tag.DamageOuterConeAngle - angle) / (tag.DamageOuterConeAngle - tag.DamageInnerConeAngle);
			}
			var falloff = HaloDamage.AreaScale( tag, WorldUnits.ToWorldUnits( distance ) );
			Damage( source, target, damage, point, direction, amount, seed, "explosion", origin: origin, falloff: falloff );
		}

		// A floor detonation reaches a player's feet even when their center is outside the cutoff.
		foreach ( var unit in Halo2Unit.All( Scene ).ToArray() )
		{
			if ( !unit.IsValid ) continue;
			var feet = unit.WorldPosition + Vector3.Up * 8;
			var spine = unit.Head - feet;
			var point = feet + spine * Math.Clamp( Vector3.Dot( origin - feet, spine ) / MathF.Max( 1, spine.LengthSquared ), 0, 1 );
			if ( origin.Distance( point ) > cutoff ) continue;
			if ( Visible( origin, unit.Center, unit.GameObject ) || Visible( origin, unit.Head, unit.GameObject ) )
				Apply( unit.GameObject, point, unit.Center );
		}

		var seen = new HashSet<GameObject>();
		foreach ( var collider in Scene.FindInPhysics( new Sphere( origin, cutoff ) ) )
		{
			var target = HaloPush.Pushable( collider ) ?? (collider.GetComponentInParent<Component.IDamageable>() as Component)?.GameObject;
			if ( !target.IsValid() || !seen.Add( target ) || Halo2Unit.For( target ) is not null ) continue;
			var body = collider.GetComponentInParent<Rigidbody>()?.PhysicsBody;
			var point = body?.FindClosestPoint( origin ) ?? target.WorldPosition;
			if ( Visible( origin, point, target ) ) Apply( target, point, body?.MassCenter ?? target.WorldPosition );
		}
	}

	static void Damage( Source source, GameObject target, string damage, Vector3 point, Vector3 direction, float scale,
		int seed, string kind, string material = null, bool head = false, Vector3? origin = null, float falloff = 1, bool backsmack = false )
	{
		var data = DataOf( source );
		if ( !Networking.IsHost || !target.IsValid() || !(scale > 0) || data?.Damage( damage ) is not { } tag ) return;
		var random = new HaloRandom( seed );
		var points = HaloDamage.Amount( tag, falloff, ref random ) * scale;
		var headshot = false;
		var unit = Halo2Unit.For( target );
		var area = kind == "explosion";
		var attacker = source.Attacker.IsValid() ? source.Attacker : null;
		if ( unit is not null && ReachArmorAbilityController.HandleIncomingDamage( unit.GameObject, attacker, kind, point, direction ) )
			return;
		if ( tag.SideEffect == "emp" && target.GetComponentInParent<HaloVehicle>() is { } vehicle )
			Halo3VehicleEmp.Apply( vehicle, 3.5f );
		if ( tag.SideEffect == "emp" && target.GetComponentInParent<HavokVehicle>() is { } havokVehicle )
			Halo3VehicleEmp.Apply( havokVehicle, 3.5f );

		if ( unit is not null && data.Spartan is { } spartan )
		{
			var player = unit.Player;
			var maximum = player?.MaxHealth > 0 ? player.MaxHealth : 100;
			var health = player?.Health ?? target.GetComponentInParent<Sandbox.Npcs.BaseNpc>()?.Health ?? maximum;
			if ( backsmack && tag.HasFlag( "lethal to the unsuspecting" ) )
			{
				points = health + 1;
			}
			else
			{
				(points, headshot, material) = spartan.Hit( health, maximum, points, tag.GeneralDamage,
					tag.SpecificDamage, head && tag.HasFlag( "can cause headshots" ),
					onlyHurtsShields: tag.HasFlag( "only hurts shields" ),
					skipsShields: tag.HasFlag( "skips shields" ) );
			}
		}
		if ( attacker == target && tag.HasFlag( "does not hurt owner" ) )
		{
			// The hammer still propels its wielder.
			HaloPush.Host( target, point, HaloPush.Velocity( direction, tag.InstantaneousAcceleration ) );
			return;
		}
		if ( !(points > 0) ) return;
		var id = attacker?.Id ?? Guid.Empty;
		var special = tag.HasFlag( "detonates explosives" ) || tag.HasFlag( "enables special death" );
		if ( unit is null && HaloExplosiveBarrels.FindOrAttach( target ) is { IsValid: true } barrel )
			barrel.ApplyHaloDamage( points, area, special, id, source.Path, point, direction );
		else if ( unit is null && HaloDestructibleProps.FindOrAttach( target ) is { IsValid: true } prop )
			prop.ApplyHaloDamage( points, area, special, id, source.Path, point, direction, material );
		else if ( unit is null && HaloBreakables.FindOrAttach( target ) is { IsValid: true } glass )
			glass.ApplyHaloDamage( points, point, direction, id );
		else if ( target.GetComponentInParent<HavokVehicle>() is { } havok )
		{
			var info = new DamageInfo( points, attacker, source.Weapon.IsValid() ? source.Weapon : null ) {
				Position = point, Origin = origin ?? point - direction * 32
			};
			info.Tags.Add( kind );
			if ( headshot ) info.Tags.Add( "head" );
			havok.OnDamage( info, material );
		}
		else if ( target.GetComponentInParent<Component.IDamageable>() is { } receiver )
		{
			var info = new DamageInfo( points, attacker, source.Weapon.IsValid() ? source.Weapon : null ) {
				Position = point, Origin = origin ?? point - direction * 32
			};
			info.Tags.Add( kind );
			if ( headshot ) info.Tags.Add( "head" );
			receiver.OnDamage( info );
		}
		if ( unit is null && target.IsValid() )
		{
			var item = HaloPush.IsItem( target );
			var push = tag.InstantaneousAcceleration * HaloPush.AccelerationScale( target );
			if ( !item ) push = MathF.Max( push, HaloPush.Nudge( points ) );
			HaloPush.Host( target, point, HaloPush.Velocity( direction, push ), !item );
		}
	}
}
