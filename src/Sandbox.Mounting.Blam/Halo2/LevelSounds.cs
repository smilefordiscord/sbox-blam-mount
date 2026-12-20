using Blam.Halo2;
using Blam.Halo2.Tags;
using Sandbox.Audio;

namespace Sandbox.Mounting.Blam.Halo2;

/// <summary>
/// A Halo 2 level's ambient sound, built like the Halo CE mount's (Halo1/AmbientSoundBuilder.cs) out of engine
/// components and the looping sound resources <see cref="Halo2Sounds"/> registers, so the scene survives being saved:
/// <list type="bullet">
/// <item>Sound scenery (waves, wind, gulls, distant battle): a sound point per track of each looping sound the
/// <c>ssce</c> attaches, and a repeating one per detail sound, at the placement; the placement's override distances
/// (above 0) replace every one of those sounds' own minimum/maximum distance, as Halo 2 does.</item>
/// <item>Placed objects' looping sounds (Zanzibar's wheel blades and flywheel pegs): the same at the attachment's marker
/// in the model's default pose, at the sounds' own distances. Sounds an object function scales (vehicle engines, turret
/// motors) depend on the game and are left out.</item>
/// <item>Per structure BSP cluster: the background sound as a soundscape trigger over the cluster's box (its details
/// play at the listener, as in Halo).</item>
/// </list>
/// Halo 2's sound environments (reverb presets per cluster) aren't used: s&amp;box's acoustic simulation gives every
/// sound the reverb of the room it's in from the level's collision (see AcousticCollision).
/// Details play at a fixed offset from their looping sound (Halo picks a new one each time; with distance bounds 0, most
/// of them, Halo plays them at the looping sound itself, as here).
/// </summary>
/// <remarks>
/// Not done: vertical cylinder sound scenery (heard only above its origin up to its
/// height, by horizontal distance; spheres here), the background sounds' adjacent-cluster fades (Halo fades a neighbour
/// cluster's sound in over its cutoff distance from the portal; here the box the listener is in wins) and their
/// interior/portal/exterior scales, the inside-cluster sounds (Derelict, High Plains; one soundscape plays at a time),
/// and the looping sounds' existence radius (lsnd maximum distance).
/// </remarks>
static class LevelSounds
{
	/// <summary>
	/// Kinds of placements the scene places (<see cref="ScenarioObjectsBuilder"/>), whose looping sounds play.
	/// </summary>
	static readonly HashSet<string> PlacedKinds = ["scenery", "machine", "control", "light fixture", "crate"];

	public static void Build( Halo2Mount host, CacheFile cache, ScenarioTag scenario )
	{
		var sounds = host.Sounds;
		if ( sounds is null )
			return;

		var root = new GameObject( true, "sounds" );
		var counts = (Scenery: 0, Objects: 0, Clusters: 0, Points: 0);

		// Decode what the level plays in parallel up front, as the Halo CE mount does: loading the sound events one by
		// one below would decode them one after another.
		try
		{
			foreach ( var attachment in SoundPlacements.ReadSoundScenery( cache.Scenario ).SelectMany( p => p.Sounds ) )
				sounds.GetLoopingSound( attachment.LoopingSound.Path )?.Prefetch();

			var backgrounds = scenario.StructureBsps.Where( b => b.Bsp is not null )
				.SelectMany( b => SoundPlacements.ReadClusterSounds( b.Bsp ) ).Select( c => c.BackgroundSound?.Path ).Distinct();
			foreach ( var path in backgrounds )
				sounds.GetLoopingSound( path )?.Prefetch( background: true );
		}
		catch ( Exception e )
		{
			host.Logger.Warning( e, $"{cache.Name}: couldn't read the level's sounds: {e.Message}" );
		}

		try
		{
			foreach ( var placement in SoundPlacements.ReadSoundScenery( cache.Scenario ) )
			{
				// Placed only by scripts, or never.
				if ( (placement.Flags & 0x41) != 0 )
					continue;

				// Halo 2 hands each override above 0 to every track and detail the sound scenery's looping
				// sounds start, replacing their own minimum or maximum distance; the ssce's own bounds (+0xBC) aren't used.
				var distances = new global::Blam.Halo3.SoundDistances( 0, 0, placement.DistanceMin, 0, 0, placement.DistanceMax, 0 );

				foreach ( var attachment in placement.Sounds )
				{
					var resources = sounds.GetLoopingSound( attachment.LoopingSound.Path );
					if ( resources is null )
						continue;

					var go = new GameObject( root, true, System.IO.Path.GetFileName( attachment.LoopingSound.Path ) );
					go.WorldPosition = (Vector3)placement.Position * Halo2Mount.WorldScale;
					go.Tags.Add( "sound_scenery" );
					counts.Points += LevelSoundPoints.AddLoopingSound( go, resources, distances, placement.Index );
					counts.Scenery++;
				}
			}
		}
		catch ( Exception e )
		{
			host.Logger.Warning( e, $"{cache.Name}: couldn't place the sound scenery: {e.Message}" );
		}

		try
		{
			counts.Objects += AddObjectSounds( sounds, cache, root, ref counts.Points );
		}
		catch ( Exception e )
		{
			host.Logger.Warning( e, $"{cache.Name}: couldn't place the objects' looping sounds: {e.Message}" );
		}

		try
		{
			for ( var b = 0; b < scenario.StructureBsps.Count; b++ )
			{
				if ( scenario.StructureBsps[b].Bsp is { } bsp )
					counts.Clusters += AddClusters( sounds, bsp, b, root );
			}
		}
		catch ( Exception e )
		{
			host.Logger.Warning( e, $"{cache.Name}: couldn't read the clusters' sounds: {e.Message}" );
		}

		host.Logger.Info( $"{cache.Name}: {counts.Scenery} sound scenery sounds, {counts.Objects} object sounds ({counts.Points} sound points), {counts.Clusters} cluster sound volumes" );
	}

	/// <summary>
	/// Looping sounds that placed objects attach without a scale function.
	/// </summary>
	static int AddObjectSounds( Halo2Sounds sounds, CacheFile cache, GameObject root, ref int points )
	{
		var count = 0;
		var attachments = new Dictionary<TagEntry, IReadOnlyList<ObjectSoundAttachment>>();
		foreach ( var placement in new ScenarioObjects( cache.Scenario ).Objects )
		{
			if ( !PlacedKinds.Contains( placement.Kind ) || placement.NotAutomatically || !ObjectTag.IsObject( placement.Object ) )
				continue;

			if ( !attachments.TryGetValue( placement.Object, out var list ) )
				attachments[placement.Object] = list = SoundPlacements.GetAttachedLoopingSounds( placement.Object ).Where( a => string.IsNullOrEmpty( a.PrimaryScale ) ).ToList();

			if ( list.Count == 0 )
				continue;

			var model = RenderModel( placement.Object );
			foreach ( var attachment in list )
			{
				var resources = sounds.GetLoopingSound( attachment.LoopingSound.Path );
				if ( resources is null )
					continue;

				var marker = string.IsNullOrEmpty( attachment.Marker ) ? null : model?.FindMarker( attachment.Marker );
				var position = placement.Transform( marker?.Translation ?? System.Numerics.Vector3.Zero );
				var go = new GameObject( root, true, $"{System.IO.Path.GetFileName( placement.Object.Path )} {System.IO.Path.GetFileName( attachment.LoopingSound.Path )}" );
				go.WorldPosition = (Vector3)position * Halo2Mount.WorldScale;
				go.Tags.Add( "object_sound" );
				points += LevelSoundPoints.AddLoopingSound( go, resources, null, count );
				count++;
			}
		}

		return count;
	}

	static RenderModelTag RenderModel( TagEntry objectTag )
	{
		var obj = new ObjectTag( objectTag );
		if ( obj.Model is not { Address: not 0 } hlmtTag || hlmtTag.Class != ModelTag.Class )
			return null;

		var hlmt = new ModelTag( hlmtTag );
		return hlmt.RenderModel is { Address: not 0 } tag && tag.Class == RenderModelTag.Class ? new RenderModelTag( tag ) : null;
	}

	/// <summary>
	/// A cluster's background sound as a soundscape trigger over its box.
	/// </summary>
	static int AddClusters( Halo2Sounds sounds, TagEntry bsp, int bspIndex, GameObject root )
	{
		var count = 0;
		foreach ( var cluster in SoundPlacements.ReadClusterSounds( bsp ) )
		{
			var min = (Vector3)cluster.BoundsMin * Halo2Mount.WorldScale;
			var max = (Vector3)cluster.BoundsMax * Halo2Mount.WorldScale;
			if ( min.x > max.x || min.y > max.y || min.z > max.z )
				continue;

			var background = sounds.GetLoopingSound( cluster.BackgroundSound?.Path );
			if ( background?.Soundscape is null )
				continue;

			// Flat clusters (a doorway) still need some height to stand in.
			max = Vector3.Max( max, min + 1 );

			LevelSoundPoints.AddSoundscapeBox( root, $"bsp {bspIndex} cluster {cluster.Cluster}", min, max, background.Soundscape.Path );
			count++;
		}

		return count;
	}
}
