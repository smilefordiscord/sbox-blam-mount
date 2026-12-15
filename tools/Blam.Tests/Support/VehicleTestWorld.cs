using System.Numerics;
using Blam.Vehicles;

namespace Blam.Tests.Support;

// Analytic ground for the vehicle simulation: a plane through the origin with an optional slope along +X, and an optional step up of StepHeight at x >= StepX.
public sealed class VehicleTestWorld : IVehiclePhysicsWorld
{
	public float Slope { get; init; }
	public float StepX { get; init; } = float.PositiveInfinity;
	public float StepHeight { get; init; }
	public bool Empty { get; set; }

	// What the ground hands back as its body, to push on.
	public object Body { get; init; }

	Vector3 PlaneNormal => Vector3.Normalize( new Vector3( -Slope, 0f, 1f ) );

	public static VehicleTestWorld Flat => new();

	float Height( float x ) => Slope * x + (x >= StepX ? StepHeight : 0f);

	public VehicleTraceHit Raycast( Vector3 start, Vector3 end )
	{
		if ( Empty ) return default;
		var best = default( VehicleTraceHit );
		var bestFraction = float.MaxValue;
		void Consider( Vector3 normal, Vector3 point, Func<Vector3, bool> inside )
		{
			var denominator = Vector3.Dot( end - start, normal );
			if ( MathF.Abs( denominator ) < 1e-9f ) return;
			var t = Vector3.Dot( point - start, normal ) / denominator;
			if ( t < 0f || t > 1f || t >= bestFraction || denominator > 0f ) return;
			var at = Vector3.Lerp( start, end, t );
			if ( !inside( at ) ) return;
			bestFraction = t;
			best = new VehicleTraceHit( true, t, t * Vector3.Distance( start, end ), at, normal, Vector3.Zero, false, Body );
		}
		Consider( PlaneNormal, Vector3.Zero, p => p.X < StepX );
		if ( float.IsFinite( StepX ) )
		{
			Consider( PlaneNormal, new Vector3( StepX, 0f, Height( StepX ) ), p => p.X >= StepX );
			Consider( -Vector3.UnitX, new Vector3( StepX, 0f, 0f ), p => p.Z <= Height( StepX ) && p.Z >= Slope * StepX );
		}
		return best;
	}

	public VehicleTraceHit ClosestPoint( Vector3 center, float radius, float minimumNormalZ )
	{
		if ( Empty ) return default;
		var candidates = new List<Vector3> { ClosestOnLower( center ) };
		if ( float.IsFinite( StepX ) )
		{
			candidates.Add( ClosestOnUpper( center ) );
			var low = Slope * StepX;
			candidates.Add( new Vector3( StepX, center.Y, Math.Clamp( center.Z, low, low + StepHeight ) ) );
		}

		var best = default( VehicleTraceHit );
		var bestDistance = float.MaxValue;
		foreach ( var point in candidates )
		{
			var offset = center - point;
			var distance = offset.Length();
			if ( distance > radius || distance >= bestDistance ) continue;
			var normal = distance > 1e-6f ? offset / distance : PlaneNormal;
			if ( normal.Z <= minimumNormalZ ) continue;
			bestDistance = distance;
			best = new VehicleTraceHit( true, distance / MathF.Max( radius, 1e-6f ), distance, point, normal, Vector3.Zero, false, Body );
		}
		return best;
	}

	Vector3 ClosestOnLower( Vector3 center )
	{
		var n = PlaneNormal;
		var onPlane = center - n * Vector3.Dot( center, n );
		if ( onPlane.X < StepX ) return onPlane;
		return new Vector3( StepX, onPlane.Y, Slope * StepX );
	}

	Vector3 ClosestOnUpper( Vector3 center )
	{
		var n = PlaneNormal;
		var origin = new Vector3( 0f, 0f, StepHeight );
		var onPlane = center - n * Vector3.Dot( center - origin, n );
		if ( onPlane.X >= StepX ) return onPlane;
		return new Vector3( StepX, onPlane.Y, Height( StepX ) );
	}
}

// Drives a simulation through a script of held controls at Halo's own 30 Hz: tick, then advance (no hull collision).
public sealed class VehicleScriptRunner( HavokVehicleDefinition definition, IVehiclePhysicsWorld world, HavokVehicleBodyState body )
{
	public HavokVehicleSimulation Simulation { get; } = new( definition );
	public HavokVehicleBodyState Body = body;
	public IVehiclePhysicsWorld World { get; set; } = world;
	public List<VehicleTickRecord> Log { get; } = [];

	public static HavokVehicleControls Driver => new() { HasDriver = true, LocalDriver = true, DesiredFacing = Vector3.UnitX };

	public VehicleScriptRunner Hold( HavokVehicleControls controls, int ticks )
	{
		for ( var i = 0; i < ticks; i++ ) Step( controls );
		return this;
	}

	public VehicleScriptRunner HoldSeconds( HavokVehicleControls controls, float seconds ) =>
		Hold( controls, (int)MathF.Round( seconds * HavokVehicleRules.TicksPerSecond ) );

	public VehicleTickRecord Step( HavokVehicleControls controls )
	{
		Simulation.Tick( ref Body, World, controls );
		HavokVehicleBodyState.Advance( ref Body, definition, HavokVehicleRules.TickLength );
		var o = Simulation.Current;
		var record = new VehicleTickRecord( o.Tick, Body, o.Gear, o.EngineAngularVelocity, Simulation.Engine?.UpTicks ?? 0, o.Braking, o.StopFraction,
			o.Hover, o.BoostFraction, o.ForwardSpeed, (float[])o.WheelCompression.Clone(), o.Grounded );
		Log.Add( record );
		return record;
	}

	public float ForwardSpeed => Vector3.Dot( Body.LinearVelocity, Body.Forward );
	public float HorizontalSpeed => new Vector2( Body.LinearVelocity.X, Body.LinearVelocity.Y ).Length();
}

public readonly record struct VehicleTickRecord( int Tick, HavokVehicleBodyState Body, int Gear, float EngineAngularVelocity, int UpTicks,
	bool Braking, float StopFraction, float Hover, float BoostFraction, float ForwardSpeed, float[] WheelCompression, bool Grounded );
