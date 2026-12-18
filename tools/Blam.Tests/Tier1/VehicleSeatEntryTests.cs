using System.Numerics;
using Blam.Vehicles;
using Xunit;

namespace Blam.Tests.Tier1;

// Halo 3's seat choice on the multiplayer Warthog, with its tag's seats and markers, the vehicle at the origin and the player's eyes 0.62 wu up.
public sealed class VehicleSeatEntryTests
{
	static HavokSeatDefinition Seat( string label, HavokSeatFlags flags, string entry, float radius, float cone, float facing, float velocity ) =>
		new( 0, flags, label, label, entry, "", [], 0, 0, 0, 0, 0, radius, cone, facing, velocity, 0, "" );

	static readonly HavokSeatDefinition Driver = Seat( "warthog_d", HavokSeatFlags.Driver, "driver_enter", 1.25f, 1.308997f, 1.22173f, 3f );
	static readonly HavokSeatDefinition Passenger = Seat( "warthog_p", 0, "passenger_enter", 1.25f, 1.308997f, 1.22173f, 3.5f );
	static readonly HavokSeatDefinition Gunner = Seat( "warthog_g", HavokSeatFlags.Gunner, "warthog_g_enter", 1.4f, 1.22173f, 1.22173f, 3f );

	// The chaingun sits on the hull's turret marker.
	static readonly Vector3 Turret = new( -0.5250015f, 0f, 0.43864f );

	static (Vector3 Position, Vector3 Forward) Marker( Vector3 position, Quaternion rotation ) => (position, Vector3.Transform( Vector3.UnitX, rotation ));

	static readonly (HavokSeatDefinition Seat, Vector3 Position, (Vector3 Position, Vector3 Forward)[] Entries)[] Seats =
	[
		(Driver, new( -0.04879601f, 0.1657519f, 0.3907503f ), [Marker( new( 0.04981209f, 0.25781f, 0.45059f ), new( 0.1663657f, -0.1982669f, 0.6208852f, 0.7399421f ) )]),
		(Passenger, new( -0.1412011f, -0.1586443f, 0.5780341f ), [Marker( new( 0.04981084f, -0.25781f, 0.45059f ), new( 0.4055798f, -0.579228f, -0.2988363f, 0.6408564f ) )]),
		(Gunner, Turret + new Vector3( -0.1228402f, 0f, 0.3169306f ), [
			Marker( Turret + new Vector3( 0.3283278f, 0f, 0.4727777f ), new( -0.2164395f, 0f, 0.9762961f, 0f ) ),
			Marker( Turret + new Vector3( 0.110259f, -0.02747353f, 0.159062f ), new( 0f, 0f, 1f, 0f ) )]),
	];

	static string Choose( Vector3 feet, Vector3 lookAt, Vector3 relativeVelocity = default )
	{
		var camera = feet + new Vector3( 0, 0, 0.62f );
		var centre = feet + new Vector3( 0, 0, 0.31f );
		var aim = Vector3.Normalize( lookAt - camera );
		var choice = new VehicleSeatChoice<string>();
		foreach ( var (seat, position, entries) in Seats )
		{
			var distance = Vector3.Distance( centre, position );
			var passed = false;
			foreach ( var (marker, forward) in entries )
			{
				if ( !VehicleSeatEntry.PassesEntryTest( seat, marker, forward, camera, aim, relativeVelocity ) ) continue;
				passed = true;
				distance = MathF.Min( distance, Vector3.Distance( centre, marker ) );
			}
			if ( passed ) choice.Offer( seat.Label, seat.IsDriver, distance );
		}
		return choice.Best;
	}

	[Theory]
	[InlineData( 0.05f, -0.7f, "warthog_p" )]
	[InlineData( -0.2f, -0.65f, "warthog_p" )]
	[InlineData( 0.05f, 0.7f, "warthog_d" )]
	[InlineData( 0.3f, 0.6f, "warthog_d" )]
	[InlineData( -1.4f, 0f, "warthog_g" )]
	[InlineData( -1.3f, -0.3f, "warthog_g" )]
	public void PicksTheSeatOnTheSideThePlayerStands( float x, float y, string expected )
	{
		Assert.Equal( expected, Choose( new Vector3( x, y, 0f ), new Vector3( -0.1f, 0f, 0.5f ) ) );
	}

	[Fact]
	public void DriverDoorIsOutsideItsConeFromThePassengerSide()
	{
		var camera = new Vector3( 0.05f, -0.7f, 0.62f );
		var (marker, forward) = Seats[0].Entries[0];
		Assert.True( Vector3.Distance( camera, marker ) < Driver.EntryRadius );
		Assert.False( VehicleSeatEntry.PassesEntryTest( Driver, marker, forward, camera, Vector3.Normalize( marker - camera ), Vector3.Zero ) );
	}

	[Fact]
	public void LookingAwayOrMovingTooFastEntersNothing()
	{
		var feet = new Vector3( 0.05f, -0.7f, 0f );
		Assert.Null( Choose( feet, new Vector3( 0.05f, -3f, 0.62f ) ) );
		Assert.Null( Choose( feet, new Vector3( -0.1f, 0f, 0.5f ), new Vector3( 4f, 0f, 0f ) ) );
	}

	[Fact]
	public void ADriverSeatListedFirstKeepsItsPlaceUnlessAnotherIsOneAndAHalfTimesNearer()
	{
		var keep = new VehicleSeatChoice<string>();
		keep.Offer( "driver", true, 1.4f );
		keep.Offer( "passenger", false, 1f );
		Assert.Equal( "driver", keep.Best );

		var replace = new VehicleSeatChoice<string>();
		replace.Offer( "driver", true, 1.6f );
		replace.Offer( "passenger", false, 1f );
		Assert.Equal( "passenger", replace.Best );

		var after = new VehicleSeatChoice<string>();
		after.Offer( "passenger", false, 1f );
		after.Offer( "driver", true, 0.9f );
		Assert.Equal( "driver", after.Best );
	}
}
