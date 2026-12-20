using Blam.Halo3.Tags;

namespace Blam.Halo3;

// Where the shared Gen3 readers find the fields that moved between the games, one record per reader; every default is Halo 3's.
public sealed record Gen3Offsets
{
	// Fields ODST moved (docs/odst/README.md).
	public ScenarioOffsets Scenario { get; init; } = new();
	public StructureBspOffsets StructureBsp { get; init; } = new();
}
