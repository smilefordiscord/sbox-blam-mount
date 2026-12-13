using System;

namespace Blam.Vehicles;

using Quaternion = System.Numerics.Quaternion;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;
using Matrix4x4 = System.Numerics.Matrix4x4;

public sealed class HavokVehicleEngine
{
	const int NoShift = -2;
	const int Neutral = -1;
	const float FadeDuration = 0.45f;
	readonly HavokVehicleEngineDefinition definition;
	float fadeTime = FadeDuration;

	public int Gear { get; private set; } = Neutral;
	public int DesiredGear { get; private set; } = NoShift;
	public float Rpm { get; private set; }
	public float Throttle { get; private set; }
	public float LoadTorque { get; set; }
	public int FadeTicks { get; private set; } = 254;
	public int IdleTicks { get; private set; }
	public int UpTicks { get; private set; }
	public int DownTicks { get; private set; }
	public int ClutchInTicks { get; private set; }

	public float RpmFunctionScale => 0.5f + MathF.Abs( fadeTime / FadeDuration - 0.5f );
	public float WheelGroundSpeed => Ratio * Rpm;
	float Ratio => Gear < 0 ? 0f : definition.Gears[Gear].GearRatio;

	public HavokVehicleEngine( HavokVehicleEngineDefinition definition )
	{
		this.definition = definition;
	}

	public static float EvaluateTorque( in TorqueCurveDefinition curve, float rpm, float maximumRpm )
	{
		if ( maximumRpm <= 0.001f ) return 0f;
		var speed = rpm / maximumRpm;
		var peak = MathF.Max( 0.001f, curve.PeakTorqueScale );
		if ( speed < peak )
			return float.Lerp( curve.MinimumTorque, curve.MaximumTorque, speed / peak );
		if ( speed >= 1f )
			return float.Lerp( curve.TorqueAtMaxAngularVelocity, curve.TorqueAt2xMaxAngularVelocity, speed - 1f );

		if ( MathF.Abs( curve.MaximumTorque ) <= 0.001f ) return 0f;
		var fraction = float.Lerp( 1f, curve.TorqueAtMaxAngularVelocity / curve.MaximumTorque, (speed - peak) / (1f - peak) );
		if ( fraction is >= 0f and <= 1f ) fraction = MathF.Pow( fraction, curve.PastPeakTorqueExponent );
		return fraction * curve.MaximumTorque;
	}

	int SelectGear( float input, float speed, bool airborne, float dt )
	{
		if ( input == 0f )
			return speed < 0.25f || (!airborne && IdleTicks * dt > 1f) ? Neutral : Gear;
		if ( input < 0f ) return 0;
		if ( Gear < 1 ) return 1;

		var gear = definition.Gears[Gear];
		if ( !airborne && Gear + 1 < definition.Gears.Count && input >= speed &&
			speed > gear.EngineUpshiftScale && UpTicks * dt > gear.MinimumTimeToUpshift )
			return Gear + 1;
		if ( Gear > 1 && speed < gear.EngineDownshiftScale && DownTicks * dt > gear.MinimumTimeToDownshift )
			return Gear - 1;
		return Gear;
	}

	void Engage( int gear )
	{
		Gear = gear;
		DesiredGear = NoShift;
		ClutchInTicks = IdleTicks = UpTicks = DownTicks = 0;
	}

	// Gear ratios convert shaft speed directly to signed wu/s. The reaction is the signed longitudinal force.
	public void Step( float input, float dt, bool braking = false, bool airborne = false )
	{
		var max = definition.MaximumAngularVelocity;
		if ( dt <= 0f || max <= 0.001f || definition.Gears.Count < 2 ) return;

		input = braking ? 0f : Math.Clamp( input, -1f, 1f );
		var speed = Rpm / max;
		var requested = SelectGear( input, Math.Min( speed, 1f ), airborne, dt );
		var target = ClutchInTicks > 0 ? 0f : MathF.Abs( input );
		Throttle = Math.Clamp( Throttle + (target - Math.Min( speed, 1.5f )) * dt / 0.022f, 0f, 1f );
		FadeTicks = Math.Min( 254, FadeTicks + 1 );
		fadeTime = Math.Min( FadeDuration, fadeTime + dt );

		var previousRatio = Ratio;
		if ( requested != Gear && (Gear == Neutral || (requested > 0) != (Gear > 0)) )
			Engage( requested );
		else if ( DesiredGear != NoShift )
		{
			if ( ClutchInTicks * dt >= 0.05f - dt * 0.5f )
			{
				Engage( DesiredGear );
				if ( fadeTime >= FadeDuration )
				{
					FadeTicks = 0;
					fadeTime = 0f;
				}
			}
			else ClutchInTicks++;
		}
		else if ( requested != Gear )
		{
			DesiredGear = requested;
			ClutchInTicks = 1;
		}
		else if ( Gear >= 0 )
		{
			var current = definition.Gears[Gear];
			IdleTicks = input == 0f ? IdleTicks + 1 : 0;
			UpTicks = !airborne && speed > current.EngineUpshiftScale ? UpTicks + 1 : 0;
			DownTicks = speed < current.EngineDownshiftScale ? DownTicks + 1 : 0;
		}

		if ( Gear < 0 )
		{
			Rpm *= MathF.Pow( 0.95f, dt * 30f );
			return;
		}

		var gear = definition.Gears[Gear];
		var torque = float.Lerp( EvaluateTorque( gear.Cruising, Rpm, max ), EvaluateTorque( gear.Loaded, Rpm, max ), Throttle );
		Rpm += (torque + previousRatio * LoadTorque) * dt / Math.Max( 0.001f, definition.EngineMoment );
		Rpm = Math.Clamp( Rpm, max * 0.05f, max * 1.5f );
	}
}
