using Blam.Halo3;

namespace Sandbox.Mounting.Blam.Halo3;

// A Halo 3 level's ambient sound, as Halo2/LevelSounds.cs builds Halo 2's out of engine components and the looping sound resources Halo3Sounds registers:
// sound scenery (a sound point per track of each looping sound the ssce attaches, a repeating one per detail, the placement's override distances above 0 replacing the sounds' own) and per BSP cluster the acoustics palette's background sound as a soundscape trigger over the cluster's box.
// Not done: objects' attached looping sounds (needs object placements and model markers, see the TODO in Build), sound environments (DSP), inside-cluster sounds, cylinder volumes, adjacent-cluster fades.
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
		uint? bspMask = null;
		if ( bspIndices is not null )
		{
			var mask = 0u;
			foreach ( var b in bspIndices )
			{
				if ( b >= 0 && b < 32 )
					mask |= 1u << b;
			}
			bspMask = mask;
		}
		bool PlacedHere( SoundSceneryPlacement p ) => p.IsPlaced && (bspMask is null || p.InBsps( bspMask.Value ));

		// Decode what the level plays in parallel up front; loading the events one by one below would decode them one after another.
		try
		{
			foreach ( var attachment in SoundPlacements.ReadSoundScenery( scenario ).Where( PlacedHere ).SelectMany( p => p.Sounds ) )
				mount.Sounds.GetLoopingSound( attachment.LoopingSound.Path )?.Prefetch();

			var bsps = SoundPlacements.StructureBsps( scenario );
			var backgrounds = Enumerable.Range( 0, bsps.Count ).Where( b => bsps[b] is not null && (bspIndices is null || bspIndices.Contains( b )) )
				.SelectMany( b => SoundPlacements.ReadClusterSounds( scenario, bsps[b] ) ).Select( c => c.BackgroundSound?.Path ).Distinct();
			foreach ( var path in backgrounds )
				mount.Sounds.GetLoopingSound( path )?.Prefetch( background: true );
		}
		catch ( Exception e )
		{
			mount.Logger.Warning( e, $"{cache.Name}: couldn't read the level's sounds: {e.Message}" );
		}

		try
		{
			foreach ( var placement in SoundPlacements.ReadSoundScenery( scenario ) )
			{
				if ( !PlacedHere( placement ) )
					continue;

				var distances = (placement.DistanceMin, placement.DistanceMax);
				foreach ( var attachment in placement.Sounds )
				{
					var resources = mount.Sounds.GetLoopingSound( attachment.LoopingSound.Path );
					if ( resources is null )
						continue;

					var go = new GameObject( root, true, System.IO.Path.GetFileName( attachment.LoopingSound.Path ) );
					go.WorldPosition = (Vector3)placement.Position * Halo3Mount.WorldScale;
					go.Tags.Add( "sound_scenery" );
					counts.Points += LevelSoundPoints.AddLoopingSound( go, resources, distances, placement.Index );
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
			var bsps = SoundPlacements.StructureBsps( scenario );
			for ( var b = 0; b < bsps.Count; b++ )
			{
				if ( bsps[b] is not null && (bspIndices is null || bspIndices.Contains( b )) )
					counts.Clusters += AddClusters( mount, scenario, bsps[b], b, root );
			}
		}
		catch ( Exception e )
		{
			mount.Logger.Warning( e, $"{cache.Name}: couldn't read the clusters' sounds: {e.Message}" );
		}

		mount.Logger.Info( $"{cache.Name}: {counts.Scenery} sound scenery sounds ({counts.Points} sound points), {counts.Clusters} cluster background sounds" );
	}

	// Each cluster's background sound as a soundscape trigger over its box; smaller boxes are added later so they win where boxes overlap.
	static int AddClusters( Gen3Mount mount, TagEntry scenario, TagEntry bsp, int bspIndex, GameObject root )
	{
		var count = 0;
		foreach ( var cluster in SoundPlacements.ReadClusterSounds( scenario, bsp ).OrderByDescending( Volume ) )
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
