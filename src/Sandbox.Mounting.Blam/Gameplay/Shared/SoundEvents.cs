using System;
using System.Threading.Tasks;

namespace HaloShared;

// One game's mount sound events, which the mount builds on demand: loaded and cached by path, Halo's choice of permutation, and a permutation played with the event's own settings.
// forgetsFinishedLoads drops a load that finished at once instead of keeping its task (Halo 2's); Halo CE keeps it, so an event the resource library reset is never reloaded.
public sealed class SoundEvents( bool forgetsFinishedLoads ) {
	readonly Dictionary<string, SoundEvent> _loaded = new();
	readonly Dictionary<string, Task<SoundEvent>> _loading = new();
	readonly HashSet<string> _missing = new();

	// Seconds a sound may start late after being asked for while still loading.
	const float MaxLateStart = 0.3f;

	public int LoadedCount => _loaded.Count;

	// Joining a game resets the resource library and destroys cached events, so dead ones are dropped and reloaded.
	public bool TryLoaded( string path, out SoundEvent e ) {
		if ( !_loaded.TryGetValue( path, out e ) ) return false;
		if ( e.IsValid() ) return true;
		_loaded.Remove( path );
		e = null;
		return false;
	}

	public Task<SoundEvent> Request( string path ) {
		if ( _loading.TryGetValue( path, out var task ) ) return task;
		if ( _missing.Contains( path ) ) return Task.FromResult<SoundEvent>( null );

		task = LoadAsync( path );
		// An event already in the library loads at once, and a finished task left here would never reload.
		if ( !forgetsFinishedLoads || !task.IsCompleted ) _loading[path] = task;
		return task;
	}

	async Task<SoundEvent> LoadAsync( string path ) {
		SoundEvent e = null;
		try {
			e = await ResourceLibrary.LoadAsync<SoundEvent>( path );
		}
		catch ( Exception ex ) {
			Log.Warning( $"Couldn't load {path}: {ex.Message}" );
		}

		_loading.Remove( path );
		if ( e is null ) _missing.Add( path );
		else _loaded[path] = e;
		return e;
	}

	// The event once loaded, or null if it's missing or loaded too late to start.
	public async Task<SoundEvent> LoadedInTime( string path ) {
		var asked = RealTime.Now;
		var e = await Request( path );
		return e is null || RealTime.Now - asked > MaxLateStart ? null : e;
	}

	// Loads the sounds, those heard first first and a few at a time so decoding doesn't stall a frame.
	public async Task LoadAll( IEnumerable<string> paths ) {
		var started = RealTime.Now;
		var ordered = paths.OrderBy( x => x.Contains( "footsteps" ) || x.Contains( "/ui/" ) || x.Contains( "weapons/" ) ? 0 : 1 ).ToList();

		const int parallel = 4;
		for ( var i = 0; i < ordered.Count; i += parallel ) {
			// Task.WhenAll isn't on the s&box whitelist.
			var batch = ordered.Skip( i ).Take( parallel ).Where( x => !TryLoaded( x, out _ ) ).Select( Request ).ToList();
			foreach ( var task in batch )
				await task;
		}

		Log.Info( $"Halo sounds: {_loaded.Count} loaded, {_missing.Count} missing, in {RealTime.Now - started:0.0}s" );
	}

	// Halo's choice of permutation

	// Permutations played since the event last ran through them all.
	sealed class PermutationHistory {
		public ulong Played;
		public int Previous = -1;
	}

	readonly Dictionary<SoundEvent, PermutationHistory> _histories = new();

	// How many unplayed permutations Halo tries against their skip fractions before playing one anyway.
	const int MaxSkippedPermutations = 16;

	// Walks from a random permutation to the first unplayed one, so nothing repeats until all have played.
	// The last one played doesn't start the next round. An unplayed one can still be skipped by its tag permutation's skip fraction.
	public SoundFile NextPermutation<T>( SoundEvent e, List<T> permutations, Func<T, float> skipFraction ) {
		var count = e.Sounds?.Count ?? 0;
		if ( count <= 1 ) return e.Sounds?.FirstOrDefault();

		if ( !_histories.TryGetValue( e, out var history ) )
			_histories[e] = history = new PermutationHistory();

		var all = count >= 64 ? ulong.MaxValue : (1UL << count) - 1;
		var index = Game.Random.Int( 0, count - 1 );
		var attempts = 0;
		while ( true ) {
			if ( (~history.Played & all) == 0 )
				history.Played = history.Previous >= 0 ? 1UL << history.Previous : 0;

			var bit = 1UL << index;
			if ( (history.Played & bit) == 0 ) {
				history.Played |= bit;
				if ( attempts++ == MaxSkippedPermutations ) break;
				var skip = index < permutations?.Count ? skipFraction( permutations[index] ) : 0;
				if ( Game.Random.Float( 0, 1 ) >= skip ) break;
			}
			index = (index + 1) % count;
		}

		history.Previous = index;
		return e.Sounds[index];
	}

	// Plays a chosen file with the event's own settings.
	public static SoundHandle PlayPermutation( SoundEvent e, SoundFile file, float fadeIn ) {
		if ( file is null ) return null;
		var handle = Sound.PlayFile( file, e.Volume.GetValue(), e.Pitch.GetValue(), 0, fadeIn );
		if ( handle is null || !handle.IsValid ) return null;
		handle.Distance = e.Distance;
		handle.Falloff = e.Falloff;
		handle.TargetMixer = e.DefaultMixer.Get();
		handle.DistanceAttenuation = e.DistanceAttenuation;
		handle.AirAbsorption = e.AirAbsorption;
		handle.OcclusionEnabled = e.OcclusionEnabled;
		handle.ReverbEnabled = e.ReverbEnabled;
		return handle;
	}

	// "mount://haloce/sound/sfx/x.sound" becomes "sound/sfx/x", the sound tag's canonical key.
	public static string DefinitionOfEvent( string resourcePath ) {
		if ( string.IsNullOrEmpty( resourcePath ) ) return null;
		var path = resourcePath.Replace( '\\', '/' );
		var root = path.IndexOf( "://" );
		if ( root >= 0 ) {
			path = path[(root + 3)..];
			var slash = path.IndexOf( '/' );
			path = slash >= 0 ? path[(slash + 1)..] : path;
		}
		return HaloPaths.WithoutExtension( path )?.ToLowerInvariant();
	}

	// Squared world units from the listener.
	public static float ListenerDistanceSquared( Vector3 position ) {
		var wu = WorldUnits.ToWorldUnits( position.Distance( Sound.Listener.Position ) );
		return wu * wu;
	}
}

// A playing sound handle on Halo's channels; mouth is a speech line's mouth data.
public sealed class HandleSound( SoundHandle handle, bool local = false, byte[] mouth = null ) : IChannelSound {
	public byte[] Mouth => mouth;
	public float Time => handle.Time;
	public bool IsPlaying => handle.IsValid && !handle.IsStopped && !handle.Finished;
	public float DistanceSquared => local ? 0 : SoundEvents.ListenerDistanceSquared( handle.Position );
	public void Stop() => handle.Stop( 0 );
}

// A prefab's sound component on Halo's channels; counts as playing for a moment after assignment, since it only starts when its prefab is enabled.
public sealed class ComponentSound( BaseSoundComponent sound ) : IChannelSound {
	readonly RealTimeSince _assigned = 0;

	public bool IsPlaying => sound.IsValid() && (_assigned < 0.25f || ((Component.ITemporaryEffect)sound).IsActive);
	public float DistanceSquared => !sound.IsValid() || sound.Force2d ? 0 : SoundEvents.ListenerDistanceSquared( sound.WorldPosition );
	public void Stop() {
		if ( sound.IsValid() ) sound.StopSound();
	}
}

public static class HaloPaths {
	// Forward slashes and no extension.
	public static string WithoutExtension( string tagPath ) {
		if ( string.IsNullOrEmpty( tagPath ) ) return null;
		var path = tagPath.Replace( '\\', '/' );
		var dot = path.LastIndexOf( '.' );
		return dot > path.LastIndexOf( '/' ) ? path[..dot] : path;
	}
}
