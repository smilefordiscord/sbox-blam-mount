using System;

namespace HaloShared;

// A damage effect's camera shake and temporary impulse, as both games' damage effect tags carry them.
public interface ICameraShakeTag {
	// Seconds.
	float CameraShakingDuration { get; }
	// Halo multiplies it by 30 as if it were seconds; CE's map building already stored it in ticks.
	float CameraShakingWobblePeriod { get; }
	string CameraShakingFalloffFunction { get; }
	string CameraShakingWobbleFunction { get; }
	float CameraShakingWobbleWeight { get; }
	float CameraShakingRandomTranslation { get; }
	float CameraShakingRandomRotation { get; }
	float TemporaryCameraImpulseDuration { get; }
	string TemporaryCameraImpulseFadeFunction { get; }
	float TemporaryCameraImpulseRotation { get; }
	float TemporaryCameraImpulsePushback { get; }
	float[] TemporaryCameraImpulseJitter { get; }
}

public static class CameraShakeOptions {
	[ConVar( "halo_camera_shake", Help = "Camera shake and impulses from damage effects: firing (each trigger's firing damage) and being hit.", Saved = true )]
	public static bool Enabled { get; set; } = true;
}

// The local player's camera shake and temporary impulse from damage effects, including each trigger's firing damage; each game's CameraShake derives from this and keeps its own.
// A new shake replaces the current one if it lasts longer than what's left or is stronger.
// Each frame the shake is the falloff of the time left times the wobble, along a fresh random axis and direction.
// The impulse from damage taken snaps the view back for a moment, like a melee to the face.
// Halo 2 counts both down at the end of each tick and eases their fade between ticks; CE counts them down as frames draw (IHaloGame.CameraShakeEasesBetweenTicks).
public abstract class CameraShaker<TGame> where TGame : IHaloGame {
	protected CameraShaker() { }

	public static bool Enabled => CameraShakeOptions.Enabled;

	static ICameraShakeTag _effect;
	static float _zeroScaleFactor;
	static float _durationTicks;
	static float _periodTicks;
	static int _timeLeft;
	static bool _justStarted;
	static long _lastTick = -1;

	public static void Apply( ICameraShakeTag effect, float scale = 1 ) {
		if ( effect is null ) return;
		if ( TGame.CameraShakeEasesBetweenTicks ) CountDown();

		// The tag's zero scale factor is always 0, so the intensity is just the scale.
		var intensity = scale;
		var duration = WorldUnits.TicksPerSecond * effect.CameraShakingDuration;

		if ( _timeLeft < duration || intensity > _zeroScaleFactor || (intensity >= _zeroScaleFactor && _timeLeft < duration) ) {
			_effect = effect;
			_zeroScaleFactor = intensity;
			_durationTicks = duration;
			_timeLeft = (short)duration;
			_periodTicks = WorldUnits.TicksPerSecond * effect.CameraShakingWobblePeriod;
			_justStarted = true;
		}
	}

	// The camera tips away from the blow and is pushed along it, fading over the impulse's duration.
	// direction is the way the damage travelled, taken flat relative to facingYaw.
	// It replaces the current impulse by the same rule as the shake; PlayerEffects handles the permanent aim impulse.
	public static void Impulse( ICameraShakeTag effect, Vector3 direction, float facingYaw, float scale = 1 ) {
		if ( effect is null ) return;
		if ( TGame.CameraShakeEasesBetweenTicks ) CountDown();

		// This zero scale factor is always 0 in the tag too.
		var intensity = scale;
		var duration = WorldUnits.TicksPerSecond * effect.TemporaryCameraImpulseDuration;

		if ( !(_impulseDurationTicks > _impulseTimeLeft || intensity > _impulseZeroScaleFactor ||
			(intensity >= _impulseZeroScaleFactor && _impulseTimeLeft < duration)) )
			return;

		var flat = direction.WithZ( 0 );
		var facing = Rotation.FromYaw( facingYaw ).Forward.WithZ( 0 );
		if ( flat.LengthSquared < 1e-6f || facing.LengthSquared < 1e-6f ) return;
		flat = flat.Normal;
		facing = facing.Normal;

		// The blow in the player's frame of x forward, y left, which matches camera space.
		var angle = MathF.Acos( Math.Clamp( Vector3.Dot( facing, flat ), -1, 1 ) );
		if ( facing.x * flat.y - facing.y * flat.x < 0 ) angle = -angle;

		_impulse = effect;
		_impulseZeroScaleFactor = intensity;
		_impulseDurationTicks = duration;
		_impulseTimeLeft = (short)duration;
		_impulseDirection = new Vector3( MathF.Cos( angle ), MathF.Sin( angle ), 0 );

		// Jitter: a random length within the tag's bounds, perpendicular to the blow at a random angle around it.
		var jitter = effect.TemporaryCameraImpulseJitter is { Length: > 1 } j ? j : new float[] { 0, 0 };
		var magnitude = Game.Random.Float( jitter[0], jitter[1] );
		var around = Game.Random.Float( 0, 360 );
		var side = Vector3.Cross( _impulseDirection, Vector3.Up ).Normal;
		_impulseJitter = Rotation.FromAxis( _impulseDirection, around ) * side * magnitude;
		_impulseJustStarted = true;
	}

	public static void Reset() {
		_effect = null;
		_zeroScaleFactor = 0;
		_timeLeft = 0;
		_justStarted = false;
		_impulse = null;
		_impulseZeroScaleFactor = 0;
		_impulseDurationTicks = 0;
		_impulseTimeLeft = 0;
		_impulseJustStarted = false;
	}

	static ICameraShakeTag _impulse;
	static float _impulseZeroScaleFactor;
	static float _impulseDurationTicks;
	static int _impulseTimeLeft;
	static bool _impulseJustStarted;
	// The blow, flat in camera space.
	static Vector3 _impulseDirection;
	// World units, in camera space.
	static Vector3 _impulseJitter;

	// Halo 2's end of tick count down, for each tick finished since the last call.
	// The time left drops a tick and a new effect stops being drawn at full strength.
	static void CountDown() {
		var finished = HaloTick.Count - (Game.ActiveScene is { IsFixedUpdate: true } ? 1 : 0);
		var ticks = _lastTick < 0 ? 0 : (int)Math.Clamp( finished - _lastTick, 0, short.MaxValue );
		_lastTick = finished;
		if ( ticks == 0 ) return;

		_timeLeft = Math.Max( _timeLeft - ticks, 0 );
		_impulseTimeLeft = Math.Max( _impulseTimeLeft - ticks, 0 );
		_justStarted = false;
		_impulseJustStarted = false;
	}

	// This frame's camera effect in camera space: a rotation after the camera's own, and an offset in inches.
	// The shake is applied inside the impulse's frame.
	public static (Rotation Rotation, Vector3 Offset) Sample() {
		(Rotation Rotation, Vector3 Offset) impulse, shake;
		if ( TGame.CameraShakeEasesBetweenTicks ) {
			CountDown();
			if ( !Enabled ) return (Rotation.Identity, Vector3.Zero);

			// The fades run on the time left less the frame's way into the next tick.
			var fraction = HaloTick.Fraction;
			impulse = SampleImpulse( fraction );
			shake = SampleShake( fraction );
		}
		else {
			// CE counts the ticks the game advanced since the last frame off after drawing them, even with the shake turned off.
			var tick = HaloTick.Count;
			var elapsed = _lastTick < 0 ? 0 : (int)Math.Clamp( tick - _lastTick, 0, short.MaxValue );
			_lastTick = tick;

			var impulseDrawn = _impulse is not null && (_impulseTimeLeft > 0 || _impulseJustStarted);
			impulse = SampleImpulse( 0 );
			if ( impulseDrawn ) {
				_impulseJustStarted = false;
				_impulseTimeLeft -= elapsed;
			}

			var shakeDrawn = _effect is not null && (_timeLeft > 0 || _justStarted);
			shake = SampleShake( 0 );
			if ( shakeDrawn ) {
				_justStarted = false;
				_timeLeft -= elapsed;
			}
			if ( !Enabled ) return (Rotation.Identity, Vector3.Zero);
		}

		return (impulse.Rotation * shake.Rotation, impulse.Offset + impulse.Rotation * shake.Offset);
	}

	// Full until it has been drawn once (CE) or the tick it started in ends (Halo 2), then the fade function of the time left times the intensity.
	// That fraction of the rotation tips the camera away from the blow, and of the pushback and jitter moves it.
	static (Rotation Rotation, Vector3 Offset) SampleImpulse( float fraction ) {
		if ( _impulse is null || !(_impulseTimeLeft > 0 || _impulseJustStarted) ) return (Rotation.Identity, Vector3.Zero);

		float scale;
		if ( _impulseJustStarted || (!TGame.CameraShakeEasesBetweenTicks && _impulseDurationTicks <= 0) ) scale = 1;
		else scale = TGame.FadeFunction( _impulse.TemporaryCameraImpulseFadeFunction, 1 - (_impulseDurationTicks - (_impulseTimeLeft - fraction)) / _impulseDurationTicks ) * _impulseZeroScaleFactor;

		var axis = Vector3.Cross( Vector3.Up, _impulseDirection );
		var degrees = scale * _impulse.TemporaryCameraImpulseRotation;
		var rotation = degrees != 0 && axis.LengthSquared > 1e-6f ? Rotation.FromAxis( axis.Normal, degrees ) : Rotation.Identity;
		var translation = scale * _impulse.TemporaryCameraImpulsePushback;
		var offset = WorldUnits.ToInches( 1 ) * (_impulseDirection * translation + _impulseJitter * scale);
		return (rotation, offset);
	}

	// The wobble's phase steps with whole ticks.
	static (Rotation Rotation, Vector3 Offset) SampleShake( float fraction ) {
		if ( _effect is null || !(_timeLeft > 0 || _justStarted) ) return (Rotation.Identity, Vector3.Zero);

		float scale;
		if ( _justStarted ) scale = 1;
		else scale = TGame.FadeFunction( _effect.CameraShakingFalloffFunction, 1 - (_durationTicks - (_timeLeft - fraction)) / _durationTicks ) * _zeroScaleFactor;

		var weight = _effect.CameraShakingWobbleWeight;
		var phase = _periodTicks > 0 ? (_durationTicks - _timeLeft) / _periodTicks : 0;
		var magnitude = (HaloFunctions.Periodic( _effect.CameraShakingWobbleFunction, phase ) * weight + (1 - weight)) * scale;
		var translation = MathF.Max( magnitude * _effect.CameraShakingRandomTranslation, 0 );
		var rotation = MathF.Max( magnitude * _effect.CameraShakingRandomRotation, 0 );

		// The whole angle about a random axis, and the whole translation in a random direction.
		var shake = rotation != 0 ? Rotation.FromAxis( RandomDirection(), rotation ) : Rotation.Identity;
		var offset = translation != 0 ? RandomDirection() * WorldUnits.ToInches( translation ) : Vector3.Zero;
		return (shake, offset);
	}

	// Halo picks a vertex of a 16 segment geosphere; a uniform direction is the same without the table.
	static Vector3 RandomDirection() {
		var z = Game.Random.Float( -1, 1 );
		var angle = Game.Random.Float( 0, MathF.PI * 2 );
		var r = MathF.Sqrt( 1 - z * z );
		return new Vector3( r * MathF.Cos( angle ), r * MathF.Sin( angle ), z );
	}
}
