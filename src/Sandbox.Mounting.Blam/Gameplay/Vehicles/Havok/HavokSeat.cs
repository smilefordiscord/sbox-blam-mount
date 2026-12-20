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
	// Reach's space fighter look on the driver's machine, and the eye angles it last wrote.
	SpaceFighterLook _look;
	Angles _lookWritten;
	bool _lookStarted;
	float _lookTime = -1;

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
		var tricking = !controller.IsProxy && IsDriver && Vehicle.IsValid() && !Vehicle.TrickDriverFacing.IsNearZeroLength;
		if ( tricking )
			controller.EyeAngles = Rotation.LookAt( Vehicle.TrickDriverFacing ).Angles().WithRoll( 0 );
		ClampEyes( controller );
		if ( !controller.IsProxy && IsDriver && Vehicle?.Definition?.SpaceFighter?.Look is { } look )
			StepLook( controller, look, tricking );
		var angles = controller.EyeAngles.WithRoll( 0 );
		if ( !controller.IsProxy )
		{
			_savedEyeAngles = angles;
			_hasSavedEyeAngles = true;
		}
		return new Transform( GetEyeTransform().Position, angles.ToRotation() );
	}

	// Turns the driver's eyes through Reach's space fighter look: this frame's mouse turn applies in the rolled look's frame, the roll button with the side stick rolls it, and it levels after a pause; the host gets the roll for the hull.
	void StepLook( PlayerController controller, SpaceFighterLookParams p, bool tricking )
	{
		_look ??= new SpaceFighterLook();
		var eyes = controller.EyeAngles;
		if ( !_lookStarted || tricking )
		{
			// A trick hands the look back level, as Reach resets the facing roll with the trick's facing.
			_look.Reset( eyes.yaw.DegreeToRadian(), -eyes.pitch.DegreeToRadian() );
			_lookStarted = true;
			_lookWritten = eyes;
			Vehicle.SetLookRoll( 0 );
			return;
		}
		// One step a frame, however often the eyes are asked for.
		if ( Time.Now == _lookTime ) return;
		_lookTime = Time.Now;
		var turnYaw = Angles.NormalizeAngle( eyes.yaw - _lookWritten.yaw ).DegreeToRadian();
		var turnPitch = -(eyes.pitch - _lookWritten.pitch).DegreeToRadian();
		var input = Connection.Local;
		var rolling = VehicleInput.Down( input, "Jump" );
		var side = VehicleInput.SquareStick( input ).y;
		// Reach steps the look each 60 Hz tick; a long frame is split so the spring and brake see tick-sized steps.
		var dt = Math.Max( Time.Delta, 0f );
		var steps = Math.Clamp( (int)MathF.Ceiling( dt * HavokVehicleRules.Reach.TicksPerSecond ), 1, 8 );
		for ( var i = 0; i < steps; i++ )
			_look.Step( p, turnYaw / steps, turnPitch / steps, rolling, side, dt / steps );
		var yaw = _lookWritten.yaw + Angles.NormalizeAngle( _look.Yaw.RadianToDegree() - _lookWritten.yaw );
		controller.EyeAngles = new Angles( -_look.Pitch.RadianToDegree(), yaw, 0 );
		ClampEyes( controller );
		_lookWritten = controller.EyeAngles;
		Vehicle.SetLookRoll( _look.Roll );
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
		_lookStarted = false;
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
