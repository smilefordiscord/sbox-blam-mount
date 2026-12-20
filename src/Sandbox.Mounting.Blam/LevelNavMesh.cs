namespace Sandbox.Mounting.Blam;

// s&box's navmesh leaves out bodies tagged nonav: level helpers nobody walks on (sky walls, water volumes) would otherwise stretch its bounds over the whole sky, Reach forge_halo's to ~830k tiles.
static class LevelNavMesh
{
	public const string ExcludedTag = "nonav";
}
