using System;
using Halo.Combat;
using Halo.Data;

namespace HaloWeapons;

// One of a Halo vehicle's seats as a Sandbox chair, on the seat's marker. Its vehicle picks it when a player presses Use on the vehicle.
// The rider sits as Halo's Spartan would: HaloBodyPose plays the seat's Halo animations on their own model, getting in first.
public sealed class HaloSeat : BaseChair {
	[Property] public int Index { get; set; }

	public HaloVehicle Vehicle => GetComponentInParent<HaloVehicle>();
	public VehicleSeatTag Tag => Vehicle?.Definition?.Seat( Index );
	public bool IsDriver => Tag?.IsDriver ?? false;
	public bool IsGunner => Tag?.IsGunner ?? false;

	public HaloSeat() {
		AllowWeapons = false;
		SitPose = AnimatorSitPose.Chair;
		PitchRange = new Vector2( -89, 89 );
		YawRange = new Vector2( -1e6f, 1e6f );
		TooltipIcon = "directions_car";
	}

	public override bool CanEnter( PlayerController player ) {
		if ( !base.CanEnter( player ) || !Vehicle.IsValid() ) return false;
		if ( Vehicle.IsFlipped ) return false;
		if ( (Tag?.HasFlag( "locked" ) ?? false) || (Tag?.HasFlag( "invisible" ) ?? false) ) return false;
		if ( (Tag?.HasFlag( "not valid without driver" ) ?? false) && !Vehicle.Driver.IsValid() ) return false;
		return true;
	}

	// Halo's riders aim in the world, not in the seat: the driver steers toward where they look while the vehicle turns under them.
	public override Transform CalculateEyeTransform( PlayerController controller ) {
		ClampEyes( controller );
		if ( !controller.IsProxy ) {
			_savedEyeAngles = controller.EyeAngles.WithRoll( 0 );
			_hasSavedEyeAngles = true;
		}
		return new Transform( GetEyeTransform().Position, controller.EyeAngles.WithRoll( 0 ).ToRotation() );
	}

	// riding as Halo does

	HaloBodyPose _riderPose;
	bool _riderPoseTried;
	PlayerController _rider;
	SkinnedModelRenderer _posed;
	RealTimeSince _riding;
	bool _enterSoundPlayed;
	Angles _savedEyeAngles;
	bool _hasSavedEyeAngles;

	public override void UpdatePlayerAnimator( PlayerController controller, SkinnedModelRenderer renderer ) {
		base.UpdatePlayerAnimator( controller, renderer );
		if ( controller != _rider ) {
			Release();
			_rider = controller;
			_riding = 0;
			_enterSoundPlayed = false;
			_hasSavedEyeAngles = false;
		}

		var pose = FindRiderPose();
		var label = AnimationLabel( pose );
		if ( pose is null || label is null ) return;

		// Halo plays the getting in animation's sound on its first frame.
		if ( !_enterSoundPlayed ) {
			_enterSoundPlayed = true;
			if ( _riding < 0.5f && Halo.AnimationSounds.For( pose.GraphPath, $"{label} enter" ) is { } cue )
				HaloSounds.Play( cue.Sound, WorldPosition, source: controller );
		}

		// Getting in plays out over the seat's enter animation, then the rider sits.
		var enter = pose.EnterSeconds( label );
		var entering = _riding < enter;

		// Halo aims a rider relative to the seat.
		var seat = (SeatPosition ?? GameObject).WorldTransform;
		var look = seat.Rotation.Inverse * controller.EyeTransform.Forward;
		var yaw = MathF.Atan2( look.y, look.x );
		var pitch = MathF.Asin( Math.Clamp( look.z, -1, 1 ) );

		var input = new UnitAnimation.Input( Vector2.Zero, false, false, yaw, pitch, WeaponLabel( controller ), label,
			entering ? UnitAnimation.UnitState.EnteringSeat : UnitAnimation.UnitState.None, entering ? (float)_riding : 0 );
		if ( pose.Apply( renderer, seat, input ) ) _posed = renderer;
	}

	protected override void OnUpdate() {
		var occupant = GetOccupant();
		if ( occupant is { IsProxy: false } local ) {
			_savedEyeAngles = local.EyeAngles.WithRoll( 0 );
			_hasSavedEyeAngles = true;
		}
		if ( _rider is null ) return;
		if ( occupant != _rider || !occupant.IsValid() || occupant.Renderer != _posed ) {
			// BaseChair.Leave multiplies EyeAngles by WorldRotation.Inverse; restore our world-space look (and zero roll) so exiting or being ejected from a flipped vehicle never tilts or twists the camera.
			if ( occupant != _rider && _hasSavedEyeAngles && _rider.IsValid() && !_rider.IsProxy ) {
				_rider.EyeAngles = _savedEyeAngles;
				_rider.WorldRotation = Rotation.FromYaw( _savedEyeAngles.yaw );
			}
			if ( occupant != _rider && _rider.IsValid() && !_rider.IsProxy ) SeatExits.LeaveAtRest( _rider );
			_hasSavedEyeAngles = false;
			Release();
			_rider = null;
		}
	}

	protected override void OnDisabled() => Release();

	// getting out

	SeatExits _exits;

	public override bool CanLeave( PlayerController player ) {
		PlaceExits( player );
		return base.CanLeave( player );
	}

	// Halo's spot from the seat's exit animation, else just outside the hull's collision.
	internal void PlaceExits( PlayerController rider ) {
		var vehicle = Vehicle;
		if ( !vehicle.IsValid() || vehicle.GetComponent<ModelCollider>()?.Model is not { } model ) return;
		var halo = FindRiderPose() is { } pose && AnimationLabel( pose ) is { } label ? pose.SeatExit( label, (SeatPosition ?? GameObject).WorldTransform ) : null;
		(_exits ??= new SeatExits( this )).Place( rider, vehicle.GameObject, vehicle.WorldTransform.WithScale( 1 ), model.PhysicsBounds, halo );
	}

	// Hands the body back to Sandbox's own animation.
	void Release() {
		if ( _posed.IsValid() ) _posed.ClearPhysicsBones();
		_posed = null;
		_riderPose?.Reset();
	}

	// Each seat poses its own rider; once one finds Halo CE isn't mounted, none try again.
	HaloBodyPose FindRiderPose() {
		if ( _riderPoseTried || _noRiderPose ) return _riderPose;
		_riderPoseTried = true;
		_riderPose = HaloBodyPose.Create();
		_noRiderPose = _riderPose is null;
		return _riderPose;
	}

	static bool _noRiderPose;

	// The seat's label in the Spartan's graph. Only the Scorpion's front left rider has animations, so its other riders borrow them.
	string AnimationLabel( HaloBodyPose pose ) {
		var label = Tag?.Label;
		if ( pose is null || string.IsNullOrEmpty( label ) ) return null;
		if ( pose.HasSeat( label ) ) return label;
		if ( label.StartsWith( "scorpion", StringComparison.OrdinalIgnoreCase ) && pose.HasSeat( "scorpionLF" ) ) return "scorpionLF";
		return null;
	}

	// A seat that allows weapons holds the rider's Halo weapon as Halo would; the others take the seat's own pose.
	string WeaponLabel( PlayerController controller ) {
		if ( !(Tag?.HasFlag( "allows weapons" ) ?? false) ) return null;
		var tag = controller.GameObject.GetComponentsInChildren<HaloWeapon>().FirstOrDefault( w => w.Active )?.WeaponTag;
		return string.IsNullOrEmpty( tag ) ? null : HaloDataStore.Game?.Weapon( tag )?.Label;
	}
}
