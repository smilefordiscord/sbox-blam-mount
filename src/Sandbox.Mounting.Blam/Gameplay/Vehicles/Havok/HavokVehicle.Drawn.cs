using Blam.Vehicles;

namespace HaloWeapons;

// What the vehicle draws from its simulation, between the last two ticks at the hull's own time: the host samples the ticks at frame time, clients read the interpolated sync.
public sealed partial class HavokVehicle
{
	const int SyncedSuspensions = 12;

	sealed class Drawn
	{
		public float WheelTurns, RearWheelTurns, Steering, SteeringFraction, LeftTreadTurns, RightTreadTurns;
		public float EngineRpm, ShiftDip = 1, EngineThrottle, Boost, BoostEnergy = 1, Hover, TrickProgress, GroundSpeed;
		public float EngineFunction, ContrailFunction, TreadGrind;
		public float FlightPower, SpeedBlend, LandingState;
		public Vector2 LiftLeft, LiftRight, RotorPower, SpeedState;
		public readonly float[] Compression = new float[SyncedSuspensions];
	}

	readonly Drawn _drawn = new();
	readonly Drawn _sending = new();

	// Sampled by the host at the physics time of the transform it sends, so clients interpolate both on one timeline; unwrapped turns interpolate across whole turns.
	[Sync( SyncFlags.FromHost | SyncFlags.Interpolate )] Vector3 SyncWheels { get; set; }
	[Sync( SyncFlags.FromHost | SyncFlags.Interpolate )] Vector3 SyncTreads { get; set; }
	[Sync( SyncFlags.FromHost | SyncFlags.Interpolate )] Vector3 SyncEngine { get; set; } = new( 0, 1, 0 );
	[Sync( SyncFlags.FromHost | SyncFlags.Interpolate )] Vector3 SyncHover { get; set; }
	[Sync( SyncFlags.FromHost | SyncFlags.Interpolate )] Vector3 SyncLiftLeft { get; set; }
	[Sync( SyncFlags.FromHost | SyncFlags.Interpolate )] Vector3 SyncLiftRight { get; set; }
	[Sync( SyncFlags.FromHost | SyncFlags.Interpolate )] Vector3 SyncSpeed { get; set; }
	[Sync( SyncFlags.FromHost | SyncFlags.Interpolate )] Vector3 SyncFunctions { get; set; }
	[Sync( SyncFlags.FromHost | SyncFlags.Interpolate )] Vector3 SyncVtol { get; set; }
	[Sync( SyncFlags.FromHost | SyncFlags.Interpolate )] Vector3 SyncSuspensionA { get; set; }
	[Sync( SyncFlags.FromHost | SyncFlags.Interpolate )] Vector3 SyncSuspensionB { get; set; }
	[Sync( SyncFlags.FromHost | SyncFlags.Interpolate )] Vector3 SyncSuspensionC { get; set; }
	[Sync( SyncFlags.FromHost | SyncFlags.Interpolate )] Vector3 SyncSuspensionD { get; set; }
	[Sync( SyncFlags.FromHost | SyncFlags.Interpolate )] Vector2 SyncControlThrottle { get; set; }
	[Sync( SyncFlags.FromHost | SyncFlags.Interpolate )] float SyncBoostEnergy { get; set; } = 1f;

	// Engine angular velocity over its maximum (Halo clamps it to 0.05..1.3), without the shift dip.
	public float EngineRpm => _drawn.EngineRpm;
	public float EngineShiftDip => _drawn.ShiftDip;
	public float EngineThrottle => _drawn.EngineThrottle;
	public float BoostFraction => _drawn.Boost;
	public float BoostEnergy => _drawn.BoostEnergy;
	public float Hover => _drawn.Hover;
	public float TrickProgress => _drawn.TrickProgress;
	public float GroundSpeed => _drawn.GroundSpeed;
	// The simulation's engine function (Halo 3's scout throttle seek), the scout contrail and a tank's tread grind.
	public float EngineFunction => _drawn.EngineFunction;
	public float ContrailFunction => _drawn.ContrailFunction;
	public float TreadGrind => _drawn.TreadGrind;
	// Reach's vtol: flight power, hover/cruise blend and landing state (0 flying, 1 landing, 2 landed, 3 taking off).
	public float FlightPower => _drawn.FlightPower;
	public float SpeedBlend => _drawn.SpeedBlend;
	public int LandingState => (int)MathF.Round( _drawn.LandingState );
	public float Steering => _drawn.Steering;
	public float NormalizedSteering => _drawn.SteeringFraction;
	public Vector2 RotorPower => _drawn.RotorPower;
	public Vector2 SpeedState => _drawn.SpeedState;
	public Vector2 VtolLiftLeft => _drawn.LiftLeft;
	public Vector2 VtolLiftRight => _drawn.LiftRight;
	// The driver's raw stick (forward, left) the simulation last read, zero without a driver.
	public Vector2 ControlThrottle => SyncControlThrottle;

	public float WheelPosition => Wrap( _drawn.WheelTurns );
	public float RearWheelPosition => Wrap( _drawn.RearWheelTurns );
	public float LeftTreadPosition => Wrap( _drawn.LeftTreadTurns );
	public float RightTreadPosition => Wrap( _drawn.RightTreadTurns );

	// How far a suspension entry's animation plays (0 full extension, 1 full compression).
	float SuspensionCompression( int index ) => index < SyncedSuspensions ? _drawn.Compression[index] : 0;

	static float Wrap( float turns ) => turns - MathF.Floor( turns );

	static float Turns( float distance, float circumference ) => distance / MathF.Max( circumference, 0.001f );

	// Every drawn output of two ticks at one fraction; past 1 it carries on along the last tick's change.
	static void Sample( Drawn into, HavokVehicleOutputs a, HavokVehicleOutputs b, float t )
	{
		static float Lerp( float x, float y, float t ) => HavokVehicleOutputs.Lerp( x, y, t );
		static Vector2 Lerp2( System.Numerics.Vector2 x, System.Numerics.Vector2 y, float t ) => HavokVehicleOutputs.Lerp( x, y, t );
		static float Rpm( HavokVehicleOutputs o ) => o.EngineMaximumAngularVelocity > 0 ? o.EngineAngularVelocity / o.EngineMaximumAngularVelocity : 0;

		into.WheelTurns = Lerp( a.WheelTurns, b.WheelTurns, t );
		into.RearWheelTurns = Lerp( a.RearWheelTurns, b.RearWheelTurns, t );
		into.LeftTreadTurns = Lerp( Turns( a.LeftTreadDistance, a.WheelCircumference ), Turns( b.LeftTreadDistance, b.WheelCircumference ), t );
		into.RightTreadTurns = Lerp( Turns( a.RightTreadDistance, a.WheelCircumference ), Turns( b.RightTreadDistance, b.WheelCircumference ), t );
		into.Steering = Lerp( a.SteeringAngle, b.SteeringAngle, t );
		into.SteeringFraction = Lerp( a.SteeringFraction, b.SteeringFraction, t );
		into.EngineRpm = MathF.Max( 0, Lerp( Rpm( a ), Rpm( b ), t ) );
		into.ShiftDip = Math.Clamp( Lerp( a.EngineShiftDip, b.EngineShiftDip, t ), 0, 1 );
		into.EngineThrottle = Math.Clamp( Lerp( a.EngineThrottle, b.EngineThrottle, t ), 0, 1 );
		into.Boost = Math.Clamp( Lerp( a.BoostFraction, b.BoostFraction, t ), 0, 1 );
		into.BoostEnergy = Math.Clamp( Lerp( a.BoostEnergy, b.BoostEnergy, t ), 0, 1 );
		into.Hover = Math.Clamp( Lerp( a.Hover, b.Hover, t ), 0, 1 );
		into.TrickProgress = b.TrickType == a.TrickType ? Lerp( a.TrickProgress, b.TrickProgress, t ) : b.TrickProgress;
		into.GroundSpeed = MathF.Max( 0, Lerp( GroundSpeedOf( a ), GroundSpeedOf( b ), t ) );
		into.EngineFunction = Lerp( a.EngineFunction, b.EngineFunction, t );
		into.ContrailFunction = Lerp( a.ContrailFunction, b.ContrailFunction, t );
		into.TreadGrind = Lerp( a.TreadGrind, b.TreadGrind, t );
		into.FlightPower = Math.Clamp( Lerp( a.FlightPower, b.FlightPower, t ), 0, 1 );
		into.SpeedBlend = Math.Clamp( Lerp( a.SpeedBlend, b.SpeedBlend, t ), 0, 1 );
		into.LandingState = b.LandingState;
		into.LiftLeft = Lerp2( a.LeftLiftAngles, b.LeftLiftAngles, t );
		into.LiftRight = Lerp2( a.RightLiftAngles, b.RightLiftAngles, t );
		into.RotorPower = new Vector2( Lerp( a.LeftRotorPower, b.LeftRotorPower, t ), Lerp( a.RightRotorPower, b.RightRotorPower, t ) );
		into.SpeedState = new Vector2( Lerp( a.ForwardSpeedState, b.ForwardSpeedState, t ), Lerp( a.SlideSpeedState, b.SlideSpeedState, t ) );
		var suspensions = Math.Min( SyncedSuspensions, b.SuspensionCompression.Length );
		for ( var i = 0; i < suspensions; i++ )
			into.Compression[i] = Math.Clamp( Lerp( a.SuspensionCompression[i], b.SuspensionCompression[i], t ), 0, 1 );
	}

	// The mean speed of the grounded wheels.
	static float GroundSpeedOf( HavokVehicleOutputs o )
	{
		var speed = 0f;
		var grounded = 0;
		for ( var i = 0; i < o.WheelSpeed.Length; i++ )
		{
			if ( !o.WheelGrounded[i] ) continue;
			speed += MathF.Abs( o.WheelSpeed[i] );
			grounded++;
		}
		return grounded > 0 ? speed / grounded : 0;
	}

	// Host, each fixed step: the outputs at the step's end, where the body is when its transform goes out.
	void PublishDrawn( double time )
	{
		Sample( _sending, _sim.Previous, _sim.Current, _stepper.Fraction( time ) );
		var d = _sending;
		SyncWheels = new Vector3( d.WheelTurns, d.RearWheelTurns, d.Steering );
		SyncTreads = new Vector3( d.LeftTreadTurns, d.RightTreadTurns, d.SteeringFraction );
		SyncEngine = new Vector3( d.EngineRpm, d.ShiftDip, d.EngineThrottle );
		SyncHover = new Vector3( d.Boost, d.Hover, d.TrickProgress );
		SyncBoostEnergy = d.BoostEnergy;
		SyncLiftLeft = new Vector3( d.LiftLeft.x, d.LiftLeft.y, d.RotorPower.x );
		SyncLiftRight = new Vector3( d.LiftRight.x, d.LiftRight.y, d.RotorPower.y );
		SyncSpeed = new Vector3( d.SpeedState.x, d.SpeedState.y, d.GroundSpeed );
		SyncFunctions = new Vector3( d.EngineFunction, d.ContrailFunction, d.TreadGrind );
		SyncVtol = new Vector3( d.FlightPower, d.SpeedBlend, d.LandingState );
		var c = d.Compression;
		SyncSuspensionA = new Vector3( c[0], c[1], c[2] );
		SyncSuspensionB = new Vector3( c[3], c[4], c[5] );
		SyncSuspensionC = new Vector3( c[6], c[7], c[8] );
		SyncSuspensionD = new Vector3( c[9], c[10], c[11] );
	}

	// Each frame before posing: the host's own ticks at frame time, or what the host sent.
	void UpdateDrawn()
	{
		if ( Networking.IsHost && _sim is not null && _stepper is not null )
		{
			Sample( _drawn, _sim.Previous, _sim.Current, _stepper.Fraction( Time.NowDouble ) );
			return;
		}
		var d = _drawn;
		(d.WheelTurns, d.RearWheelTurns, d.Steering) = (SyncWheels.x, SyncWheels.y, SyncWheels.z);
		(d.LeftTreadTurns, d.RightTreadTurns, d.SteeringFraction) = (SyncTreads.x, SyncTreads.y, SyncTreads.z);
		(d.EngineRpm, d.ShiftDip, d.EngineThrottle) = (SyncEngine.x, SyncEngine.y, SyncEngine.z);
		(d.Boost, d.Hover, d.TrickProgress) = (SyncHover.x, SyncHover.y, SyncHover.z);
		d.BoostEnergy = SyncBoostEnergy;
		d.LiftLeft = new Vector2( SyncLiftLeft.x, SyncLiftLeft.y );
		d.LiftRight = new Vector2( SyncLiftRight.x, SyncLiftRight.y );
		d.RotorPower = new Vector2( SyncLiftLeft.z, SyncLiftRight.z );
		d.SpeedState = new Vector2( SyncSpeed.x, SyncSpeed.y );
		d.GroundSpeed = SyncSpeed.z;
		(d.EngineFunction, d.ContrailFunction, d.TreadGrind) = (SyncFunctions.x, SyncFunctions.y, SyncFunctions.z);
		(d.FlightPower, d.SpeedBlend, d.LandingState) = (SyncVtol.x, SyncVtol.y, SyncVtol.z);
		ReadOnlySpan<Vector3> suspension = [SyncSuspensionA, SyncSuspensionB, SyncSuspensionC, SyncSuspensionD];
		for ( var i = 0; i < suspension.Length; i++ )
		{
			d.Compression[i * 3] = suspension[i].x;
			d.Compression[i * 3 + 1] = suspension[i].y;
			d.Compression[i * 3 + 2] = suspension[i].z;
		}
	}
}
