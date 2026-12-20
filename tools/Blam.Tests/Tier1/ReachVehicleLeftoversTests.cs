using System.Numerics;
using System.Text.Json;
using Blam.Halo1.Tags;
using Blam.Tests.Support;
using Blam.Vehicles;
using Xunit;

namespace Blam.Tests.Tier1;

// Reach's seat acceleration filter, blend screen easing, space fighter look and EMP (docs/reach/vehicle-sim.md).
public sealed class ReachVehicleLeftoversTests
{
	const float Tick = 1f / 60f;

	// A function blob: type, then output min and max, with no curve data (identity 0-1, constant 0).
	static byte[] Function( byte type, float minimum, float maximum )
	{
		var data = new byte[0x20];
		data[0] = type;
		BitConverter.GetBytes( minimum ).CopyTo( data, 0x4 );
		BitConverter.GetBytes( maximum ).CopyTo( data, 0x8 );
		return data;
	}

	// The ghost's forward spring (limit 1, scale 1, input 5.5, velocity limit 10, spring 0-50) with a constant 0.05 damping.
	static SeatAccelerationDefinition GhostLike()
	{
		var axis = new SeatAccelerationAxis( 1f, 1f, 5.5f, 10f, Function( 0, 0f, 50f ), Function( 1, 0.05f, 0.05f ) );
		return new SeatAccelerationDefinition( axis, axis, null );
	}

	[Fact]
	public void SteadyAccelerationLeansAgainstIt()
	{
		var filter = new SeatAccelerationFilter( GhostLike() );
		var speed = 0f;
		for ( var t = 0; t < 600; t++ )
		{
			speed += 2f * Tick;
			filter.Update( new Vector3( speed, 0f, 0f ), Tick, 60f );
		}
		// The spring holds where 50 x balances 5.5 times 2 wu/s^2: 0.22 back.
		Assert.InRange( filter.Output.X, -0.23f, -0.21f );
		Assert.Equal( 0f, filter.Output.Y );
		Assert.Equal( 0f, filter.Output.Z );
		Assert.InRange( MathF.Abs( SeatAccelerationFilter.Yaw( filter.Output ) ), MathF.PI - 0.001f, MathF.PI );
		Assert.InRange( SeatAccelerationFilter.Magnitude( filter.Output ), 0.21f, 0.23f );
		for ( var t = 0; t < 600; t++ ) filter.Update( new Vector3( speed, 0f, 0f ), Tick, 60f );
		Assert.InRange( SeatAccelerationFilter.Magnitude( filter.Output ), 0f, 0.002f );
	}

	[Fact]
	public void FirstUpdateDoesNotKick()
	{
		var filter = new SeatAccelerationFilter( GhostLike() );
		filter.Update( new Vector3( 30f, 5f, 0f ), Tick, 60f );
		Assert.Equal( Vector3.Zero, filter.Output );
		Assert.Equal( 0f, SeatAccelerationFilter.Magnitude( new Vector3( 0.0005f, 0f, 0f ) ) );
	}

	[Fact]
	public void ScreensEaseAtTheirRate()
	{
		// The Falcon's 0.05: a twentieth of the way each 60 Hz tick, the same over a 30 Hz frame as over two ticks.
		var share = BlendScreenEasing.Share( 0.05f, Tick, 60f );
		Assert.Equal( 0.05f, share, 5 );
		Assert.Equal( 0.05f, BlendScreenEasing.Step( 0f, 1f, share, false ), 5 );
		Assert.Equal( 1f - 0.95f * 0.95f, BlendScreenEasing.Share( 0.05f, 2f * Tick, 60f ), 5 );
		// No rate, or a full one, snaps.
		Assert.Equal( 1f, BlendScreenEasing.Share( 0f, Tick, 60f ) );
		Assert.Equal( 1f, BlendScreenEasing.Share( 1f, Tick, 60f ) );
		Assert.Equal( 0.7f, BlendScreenEasing.Step( 0.69995f, 0.7f, 0.05f, false ) );
		// A spherical mesh's yaw goes the short way through pi.
		var wrapped = BlendScreenEasing.Step( 3f, -3f, 0.5f, true );
		Assert.True( MathF.Abs( wrapped ) > 3f, $"wrapped {wrapped}" );
	}

	// The Sabre's look parameters (forge_halo).
	static readonly SpaceFighterLookParams Sabre = new( 2.0944f, 1.5708f, 2.35619f, 0.35f, 0.01f, 1.5708f, 3.14159f, 0.785398f, 0.610865f, 1.5f, 2f );

	[Fact]
	public void RollButtonRollsAndPauseLevels()
	{
		var look = new SpaceFighterLook();
		look.Reset( 1f, 0.2f );
		// The roll button with the stick left rolls left, accelerating at 90 degrees/s^2 toward 120 degrees/s.
		for ( var t = 0; t < 60; t++ ) look.Step( Sabre, 0f, 0f, true, 1f, Tick );
		Assert.InRange( look.RollVelocity, -1.5708f - 0.02f, -1.5708f + 0.02f );
		Assert.InRange( look.Roll, -0.82f, -0.75f );
		// Released, the look levels after the 0.01 s pause.
		for ( var t = 0; t < 600; t++ ) look.Step( Sabre, 0f, 0f, false, 0f, Tick );
		Assert.True( look.Leveling );
		Assert.InRange( look.Roll, -0.02f, 0.02f );
		Assert.InRange( look.Pitch, 0.19f, 0.21f );
	}

	[Fact]
	public void TurningWhilePitchedRollsTheLook()
	{
		var look = new SpaceFighterLook();
		look.Reset( 0f, 1f );
		look.Step( Sabre, 0.1f, 0f, false, 0f, Tick );
		// The turn is about the look's own up, which leans back while pitched up.
		Assert.True( MathF.Abs( look.Roll ) > 0.01f, $"roll {look.Roll}" );
		Assert.True( look.Yaw > 0.1f, $"yaw {look.Yaw}" );
		// Level, a turn stays a plain yaw.
		look.Reset( 0f, 0f );
		look.Step( Sabre, 0.1f, 0f, false, 0f, Tick );
		Assert.Equal( 0.1f, look.Yaw, 4 );
		Assert.Equal( 0f, look.Roll, 4 );
	}

	// The Halo 3 banshee fixture under Reach's rules, with a two second EMP time and a left-stick trick.
	static HavokVehicleDefinition EmpBanshee()
	{
		var node = JsonSerializer.SerializeToNode( VehicleFixtures.Halo3( "banshee" ), VehicleFixtures.Options )!.AsObject();
		node["Game"] = HavokVehicleRules.Reach.Game;
		node["IsReach"] = true;
		node["EmpDisabledTime"] = 2f;
		var movement = Enumerable.Repeat( new AnimationFrameInfo( new Vector3( 1f, 0f, 0f ), Vector3.Zero ), 30 ).ToArray();
		var trick = new HavokTrickDefinition( "trick_left", 0, 0, 0, 0f, 0f, 0.5f ) { Movement = movement };
		node["Tricks"] = JsonSerializer.SerializeToNode( new[] { trick }, VehicleFixtures.Options );
		return VehicleFixtures.Deserialize( node.ToJsonString( VehicleFixtures.Options ) );
	}

	[Fact]
	public void EmpCutsPowerAndBlocksTricks()
	{
		var definition = EmpBanshee();
		var world = new FlatGround( 0f );
		var sim = new HavokVehicleSimulation( definition );
		var body = new HavokVehicleBodyState { Position = new Vector3( 0f, 0f, 200f ), Rotation = Quaternion.Identity };
		var drive = new HavokVehicleControls { HasDriver = true, LocalDriver = true, DesiredFacing = Vector3.UnitX };
		var trick = drive with { Trick = true, Throttle = new Vector2( 0f, 1f ) };
		void Run( int ticks, in HavokVehicleControls controls )
		{
			for ( var t = 0; t < ticks; t++ )
			{
				sim.Tick( ref body, world, controls );
				HavokVehicleBodyState.Advance( ref body, definition, sim.TickLength );
			}
		}
		Run( 240, drive );
		Assert.Equal( 1f, sim.SeatPower, 3 );

		Assert.True( sim.ApplyEmp() );
		Assert.Equal( 0f, sim.SeatPower );
		Assert.Equal( 120, sim.EmpTicks );
		Run( 60, trick );
		Assert.Equal( 0f, sim.SeatPower );
		Assert.Equal( -1, sim.AnimatedTrick );

		// Once the two seconds pass the seat powers up again and the trick starts.
		Run( 60, drive );
		Assert.Equal( 0, sim.EmpTicks );
		Run( 1, trick );
		Assert.Equal( 0, sim.AnimatedTrick );
		Assert.True( sim.SeatPower > 0f );
	}

	[Fact]
	public void EmpMidTrickKeepsVelocityAndSinks()
	{
		var definition = EmpBanshee();
		var world = new FlatGround( 0f );
		var sim = new HavokVehicleSimulation( definition );
		var body = new HavokVehicleBodyState { Position = new Vector3( 0f, 0f, 200f ), Rotation = Quaternion.Identity };
		var trick = new HavokVehicleControls { HasDriver = true, LocalDriver = true, DesiredFacing = Vector3.UnitX, Trick = true, Throttle = new Vector2( 0f, 1f ) };
		for ( var t = 0; t < 120; t++ ) sim.Tick( ref body, world, trick with { Trick = false } );
		sim.Tick( ref body, world, trick );
		Assert.Equal( 0, sim.AnimatedTrick );
		sim.ApplyEmp();
		body.LinearVelocity = new Vector3( 10f, 0f, 1f );
		sim.Tick( ref body, world, trick );
		Assert.Equal( 10f, body.LinearVelocity.X, 1 );
		// Climb loses 0.2 wu/s, then gravity takes its tick.
		Assert.True( body.LinearVelocity.Z < 0.8f + 1e-4f, $"vz {body.LinearVelocity.Z}" );
	}
}
