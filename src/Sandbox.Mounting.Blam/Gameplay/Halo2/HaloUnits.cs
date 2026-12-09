using HaloShared;

namespace Halo2.Combat;

// Halo 2's unit conversions (WorldUnits) and its gravity.
public sealed class HaloUnits : WorldUnits {
	HaloUnits() { }

	// Halo 2's physics gravity in WU per second².
	public const float GravityPerSecond = 4.17126f;

	// Gravity in inches per second².
	public static float Gravity => GravityPerSecond * WorldScale;
}
