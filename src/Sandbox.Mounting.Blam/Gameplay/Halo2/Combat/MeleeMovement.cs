using System;
using Halo2.Data;

namespace Halo2.Combat;

// Another unit's pill as a melee sees it: its feet and velocity in inches, radius and height in world units.
public readonly record struct MeleeBody( Vector3 Position, Vector3 Velocity, float Radius, float Height );

// Halo 2's melee movement, the biped physics mode a strike's magnetism and the sword's dash and lunge move in (ported from halo2sbox's SpartanMoveSim).
// It plans a path to the target on its first tick, then gives the unit's velocity every tick until it's done: no gravity, jump or ground rules meanwhile.
// Positions and velocities are planned in world units, as Halo 2 does.
public struct MeleeMovement {
	public bool Active;
	public bool Dash;
	// The melee still holds the movement: it hasn't ended or passed its damage tick.
	public bool Held;
	public bool Planned;
	// The path was cut to the distance limit, so its destination stays put.
	public bool Capped;
	public bool Slowing;
	// The target's id (MeleeTargets.Id), 0 for none.
	public int Target;
	// Ticks Halo 2 expects the arrival in.
	public int Eta;
	public int Elapsed;
	public int EndTick;
	// The target's velocity along the aim when planned, wu/s.
	public float TargetForward;
	public float Travel;
	// 0 for no limit.
	public float MaximumDistance;
	// A quarter of this comes off the speed each tick it slows down, wu per tick.
	public float Drop;
	public Vector3 Destination;
	public Vector3 Direction;

	// The melee's speed toward its target, wu/s, dashing with the sword and for a strike.
	const float DashSpeed = 12;
	const float StrikeSpeed = 8;

	// A step is at most this fraction of the distance.
	const float StepFraction = 0.375f;

	// Halo 2's shortest step and least distance, wu.
	const float Epsilon = 0.001f;

	// A target with no body to measure is taken 0.3 wu along the aim, and the path is no longer.
	const float MissingTargetDistance = 0.3f;

	// The target's velocity counts up to 2.5 wu/s, for the lead and the overshoot past it.
	const float MaximumTargetSpeed = 2.5f;

	// Further than 0.866 (30 degrees) off the aim, the path follows the aim instead.
	const float AimCosine = 0.866025f;

	// Slowing down ends at a speed from 0.75 to 3.5 wu/s.
	const float MinimumEndSpeed = 0.75f;
	const float MaximumEndSpeed = 3.5f;

	// A target more than 5 wu away ends the movement.
	const float MaximumDistanceToTarget = 5;

	// A melee starting with a target enters the movement; one already in it isn't retargeted or planned again.
	public void Start( int target, bool dash ) {
		if ( Active ) return;
		this = new MeleeMovement { Active = true, Held = true, Target = target, Dash = dash };
	}

	// After a combat tick: a melee started with a target enters the movement, which the melee holds until it ends or passes its damage tick.
	// A dash has no damage tick, so it holds until the lunge.
	public void Follow( in CombatState combat ) {
		if ( combat.MeleeMoveStart ) Start( combat.MeleeTarget, combat.Melee == MeleeAnimation.Dash );
		Held = combat.Meleeing && (combat.MeleeDamageTick < 0 || combat.MeleeElapsed <= combat.MeleeDamageTick);
	}

	// The ticks the combat step's dash waits on, -1 out of the movement.
	public readonly int CombatEta => Active ? Eta : -1;

	// A step's length, wu per tick: no faster than the dash or strike speed and at most the fraction of the distance.
	static float Step( float distance, bool dash ) =>
		MathF.Max( Epsilon, MathF.Min( (dash ? DashSpeed : StrikeSpeed) * HaloUnits.TickInterval, StepFraction * distance ) );

	// The ticks Halo 2 expects a distance to take: 6, plus a tick a step past the first three steps.
	static float Ticks( float distance, bool dash ) {
		var step = Step( distance, dash );
		return step > Epsilon ? 6 + MathF.Max( 0, distance - 3 * step ) / step : 6;
	}

	// One tick: the unit's velocity in inches per second, from its feet and velocity in inches, its pill in world units, the aim and the target's pill if it still has one.
	// The first tick with the target in reach plans a path to just past its surface, leading a target that moves away along the aim; each tick it follows the target, up to 30 degrees off the aim.
	// It throws away the velocity it had, speeds up over 5 ticks, cruises, then slows down near the end; done and no longer held, it ends.
	public Vector3 Tick( Vector3 feet, Vector3 velocityInches, float radius, float height, Vector3 aim, MeleeBody? target ) {
		var dt = HaloUnits.TickInterval;
		var position = feet / HaloUnits.WorldScale;
		var velocity = velocityInches / HaloUnits.WorldScale;

		var found = false;
		var distance = 0f;
		var at = Vector3.Zero;
		var targetVelocity = Vector3.Zero;
		if ( target is { } body ) {
			found = true;
			distance = HorizontalGap( feet, radius, height, body );
			at = body.Position / HaloUnits.WorldScale;
			targetVelocity = body.Velocity / HaloUnits.WorldScale;
			if ( targetVelocity.Length > MaximumTargetSpeed ) targetVelocity = targetVelocity.Normal * MaximumTargetSpeed;
		}
		else if ( !Planned ) {
			found = true;
			distance = MissingTargetDistance;
			MaximumDistance = MissingTargetDistance;
			at = position + aim * MissingTargetDistance;
		}

		// A target lost after the plan leaves the path as it was.
		if ( found ) {
			if ( !Planned && distance > Epsilon ) Plan( position, at, targetVelocity, distance, aim, dt );
			if ( Planned ) {
				if ( !Capped ) Destination = position + Direction * (distance + 0.2f * Math.Clamp( TargetForward, 0, MaximumTargetSpeed ));
				Direction = DirectionOr( Destination - position, aim );
			}
			if ( Vector3.Dot( aim, Direction ) < AimCosine ) Direction = aim;
		}

		var result = velocity;
		var finished = false;
		if ( Planned ) result = Velocity( position, velocity, aim, dt, out finished );

		Elapsed++;
		var done = finished || Eta <= 0 || Elapsed >= EndTick + 6 || distance > MaximumDistanceToTarget;
		if ( done && !Held ) this = default;
		return result * HaloUnits.WorldScale;
	}

	// The plan: the path's length from the distance plus the lead, and the ticks it may take, a dash 6 more.
	void Plan( Vector3 position, Vector3 target, Vector3 targetVelocity, float distance, Vector3 aim, float dt ) {
		var limited = MaximumDistance > 0 ? MathF.Min( MaximumDistance, distance ) : distance;
		var ticks = Ticks( limited, Dash );
		TargetForward = Vector3.Dot( aim, targetVelocity );
		var lead = Math.Clamp( 1.5f * TargetForward, 0, MaximumTargetSpeed ) / MaximumTargetSpeed;

		var delta = target - position;
		var length = delta.Length;
		if ( length > Epsilon ) delta *= distance / length;
		delta += targetVelocity * (dt * ticks * lead);

		var travel = delta.Length;
		Capped = MaximumDistance > 0 && travel > MaximumDistance;
		Travel = Capped ? MaximumDistance : travel;
		var planned = MaximumDistance > 0 ? MathF.Min( MaximumDistance, travel ) : travel;
		EndTick = (int)((Dash ? 7 : 1) + Ticks( planned, Dash ));
		Planned = true;
		Destination = travel > Epsilon ? position + delta * (Travel / travel) : position;
		Direction = DirectionOr( Destination - position, aim );
	}

	// The tick's velocity in wu/s along the path, and when it has finished.
	Vector3 Velocity( Vector3 position, Vector3 velocity, Vector3 aim, float dt, out bool finished ) {
		finished = false;
		var step = Step( Travel, Dash );
		var along = Vector3.Dot( Direction, velocity ) * dt;
		var remaining = (Destination - position).Length;
		var kept = Elapsed == 0 ? Vector3.Zero : velocity;
		var keptPerTick = kept * dt;
		var e = Elapsed;

		if ( step <= Epsilon ) {
			Slowing = true;
			return Finish( velocity, out finished );
		}

		if ( !Slowing && MathF.Max( 0, (along - step / 3) * 1.5f ) <= remaining && EndTick - e > 4 ) {
			if ( e < 5 ) {
				var add = MathF.Min( step / 3, MathF.Max( 0, step - MathF.Max( 0, along ) ) );
				Eta = (int)((remaining - ((2.5f - e) * (step * 0.5f) + step)) / step + (6 - e) + 0.5f);
				return (keptPerTick + Direction * add) / dt;
			}
			Eta = (int)((remaining - step) / step + 3 - 0.5f);
			return kept;
		}

		var endSpeed = Math.Clamp( 1.5f * TargetForward, MinimumEndSpeed, MaximumEndSpeed ) * dt;
		var speed = keptPerTick.Length;
		var moving = speed >= 1e-4f;
		var unit = moving ? keptPerTick / speed : keptPerTick;
		if ( !Slowing ) {
			Slowing = true;
			Drop = MathF.Max( endSpeed, speed - endSpeed );
		}

		// Still moving forward, by Halo 2's test.
		if ( moving && Vector3.Dot( unit, aim ) > speed * 0.0871557f ) {
			if ( speed <= Epsilon ) return Finish( velocity, out finished );
			Eta = (int)(remaining / step - 0.5f);
			return (keptPerTick - unit * MathF.Min( speed, 0.25f * Drop )) / dt;
		}

		// Moving away from the aim, Halo 2 leaves the velocity in wu per tick, so the unit all but stops.
		var cut = (endSpeed + Drop) / 3;
		if ( speed - cut + Epsilon < endSpeed ) Finish( velocity, out finished );
		return keptPerTick - unit * MathF.Min( speed, cut );
	}

	Vector3 Finish( Vector3 velocity, out bool finished ) {
		finished = true;
		Eta = 0;
		return velocity;
	}

	static Vector3 DirectionOr( Vector3 v, Vector3 fallback ) => v.Length > 0 ? v.Normal : fallback;

	// The horizontal distance in world units between the closest points of the unit's pill and the target's, as Halo 2 measures a melee.
	static float HorizontalGap( Vector3 feet, float radius, float height, in MeleeBody body ) {
		var r = HaloUnits.ToInches( radius );
		var h = HaloUnits.ToInches( height );
		var br = HaloUnits.ToInches( body.Radius );
		var bh = HaloUnits.ToInches( body.Height );
		var lower = feet.z + r;
		var upper = feet.z + MathF.Max( r, h - r );
		var otherLower = body.Position.z + br;
		var otherUpper = body.Position.z + MathF.Max( br, bh - br );
		var rise = upper < otherLower ? otherLower - upper : otherUpper < lower ? otherUpper - lower : 0;

		var between = new Vector3( body.Position.x - feet.x, body.Position.y - feet.y, rise );
		var length = between.Length;
		if ( length <= 0 ) return 0;
		var flat = MathF.Sqrt( between.x * between.x + between.y * between.y );
		return HaloUnits.ToWorldUnits( flat / length * MathF.Abs( length - r - br ) );
	}
}

// Melee targets by a small id the combat state can keep: units are told apart by their object's id.
public static class MeleeTargets {
	public static int Id( Halo2Unit unit ) => unit is null ? 0 : unit.GameObject.Id.GetHashCode() | 1;

	public static Halo2Unit Find( Scene scene, int id ) {
		if ( id == 0 ) return null;
		foreach ( var unit in Halo2Unit.All( scene ) )
			if ( Id( unit ) == id ) return unit;
		return null;
	}

	// The unit's pill, with the Spartan biped's radius and standing height.
	public static MeleeBody Body( Halo2Unit unit ) {
		var biped = HaloDataStore.SpartanBiped;
		return new MeleeBody( unit.WorldPosition, unit.MoveVelocity, biped?.Radius ?? 0.175f, biped?.HeightStanding ?? 0.725f );
	}
}
