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
		return !root.IsFlipped && !root.IsUpending && (!tag.NotValidWithoutDriver || root.Driver.IsValid());
	}

	// The rider looks in world space while the hull turns underneath.
	public override Transform CalculateEyeTransform( PlayerController controller )
	{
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
		PlaceExits( occupant );
	}

	protected override void OnDisabled() => TrackRider( null );

	public override bool CanLeave( PlayerController player )
	{
		PlaceExits( player );
		return base.CanLeave( player );
	}

	static readonly BBox PlayerBox = new( new Vector3( -16, -16, 0 ), new Vector3( 16, 16, 72 ) );
	readonly GameObject[] _exits = new GameObject[5];
	readonly List<GameObject> _clear = new( 5 );

	// Both turret and hull riders must clear the entire chassis.
	internal void PlaceExits( PlayerController rider )
	{
		var vehicle = Vehicle?.ParentVehicle ?? Vehicle;
		if ( !vehicle.IsValid() || vehicle.GetComponent<ModelCollider>()?.Model is not { } model ) return;
		var bounds = model.Physics is { Parts.Count: > 0 } ? model.PhysicsBounds : model.Bounds;
		var root = vehicle.WorldTransform;
		var seat = root.PointToLocal( WorldPosition );
		var near = seat.y >= 0 ? bounds.Maxs.y + 24 : bounds.Mins.y - 24;
		var far = seat.y >= 0 ? bounds.Mins.y - 24 : bounds.Maxs.y + 24;
		var z = bounds.Center.z;
		ReadOnlySpan<Vector3> spots = [
			new( seat.x, near, z ), new( bounds.Mins.x - 24, seat.y, z ),
			new( seat.x, far, z ), new( bounds.Maxs.x + 24, seat.y, z )
		];

		_clear.Clear();
		for ( var i = 0; i < spots.Length; i++ )
		{
			var at = root.PointToWorld( spots[i] );
			var floor = Scene.Trace.Ray( at + Vector3.Up * 64, at + Vector3.Down * 128 )
				.IgnoreGameObjectHierarchy( vehicle.GameObject ).IgnoreGameObjectHierarchy( rider.GameObject )
				.WithoutTags( "trigger", "player" ).Run();
			var feet = floor.Hit && !floor.StartedSolid ? floor.HitPosition + Vector3.Up * 2 : at;
			var room = Scene.Trace.Box( PlayerBox, feet + Vector3.Up, feet )
				.IgnoreGameObjectHierarchy( rider.GameObject ).WithoutTags( "trigger" ).Run();
			if ( !room.Hit && !room.StartedSolid ) AddExit( i, feet );
		}

		if ( _clear.Count == 0 )
		{
			var top = float.NegativeInfinity;
			foreach ( var corner in bounds.Corners ) top = MathF.Max( top, root.PointToWorld( corner ).z );
			AddExit( 4, WorldPosition.WithZ( top + 2 ) );
		}
		if ( ExitPoints is null || !ExitPoints.SequenceEqual( _clear ) ) ExitPoints = _clear.ToArray();
	}

	void AddExit( int index, Vector3 feet )
	{
		if ( !_exits[index].IsValid() )
		{
			_exits[index] = new GameObject( GameObject, true, $"exit {index}" );
			_exits[index].Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		}
		_exits[index].WorldPosition = feet;
		_clear.Add( _exits[index] );
	}
}
