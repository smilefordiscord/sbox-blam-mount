using Blam.Vehicles;
using Halo.Vehicles;

namespace HaloWeapons;

public sealed class HavokSeat : BaseChair
{
	[Property] public int Index { get; set; }

	public HavokVehicle Vehicle => GetComponentInParent<HavokVehicle>();
	public HavokSeatDefinition Tag => Vehicle?.Definition?.Seats.ElementAtOrDefault( Index );
	public bool IsDriver => Tag?.IsDriver ?? false;
	public bool IsGunner => Tag?.IsGunner ?? false;

	PlayerController _rider;
	RealTimeSince _riding;
	Angles _savedEyeAngles;
	bool _hasSavedEyeAngles;
	Vector3[] _track;

	internal Vector3[] CameraTrack => _track ??= GetTrack();

	Vector3[] GetTrack()
	{
		var points = Tag?.CameraTrackPoints;
		if ( points is not { Count: >= 4 } ) points = Vehicle?.Definition?.DefaultCameraTrack;
		return points is { Count: >= 4 } ? points.Select( p => (Vector3)p ).ToArray() : CameraTracks.Get( CameraTracks.DefaultTrack );
	}

	public HavokSeat()
	{
		AllowWeapons = false;
		SitPose = AnimatorSitPose.Chair;
		PitchRange = new Vector2( -89, 89 );
		YawRange = new Vector2( -1e6f, 1e6f );
		TooltipIcon = "directions_car";
	}

	public override bool CanEnter( PlayerController player )
	{
		if ( !base.CanEnter( player ) || !Vehicle.IsValid() || Tag is not { CanPlayerEnter: true } tag ) return false;
		var root = Vehicle.ParentVehicle ?? Vehicle;
		return !root.Dead && !root.IsFlipped && !root.IsUpending && (!tag.NotValidWithoutDriver || root.Driver.IsValid());
	}

	// The rider looks in world space while the hull turns underneath.
	public override Transform CalculateEyeTransform( PlayerController controller )
	{
		// A Reach trick that turns the driver (Sabre and Seraph rolls and loops) sets the look every tick it plays.
		if ( !controller.IsProxy && IsDriver && Vehicle.IsValid() && !Vehicle.TrickDriverFacing.IsNearZeroLength )
			controller.EyeAngles = Rotation.LookAt( Vehicle.TrickDriverFacing ).Angles().WithRoll( 0 );
		ClampEyes( controller );
		var angles = controller.EyeAngles.WithRoll( 0 );
		if ( !controller.IsProxy )
		{
			_savedEyeAngles = angles;
			_hasSavedEyeAngles = true;
		}
		return new Transform( GetEyeTransform().Position, angles.ToRotation() );
	}

	public override void UpdatePlayerAnimator( PlayerController controller, SkinnedModelRenderer renderer )
	{
		base.UpdatePlayerAnimator( controller, renderer );
		TrackRider( controller );
		if ( Vehicle.IsValid() )
			HavokRiderPose.Apply( Vehicle.GameIdent, Tag?.Label, controller, renderer, (SeatPosition ?? GameObject).WorldTransform, (float)_riding );
	}

	void TrackRider( PlayerController occupant )
	{
		if ( _rider == occupant ) return;
		if ( _rider is not null )
		{
			// BaseChair.Leave applies the seat's inverse rotation to the eyes.
			if ( _hasSavedEyeAngles && _rider.IsValid() && !_rider.IsProxy )
			{
				_rider.EyeAngles = _savedEyeAngles;
				_rider.WorldRotation = Rotation.FromYaw( _savedEyeAngles.yaw );
			}
			if ( _rider.IsValid() && !_rider.IsProxy ) SeatExits.LeaveAtRest( _rider );
			HavokRiderPose.Release( _rider );
			_hasSavedEyeAngles = false;
		}
		_rider = occupant;
		_riding = 0;
	}

	protected override void OnUpdate()
	{
		var occupant = GetOccupant();
		TrackRider( occupant );
		if ( occupant is not { IsProxy: false } ) return;
		_savedEyeAngles = occupant.EyeAngles.WithRoll( 0 );
		_hasSavedEyeAngles = true;
	}

	protected override void OnDisabled() => TrackRider( null );

	public override bool CanLeave( PlayerController player )
	{
		PlaceExits( player );
		return base.CanLeave( player );
	}

	SeatExits _exits;

	// Halo's spot from the seat's exit animation; both turret and hull riders otherwise clear the entire chassis.
	internal void PlaceExits( PlayerController rider )
	{
		var vehicle = Vehicle?.ParentVehicle ?? Vehicle;
		if ( !vehicle.IsValid() || !Vehicle.IsValid() ) return;
		var halo = HavokRiderPose.SeatExit( Vehicle.GameIdent, Tag?.Label, rider, (SeatPosition ?? GameObject).WorldTransform );
		(_exits ??= new SeatExits( this )).Place( rider, vehicle.GameObject, vehicle.WorldTransform, vehicle.HullBounds, halo );
	}
}
