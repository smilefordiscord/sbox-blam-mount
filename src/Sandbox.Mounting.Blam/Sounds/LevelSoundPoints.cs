using CeLoopingSoundDetail = global::Blam.Halo1.Tags.LoopingSoundDetail;

namespace Sandbox.Mounting.Blam;

// A level's sounds out of engine components: looping sounds as sound points, cluster background sounds as soundscape triggers.
static class LevelSoundPoints
{
	// As AddLoopingSound with a random from the seed, which picks the details' offsets the same on every load.
	public static int AddLoopingSound( GameObject go, LoopingSoundResources resources, (float Minimum, float Maximum)? distances, int seed ) =>
		AddLoopingSound( go, resources, distances, new Random( seed * 7919 + 17 ) );

	// A sound point per track and a repeating one per detail sound; returns how many. Each fades the way its sound event does unless distances (world units) above 0 replace the sound's own.
	public static int AddLoopingSound( GameObject go, LoopingSoundResources resources, (float Minimum, float Maximum)? distances, Random random )
	{
		var count = 0;
		foreach ( var track in resources.Tracks )
		{
			var soundEvent = GameResource.Load<SoundEvent>( track.Event.Path );
			if ( soundEvent is null )
				continue;

			// The gain and random pitch are in the event; a volume override would also fix the pitch.
			var component = go.AddComponent<SoundPointComponent>();
			component.SoundEvent = soundEvent;
			component.PlayOnStart = true;
			OverrideDistances( component, distances, track.Event );
			count++;
		}

		foreach ( var detail in resources.Details )
		{
			var soundEvent = GameResource.Load<SoundEvent>( detail.Event.Path );
			if ( soundEvent is null )
				continue;

			// Halo plays a detail at a random offset from the looping sound each time; one offset per placement here.
			var target = go;
			var offset = DetailOffset( detail.Detail, random );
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
			OverrideDistances( component, distances, detail.Event );
			count++;
		}

		return count;
	}

	// The placement's override distances above 0 replace the sound's own minimum and/or maximum.
	static void OverrideDistances( SoundPointComponent component, (float Minimum, float Maximum)? distances, SoundEventLoader sound )
	{
		if ( distances is not { } d || (d.Minimum <= 0 && d.Maximum <= 0) )
			return;

		var minimum = d.Minimum > 0 ? d.Minimum : sound.MinimumDistance;
		var maximum = d.Maximum > 0 ? d.Maximum : sound.MaximumDistance;
		if ( maximum <= 0 )
			return;

		component.DistanceAttenuationOverride = true;
		component.DistanceAttenuation = true;
		component.Distance = maximum * MccMount.WorldScale;
		component.Falloff = SoundEventLoader.Falloff( Math.Clamp( minimum / maximum, 0, 1 ) );
	}

	// A detail's offset from its looping sound: a direction within its yaw and pitch bounds at a distance within its distance bounds; none when the distance bounds are 0 (any distance).
	static Vector3 DetailOffset( CeLoopingSoundDetail detail, Random random )
	{
		if ( detail.DistanceMax <= 0 )
			return Vector3.Zero;

		static float Between( Random random, float a, float b ) => a + (float)random.NextDouble() * (b - a);
		var distance = Between( random, detail.DistanceMin, MathF.Max( detail.DistanceMin, detail.DistanceMax ) );
		var yaw = Between( random, detail.YawMin, detail.YawMax );
		var pitch = Between( random, detail.PitchMin, detail.PitchMax );
		var direction = new Vector3( MathF.Cos( pitch ) * MathF.Cos( yaw ), MathF.Cos( pitch ) * MathF.Sin( yaw ), MathF.Sin( pitch ) );
		return direction * distance * MccMount.WorldScale;
	}

	// A cluster's background sound as a soundscape trigger over its box (s&box units).
	public static void AddSoundscapeBox( GameObject root, string name, Vector3 min, Vector3 max, string soundscapePath )
	{
		var go = new GameObject( root, true, name );
		go.WorldPosition = (min + max) * 0.5f;
		go.Tags.Add( "sound_cluster" );

		var trigger = go.AddComponent<SoundscapeTrigger>();
		trigger.Type = SoundscapeTrigger.TriggerType.Box;
		// Half extents, despite the name.
		trigger.BoxSize = (max - min) * 0.5f;
		trigger.Soundscape = GameResource.Load<Soundscape>( soundscapePath );
	}
}
