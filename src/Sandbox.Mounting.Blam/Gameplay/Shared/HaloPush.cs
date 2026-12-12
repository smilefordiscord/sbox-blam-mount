using System;

namespace HaloShared;

// Halo's damage push on whatever a hit, melee or blast reaches: Sandbox's props, dropped weapons, map crates, ragdolls and players.
// Every Halo game pushes an object by a velocity change, not an impulse: the damage effect's instantaneous acceleration (world units per second) times the object's acceleration scale, tipped up by the game's own lift, whatever its mass.
// A Sandbox body up to FullMass takes that change in full, a heavier one the momentum it would give FullMass, so a rocket throws a crate but barely moves a dumpster.
// Halo's bullets and CE's weapon melees push nothing (and Halo 2's bullets less than its 0.3 wu/s minimum), so a Sandbox body also takes at least a nudge per point of damage dealt; a dropped Halo weapon keeps Halo's rule exactly.
// Each game works out the velocity from its tag fields and rules; this finds the bodies and moves them, from the host, as Sandbox's own weapons do.
public static class HaloPush {
	// Kilograms: a body this heavy or lighter takes Halo's whole velocity change.
	public const float FullMass = 100;

	// World units per second of push a Sandbox body takes at least per point of Halo damage, and the most that nudge gives: a pistol round nudges a crate, a melee shoves it.
	public const float NudgePerDamagePoint = 0.025f;
	public const float MaximumNudge = 2;

	public static float Nudge( float damagePoints ) => Math.Clamp( damagePoints * NudgePerDamagePoint, 0, MaximumNudge );

	// How long a pushed player stays off the ground, so the push isn't braked away at once, as Sandbox's explosion knockback does.
	const float PlayerAirTime = 0.3f;

	// direction plus lift straight up, normalised, as Halo tips its pushes.
	public static Vector3 Tip( Vector3 direction, float lift ) {
		if ( direction.LengthSquared < 1e-8f ) return Vector3.Up;
		return (direction.Normal + Vector3.Up * lift).Normal;
	}

	// A melee's aim for a loose body: never below level, so a blow aimed down at a crate on the floor shoves it rather than pressing it into the ground.
	public static Vector3 Shove( Vector3 aim ) => aim.z < 0 ? aim.WithZ( 0 ).Normal : aim.Normal;

	// A velocity change in inches per second from world units per second along a direction.
	public static Vector3 Velocity( Vector3 direction, float worldUnitsPerSecond ) => direction.Normal * WorldUnits.ToInches( worldUnitsPerSecond );

	// The body or ragdoll an object is part of that a push can move, else null (the level, static or keyframed props, held weapons).
	public static GameObject Pushable( GameObject go ) {
		if ( !go.IsValid() ) return null;
		if ( go.GetComponentInParent<ModelPhysics>() is { MotionEnabled: true } ragdoll && ragdoll.Bodies.Count > 0 ) return ragdoll.GameObject;
		return go.GetComponentInParent<Rigidbody>() is { MotionEnabled: true } body ? body.GameObject : null;
	}

	// Host only. Gives what hit belongs to the velocity change, in inches per second, at a point: the struck body there, a ragdoll's other parts at their centres.
	// byMass leaves a body over FullMass the momentum instead; Halo's own objects (dropped weapons) take the change whatever their collider weighs.
	// A body another machine owns gets the push there, as Sandbox's bullets push it.
	public static void Host( GameObject hit, Vector3 point, Vector3 velocity, bool byMass = true ) {
		if ( !hit.IsValid() || velocity.LengthSquared < 1e-4f ) return;
		if ( Owner( hit ) is { } owner ) {
			using ( Rpc.FilterInclude( owner ) ) Remote( hit, point, velocity, byMass );
			return;
		}
		Apply( hit, point, velocity, byMass );

		// Sandbox makes a dead player's ragdoll on every machine by a broadcast, so each machine pushes its own copy, found where the push lands.
		if ( Networking.IsActive && hit.GetComponentInParent<ModelPhysics>() is { } ragdoll && !ragdoll.GameObject.Network.Active ) {
			using ( Rpc.FilterExclude( Connection.Local ) ) Copies( point, velocity, byMass );
		}
	}

	// Inches from a push's point that another machine looks for its own copy of a ragdoll.
	const float CopyReach = 24;

	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void Copies( Vector3 point, Vector3 velocity, bool byMass ) {
		foreach ( var go in Game.ActiveScene?.FindInPhysics( new Sphere( point, CopyReach ) ) ?? [] ) {
			if ( go.GetComponentInParent<ModelPhysics>() is not { } ragdoll || ragdoll.GameObject.Network.Active || !go.Tags.Has( "ragdoll" ) ) continue;
			Apply( go, point, velocity, byMass );
			return;
		}
	}

	// The connection that simulates what hit belongs to, when that isn't this machine.
	static Connection Owner( GameObject hit ) {
		var body = hit.GetComponentInParent<Rigidbody>();
		return body.IsValid() && body.IsProxy ? body.Network.Owner : null;
	}

	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	static void Remote( GameObject hit, Vector3 point, Vector3 velocity, bool byMass ) {
		if ( hit.IsValid() && Owner( hit ) is null ) Apply( hit, point, velocity, byMass );
	}

	static void Apply( GameObject hit, Vector3 point, Vector3 velocity, bool byMass ) {
		if ( hit.GetComponentInParent<PlayerController>() is { } player && player.Body.IsValid() ) {
			player.PreventGrounding( PlayerAirTime );
			player.Body.Velocity += velocity;
			return;
		}

		var struck = hit.GetComponentInParent<Rigidbody>();
		if ( hit.GetComponentInParent<ModelPhysics>() is { MotionEnabled: true } ragdoll && ragdoll.Bodies.Count > 0 ) {
			var scale = byMass ? MassScale( ragdoll.Mass ) : 1;
			foreach ( var part in ragdoll.Bodies ) {
				var rb = part.Component;
				if ( !rb.IsValid() || !rb.MotionEnabled || rb.IsProxy ) continue;
				if ( rb == struck ) rb.ApplyImpulseAt( point, velocity * (scale * rb.Mass) );
				else rb.ApplyImpulse( velocity * (scale * rb.Mass) );
			}
			return;
		}

		if ( !struck.IsValid() || !struck.MotionEnabled || struck.IsProxy ) return;
		struck.ApplyImpulseAt( point, velocity * ((byMass ? MassScale( struck.Mass ) : 1) * struck.Mass) );
	}

	// Whether it's a dropped Halo weapon, an item to Halo.
	public static bool IsItem( GameObject go ) => go.IsValid() && go.GetComponentInParent<HaloWeapons.HaloSandboxWeapon>() is { IsValid: true };

	// The object's acceleration scale: a dropped Halo weapon's tag's, 1 for anything Halo has no tag for.
	public static float AccelerationScale( GameObject go ) {
		if ( !go.IsValid() ) return 1;
		if ( go.GetComponentInParent<HaloWeapons.HaloWeapon>() is { Tag: { } ce } ) return ce.AccelerationScale;
		if ( go.GetComponentInParent<HaloWeapons.Halo2Weapon>() is { Tag: { } h2 } ) return h2.AccelerationScale;
		if ( go.GetComponentInParent<HaloWeapons.Halo3Weapon>() is { Tag: { } h3 } ) return h3.AccelerationScale;
		return 1;
	}

	// The share of Halo's velocity change a body of this mass takes.
	public static float MassScale( float mass ) => mass > FullMass ? FullMass / mass : 1;
}
