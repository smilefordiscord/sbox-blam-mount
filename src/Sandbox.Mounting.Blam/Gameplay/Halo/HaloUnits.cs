using HaloShared;

namespace Halo;

// Halo CE's unit conversions (WorldUnits) and its gravity.
public sealed class HaloUnits : WorldUnits {
	HaloUnits() { }

	// Halo's gravity in WU per tick².
	public const float GravityPerTick = 0.0035651792f;

	// Gravity in inches per second².
	public static float Gravity => GravityPerTick * TicksPerSecond * TicksPerSecond * WorldScale;
}
