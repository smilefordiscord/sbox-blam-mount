using Sandbox.Movement;

namespace HaloShared;

// A move mode for the times Halo moves a unit by its own rules instead of the walking ones, like Halo 2's melee movement:
// while a game gives it a velocity, the player controller holds exactly that velocity, without gravity, braking or input.
// It's added to the holder's controller on demand and kept local; the owner simulates the controller, as Sandbox does.
public sealed class HaloDrivenMove : MoveMode {
	// The velocity in inches per second, null to leave the unit to its other modes.
	// A velocity nobody renews for a moment lapses, so a game that stops ticking (its weapon dropped, its holder dead) never leaves the unit stuck in it.
	public Vector3? Velocity {
		get => _velocity is { } v && _sinceSet < Lapse ? v : null;
		set {
			_velocity = value;
			_sinceSet = 0;
			if ( !value.HasValue ) PreserveGravity = false;
		}
	}

	// Keeps normal gravity on Z while driving horizontal velocity (used by Reach Evade so rolling off a ledge still falls).
	public bool PreserveGravity { get; set; }

	Vector3? _velocity;
	TimeSince _sinceSet;
	const float Lapse = 0.25f;

	// Steps no taller than this are climbed, so a lunge across uneven ground doesn't catch on a ledge.
	const float StepHeight = 18;

	public static HaloDrivenMove For( PlayerController controller ) {
		if ( !controller.IsValid() ) return null;
		var mode = controller.GetComponent<HaloDrivenMove>( true );
		if ( mode.IsValid() ) return mode;
		mode = controller.AddComponent<HaloDrivenMove>();
		mode.Flags |= ComponentFlags.NotNetworked | ComponentFlags.NotSaved | ComponentFlags.Hidden;
		return mode;
	}

	public override bool AllowGrounding => true;
	public override bool AllowFalling => PreserveGravity;

	public override int Score( PlayerController controller ) => Velocity.HasValue ? 10000 : -10000;

	public override void UpdateRigidBody( Rigidbody body ) {
		body.Gravity = PreserveGravity;
		body.LinearDamping = 0;
		body.AngularDamping = 1;
	}

	public override void AddVelocity() {
		if ( Velocity is not { } velocity ) return;
		Controller.Body.Velocity = PreserveGravity
			? new Vector3( velocity.x, velocity.y, Controller.Body.Velocity.z )
			: velocity;
	}

	public override void PrePhysicsStep() {
		if ( Controller.IsOnGround ) TrySteppingUp( StepHeight );
	}

	public override Vector3 UpdateMove( Rotation eyes, Vector3 input ) => Vector3.Zero;
}
