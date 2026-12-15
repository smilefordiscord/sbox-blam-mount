using System.Globalization;
using System.Numerics;
using Blam.Vehicles;

namespace Blam.Tests.Support;

// The s&box host as the mount runs it: a rigid body stepped at a fixed rate with no gravity or damping of its own, Halo's ticks applied through HavokVehicleStepper.
public sealed class VehicleHostRunner
{
	// Sandbox's physics world SubSteps (its Physics.config).
	public const int WorldSubSteps = 4;

	readonly HavokVehicleDefinition definition;
	readonly IReadOnlyList<HavokVehicleControls> script;
	int ticks;

	public VehicleHostRunner( HavokVehicleDefinition definition, IVehiclePhysicsWorld world, HavokVehicleBodyState body, double stepRate, IReadOnlyList<HavokVehicleControls> script )
		: this( new HavokVehicleSimulation( definition ), world, body, stepRate, script ) { }

	public VehicleHostRunner( HavokVehicleSimulation simulation, IVehiclePhysicsWorld world, HavokVehicleBodyState body, double stepRate, IReadOnlyList<HavokVehicleControls> script )
	{
		definition = simulation.Definition;
		this.script = script;
		World = world;
		Body = body;
		StepLength = 1.0 / stepRate;
		Stepper = new HavokVehicleStepper( simulation );
		inertia = new VehicleInertia( definition.InertiaDiagonal, definition.InertiaRotation );
	}

	readonly VehicleInertia inertia;

	public HavokVehicleStepper Stepper { get; }
	public HavokVehicleSimulation Simulation => Stepper.Simulation;
	public IVehiclePhysicsWorld World { get; }
	public HavokVehicleBodyState Body;
	public double StepLength { get; }
	public double Time { get; private set; }
	public List<HavokVehicleBodyState> TickBodies { get; } = [];
	public List<VehicleReaction> AppliedReactions { get; } = [];
	public int TicksRun() => ticks;

	// Runs fixed steps until every scripted tick has run.
	public VehicleHostRunner RunScript()
	{
		while ( ticks < script.Count ) Step();
		return this;
	}

	public void Step( double? length = null )
	{
		var h = length ?? StepLength;
		var substeps = EngineRotation.Substeps( h, WorldSubSteps );
		Stepper.Step( Body, Time, h, World, NextControls, substeps );
		TickBodies.AddRange( Stepper.TickBodies );
		AppliedReactions.AddRange( Stepper.Reactions );
		Body.LinearVelocity += Stepper.LinearChange;
		Body.AngularVelocity = Stepper.AngularVelocity;
		Integrate( ref Body, definition, inertia, (float)h, substeps );
		Time += h;
	}

	HavokVehicleControls NextControls() => script[Math.Min( ticks++, script.Count - 1 )];

	// The engine's step of a body with no forces: the centre of mass moves at its velocity, the rotation as EngineRotation measured it (gyroscopic term included).
	static void Integrate( ref HavokVehicleBodyState body, HavokVehicleDefinition definition, in VehicleInertia inertia, float h, int substeps )
	{
		var center = body.CenterOfMass( definition ) + body.LinearVelocity * h;
		EngineRotation.Step( ref body.Rotation, ref body.AngularVelocity, inertia, h, substeps );
		body.Position = center - Vector3.Transform( definition.CenterOfMass, body.Rotation );
	}

	public static List<HavokVehicleControls> Script( params (HavokVehicleControls Controls, int Ticks)[] parts )
	{
		var script = new List<HavokVehicleControls>();
		foreach ( var (controls, count) in parts )
			for ( var i = 0; i < count; i++ ) script.Add( controls );
		return script;
	}
}

// Recorded vehicle telemetry as CSV with named columns, one row per tick: the held controls and the body after the tick.
public static class VehicleTelemetryCsv
{
	static readonly string[] Header = ["tick", "throttle_forward", "throttle_left", "vertical", "facing_x", "facing_y", "facing_z", "jump", "crouch", "trick", "boost", "ebrake", "brake",
		"pos_x", "pos_y", "pos_z", "rot_x", "rot_y", "rot_z", "rot_w", "vel_x", "vel_y", "vel_z", "ang_x", "ang_y", "ang_z"];

	public readonly record struct Row( int Tick, HavokVehicleControls Controls, HavokVehicleBodyState Body );

	public static string Write( IEnumerable<Row> rows )
	{
		var lines = new List<string> { string.Join( ',', Header ) };
		static string F( float value ) => value.ToString( "R", CultureInfo.InvariantCulture );
		static string B( bool value ) => value ? "1" : "0";
		foreach ( var (tick, c, b) in rows )
		{
			lines.Add( string.Join( ',', tick.ToString( CultureInfo.InvariantCulture ), F( c.Throttle.X ), F( c.Throttle.Y ), F( c.Vertical ), F( c.DesiredFacing.X ), F( c.DesiredFacing.Y ), F( c.DesiredFacing.Z ),
				B( c.Jump ), B( c.Crouch ), B( c.Trick ), B( c.Boost ), B( c.EBrake ), B( c.Brake ),
				F( b.Position.X ), F( b.Position.Y ), F( b.Position.Z ), F( b.Rotation.X ), F( b.Rotation.Y ), F( b.Rotation.Z ), F( b.Rotation.W ),
				F( b.LinearVelocity.X ), F( b.LinearVelocity.Y ), F( b.LinearVelocity.Z ), F( b.AngularVelocity.X ), F( b.AngularVelocity.Y ), F( b.AngularVelocity.Z ) ) );
		}
		return string.Join( '\n', lines );
	}

	public static List<Row> Read( string text )
	{
		var lines = text.Split( '\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries );
		var columns = lines[0].Split( ',' ).Select( ( name, i ) => (name.Trim().ToLowerInvariant(), i) ).ToDictionary( c => c.Item1, c => c.i );
		var rows = new List<Row>();
		foreach ( var line in lines.Skip( 1 ) )
		{
			var cells = line.Split( ',' );
			float F( string name ) => columns.TryGetValue( name, out var i ) && i < cells.Length
				? float.Parse( cells[i], CultureInfo.InvariantCulture ) : 0f;
			bool B( string name ) => F( name ) != 0f;
			var controls = VehicleScriptRunner.Driver with
			{
				Throttle = new Vector2( F( "throttle_forward" ), F( "throttle_left" ) ), Vertical = F( "vertical" ),
				DesiredFacing = columns.ContainsKey( "facing_x" ) ? new Vector3( F( "facing_x" ), F( "facing_y" ), F( "facing_z" ) ) : Vector3.UnitX,
				Jump = B( "jump" ), Crouch = B( "crouch" ), Trick = B( "trick" ), Boost = B( "boost" ), EBrake = B( "ebrake" ), Brake = B( "brake" ),
			};
			var body = new HavokVehicleBodyState
			{
				Position = new Vector3( F( "pos_x" ), F( "pos_y" ), F( "pos_z" ) ),
				Rotation = columns.ContainsKey( "rot_w" ) ? new Quaternion( F( "rot_x" ), F( "rot_y" ), F( "rot_z" ), F( "rot_w" ) ) : Quaternion.Identity,
				LinearVelocity = new Vector3( F( "vel_x" ), F( "vel_y" ), F( "vel_z" ) ),
				AngularVelocity = new Vector3( F( "ang_x" ), F( "ang_y" ), F( "ang_z" ) ),
			};
			rows.Add( new Row( (int)F( "tick" ), controls, body ) );
		}
		return rows;
	}

	public readonly record struct Comparison( int Ticks, float MaxPositionError, float MaxSpeedError, int WorstTick );

	// Replays the rows' controls from the first row's body and compares every later tick's body with the recording.
	public static Comparison Replay( HavokVehicleDefinition definition, IVehiclePhysicsWorld world, IReadOnlyList<Row> rows, HavokVehicleBodyState start )
	{
		var runner = new VehicleScriptRunner( definition, world, start );
		var worstPosition = 0f;
		var worstSpeed = 0f;
		var worstTick = -1;
		foreach ( var row in rows )
		{
			runner.Step( row.Controls );
			var position = Vector3.Distance( runner.Body.Position, row.Body.Position );
			var speed = Vector3.Distance( runner.Body.LinearVelocity, row.Body.LinearVelocity );
			if ( position > worstPosition ) worstTick = row.Tick;
			worstPosition = MathF.Max( worstPosition, position );
			worstSpeed = MathF.Max( worstSpeed, speed );
		}
		return new Comparison( rows.Count, worstPosition, worstSpeed, worstTick );
	}
}
