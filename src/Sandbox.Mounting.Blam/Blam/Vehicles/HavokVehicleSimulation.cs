using System;
using System.Collections.Generic;

namespace Blam.Vehicles;

using Quaternion = System.Numerics.Quaternion;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

// Halo 2 / Halo 3 vehicle motor program, one whole game tick at a time (Rules.TicksPerSecond). The host owns position integration and hull collision.
public sealed partial class HavokVehicleSimulation
{
	public const float Gravity = HavokVehicleRules.Gravity;
	const float StopSpeedSquared = 3.0625f;

	readonly Dictionary<int, int> regionDamage = new();

	public HavokVehicleSimulation( HavokVehicleDefinition definition )
	{
		Definition = definition;
		Rules = HavokVehicleRules.For( definition.Game );
		Physics = new HavokVehiclePhysics( definition, Rules );
		var engine = definition.Jeep?.Engine ?? definition.Tank?.Engine ?? definition.Chopper?.Engine;
		if ( engine is { Gears.Count: > 0 } ) Engine = new HavokVehicleEngine( engine, Rules );
		Current = new HavokVehicleOutputs( definition.FrictionPoints.Count, definition.AntiGravityPoints.Count );
		Previous = new HavokVehicleOutputs( definition.FrictionPoints.Count, definition.AntiGravityPoints.Count );
		Current.WheelCircumference = Previous.WheelCircumference = Positive(
			definition.Jeep?.WheelCircumference ?? definition.Tank?.WheelCircumference ?? definition.Chopper?.WheelCircumference ?? 1f, 1f );
	}

	public HavokVehicleDefinition Definition { get; }
	public HavokVehicleRules Rules { get; }
	public float TickLength => Rules.TickLength;
	float Dt => Rules.TickLength;
	public HavokVehiclePhysics Physics { get; }
	public HavokVehicleEngine Engine { get; }
	public HavokVehicleOutputs Current { get; private set; }
	public HavokVehicleOutputs Previous { get; private set; }
	public int GameTick { get; private set; }

	// The gravity Havok applied to the body this tick (wu/s^2).
	public Vector3 AppliedGravity { get; private set; }

	// Per-tick state Halo keeps in the vehicle object.
	HavokVehicleControls input;
	HavokVehicleBodyState state;
	Vector3 forward, left, up, aim;
	Vector2 aimRate;
	bool aimInitialised;
	float seatPower, gunnerPower;
	int brakingTicks, stopTicks, airborneTicks, contactTicks;
	bool braking, boosting, boostWanted;
	float boostTimer, boostMark;
	Vector3 contactUp = Vector3.UnitZ;
	int flipType, flipTicks;
	bool flipping;

	public bool Braking => braking;

	// Nobody powers the vehicle, nothing flips it, and it has no wheels or its parked damping is fully on: the host may put it to sleep once it is still.
	public bool Resting => seatPower == 0f && !flipping && (Physics.FrictionPoints.Length == 0 || StopFraction >= 1f);

	// Each push the last tick's friction and anti-gravity points gave a dynamic body they stand on, opposite to the vehicle's.
	public IReadOnlyList<VehicleReaction> Reactions => Physics.Reactions;
	public float SeatPower => seatPower;

	// Starts the flip a player asks for from beside the vehicle; fromLeft is the side the player stands on.
	public void StartFlip( bool fromLeft )
	{
		if ( flipping ) return;
		flipping = true;
		flipTicks = 0;
		flipType = MathF.Abs( state.Forward.Z ) > 0.70710677f ? (state.Forward.Z > 0f ? 3 : 4) : (fromLeft ? 1 : 2);
	}

	// The damage state (0 default .. 4 destroyed) of a model region, as anti-gravity oscillation and destroyable wheels read it.
	public void SetRegionDamageState( int region, int damageState ) => regionDamage[region] = Math.Clamp( damageState, 0, 4 );

	int RegionState( int region ) => regionDamage.TryGetValue( region, out var value ) ? value : 0;

	public void Tick( ref HavokVehicleBodyState body, IVehiclePhysicsWorld world, in HavokVehicleControls controls )
	{
		(Previous, Current) = (Current, Previous);
		Current.CopyFrom( Previous );
		GameTick++;
		Current.Tick = GameTick;

		body.Rotation = body.Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize( body.Rotation ) : Quaternion.Identity;
		state = body;
		forward = body.Forward;
		left = body.Left;
		up = body.Up;
		input = controls.HasDriver ? controls : new HavokVehicleControls { HasGunner = controls.HasGunner };
		var stick = input.Throttle;
		if ( Rules.NormalizesThrottle && stick.LengthSquared() > 1f ) stick = Vector2.Normalize( stick );
		input.Throttle = Vector2.Clamp( stick, -Vector2.One, Vector2.One );
		input.Vertical = Math.Clamp( input.Vertical, -1f, 1f );
		UpdateAim( controls.HasDriver ? controls.DesiredFacing : Vector3.Zero );

		seatPower = Ramp( seatPower, input.HasDriver, Definition.DriverPowerupTime, Definition.DriverPowerdownTime );
		gunnerPower = Ramp( gunnerPower, input.HasGunner, Definition.GunnerPowerupTime, Definition.GunnerPowerdownTime );

		var throttle = new Vector3( input.Throttle, input.Vertical );
		switch ( Definition.Kind )
		{
			case HavokVehicleKind.HumanJeep: JeepControl( ref throttle ); break;
			case HavokVehicleKind.HumanTank: TankControl( throttle ); break;
			case HavokVehicleKind.AlienScout: ScoutControl( ref throttle ); break;
			case HavokVehicleKind.AlienFighter: FighterControl( ref throttle ); break;
			case HavokVehicleKind.Chopper: ChopperControl( ref throttle ); break;
			case HavokVehicleKind.Vtol: VtolControl( ref throttle ); break;
			case HavokVehicleKind.HumanPlane: PlaneControl( ref throttle ); break;
		}
		UpdateBrakingCounter( throttle );
		Flip();

		var eBrake = Definition.Jeep is { HasEBrake: true } || Definition.Chopper is not null ? EBrakeHeld : false;
		Physics.Begin( state, eBrake );
		Physics.Throttle = throttle;
		foreach ( var point in Physics.FrictionPoints )
		{
			var d = point.Definition;
			point.Destroyed = (d.Flags & HavokFrictionPointFlags.CanBeDestroyed) != 0 && d.DamageRegionIndex >= 0 && d.DestroyedState > 0
				&& RegionState( d.DamageRegionIndex ) >= d.DestroyedState;
		}

		switch ( Definition.Kind )
		{
			case HavokVehicleKind.HumanJeep: JeepPhysics( world, throttle ); break;
			case HavokVehicleKind.HumanTank: TankPhysics( world, throttle ); break;
			case HavokVehicleKind.AlienScout: ScoutPhysics( world, throttle ); break;
			case HavokVehicleKind.AlienFighter: FighterPhysics( world, throttle ); break;
			case HavokVehicleKind.Chopper: ChopperPhysics( world, throttle ); break;
			case HavokVehicleKind.Vtol: VtolPhysics( world, throttle ); break;
			case HavokVehicleKind.HumanPlane: PlanePhysics( world, throttle ); break;
			default: ApplyForces( world, 0f, Vector3.Zero, Vector3.Zero ); break;
		}

		var touching = Physics.AnyFrictionPointGrounded || Physics.ActiveAntiGravityCount > 0;
		airborneTicks = touching ? 0 : Math.Min( airborneTicks + 1, 255 );
		// Ticks in a row with a friction point on the ground (Halo also counts hull contacts here); the scout's sharp-turn grip fades with it.
		contactTicks = Physics.AnyFrictionPointGrounded ? Math.Min( contactTicks + 1, 255 ) : 0;
		ApplyGravity();
		body = state;
		WriteOutputs();
	}

	// One vehicle update: compute the point forces and integrate them with the type's own force and torque.
	void ApplyForces( IVehiclePhysicsWorld world, float damping, Vector3 force, Vector3 torque )
	{
		Physics.Compute( state, world, GameTick, input.LocalDriver );
		Physics.Apply( ref state, damping, force, torque );
	}

	// What Havok does to the body each tick after the vehicle code: gravity (scaled by Halo 3 while powered), the velocity caps, then phmo damping.
	void ApplyGravity()
	{
		var g = new Vector3( 0f, 0f, -Gravity );
		if ( Rules.PoweredGravityScale && seatPower != 0f )
		{
			g *= Definition.GravityScale;
			if ( Definition.Jeep is { } jeep ) g = AdjustGravity( g, contactUp, jeep.GravityAdjust );
			else if ( Definition.Tank is { } tank ) g = AdjustGravity( g, up, tank.GravityAdjust );
			else if ( Definition.Kind == HavokVehicleKind.AlienFighter ) g *= 1f - seatPower * fighterLift;
		}
		AppliedGravity = g;
		state.LinearVelocity += g * Dt;
		if ( Rules.ClampBodyVelocity )
		{
			state.LinearVelocity = Limit( state.LinearVelocity, 100f );
			state.AngularVelocity = Limit( state.AngularVelocity, 50f );
		}
		if ( Rules.BodyDamping )
		{
			state.LinearVelocity *= MathF.Max( 0f, 1f - Dt * Definition.LinearDamping );
			state.AngularVelocity *= MathF.Max( 0f, 1f - Dt * Definition.AngularDamping );
		}
	}

	// Scales the downhill part of gravity while most friction points hold firmly.
	Vector3 AdjustGravity( Vector3 g, Vector3 normal, float scale )
	{
		var count = Physics.FrictionPoints.Length;
		var along = Vector3.Dot( g, normal );
		if ( Physics.FirmlyGroundedCount <= count / 2 || along >= 0f ) return g;
		var vertical = up * along;
		return vertical + (g - vertical) * scale;
	}

	// Boost and e-brake: Halo 3 has one button (bit 11) for both, Halo 2 separate ones.
	bool BoostHeld => Rules.IsHalo3 ? input.Boost || input.EBrake : input.Boost;
	bool EBrakeHeld => Rules.IsHalo3 ? input.Boost || input.EBrake : input.EBrake;

	// Halo 3's explicit brake is control bit 1 (jump); Halo 2's is its own brake bit.
	bool ExplicitBrake => Rules.IsHalo3 ? input.Jump || input.Brake : input.Brake;

	// vehicle_update_boost plus the unit's boost timer: returns whether boost is held, forcing the stick forward in Halo 3.
	bool UpdateBoost( ref Vector3 throttle, bool force )
	{
		var want = force || BoostHeld;
		boostWanted = want;
		boosting = false;
		if ( !Definition.HasBoost ) return false;
		// The unit's boost timer runs in the unit update, before the vehicle's: boost acts on the tick the button goes down.
		AdvanceBoostTimer( want );
		if ( want || boostTimer > 0f )
		{
			if ( boostTimer > boostMark ) boosting = true;
			if ( want && Rules.BoostForcesThrottle ) throttle = new Vector3( 1f, 0f, 0f );
		}
		return want;
	}

	void AdvanceBoostTimer( bool want )
	{
		var b = Definition.Boost;
		if ( !want && boostTimer <= 0f ) return;
		if ( boostMark == 0f )
		{
			var total = b.RisePower + b.PeakTime;
			if ( want )
			{
				boostTimer += Dt;
				if ( boostTimer < total ) return;
			}
			float fall;
			if ( boostTimer < total )
			{
				fall = b.FallPower * (boostTimer < b.RisePower && b.RisePower > 0f ? boostTimer / b.RisePower : 1f);
				var denominator = b.FallPower + total;
				boostMark = denominator > 0f ? (boostTimer + fall) * b.DeadTime / denominator : 0f;
			}
			else
			{
				fall = b.FallPower;
				boostMark = b.DeadTime;
			}
			boostMark = MathF.Max( boostMark, 0.0001f );
			boostTimer = boostMark + fall;
		}
		else
		{
			boostTimer -= Dt;
			if ( boostTimer <= 0f )
			{
				boostTimer = 0f;
				boostMark = 0f;
			}
		}
	}

	public float BoostFraction
	{
		get
		{
			var b = Definition.Boost;
			if ( boostTimer <= 0f ) return 0f;
			if ( boostMark == 0f ) return boostTimer < b.RisePower && b.RisePower > 0f ? boostTimer / b.RisePower : 1f;
			if ( boostTimer > boostMark ) return b.FallPower > 0f ? Math.Clamp( (boostTimer - boostMark) / b.FallPower, 0f, 1f ) : 0f;
			return 0f;
		}
	}

	float BoostScale => boosting ? 1f + BoostFraction * (Definition.Boost.PeakPower - 1f) : 1f;

	// Explicit brake, or pulling against the direction of travel above 1 wu/s: brakes for 0.5 s, then the gearbox takes over.
	void UpdateBrakingCounter( Vector3 throttle )
	{
		var velocity = state.LinearVelocity;
		var opposing = throttle.X != 0f && velocity.Length() > 1f && MathF.Sign( throttle.X ) != MathF.Sign( Vector3.Dot( velocity, forward ) );
		var held = ExplicitBrake || opposing;
		brakingTicks = held ? Math.Min( brakingTicks + 1, 254 ) : 0;
		braking = brakingTicks > 0 && (brakingTicks * Dt < 0.5f || ExplicitBrake);
	}

	// Parking: counts ticks with no throttle (or forced), at least one firm wheel and |v| <= 1.75; damping ramps in after 0.45 s.
	void UpdateStopCounter( float throttleMagnitude, bool force )
	{
		var count = Physics.FrictionPoints.Length;
		var allLoose = count > 0 && Physics.FirmlyGroundedCount == 0;
		var speedSquared = state.LinearVelocity.LengthSquared();
		var quiet = throttleMagnitude <= 0.001f || force;
		var slowEnough = Rules.IsHalo3 || input.HasDriver ? speedSquared <= StopSpeedSquared : true;
		stopTicks = quiet && !allLoose && slowEnough ? Math.Min( stopTicks + 1, Rules.IsHalo3 ? 254 : 126 ) : 0;
	}

	float StopFraction
	{
		get
		{
			var slow = state.LinearVelocity.LengthSquared() < StopSpeedSquared;
			var enabled = Rules.IsHalo3 ? seatPower == 0f || slow : !input.HasDriver || slow;
			if ( stopTicks <= (int)MathF.Round( 0.45f * Rules.TicksPerSecond ) || !enabled ) return 0f;
			return Math.Clamp( (stopTicks * Dt - 0.45f) / 0.8f, 0f, 1f );
		}
	}

	// Kinematic self-righting: angular velocity set about the flip axis each tick, for up to 2 s or until up.z > 0.9.
	void Flip()
	{
		if ( !flipping ) return;
		if ( flipTicks >= 60 || up.Z > 0.9f )
		{
			flipping = false;
			return;
		}
		var pitchAxis = Vector3.Cross( forward, up );
		var axis = flipType >= 3 ? pitchAxis : forward - forward.Z * pitchAxis;
		if ( axis.LengthSquared() > 1e-8f ) axis = Vector3.Normalize( axis );
		var speed = Math.Clamp( -2f * up.Z / Dt, Definition.MinFlipAngularVelocity, MathF.Max( Definition.MaxFlipAngularVelocity, Definition.MinFlipAngularVelocity ) ) * 0.3f;
		// Turn whichever way raises the up axis; the side the player stood on breaks a tie when fully inverted.
		var rising = Vector3.Cross( axis, up ).Z;
		var sign = MathF.Abs( rising ) > 0.05f ? MathF.Sign( rising ) : (flipType is 2 or 4 ? 1f : -1f);
		state.AngularVelocity = axis * speed * sign;
		if ( Rules.IsHalo3 ) state.LinearVelocity = Vector3.Zero;
		else if ( Definition.Kind == HavokVehicleKind.HumanTank ) state.LinearVelocity = forward * Vector3.Dot( state.LinearVelocity, forward );
		flipTicks++;
	}

	// The unit's aiming vector follows the driver's look at the unit's aiming limits; no limit turns it at once.
	void UpdateAim( Vector3 desired )
	{
		var heading = Horizontal( forward, Vector3.UnitX );
		if ( desired.LengthSquared() < 1e-6f ) desired = aimInitialised ? aim : heading;
		desired = Vector3.Normalize( desired );
		var velocity = Definition.AimingVelocityMax;
		var acceleration = Definition.AimingAccelerationMax;
		if ( !aimInitialised || velocity <= 0f || !Rules.LimitsDriverAim )
		{
			aim = desired;
			aimRate = Vector2.Zero;
			aimInitialised = true;
			return;
		}
		var yaw = MathF.Atan2( aim.Y, aim.X );
		var pitch = MathF.Asin( Math.Clamp( aim.Z, -1f, 1f ) );
		var error = new Vector2( MathF.IEEERemainder( MathF.Atan2( desired.Y, desired.X ) - yaw, MathF.Tau ), MathF.Asin( Math.Clamp( desired.Z, -1f, 1f ) ) - pitch );
		var distance = error.Length();
		if ( distance < 1e-6f )
		{
			aimRate = Vector2.Zero;
			return;
		}
		var speed = acceleration > 0f ? MathF.Min( velocity, MathF.Sqrt( 2f * acceleration * distance ) ) : velocity;
		var target = error / distance * speed;
		var change = target - aimRate;
		var limit = acceleration > 0f ? acceleration * Dt : float.MaxValue;
		aimRate += change.Length() > limit ? Vector2.Normalize( change ) * limit : change;
		var step = aimRate * Dt;
		if ( step.Length() >= distance )
		{
			step = error;
			aimRate = Vector2.Zero;
		}
		yaw += step.X;
		pitch = Math.Clamp( pitch + step.Y, -MathF.PI / 2f, MathF.PI / 2f );
		aim = new Vector3( MathF.Cos( pitch ) * MathF.Cos( yaw ), MathF.Cos( pitch ) * MathF.Sin( yaw ), MathF.Sin( pitch ) );
	}

	// The driver's stick turned from the facing frame into the vehicle frame (relative_throttle): by the flat angle from the hull's heading to the aim, whatever the roll.
	Vector2 RelativeStick( Vector2 stick )
	{
		var a = Vector2.Normalize( Flat( aim, new Vector2( forward.X, forward.Y ) ) );
		var f = Vector2.Normalize( Flat( forward, Vector2.UnitX ) );
		var cos = Vector2.Dot( a, f );
		var sin = f.X * a.Y - f.Y * a.X;
		return new Vector2( stick.X * cos - stick.Y * sin, stick.Y * cos + stick.X * sin );
	}

	static Vector2 Flat( Vector3 value, Vector2 fallback ) => value.X * value.X + value.Y * value.Y > 1e-12f ? new Vector2( value.X, value.Y ) : fallback;

	// Classic control's steering target: yaw from the hull to the aim, through the overdampen curve, negated in reverse gear.
	float SteeringTarget( SteeringControlDefinition steering, bool reverse )
	{
		var angle = Math.Clamp( MathF.Atan2( Vector3.Dot( aim, Vector3.Cross( up, forward ) ), Vector3.Dot( aim, forward ) ), -MathF.PI, MathF.PI );
		var cusp = steering.OverdampenCuspAngle > 0f ? steering.OverdampenCuspAngle : MathF.PI / 180f;
		var exponent = steering.OverdampenExponent > 0f ? steering.OverdampenExponent : 1f;
		angle = Math.Clamp( MathF.Sign( angle ) * cusp * MathF.Pow( MathF.Abs( angle ) / cusp, exponent ), -MathF.PI, MathF.PI );
		return reverse ? -angle : angle;
	}

	// physics_variable_position: move toward the target at a fixed rate inside [right, left], landing on it when the step passes it.
	float SeekPosition( float value, float target, float rate, float maximumLeft, float maximumRight )
	{
		var low = MathF.Min( maximumLeft, maximumRight );
		var high = MathF.Max( maximumLeft, maximumRight );
		target = Math.Clamp( target, low, high );
		var before = target - value;
		var next = Math.Clamp( value + MathF.Sign( before ) * rate * Dt, low, high );
		return MathF.Sign( target - next ) != MathF.Sign( before ) ? target : next;
	}

	// physics_variable_speed: accelerate away from zero, decelerate toward it, blended across zero inside one tick.
	float SeekSpeed( float value, float target, in VariableSpeedDefinition limits )
	{
		var toward = MathF.Abs( limits.TowardRate ) * Dt;
		var away = MathF.Abs( limits.AwayRate ) * Dt;
		if ( target > value )
		{
			if ( value <= -toward ) value += toward;
			else if ( value < 0f ) value = toward > 0f ? (value / toward + 1f) * away : away;
			else value += away;
			value = MathF.Min( value, limits.PositiveLimit );
			if ( value > target ) value = target;
		}
		else if ( target < value )
		{
			if ( value >= toward ) value -= toward;
			else if ( value > 0f ) value = toward > 0f ? (value / toward - 1f) * away : -away;
			else value -= away;
			value = MathF.Max( value, -limits.NegativeLimit );
			if ( value < target ) value = target;
		}
		return value;
	}

	static float Target( float input, in VariableSpeedDefinition limits ) => input * (input < 0f ? limits.NegativeLimit : limits.PositiveLimit);

	float Ramp( float value, bool on, float rise, float fall )
	{
		var time = on ? rise : fall;
		if ( time <= 0f ) return on ? 1f : 0f;
		return Math.Clamp( value + (on ? Dt : -Dt) / time, 0f, 1f );
	}

	void WriteOutputs()
	{
		var o = Current;
		var points = Physics.FrictionPoints;
		var sliding = 0;
		for ( var i = 0; i < points.Length; i++ )
		{
			var p = points[i];
			o.WheelCompression[i] = p.Grounded ? p.Compression : 0f;
			o.WheelCompressionFraction[i] = p.Grounded && p.Definition.Radius > 0f ? Math.Clamp( p.Compression / p.Definition.Radius, 0f, 1f ) : 0f;
			o.WheelSpeed[i] = p.Grounded ? p.RollingSpeed : p.WheelSpeed;
			o.WheelSlip[i] = p.LateralSpeed;
			o.WheelGrounded[i] = p.Grounded;
			o.WheelSliding[i] = p.Sliding;
			if ( p.Sliding ) sliding++;
		}
		o.SlidingFraction = points.Length > 0 ? (float)sliding / points.Length : 0f;
		for ( var i = 0; i < Physics.AntiGravityPoints.Length; i++ )
			o.HoverCompression[i] = Physics.AntiGravityPoints[i].Active ? Physics.AntiGravityPoints[i].Compression : 0f;

		if ( Engine is not null )
		{
			o.EngineAngularVelocity = Engine.AngularVelocity;
			o.EngineMaximumAngularVelocity = Engine.MaximumAngularVelocity;
			o.EngineThrottle = Engine.Throttle;
			o.EngineShiftDip = Engine.ShiftDip;
			o.EngineLoadTorque = Engine.LoadTorque;
			o.Gear = Engine.Gear;
			o.ClutchIn = Engine.ClutchIn;
			o.ShiftCount = Engine.ShiftCount;
			o.EngineFunction = Engine.MaximumAngularVelocity > 0f ? Math.Clamp( Engine.ShiftDip * Engine.AngularVelocity / Engine.MaximumAngularVelocity, 0f, 1f ) : 0f;
		}

		var velocity = state.LinearVelocity;
		o.ForwardSpeed = Vector3.Dot( velocity, state.Forward );
		o.SlideSpeed = Vector3.Dot( velocity, state.Left );
		o.VerticalSpeed = velocity.Z;
		o.BoostFraction = BoostFraction;
		o.Boosting = boosting;
		o.BoostHeld = boostWanted && Definition.HasBoost;
		o.SeatPower = seatPower;
		o.GunnerPower = gunnerPower;
		o.Grounded = Physics.AnyFrictionPointGrounded || Physics.ActiveAntiGravityCount > 0;
		o.UpsideDown = state.Up.Z < 0f;
		o.Upending = flipping;
		o.Braking = braking;
		o.EBraking = EBrakeHeld && Definition.Jeep is { HasEBrake: true };
		o.StopFraction = StopFraction;
		o.AirborneTicks = airborneTicks;
	}

	static float Positive( float value, float fallback ) => value > 0f && float.IsFinite( value ) ? value : fallback;

	static Vector3 Horizontal( Vector3 value, Vector3 fallback )
	{
		var flat = new Vector3( value.X, value.Y, 0f );
		return flat.LengthSquared() > 1e-8f ? Vector3.Normalize( flat ) : fallback;
	}

	static Vector3 Normalized( Vector3 value, Vector3 fallback ) => value.LengthSquared() > 1e-12f ? Vector3.Normalize( value ) : fallback;

	static Vector3 Limit( Vector3 value, float length )
	{
		var size = value.Length();
		return size > length ? value * (length / size) : value;
	}
}
