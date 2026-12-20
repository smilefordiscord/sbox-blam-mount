using Blam.Halo3;
using Blam.Halo3.Tags;

namespace Sandbox.Mounting.Blam.Halo3;

// A Gen3 level's ambient sound, as Halo2/LevelSounds.cs builds Halo 2's out of engine components and the looping sound resources Halo3Sounds registers:
// sound scenery (a sound point per track of each looping sound the ssce attaches, a repeating one per detail, with the placement's override distance envelope) and per BSP cluster the acoustics palette's background sound as a soundscape trigger over the cluster's box.
// Not done: objects' attached looping sounds (needs object placements and model markers, see the TODO in Build), sound environments (DSP), inside-cluster sounds, cylinder/pill volumes, adjacent-cluster fades.
static class LevelSounds
{
	// bspIndices: the scenario's structure BSPs the scene has (a zone set's); null for all of them.
	public static void Build( Gen3Mount mount, CacheFile cache, IReadOnlyCollection<int> bspIndices = null )
	{
		if ( mount.Sounds.Banks is null )
			return;

		var scenario = cache.Scenario;
		var root = new GameObject( true, "sounds" );
		var counts = (Scenery: 0, Clusters: 0, Points: 0);
		List<SoundSceneryPlacement> scenery = [];
		List<(int BspIndex, ClusterSound Cluster)> clusters = [];

		// Decode what the level plays in parallel up front; loading the events one by one below would decode them one after another.
		try
		{
			scenery = SoundPlacements.ReadSoundScenery( scenario ).Where( p => p.IsPlaced && p.InAnyBsp( bspIndices ) ).ToList();
			foreach ( var attachment in scenery.SelectMany( p => p.Sounds ) )
				mount.Sounds.GetLoopingSound( attachment.LoopingSound.Path )?.Prefetch();

			var bsps = new ScenarioStructureBsps( cache ).Bsps.Where( b => b.Bsp is not null && (bspIndices is null || bspIndices.Contains( b.Index )) );
			clusters = bsps.SelectMany( b => SoundPlacements.ReadClusterSounds( scenario, b.Bsp ).Select( c => (b.Index, c) ) ).ToList();
			foreach ( var path in clusters.Select( c => c.Cluster.BackgroundSound?.Path ).Distinct() )
				mount.Sounds.GetLoopingSound( path )?.Prefetch( background: true );
		}
		catch ( Exception e )
		{
			mount.Logger.Warning( e, $"{cache.Name}: couldn't read the level's sounds: {e.Message}" );
		}

		try
		{
			foreach ( var placement in scenery )
			{
				foreach ( var attachment in placement.Sounds )
				{
					var resources = mount.Sounds.GetLoopingSound( attachment.LoopingSound.Path );
					if ( resources is null )
						continue;

					var go = new GameObject( root, true, System.IO.Path.GetFileName( attachment.LoopingSound.Path ) );
					go.WorldPosition = (Vector3)placement.Position * Halo3Mount.WorldScale;
					go.Tags.Add( "sound_scenery" );
					counts.Points += LevelSoundPoints.AddLoopingSound( go, resources, placement.OverrideDistances, placement.Index );
					counts.Scenery++;
				}
			}
		}
		catch ( Exception e )
		{
			mount.Logger.Warning( e, $"{cache.Name}: couldn't place the sound scenery: {e.Message}" );
		}

		// TODO(scenario/lead): looping sounds of placed scenery/machines/controls (SoundPlacements.GetAttachedLoopingSounds on the object tag, empty PrimaryScale only) at the attachment's marker, once object placements and markers are readable; LevelSoundPoints.AddLoopingSound( go, resources, null, seed ) does the rest.

		try
		{
			counts.Clusters += AddClusters( mount, clusters, root );
		}
		catch ( Exception e )
		{
			mount.Logger.Warning( e, $"{cache.Name}: couldn't read the clusters' sounds: {e.Message}" );
		}

		mount.Logger.Info( $"{cache.Name}: {counts.Scenery} sound scenery sounds ({counts.Points} sound points), {counts.Clusters} cluster background sounds" );
	}

	// Each cluster's background sound as a soundscape trigger over its box; sorted across all BSPs so smaller playable boxes are added after giant shared vista boxes and win where boxes overlap.
	static int AddClusters( Gen3Mount mount, IEnumerable<(int BspIndex, ClusterSound Cluster)> clusters, GameObject root )
	{
		var count = 0;
		foreach ( var (bspIndex, cluster) in clusters.OrderByDescending( c => Volume( c.Cluster ) ) )
		{
			var background = mount.Sounds.GetLoopingSound( cluster.BackgroundSound?.Path );
			if ( background?.Soundscape is null )
				continue;

			var min = (Vector3)cluster.BoundsMin * Halo3Mount.WorldScale;
			var max = (Vector3)cluster.BoundsMax * Halo3Mount.WorldScale;
			if ( min.x > max.x || min.y > max.y || min.z > max.z )
				continue;

			// Flat clusters (a doorway) still need some height to stand in.
			max = Vector3.Max( max, min + 1 );

			LevelSoundPoints.AddSoundscapeBox( root, $"bsp {bspIndex} cluster {cluster.Cluster}", min, max, background.Soundscape.Path );
			count++;
		}

		return count;
	}

	static float Volume( ClusterSound c )
	{
		var size = c.BoundsMax - c.BoundsMin;
		return MathF.Max( size.X, 0 ) * MathF.Max( size.Y, 0 ) * MathF.Max( size.Z, 0 );
	}
}
