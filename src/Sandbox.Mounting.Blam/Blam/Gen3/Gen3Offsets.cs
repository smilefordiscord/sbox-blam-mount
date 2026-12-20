using System.Collections.Generic;
using Blam.Gen3.Tags;

namespace Blam.Gen3;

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

	// Readers whose fields ODST moved (docs/odst/README.md).
	public ScenarioOffsets Scenario { get; init; } = new();
	public StructureBspOffsets StructureBsp { get; init; } = new();
	public ModelOffsets Model { get; init; } = new();
	public ObjectOffsets Object { get; init; } = new();
	public GlobalsOffsets Globals { get; init; } = new();
	public RenderMethodOffsets RenderMethod { get; init; } = new();
	public EffectOffsets Effect { get; init; } = new();
	public ScreenEffectOffsets ScreenEffect { get; init; } = new();
	public CameraFxOffsets CameraFx { get; init; } = new();
	public LensFlareOffsets LensFlare { get; init; } = new();
	public AnimationGraphOffsets AnimationGraph { get; init; } = new();
	public RasterizerGlobalsOffsets RasterizerGlobals { get; init; } = new();
	public HudOffsets Hud { get; init; } = new();
	public DecalSystemOffsets DecalSystem { get; init; } = new();
	public LightOffsets Light { get; init; } = new();
	public VisionModeOffsets VisionMode { get; init; } = new();
	public PhysicsModelOffsets PhysicsModel { get; init; } = new();

	// Structure BSP readers whose fields Reach moved (docs/reach/geometry.md).
	public LightmapBspOffsets LightmapBsp { get; init; } = new();
	public ScenarioLightmapOffsets ScenarioLightmap { get; init; } = new();
	public DecoratorSetOffsets DecoratorSet { get; init; } = new();

	// Readers whose fields Reach moved (docs/reach/objects.md).
	public HudInterfaceOffsets HudInterface { get; init; } = new();
	public DamageResponseOffsets DamageResponse { get; init; } = new();

	// A Halo 3 offset moved by a list of (from which Halo 3 offset, how many bytes later) shifts in order.
	public static int Shift( IReadOnlyList<(int From, int Shift)> shifts, int offset )
	{
		var shift = 0;
		foreach ( var (from, by) in shifts )
		{
			if ( offset >= from )
				shift = by;
		}
		return offset + shift;
	}
}
