using System;
using System.Linq;
using Blam.Halo3.Tags;

namespace Blam.Vehicles;

// Halo's vehicle engine and automatic gearbox, one update per game tick. Gear 0 is reverse, -1 neutral.
public sealed class HavokVehicleEngine
{
	public const int Neutral = -1;
	const int NoShift = -2;
	const float FadeLength = 0.45f;

	readonly HavokVehicleEngineDefinition definition;
	readonly bool fade;
	readonly float Dt;
	readonly int clutchTicks, fadeTicks, countScale;
	readonly (Halo3Function Loaded, Halo3Function Cruising)[] functions;

	public HavokVehicleEngine( HavokVehicleEngineDefinition definition, HavokVehicleRules rules )
	{
		this.definition = definition;
		fade = rules.EngineShiftFade;
		Dt = rules.TickLength;
		countScale = rules.TickCountScale;
		clutchTicks = 2 * countScale;
		fadeTicks = 14 * countScale;
		functions = definition.Gears.Select( g => g.LoadedFunction is null ? default : (new Halo3Function( g.LoadedFunction ), new Halo3Function( g.CruisingFunction ?? [] )) ).ToArray();
	}

	public HavokVehicleEngineDefinition Definition => definition;
	public int Gear { get; private set; } = Neutral;
	public int PendingGear { get; private set; } = NoShift;
	public float AngularVelocity { get; private set; }
	public float Throttle { get; private set; }
	public float LoadTorque { get; set; }
	public int Clutch { get; private set; }
	public int GearTicks { get; private set; }
	public int UpTicks { get; set; }
	public int DownTicks { get; private set; }
	public int FadeTicksElapsed { get; private set; } = 254;
	public int ShiftCount { get; private set; }

	public float MaximumAngularVelocity => definition.MaximumAngularVelocity;
	public float Ratio => Gear >= 0 && Gear < definition.Gears.Count ? definition.Gears[Gear].GearRatio : 0f;
	public float WheelSpeed => Ratio * AngularVelocity;
	public bool ClutchIn => Clutch > 0;

	// The engine function's dip after a shift: 1 normally, falling to 0.5 and back over 0.45 s (Halo 3 only).
	public float ShiftDip => fade ? 0.5f + MathF.Abs( MathF.Min( FadeTicksElapsed * Dt, FadeLength ) / FadeLength - 0.5f ) : 1f;

	float Scale => definition.MaximumAngularVelocity > 0.001f ? AngularVelocity / definition.MaximumAngularVelocity : 0f;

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
		var fraction = float.Lerp( 1f, curve.TorqueAtMaxAngularVelocity / curve.MaximumTorque, (speed - peak) / MathF.Max( 0.001f, 1f - peak ) );
		if ( fraction is >= 0f and <= 1f ) fraction = MathF.Pow( fraction, curve.PastPeakTorqueExponent );
		return fraction * curve.MaximumTorque;
	}

	// Reach's torque curve: a function of the engine speed fraction clamped to 0-1.
	public static float EvaluateTorque( Halo3Function curve, float rpm, float maximumRpm ) =>
		MathF.Abs( maximumRpm ) < 0.0001f ? 0f : curve.Evaluate( Math.Clamp( rpm / maximumRpm, 0f, 1f ) );

	// The gear the engine should be in. Throttle is signed; locked keeps the current gear for any non-zero throttle (tanks).
	public int DesiredGear( float throttle, bool braking, bool hasDriver, bool locked )
	{
		var count = definition.Gears.Count;
		if ( braking ) throttle = 0f;
		var gear = Gear;
		var s = Math.Clamp( Scale, 0f, 1f );
		if ( throttle == 0f )
		{
			if ( AngularVelocity < 0.25f * definition.MaximumAngularVelocity || (!hasDriver && GearTicks * Dt > 1f) )
				gear = Neutral;
		}
		else if ( locked ) { }
		else if ( throttle < 0f ) gear = 0;
		else
		{
			if ( gear < 1 ) gear = 1;
			else if ( gear < count )
			{
				var current = definition.Gears[gear];
				var from = gear;
				var up = UpTicks > MathF.Ceiling( current.MinimumTimeToUpshift * 30f ) * countScale && throttle >= s && s > current.EngineUpshiftScale;
				if ( up ) gear = Math.Clamp( from + 1, 1, count - 1 );
				// Both games test the downshift after the upshift and let it win, so a top gear whose upshift scale is 0 still shifts down.
				if ( DownTicks > MathF.Ceiling( current.MinimumTimeToDownshift * 30f ) * countScale && s < current.EngineDownshiftScale )
					gear = Math.Clamp( from - 1, 1, count - 1 );
			}
		}
		return gear >= count ? Neutral : gear;
	}

	// Engine update: input is the throttle magnitude, requested the desired gear, braking holds the clutch out.
	public void Update( float input, int requested, bool braking )
	{
		var max = definition.MaximumAngularVelocity;
		if ( max <= 0.001f || definition.Gears.Count == 0 ) return;
		if ( ClutchIn || braking ) input = 0f;
		var rpmScale = Math.Clamp( AngularVelocity, -0.5f * max, 1.5f * max ) / max;
		Throttle = Math.Clamp( Throttle + (input - rpmScale) * Dt / 0.022f, 0f, 1f );
		FadeTicksElapsed = Math.Min( FadeTicksElapsed + 1, 254 );
		var oldRatio = Ratio;

		if ( requested != Gear && PendingGear == NoShift && (Gear == Neutral || (requested >= 1) != (Gear >= 1)) )
			Shift( requested );
		else if ( requested == Gear && PendingGear == NoShift )
		{
			Clutch = 0;
			GearTicks = Math.Min( GearTicks + 1, 255 );
			if ( Gear >= 0 && Gear < definition.Gears.Count )
			{
				var gear = definition.Gears[Gear];
				UpTicks = rpmScale > gear.EngineUpshiftScale ? Math.Min( UpTicks + 1, 255 ) : 0;
				DownTicks = rpmScale < gear.EngineDownshiftScale ? Math.Min( DownTicks + 1, 255 ) : 0;
			}
		}
		else if ( PendingGear == NoShift )
		{
			PendingGear = requested;
			Clutch = 1;
		}
		else if ( Clutch >= clutchTicks )
		{
			Shift( PendingGear );
			if ( FadeTicksElapsed > fadeTicks ) FadeTicksElapsed = 0;
		}
		else Clutch++;

		// In neutral the engine only spins down (no torque, no floor); in gear it integrates and clamps to [0.05, 1.3] of the maximum.
		if ( Gear < 0 )
		{
			AngularVelocity *= 0.95f;
			return;
		}
		var torque = 0f;
		if ( Gear < definition.Gears.Count )
		{
			var gear = definition.Gears[Gear];
			torque = functions[Gear].Loaded is { } loaded
				? float.Lerp( EvaluateTorque( functions[Gear].Cruising, AngularVelocity, max ), EvaluateTorque( loaded, AngularVelocity, max ), Throttle )
				: float.Lerp( EvaluateTorque( gear.Cruising, AngularVelocity, max ), EvaluateTorque( gear.Loaded, AngularVelocity, max ), Throttle );
		}
		AngularVelocity += (torque + oldRatio * LoadTorque) / MathF.Max( 0.001f, definition.EngineMoment ) * Dt;
		AngularVelocity = Math.Clamp( AngularVelocity, 0.05f * max, 1.3f * max );
	}

	// Tank control writes the gear byte directly when the stick picks forward or reverse.
	public void SetGear( int gear ) => Gear = Math.Clamp( gear, Neutral, definition.Gears.Count - 1 );

	void Shift( int gear )
	{
		Gear = gear;
		PendingGear = NoShift;
		Clutch = 0;
		GearTicks = UpTicks = DownTicks = 0;
		ShiftCount++;
	}
}
