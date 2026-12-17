using System;
using System.Reflection;

namespace HaloWeapons;

// Driver input shared by the CE and Havok vehicles: the rider's machine, the move stick (analog where the connection has a gamepad, keys otherwise) and button reads.
public static class VehicleInput
{
	const float StickDeadZone = 0.1f;

	// The rider's machine: its own input, or the host's copy of a client's.
	public static Connection Of( PlayerController rider ) => rider.Network.Owner ?? Connection.Local;

	// The move stick in the facing frame, x forward and y left, at most length 1.
	public static Vector2 Stick( Connection input )
	{
		var stick = RawStick( input );
		return stick.Length > 1 ? stick.Normal : stick;
	}

	// Halo 2 and Halo 3 read each axis on its own, so a key diagonal is (1, 1): normalising it cost a Warthog its top gears.
	public static Vector2 SquareStick( Connection input )
	{
		var stick = RawStick( input );
		return new Vector2( Math.Clamp( stick.x, -1, 1 ), Math.Clamp( stick.y, -1, 1 ) );
	}

	static Vector2 RawStick( Connection input )
	{
		var stick = new Vector2( -input.GetAnalog( InputAnalog.LeftStickY ), -input.GetAnalog( InputAnalog.LeftStickX ) );
		if ( stick.Length < StickDeadZone )
			stick = new Vector2( Axis( input, "Forward", "Backward" ), Axis( input, "Left", "Right" ) );
		return stick;
	}

	public static float Axis( Connection input, string positive, string negative ) =>
		(input.Down( positive ) ? 1 : 0) - (input.Down( negative ) ? 1 : 0);

	public static bool Down( Connection input, string action ) => !string.IsNullOrEmpty( action ) && input.Down( action );
}

// Sandbox's Physgun is a game type the mount can't reference: its IsGrabbing( root ) is found once by name, and the held guns are listed once per fixed step for every vehicle.
public static class PhysgunGrab
{
	static MethodInfo _isGrabbing;
	static Type _type;
	static readonly List<Component> _guns = new();
	static readonly object[] _arguments = new object[1];
	static Scene _scene;
	static double _listed = double.NaN;

	public static bool Holds( Scene scene, GameObject root )
	{
		List( scene );
		_arguments[0] = root;
		foreach ( var gun in _guns )
			if ( gun.IsValid() && _isGrabbing?.Invoke( gun, _arguments ) is true ) return true;
		return false;
	}

	static void List( Scene scene )
	{
		if ( _scene == scene && _listed == Time.NowDouble ) return;
		_scene = scene;
		_listed = Time.NowDouble;
		_guns.Clear();
		foreach ( var player in scene.GetAllComponents<PlayerController>() )
		{
			foreach ( var weapon in player.GameObject.GetComponentsInChildren<BaseCombatWeapon>() )
			{
				var type = weapon.GetType();
				if ( type.Name != "Physgun" ) continue;
				if ( type != _type )
				{
					_type = type;
					_isGrabbing = type.GetMethod( "IsGrabbing", BindingFlags.Instance | BindingFlags.Public, [typeof( GameObject )] );
				}
				_guns.Add( weapon );
			}
		}
	}
}
