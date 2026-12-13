using System;
using System.Numerics;
using Blam.Vehicles;
using Xunit;
using static Blam.Vehicles.HavokVehicleKind;

namespace Blam.Tests.Tier1;

public sealed class HavokVehiclePhysicsTests
{
	static readonly Vector3 X = Vector3.UnitX, Y = Vector3.UnitY, Z = Vector3.UnitZ;
	static readonly HavokVehicleControls Driver = new( HasDriver: true, DesiredFacing: Vector3.UnitX );
	static readonly HavokVehicleControls Gas = Driver with { Throttle = Vector2.UnitX };
	static readonly SteeringControlDefinition Steering = new( 0.5f, 1.1f );
	static readonly TurningControlDefinition Turning = new( 0.45f, 0.45f, 2f );
	static readonly TorqueCurveDefinition Loaded = new( 60f, 80f, 0.5f, 2f, 20f, -80f );
	static readonly TorqueCurveDefinition Coast = new( -12f, -12f, 0.5f, 1f, -12f, -20f );
	static HavokVehicleGearDefinition Gear( float ratio ) => new( Loaded, Coast, 0.12f, 0.78f, ratio, 0.15f, 0.42f );
	static readonly HavokVehicleEngineDefinition Motor = new( 1f, 80f, [Gear( -0.05f ), Gear( 0.06f ), Gear( 0.1f )] );

	sealed class Ground( float slope = 0f, float conveyor = 0f ) : IVehiclePhysicsWorld
	{
		readonly Vector3 normal = Vector3.Normalize( Z - slope * X );
		public VehicleTraceHit Raycast( Vector3 start, Vector3 end ) => Spherecast( start, end, 0f );
		public VehicleTraceHit Spherecast( Vector3 start, Vector3 end, float radius )
		{
			var travel = Vector3.Dot( start - end, normal );
			var fraction = Math.Max( 0f, (Vector3.Dot( start, normal ) - radius) / travel );
			if ( fraction > 1f ) return default;
			return new( true, fraction, fraction * Vector3.Distance( start, end ),
				Vector3.Lerp( start, end, fraction ) - normal * radius, normal, X * conveyor, conveyor != 0f );
		}
	}

	static HavokFrictionPointDefinition Wheel( int x, int y, bool steer )
	{
		var flags = HavokFrictionPointFlags.Powered;
		if ( steer ) flags |= x > 0 ? HavokFrictionPointFlags.FrontTurning :
			HavokFrictionPointFlags.RearTurning | HavokFrictionPointFlags.AttachedToEBrake;
		return new( "", new( x * 0.65f, y * 0.45f, -0.2f ), Quaternion.Identity, flags, 0.25f,
			0.25f, 0.2f, HavokFrictionPointKind.Forward, 0.55f, 0.12f, 0.2f, 0.2f );
	}

	static HavokAntiGravityPointDefinition Pad( int x, int y, float height = 1f ) =>
		new( "", new( x * 0.65f, y * 0.45f, 0f ), Quaternion.CreateFromAxisAngle( X, MathF.PI ),
			1f, 0f, height, 1.8f, 0.8f, 0.2f, 0f );

	static HavokVehicleDefinition Vehicle( HavokVehicleKind kind )
	{
		var steer = kind == HumanJeep;
		return new()
		{
			Kind = kind, Mass = 100f, InertiaDiagonal = new( 24f, 45f, 54f ),
			GroundDepth = 0.12f, GroundDampFactor = 6f, GroundFriction = 2f, GroundMovingFriction = 1.3f,
			DriverPowerupTime = 0.2f, AngularDamping = 0.08f,
			Boost = new( true, 2f, 0.2f, 1.5f, 0.25f, 0.5f ),
			FrictionPoints = kind switch
			{
				HumanJeep or HumanTank => [Wheel( 1, 1, steer ), Wheel( 1, -1, steer ), Wheel( -1, 1, steer ), Wheel( -1, -1, steer )],
				Chopper => [Wheel( 1, 1, false ) with { FractionOfTotalMass = 0.5f }, Wheel( 1, -1, false ) with { FractionOfTotalMass = 0.5f }],
				_ => []
			},
			AntiGravityPoints = kind switch
			{
				AlienScout => [Pad( 1, 1 ), Pad( 1, -1 ), Pad( -1, 1 ), Pad( -1, -1 )],
				Chopper => [Pad( -1, 1, 0.84f ), Pad( -1, -1, 0.84f )],
				_ => []
			},
			Jeep = steer ? new( Steering, Turning, Motor, 1.5f, 0.8f, true ) : null,
			Tank = kind == HumanTank ? new( 1.7f, 1, 1, 1, 1, 5, 5, 1, 1, 5, 5, Motor, 1.5f, 0.8f ) : null,
			Scout = kind == AlienScout ? new( Steering, 6, 3, 4, 3, 4, 4, 3, 3, AlienScoutSpecificKind.Ghost,
				0, 0, 3, 0.1f, 1, 2, 6 ) : null,
			Fighter = kind == AlienFighter ? new( Steering, Turning, 10, 3, 8, 6, 4, 4, 5, 5, 4, 0, 0,
				1.5f, 1.2f, 0.9f, 4, 1, 2, 1, 0.75f, 0.3f ) : null,
			Chopper = kind == Chopper ? new( Steering, Turning, Motor, 2, "", 2, 5, 2, 1, 1, 1, 1, 1, 0.4f, 1f, 20, 4 ) : null,
			Vtol = kind == Vtol ? new( Turning, "", "", "", Y, -Y, 0.8f, 0.15f, -0.75f, -0.2f, 1, 1,
				0, 10, 4, 3, 5, 4, 5, 0.05f, 0.2f, 0.1f, 1, 16, 12, 12, 10, 0.3f, 1f ) : null,
			Plane = kind == HumanPlane ? new( 8, 3, 5, 4, 4, 4, 3, 3, 4, 4, 4, 4, 3, 0.1f, 1, 0.5f ) : null
		};
	}

	sealed class Rig( HavokVehicleKind kind, int hz = 30, float height = 0.45f, Ground ground = null )
	{
		readonly Ground world = ground ?? new Ground();
		public readonly HavokVehicleSimulation Sim = new( Vehicle( kind ) );
		public HavokVehicleBodyState Body = new() { Position = height * Z };
		public HavokVehicleOutputs Out => Sim.Outputs;
		public Vector3 Forward => Vector3.Transform( X, Body.Rotation );
		public Vector3 Up => Vector3.Transform( Z, Body.Rotation );

		public void Run( float seconds, HavokVehicleControls controls )
		{
			var dt = 1f / hz;
			for ( var i = 0; i < MathF.Round( seconds * hz ); i++ )
			{
				Sim.Step( ref Body, world, controls, dt );
				Body.Position += Body.LinearVelocity * dt;
				var speed = Body.AngularVelocity.Length();
				if ( speed > 1e-7f )
				{
					var turn = Quaternion.CreateFromAxisAngle( Body.AngularVelocity / speed, speed * dt );
					Body.Rotation = Quaternion.Normalize( turn * Body.Rotation );
				}
				Assert.InRange( Body.LinearVelocity.Length(), 0f, 50f );
				Assert.InRange( speed, 0f, 20f );
			}
		}
	}

	[Fact]
	public void PrincipalInertiaRotatesIntoWorldSpaceAndGravityOnlyChangesVelocity()
	{
		var definition = new HavokVehicleDefinition
		{
			InertiaDiagonal = new( 2f, 5f, 10f ), InertiaRotation = Quaternion.CreateFromAxisAngle( Z, MathF.PI / 2f ),
			GravityScale = 0.75f
		};
		var physics = new HavokVehiclePhysics( definition );
		var body = new HavokVehicleBodyState { Position = 4f * Z, Rotation = Quaternion.CreateFromAxisAngle( X, MathF.PI / 2f ) };
		physics.Orient( body.Rotation );
		physics.Step( ref body, new Ground(), new VehicleDrive { Torque = new( 5f, 10f, 2f ) }, 0.02f );
		Assert.InRange( Vector3.Distance( new Vector3( 0.02f ), body.AngularVelocity ), 0f, 1e-6f );
		Assert.Equal( -HavokVehicleSimulation.Gravity * 0.75f * 0.02f, body.LinearVelocity.Z, 6 );
		Assert.Equal( 4f * Z, body.Position );
	}

	[Fact]
	public void PoweredSeatsRampIndependentlyAndIgnoreUnoccupiedInputs()
	{
		var rig = new Rig( HumanJeep, 50 );
		rig.Run( 0.1f, Gas with { HasDriver = false, HasGunner = true, Boost = true } );
		Assert.Equal( 0f, rig.Out.SeatPower );
		Assert.Equal( 0.2f, rig.Out.GunnerPower, 5 );
		Assert.False( rig.Out.BoostActive );
		Assert.Equal( -1, rig.Out.Gear );
		rig.Run( 0.1f, Gas );
		Assert.Equal( 0.5f, rig.Out.SeatPower, 5 );
		Assert.Equal( 0f, rig.Out.GunnerPower, 5 );
		rig.Run( 0.1f, default );
		Assert.Equal( 0.3f, rig.Out.SeatPower, 5 );
	}

	[Fact]
	public void TorqueHasLinearRisePoweredFallAndLinearOverrun()
	{
		Assert.Equal( 60f, HavokVehicleEngine.EvaluateTorque( Loaded, 0f, 80f ) );
		Assert.Equal( 70f, HavokVehicleEngine.EvaluateTorque( Loaded, 20f, 80f ) );
		Assert.Equal( 80f, HavokVehicleEngine.EvaluateTorque( Loaded, 40f, 80f ) );
		Assert.Equal( 31.25f, HavokVehicleEngine.EvaluateTorque( Loaded, 60f, 80f ) );
		Assert.Equal( 20f, HavokVehicleEngine.EvaluateTorque( Loaded, 80f, 80f ) );
		Assert.Equal( -30f, HavokVehicleEngine.EvaluateTorque( Loaded, 120f, 80f ) );
	}

	[Theory]
	[InlineData( 30 )]
	[InlineData( 50 )]
	public void TransmissionRequiresSustainedRpmThenClutchesAndDownshiftsUnderLoad( int hz )
	{
		var engine = new HavokVehicleEngine( Motor );
		for ( var i = 0; i < hz * 2; i++ ) engine.Step( 1f, 1f / hz, airborne: true );
		Assert.Equal( 1, engine.Gear );
		for ( var i = 0; i < hz && engine.ClutchInTicks == 0; i++ ) engine.Step( 1f, 1f / hz );
		Assert.Equal( 2, engine.DesiredGear );
		Assert.True( engine.UpTicks > 0.12f * hz );
		for ( var i = 0; i < hz / 3; i++ ) engine.Step( 1f, 1f / hz );
		Assert.Equal( 2, engine.Gear );
		Assert.InRange( engine.RpmFunctionScale, 0.5f, 0.95f );
		engine.LoadTorque = -1200f;
		for ( var i = 0; i < hz * 2; i++ ) engine.Step( 1f, 1f / hz );
		Assert.Equal( 1, engine.Gear );
		engine.Step( -1f, 1f / hz );
		Assert.Equal( 0, engine.Gear );
		Assert.True( engine.WheelGroundSpeed < 0f );
	}

	[Theory]
	[InlineData( 30 )]
	[InlineData( 50 )]
	public void JeepSettlesAcceleratesTurnsAndSlidesOnLockedRearWheels( int hz )
	{
		var rig = new Rig( HumanJeep, hz, 0.8f );
		rig.Run( 4f, Driver );
		Assert.True( rig.Out.Grounded );
		Assert.InRange( rig.Body.Position.Z, 0.418f, 0.422f );
		Assert.InRange( rig.Body.LinearVelocity.Length(), 0f, 0.002f );
		Assert.All( rig.Out.WheelCompressions, x => Assert.InRange( x, 0.115f, 0.125f ) );
		Assert.All( rig.Sim.Physics.FrictionPoints, x => Assert.InRange( x.NormalForce, 102f, 106f ) );
		rig.Run( 1f, Gas );
		Assert.True( rig.Body.LinearVelocity.X > 2f );
		Assert.True( rig.Sim.Engine.LoadTorque < 0f );
		var turn = Gas with { DesiredFacing = Y };
		rig.Run( 0.4f, turn );
		Assert.True( rig.Forward.Y > 0.2f );
		var rear = rig.Out.RearWheelPosition;
		rig.Run( 0.2f, turn with { Jump = true } );
		Assert.Equal( rear, rig.Out.RearWheelPosition );
		Assert.NotEqual( rear, rig.Out.WheelPosition );
		Assert.True( rig.Out.SlidingFraction >= 0.5f );
		Assert.True( rig.Sim.Physics.FrictionPoints[2].Sliding );
	}

	[Fact]
	public void JeepTravelAndSteeringAgreeAtThirtyAndFiftyHertz()
	{
		var a = new Rig( HumanJeep );
		var b = new Rig( HumanJeep, 50 );
		foreach ( var rig in new[] { a, b } )
		{
			rig.Run( 1f, Driver );
			rig.Run( 2f, Gas );
			rig.Run( 1f, Gas with { DesiredFacing = Vector3.Normalize( X + Y ) } );
		}
		Assert.InRange( Vector3.Distance( a.Body.Position, b.Body.Position ), 0f, 0.6f );
		Assert.True( Vector3.Dot( a.Forward, b.Forward ) > 0.98f );
		Assert.InRange( Vector3.Distance( a.Body.LinearVelocity, b.Body.LinearVelocity ), 0f, 0.6f );
	}

	[Fact]
	public void UnpoweredWheelsRollFreelyUntilBraked()
	{
		var wheel = Wheel( 0, 0, false ) with { Flags = HavokFrictionPointFlags.None, FractionOfTotalMass = 1f };
		var physics = new HavokVehiclePhysics( new HavokVehicleDefinition
		{
			FrictionPoints = [wheel], GroundFriction = 1f, GroundMovingFriction = 0.6f,
			GroundDepth = 0.05f, GroundDampFactor = 1f
		} );
		var body = new HavokVehicleBodyState { Position = 0.4f * Z, LinearVelocity = X };
		physics.Orient( body.Rotation );
		physics.Step( ref body, new Ground(), default, 0.02f );
		Assert.Equal( 1f, body.LinearVelocity.X );
		Assert.False( physics.FrictionPoints[0].Sliding );
		physics.Step( ref body, new Ground(), new VehicleDrive { Brake = true }, 0.02f );
		Assert.True( body.LinearVelocity.X < 1f );
		Assert.True( physics.FrictionPoints[0].Sliding );
		Assert.Equal( 0f, physics.LoadTorque );
	}

	[Fact]
	public void SlopeAndMovingGroundUseContactFrame()
	{
		var slope = new Rig( HumanJeep, ground: new Ground( 0.15f ) );
		slope.Run( 3f, Driver );
		Assert.InRange( slope.Forward.Z, 0.12f, 0.18f );
		Assert.True( slope.Body.LinearVelocity.Length() < 0.05f );
		var conveyor = new Rig( HumanJeep, ground: new Ground( conveyor: 2f ) );
		conveyor.Run( 2f, Driver );
		Assert.InRange( conveyor.Body.LinearVelocity.X, 1.99f, 2.01f );
	}

	[Theory]
	[InlineData( 30 )]
	[InlineData( 50 )]
	public void TankCanPivotOnOpposingTreadsAndDriveInEitherGear( int hz )
	{
		var pivot = new Rig( HumanTank, hz );
		pivot.Run( 1f, Driver );
		pivot.Run( 0.8f, Gas with { DesiredFacing = Y } );
		Assert.True( pivot.Forward.Y > 0.2f );
		Assert.True( pivot.Body.Position.X < 0.4f );
		Assert.NotEqual( pivot.Out.LeftTreadPosition, pivot.Out.RightTreadPosition );
		foreach ( var sign in new[] { -1, 1 } )
		{
			var rig = new Rig( HumanTank, hz );
			rig.Run( 1f, Gas with { Throttle = Vector2.UnitX * sign } );
			Assert.True( rig.Body.LinearVelocity.X * sign > 2f );
			Assert.Equal( sign < 0, rig.Out.Gear == 0 );
		}
	}

	[Theory]
	[InlineData( 30 )]
	[InlineData( 50 )]
	public void ScoutBalancesQuadraticSpringsStrafesAndBoosts( int hz )
	{
		var rig = new Rig( AlienScout, hz, 0.85f );
		rig.Run( 4f, Driver );
		Assert.InRange( rig.Body.Position.Z, 0.49f, 0.51f );
		Assert.InRange( rig.Body.LinearVelocity.Length(), 0f, 0.01f );
		Assert.Equal( 1f, rig.Out.Hover );
		rig.Run( 1f, Driver with { Throttle = Vector2.UnitY } );
		Assert.True( rig.Body.LinearVelocity.Y > 2f );
		var fast = new Rig( AlienScout, hz );
		var normal = new Rig( AlienScout, hz );
		fast.Run( 1f, Gas with { Boost = true } );
		normal.Run( 1f, Gas );
		Assert.True( fast.Body.LinearVelocity.X > normal.Body.LinearVelocity.X * 1.5f );
		fast.Run( 1.1f, Gas with { Boost = true } );
		Assert.False( fast.Out.BoostActive );
		fast.Run( 0.7f, Gas with { Boost = true } );
		Assert.True( fast.Out.BoostActive );
	}

	[Theory]
	[InlineData( 30, 1 )]
	[InlineData( 50, 2 )]
	[InlineData( 30, 3 )]
	[InlineData( 50, 3 )]
	public void FighterCruisesAndCompletesOneTrickPerPress( int hz, int type )
	{
		var rig = new Rig( AlienFighter, hz, 10f );
		rig.Run( 3f, Driver );
		Assert.True( rig.Body.LinearVelocity.X > 6f );
		Assert.InRange( rig.Body.LinearVelocity.Z, -0.01f, 0.01f );
		var stick = type == 3 ? -Vector2.UnitX : type == 1 ? Vector2.UnitY : -Vector2.UnitY;
		var trick = Driver with { Throttle = stick, Jump = true };
		var duration = type == 3 ? 1.2f : 0.9f;
		rig.Run( duration * 0.5f, trick );
		Assert.Equal( type, rig.Out.TrickType );
		Assert.InRange( rig.Out.TrickProgress, 0.45f, 0.55f );
		Assert.True( rig.Up.Z < -0.95f );
		rig.Run( duration * 0.5f + 1f, trick );
		Assert.Equal( 0, rig.Out.TrickType );
		Assert.True( rig.Up.Z > 0.98f );
		rig.Run( 0.4f, Gas with { DesiredFacing = Y } );
		Assert.True( rig.Forward.Y > 0.1f );
		Assert.True( MathF.Abs( rig.Up.Y ) > 0.1f );
	}

	[Theory]
	[InlineData( 30 )]
	[InlineData( 50 )]
	public void ChopperSharesWeightAndBoosts( int hz )
	{
		var normal = new Rig( Chopper, hz );
		var fast = new Rig( Chopper, hz );
		foreach ( var rig in new[] { normal, fast } )
		{
			rig.Run( 3f, Driver );
			Assert.InRange( rig.Body.Position.Z, 0.41f, 0.43f );
			Assert.All( rig.Sim.Physics.AntiGravityPoints, p => Assert.True( p.NormalForce > 0f ) );
			Assert.All( rig.Sim.Physics.FrictionPoints, p => Assert.True( p.NormalForce > 0f ) );
			rig.Run( 1f, Gas with { Boost = rig == fast } );
		}
		Assert.True( normal.Body.LinearVelocity.X > 1f );
		Assert.True( fast.Body.LinearVelocity.X > normal.Body.LinearVelocity.X + 0.5f );
	}

	[Theory]
	[InlineData( 30 )]
	[InlineData( 50 )]
	public void HornetHoldsAltitudeThenRespondsToVerticalPitchAndHorizontalControls( int hz )
	{
		var rig = new Rig( Vtol, hz, 10f );
		rig.Run( 4f, Driver );
		Assert.InRange( rig.Body.Position.Z, 9.97f, 10.03f );
		Assert.InRange( MathF.Abs( rig.Body.LinearVelocity.Z ), 0f, 0.03f );
		rig.Run( 1f, Driver with { Vertical = 1f } );
		Assert.True( rig.Body.Position.Z > 11f );
		rig.Run( 2f, Driver with { Vertical = -1f } );
		Assert.True( rig.Body.LinearVelocity.Z < -1f );
		rig.Run( 2f, Driver with { DesiredFacing = Vector3.Normalize( X + Z ) } );
		Assert.True( rig.Body.LinearVelocity.Z > 1f );
		rig.Run( 1f, Gas with { DesiredFacing = Y } );
		Assert.True( rig.Forward.Y > 0.2f );
		Assert.True( rig.Out.VtolLiftLeft.Length() > 0.1f );
		Assert.True( rig.Out.VtolLiftRight.Length() > 0.1f );
		Assert.True( rig.Body.LinearVelocity.X > 1f );
	}

	[Theory]
	[InlineData( 30, 0 )]
	[InlineData( 50, 1 )]
	public void UpendingRecoversFromExactlyInverted( int hz, int approach )
	{
		var rig = new Rig( HumanJeep, hz, 5f );
		rig.Body.Rotation = Quaternion.CreateFromAxisAngle( X, MathF.PI );
		rig.Run( 0.1f, default );
		Assert.True( rig.Out.UpsideDown );
		rig.Sim.StartFlip( approach );
		rig.Run( 1.4f, default );
		Assert.False( rig.Out.Upending );
		Assert.True( rig.Up.Z > 0.99f );
	}

	[Fact]
	public void PlaneAndTurretRespectDriverAndAttachment()
	{
		var plane = new Rig( HumanPlane, height: 10f );
		plane.Run( 1f, Gas with { Vertical = 1f } );
		Assert.True( plane.Body.LinearVelocity.Z > 1f && plane.Body.LinearVelocity.X > 2f );
		var turret = new Rig( Turret );
		turret.Run( 1f, Gas with { HasGunner = true } );
		Assert.Equal( 1f, turret.Out.GunnerPower );
		Assert.Equal( Vector3.Zero, turret.Body.LinearVelocity );
		Assert.Equal( Vector3.Zero, turret.Body.AngularVelocity );
	}
}
