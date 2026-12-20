namespace Blam.Halo3;

// Per-game tag field offsets and element sizes for Gen3 readers; defaults are Halo 3's.
public sealed record Gen3Offsets
{
	public SoundClassesOffsets SoundClasses { get; init; } = new();
	public SoundGestaltOffsets SoundGestalt { get; init; } = new();
	public SoundTagOffsets SoundTag { get; init; } = new();
	public LoopingSoundOffsets LoopingSound { get; init; } = new();
	public SoundPlacementsOffsets SoundPlacements { get; init; } = new();
}
