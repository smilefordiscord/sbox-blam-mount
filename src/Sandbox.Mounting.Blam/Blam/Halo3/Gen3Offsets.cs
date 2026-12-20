using Blam.Halo3.Tags;

namespace Blam.Halo3;

// Per-game tag field offsets and element sizes for Gen3 readers; defaults are Halo 3's.
public sealed record Gen3Offsets
{
	public SoundClassesOffsets SoundClasses { get; init; } = new();
	public SoundGestaltOffsets SoundGestalt { get; init; } = new();
	public SoundTagOffsets SoundTag { get; init; } = new();
	public LoopingSoundOffsets LoopingSound { get; init; } = new();
	public SoundPlacementsOffsets SoundPlacements { get; init; } = new();

	// Readers whose fields ODST moved (docs/odst/README.md).
	public ScenarioOffsets Scenario { get; init; } = new();
	public StructureBspOffsets StructureBsp { get; init; } = new();
}
