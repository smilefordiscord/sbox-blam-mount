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

	public RenderGeometryOffsets RenderGeometry { get; init; } = new();
	public RenderModelOffsets RenderModel { get; init; } = new();
	public BitmapOffsets Bitmap { get; init; } = new();

	// The multiplayer Spartan in matg (PlayerRepresentation).
	public PlayerRepresentationOffsets PlayerRepresentation { get; init; } = new();
}
