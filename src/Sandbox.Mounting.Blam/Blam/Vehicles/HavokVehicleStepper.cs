using System;
using System.Collections.Generic;

namespace Blam.Vehicles;

using Vector3 = System.Numerics.Vector3;

// A push on another body in world units (kg wu/s) at a world point; Body is the host's handle.
public readonly record struct VehicleReaction( object Body, Vector3 Position, Vector3 Impulse );

// Runs Halo's vehicle ticks (Rules.TicksPerSecond) on a fixed host step of any length, splitting each tick's velocity change so the body lands where Halo's tick-then-advance puts it.
public sealed class HavokVehicleStepper( HavokVehicleSimulation simulation )
{
	readonly VehicleInertia inertia = new( simulation.Definition.InertiaDiagonal, simulation.Definition.InertiaRotation );
	// The angular velocity Halo meant for the last engine step and the one the engine model left, to tell the gyroscopic turn from contacts.
	Vector3 intendedAngular, modelAngular;
	bool driven;
	const double Epsilon = 1e-9;

	readonly List<VehicleReaction> reactions = new();
	readonly List<VehicleReaction> carriedReactions = new();
	readonly List<HavokVehicleBodyState> tickBodies = new();
	double untilTick;
	Vector3 carriedLinear, carriedAngular;

	public HavokVehicleSimulation Simulation { get; } = simulation;
	public double TickLength { get; } = 1.0 / simulation.Rules.TicksPerSecond;

	// Host clock times of the ticks Simulation.Previous and Current came from.
	public double PreviousTickTime { get; private set; } = double.NaN;
	public double CurrentTickTime { get; private set; } = double.NaN;

	// What the host applies at the start of the step just computed, in world units: a change to the linear velocity, the angular velocity to set.
	public Vector3 LinearChange { get; private set; }
	public Vector3 AngularChange { get; private set; }
	public Vector3 AngularVelocity { get; private set; }
	public IReadOnlyList<VehicleReaction> Reactions => reactions;

	// The body as each of the last step's ticks saw it, at the tick's own time.
	public IReadOnlyList<HavokVehicleBodyState> TickBodies => tickBodies;
	public int TicksThisStep => tickBodies.Count;

	// Starts over with a tick at the next step and drops the rest of the last tick, after a teleport or a sleep.
	public void Reset()
	{
		untilTick = 0;
		carriedLinear = carriedAngular = Vector3.Zero;
		driven = false;
		carriedReactions.Clear();
	}

	// One host step from the body as the engine reports it, controls read once per tick; with engineSubsteps, AngularVelocity steers the engine's gyroscopic step onto Halo's rotation.
	public void Step( in HavokVehicleBodyState start, double stepStart, double stepLength, IVehiclePhysicsWorld world, Func<HavokVehicleControls> controls, int engineSubsteps = 0 )
	{
		var definition = Simulation.Definition;
		var body = start;
		// Whatever the engine changed beyond its modelled free step came from contacts and pushes.
		if ( driven && engineSubsteps > 0 ) body.AngularVelocity = intendedAngular + (start.AngularVelocity - modelAngular);
		var seen = body.AngularVelocity;
		body.LinearVelocity += carriedLinear;
		body.AngularVelocity += carriedAngular;
		LinearChange = carriedLinear;
		AngularChange = carriedAngular;
		reactions.Clear();
		reactions.AddRange( carriedReactions );
		carriedLinear = carriedAngular = Vector3.Zero;
		carriedReactions.Clear();
		tickBodies.Clear();

		var at = 0.0;
		var offset = untilTick;
		while ( offset < stepLength - Epsilon )
		{
			HavokVehicleBodyState.Advance( ref body, definition, (float)(offset - at) );
			at = offset;
			tickBodies.Add( body );
			var before = body;
			Simulation.Tick( ref body, world, controls() );
			var linear = body.LinearVelocity - before.LinearVelocity;
			var angular = body.AngularVelocity - before.AngularVelocity;

			// The share of the step after the tick moves the body as Halo's advance would by the step's end.
			var now = (float)((stepLength - offset) / stepLength);
			LinearChange += linear * now;
			AngularChange += angular * now;
			carriedLinear += linear * (1f - now);
			carriedAngular += angular * (1f - now);
			foreach ( var reaction in Simulation.Reactions )
			{
				reactions.Add( reaction with { Impulse = reaction.Impulse * now } );
				if ( now < 1f ) carriedReactions.Add( reaction with { Impulse = reaction.Impulse * (1f - now) } );
			}

			PreviousTickTime = CurrentTickTime;
			CurrentTickTime = stepStart + offset;
			offset += TickLength;
		}
		untilTick = Math.Max( 0.0, offset - stepLength );

		var meant = seen + AngularChange;
		AngularVelocity = meant;
		driven = engineSubsteps > 0;
		if ( !driven ) return;
		var length = (float)stepLength;
		var target = EngineRotation.Coast( start.Rotation, meant, length, engineSubsteps );
		AngularVelocity = EngineRotation.Drive( start.Rotation, target, meant, inertia, length, engineSubsteps, out modelAngular );
		intendedAngular = meant;
	}

	// The Lerp fraction for drawing at a time: 0 at the previous tick, 1 at the current one, up to 2 a tick past it.
	public float Fraction( double time )
	{
		if ( double.IsNaN( CurrentTickTime ) || double.IsNaN( PreviousTickTime ) ) return 1f;
		return (float)Math.Clamp( (time - PreviousTickTime) / TickLength, 0.0, 2.0 );
	}
}
