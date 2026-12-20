using Blam.Gen3;
using Blam.Gen3.Tags;

namespace Sandbox.Mounting.Blam.Gen3;

// A Gen3 level's ambient sound: sphere sound scenery as sound points, cylinder/pill/cone sound scenery and placed-object looping sounds driven per scene by Gen3LevelAudio, and BSP cluster background sounds as soundscape triggers.
// Not done: sound environments (DSP), inside-cluster sounds, adjacent-cluster fades.
static class LevelSounds
{
	public const string SoundSceneryTagPrefix = "h3ssce_";
	public const string ObjectSoundTagPrefix = "h3objsnd_";

	// Placed object kinds whose obje-attached looping sounds play at rest (vehicles, weapons and equipment run on their own gameplay systems).
	public static readonly HashSet<PlacementKind> ObjectSoundKinds = [PlacementKind.Scenery, PlacementKind.Machine, PlacementKind.Control, PlacementKind.Terminal, PlacementKind.Crate];

	public static string SoundSceneryTag( int index ) => $"{SoundSceneryTagPrefix}{index}";

	public static string ObjectSoundTag( PlacementKind kind, int index ) => $"{ObjectSoundTagPrefix}{(int)kind}_{index}";

	// bspIndices: the scenario's structure BSPs the scene has (a zone set's); null for all of them.
	public static void Build( Gen3Mount mount, CacheFile cache, IReadOnlyCollection<int> bspIndices = null, ScenarioPlan plan = null )
	{
		if ( mount.Sounds.Banks is null )
			return;

		var scenario = cache.Scenario;
		var root = new GameObject( true, "sounds" );
		var counts = (Scenery: 0, Volumes: 0, Objects: 0, Clusters: 0, Points: 0);
		List<SoundSceneryPlacement> scenery = [];
		List<(int BspIndex, ClusterSound Cluster)> clusters = [];

		// Decode what the level plays in parallel up front; loading the events one by one below would decode them one after another.
		try
		{
			scenery = SoundPlacements.ReadSoundScenery( scenario ).Where( p => p.IsPlaced && p.InAnyBsp( bspIndices ) ).ToList();
			foreach ( var attachment in scenery.SelectMany( p => p.Sounds ) )
				mount.Sounds.GetLoopingSound( attachment.LoopingSound.Path )?.Prefetch();

			if ( plan is not null )
			{
				var prefetched = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
				foreach ( var planned in plan.Objects )
				{
					var placement = planned.Placement;
					if ( planned.Marker || placement.Sky >= 0 || !ObjectSoundKinds.Contains( placement.Kind ) )
						continue;
					foreach ( var (attachment, _) in SoundPlacements.GetActiveObjectLoopingSounds( placement.Object ) )
					{
						if ( prefetched.Add( attachment.LoopingSound.Path ) )
							mount.Sounds.GetLoopingSound( attachment.LoopingSound.Path )?.Prefetch();
						counts.Objects++;
					}
				}
			}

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
				var shaped = placement.Volume().HasVolumeOrCone;
				foreach ( var attachment in placement.Sounds )
				{
					var resources = mount.Sounds.GetLoopingSound( attachment.LoopingSound.Path );
					if ( resources is null )
						continue;

					var go = new GameObject( root, true, System.IO.Path.GetFileName( attachment.LoopingSound.Path ) );
					go.WorldPosition = (Vector3)placement.Position * Halo3Mount.WorldScale;
					go.Tags.Add( "sound_scenery" );
					if ( shaped )
					{
						// Cylinder, pill and cone emitters are positioned and attenuated per scene by Gen3LevelAudio.
						go.Tags.Add( SoundSceneryTag( placement.Index ) );
						counts.Volumes++;
					}
					else
					{
						counts.Points += LevelSoundPoints.AddLoopingSound( go, resources, placement.OverrideDistances, placement.Index );
					}
					counts.Scenery++;
				}
			}
		}
		catch ( Exception e )
		{
			mount.Logger.Warning( e, $"{cache.Name}: couldn't place the sound scenery: {e.Message}" );
		}

		try
		{
			counts.Clusters += AddClusters( mount, clusters, root );
		}
		catch ( Exception e )
		{
			mount.Logger.Warning( e, $"{cache.Name}: couldn't read the clusters' sounds: {e.Message}" );
		}

		mount.Logger.Info( $"{cache.Name}: {counts.Scenery} sound scenery sounds ({counts.Points} sound points, {counts.Volumes} volume/cone), {counts.Objects} object sounds, {counts.Clusters} cluster background sounds" );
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
