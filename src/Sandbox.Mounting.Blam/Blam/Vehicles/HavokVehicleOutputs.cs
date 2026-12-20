using System;

namespace Blam.Vehicles;

using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

// Driver and gunner input for one tick. Throttle is the stick in the driver's facing frame (X forward, Y left); Vertical is the VTOL up/down amount.
// Halo's bits: Jump (bit 1, the scout hop and Halo 3's explicit brake), Crouch (bit 0), Trick (fighter tricks), Boost, EBrake and Brake (Halo 2's explicit brake).
public record struct HavokVehicleControls
{
	public Vector2 Throttle { get; set; }
	public float Vertical { get; set; }
	public bool Jump { get; set; }
	public bool Crouch { get; set; }
	public bool Trick { get; set; }
	public bool Boost { get; set; }
	public bool EBrake { get; set; }
	public bool Brake { get; set; }
	// Reach's vtol altitude lock button (unit control bit 2), toggled on its press.
	public bool AltitudeLock { get; set; }
	public Vector3 DesiredFacing { get; set; }
	// Halo 3's unit aiming vector where the host tracks it apart from the facing (the VTOL's thrust frame reads it); zero uses the facing.
	public Vector3 AimingVector { get; set; }
	public bool HasDriver { get; set; }
	public bool HasGunner { get; set; }

	// A player on this machine drives (Halo picks the ground query period by this).
	public bool LocalDriver { get; set; }

	// Reach's space fighter look roll (unit +0x250, radians, right positive), which the hull banks by on top of its cosmetic roll.
	public float LookRoll { get; set; }
}

// Everything one tick produced. The simulation keeps the last two so a host can interpolate between them.
public sealed class HavokVehicleOutputs
{
	public HavokVehicleOutputs( int frictionPoints, int antiGravityPoints, int suspensions = 0 )
	{
		SuspensionCompression = new float[suspensions];
		WheelCompression = new float[frictionPoints];
		WheelCompressionFraction = new float[frictionPoints];
		WheelSpeed = new float[frictionPoints];
		WheelSlip = new float[frictionPoints];
		WheelGrounded = new bool[frictionPoints];
		WheelSliding = new bool[frictionPoints];
		HoverCompression = new float[antiGravityPoints];
	}

	public int Tick { get; internal set; }

	// Engine: raw angular velocity (Halo's rpm), its maximum, throttle, the shift dip and the 0..1 engine function sound and shaders read.
	public float EngineAngularVelocity { get; internal set; }
	public float EngineMaximumAngularVelocity { get; internal set; }
	public float EngineThrottle { get; internal set; }
	public float EngineShiftDip { get; internal set; } = 1f;
	public float EngineFunction { get; internal set; }
	// Halo 3's scout wingtip contrail function, and a tank's tread grind.
	public float ContrailFunction { get; internal set; }
	public float TreadGrind { get; internal set; }
	public float EngineLoadTorque { get; internal set; }
	public int Gear { get; internal set; } = -1;
	public bool ClutchIn { get; internal set; }
	public int ShiftCount { get; internal set; }

	// Steering wheel angle (radians) and the same as a fraction of its bound; the Chopper's lean fraction.
	public float SteeringAngle { get; internal set; }
	public float SteeringFraction { get; internal set; }
	public float Lean { get; internal set; }

	// Unwrapped distances rolled (wu); divide by the circumference for turns.
	public float WheelDistance { get; internal set; }
	public float RearWheelDistance { get; internal set; }
	public float LeftTreadDistance { get; internal set; }
	public float RightTreadDistance { get; internal set; }
	public float WheelCircumference { get; internal set; } = 1f;

	// Per friction point: compression (wu and fraction of radius), rolling or driven speed, lateral slip speed, contact state.
	public float[] WheelCompression { get; }
	public float[] WheelCompressionFraction { get; }
	public float[] WheelSpeed { get; }
	public float[] WheelSlip { get; }
	public bool[] WheelGrounded { get; }
	public bool[] WheelSliding { get; }
	public float SlidingFraction { get; internal set; }

	// Per vehicle suspension entry: how far its animation plays (0 full extension, 1 full compression).
	public float[] SuspensionCompression { get; }

	// Per anti-gravity point compression, and the scout's hover fraction.
	public float[] HoverCompression { get; }
	public float Hover { get; internal set; }

	public float BoostFraction { get; internal set; }
	public float BoostEnergy { get; internal set; } = 1f;
	public bool Boosting { get; internal set; }
	public bool BoostHeld { get; internal set; }
	// Halo 3's running trick (1 left roll, 2 right roll, 3 loop) or Reach's (its trick block index + 1), and how far through it is (0-1).
	public int TrickType { get; internal set; }
	public float TrickProgress { get; internal set; }
	// Where a Reach trick turns the driver's look (zero when it doesn't).
	public Vector3 TrickDriverFacing { get; internal set; }
	// Reach's filtered seat acceleration in the vehicle's frame (x forward, y left, z up), the lean screens' input, and the EMP ticks left.
	public Vector3 SeatAcceleration { get; internal set; }
	public int EmpTicks { get; internal set; }

	// VTOL rotors: tilt of each rotor's thrust (x toward the left, y toward forward, radians), thrust as a fraction, spin phase.
	public Vector2 LeftLiftAngles { get; internal set; }
	public Vector2 RightLiftAngles { get; internal set; }
	public float LeftLift { get; internal set; }
	public float RightLift { get; internal set; }

	// Each rotor's lift averaged over the last four ticks, as Halo 3 keeps it for engine_power_left/right.
	public float LeftRotorPower { get; internal set; }
	public float RightRotorPower { get; internal set; }

	// Reach's vtol: flight power (1 flying, 0 landed), the hover/cruise blend and the landing state (0 flying, 1 landing, 2 landed, 3 taking off) its object functions read.
	public float FlightPower { get; internal set; }
	public float SpeedBlend { get; internal set; }
	public int LandingState { get; internal set; }

	// The speed the type's control law is seeking (fighter and plane speed state, scout stick target), forward and left (wu/s).
	public float ForwardSpeedState { get; internal set; }
	public float SlideSpeedState { get; internal set; }

	// Speeds along the vehicle's forward and left axes and world up (wu/s).
	public float ForwardSpeed { get; internal set; }
	public float SlideSpeed { get; internal set; }
	public float VerticalSpeed { get; internal set; }

	public float SeatPower { get; internal set; }
	public float GunnerPower { get; internal set; }
	public bool Grounded { get; internal set; }
	public bool UpsideDown { get; internal set; }
	public bool Upending { get; internal set; }
	public bool Braking { get; internal set; }
	public bool EBraking { get; internal set; }
	public float StopFraction { get; internal set; }
	public int AirborneTicks { get; internal set; }

	public float WheelTurns => WheelDistance / WheelCircumference;
	public float RearWheelTurns => RearWheelDistance / WheelCircumference;

	internal void CopyFrom( HavokVehicleOutputs other )
	{
		Tick = other.Tick;
		EngineAngularVelocity = other.EngineAngularVelocity;
		EngineMaximumAngularVelocity = other.EngineMaximumAngularVelocity;
		EngineThrottle = other.EngineThrottle;
		EngineShiftDip = other.EngineShiftDip;
		EngineFunction = other.EngineFunction;
		ContrailFunction = other.ContrailFunction;
		TreadGrind = other.TreadGrind;
		EngineLoadTorque = other.EngineLoadTorque;
		Gear = other.Gear;
		ClutchIn = other.ClutchIn;
		ShiftCount = other.ShiftCount;
		SteeringAngle = other.SteeringAngle;
		SteeringFraction = other.SteeringFraction;
		Lean = other.Lean;
		WheelDistance = other.WheelDistance;
		RearWheelDistance = other.RearWheelDistance;
		LeftTreadDistance = other.LeftTreadDistance;
		RightTreadDistance = other.RightTreadDistance;
		WheelCircumference = other.WheelCircumference;
		Array.Copy( other.WheelCompression, WheelCompression, WheelCompression.Length );
		Array.Copy( other.WheelCompressionFraction, WheelCompressionFraction, WheelCompressionFraction.Length );
		Array.Copy( other.WheelSpeed, WheelSpeed, WheelSpeed.Length );
		Array.Copy( other.WheelSlip, WheelSlip, WheelSlip.Length );
		Array.Copy( other.WheelGrounded, WheelGrounded, WheelGrounded.Length );
		Array.Copy( other.WheelSliding, WheelSliding, WheelSliding.Length );
		SlidingFraction = other.SlidingFraction;
		Array.Copy( other.SuspensionCompression, SuspensionCompression, SuspensionCompression.Length );
		Array.Copy( other.HoverCompression, HoverCompression, HoverCompression.Length );
		Hover = other.Hover;
		BoostFraction = other.BoostFraction;
		BoostEnergy = other.BoostEnergy;
		Boosting = other.Boosting;
		BoostHeld = other.BoostHeld;
		TrickType = other.TrickType;
		TrickProgress = other.TrickProgress;
		TrickDriverFacing = other.TrickDriverFacing;
		SeatAcceleration = other.SeatAcceleration;
		EmpTicks = other.EmpTicks;
		LeftLiftAngles = other.LeftLiftAngles;
		RightLiftAngles = other.RightLiftAngles;
		LeftLift = other.LeftLift;
		RightLift = other.RightLift;
		LeftRotorPower = other.LeftRotorPower;
		RightRotorPower = other.RightRotorPower;
		FlightPower = other.FlightPower;
		SpeedBlend = other.SpeedBlend;
		LandingState = other.LandingState;
		ForwardSpeedState = other.ForwardSpeedState;
		SlideSpeedState = other.SlideSpeedState;
		ForwardSpeed = other.ForwardSpeed;
		SlideSpeed = other.SlideSpeed;
		VerticalSpeed = other.VerticalSpeed;
		SeatPower = other.SeatPower;
		GunnerPower = other.GunnerPower;
		Grounded = other.Grounded;
		UpsideDown = other.UpsideDown;
		Upending = other.Upending;
		Braking = other.Braking;
		EBraking = other.EBraking;
		StopFraction = other.StopFraction;
		AirborneTicks = other.AirborneTicks;
	}

	// Linear blend between two ticks for continuous values; t = 0 gives previous, 1 current.
	public static float Lerp( float previous, float current, float t ) => previous + (current - previous) * t;
	public static Vector2 Lerp( Vector2 previous, Vector2 current, float t ) => Vector2.Lerp( previous, current, t );
}
