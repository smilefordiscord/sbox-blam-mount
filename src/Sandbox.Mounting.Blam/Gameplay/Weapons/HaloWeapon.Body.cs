using System;
using Halo;
using Halo.Combat;

namespace HaloWeapons;

// The holder in third person, as everyone sees them: Halo's Spartan animation for the weapon's type on their upper body (HaloBodyPose), with
// the weapon on Halo's "right hand" marker. Every machine runs it; the owner's reloads, melees and throws are broadcast, and shots play their
// fire overlay where every machine fires them.
public sealed partial class HaloWeapon {
	// A body action for BroadcastBodyAction besides UnitAnimation's weapon actions.
	const int ThrowAction = -1;

	protected override HaloBodyPose CreateBody() => HaloBodyPose.Create();

	protected override bool ApplyBody( SkinnedModelRenderer renderer, Transform root, PlayerController controller, Vector2 throttle, float yaw, Vector3 local ) {
		var input = new UnitAnimation.Input( throttle, controller.IsDucking, !controller.IsOnGround, yaw.DegreeToRadian(), (-controller.EyeAngles.pitch).DegreeToRadian(), Tag?.Label );
		return Body.Apply( renderer, root, input, upperBody: true );
	}

	protected override void PlaceOnHand( SkinnedModelRenderer renderer ) {
		if ( WorldModel.IsValid() && Body.HandMarker( "right hand" ) is { } hand ) WorldModel.WorldTransform = hand.WithScale( 1 );
	}

	// The owner's reload, melee or grenade throw, on every machine's copy of the body.
	void BodyAction( int action ) {
		PlayBodyAction( action );
		BroadcastBodyAction( action );
	}

	[Rpc.Broadcast( NetFlags.Unreliable )]
	void BroadcastBodyAction( int action ) {
		if ( Rpc.Caller == Connection.Local ) return;
		PlayBodyAction( action );
	}

	void PlayBodyAction( int action ) {
		var animation = Body?.Animation;
		if ( animation is null ) return;
		if ( action == ThrowAction ) animation.ThrowGrenade();
		else animation.StartAction( action );
	}
}
