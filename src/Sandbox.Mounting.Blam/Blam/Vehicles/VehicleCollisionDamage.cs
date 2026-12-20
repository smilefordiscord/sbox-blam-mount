using System;
using Blam.Gen3.Tags;

namespace Blam.Vehicles;

using Vector3 = System.Numerics.Vector3;

// A collision damage definition (Halo 3's cddf, Halo 2's globals collision damage block), accelerations in world units per second.
public readonly record struct CollisionDamageDefinition(
	float ApplyDamageScale,
	float ApplyRecoilDamageScale,
	float GameAccelerationMinimum,
	float GameAccelerationMaximum,
	float GameScaleMinimum,
	float GameScaleMaximum,
	float AbsoluteAccelerationMinimum,
	float AbsoluteAccelerationMaximum,
	float AbsoluteScaleMinimum,
	float AbsoluteScaleMaximum )
{
	public static CollisionDamageDefinition FromFloats( ReadOnlySpan<float> v ) => new( v[0], v[1], v[2], v[3], v[4], v[5], v[6], v[7], v[8], v[9] );

	// Halo 3 replaces every field at or below zero with the globals' default cddf and keeps each minimum below its maximum.
	public CollisionDamageDefinition Resolve( in CollisionDamageDefinition defaults )
	{
		static float Pick( float own, float fallback ) => own > 0 ? own : fallback;
		var gameMax = Pick( GameAccelerationMaximum, defaults.GameAccelerationMaximum );
		var absoluteMax = Pick( AbsoluteAccelerationMaximum, defaults.AbsoluteAccelerationMaximum );
		return new(
			Pick( ApplyDamageScale, defaults.ApplyDamageScale ),
			Pick( ApplyRecoilDamageScale, defaults.ApplyRecoilDamageScale ),
			MathF.Min( Pick( GameAccelerationMinimum, defaults.GameAccelerationMinimum ), gameMax - 0.001f ),
			gameMax,
			Pick( GameScaleMinimum, defaults.GameScaleMinimum ),
			Pick( GameScaleMaximum, defaults.GameScaleMaximum ),
			MathF.Min( Pick( AbsoluteAccelerationMinimum, defaults.AbsoluteAccelerationMinimum ), absoluteMax - 0.001f ),
			absoluteMax,
			Pick( AbsoluteScaleMinimum, defaults.AbsoluteScaleMinimum ),
			Pick( AbsoluteScaleMaximum, defaults.AbsoluteScaleMaximum ) );
	}
}

// Reach's cddf (0x50): symmetric game and absolute halves, each with apply/friendly scales, a minimum speed, a mapping function and acceleration bounds.
public sealed record ReachCollisionDamageDefinition(
	float ApplyDamageScale,
	float FriendlyApplyDamageScale,
	float MinimumVelocity,
	byte[] GameDamageFunction,
	float GameAccelerationMinimum,
	float GameAccelerationMaximum,
	float AbsoluteApplyDamageScale,
	float AbsoluteFriendlyApplyDamageScale,
	float AbsoluteMinimumVelocity,
	byte[] AbsoluteDamageFunction,
	float AbsoluteAccelerationMinimum,
	float AbsoluteAccelerationMaximum )
{
	Gen3Function _gameFunction;
	Gen3Function _absoluteFunction;

	// Evaluates the game damage mapping curve at normalized acceleration t (0-1).
	public float EvaluateGameDamage( float t ) => (_gameFunction ??= new Gen3Function( GameDamageFunction ?? [] )).Evaluate( t );

	// Evaluates the absolute damage mapping curve at normalized acceleration t (0-1).
	public float EvaluateAbsoluteDamage( float t ) => (_absoluteFunction ??= new Gen3Function( AbsoluteDamageFunction ?? [] )).Evaluate( t );

	// Reach replaces zero/negative scales and min speeds from the globals default cddf, replaces accel bounds only when both ends are <= 0, and clamps each min below max - 0.001.
	public ReachCollisionDamageDefinition Resolve( ReachCollisionDamageDefinition defaults )
	{
		static float Pick( float own, float fallback ) => own > 0f ? own : fallback;
		var apply = ApplyDamageScale;
		var friendly = FriendlyApplyDamageScale;
		var minVel = MinimumVelocity;
		var gameMin = GameAccelerationMinimum;
		var gameMax = GameAccelerationMaximum;
		var absMinVel = AbsoluteMinimumVelocity;
		var absMin = AbsoluteAccelerationMinimum;
		var absMax = AbsoluteAccelerationMaximum;

		if ( defaults is not null )
		{
			apply = Pick( apply, defaults.ApplyDamageScale );
			friendly = Pick( friendly, defaults.FriendlyApplyDamageScale );
			minVel = Pick( minVel, defaults.MinimumVelocity );
			absMinVel = Pick( absMinVel, defaults.AbsoluteMinimumVelocity );
			if ( !(gameMin > 0f) && !(gameMax > 0f) )
			{
				gameMin = defaults.GameAccelerationMinimum;
				gameMax = defaults.GameAccelerationMaximum;
			}
			if ( !(absMin > 0f) && !(absMax > 0f) )
			{
				absMin = defaults.AbsoluteAccelerationMinimum;
				absMax = defaults.AbsoluteAccelerationMaximum;
			}
		}

		return this with
		{
			ApplyDamageScale = apply,
			FriendlyApplyDamageScale = friendly,
			MinimumVelocity = minVel,
			GameAccelerationMinimum = MathF.Min( gameMin, gameMax - 0.001f ),
			GameAccelerationMaximum = gameMax,
			AbsoluteMinimumVelocity = absMinVel,
			AbsoluteAccelerationMinimum = MathF.Min( absMin, absMax - 0.001f ),
			AbsoluteAccelerationMaximum = absMax,
		};
	}
}

// Halo 3's collision damage (havok_collision_damage), shared with Halo 2: what an impact between two objects deals to each.
public static class VehicleCollisionDamage
{
	// Below this speed for both objects an impact deals nothing.
	public const float MinimumImpactSpeed = 1.5f;

	// An object slower than this takes no absolute (environment) damage.
	public const float MinimumAbsoluteSpeed = 4f;

	// Halo 3 skips a scale whose acceleration range is narrower than this.
	const float MinimumRange = 0.0001f;

	// The impact's strength on a victim struck by a hitter: the impulse (the hitter's change of speed in world units per second), weighted by how much of the hitter's speed is its own and not shared with the victim.
	public static float Impact( float impulse, Vector3 victimVelocity, Vector3 hitterVelocity, in CollisionDamageDefinition hitter, bool allies )
	{
		var hitterSpeed = HitterSpeed( victimVelocity, hitterVelocity );
		var maximum = MathF.Max( victimVelocity.Length(), hitterSpeed );
		if ( maximum < MinimumImpactSpeed ) return 0;
		return impulse * (hitterSpeed / maximum) * (allies ? hitter.ApplyRecoilDamageScale : hitter.ApplyDamageScale);
	}

	// The hitter's velocity without any part along the victim's own motion.
	public static float HitterSpeed( Vector3 victimVelocity, Vector3 hitterVelocity )
	{
		var along = Vector3.Dot( hitterVelocity, victimVelocity );
		var square = victimVelocity.LengthSquared();
		if ( along > 0 && square > 0 ) hitterVelocity -= victimVelocity * (along / square);
		return hitterVelocity.Length();
	}

	// The fraction of the victim's vitality an impact takes, from the victim's game acceleration and scale bounds.
	public static float ImpactAmount( float impact, in CollisionDamageDefinition victim ) =>
		Scale( impact, victim.GameAccelerationMinimum, victim.GameAccelerationMaximum, victim.GameScaleMinimum, victim.GameScaleMaximum );

	// The fraction an object's own change of speed takes when it is moving faster than MinimumAbsoluteSpeed.
	public static float AbsoluteAmount( float speed, float speedChange, in CollisionDamageDefinition own ) =>
		speed > MinimumAbsoluteSpeed
			? Scale( speedChange, own.AbsoluteAccelerationMinimum, own.AbsoluteAccelerationMaximum, own.AbsoluteScaleMinimum, own.AbsoluteScaleMaximum )
			: 0;

	static float Scale( float value, float minimum, float maximum, float low, float high )
	{
		if ( !(value > minimum) || maximum - minimum < MinimumRange ) return 0;
		var amount = low + (value - minimum) * (high - low) / (maximum - minimum);
		return Math.Clamp( amount, MathF.Min( low, high ), MathF.Max( low, high ) );
	}

	// Damage points for an impact amount: the collision damage effect is scaled by the victim's current vitality over its upper bound, plus a fifth when the amount is lethal.
	public static float ImpactPoints( float amount, float currentVitality, float damageUpperBound )
	{
		if ( !(amount > 0) ) return 0;
		if ( !(damageUpperBound > 0.001f) ) return amount * damageUpperBound;
		var multiplier = currentVitality / damageUpperBound + 0.0001f + (amount >= 1 ? 0.2f : 0);
		return amount * damageUpperBound * multiplier;
	}

	// Damage points for an absolute amount: it leaves at most (1 - amount) of the maximum, and never takes a damaged object below a twentieth.
	public static float AbsolutePoints( float amount, float currentVitality, float maximumVitality )
	{
		if ( !(amount > 0) || !(maximumVitality > 0) ) return 0;
		var target = maximumVitality * (1 - amount);
		if ( currentVitality < maximumVitality ) target = MathF.Max( target, maximumVitality * 0.05f );
		return MathF.Max( 0, currentVitality - target );
	}

	// Reach impact strength: gates on each object's own MinimumVelocity using raw speeds, then scales the impulse by hitterSpeed / max and the hitter's apply or friendly scale.
	public static float ReachImpact( float impulse, float victimSpeed, float hitterSpeed, ReachCollisionDamageDefinition victim, ReachCollisionDamageDefinition hitter, bool allies )
	{
		if ( victim is null || hitter is null ) return 0f;
		if ( victimSpeed < victim.MinimumVelocity && hitterSpeed < hitter.MinimumVelocity ) return 0f;
		var maximum = MathF.Max( victimSpeed, hitterSpeed );
		if ( maximum < 0.001f ) return 0f;
		var scale = allies ? hitter.FriendlyApplyDamageScale : hitter.ApplyDamageScale;
		return impulse * (hitterSpeed / maximum) * scale;
	}

	// Reach game impact amount: evaluates the victim's cddf game mapping curve over its acceleration bounds, clamped to 0-1.
	public static float ReachImpactAmount( float impact, ReachCollisionDamageDefinition victim )
	{
		if ( victim is null ) return 0f;
		var range = victim.GameAccelerationMaximum - victim.GameAccelerationMinimum;
		if ( !(impact > victim.GameAccelerationMinimum) || range < MinimumRange ) return 0f;
		var t = Math.Clamp( (impact - victim.GameAccelerationMinimum) / range, 0f, 1f );
		return Math.Clamp( victim.EvaluateGameDamage( t ), 0f, 1f );
	}

	// Reach absolute damage amount: takes max(dynamicImpulse * hitter absolute scale, environmentImpulse) above AbsoluteMinimumVelocity and evaluates the victim's absolute curve.
	public static float ReachAbsoluteAmount( float victimSpeed, float environmentImpulse, float dynamicImpulse, ReachCollisionDamageDefinition victim, ReachCollisionDamageDefinition hitter = null, bool allies = false )
	{
		if ( victim is null ) return 0f;
		var scaledDynamic = hitter is not null
			? dynamicImpulse * (allies ? hitter.AbsoluteFriendlyApplyDamageScale : hitter.AbsoluteApplyDamageScale)
			: dynamicImpulse;
		var deltaV = MathF.Max( scaledDynamic, environmentImpulse );
		var range = victim.AbsoluteAccelerationMaximum - victim.AbsoluteAccelerationMinimum;
		if ( !(victimSpeed > victim.AbsoluteMinimumVelocity) || !(deltaV > victim.AbsoluteAccelerationMinimum) || range < MinimumRange ) return 0f;
		var t = Math.Clamp( (deltaV - victim.AbsoluteAccelerationMinimum) / range, 0f, 1f );
		return Math.Clamp( victim.EvaluateAbsoluteDamage( t ), 0f, 1f );
	}

	// Reach absolute damage points: non-lethal hits always keep a 5% floor, while lethal hits (amount >= 1) clear the floor and add 0.2 * upper * amount.
	public static float ReachAbsolutePoints( float amount, float currentVitality, float maximumVitality, float damageUpperBound )
	{
		if ( !(amount > 0f) || !(maximumVitality > 0f) ) return 0f;
		var target = maximumVitality * (1f - amount);
		if ( amount < 1f ) target = MathF.Max( target, maximumVitality * 0.05f );
		if ( !(currentVitality > target) ) return 0f;
		var baseDamage = damageUpperBound * amount;
		if ( !(baseDamage > MinimumRange) ) return 0f;
		var multiplier = (currentVitality - target) / baseDamage + (amount >= 1f ? 0.2f : 0f);
		return baseDamage * multiplier;
	}
}

// Which impact scale an object pair uses: a character, a vehicle (Halo 3 only), a pair of dynamic bodies, or anything else.
public enum VehicleImpactKind { Default, Character, Vehicle, Dynamic }

// What one contact plays this tick: an impact at a scale, and the scrape or roll loop it holds.
public enum VehicleImpactLoop { None, Rolling, Sliding }

public readonly record struct VehicleImpactEvent( float Scale, VehicleImpactLoop Loop, float LoopScale, bool LoopStarted, bool LoopStopped );

// One contact's impact sounds and effects (c_impact): a collision plays once at a scale from its impulse, a held contact rolls or scrapes as a loop.
public sealed class VehicleImpactTracker
{
	// Impact scale bounds by kind: Halo 3's 0.3..2 default and character, 0.6..4 vehicle, 0.05..0.5 between dynamic bodies; Halo 2 has no vehicle kind and its characters use 1..5.
	public readonly record struct Range( float Minimum, float Maximum, float MinimumSpeed );

	public static Range RangeOf( bool halo2, VehicleImpactKind kind ) => (halo2, kind) switch
	{
		(_, VehicleImpactKind.Dynamic) => new( 0.05f, 0.5f, 0.5f ),
		(false, VehicleImpactKind.Vehicle) => new( 0.6f, 4f, 0.5f ),
		(true, VehicleImpactKind.Character) => new( 1f, 5f, 1f ),
		_ => new( 0.3f, 2f, 0.5f ),
	};

	// An impact also needs the body to have moved this fast (rad/s) or the speed of its range.
	const float MinimumAngularSpeed = MathF.PI / 2;
	const float MinimumRollingSpeed = 0.05f;
	const float MaximumRollingSpeed = 0.5f;
	const float MaximumSlidingSpeed = 4f;
	const float RollingSpeedRatio = 1.25f;
	// A repeat within this many seconds must be this much louder than the last.
	const float RepeatSeconds = 0.2f;
	const float RepeatScale = 1.3f;
	// Loops start after this many ticks of rolling or sliding and hold at least this long.
	const int LoopStartTicks = 3;
	const float LoopHoldSeconds = 0.5f;

	readonly Range _range;
	readonly float _tick;
	int _activation = -1;
	int _state;
	float _reference;
	bool _queued;
	float _queuedScore;
	int _lastPlayedTick = -1;
	float _lastPlayedScore;
	int _sinceImpulse = 127;
	int _sinceLoop = 127;
	int _loopTicks;
	float _rollingScale;
	float _slidingScale;
	readonly float[] _speeds = new float[3];
	int _speedIndex;
	int _now;

	public VehicleImpactLoop Loop { get; private set; }

	public VehicleImpactTracker( Range range, float tickLength = 1 / 30f )
	{
		_range = range;
		_tick = tickLength;
	}

	// One tick of a contact: its impulse (change of speed into the surface), the body's speed and spin relative to the other object, and the slip speed along the surface.
	public VehicleImpactEvent Tick( float impulse, float speed, float angularSpeed, float slipSpeed )
	{
		_now++;
		// The fastest speed over the last three ticks.
		_speeds[_speedIndex] = speed;
		_speedIndex = (_speedIndex + 1) % _speeds.Length;
		var recentSpeed = MathF.Max( _speeds[0], MathF.Max( _speeds[1], _speeds[2] ) );

		var collisionScale = 0f;
		if ( (recentSpeed > _range.MinimumSpeed || angularSpeed > MinimumAngularSpeed) && impulse > _range.Minimum )
		{
			_activation = 0;
			collisionScale = (MathF.Min( impulse, _range.Maximum ) - _range.Minimum) / (_range.Maximum - _range.Minimum);
		}
		else if ( speed > MinimumRollingSpeed && (slipSpeed < 0.001f || speed / slipSpeed > RollingSpeedRatio) )
		{
			_activation = 2;
			_rollingScale = (MathF.Min( speed, MaximumRollingSpeed ) - MinimumRollingSpeed) / (MaximumRollingSpeed - MinimumRollingSpeed);
		}
		else if ( slipSpeed > MinimumRollingSpeed )
		{
			_activation = 3;
			_slidingScale = (MathF.Min( slipSpeed, MaximumSlidingSpeed ) - MinimumRollingSpeed) / (MaximumSlidingSpeed - MinimumRollingSpeed);
		}
		else _activation = 1;

		// A collision is queued on its second tick, or when it ends after one.
		if ( _activation == 0 )
		{
			if ( _state == 0 ) _reference = 0;
			_reference = MathF.Max( _reference, collisionScale );
			if ( _state == 1 ) Queue( _reference );
			_state = 1;
		}
		else
		{
			if ( _state != 0 ) Queue( _reference );
			_state = 0;
		}
		_loopTicks = _activation is 2 or 3 ? Math.Min( _loopTicks + 1, 126 ) : 0;

		var scale = 0f;
		var started = false;
		var stopped = false;
		var loopScale = Loop == VehicleImpactLoop.Sliding ? _slidingScale : _rollingScale;
		// A rolling loop gives way to a hit when quiet or when the hit is hard; a scrape never does.
		var interrupts = Loop == VehicleImpactLoop.None || (Loop == VehicleImpactLoop.Rolling && (loopScale < 0.5f || _queuedScore > 0.25f));
		if ( _queued && _sinceImpulse > 2 && interrupts )
		{
			scale = Math.Clamp( _queuedScore, 0, 1 );
			_lastPlayedTick = _now;
			_lastPlayedScore = scale;
			_sinceImpulse = 0;
			_state = 0;
		}
		else if ( _activation == 1 && Loop != VehicleImpactLoop.None && _sinceLoop * _tick > LoopHoldSeconds )
		{
			Loop = VehicleImpactLoop.None;
			stopped = true;
		}
		else if ( _activation is 2 or 3 && _loopTicks >= LoopStartTicks && Desired != Loop && _sinceLoop * _tick > LoopHoldSeconds )
		{
			stopped = Loop != VehicleImpactLoop.None;
			Loop = Desired;
			started = true;
			_sinceLoop = 0;
		}
		_queued = false;
		_sinceImpulse = Math.Min( _sinceImpulse + 1, 126 );
		_sinceLoop = Math.Min( _sinceLoop + 1, 126 );
		loopScale = Loop == VehicleImpactLoop.Sliding ? _slidingScale : _rollingScale;
		return new( scale, Loop, Math.Clamp( loopScale, 0, 1 ), started, stopped );
	}

	VehicleImpactLoop Desired => _activation == 3 ? VehicleImpactLoop.Sliding : VehicleImpactLoop.Rolling;

	// The contact has ended: any loop stops.
	public bool End()
	{
		var had = Loop != VehicleImpactLoop.None;
		Loop = VehicleImpactLoop.None;
		return had;
	}

	void Queue( float score )
	{
		if ( score == 0 ) return;
		if ( _queued && score <= _queuedScore ) return;
		if ( _lastPlayedTick >= 0 && _now - _lastPlayedTick <= (int)(RepeatSeconds / _tick + 0.5f) && score <= _lastPlayedScore * RepeatScale ) return;
		_queuedScore = score;
		_queued = true;
	}
}
