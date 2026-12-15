using Blam.Vehicles;
using HaloShared;

namespace HaloWeapons;

// The engine inputs a vehicle's object functions import, the one place they come from the simulation (docs/halo3/vehicles/audio.md section 2, docs/halo2/vehicles/audio.md section 2).
// Each reads the simulation's synced outputs; those marked APPROXIMATE stand in for a value Halo computes that the research hasn't traced.
public sealed partial class HavokVehicle
{
	sealed class FunctionsFile
	{
		public List<Halo2.Data.ObjectFunctionTag> Functions { get; set; }
	}

	Func<string, (float Value, bool Active)> _function;

	// State Halo keeps per tick for its inputs: the scout's and fighter's eased values, last rotation for the turn rate.
	float _tickTime;
	float _easedPower;
	float _easedThrust;
	Rotation? _lastRotation;
	float _turnRate;

	bool IsHalo2 => GameIdent == "halo2";

	void InitFunctions()
	{
		if ( IsHalo2 )
		{
			var tag = Halo2.Data.HaloDataStore.Tag<FunctionsFile>( VehicleTag );
			var functions = new Halo2.Combat.ObjectFunctions( tag?.Functions, AudioInput, Game.Random.Float( 0, 1 ) );
			_function = functions.Get;
			return;
		}
		var set = Sandbox.Mounting.Blam.Halo3.Halo3Mount.Current?.ReadVehicleFunctions( VehicleTag );
		_function = name => set?.Evaluate( name, AudioInput ) ?? (0, false);
	}

	// A function value the vehicle's attachments read, with whether it's active.
	(float Value, bool Active) FunctionValue( string name ) => _function?.Invoke( name ) ?? (0, false);

	// World units per second along the hull: forward, left, and overall.
	Vector3 LocalVelocity => WorldRotation.Inverse * (SimVelocity / WorldUnits.WorldScale);

	float? AudioInput( string name )
	{
		var def = Definition;
		if ( def is null ) return null;
		return name switch
		{
			"driver_seat_occupied" => Driver.IsValid() ? 1 : 0,
			"gunner_seat_occupied" => ActiveGunner is { IsValid: true } gunner && gunner != Driver ? 1 : 0,
			"driver_seat_power" => SeatPower,
			// HavokVehicle has no death yet, so the wreck loops (destroyed_audio = invert(alive)) stay off.
			"alive" => 1,
			// Halo 3 answers 1 while the boost control is held, else the boost fraction; Halo 2 the unit's boost envelope.
			"boost" => !IsHalo2 && BoostHeld ? 1 : BoostFraction,
			"hover" => Hover,
			"engine_rpm" => EngineRpmInput( def ),
			"engine_power" => EnginePowerInput( def ),
			"engine_power_left" when def.Kind == HavokVehicleKind.Vtol => RotorPower.x,
			"engine_power_right" when def.Kind == HavokVehicleKind.Vtol => RotorPower.y,
			// Halo 3's jeep handler: clamp(1 - engine throttle) x rpm / max.
			"engine_cruising" when def.Kind == HavokVehicleKind.HumanJeep && !IsHalo2 => Math.Clamp( 1 - MathF.Abs( EngineThrottle ), 0, 1 ) * EngineRpm,
			// INFERRED: Halo 2's Wraith, Spectre and Creep import engine_hack, which the research hasn't traced; taken as the non-jeep engine_power.
			"engine_hack" => IsHalo2 ? SpeedPower( def ) : null,
			"thrust" when def.Kind == HavokVehicleKind.AlienFighter => _easedThrust,
			"wingtip_contrail_new" when def.Fighter is { } fighter => (MathF.Sqrt( LocalVelocity.LengthSquared ) / MathF.Max( fighter.MaximumForwardSpeed, 0.001f ) * _easedThrust - 0.15f) / 0.15f,
			// APPROXIMATE: Halo 3's scout multiplies the boost fraction by scout state +8, which isn't traced; forward speed over the maximum stands in.
			"wingtip_contrail" when def.Scout is { } scout && !IsHalo2 => BoostFraction * MathF.Abs( LocalVelocity.x ) / MathF.Max( scout.MaximumForwardSpeed, 0.001f ),
			"speed_forward" => LocalVelocity.x / MathF.Max( MaximumForwardSpeed( def ), 0.001f ),
			// APPROXIMATE: tread grind isn't traced; the simulation's grounded wheel speed over 6 world units per second.
			"tread_grind" => Grounded ? GroundSpeed / 6 : 0,
			// APPROXIMATE: the turret's yaw rate over its aiming limit.
			"horizontal_aiming_change" => MathF.Abs( _aimRate.x ) / MathF.Max( def.AimingVelocityMax, 0.1f ),
			_ => null,
		};
	}

	// Engine rpm over its maximum: Halo 3's jeep and tank multiply by the shift dip (rpm_function_scale), its chopper and Halo 2 don't.
	float EngineFraction( HavokVehicleDefinition def ) =>
		Math.Clamp( !IsHalo2 && def.Kind is HavokVehicleKind.HumanJeep or HavokVehicleKind.HumanTank ? EngineRpm * EngineShiftDip : EngineRpm, 0, 1 );

	float? EngineRpmInput( HavokVehicleDefinition def ) => def.Kind switch
	{
		HavokVehicleKind.HumanJeep or HavokVehicleKind.HumanTank or HavokVehicleKind.Chopper => EngineFraction( def ),
		// Halo 3's fighter: the larger of its forward and slide speed states over their maximums.
		HavokVehicleKind.AlienFighter when !IsHalo2 && def.Fighter is { } f => MathF.Max( MathF.Abs( SpeedState.x ) / MathF.Max( f.MaximumForwardSpeed, 0.001f ), MathF.Abs( SpeedState.y ) / MathF.Max( f.MaximumLeftSlide, 0.001f ) ),
		// Halo 3's VTOL: the larger rotor's lift over the last 4 ticks.
		HavokVehicleKind.Vtol => MathF.Max( RotorPower.x, RotorPower.y ),
		// Scouts and fighters have no engine in Halo 2.
		_ => IsHalo2 ? 0 : null,
	};

	float? EnginePowerInput( HavokVehicleDefinition def )
	{
		switch ( def.Kind )
		{
			case HavokVehicleKind.HumanJeep or HavokVehicleKind.HumanTank or HavokVehicleKind.Chopper:
				// Off while the driver's seat has no power (Halo 2 reads seat power; Halo 3's unit field is taken to be the same).
				if ( SeatPower <= 0 ) return 0;
				return IsHalo2 ? MathF.Max( EngineFraction( def ), 1e-6f ) : EngineFraction( def );
			case HavokVehicleKind.Vtol:
				return (RotorPower.x + RotorPower.y) / 2;
			case HavokVehicleKind.AlienScout when !IsHalo2:
				return _easedPower;
			default:
				return IsHalo2 ? SpeedPower( def ) : null;
		}
	}

	// Halo 2's engine_power for scouts and fighters: w x |speed state| / max forward + (1 - w) x |forward speed| / max(forward, reverse), w = min(1, 0.5 + 0.1 x ticks off the ground).
	float SpeedPower( HavokVehicleDefinition def )
	{
		var forward = MaximumForwardSpeed( def );
		var reverse = def.Scout?.MaximumReverseSpeed ?? def.Fighter?.MaximumReverseSpeed ?? forward;
		var w = MathF.Min( 1, 0.5f + 0.1f * AirborneTicks );
		return w * MathF.Abs( SpeedState.x ) / MathF.Max( forward, 0.001f ) + (1 - w) * MathF.Abs( LocalVelocity.x ) / MathF.Max( MathF.Max( forward, reverse ), 0.001f );
	}

	static float MaximumForwardSpeed( HavokVehicleDefinition def ) => def.Scout?.MaximumForwardSpeed ?? def.Fighter?.MaximumForwardSpeed ?? 1;

	// Advances the inputs Halo eases per tick.
	void TickAudioInputs( float dt )
	{
		var def = Definition;
		if ( def is null ) return;
		if ( _lastRotation is { } last && dt > 0 )
		{
			var delta = WorldRotation * last.Inverse;
			_turnRate = MathF.Abs( delta.Angle() ).DegreeToRadian() / dt;
		}
		_lastRotation = WorldRotation;

		_tickTime += dt;
		var tick = 1f / WorldUnits.TicksPerSecond;
		while ( _tickTime >= tick )
		{
			_tickTime -= tick;
			// Halo 3's scout engine_power eases toward speed over the scout's maximum (INFERRED target, CONFIRMED rates).
			if ( def.Scout is { } scout )
				_easedPower = Ease( _easedPower, Math.Clamp( MathF.Sqrt( LocalVelocity.LengthSquared ) / MathF.Max( scout.MaximumForwardSpeed, 0.001f ), 0, 1 ) );
			// The fighter's thrust eases toward the turn rate over the fighter's (CONFIRMED in Halo 2, the same rates in Halo 3).
			if ( def.Fighter is { } fighter )
				_easedThrust = Ease( _easedThrust, Math.Clamp( _turnRate / MathF.Max( fighter.Turning.TurnRate, 0.001f ), 0, 1 ) );
		}
	}

	// Rising by min(0.05, max(0.01, 0.2 (1 - x)^2)) and falling by max(0.005, 0.05 x^2) per tick.
	static float Ease( float x, float target ) => target > x
		? MathF.Min( target, x + MathF.Min( 0.05f, MathF.Max( 0.01f, 0.2f * (1 - x) * (1 - x) ) ) )
		: MathF.Max( target, x - MathF.Max( 0.005f, 0.05f * x * x ) );
}
