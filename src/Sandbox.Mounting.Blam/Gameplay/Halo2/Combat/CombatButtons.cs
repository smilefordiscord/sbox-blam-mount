using HaloShared;

namespace Halo2.Combat;

// Halo 2's combat buttons as CombatSim reads them, from halo2sbox's SpartanCommand.
public static class CombatButtons {
	public const ushort Fire = HaloButtons.Fire, Zoom = HaloButtons.Zoom, Melee = HaloButtons.Melee, Grenade = HaloButtons.Grenade, Reload = HaloButtons.Reload,
		Switch = HaloButtons.Switch, SwitchGrenade = HaloButtons.SwitchGrenade, Use = HaloButtons.Use, FireLeft = 256;

	public const ushort All = 511;
}
