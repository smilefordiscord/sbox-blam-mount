using System;

namespace Blam.Vehicles;

using Vector3 = System.Numerics.Vector3;

// How Halo 2 and Halo 3 choose the seat a unit enters: a seat qualifies when one of its entry markers passes the entry test, and the nearest qualifying seat wins.
public static class VehicleSeatEntry
{
	// A seat that is not the driver's replaces a driver seat listed before it only when it is 1.5 times nearer.
	public const float DriverPreference = 1.5f;

	// The entry test against one entry marker, in world units: the unit's camera inside the entry radius, aiming within the facing angle of the marker, inside the marker's cone, and slow enough against the seat's object.
	public static bool PassesEntryTest( HavokSeatDefinition seat, Vector3 markerPosition, Vector3 markerForward, Vector3 camera, Vector3 aim, Vector3 relativeVelocity )
	{
		var toMarker = markerPosition - camera;
		var distance = toMarker.Length();
		if ( !(seat.EntryRadius > distance) ) return false;
		if ( distance > 0f ) toMarker /= distance;
		if ( !(seat.EntryFacingAngle >= Angle( aim, toMarker )) ) return false;
		if ( !(seat.EntryConeAngle >= MathF.PI - Angle( markerForward, toMarker )) ) return false;
		return seat.MaximumRelativeVelocity >= relativeVelocity.Length();
	}

	static float Angle( Vector3 a, Vector3 b ) => a == b ? 0f : MathF.Acos( Math.Clamp( Vector3.Dot( a, b ), -1f, 1f ) );
}

// The best qualifying seat so far, offered in Halo's order: the vehicle's seats, then each child's.
public struct VehicleSeatChoice<T> where T : class
{
	float _distance;
	bool _driver;

	public T Best { get; private set; }

	public void Offer( T seat, bool isDriver, float distance )
	{
		var scale = _driver && !isDriver ? VehicleSeatEntry.DriverPreference : 1f;
		if ( Best is not null && !(_distance > distance * scale) ) return;
		Best = seat;
		_distance = distance;
		_driver = isDriver;
	}
}
