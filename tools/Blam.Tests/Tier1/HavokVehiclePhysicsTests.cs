using System.Numerics;
using Blam.Tests.Support;
using Blam.Vehicles;
using Xunit;

namespace Blam.Tests.Tier1;

// Halo 3 Warthog and Ghost tag values (docs/halo3/vehicles/tagdata) driven over analytic ground.
public sealed class HavokVehiclePhysicsTests
{
	const float G = HavokVehicleRules.Gravity;
	internal static readonly HavokVehicleControls Idle = VehicleScriptRunner.Driver;
	internal static readonly HavokVehicleControls Gas = Idle with { Throttle = Vector2.UnitX };
	internal static readonly HavokVehicleControls Reverse = Idle with { Throttle = -Vector2.UnitX };

	static TorqueCurveDefinition Curve( float min, float max, float peak, float exponent, float atMax, float at2x ) => new( min, max, peak, exponent, atMax, at2x );

	static readonly HavokVehicleEngineDefinition WarthogEngine = new( 2000f, 9.5f,
	[
		new( Curve( 60000, 30000, 0.5f, 1.5f, 6500, 0 ), Curve( -25000, -25000, 0.5f, 1, -25000, -25000 ), 0f, 0f, -0.5f, 0f, 0f ),
		new( Curve( 60000, 30000, 0.5f, 1.4f, 6500, 0 ), Curve( -25000, -25000, 0.5f, 1, -25000, -25000 ), 0.85f, 0.9f, 0.75f, 0f, 0f ),
		new( Curve( 12000, 6000, 0.6f, 1.4f, 2250, 0 ), Curve( -25000, -25000, 0.5f, 1, -25000, -25000 ), 0.85f, 0.9f, 1f, 0.25f, 0.6f ),
		new( Curve( 5000, 3000, 0.9f, 1.4f, 1750, 0 ), Curve( -20000, -20000, 0.5f, 1, -20000, -20000 ), 0f, 0f, 1.2f, 0.25f, 0.6f ),
	] );

	static HavokFrictionPointDefinition Tire( float x, float y, bool front ) => new(
		"", new Vector3( x, y, 0.19f ), Quaternion.Identity,
		HavokFrictionPointFlags.Powered | HavokFrictionPointFlags.CanBeDestroyed | (front ? HavokFrictionPointFlags.FrontTurning : HavokFrictionPointFlags.AttachedToEBrake),
		front ? 7f : 6f, 0.25f, 0.1f, HavokFrictionPointKind.Forward, front ? 7f : 1.1f, front ? 0f : 0.0075f, front ? 0f : 1f, front ? 0f : 3f );

	internal static HavokVehicleDefinition Warthog( string game = "halo3", float comX = 0.1418558f ) => new()
	{
		Game = game,
		Kind = HavokVehicleKind.HumanJeep,
		Mass = 3293.3875f,
		CenterOfMass = new Vector3( comX, 0f, 0.3f ),
		InertiaDiagonal = new Vector3( 256.6624f, 925.4622f, 1049.471f ),
		AngularDamping = 0.65f,
		AccelerationScale = 1.2f,
		GroundFriction = 3.35f,
		GroundDepth = 0.125f,
		GroundDampFactor = 1.15f,
		GroundMovingFriction = 0.0395f,
		MinimumSlopeK = 0.64278764f,
		MaximumSlopeK = 0.76604444f,
		MaximumFrictionAcceleration = 2.2f,
		DriverPowerupTime = 0.25f,
		DriverPowerdownTime = 0.5f,
		Jeep = new( new( 0.030543262f, 1.5f ), new( 1.0471976f, -1.0471976f, 9.424778f ), WarthogEngine, 1.25f, 0.8f, true ),
		FrictionPoints = [Tire( 0.6449984f, 0.388f, true ), Tire( 0.6449984f, -0.388f, true ), Tire( -0.6550015f, 0.388f, false ), Tire( -0.6550015f, -0.388f, false )],
	};

	static HavokAntiGravityPointDefinition Pad( float x, float y, float strength, float height, float damp, float radius ) =>
		new( "", new Vector3( x, y, 0.1f ), Quaternion.Identity, strength, 0f, height, damp, 0.4f, 0.2f, radius );

	internal static HavokVehicleDefinition Ghost() => new()
	{
		Game = "halo3",
		Kind = HavokVehicleKind.AlienScout,
		Mass = 703.0833f,
		CenterOfMass = new Vector3( 0.2842398f, 0f, 0.1271166f ),
		InertiaDiagonal = new Vector3( 23.65453f, 84.3109f, 91.87196f ),
		AngularDamping = 1.05f,
		AccelerationScale = 1.15f,
		MinimumSlopeK = 0.999f,
		MaximumSlopeK = 1f,
		MaximumFrictionAcceleration = 3f,
		AntiGravityBankLift = 0.7f,
		SteeringBankReactionScale = 9f,
		DriverPowerupTime = 0.25f,
		DriverPowerdownTime = 2.5f,
		Scout = new( new( 0.04363323f, 1.2f ), 5f, 2.5f, 6f, 8f, 2.5f, 2.5f, 3f, 10f, AlienScoutSpecificKind.Ghost,
			0.03333f, 0f, 1.5f, 0.5f, 2f, 0.5f, 4f ),
		Boost = new( true, 1.65f, 0.1f, 300000f, 0.2f, 0.1f ),
		AntiGravityPoints = [Pad( -0.2740137f, 0f, 3.75f, 0.5f, 0.8f, 0.2f ), Pad( 0.6759638f, 0.4f, 1.85f, 0.45f, 0.9f, 0.175f ), Pad( 0.6759638f, -0.4f, 1.85f, 0.45f, 0.9f, 0.175f )],
	};

	// Four springs at rest on flat ground: the vertical forces carry the weight and balance about the centre of mass.
	static (float Front, float Rear) RestCompression( HavokVehicleDefinition d )
	{
		var front = d.FrictionPoints[0].LocalPosition.X - d.CenterOfMass.X;
		var rear = d.CenterOfMass.X - d.FrictionPoints[2].LocalPosition.X;
		var total = d.GroundDepth / 2f;
		return (total * rear / (front + rear), total * front / (front + rear));
	}

	internal static VehicleScriptRunner Parked( HavokVehicleDefinition d, IVehiclePhysicsWorld world = null )
	{
		var (front, rear) = RestCompression( d );
		var height = 0.25f - (front + rear) / 2f - 0.19f;
		return new VehicleScriptRunner( d, world ?? VehicleTestWorld.Flat, new HavokVehicleBodyState { Position = new Vector3( 0f, 0f, height ) } );
	}

	internal static VehicleScriptRunner Hovering( HavokVehicleDefinition d, IVehiclePhysicsWorld world = null ) =>
		new( d, world ?? VehicleTestWorld.Flat, new HavokVehicleBodyState { Position = new Vector3( 0f, 0f, 0.25f ) } );

	[Fact]
	public void WarthogSettlesAtTheAnalyticRestCompressionPerWheel()
	{
		var d = Warthog();
		var run = Parked( d ).Hold( default, 180 );
		var (front, rear) = RestCompression( d );
		Assert.Equal( 0.0383f, front, 3 );
		Assert.Equal( 0.0242f, rear, 3 );
		var last = run.Log[^1].WheelCompression;
		Assert.Equal( front, last[0], 3 );
		Assert.Equal( front, last[1], 3 );
		Assert.Equal( rear, last[2], 3 );
		Assert.Equal( rear, last[3], 3 );
		Assert.InRange( run.Body.LinearVelocity.Length(), 0f, 1e-3f );
	}

	[Fact]
	public void AnEmptyWarthogSteersBackToCentreAtItsTurnRate()
	{
		// Halo resets a unit nobody controls to face its own forward every tick, so the wheels a driver left turned come back straight.
		var d = Warthog();
		var run = Parked( d ).Hold( Idle with { DesiredFacing = Vector3.Normalize( new Vector3( 1f, 1f, 0f ) ) }, 30 );
		Assert.Equal( d.Jeep.Turning.MaximumLeftTurn, run.Simulation.Current.SteeringAngle, 4 );
		var ticks = (int)MathF.Ceiling( d.Jeep.Turning.MaximumLeftTurn / (d.Jeep.Turning.TurnRate * HavokVehicleRules.Halo3.TickLength) );
		run.Hold( default, ticks - 1 );
		Assert.True( run.Simulation.Current.SteeringAngle > 0f );
		run.Hold( default, 1 );
		Assert.Equal( 0f, run.Simulation.Current.SteeringAngle, 4 );
	}

	[Fact]
	public void WarthogGripMatchesTheVerifiedLateralSlipExample()
	{
		// Equal loads (centre of mass midway between the axles), 5 wu/s straight sideways: fronts grip, rears slide.
		var d = Warthog( comX: -0.00500155f );
		var physics = new HavokVehiclePhysics( d, HavokVehicleRules.Halo3 );
		var body = new HavokVehicleBodyState { Position = new Vector3( 0f, 0f, 0.25f - 0.03125f - 0.19f ), LinearVelocity = new Vector3( 0f, 5f, 0f ) };
		physics.Begin( body, false );
		physics.Compute( body, VehicleTestWorld.Flat, 1, true );
		Assert.Equal( G, physics.Force.Z / d.Mass, 3 );
		Assert.Equal( -6.5422f, physics.Force.Y / d.Mass, 2 );
		Assert.True( physics.FrictionPoints[2].Sliding );
		Assert.False( physics.FrictionPoints[0].Sliding );
	}

	[Fact]
	public void WarthogReachesItsTopGearSpeedAndTheEngineStaysUnderTheCeiling()
	{
		var run = Parked( Warthog() ).Hold( Idle, 60 ).Hold( Gas, 1200 );
		var maximum = 9.5f;
		Assert.All( run.Log, r => Assert.InRange( r.EngineAngularVelocity, 0f, 1.3f * maximum + 1e-4f ) );
		var last = run.Log[^1];
		Assert.Equal( 3, last.Gear );
		var settled = run.Log[^61].ForwardSpeed;
		Assert.InRange( MathF.Abs( last.ForwardSpeed - settled ), 0f, 0.05f );
		var wheel = 1.2f * last.EngineAngularVelocity;
		Assert.InRange( last.ForwardSpeed, wheel * 0.9f, wheel * 1.01f );
		Assert.InRange( last.ForwardSpeed, 9f, 1.2f * 1.3f * maximum );
	}

	[Fact]
	public void TheGovernorHoldsAFreeRevvingEngineAndTheClampStopsADrivenOne()
	{
		// Wheels in the air: the throttle governor backs off once rpm passes its maximum, and the jeep never upshifts without contact.
		var run = Parked( Warthog() );
		run.World = new VehicleTestWorld { Empty = true };
		run.Body.Position += new Vector3( 0f, 0f, 100f );
		run.Hold( Gas, 120 );
		Assert.InRange( run.Log[^1].EngineAngularVelocity, 0.9f * 9.5f, 1.1f * 9.5f );
		Assert.Equal( 1, run.Log[^1].Gear );

		// The wheels driving the engine (downhill) can push it no further than 1.3 x maximum.
		var engine = new HavokVehicleEngine( WarthogEngine, HavokVehicleRules.Halo3 );
		for ( var i = 0; i < 60; i++ )
		{
			engine.LoadTorque = 1e6f;
			engine.Update( 1f, 1, false );
		}
		Assert.Equal( 1, engine.Gear );
		Assert.Equal( 1.3f * 9.5f, engine.AngularVelocity, 4 );

		// Dropping to neutral (immediate from a forward gear) decays rpm by 5% a tick.
		engine.LoadTorque = 0f;
		engine.Update( 0f, HavokVehicleEngine.Neutral, false );
		Assert.Equal( HavokVehicleEngine.Neutral, engine.Gear );
		Assert.Equal( 1.3f * 9.5f * 0.95f, engine.AngularVelocity, 4 );
		engine.Update( 0f, HavokVehicleEngine.Neutral, false );
		Assert.Equal( 1.3f * 9.5f * 0.95f * 0.95f, engine.AngularVelocity, 4 );
	}

	[Fact]
	public void WarthogUpshiftsFiftySevenTicksAfterTheRpmCrossesTheUpshiftScale()
	{
		// Halo 3 doubles the 30 Hz tick counts at 60 Hz.
		var run = Parked( Warthog() ).Hold( Idle, 60 ).Hold( Gas, 600 );
		var first = run.Log.FindIndex( r => r.Gear == 1 && r.UpTicks == 1 );
		var second = run.Log.FindIndex( r => r.Gear == 2 );
		Assert.True( first > 0 );
		Assert.Equal( first + 57, second );
		Assert.All( run.Log.Skip( first ).Take( 55 ), r => Assert.True( r.EngineAngularVelocity / 9.5f > 0.9f ) );
	}

	[Fact]
	public void WarthogBrakesForHalfASecondThenDrivesInReverse()
	{
		var run = Parked( Warthog() ).Hold( Idle, 60 ).Hold( Gas, 300 );
		Assert.True( run.ForwardSpeed > 5f );
		var start = run.Log.Count;
		run.Hold( Reverse, 480 );
		var after = run.Log.Skip( start ).ToList();
		Assert.All( after.Take( 29 ), r => Assert.True( r.Braking ) );
		Assert.False( after[29].Braking );
		Assert.Contains( after, r => r.Gear == 0 );
		Assert.True( run.ForwardSpeed < -1f );
	}

	[Fact]
	public void ParkedDampingStartsAfterTwentyEightTicksAndOnlyBelowTheStopSpeed()
	{
		// round(0.45 x 60) = 27 quiet ticks before the ramp, which then runs on time.
		var run = Parked( Warthog() ).Hold( Idle, 80 );
		Assert.All( run.Log.Take( 27 ), r => Assert.Equal( 0f, r.StopFraction ) );
		Assert.Equal( (28f / 60f - 0.45f) / 0.8f, run.Log[27].StopFraction, 4 );
		Assert.Equal( 1f, run.Log[74].StopFraction );

		var moving = Parked( Warthog() );
		moving.Body.LinearVelocity = new Vector3( 2f, 0f, 0f );
		moving.Hold( Idle, 40 );
		Assert.All( moving.Log.TakeWhile( r => r.Body.LinearVelocity.Length() > 1.75f ), r => Assert.Equal( 0f, r.StopFraction ) );
	}

	[Theory]
	[InlineData( "halo3", true )]
	[InlineData( "halo2", false )]
	public void ParkedDampingCapsAt270And18AndHalo3DampsOnlyYaw( string game, bool yawOnly )
	{
		var d = Warthog( game );
		var physics = new HavokVehiclePhysics( d, HavokVehicleRules.For( game ) );
		var (front, rear) = RestCompression( d );
		var body = new HavokVehicleBodyState
		{
			Position = new Vector3( 0f, 0f, 0.25f - (front + rear) / 2f - 0.19f ),
			LinearVelocity = new Vector3( 0.5f, 0f, 0f ),
			AngularVelocity = new Vector3( 0f, 0f, 0.7f ),
		};
		physics.Begin( body, false );
		Assert.True( physics.Compute( body, VehicleTestWorld.Flat, 1, true ) );

		var free = body;
		physics.Apply( ref free, 0f, Vector3.Zero, Vector3.Zero );
		var damped = body;
		physics.Apply( ref damped, 1f, Vector3.Zero, Vector3.Zero );
		var tick = HavokVehicleRules.For( game ).TickLength;
		// Under 0.5 wu/s needs at most 15 wu/s^2, under the 270 cap: removed in one tick. 0.7 rad/s needs 21 rad/s^2, capped at 18.
		Assert.True( free.LinearVelocity.X > 0.3f );
		Assert.Equal( 0f, damped.LinearVelocity.X, 4 );
		Assert.Equal( 0f, damped.LinearVelocity.Y, 4 );
		Assert.Equal( free.LinearVelocity.Z, damped.LinearVelocity.Z, 5 );
		Assert.True( free.AngularVelocity.Z > 0.6f );
		// The cap applies to the whole angular velocity before Halo 3 keeps only its yaw part.
		var spin = free.AngularVelocity.Length();
		Assert.Equal( -18f * tick * free.AngularVelocity.Z / spin, damped.AngularVelocity.Z - free.AngularVelocity.Z, 4 );

		var rolling = body with { AngularVelocity = new Vector3( 0.7f, 0f, 0f ) };
		var rollFree = rolling;
		physics.Apply( ref rollFree, 0f, Vector3.Zero, Vector3.Zero );
		physics.Apply( ref rolling, 1f, Vector3.Zero, Vector3.Zero );
		var rollSpin = rollFree.AngularVelocity.Length();
		Assert.Equal( yawOnly ? 0f : -18f * tick * rollFree.AngularVelocity.X / rollSpin, rolling.AngularVelocity.X - rollFree.AngularVelocity.X, 4 );
	}

	[Fact]
	public void WarthogHoldsOnAGentleSlopeOnceParked()
	{
		var world = new VehicleTestWorld { Slope = 0.2f };
		var run = Parked( Warthog(), world ).Hold( Idle, 240 );
		Assert.InRange( run.Body.LinearVelocity.Length(), 0f, 0.05f );
		Assert.All( run.Log[^1].WheelCompression, c => Assert.True( c > 0f ) );
	}

	[Fact]
	public void WarthogClimbsASmallStep()
	{
		var world = new VehicleTestWorld { StepX = 3f, StepHeight = 0.1f };
		var run = Parked( Warthog(), world ).Hold( Idle, 30 ).Hold( Gas, 150 );
		Assert.True( run.Body.Position.X > 6f );
		Assert.True( run.Body.Up.Z > 0.9f );
		Assert.InRange( run.Body.Position.Z, 0.05f, 0.3f );
	}

	[Fact]
	public void GhostCruisesAtItsForwardSpeedAndBoostsToPeakPower()
	{
		var run = Hovering( Ghost() ).Hold( Idle, 30 ).Hold( Gas, 180 );
		Assert.InRange( run.Log[^1].Hover, 0.99f, 1f );
		// The 2D velocity target holds 5; the pads' tilted lift adds a little.
		Assert.InRange( run.ForwardSpeed, 4.9f, 5.1f );

		run.Hold( Gas with { Boost = true }, 180 );
		Assert.Equal( 1f, run.Log[^1].BoostFraction, 3 );
		Assert.InRange( run.ForwardSpeed, 8.1f, 8.4f );
	}

	[Fact]
	public void GhostHasNoThrustInTheAir()
	{
		var run = Hovering( Ghost() ).Hold( Idle, 30 ).Hold( Gas, 120 );
		var world = (VehicleTestWorld)run.World;
		world.Empty = true;
		run.Hold( Gas, 12 );
		Assert.Equal( 0f, run.Log[^1].Hover );
		var before = run.HorizontalSpeed;
		run.Hold( Gas, 30 );
		Assert.Equal( before, run.HorizontalSpeed, 3 );

		var dropped = Hovering( Ghost(), new VehicleTestWorld { Empty = true } );
		dropped.Body.Position += new Vector3( 0f, 0f, 50f );
		dropped.Hold( Gas, 30 );
		Assert.InRange( dropped.HorizontalSpeed, 0f, 1e-4f );
	}

	[Fact]
	public void HostCanInterpolateBetweenTheLastTwoTicks()
	{
		var run = Parked( Warthog() ).Hold( Idle, 30 ).Hold( Gas, 30 );
		var sim = run.Simulation;
		Assert.Equal( sim.Current.Tick - 1, sim.Previous.Tick );
		var halfway = HavokVehicleOutputs.Lerp( sim.Previous.WheelDistance, sim.Current.WheelDistance, 0.5f );
		Assert.InRange( halfway, sim.Previous.WheelDistance, sim.Current.WheelDistance );
	}

	[Fact]
	public void ZeroAimLimitsMeanInstantAim()
	{
		var d = Warthog();
		Assert.Equal( 0f, d.AimingVelocityMax );
		Assert.Equal( 0f, d.AimingAccelerationMax );
	}

	[Fact]
	public void RigidlyLinkedPartsMergeIntoOneBody()
	{
		var chassis = new VehicleMassPart( 0, true, 100f, new Vector3( 0f, 0f, 0f ), new Vector3( 10f ), Quaternion.Identity, 0f, 0.5f );
		var bumper = new VehicleMassPart( 1, true, 20f, new Vector3( 1.2f, 0f, 0f ), new Vector3( 1f ), Quaternion.Identity, 0f, 0f );
		var loose = new VehicleMassPart( 2, true, 30f, new Vector3( -1f, 0f, 0f ), new Vector3( 1f ), Quaternion.Identity, 0f, 0f );
		var merged = VehicleMassProperties.Merge( [chassis, bumper, loose], [(0, 1)] ).Value;
		Assert.Equal( 120f, merged.Mass, 4 );
		Assert.Equal( 0.2f, merged.Center.X, 4 );
		Assert.Equal( new[] { 0, 1 }, merged.Parts );
		Assert.Equal( 0.5f, merged.AngularDamping );
	}
}
