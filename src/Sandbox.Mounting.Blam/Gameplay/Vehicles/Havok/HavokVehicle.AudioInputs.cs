using Blam.Vehicles;
using HaloShared;

namespace HaloWeapons;

// The engine inputs a vehicle's object functions import, the one place they come from the simulation (docs/halo3/vehicles/audio.md section 2, docs/halo2/vehicles/audio.md section 2).
// Each reads the simulation's synced outputs (docs/halo3/vehicles/collision-damage.md section 4 for the scout throttle, tread grind, aiming change and engine_hack).
public sealed partial class HavokVehicle
{
	sealed class FunctionsFile
	{
		public List<Halo2.Data.ObjectFunctionTag> Functions { get; set; }
	}

	Func<string, (float Value, bool Active)> _function;

	// State Halo keeps per tick for its inputs: the fighter's eased thrust, last rotation for the turn rate, the last aim for its horizontal change.
	float _tickTime;
	float _easedThrust;
	Vector3? _lastAim;
	float _aimingChange;
	Rotation? _lastRotation;
	float _turnRate;

	// Halo 3, ODST and Reach vehicles share the Gen3 rules; the rest are Halo 2's.
	bool IsGen3 => HaloGames.IsGen3( GameIdent );

	void InitFunctions()
	{
		if ( !IsGen3 )
		{
			var tag = Halo2.Data.HaloDataStore.Tag<FunctionsFile>( VehicleTag );
			var functions = new Halo2.Combat.ObjectFunctions( tag?.Functions, AudioInput, Game.Random.Float( 0, 1 ) );
			_function = functions.Get;
			return;
		}
		var set = Sandbox.Mounting.Blam.Gen3.Gen3Mount.Find( GameIdent )?.ReadVehicleFunctions( VehicleTag );
		// Reach functions that ease toward their value keep their state per vehicle.
		var interpolation = new Blam.Gen3.Tags.ObjectFunctionInterpolation();
		_function = name =>
		{
			// Reach child turrets inherit parent object functions (e.g. wraith_turret_open_mapped, revenant_turret_open_mapped) when not defined locally.
			if ( Definition?.IsReach == true && IsAttachedTurret && ParentVehicle.IsValid()
				&& AudioInput( name ) is null && (set is null || !set.Exports( name )) )
				return ParentVehicle.FunctionValue( name );
			interpolation.Time = Time.Now;
			return set?.Evaluate( name, AudioInput, interpolation ) ?? (0, false);
		};
	}

	// A function value the vehicle's attachments read, with whether it's active.
	(float Value, bool Active) FunctionValue( string name ) => _function?.Invoke( name ) ?? (0, false);

	// World units per second along the hull: forward, left, and overall.
	Vector3 LocalVelocity => WorldRotation.Inverse * (SimVelocity / WorldUnits.WorldScale);

	float? AudioInput( string name )
	{
		var def = Definition;
		if ( def is null ) return null;
		if ( def.IsReach && _seatOpen.Length > 0 )
		{
			var seats = def.Seats;
			for ( var i = 0; i < _seatOpen.Length; i++ )
				if ( HavokSeatOpen.Export( seats[i], _seatOpen[i], _seatTarget[i], name ) is { } seatOpen )
					return seatOpen;
		}
		if ( def.IsReach && HavokUnitOpen.Export( _unitOpen, name ) is { } unitOpen )
			return unitOpen;
		return name switch
		{
			"driver_seat_occupied" => Driver.IsValid() ? 1 : 0,
			"gunner_seat_occupied" => ActiveGunner is { IsValid: true } gunner && gunner != Driver ? 1 : 0,
			"driver_seat_power" => SeatPower,
			// The wreck loops play from destroyed_audio = invert(alive).
			"alive" => Dead ? 0 : 1,
			// Halo 3 answers 1 while the boost control is held, else the boost fraction; Halo 2 the unit's boost envelope.
			"boost" => IsGen3 && BoostHeld ? 1 : BoostFraction,
			"hover" => Hover,
			"engine_rpm" => EngineRpmInput( def ),
			"engine_power" => EnginePowerInput( def ),
			"engine_power_left" when def.Kind == HavokVehicleKind.Vtol => RotorPower.x,
			"engine_power_right" when def.Kind == HavokVehicleKind.Vtol => RotorPower.y,
			// Halo 3's jeep handler: clamp(1 - engine throttle) x rpm / max.
			"engine_cruising" when def.Kind == HavokVehicleKind.HumanJeep && IsGen3 => Math.Clamp( 1 - MathF.Abs( EngineThrottle ), 0, 1 ) * EngineRpm,
			// Halo 2's engine_hack is engine_power without the driver seat power gate.
			"engine_hack" => !IsGen3 ? (def.Kind is HavokVehicleKind.HumanJeep or HavokVehicleKind.HumanTank ? MathF.Max( EngineFraction( def ), 1e-6f ) : SpeedPower( def )) : null,
			"thrust" when def.Kind == HavokVehicleKind.AlienFighter => _easedThrust,
			"wingtip_contrail_new" when def.Fighter is { } fighter => (MathF.Sqrt( LocalVelocity.LengthSquared ) / MathF.Max( fighter.MaximumForwardSpeed, 0.001f ) * _easedThrust - 0.15f) / 0.15f,
			// Halo 3's scout: the boost fraction times the contrail throttle seek.
			"wingtip_contrail" when def.Scout is not null && IsGen3 => BoostFraction * ContrailFunction,
			"speed_forward" => LocalVelocity.x / MathF.Max( MaximumForwardSpeed( def ), 0.001f ),
			"tread_grind" => def.Tank is not null ? TreadGrind : 0,
			"horizontal_aiming_change" => _aimingChange,
			// Reach's vtol exports: the larger rotor power for speed_absolute, flight power, the landing and taking-off states, the hover/cruise blend and the propeller phase.
			"speed_absolute" when def.ReachVtol is not null => MathF.Max( RotorPower.x, RotorPower.y ),
			"flying" when def.ReachVtol is not null => FlightPower,
			"landing" when def.ReachVtol is not null => LandingState == 1 ? 1 : 0,
			"taking_off" when def.ReachVtol is not null => LandingState == 3 ? 1 : 0,
			"engine_turbo" when def.ReachVtol is not null => SpeedBlend,
			"gear_position" when def.ReachVtol is not null => _gearPosition,
			// Reach's jeep and tank exports: wheel and tread turns (ground distance over the wheel circumference), which its wheel and tread overlays use as frame ratios.
			"front_wheels_ground_speed_fraction" when def.IsReach => WheelPosition,
			"rear_wheels_ground_speed_fraction" when def.IsReach => RearWheelPosition,
			"left_tread_position" when def.IsReach => LeftTreadPosition,
			"right_tread_position" when def.IsReach => RightTreadPosition,
			_ => null,
		};
	}

	// Engine rpm over its maximum: Halo 3's jeep and tank multiply by the shift dip (rpm_function_scale), its chopper and Halo 2 don't.
	float EngineFraction( HavokVehicleDefinition def ) =>
		Math.Clamp( IsGen3 && def.Kind is HavokVehicleKind.HumanJeep or HavokVehicleKind.HumanTank ? EngineRpm * EngineShiftDip : EngineRpm, 0, 1 );

	float? EngineRpmInput( HavokVehicleDefinition def ) => def.Kind switch
	{
		HavokVehicleKind.HumanJeep or HavokVehicleKind.HumanTank or HavokVehicleKind.Chopper => EngineFraction( def ),
		// Halo 3's fighter: the larger of its forward and slide speed states over their maximums.
		HavokVehicleKind.AlienFighter when IsGen3 && def.Fighter is { } f => MathF.Max( MathF.Abs( SpeedState.x ) / MathF.Max( f.MaximumForwardSpeed, 0.001f ), MathF.Abs( SpeedState.y ) / MathF.Max( f.MaximumLeftSlide, 0.001f ) ),
		// Reach's space fighter: the larger of its speed and slide states over full speed and the slide limit.
		HavokVehicleKind.SpaceFighter when def.SpaceFighter is { } s => MathF.Max( Math.Clamp( MathF.Abs( SpeedState.x ) / MathF.Max( MathF.Abs( s.FullThrottleSpeed ), 0.001f ), 0, 1 ), MathF.Abs( s.MaximumLeftSlide ) < 0.001f ? 0 : Math.Clamp( MathF.Abs( SpeedState.y ) / MathF.Abs( s.MaximumLeftSlide ), 0, 1 ) ),
		// Halo 3's VTOL: the larger rotor's lift over the last 4 ticks.
		HavokVehicleKind.Vtol => MathF.Max( RotorPower.x, RotorPower.y ),
		// Scouts and fighters have no engine in Halo 2.
		_ => !IsGen3 ? 0 : null,
	};

	float? EnginePowerInput( HavokVehicleDefinition def )
	{
		switch ( def.Kind )
		{
			case HavokVehicleKind.HumanJeep or HavokVehicleKind.HumanTank or HavokVehicleKind.Chopper:
				// Off while the driver's seat has no power (Halo 2 reads seat power; Halo 3's unit field is taken to be the same).
				if ( SeatPower <= 0 ) return 0;
				return !IsGen3 ? MathF.Max( EngineFraction( def ), 1e-6f ) : EngineFraction( def );
			case HavokVehicleKind.Vtol:
				return (RotorPower.x + RotorPower.y) / 2;
			case HavokVehicleKind.AlienScout when IsGen3:
				return EngineFunction;
			default:
				return !IsGen3 ? SpeedPower( def ) : null;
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
			// The level aim's turn this tick over the unit's aiming speed.
			var aim = WorldRotation * Rotation.From( -AimPitch.RadianToDegree(), AimYaw.RadianToDegree(), 0 ).Forward;
			_aimingChange = _lastAim is { } previous ? VehicleAudioFormulas.HorizontalAimingChange( previous, aim, def.AimingVelocityMax, tick ) : 0;
			_lastAim = aim;
			// The fighter's thrust eases toward the turn rate over the fighter's (CONFIRMED in both games).
			if ( def.Fighter is { } fighter )
				_easedThrust = Ease( _easedThrust, Math.Clamp( _turnRate / MathF.Max( fighter.Turning.TurnRate, 0.001f ), 0, 1 ) );
		}
	}

	// Rising by min(0.05, max(0.01, 0.2 (1 - x)^2)) and falling by max(0.005, 0.05 x^2) per tick.
	static float Ease( float x, float target ) => target > x
		? MathF.Min( target, x + MathF.Min( 0.05f, MathF.Max( 0.01f, 0.2f * (1 - x) * (1 - x) ) ) )
		: MathF.Max( target, x - MathF.Max( 0.005f, 0.05f * x * x ) );
}
