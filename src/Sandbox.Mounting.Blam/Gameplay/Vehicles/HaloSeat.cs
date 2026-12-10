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
		SitPose = AnimatorSitPose.Chair;
		PitchRange = new Vector2( -89, 89 );
		YawRange = new Vector2( -1e6f, 1e6f );
		TooltipIcon = "directions_car";
	}

	public override bool CanEnter( PlayerController player ) => base.CanEnter( player ) && Vehicle.IsValid();

	// Halo's riders aim in the world, not in the seat: the driver steers toward where they look while the vehicle turns under them.
	public override Transform CalculateEyeTransform( PlayerController controller ) {
		ClampEyes( controller );
		return new Transform( GetEyeTransform().Position, controller.EyeAngles.WithRoll( 0 ).ToRotation() );
	}

	// riding as Halo does

	HaloBodyPose _riderPose;
	bool _riderPoseTried;
	PlayerController _rider;
	SkinnedModelRenderer _posed;
	RealTimeSince _riding;
	bool _enterSoundPlayed;

	public override void UpdatePlayerAnimator( PlayerController controller, SkinnedModelRenderer renderer ) {
		base.UpdatePlayerAnimator( controller, renderer );
		if ( controller != _rider ) {
			Release();
			_rider = controller;
			_riding = 0;
			_enterSoundPlayed = false;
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
		if ( GetOccupant() is { IsProxy: false } local ) PlaceExits( local );
		if ( _rider is null ) return;
		var occupant = GetOccupant();
		if ( occupant != _rider || !occupant.IsValid() || occupant.Renderer != _posed ) {
			Release();
			_rider = null;
		}
	}

	protected override void OnDisabled() => Release();

	// getting out

	// The player's box, for finding room to stand.
	static readonly BBox PlayerBox = new( new Vector3( -16, -16, 0 ), new Vector3( 16, 16, 72 ) );

	// How far past the hull a rider gets out.
	const float ExitClearance = 20;

	readonly List<GameObject> _exits = new();

	// Sandbox puts a leaving rider on the exit point they face most, and only on the rider's own machine. So while the local player rides
	// here, the exits are kept just outside the hull's collision on the seat's side, behind, on the other side and in front, each on the ground
	// with room to stand; on top of the vehicle when none has room.
	void PlaceExits( PlayerController rider ) {
		var vehicle = Vehicle;
		if ( !vehicle.IsValid() || vehicle.GetComponent<ModelCollider>()?.Model is not { } model ) return;
		var bounds = model.PhysicsBounds;
		var root = vehicle.WorldTransform.WithScale( 1 );
		var seat = root.PointToLocal( WorldPosition );
		var side = seat.y >= 0 ? 1 : -1;
		var near = side > 0 ? bounds.Maxs.y + ExitClearance : bounds.Mins.y - ExitClearance;
		var far = side > 0 ? bounds.Mins.y - ExitClearance : bounds.Maxs.y + ExitClearance;
		var spots = new[] {
			new Vector3( seat.x, near, bounds.Mins.z ),
			new Vector3( bounds.Mins.x - ExitClearance, seat.y, bounds.Mins.z ),
			new Vector3( seat.x, far, bounds.Mins.z ),
			new Vector3( bounds.Maxs.x + ExitClearance, seat.y, bounds.Mins.z ),
		};

		var clear = new List<GameObject>();
		for ( var i = 0; i <= spots.Length; i++ ) {
			if ( _exits.Count <= i ) {
				var go = new GameObject( GameObject, true, $"exit {i}" );
				go.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
				_exits.Add( go );
			}

			// The last is the roof, over the seat.
			if ( i == spots.Length ) {
				_exits[i].WorldPosition = root.PointToWorld( new Vector3( seat.x, seat.y, bounds.Maxs.z + 2 ) );
				if ( clear.Count == 0 ) clear.Add( _exits[i] );
				break;
			}

			var at = root.PointToWorld( spots[i] );
			var floor = Scene.Trace.Ray( at + Vector3.Up * 64, at + Vector3.Down * 128 )
				.IgnoreGameObjectHierarchy( vehicle.GameObject ).IgnoreGameObjectHierarchy( rider.GameObject ).WithoutTags( "trigger", "player" ).Run();
			var feet = floor.Hit ? floor.HitPosition + Vector3.Up * 2 : at;
			_exits[i].WorldPosition = feet;

			var room = Scene.Trace.Box( PlayerBox, feet + Vector3.Up, feet ).IgnoreGameObjectHierarchy( rider.GameObject ).WithoutTags( "trigger" ).Run();
			if ( !room.Hit && !room.StartedSolid ) clear.Add( _exits[i] );
		}
		ExitPoints = clear.ToArray();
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
