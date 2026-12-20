using System;

namespace Blam.Vehicles;

using Quaternion = System.Numerics.Quaternion;

// Reach's space fighter look parameters (space fighter block +0x5C..+0x84): the roll the roll button and side stick give, how the roll brakes, and the spring that levels it after a pause.
public sealed record SpaceFighterLookParams(
	float RollRate,
	float RollAcceleration,
	float RollDeceleration,
	float RollBrakeFraction,
	float AutoLevelDelay,
	float AutoLevelMaximumPitch,
	float AutoLevelVelocityLimit,
	float AutoLevelAccelerationLimit,
	float AutoLevelCancelRate,
	float AutoLevelSpringK,
	float AutoLevelSpringC );

// The player's look while driving a Reach space fighter (docs/reach/vehicle-sim.md): a full orientation that look input turns in its own frame, so turning while pitched rolls it; the roll is the unit's facing roll (+0x250) the hull banks by.
// Angles are radians, yaw left and pitch up positive, roll right positive.
public sealed class SpaceFighterLook
{
	const float PitchLimit = 1.5707f;
	const float InputHoldTime = 0.1f;

	public float Yaw { get; private set; }
	public float Pitch { get; private set; }
	public float Roll { get; private set; }
	public float RollVelocity { get; private set; }
	// Seconds without look input, capped at the auto-level delay, and the short hold after input.
	public float IdleTime { get; private set; }
	public float InputHold { get; private set; }
	public bool Leveling { get; private set; }

	// Takes a facing with no roll, as the look is when the driver gets in or a trick hands it back.
	public void Reset( float yaw, float pitch )
	{
		Yaw = yaw;
		Pitch = pitch;
		Roll = RollVelocity = IdleTime = InputHold = 0f;
		Leveling = false;
	}

	// One step: yaw and pitch are this step's look input, roll held is the roll button with the side stick (left positive) then rolling instead of the look levelling.
	public void Step( SpaceFighterLookParams p, float yawInput, float pitchInput, bool rollHeld, float sideStick, float dt )
	{
		var looking = yawInput != 0f || pitchInput != 0f;
		InputHold = MathF.Max( InputHold - dt, 0f );
		if ( looking )
		{
			InputHold = InputHoldTime;
			if ( rollHeld || yawInput * yawInput + pitchInput * pitchInput > (dt * p.AutoLevelCancelRate) * (dt * p.AutoLevelCancelRate) ) IdleTime = 0f;
		}
		else if ( rollHeld ) IdleTime = 0f;
		else IdleTime = MathF.Min( dt + IdleTime, p.AutoLevelDelay );
		if ( MathF.Abs( Pitch ) > p.AutoLevelMaximumPitch ) IdleTime = 0f;
		Leveling = IdleTime >= p.AutoLevelDelay;

		var rollStep = 0f;
		if ( rollHeld )
		{
			// The side stick sets a roll rate, reached at the acceleration and left at the deceleration.
			var change = -p.RollRate * sideStick - RollVelocity;
			var limit = dt * (RollVelocity * change < 0f ? p.RollDeceleration : p.RollAcceleration);
			RollVelocity = Clamp( RollVelocity + Math.Clamp( change, -limit, limit ), p.RollRate );
			rollStep = dt * RollVelocity;
		}
		else if ( Leveling )
		{
			// The spring softens toward the pitch limit, where levelling stops.
			var share = p.AutoLevelMaximumPitch > 0.0001f ? MathF.Min( MathF.Abs( Pitch ), p.AutoLevelMaximumPitch ) / p.AutoLevelMaximumPitch : 0f;
			var soft = 1f - share * share;
			var roll = Roll;
			var velocity = RollVelocity;
			Spring( ref roll, ref velocity, 0f, p.AutoLevelSpringK * soft, p.AutoLevelSpringC, dt, p.AutoLevelVelocityLimit * soft, p.AutoLevelAccelerationLimit );
			Roll = WrapPi( roll );
			RollVelocity = velocity;
		}
		else
		{
			// Released, the roll rate brakes at the deceleration, gentler below the brake fraction's share of it.
			var brake = p.RollDeceleration;
			var soft = p.RollDeceleration * p.RollBrakeFraction;
			var speed = MathF.Abs( RollVelocity );
			if ( soft > speed ) brake = p.RollDeceleration * (speed / soft);
			brake *= dt;
			RollVelocity = brake >= speed ? 0f : RollVelocity - MathF.Sign( RollVelocity ) * brake;
			rollStep = dt * RollVelocity;
		}

		var turned = Quaternion.Normalize( Euler( Yaw, Math.Clamp( Pitch, -PitchLimit, PitchLimit ), Roll ) * Euler( yawInput, pitchInput, rollStep ) );
		var (yaw, pitch, rollOut) = ToEuler( turned );
		Yaw = (yaw + MathF.Tau) % MathF.Tau;
		Pitch = pitch;
		Roll = rollOut;
	}

	static float Clamp( float value, float limit ) => MathF.Min( MathF.Max( value, -limit ), limit );

	static float WrapPi( float angle )
	{
		while ( angle < MathF.PI ) angle += MathF.Tau;
		while ( angle >= MathF.PI ) angle -= MathF.Tau;
		return angle;
	}

	// The game's spring: acceleration k (target - x) - c v within the acceleration limit, then x moves by v dt + a dt^2 / 2 and v within the velocity limit.
	static void Spring( ref float x, ref float v, float target, float k, float c, float dt, float velocityLimit, float accelerationLimit )
	{
		var a = MathF.Min( MathF.Max( k * (target - x) - c * v, -accelerationLimit ), accelerationLimit );
		x += v * dt + 0.5f * a * dt * dt;
		v = MathF.Min( MathF.Max( v + a * dt, -velocityLimit ), velocityLimit );
	}

	// Halo's euler order: yaw about up, then pitch (up positive) about left, then roll (right positive) about forward.
	public static Quaternion Euler( float yaw, float pitch, float roll ) =>
		Quaternion.CreateFromAxisAngle( System.Numerics.Vector3.UnitZ, yaw )
		* Quaternion.CreateFromAxisAngle( System.Numerics.Vector3.UnitY, -pitch )
		* Quaternion.CreateFromAxisAngle( System.Numerics.Vector3.UnitX, roll );

	public static (float Yaw, float Pitch, float Roll) ToEuler( Quaternion q )
	{
		var sinPitch = Math.Clamp( 2f * (q.W * q.Y - q.X * q.Z), -1f, 1f );
		var pitch = -MathF.Asin( sinPitch );
		if ( MathF.Abs( sinPitch ) > 0.99999f )
			return (2f * MathF.Sign( sinPitch ) * -MathF.Atan2( q.X, q.W ), pitch, 0f);
		var yaw = MathF.Atan2( 2f * (q.W * q.Z + q.X * q.Y), 1f - 2f * (q.Y * q.Y + q.Z * q.Z) );
		var roll = MathF.Atan2( 2f * (q.W * q.X + q.Y * q.Z), 1f - 2f * (q.X * q.X + q.Y * q.Y) );
		return (yaw, pitch, roll);
	}
}
