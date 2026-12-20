using Blam.Vehicles;

namespace HaloWeapons;

public sealed partial class HavokVehicle
{
	// Sandbox actions standing in for each game's vehicle buttons; null where the game has no such button.
	readonly record struct ButtonMap( string Jump, string Crouch, string Trick, string Boost, string EBrake, string Brake, string Up, string Down );

	// Halo 3 brakes with jump (its controls bit 1) and has no e-brake button; Halo 2 has e-brake and brake buttons, given jump and duck here.
	static readonly ButtonMap Halo3Buttons = new( "Jump", "Duck", "Jump", "Run", null, null, "Jump", "Duck" );
	static readonly ButtonMap Halo2Buttons = new( "Jump", "Duck", "Jump", "Run", "Jump", "Duck", "Jump", "Duck" );

	// The Ghost and Chopper also boost on the secondary trigger.
	const string SecondaryBoost = "attack2";

	static Vector2 _testThrottle;
	static RealTimeUntil _testFor;

	[ConCmd( "halo_havok_drive" )]
	public static void TestDrive( float forward, float left, float seconds )
	{
		_testThrottle = new Vector2( forward, left );
		_testFor = seconds;
	}

	HavokVehicleControls ReadControls()
	{
		var driver = Driver;
		var gunner = ActiveGunner;
		var controls = new HavokVehicleControls { HasGunner = gunner.IsValid() && gunner != driver };
		SyncControlThrottle = Vector2.Zero;
		if ( !driver.IsValid() )
		{
			_lookRoll = 0;
			return controls;
		}
		var input = VehicleInput.Of( driver );
		var map = !IsGen3 ? Halo2Buttons : Halo3Buttons;
		var def = Definition;
		controls.HasDriver = true;
		controls.Throttle = _testFor > 0 ? _testThrottle : VehicleInput.SquareStick( input );
		SyncControlThrottle = controls.Throttle;
		controls.DesiredFacing = driver.EyeTransform.Forward;
		controls.LocalDriver = driver.Network.Owner is null || driver.Network.Owner == Connection.Local;
		controls.Jump = VehicleInput.Down( input, map.Jump );
		controls.Crouch = VehicleInput.Down( input, map.Crouch );
		controls.Vertical = (VehicleInput.Down( input, map.Up ) ? 1 : 0) - (VehicleInput.Down( input, map.Down ) ? 1 : 0);
		// Reach's Falcon climbs on jump and dives on duck (Reach's full descend wins over climb), and run toggles the altitude lock (docs/reach/vehicle-sim.md).
		if ( def.ReachVtol is not null )
		{
			controls.Vertical = VehicleInput.Down( input, map.Down ) ? -1 : VehicleInput.Down( input, map.Up ) ? 1 : 0;
			controls.AltitudeLock = VehicleInput.Down( input, map.Boost );
		}
		controls.Trick = VehicleInput.Down( input, map.Trick );
		var secondary = def.Kind is HavokVehicleKind.AlienScout or HavokVehicleKind.Chopper && VehicleInput.Down( input, SecondaryBoost );
		controls.Boost = def.HasBoost && (VehicleInput.Down( input, map.Boost ) || secondary);
		controls.EBrake = VehicleInput.Down( input, map.EBrake );
		controls.Brake = VehicleInput.Down( input, map.Brake );
		controls.LookRoll = def.SpaceFighter?.Look is not null ? _lookRoll : 0;
		return controls;
	}
}
