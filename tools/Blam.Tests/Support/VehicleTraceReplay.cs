using System.Globalization;
using System.Numerics;
using System.Text;
using Blam.Vehicles;

namespace Blam.Tests.Support;

// One vehtel recording (scratch/mcchost/vehtel.py): a row per game tick with the inputs the vehicle received and its state after the tick.
public sealed class VehicleTrace
{
	readonly Dictionary<string, int> columns;
	readonly string[][] rows;

	VehicleTrace( string name, Dictionary<string, int> columns, string[][] rows )
	{
		Name = name;
		this.columns = columns;
		this.rows = rows;
	}

	public string Name { get; }
	public int Count => rows.Length;
	public IEnumerable<string> Columns => columns.Keys;

	public static VehicleTrace Load( string path ) => Parse( Path.GetFileNameWithoutExtension( path ), File.ReadAllText( path ) );

	public static VehicleTrace Parse( string name, string text )
	{
		var lines = text.Split( '\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries );
		var header = lines[0].Split( ',' );
		var columns = new Dictionary<string, int>();
		for ( var i = 0; i < header.Length; i++ ) columns[header[i]] = i;
		return new VehicleTrace( name, columns, lines.Skip( 1 ).Select( l => l.Split( ',' ) ).ToArray() );
	}

	public bool Has( string column ) => columns.ContainsKey( column );

	// Leaves the recorded unit aiming vector out of the inputs, so the sim clips the aim to the vehicle's aiming screen itself.
	public bool WithoutAimingVector { get; set; }

	// Halo 2 recordings carry the vehicle's own not-firmly-grounded mask (+0x3D6) where Halo 3's have grounded_mask.
	public bool IsHalo2 => Has( "ungrounded_mask" );
	public string MaskColumn => IsHalo2 ? "ungrounded_mask" : "grounded_mask";

	public string Text( int row, string column ) => columns.TryGetValue( column, out var i ) && i < rows[row].Length ? rows[row][i] : "";

	// NaN when the column is missing or blank (the physics capture is blank on ticks the vehicle slept).
	public float this[int row, string column] => float.TryParse( Text( row, column ), NumberStyles.Float, CultureInfo.InvariantCulture, out var v ) ? v : float.NaN;

	public bool Fresh( int row ) => this[row, "phys_fresh"] == 1f;

	// Exactly zero velocity is a sleeping body or a stale read (ghost/boost tick 33 is fresh yet zero mid-launch), never the integrator's velocity.
	public bool Moving( int row ) => this[row, "vel_x"] != 0f || this[row, "vel_y"] != 0f || this[row, "vel_z"] != 0f || this[row, "angvel_z"] != 0f;

	public HavokVehicleBodyState Body( int row )
	{
		var forward = new Vector3( this[row, "fwd_x"], this[row, "fwd_y"], this[row, "fwd_z"] );
		var up = new Vector3( this[row, "up_x"], this[row, "up_y"], this[row, "up_z"] );
		return new HavokVehicleBodyState
		{
			Position = new Vector3( this[row, "pos_x"], this[row, "pos_y"], this[row, "pos_z"] ),
			Rotation = Frame( forward, up ),
			LinearVelocity = new Vector3( this[row, "vel_x"], this[row, "vel_y"], this[row, "vel_z"] ),
			AngularVelocity = new Vector3( this[row, "angvel_x"], this[row, "angvel_y"], this[row, "angvel_z"] ),
		};
	}

	public static Quaternion Frame( Vector3 forward, Vector3 up )
	{
		forward = Vector3.Normalize( forward );
		var left = Vector3.Normalize( Vector3.Cross( up, forward ) );
		up = Vector3.Cross( forward, left );
		var basis = new Matrix4x4( forward.X, forward.Y, forward.Z, 0f, left.X, left.Y, left.Z, 0f, up.X, up.Y, up.Z, 0f, 0f, 0f, 0f, 1f );
		return Quaternion.Normalize( Quaternion.CreateFromRotationMatrix( basis ) );
	}

	// The inputs as the vehicle received them: the unit's throttle (stick in the facing frame), its aim, and the held buttons.
	public HavokVehicleControls Controls( int row )
	{
		// Halo 2 steers by the driver's look; the vehicle's own aim follows its gunner (the Spectre's stays on the hull).
		var yaw = this[row, IsHalo2 ? "aim_yaw_deg" : "unit_aim_yaw_deg"] * MathF.PI / 180f;
		var pitch = this[row, "aim_pitch_deg"] * MathF.PI / 180f;
		var buttons = Text( row, "in_buttons" ).Split( '+', StringSplitOptions.RemoveEmptyEntries );
		var lt = this[row, "in_lt"];
		// A row records the seat after its tick: the driver who got out during it was still in for its vehicle update.
		var driver = this[Math.Max( row - 1, 0 ), "driver_in"] == 1f;
		// vehtel's Halo 2 pad map: LT vehicle function 1 (boost, e-brake), LB function 2 (brake), D-pad down function 3 (trick), X control bit 1.
		if ( IsHalo2 )
			return new HavokVehicleControls
			{
				HasDriver = driver,
				LocalDriver = true,
				Throttle = new Vector2( this[row, "unit_throttle_x"], this[row, "unit_throttle_y"] ),
				Vertical = Zero( this[row, "unit_throttle_z"] ),
				// The vehicle unit's facing (+0x15C) is the driver's look as the unit control delivers it, a few 2^-14 turns off the raw look.
				DesiredFacing = Has( "unit_facing_x" ) ? Vector3.Normalize( new Vector3( this[row, "unit_facing_x"], this[row, "unit_facing_y"], this[row, "unit_facing_z"] ) )
					: new Vector3( MathF.Cos( pitch ) * MathF.Cos( yaw ), MathF.Cos( pitch ) * MathF.Sin( yaw ), MathF.Sin( pitch ) ),
				Boost = lt > 0f,
				EBrake = lt > 0f,
				Brake = buttons.Contains( "lb" ),
				Trick = buttons.Contains( "down" ),
				Jump = buttons.Contains( "x" ),
			};
		return new HavokVehicleControls
		{
			HasDriver = driver,
			LocalDriver = true,
			Throttle = new Vector2( this[row, "unit_throttle_x"], this[row, "unit_throttle_y"] ),
			Vertical = Zero( this[row, "unit_throttle_z"] ),
			DesiredFacing = Has( "unit_aim_x" ) ? Vector3.Normalize( new Vector3( this[row, "unit_aim_x"], this[row, "unit_aim_y"], this[row, "unit_aim_z"] ) )
				: new Vector3( MathF.Cos( pitch ) * MathF.Cos( yaw ), MathF.Cos( pitch ) * MathF.Sin( yaw ), MathF.Sin( pitch ) ),
			AimingVector = Has( "unit_v1ac_x" ) && !WithoutAimingVector ? new Vector3( this[row, "unit_v1ac_x"], this[row, "unit_v1ac_y"], this[row, "unit_v1ac_z"] ) : default,
			Boost = lt > 0f,
			Trick = buttons.Contains( "x" ),
			// MCC's trick button also raises the jump control bit: holding X sets vehicle flags 0x400 and 0x8.
			Jump = buttons.Contains( "a" ) || buttons.Contains( "x" ),
		};
	}

	static float Zero( float value ) => float.IsNaN( value ) ? 0f : value;
}

// The analytic plane the recordings were made on. Rays hit the triangles; Havok's closest-point query sees them grown by the landscape's convex radius.
public sealed class FlatGround( float height, float convexRadius = FlatGround.Halo3ConvexRadius ) : IVehiclePhysicsWorld
{
	// Halo 3's landscape radius is 0.05 m; Halo 2's friction-point contacts sit 0.0100 wu above the BSP (every H2 recording).
	public const float Halo3ConvexRadius = 0.05f / 3.048f;
	public const float Halo2ConvexRadius = 0.01f;

	// Sandbox's outer plain as Havok's rays see it (the friction-point contacts sit one convex radius higher): the runway end (x -160) and the pad (x 131).
	public static float SandboxPlainAt( float x ) => x < 0f ? -12.7415f : -12.7425f;

	// Gemini's hull floor (structure BSP z -606.8255), where every Halo 2 recording was made.
	public const float GeminiFloor = -606.8255f;

	// The plane under a recording, from the game it was made in.
	public static FlatGround For( VehicleTrace trace ) =>
		trace.IsHalo2 ? new FlatGround( GeminiFloor, Halo2ConvexRadius ) : SandboxAt( trace[0, "pos_x"] );

	public float Height { get; } = height;
	public float ConvexRadius { get; } = convexRadius;

	public VehicleTraceHit Raycast( Vector3 start, Vector3 end )
	{
		if ( start.Z < Height || end.Z > Height || start.Z == end.Z ) return default;
		var t = (start.Z - Height) / (start.Z - end.Z);
		var normal = Vector3.UnitZ;
		// The ridge's faces sit on the plain; the first one the ray crosses wins.
		for ( var i = 0; i + 1 < Ridge.Length; i++ )
		{
			var a = new Vector2( Ridge[i].X, Height + Ridge[i].Z );
			var b = new Vector2( Ridge[i + 1].X, Height + Ridge[i + 1].Z );
			var face = b - a;
			var n = Vector2.Normalize( new Vector2( -face.Y, face.X ) );
			var s0 = Vector2.Dot( new Vector2( start.X, start.Z ) - a, n );
			var s1 = Vector2.Dot( new Vector2( end.X, end.Z ) - a, n );
			if ( s0 < 0f || s1 >= 0f ) continue;
			var u = s0 / (s0 - s1);
			var x = start.X + (end.X - start.X) * u;
			if ( u >= t || x < a.X || x > b.X ) continue;
			t = u;
			normal = new Vector3( n.X, 0f, n.Y );
		}
		var at = Vector3.Lerp( start, end, t );
		return new VehicleTraceHit( true, t, t * Vector3.Distance( start, end ), at, normal, Vector3.Zero, false );
	}

	public VehicleTraceHit ClosestPoint( Vector3 center, float radius, float minimumNormalZ )
	{
		var surface = Height + ConvexRadius;
		var distance = center.Z - surface;
		var normal = Vector3.UnitZ;
		var at = center with { Z = surface };
		// A ridge's faces and kinks, in x-z; the closest one wins.
		for ( var i = 0; i + 1 < Ridge.Length; i++ )
		{
			var a = new Vector2( Ridge[i].X, surface + Ridge[i].Z );
			var b = new Vector2( Ridge[i + 1].X, surface + Ridge[i + 1].Z );
			var c = new Vector2( center.X, center.Z );
			var ab = b - a;
			var t = Math.Clamp( Vector2.Dot( c - a, ab ) / ab.LengthSquared(), 0f, 1f );
			var foot = a + ab * t;
			var d = Vector2.Distance( c, foot );
			var up = c.Y >= foot.Y;
			if ( !up || d >= distance ) continue;
			distance = d;
			var n = d > 1e-6f ? (c - foot) / d : Vector2.Normalize( new Vector2( -ab.Y, ab.X ) );
			normal = new Vector3( n.X, 0f, n.Y );
			at = new Vector3( foot.X, center.Y, foot.Y );
		}
		if ( distance > radius || distance < 0f ) return default;
		return new VehicleTraceHit( true, distance / MathF.Max( radius, 1e-6f ), distance, at, normal, Vector3.Zero, false );
	}

	// Height offsets (x, dz) of a ridge across the plain; empty for a flat one.
	public (float X, float Z)[] Ridge { get; init; } = [];

	// The ridge across Sandbox's runway at x -11.4 .. -6.05, 0.0428 wu high: measured from the Warthog and Mongoose wheel contacts.
	public static readonly (float X, float Z)[] SandboxRunwayRidge = [(-11.4f, 0f), (-8.675f, 0.0428f), (-6.05f, 0f)];

	// Sandbox's outer plain under a recording that starts at x, with the runway ridge where it applies.
	public static FlatGround SandboxAt( float x ) => new( SandboxPlainAt( x ) ) { Ridge = x < 0f ? SandboxRunwayRidge : [] };
}

// What the sim produced on one tick: the body after the world advance, the internals as the vehicle update left them.
public sealed record VehicleTraceSample( HavokVehicleBodyState Body, float Rpm, int Gear, float Steer, float[] Compression, bool[] Grounded, bool[] Sliding, int Mask,
	float[] AntiGravityCompression, bool[] AntiGravityActive, float Hover, float[] NormalForce, float[] AntiGravityForce = null, float[] LateralSpeed = null,
	float LoadTorque = 0f, float EngineThrottle = 0f, float StopFraction = 0f, float Lean = 0f );

// One signal compared between the recording and the sim; Error is NaN on ticks the recording has nothing to compare.
public sealed record VehicleTraceSignal( string Name, string Unit, float Tolerance, Func<VehicleTrace, int, VehicleTraceSample, float> Error );

public sealed record VehicleTraceStats( string Signal, string Unit, float Tolerance, float Max, float Rms, int FirstOut, int Compared );

public sealed class VehicleTraceReplay
{
	public VehicleTraceReplay( HavokVehicleDefinition definition, VehicleTrace trace, float ground ) : this( definition, trace, new FlatGround( ground ) ) { }

	public VehicleTraceReplay( HavokVehicleDefinition definition, VehicleTrace trace, IVehiclePhysicsWorld world )
	{
		Definition = definition;
		Trace = trace;
		World = world;
	}

	public HavokVehicleDefinition Definition { get; }
	public VehicleTrace Trace { get; }
	public IVehiclePhysicsWorld World { get; }
	public HavokVehicleSimulation Simulation { get; private set; }
	public HavokVehicleBodyState Body;
	public List<(int Row, VehicleTraceSample Sample)> Samples { get; } = [];

	// Called with the row after each replayed tick's vehicle update, before the hull contact and the world advance.
	public Action<int> AfterTick { get; set; }

	// Holds the hull above the plain (a stand-in for Havok's contacts) for drops and landings.
	public bool HullContact { get; set; } = true;

	// The object's ground-query stagger slot in MCC's scheduler; recordings do not carry it, so FitGroundQuerySlot finds it.
	public int? GroundQuerySlot { get; set; }

	// Shifts the replayed game tick against the recorded one, to find which count the update reads.
	public int GameTickOffset { get; init; }

	// Starts from the recorded state of row start after settle quiet ticks with the driver in, then replays rows start+1 .. start+count.
	public VehicleTraceReplay Run( int start, int count, int settle )
	{
		Prepare( start, settle );
		var end = Math.Min( Trace.Count - 1, start + count );
		for ( var row = start + 1; row <= end; row++ )
		{
			// A recorded Halo 2 flip (type 2 from the left) starts before the row's tick; vehtel's flip call costs the game ticks the row's tick_gap counts.
			if ( Trace.IsHalo2 && Trace.Has( "flip_type" ) && Trace[row, "flip_type"] > 0f && Trace[row - 1, "flip_type"] == 0f )
			{
				Simulation.StartFlip( Trace[row, "flip_type"] == 2f );
				for ( var gap = Trace.Has( "tick_gap" ) && !float.IsNaN( Trace[row, "tick_gap"] ) ? (int)Trace[row, "tick_gap"] : 1; gap > 1; gap-- )
					Step( Trace.Controls( row ) );
			}
			Simulation.Tick( ref Body, World, Trace.Controls( row ) );
			AfterTick?.Invoke( row );
			if ( HullContact && World is FlatGround flat ) HullGroundContact.Solve( ref Body, Definition, Simulation.Physics.Inertia, flat.Height + flat.ConvexRadius, Simulation.TickLength );
			var internals = Snapshot();
			HavokVehicleBodyState.Advance( ref Body, Definition, Simulation.TickLength );
			Samples.Add( (row, internals with { Body = Body }) );
		}
		return this;
	}

	// The same rows through the host's fixed step at stepRate (HavokVehicleStepper and the engine's integrator), with no hull contact.
	public VehicleHostRunner RunHost( int start, int count, int settle, double stepRate )
	{
		Prepare( start, settle );
		var end = Math.Min( Trace.Count - 1, start + count );
		var script = Enumerable.Range( start + 1, end - start ).Select( Trace.Controls ).ToList();
		return new VehicleHostRunner( Simulation, World, Body, stepRate, script ).RunScript();
	}

	// The simulation and body as row start leaves them, after settle quiet ticks with the driver in.
	void Prepare( int start, int settle )
	{
		Simulation = new HavokVehicleSimulation( Definition );
		Simulation.Physics.GroundQuerySlot = GroundQuerySlot;
		Body = Trace.Body( start );
		var quiet = new HavokVehicleControls { HasDriver = true, LocalDriver = true, DesiredFacing = Body.Forward with { Z = 0f } };
		for ( var i = 0; i < settle; i++ )
		{
			var hold = Trace.Body( start );
			Simulation.Tick( ref hold, World, quiet );
		}
		// A drop starts while the driver's power is still rising.
		if ( Trace.Has( "driver_power" ) && !float.IsNaN( Trace[start, "driver_power"] ) )
			Simulation.SeatPower = Trace[start, "driver_power"];
		// A Halo 2 tank keeps its differential (+0x3A0) from before the run; the resting game tank does not update it.
		if ( Definition.Tank is not null && Trace.IsHalo2 && !float.IsNaN( Trace[start, "slide_target"] ) )
			Simulation.TankDifferential = Trace[start, "slide_target"];
		// The VTOL's altitude target was set before the driver entered.
		if ( Trace.Has( "vtol_target_altitude" ) && !float.IsNaN( Trace[start, "vtol_target_altitude"] ) )
			Simulation.VtolAltitudeTarget = Trace[start, "vtol_target_altitude"];
		Samples.Clear();
		// The anti-gravity noise follows the game tick: the vehicle update of a row runs on the tick count the row recorded before the step.
		if ( Trace.Has( "game_tick" ) && start + 1 < Trace.Count && !float.IsNaN( Trace[start + 1, "game_tick"] ) )
			Simulation.GameTick = (int)double.Parse( Trace.Text( start + 1, "game_tick" ), CultureInfo.InvariantCulture ) - 1 + GameTickOffset;
	}

	void Step( HavokVehicleControls controls )
	{
		Simulation.Tick( ref Body, World, controls );
		if ( HullContact && World is FlatGround flat ) HullGroundContact.Solve( ref Body, Definition, Simulation.Physics.Inertia, flat.Height + flat.ConvexRadius, Simulation.TickLength );
		HavokVehicleBodyState.Advance( ref Body, Definition, Simulation.TickLength );
	}

	// Quiet ticks with the driver in that bring the seat's power to what the recording shows at row, so a drop's controllers warm up as long as the game's did.
	public int PoweredTicks( int row ) => Trace.Has( "driver_power" ) && !float.IsNaN( Trace[row, "driver_power"] )
		? (int)MathF.Round( Trace[row, "driver_power"] * Definition.DriverPowerupTime * HavokVehicleRules.For( Definition.Game ).TicksPerSecond )
		: 0;

	// Vehicles that re-query the ground every few ticks (the Scorpion, every 4) depend on which ticks MCC queried; picks the stagger slot whose replay follows the recorded compressions best.
	public VehicleTraceReplay FitGroundQuerySlot( int start, int count, int settle )
	{
		var ticks = (int)MathF.Round( Definition.MaximumUpdatePeriod * HavokVehicleRules.For( Definition.Game ).TicksPerSecond );
		if ( ticks <= 1 || Definition.FrictionPoints.Count == 0 ) return Run( start, count, settle );
		var best = (Slot: 0, Error: double.MaxValue);
		for ( var slot = 0; slot < ticks; slot++ )
		{
			GroundQuerySlot = slot;
			Run( start, count, settle );
			var error = 0.0;
			foreach ( var (row, sample) in Samples )
			{
				if ( !Trace.Fresh( row ) ) continue;
				for ( var i = 0; i < sample.Compression.Length; i++ )
					if ( Trace[row, $"fp{i}_compression"] is var c && !float.IsNaN( c ) ) error += MathF.Abs( sample.Compression[i] - c );
			}
			if ( error < best.Error ) best = (slot, error);
		}
		GroundQuerySlot = best.Slot;
		return Run( start, count, settle );
	}

	VehicleTraceSample Snapshot()
	{
		var physics = Simulation.Physics;
		var points = physics.FrictionPoints;
		var pads = physics.AntiGravityPoints;
		return new VehicleTraceSample( Body, Simulation.Engine?.AngularVelocity ?? 0f, Simulation.Engine?.Gear ?? -1, Simulation.Current.SteeringAngle,
			points.Select( p => p.Grounded ? p.Compression : 0f ).ToArray(), points.Select( p => p.Grounded ).ToArray(), points.Select( p => p.Sliding ).ToArray(),
			physics.NotFirmlyGroundedMask, pads.Select( p => p.Active ? p.Compression : 0f ).ToArray(), pads.Select( p => p.Active ).ToArray(),
			Simulation.Current.Hover, points.Select( p => p.NormalForce ).ToArray(), pads.Select( p => p.Active ? p.Force : 0f ).ToArray(),
			points.Select( p => p.LateralSpeed ).ToArray(), physics.LoadTorque, Simulation.Engine?.Throttle ?? 0f, Simulation.Current.StopFraction, Simulation.Current.Lean );
	}

	public List<VehicleTraceStats> Stats( IEnumerable<VehicleTraceSignal> signals ) => signals.Select( s =>
	{
		var max = 0f;
		var sum = 0.0;
		var n = 0;
		var first = -1;
		foreach ( var (row, sample) in Samples )
		{
			var e = MathF.Abs( s.Error( Trace, row, sample ) );
			if ( float.IsNaN( e ) ) continue;
			max = MathF.Max( max, e );
			sum += e * e;
			n++;
			if ( first < 0 && e > s.Tolerance ) first = (int)Trace[row, "tick"];
		}
		return new VehicleTraceStats( s.Name, s.Unit, s.Tolerance, max, n > 0 ? (float)Math.Sqrt( sum / n ) : float.NaN, first, n );
	} ).Where( s => s.Compared > 0 ).ToList();

	// Per tick, each signal's recorded and simulated values side by side, for working out which term departs first.
	public string Dump()
	{
		var text = new StringBuilder( "tick,seg,pos_err,yaw_t,yaw_s,pitch_t,pitch_s,roll_t,roll_s,vx_t,vx_s,vy_t,vy_s,vz_t,vz_s,wx_t,wx_s,wy_t,wy_s,wz_t,wz_s,rpm_t,rpm_s,gear_t,gear_s,steer_t,steer_s,mask_t,mask_s,load_t,load_s,thr_t,thr_s,park_t,damp_s,lean_t,lean_s" );
		var points = Definition.FrictionPoints.Count;
		var pads = Definition.AntiGravityPoints.Count;
		for ( var i = 0; i < points; i++ ) text.Append( $",c{i}_t,c{i}_s,sl{i}_t,sl{i}_s,n{i}_t,n{i}_s,lat{i}_t,lat{i}_s" );
		for ( var i = 0; i < pads; i++ ) text.Append( $",ag{i}_t,ag{i}_s,agf{i}_t,agf{i}_s" );
		text.Append( '\n' );
		static string F( float v ) => float.IsNaN( v ) ? "" : v.ToString( "0.######", CultureInfo.InvariantCulture );
		foreach ( var (row, s) in Samples )
		{
			var t = Trace;
			var b = s.Body;
			var (yaw, pitch, roll) = Angles( b );
			var cells = new List<string>
			{
				t.Text( row, "tick" ), t.Text( row, "segment" ), F( Vector3.Distance( b.Position, t.Body( row ).Position ) ),
				F( t[row, "yaw_deg"] ), F( yaw ), F( t[row, "pitch_deg"] ), F( pitch ), F( t[row, "roll_deg"] ), F( roll ),
				F( t[row, "vel_x"] ), F( b.LinearVelocity.X ), F( t[row, "vel_y"] ), F( b.LinearVelocity.Y ), F( t[row, "vel_z"] ), F( b.LinearVelocity.Z ),
				F( t[row, "angvel_x"] ), F( b.AngularVelocity.X ), F( t[row, "angvel_y"] ), F( b.AngularVelocity.Y ), F( t[row, "angvel_z"] ), F( b.AngularVelocity.Z ),
				F( t[row, "eng_rpm"] ), F( s.Rpm ), F( t[row, "gear"] ), s.Gear.ToString(), F( t[row, "steer_angle"] ), F( s.Steer ),
				F( t[row, t.MaskColumn] ), s.Mask.ToString(), F( t[row, "phys_load_torque"] ), F( s.LoadTorque ), F( t[row, "eng_throttle"] ), F( s.EngineThrottle ),
				F( t[row, "parked_ticks"] ), F( s.StopFraction ), F( t[row, "lean_fraction"] ), F( s.Lean ),
			};
			for ( var i = 0; i < points; i++ )
				cells.AddRange( [F( t[row, $"fp{i}_compression"] ), F( s.Compression[i] ), F( t[row, $"fp{i}_sliding"] ), s.Sliding[i] ? "1" : "0", F( t[row, $"fp{i}_normal_force"] ), F( s.NormalForce[i] ),
					F( t[row, $"fp{i}_lat_speed"] ), F( s.LateralSpeed?[i] ?? float.NaN )] );
			for ( var i = 0; i < pads; i++ )
				cells.AddRange( [F( t[row, $"ag{i}_compression"] ), F( s.AntiGravityCompression[i] ), F( Length( t, row, $"ag{i}_force" ) ), F( s.AntiGravityForce?[i] ?? float.NaN )] );
			text.Append( string.Join( ',', cells ) ).Append( '\n' );
		}
		return text.ToString();
	}

	// Yaw, pitch (nose up +) and roll in degrees, as vehtel writes them.
	public static (float Yaw, float Pitch, float Roll) Angles( in HavokVehicleBodyState body )
	{
		var f = body.Forward;
		var l = body.Left;
		var u = body.Up;
		const float D = 180f / MathF.PI;
		return (MathF.Atan2( f.Y, f.X ) * D, MathF.Asin( Math.Clamp( f.Z, -1f, 1f ) ) * D, MathF.Atan2( -l.Z, u.Z ) * D);
	}

	static float Length( VehicleTrace t, int row, string prefix ) => new Vector3( t[row, prefix + "_x"], t[row, prefix + "_y"], t[row, prefix + "_z"] ).Length();

	static float Wrap( float degrees ) => degrees - 360f * MathF.Round( degrees / 360f );

	static float Fresh( VehicleTrace t, int row, float value ) => t.Fresh( row ) ? value : float.NaN;

	// The signals every vehicle has, then the per-type internals the recording decodes.
	public static List<VehicleTraceSignal> Signals( HavokVehicleDefinition definition )
	{
		var list = new List<VehicleTraceSignal>
		{
			new( "position", "wu", 0.02f, ( t, r, s ) => Vector3.Distance( s.Body.Position, t.Body( r ).Position ) ),
			new( "yaw", "deg", 1f, ( t, r, s ) => Wrap( Angles( s.Body ).Yaw - t[r, "yaw_deg"] ) ),
			new( "pitch", "deg", 0.25f, ( t, r, s ) => Angles( s.Body ).Pitch - t[r, "pitch_deg"] ),
			new( "roll", "deg", 0.25f, ( t, r, s ) => Wrap( Angles( s.Body ).Roll - t[r, "roll_deg"] ) ),
			new( "velocity", "wu/s", 0.05f, ( t, r, s ) => t.Moving( r ) ? Vector3.Distance( s.Body.LinearVelocity, t.Body( r ).LinearVelocity ) : float.NaN ),
			new( "angular velocity", "deg/s", 2f, ( t, r, s ) => t.Moving( r ) ? Vector3.Distance( s.Body.AngularVelocity, t.Body( r ).AngularVelocity ) * 180f / MathF.PI : float.NaN ),
		};
		if ( definition.Jeep is not null )
		{
			list.Add( new( "engine rpm", "rad/s", 0.1f, ( t, r, s ) => s.Rpm - t[r, "eng_rpm"] ) );
			list.Add( new( "gear", "ticks off", 0.5f, ( t, r, s ) => s.Gear == (int)t[r, "gear"] ? 0f : 1f ) );
			list.Add( new( "steer angle", "rad", 0.01f, ( t, r, s ) => s.Steer - t[r, "steer_angle"] ) );
		}
		for ( var i = 0; i < definition.FrictionPoints.Count; i++ )
		{
			var p = i;
			list.Add( new( $"fp{p} compression", "wu", 0.003f, ( t, r, s ) => Fresh( t, r, s.Compression[p] - t[r, $"fp{p}_compression"] ) ) );
			list.Add( new( $"fp{p} sliding", "ticks off", 0.5f, ( t, r, s ) => Fresh( t, r, (s.Sliding[p] ? 1f : 0f) - t[r, $"fp{p}_sliding"] ) ) );
		}
		if ( definition.FrictionPoints.Count > 0 )
			list.Add( new( "grounded mask", "ticks off", 0.5f, ( t, r, s ) => Fresh( t, r, s.Mask == (int)t[r, t.MaskColumn] ? 0f : 1f ) ) );
		for ( var i = 0; i < definition.AntiGravityPoints.Count; i++ )
		{
			var p = i;
			list.Add( new( $"ag{p} compression", "", 0.01f, ( t, r, s ) => Fresh( t, r, s.AntiGravityCompression[p] - t[r, $"ag{p}_compression"] ) ) );
		}
		return list;
	}

	public static string Table( string title, IEnumerable<VehicleTraceStats> stats )
	{
		var text = new StringBuilder( $"| {title} | unit | max | rms | first tick out (tol) |\n|---|---|---|---|---|\n" );
		foreach ( var s in stats )
			text.Append( CultureInfo.InvariantCulture, $"| {s.Signal} | {s.Unit} | {s.Max:0.####} | {s.Rms:0.####} | {(s.FirstOut < 0 ? "-" : s.FirstOut.ToString( CultureInfo.InvariantCulture ))} ({s.Tolerance:0.###}) |\n" );
		return text.ToString();
	}
}
