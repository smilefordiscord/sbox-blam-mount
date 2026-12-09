using HaloShared;

namespace Halo2.Combat;

// The local player's Halo 2 camera shake and impulse (CameraShaker), counted down at the end of each tick and eased between ticks.
public sealed class CameraShake : CameraShaker<Halo2Game> {
	CameraShake() { }
}
