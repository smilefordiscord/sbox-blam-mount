using System;
using Halo2.Combat;
using Halo2.Data;

namespace HaloWeapons;

// The holder in third person, as everyone sees them: Halo 2's Spartan animation for the weapon's class and type on their upper body
// (HaloBodyPose over halo2sbox's SpartanAnimation), the weapon on Halo 2's "right_hand" marker. Every machine runs it; the owner's reloads,
// melees, throws, readies and overheats are broadcast, and shots play their fire overlay where every machine fires them.
public sealed partial class Halo2Weapon {
	SpartanAnimation BodyAnimation => Body?.Halo2Animation;

	protected override HaloBodyPose CreateBody() => HaloBodyPose.CreateHalo2();

	// Without the Spartan the weapon still follows Sandbox's hold bone.
	protected override bool HoldsWithoutBody => true;

	protected override bool ApplyBody( SkinnedModelRenderer renderer, Transform root, PlayerController controller, Vector2 throttle, float yaw, Vector3 local ) {
		var input = new SpartanAnimation.Input( throttle, new Angles( controller.EyeAngles.pitch, yaw, 0 ), local / HaloUnits.WorldScale, !controller.IsOnGround,
			controller.IsDucking, Tag, HandOverheated( Hand.Right ), null, false );
		return Body.Apply( renderer, root, input );
	}

	protected override void PlaceOnHand( SkinnedModelRenderer renderer ) {
		if ( HeldPlacement() is { } placed ) WorldModel.WorldTransform = placed;
		else PlaceOnHoldBone( renderer );
	}

	// Halo 2 hangs the weapon at the biped's right hand marker by the biped's preferred gun marker if the weapon has it, else by its handle,
	// which unnamed is its origin.
	Transform? HeldPlacement() {
		if ( !WorldModel.IsValid() || WorldModel.GetComponent<ModelRenderer>()?.Model is not { } weapon ) return null;
		var biped = HaloDataStore.SpartanBiped;
		var hand = string.IsNullOrEmpty( biped?.RightHandNode ) ? "right_hand" : biped.RightHandNode;
		if ( Body.HandMarker( hand ) is not { } posed ) return null;
		var preferred = biped?.PreferredGunNode;
		var by = string.IsNullOrEmpty( preferred ) ? null : weapon.Attachments?.Get( preferred );
		if ( by is null && !string.IsNullOrEmpty( Tag?.HandleNode ) ) by = weapon.Attachments?.Get( Tag.HandleNode );
		return by is null ? posed.WithScale( 1 ) : posed.WithScale( 1 ).ToWorld( by.WorldTransform.ToLocal( global::Transform.Zero ) );
	}

	// The body's weapon actions, as halo2sbox's SpartanBody plays them.
	enum BodyAct { Reload, Chamber, Ready, PutAway, Overheat, Throw, Melee }

	// The owner's action, on every machine's copy of the body.
	void BodyAction( BodyAct act, Hand hand = Hand.Right, string label = null ) {
		PlayBodyAction( act, hand, label );
		BroadcastBodyAction( (int)act, (int)hand, label );
	}

	[Rpc.Broadcast( NetFlags.Unreliable )]
	void BroadcastBodyAction( int act, int hand, string label ) {
		if ( Rpc.Caller == Connection.Local ) return;
		PlayBodyAction( (BodyAct)act, (Hand)hand, label );
	}

	void PlayBodyAction( BodyAct act, Hand hand, string label ) {
		var animation = EnsureBody()?.Halo2Animation;
		if ( animation is null ) return;
		switch ( act ) {
			case BodyAct.Reload: animation.Reloaded( hand ); break;
			case BodyAct.Chamber: animation.Chambered( hand ); break;
			case BodyAct.Ready: animation.Readied( hand ); break;
			case BodyAct.PutAway: animation.PutAway( hand ); break;
			case BodyAct.Overheat: animation.Overheating( hand ); break;
			case BodyAct.Throw: animation.ThrewGrenade(); break;
			case BodyAct.Melee: if ( !string.IsNullOrEmpty( label ) ) animation.Melee( label ); break;
		}
	}
}
