namespace HaloWeapons;

// A seat's ExitPoints: Halo's spot from the seat's exit animation (docs/notes.md, vehicle exits) while the rider's body fits there, else ground beside, behind, across from or ahead of the hull, else on top of it.
sealed class SeatExits
{
	readonly BaseChair _chair;
	readonly GameObject[] _points = new GameObject[6];
	readonly List<GameObject> _clear = new( 6 );

	public SeatExits( BaseChair chair ) => _chair = chair;

	// hull is the vehicle's collision bounds in root's space; halo is Halo's spot for this rider.
	public void Place( PlayerController rider, GameObject vehicle, Transform root, BBox hull, (Vector3 Pelvis, Vector3 Feet)? halo )
	{
		_clear.Clear();
		if ( halo is { } exit && Stand( rider, exit.Pelvis, exit.Feet ) is { } spot )
		{
			Add( 0, spot );
			Commit();
			return;
		}

		// One body width out from the hull, so the body's edge clears it by half its width.
		var seat = root.PointToLocal( _chair.WorldPosition );
		var clearance = rider.BodyRadius;
		var near = seat.y >= 0 ? hull.Maxs.y + clearance : hull.Mins.y - clearance;
		var far = seat.y >= 0 ? hull.Mins.y - clearance : hull.Maxs.y + clearance;
		var z = hull.Center.z;
		ReadOnlySpan<Vector3> spots = [
			new( seat.x, near, z ), new( hull.Mins.x - clearance, seat.y, z ),
			new( seat.x, far, z ), new( hull.Maxs.x + clearance, seat.y, z )
		];
		for ( var i = 0; i < spots.Length; i++ )
		{
			var at = root.PointToWorld( spots[i] );
			var floor = _chair.Scene.Trace.Ray( at + Vector3.Up * 64, at + Vector3.Down * 128 )
				.IgnoreGameObjectHierarchy( vehicle ).IgnoreGameObjectHierarchy( rider.GameObject )
				.WithoutTags( "trigger", "player" ).Run();
			var feet = floor.Hit && !floor.StartedSolid ? floor.HitPosition + Vector3.Up * 2 : at;
			if ( Fits( rider, feet ) ) Add( i + 1, feet );
		}

		// On top, in world space, so an overturned vehicle still exits above it.
		if ( _clear.Count == 0 )
		{
			var top = float.NegativeInfinity;
			foreach ( var corner in hull.Corners ) top = MathF.Max( top, root.PointToWorld( corner ).z );
			Add( 5, _chair.WorldPosition.WithZ( top + 2 ) );
		}
		Commit();
	}

	// On the rider's own machine once they're out: Sandbox's body would come back with the speed it had when they got in.
	public static void LeaveAtRest( PlayerController rider ) => rider.Body.Velocity = Vector3.Zero;

	// Halo's spot, or raised toward the pelvis onto ground that rises above it; null when the rider's body has no room there.
	static Vector3? Stand( PlayerController rider, Vector3 pelvis, Vector3 feet )
	{
		if ( Fits( rider, feet ) ) return feet;
		var down = rider.TraceBody( pelvis, feet );
		return down.StartedSolid ? null : down.EndPosition;
	}

	// The rider's own body, with its own collision rules, has room at these feet.
	static bool Fits( PlayerController rider, Vector3 feet ) => rider.TraceBody( feet + Vector3.Up, feet ) is { Hit: false, StartedSolid: false };

	void Add( int index, Vector3 feet )
	{
		if ( !_points[index].IsValid() )
		{
			_points[index] = new GameObject( _chair.GameObject, true, $"exit {index}" );
			_points[index].Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		}
		_points[index].WorldPosition = feet;
		_clear.Add( _points[index] );
	}

	void Commit()
	{
		if ( _chair.ExitPoints is null || !_chair.ExitPoints.SequenceEqual( _clear ) ) _chair.ExitPoints = _clear.ToArray();
	}
}
