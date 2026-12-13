using System;

namespace Blam.Vehicles;

using Quaternion = System.Numerics.Quaternion;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;
using Matrix4x4 = System.Numerics.Matrix4x4;

public record struct HavokVehicleControls(
	Vector2 Throttle = default, float Vertical = 0f, bool Jump = false, bool Crouch = false, bool Boost = false,
	Vector3 DesiredFacing = default, bool HasDriver = false, bool HasGunner = false );

public sealed class HavokVehicleOutputs
{
	public float EngineRpm { get; internal set; }
	public float EnginePower { get; internal set; }
	public int Gear { get; internal set; } = -1;
	public float Steering { get; internal set; }
	public float NormalizedSteering { get; internal set; }
	public float WheelPosition { get; internal set; }
	public float RearWheelPosition { get; internal set; }
	public float LeftTreadPosition { get; internal set; }
	public float RightTreadPosition { get; internal set; }
	public float Hover { get; internal set; }
	public float BoostFraction { get; internal set; }
	public bool BoostActive => BoostFraction > 0f;
	public int TrickType { get; internal set; }
	public float TrickProgress { get; internal set; }
	public Vector2 VtolLiftLeft { get; internal set; }
	public Vector2 VtolLiftRight { get; internal set; }
	public bool Grounded { get; internal set; }
	public bool UpsideDown { get; internal set; }
	public float SeatPower { get; internal set; }
	public float GunnerPower { get; internal set; }
	public bool Upending { get; internal set; }
	public float[] WheelCompressions { get; internal init; }
	public float SlidingFraction { get; internal set; }
}

public sealed partial class HavokVehicleSimulation
{
	public const float Gravity = HavokVehiclePhysics.Gravity;
	public HavokVehicleDefinition Definition { get; }
	public HavokVehiclePhysics Physics { get; }
	public HavokVehicleEngine Engine { get; }
	public HavokVehicleOutputs Outputs { get; }
	readonly HavokVehicleEngineDefinition engineDefinition;

	HavokVehicleControls input;
	HavokVehicleBodyState state;
	VehicleDrive drive;
	Vector3 forward, left, up, heading, facing;
	float dt, yawError, flipTime;
	int flipSign;
	bool jumpHeld;

	public HavokVehicleSimulation( HavokVehicleDefinition definition )
	{
		Definition = definition;
		Physics = new( definition );
		Outputs = new() { WheelCompressions = new float[definition.FrictionPoints.Count] };
		engineDefinition = definition.Jeep?.Engine ?? definition.Tank?.Engine ?? definition.Chopper?.Engine;
		if ( engineDefinition != null ) Engine = new( engineDefinition );
	}

	public void StartFlip( int approachType )
	{
		if ( Outputs.Upending ) return;
		Outputs.Upending = true;
		flipSign = (approachType & 1) == 0 ? 1 : -1;
		flipTime = 0f;
	}

	void Flip()
	{
		var angle = MathF.Acos( Signed( up.Z ) );
		var axis = Unit( Vector3.Cross( up, Vector3.UnitZ ), heading * flipSign );
		var max = Positive( Definition.MaxFlipAngularVelocity, 5f );
		var speed = Math.Min( max, Math.Max( Definition.MinFlipAngularVelocity, angle * 5f ) );
		speed = Math.Min( speed, angle / dt );
		flipTime += dt;
		if ( angle < 0.04f || flipTime > 1.5f + MathF.PI / max )
		{
			speed = 0f;
			Outputs.Upending = false;
		}
		drive.Torque = Physics.Torque( (axis * speed - state.AngularVelocity) / dt );
	}

	static float Seat( float power, bool occupied, float rise, float fall, float dt )
	{
		var duration = occupied ? rise : fall;
		return duration <= 0f ? (occupied ? 1f : 0f) : Saturate( power + (occupied ? dt : -dt) / duration );
	}

	// Pose integration and hull collisions belong to the host rigid body.
	public void Step( ref HavokVehicleBodyState body, IVehiclePhysicsWorld world, in HavokVehicleControls controls, float dt )
	{
		if ( dt <= 0f || !float.IsFinite( dt ) ) return;
		this.dt = dt;
		state = body;
		state.Rotation = body.Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize( body.Rotation ) : Quaternion.Identity;
		Physics.Orient( state.Rotation );
		forward = Vector3.Transform( Vector3.UnitX, state.Rotation );
		left = Vector3.Transform( Vector3.UnitY, state.Rotation );
		up = Vector3.Transform( Vector3.UnitZ, state.Rotation );
		heading = Unit( Horizontal( forward ), Vector3.UnitX );
		input = controls.HasDriver ? controls : default;
		input.Throttle = Vector2.Clamp( input.Throttle, -Vector2.One, Vector2.One );
		input.Vertical = Signed( input.Vertical );
		facing = Unit( input.DesiredFacing, heading );
		yawError = MathF.Atan2( Vector3.Cross( heading, facing ).Z, Vector3.Dot( heading, facing ) );

		Outputs.UpsideDown = up.Z < 0f;
		Outputs.SeatPower = Seat( Outputs.SeatPower, controls.HasDriver, Definition.DriverPowerupTime, Definition.DriverPowerdownTime, dt );
		Outputs.GunnerPower = Seat( Outputs.GunnerPower, controls.HasGunner, Definition.GunnerPowerupTime, Definition.GunnerPowerdownTime, dt );
		UpdateBoost();
		drive = new VehicleDrive { Power = Outputs.SeatPower, Throttle = input.Throttle };
		switch ( Definition.Kind )
		{
			case HavokVehicleKind.HumanJeep: Jeep( Definition.Jeep ); break;
			case HavokVehicleKind.HumanTank: Tank( Definition.Tank ); break;
			case HavokVehicleKind.AlienScout: Scout( Definition.Scout ); break;
			case HavokVehicleKind.AlienFighter: Fighter( Definition.Fighter ); break;
			case HavokVehicleKind.Chopper: Chopper( Definition.Chopper ); break;
			case HavokVehicleKind.Vtol: Vtol( Definition.Vtol ); break;
			case HavokVehicleKind.HumanPlane: Plane( Definition.Plane ); break;
			case HavokVehicleKind.Turret: return;
		}
		jumpHeld = input.Jump;
		if ( Outputs.Upending ) Flip();

		Physics.Step( ref body, world, drive, dt );
		if ( Engine != null ) Engine.LoadTorque = Physics.LoadTorque;
		Outputs.Grounded = Physics.Grounded;
		var sliding = 0;
		for ( var i = 0; i < Physics.FrictionPoints.Length; i++ )
		{
			var point = Physics.FrictionPoints[i];
			Outputs.WheelCompressions[i] = point.Compression;
			if ( point.Sliding ) sliding++;
		}
		Outputs.SlidingFraction = (float)sliding / Math.Max( 1, Physics.FrictionPoints.Length );
		var hovering = 0;
		foreach ( var point in Physics.AntiGravityPoints )
			if ( point.Grounded ) hovering++;
		Outputs.Hover = drive.Power * hovering / Math.Max( 1, Physics.AntiGravityPoints.Length );
	}
}
