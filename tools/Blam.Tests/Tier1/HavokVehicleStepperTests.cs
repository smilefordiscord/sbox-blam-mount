using System.Numerics;
using Blam.Tests.Support;
using Blam.Vehicles;
using Xunit;
using Xunit.Abstractions;
using static Blam.Tests.Tier1.HavokVehiclePhysicsTests;

namespace Blam.Tests.Tier1;

// The host's fixed step carrying Halo's ticks: the body must follow the pure tick-then-advance path at any step rate.
public sealed class HavokVehicleStepperTests( ITestOutputHelper output )
{
	static readonly float T = HavokVehicleRules.Halo3.TickLength;

	// Full throttle while the driver looks 45 degrees left: Halo 3 steers toward the view.
	static readonly HavokVehicleControls GasLeft = Gas with { DesiredFacing = Vector3.Normalize( new Vector3( 1f, 1f, 0f ) ) };

	static List<HavokVehicleControls> WarthogScript => VehicleHostRunner.Script( (Idle, 30), (Gas, 60), (GasLeft, 60), (Idle, 30), (Reverse, 45) );

	static List<HavokVehicleControls> GhostScript => VehicleHostRunner.Script( (Idle, 30), (Gas, 60), (GasLeft, 60), (Gas with { Boost = true }, 60) );

	// The body as each tick of a pure 30 Hz run saw it.
	static List<HavokVehicleBodyState> Reference( VehicleScriptRunner run, IReadOnlyList<HavokVehicleControls> script )
	{
		var bodies = new List<HavokVehicleBodyState>();
		foreach ( var controls in script )
		{
			bodies.Add( run.Body );
			run.Step( controls );
		}
		return bodies;
	}

	static float Angle( Quaternion a, Quaternion b )
	{
		var d = a * Quaternion.Conjugate( b );
		return 2f * MathF.Asin( Math.Clamp( new Vector3( d.X, d.Y, d.Z ).Length(), 0f, 1f ) );
	}

	[Fact]
	public void AFallingBodyIsOnHalosPathAtEveryStepBoundary()
	{
		var start = new HavokVehicleBodyState { Position = new Vector3( 0f, 0f, 20f ) };
		var halo = new VehicleScriptRunner( Ghost(), new VehicleTestWorld { Empty = true }, start );
		var ticks = 40;
		var before = Reference( halo, Enumerable.Repeat( default( HavokVehicleControls ), ticks ).ToList() );
		var after = halo.Log.Select( r => r.Body ).ToList();

		var host = new VehicleHostRunner( Ghost(), new VehicleTestWorld { Empty = true }, start, 50, Enumerable.Repeat( default( HavokVehicleControls ), ticks ).ToList() );
		var worst = 0f;
		while ( host.Time < (ticks - 1) * T )
		{
			host.Step();
			var k = (int)Math.Floor( host.Time / T + 1e-9 );
			// Between ticks Halo moves at the velocity the last tick left.
			var expected = before[k].Position + after[k].LinearVelocity * (float)(host.Time - k * T);
			worst = MathF.Max( worst, Vector3.Distance( host.Body.Position, expected ) );
		}
		output.WriteLine( $"worst {worst:E2} wu" );
		Assert.InRange( worst, 0f, 1e-4f );
	}

	[Theory]
	[InlineData( "warthog" )]
	[InlineData( "ghost" )]
	public void TheSameScriptGivesTheSameTrajectoryAtAnyStepRate( string vehicle )
	{
		var warthog = vehicle == "warthog";
		var script = warthog ? WarthogScript : GhostScript;
		HavokVehicleDefinition Definition() => warthog ? Warthog() : Ghost();
		VehicleScriptRunner Start() => warthog ? Parked( Definition() ) : Hovering( Definition() );
		var reference = Reference( Start(), script );
		var start = Start().Body;

		foreach ( var rate in new[] { 30.0, 50.0, 60.0, 144.0 } )
		{
			var host = new VehicleHostRunner( Definition(), VehicleTestWorld.Flat, start, rate, script ).RunScript();
			// The last step may run one tick past the script.
			Assert.InRange( host.TickBodies.Count, script.Count, script.Count + 1 );
			var position = 0f;
			var angle = 0f;
			var speed = 0f;
			for ( var k = 0; k < script.Count; k++ )
			{
				position = MathF.Max( position, Vector3.Distance( host.TickBodies[k].Position, reference[k].Position ) );
				angle = MathF.Max( angle, Angle( host.TickBodies[k].Rotation, reference[k].Rotation ) );
				speed = MathF.Max( speed, Vector3.Distance( host.TickBodies[k].LinearVelocity, reference[k].LinearVelocity ) );
			}
			output.WriteLine( $"{vehicle} {rate} Hz over {script.Count} ticks ({reference[^1].Position.X:F2}, {reference[^1].Position.Y:F2}) wu: position {position:E2} wu, rotation {angle:E2} rad, velocity {speed:E2} wu/s" );
			// Tolerance 0.001 wu (3 mm) and 0.001 rad at every tick: what's left is float rounding and the engine's per-substep quaternion step.
			Assert.InRange( position, 0f, 0.001f );
			Assert.InRange( angle, 0f, 0.001f );
		}
	}

	// Recorded Halo 3 turns replayed through the host at engine rates other than Halo's, with the engine's gyroscopic rotation step: every tick must see the body the game's own tick-then-advance gives.
	[Theory]
	[InlineData( "hornet", "turn90" )]
	[InlineData( "chopper", "turn45" )]
	[InlineData( "ghost", "turn20" )]
	[InlineData( "banshee", "turn90" )]
	public void RecordedTurnsFollowTheGamesTicksAtAnyStepRate( string vehicle, string manoeuvre )
	{
		var definition = VehicleFixtures.Halo3( vehicle );
		var trace = VehicleTrace.Load( Path.Combine( VehicleFixtures.Directory, "traces", $"halo3_{vehicle}_{manoeuvre}.csv" ) );
		var ground = FlatGround.SandboxAt( trace[0, "pos_x"] );
		var pure = new VehicleTraceReplay( definition, trace, ground ) { HullContact = false }.Run( 0, trace.Count, 150 );
		var reference = pure.Samples.Select( s => s.Sample.Body ).ToList();

		foreach ( var rate in new[] { 30.0, 50.0, 60.0, 144.0 } )
		{
			var host = new VehicleTraceReplay( definition, trace, ground ) { HullContact = false }.RunHost( 0, trace.Count, 150, rate );
			var count = Math.Min( reference.Count, host.TickBodies.Count - 1 );
			var position = 0f;
			var angle = 0f;
			var spin = 0f;
			// Tick k+1 sees what tick k plus Halo's advance left.
			for ( var k = 0; k < count; k++ )
			{
				var seen = host.TickBodies[k + 1];
				position = MathF.Max( position, Vector3.Distance( seen.Position, reference[k].Position ) );
				angle = MathF.Max( angle, Angle( seen.Rotation, reference[k].Rotation ) );
				spin = MathF.Max( spin, Vector3.Distance( seen.AngularVelocity, reference[k].AngularVelocity ) );
			}
			var turned = Turned( host.TickBodies.Skip( 1 ).Take( count ) ) / Turned( reference.Take( count ) );
			output.WriteLine( $"{vehicle} {manoeuvre} {rate} Hz over {count} ticks: position {position:E2} wu, rotation {angle * 180 / MathF.PI:F4} deg, angular velocity {spin * 180 / MathF.PI:F3} deg/s, yaw turned {turned:F4} of the game's" );
			// Within 0.002 wu, 0.05 degrees and 0.5 deg/s at every tick: float rounding and the engine's substep quaternion step against Halo's axis-angle advance.
			Assert.InRange( position, 0f, 0.002f );
			Assert.InRange( angle, 0f, 0.05f * MathF.PI / 180f );
			Assert.InRange( spin, 0f, 0.5f * MathF.PI / 180f );
		}
	}

	static float Yaw( in HavokVehicleBodyState body ) => MathF.Atan2( body.Forward.Y, body.Forward.X );

	// Total yaw turned over a run of bodies, unwrapped.
	static float Turned( IEnumerable<HavokVehicleBodyState> bodies )
	{
		var total = 0f;
		float? last = null;
		foreach ( var body in bodies )
		{
			var yaw = Yaw( body );
			if ( last is { } before ) total += MathF.IEEERemainder( yaw - before, 2f * MathF.PI );
			last = yaw;
		}
		return total;
	}

	[Fact]
	public void ReactionsOnTheGroundAddUpToWhatTheTicksPushed()
	{
		var world = new VehicleTestWorld { Body = "ground" };
		var start = Parked( Warthog() ).Body;
		var host = new VehicleHostRunner( Warthog(), world, start, 100, VehicleHostRunner.Script( (Idle, 30), (Gas, 30) ) );
		var pushed = Vector3.Zero;
		while ( host.TicksRun() < 60 )
		{
			host.Step();
			if ( host.Stepper.TicksThisStep > 0 )
				foreach ( var reaction in host.Simulation.Reactions ) pushed += reaction.Impulse;
		}
		// A step too short for a tick hands over what the last tick carried.
		host.Step( 1e-6 );
		var applied = host.AppliedReactions.Aggregate( Vector3.Zero, ( sum, r ) => sum + r.Impulse );
		Assert.True( pushed.Z < 0f, "the wheels push the ground down" );
		Assert.InRange( Vector3.Distance( applied, pushed ), 0f, pushed.Length() * 1e-4f );
		Assert.All( host.AppliedReactions, r => Assert.Equal( "ground", r.Body ) );
	}

	[Fact]
	public void DrawingSamplesBetweenTheLastTwoTicksAtTheirOwnTimes()
	{
		var host = new VehicleHostRunner( Warthog(), VehicleTestWorld.Flat, Parked( Warthog() ).Body, 60, VehicleHostRunner.Script( (Gas, 10) ) );
		host.Step();
		Assert.Equal( 1f, host.Stepper.Fraction( host.Time ) );
		host.Step();
		host.Step();
		var stepper = host.Stepper;
		Assert.Equal( T, stepper.CurrentTickTime - stepper.PreviousTickTime, 6 );
		Assert.Equal( 0f, stepper.Fraction( stepper.PreviousTickTime ), 5 );
		Assert.Equal( 1f, stepper.Fraction( stepper.CurrentTickTime ), 5 );
		Assert.Equal( 1.5f, stepper.Fraction( stepper.CurrentTickTime + T / 2 ), 5 );
		Assert.Equal( 2f, stepper.Fraction( stepper.CurrentTickTime + 5 * T ), 5 );
	}

	[Fact]
	public void TelemetryCsvReplaysItsOwnRecording()
	{
		var run = Parked( Warthog() );
		var start = run.Body;
		var rows = new List<VehicleTelemetryCsv.Row>();
		foreach ( var controls in WarthogScript )
		{
			var record = run.Step( controls );
			rows.Add( new VehicleTelemetryCsv.Row( record.Tick, controls, record.Body ) );
		}
		var read = VehicleTelemetryCsv.Read( VehicleTelemetryCsv.Write( rows ) );
		Assert.Equal( rows.Count, read.Count );
		var result = VehicleTelemetryCsv.Replay( Warthog(), VehicleTestWorld.Flat, read, start );
		Assert.Equal( 0f, result.MaxPositionError );
		Assert.Equal( 0f, result.MaxSpeedError );
	}
}
