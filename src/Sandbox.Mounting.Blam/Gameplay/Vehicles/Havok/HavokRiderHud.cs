namespace HaloWeapons;

// What Halo 2 and the Gen3 games draw at the crosshair for a vehicle rider: the seat's unit HUD (the seat's own, else the vehicle's; the Warthog driver's reticle) and the HUD of every vehicle weapon the rider fires (a gunner's turret, a Ghost or Scorpion driver's gun).
// No vehicle has both, and a passenger whose seat keeps weapons out sees their own weapon's HUD, in the third person camera too.
public sealed class HavokRiderHud
{
	public string Game { get; private init; }
	public string SeatHud { get; private init; }
	public HavokVehicle Vehicle { get; private init; }
	public IReadOnlyList<HavokVehicle> Guns { get; private init; }
	public bool AllowsWeapons { get; private init; }

	public static HavokRiderHud For( PlayerController rider )
	{
		if ( !rider.IsValid() || rider.GetComponentInParent<HavokSeat>( false ) is not { } seat || seat.GetOccupant() != rider || seat.Vehicle is not { } vehicle ) return null;
		var root = vehicle.ParentVehicle.IsValid() ? vehicle.ParentVehicle : vehicle;
		var guns = new List<HavokVehicle>();
		AddGun( root, rider, guns );
		foreach ( var turret in root.ChildTurrets ) AddGun( turret, rider, guns );
		return new HavokRiderHud { Game = vehicle.GameIdent, SeatHud = seat.Tag?.HudTagPath, Vehicle = root, Guns = guns, AllowsWeapons = seat.AllowWeapons };
	}

	static void AddGun( HavokVehicle vehicle, PlayerController rider, List<HavokVehicle> guns )
	{
		if ( vehicle.IsValid() && vehicle.ActiveGunner == rider && vehicle.GunTag is not null ) guns.Add( vehicle );
	}

	public bool IsGen3 => HaloShared.HaloGames.IsGen3( Game );
}
