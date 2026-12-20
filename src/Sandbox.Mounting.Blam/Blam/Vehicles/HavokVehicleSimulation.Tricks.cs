using System;
using System.Collections.Generic;

namespace Blam.Vehicles;

using AnimationFrameInfo = Blam.Halo1.Tags.AnimationFrameInfo;
using Quaternion = System.Numerics.Quaternion;
using Vector3 = System.Numerics.Vector3;

// Reach's animated tricks (Banshee rolls): the trick button and a stick direction start a trick block animation whose root motion sets the body's velocities until it ends, then a cooldown runs.
public sealed partial class HavokVehicleSimulation
{
	const float TrickAnimationRate = 30f;

	int animatedTrick = -1, animatedTrickCooldown;
	bool animatedTrickRunning;
	float animatedTrickFrame;
	// The aim frame the trick started in, the turn its root motion has added since, and the start velocity kept by velocity preservation.
	Quaternion animatedTrickBase = Quaternion.Identity, animatedTrickTurn = Quaternion.Identity;
	Vector3 animatedTrickLocalVelocity, animatedTrickWorldVelocity;

	// The running trick's index in Definition.Tricks (-1 for none), its animation frame, and the ticks of cooldown left.
	public int AnimatedTrick => AnimatedTrickPlaying ? animatedTrick : -1;
	public float AnimatedTrickFrame => AnimatedTrickPlaying ? animatedTrickFrame : 0f;
	public int AnimatedTrickCooldown => animatedTrickCooldown;

	bool AnimatedTrickPlaying => animatedTrick >= 0 && animatedTrickFrame < Definition.Tricks[animatedTrick].Movement.Count;

	// The control update: the cooldown counts down, then with no trick running, no cooldown and no EMP the first trick whose activation the stick matches starts.
	void AnimatedTrickControl()
	{
		animatedTrickCooldown = Math.Max( animatedTrickCooldown - 1, 0 );
		if ( animatedTrickRunning || animatedTrickCooldown != 0 || empTicks > 0 ) return;
		var index = SelectAnimatedTrick();
		if ( index >= 0 ) StartAnimatedTrick( index );
	}

	// Halo reads the unit throttle: left and right need the forward axis inside 0.5 and the side axis past it, forward and back the reverse.
	int SelectAnimatedTrick()
	{
		if ( !input.Trick ) return -1;
		var x = input.Throttle.X;
		var y = input.Throttle.Y;
		var centredForward = MathF.Abs( x ) < 0.5f;
		var centredSide = MathF.Abs( y ) < 0.5f;
		var tricks = Definition.Tricks;
		for ( var i = 0; i < tricks.Count; i++ )
		{
			var match = tricks[i].ActivationType switch
			{
				0 => centredForward && y > 0.5f,
				1 => centredForward && y < -0.5f,
				2 => centredSide && x > 0.5f,
				3 => centredSide && x < -0.5f,
				_ => false,
			};
			if ( match ) return i;
		}
		return -1;
	}

	// The trick flies in the frame of the aim (no roll) as it starts; preservation keeps the velocity in that frame or in world space.
	void StartAnimatedTrick( int index )
	{
		var trick = Definition.Tricks[index];
		if ( trick.Movement.Count == 0 ) return;
		animatedTrick = index;
		animatedTrickFrame = 0f;
		animatedTrickTurn = Quaternion.Identity;
		var facing = aim;
		var referenceUp = Normalized( Vector3.UnitZ - facing * facing.Z, up );
		animatedTrickBase = Frame( facing, Normalized( Vector3.Cross( referenceUp, facing ), left ), referenceUp );
		animatedTrickWorldVelocity = trick.VelocityPreservation == 0 ? Vector3.Zero : state.LinearVelocity;
		animatedTrickLocalVelocity = Vector3.Transform( animatedTrickWorldVelocity, Quaternion.Conjugate( animatedTrickBase ) );
	}

	// The physics update while the animation plays: this tick's root motion, as a velocity, replaces the body's linear and angular velocity and nothing else pushes the vehicle.
	void AnimatedTrickPhysics()
	{
		animatedTrickRunning = true;
		var trick = Definition.Tricks[animatedTrick];
		var step = TrickAnimationRate * Dt;
		var start = animatedTrickFrame;
		var end = MathF.Min( start + step, trick.Movement.Count );
		var (move, turn) = SumMovement( trick.Movement, start, end );
		// The motion covers this tick, or the part of it before the animation's last frame.
		var perSecond = Rules.TicksPerSecond / ((end - start) / step);
		var velocity = move * perSecond;
		var spin = turn * perSecond;
		var rate = spin.Length();
		var delta = rate > 0f ? Quaternion.CreateFromAxisAngle( spin / rate, rate * Dt ) : Quaternion.Identity;
		// Without flags bit 1 the driver's look is set to the trick frame's forward every tick, as the frame stood before this tick's turn.
		Current.TrickDriverFacing = (trick.Flags & 2) == 0 && input.HasDriver ? Vector3.Transform( Vector3.UnitX, Quaternion.Normalize( animatedTrickBase * animatedTrickTurn ) ) : Vector3.Zero;
		animatedTrickTurn = Quaternion.Normalize( animatedTrickTurn * delta );

		// The animation turns the model about its origin; the body's velocity is its centre of mass's, so the swing of the centre is added.
		var center = Definition.CenterOfMass;
		velocity += (Vector3.Transform( center, delta ) - center) * Rules.TicksPerSecond;
		if ( trick.VelocityPreservation == 1 ) velocity += animatedTrickLocalVelocity;
		var frame = Quaternion.Normalize( animatedTrickBase * animatedTrickTurn );
		var linear = Vector3.Transform( velocity, frame );
		if ( trick.VelocityPreservation == 2 ) linear += animatedTrickWorldVelocity;
		// An EMP mid-trick drops the root motion's linear velocity: the vehicle keeps its own and any climb loses 0.2 wu/s a tick.
		if ( empTicks > 0 )
		{
			linear = state.LinearVelocity;
			if ( linear.Z >= 0f ) linear.Z -= 0.2f;
		}
		state.LinearVelocity = linear;
		state.AngularVelocity = Vector3.Transform( spin, frame );
		animatedTrickFrame = start + step;
		Current.TrickType = animatedTrick + 1;
		Current.TrickProgress = Math.Clamp( animatedTrickFrame / trick.Movement.Count, 0f, 1f );
	}

	// The first physics update after the animation: the cooldown starts.
	void EndAnimatedTrick()
	{
		Current.TrickDriverFacing = Vector3.Zero;
		if ( !animatedTrickRunning ) return;
		animatedTrickCooldown = SecondsToTicks( Definition.Tricks[animatedTrick].Cooldown );
		animatedTrick = -1;
		animatedTrickRunning = false;
		Current.TrickType = 0;
		Current.TrickProgress = 0f;
	}

	// Each frame's motion spread evenly over its frame, summed over [start, end).
	static (Vector3 Move, Vector3 Turn) SumMovement( IReadOnlyList<AnimationFrameInfo> frames, float start, float end )
	{
		var move = Vector3.Zero;
		var turn = Vector3.Zero;
		var first = (int)start;
		var last = (int)MathF.Ceiling( end );
		for ( var f = first; f < last && f < frames.Count; f++ )
		{
			var weight = MathF.Min( end, f + 1 ) - MathF.Max( start, f );
			move += frames[f].Translation * weight;
			turn += frames[f].Rotation * weight;
		}
		return (move, turn);
	}
}
