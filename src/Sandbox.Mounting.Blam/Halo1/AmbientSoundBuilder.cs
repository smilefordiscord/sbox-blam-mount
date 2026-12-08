using Blam.Halo1;
using Blam.Halo1.Tags;
using Sandbox.Audio;

namespace Sandbox.Mounting.Blam.Halo1;

/// <summary>
/// A level's ambient sound: the looping sounds attached to its sound scenery, played where the
/// objects stand, and per BSP cluster the background sound heard inside it.
/// </summary>
/// <remarks>
/// Everything is engine components and mounted resources (see <see cref="HaloSounds"/>), since
/// the scene is saved and our own component types wouldn't survive that:
/// <list type="bullet">
/// <item>A looping sound's track is one sound file (start sound, then its loop's variations in a
/// random sequence), played by a sound point. Its detail sounds are sound points repeating at
/// Halo's random periods.</item>
/// <item>A cluster's background sound is a soundscape trigger over the cluster's bounds. Only one
/// soundscape plays at a time (the nearest trigger around the listener), like Halo only plays
/// the background sound of the cluster the camera is in.</item>
/// </list>
/// Clusters are approximated by the boxes around their subclusters, which can overlap.
/// Halo's sound environments (reverb presets per cluster) aren't used: s&amp;box's acoustic simulation
/// gives every sound the reverb of the room it's in from the level's collision (see AcousticCollision).
/// </remarks>
static class AmbientSoundBuilder
{
	/// <summary>
	/// Adds the level's sounds a slice at a time, yielding how far it's got (0 to 1) when the slice is due.
	/// </summary>
	public static IEnumerable<float> Build( HaloCeMount host, CacheFile cache, ScenarioTag scenario, BuildSlice slice )
	{
		var sounds = host.Sounds;
		if ( sounds is null )
			yield break;

		var scenery = SoundPlacements.ReadSoundScenery( cache, cache.Scenario );
		var clusters = scenario.StructureBsps.Select( b => ReadClusters( cache, b ) ).ToList();

		// Decode everything the level plays in parallel up front; loading the sound events one by
		// one would decode them one after another.
		foreach ( var tag in scenery.SelectMany( s => s.LoopingSounds ).Distinct() )
			sounds.GetLoopingSound( tag?.Path )?.Prefetch();
		foreach ( var tag in clusters.SelectMany( b => b ).Select( c => c.LoopingSound ).Distinct() )
			sounds.GetLoopingSound( tag?.Path )?.Prefetch( background: true );

		var root = new GameObject( true, "sounds" );
		var count = scenery.Count + clusters.Sum( b => b.Count );
		var done = 0;

		foreach ( var placement in scenery )
		{
			if ( slice.Due )
				yield return (float)done / count;
			done++;
			var position = (Vector3)placement.Position * HaloCeMount.WorldScale;
			foreach ( var tag in placement.LoopingSounds )
			{
				var resources = sounds.GetLoopingSound( tag.Path );
				if ( resources is null )
					continue;

				var go = new GameObject( root, true, System.IO.Path.GetFileName( tag.Path ) );
				go.WorldPosition = position;
				go.Tags.Add( "sound_scenery" );
				AddLoopingSound( go, resources );
			}
		}

		for ( var b = 0; b < clusters.Count; b++ )
		{
			foreach ( var cluster in clusters[b] )
			{
				if ( slice.Due )
					yield return (float)done / count;
				done++;
				var background = sounds.GetLoopingSound( cluster.LoopingSound?.Path );
				if ( background?.Soundscape is null )
					continue;

				var min = (Vector3)cluster.BoundsMin * HaloCeMount.WorldScale;
				var max = (Vector3)cluster.BoundsMax * HaloCeMount.WorldScale;
				var go = new GameObject( root, true, $"bsp {b} cluster {cluster.Cluster}" );
				go.WorldPosition = (min + max) * 0.5f;
				go.Tags.Add( "sound_cluster" );

				var trigger = go.AddComponent<SoundscapeTrigger>();
				trigger.Type = SoundscapeTrigger.TriggerType.Box;
				// Half extents, despite the name.
				trigger.BoxSize = (max - min) * 0.5f;
				trigger.Soundscape = GameResource.Load<Soundscape>( background.Soundscape.Path );
			}
		}
	}

	static List<ClusterBackgroundSound> ReadClusters( CacheFile cache, StructureBspReference bsp ) =>
		SoundPlacements.ReadClusterBackgroundSounds( cache, bsp ).OrderBy( c => c.Cluster ).ToList();

	/// <summary>
	/// A sound point per track of a looping sound, and one per detail sound repeating at Halo's
	/// random periods.
	/// </summary>
	/// <remarks>
	/// Each fades with distance the way its sound event does: Halo fades a looping sound's tracks
	/// and details by their own sounds' minimum and maximum distances. The looping sound's own
	/// maximum distance only decides whether it plays at all.
	/// </remarks>
	public static void AddLoopingSound( GameObject go, LoopingSoundResources resources )
	{
		foreach ( var track in resources.Tracks )
		{
			var soundEvent = GameResource.Load<SoundEvent>( track.Event.Path );
			if ( soundEvent is null )
				continue;

			// The gain and random pitch are in the event; overriding the volume would also fix the pitch.
			var component = go.AddComponent<SoundPointComponent>();
			component.SoundEvent = soundEvent;
			component.PlayOnStart = true;
		}

		foreach ( var detail in resources.Details )
		{
			var soundEvent = GameResource.Load<SoundEvent>( detail.Event.Path );
			if ( soundEvent is null )
				continue;

			// Halo plays a detail at a random offset from the looping sound each time. MCC's maps
			// all have no offset (distance bounds 0); otherwise pick one offset per placement.
			var target = go;
			var offset = DetailOffset( detail.Detail );
			if ( offset != Vector3.Zero )
			{
				target = new GameObject( go, true, $"detail {detail.Index}" );
				target.LocalPosition = offset;
			}

			var component = target.AddComponent<SoundPointComponent>();
			component.SoundEvent = soundEvent;
			component.PlayOnStart = false;
			component.Repeat = true;
			component.MinRepeatTime = MathF.Max( 0.1f, detail.MinPeriod );
			component.MaxRepeatTime = MathF.Max( component.MinRepeatTime, detail.MaxPeriod );
		}
	}

	static Vector3 DetailOffset( LoopingSoundDetail detail )
	{
		if ( detail.DistanceMax <= 0 )
			return Vector3.Zero;

		var distance = Random.Shared.Float( detail.DistanceMin, MathF.Max( detail.DistanceMin, detail.DistanceMax ) );
		var yaw = Random.Shared.Float( detail.YawMin, detail.YawMax );
		var pitch = Random.Shared.Float( detail.PitchMin, detail.PitchMax );
		var direction = new Vector3( MathF.Cos( pitch ) * MathF.Cos( yaw ), MathF.Cos( pitch ) * MathF.Sin( yaw ), MathF.Sin( pitch ) );
		return direction * distance * HaloCeMount.WorldScale;
	}
}
