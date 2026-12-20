using System.Runtime.InteropServices;
using Blam.Halo1;
using Blam.Halo1.Tags;
using Blam.Audio;
using SoundDistances = global::Blam.Gen3.SoundDistances;

namespace Sandbox.Mounting.Blam;

// The sound resources every game's sounds are made of: sound files decoded on the thread pool, sound events picking one at random, looping sound tracks joined into one file and soundscapes for cluster background sounds.

/// <summary>
/// The resources registered for one looping sound tag.
/// </summary>
sealed class LoopingSoundResources
{
	public List<LoopingTrackResource> Tracks { get; } = new();
	public List<LoopingDetailResource> Details { get; } = new();
	public SoundscapeLoader Soundscape { get; set; }

	/// <summary>
	/// Starts decoding everything the looping sound plays, as sound points or as a cluster's
	/// background sound.
	/// </summary>
	public void Prefetch( bool background = false )
	{
		foreach ( var track in Tracks )
			(background ? track.BackgroundFile : track.File).Prefetch();

		foreach ( var detail in Details )
		{
			foreach ( var file in detail.Event.Files )
				file.Prefetch();
		}
	}
}

/// <param name="Index">The track's index in the tag.</param>
/// <param name="BackgroundFile">The track as a cluster's background sound, at the loop's pitch at scale 1.</param>
/// <param name="BackgroundVolume">Its volume: the track's gain times the loop's, and the loop's gain at scale 1.</param>
sealed record LoopingTrackResource( int Index, LoopTrackFileLoader File, SoundEventLoader Event, LoopTrackFileLoader BackgroundFile, float BackgroundVolume );

/// <param name="Index">The detail's index in the tag.</param>
/// <param name="MinPeriod">Seconds from one play to the next, lower bound.</param>
sealed record LoopingDetailResource( int Index, SoundEventLoader Event, float MinPeriod, float MaxPeriod, LoopingSoundDetail Detail );

/// <summary>
/// Where the sounds in a looping sound track's file begin, as JSON (<see cref="LoopTrackFileLoader.TimingJson"/>).
/// </summary>
sealed class TrackTimingLoader( LoopTrackFileLoader file ) : ResourceLoader<BaseGameMount>
{
	protected override object Load() => file.TimingJson();
}

/// <summary>
/// Decoded samples, and the frame they loop from (-1 if they don't loop).
/// </summary>
readonly record struct DecodedSound( PcmClip Clip, int LoopStart );

/// <summary>
/// A sound file made from samples decoded on the thread pool.
/// </summary>
abstract class DecodedSoundLoader : ResourceLoader<BaseGameMount>
{
	readonly System.Threading.Lock _decodeLock = new();
	Task<DecodedSound> _decode;
	bool _loaded;

	/// <summary>
	/// Decodes the samples. Runs on the thread pool.
	/// </summary>
	protected abstract DecodedSound Decode();

	/// <summary>
	/// Playback rate baked into the sound file, by declaring its samples at that multiple of their rate.
	/// </summary>
	protected virtual float Rate => 1;

	// The mount whose files the decode reads, which waits for it before closing them; null to decode without one.
	protected internal virtual MccMount Reader => null;

	/// <summary>
	/// The sound file's channel count once it's made (0 before). A sound file loaded through
	/// <see cref="SoundFile.Load"/> can't report its own until the engine has it loaded.
	/// </summary>
	public int Channels { get; private set; }

	/// <summary>
	/// Starts decoding ahead of a load, unless the sound file has been made already.
	/// </summary>
	public void Prefetch()
	{
		if ( !_loaded )
			StartDecode();
	}

	/// <summary>
	/// Starts decoding on the thread pool if it hasn't started yet.
	/// </summary>
	Task<DecodedSound> StartDecode()
	{
		lock ( _decodeLock )
		{
			return _decode ??= Task.Run( () => Reader is { } reader ? reader.Read( Decode ) : Decode() );
		}
	}

	protected override Task<object> LoadAsync()
	{
		// On the main thread (SoundFile.Load, GameResource.Load, scene builds) the decode is waited
		// for right here. Awaiting would make SyncContext.RunBlocking pump the main thread queue,
		// which can run other queued work, like a sky render, in the middle of a scene build.
		if ( ThreadSafe.IsMainThread )
			return Task.FromResult<object>( Create( StartDecode().GetAwaiter().GetResult() ) );

		return LoadOffMainThread();
	}

	async Task<object> LoadOffMainThread()
	{
		var decoded = await StartDecode().ConfigureAwait( false );

		// Sound files can only be created on the main thread.
		await GameTask.MainThread();
		return Create( decoded );
	}

	SoundFile Create( DecodedSound decoded )
	{
		// The decoded samples are only needed until the sound file exists.
		lock ( _decodeLock )
		{
			_decode = null;
			_loaded = true;
		}

		if ( decoded.Clip is null || decoded.Clip.Samples.Length == 0 )
			return null;

		Channels = decoded.Clip.Channels;
		return SoundFile.FromPcm( Path, MemoryMarshal.AsBytes( decoded.Clip.Samples.AsSpan() ), new SoundFile.PcmOptions
		{
			Channels = decoded.Clip.Channels,
			Rate = (uint)MathF.Round( decoded.Clip.SampleRate * Rate ),
			Bits = 16,
			LoopStart = decoded.LoopStart,
		} );
	}
}

/// <summary>
/// One permutation of a sound tag as a sound file, which looping sound tracks can also join into
/// sequences (<see cref="LoopTrackFileLoader"/>). Each game has its own.
/// </summary>
abstract class PermutationFileLoader : DecodedSoundLoader
{
	/// <summary>
	/// Length in seconds, known without decoding.
	/// </summary>
	public abstract double Seconds { get; }

	/// <summary>
	/// Decodes the samples without making a sound file of them.
	/// </summary>
	public abstract PcmClip DecodeClip();
}

/// <summary>
/// A looping sound track as one sound file: the start sound (one of its permutations at random),
/// then a sequence of the loop's variations, looping from the end of the start sound. A track of a
/// looping sound that isn't a loop plays its start, one variation of its loop and its end once.
/// </summary>
/// <param name="end">The end sound, which a track that plays once ends with.</param>
/// <param name="once">The looping sound isn't a loop: the file plays through once.</param>
sealed class LoopTrackFileLoader( SoundEventLoader start, SoundEventLoader loop, float rate = 1, SoundEventLoader end = null, bool once = false ) : DecodedSoundLoader
{
	protected override float Rate => rate;
	protected internal override MccMount Reader => loop.Files.Count > 0 ? loop.Files[0].Reader : null;

	/// <summary>The permutations the file joins: the start's and end's (null for none) and the loop's in order.</summary>
	sealed record Plan( PermutationFileLoader Start, List<int> Order, PermutationFileLoader End );

	readonly System.Threading.Lock _planLock = new();
	Plan _plan;

	Plan GetPlan()
	{
		lock ( _planLock )
		{
			if ( _plan is not null )
				return _plan;

			var random = new Random();
			var variations = loop.Files;
			var order = once
				? variations.Count == 0 ? [] : [random.Next( variations.Count )]
				: LoopingSoundSequence.BuildOrder( variations.Select( f => f.Seconds ).ToList(), loop.SkipFractions, random );

			return _plan = new Plan( RandomFile( start, random ), order, once ? RandomFile( end, random ) : null );
		}
	}

	static PermutationFileLoader RandomFile( SoundEventLoader e, Random random ) => e is { Files.Count: > 0 } ? e.Files[random.Next( e.Files.Count )] : null;

	/// <summary>Playback rate of another sound of the track relative to the loop's (their pitch ranges' playback rates can differ).</summary>
	float RateOf( SoundEventLoader other ) => other is null || loop.MidRate <= 0 ? 1 : other.MidRate / loop.MidRate;

	/// <summary>
	/// Where the file's sounds begin and end, in seconds of playback: as JSON, <c>Start</c> the
	/// length of the start sound, <c>Loop</c> the length of each variation of the loop in the order
	/// they play, which repeats from the end of the start sound if <c>Loops</c>.
	/// </summary>
	public string TimingJson()
	{
		var plan = GetPlan();
		var startSeconds = plan.Start is null ? 0 : plan.Start.Seconds / RateOf( start ) / rate;
		var loops = plan.Order.Select( i => loop.Files[i].Seconds / rate );
		return System.Text.Json.JsonSerializer.Serialize( new { Start = startSeconds, Loop = loops, Loops = !once } );
	}

	protected override DecodedSound Decode()
	{
		var plan = GetPlan();
		var variations = loop.Files;

		// Decode the variations that play (and the start and end sounds) in parallel.
		var used = plan.Order.Distinct().ToList();
		var clips = new PcmClip[variations.Count];
		PcmClip startClip = null, endClip = null;
		Parallel.For( 0, used.Count + 2, i =>
		{
			if ( i < used.Count )
				clips[used[i]] = variations[used[i]].DecodeClip();
			else if ( i == used.Count )
				startClip = plan.Start?.DecodeClip();
			else
				endClip = plan.End?.DecodeClip();
		} );

		// The whole sequence plays at the loop's pitch, so a start or end sound from a pitch range
		// with a different playback rate is resampled to sound right at it.
		var clip = LoopingSoundSequence.Join( startClip, RateOf( start ), clips, plan.Order, out var loopStart, endClip, RateOf( end ) );
		return new DecodedSound( clip, once ? -1 : loopStart );
	}
}

// A sound event that plays one of a set of sound files at random, with Halo's pitch, gain and distance falloff.
sealed class SoundEventLoader : ResourceLoader<BaseGameMount>
{
	readonly IReadOnlyList<DecodedSoundLoader> _files;
	readonly IReadOnlyList<float> _skipFractions;
	readonly float _minRate;
	readonly float _maxRate;
	readonly SoundDistances _distances;
	readonly float _gain;
	readonly float _maxGain;
	readonly bool _reachFalloff;

	public SoundEventLoader( IReadOnlyList<DecodedSoundLoader> files, IReadOnlyList<float> skipFractions, float minRate, float maxRate,
		float minimumDistance, float maximumDistance, float gain, float maxGain = 0, float dontPlayDistance = 0, float attackDistance = 0 )
		: this( files, skipFractions, minRate, maxRate, new SoundDistances( dontPlayDistance, attackDistance, minimumDistance, 0, 0, maximumDistance, 0 ), gain, maxGain, false )
	{
	}

	public SoundEventLoader( IReadOnlyList<DecodedSoundLoader> files, IReadOnlyList<float> skipFractions, float minRate, float maxRate,
		SoundDistances distances, float gain, float maxGain = 0, bool reachFalloff = false )
	{
		_files = files;
		_skipFractions = skipFractions;
		_minRate = minRate;
		_maxRate = maxRate;
		_distances = distances;
		_gain = gain;
		_maxGain = maxGain;
		_reachFalloff = reachFalloff;
	}

	public float MaxGain => _maxGain > _gain ? _maxGain : _gain;

	List<PermutationFileLoader> _permutations;

	// The files that are a sound tag's permutations (all of them, except for looping sound tracks).
	public IReadOnlyList<PermutationFileLoader> Files => _permutations ??= _files.OfType<PermutationFileLoader>().ToList();

	public IReadOnlyList<float> SkipFractions => _skipFractions;
	public float MinRate => _minRate;
	public float MaxRate => _maxRate;
	public float MidRate => (_minRate + _maxRate) * 0.5f;
	public SoundDistances Distances => _distances;
	public bool ReachFalloff => _reachFalloff;
	public float DontPlayDistance => _distances.DontPlay;
	public float AttackDistance => _distances.Attack;
	public float MinimumDistance => _distances.Minimum;
	public float MaximumDistance => _distances.Maximum;
	public float Gain => _gain;

	// Length of the longest permutation in seconds.
	public float LongestSeconds => Files.Count == 0 ? 0 : (float)Files.Max( f => f.Seconds );

	public Curve BuildFalloff( SoundDistances distances ) => BuildFalloff( distances, _reachFalloff );

	// Builds a Halo 3 or Reach distance falloff curve from a resolved distance envelope.
	public static Curve BuildFalloff( SoundDistances distances, bool reachFalloff )
	{
		if ( reachFalloff || distances.HasSustain )
			return Falloff( distances );
		if ( distances.DontPlay > 0 || distances.Attack > 0 )
			return Falloff( Math.Clamp( distances.DontPlay / distances.Maximum, 0, 1 ), Math.Clamp( distances.Attack / distances.Maximum, 0, 1 ), Math.Clamp( distances.Minimum / distances.Maximum, 0, 1 ) );
		return Falloff( Math.Clamp( distances.Minimum / distances.Maximum, 0, 1 ) );
	}

	protected override object Load()
	{
		// Decode all permutations at once rather than one after another.
		foreach ( var file in _files )
			file.Prefetch();

		var sounds = new List<SoundFile>();
		foreach ( var file in _files )
		{
			var sound = SoundFile.Load( file.Path );
			if ( sound is not null )
				sounds.Add( sound );
		}

		// Picks a random permutation each time by default, like Halo.
		// s&box's acoustic reverb and air absorption replace Halo's per-cluster presets; geometry occlusion is left off
		// because s&box's unprimed ray occlusion attenuates sounds by -27..-45 dB with zero diffraction behind props/walls.
		var soundEvent = new SoundEvent
		{
			Sounds = sounds,
			ReverbEnabled = true,
			OcclusionEnabled = false,
			AirAbsorption = true,
		};

		// A random pitch for every play, as Halo picks one for every sound it starts.
		if ( _minRate != 1 || _maxRate != 1 )
			soundEvent.Pitch = new RangedFloat( MathF.Min( _minRate, _maxRate ), MathF.Max( _minRate, _maxRate ) );

		// Halo multiplies a sound's gain by its tag's gain modifier.
		if ( _maxGain > _gain && _gain > 0 )
			soundEvent.Volume = new RangedFloat( _gain, _maxGain );
		else if ( _gain > 0 && _gain != 1 )
			soundEvent.Volume = _gain;

		if ( _distances.Maximum > 0 )
		{
			soundEvent.Distance = _distances.Maximum * MccMount.WorldScale;
			soundEvent.Falloff = BuildFalloff( _distances );
			soundEvent.FalloffMode = SoundFalloffMode.Curve;
		}

		return soundEvent;
	}

	// Reach's piecewise distance attenuation curve, including attack and sustain plateau.
	public static Curve Falloff( SoundDistances distances )
	{
		var samples = distances.ReachFalloffFrames();
		var frames = new Curve.Frame[samples.Count];
		for ( var i = 0; i < samples.Count; i++ )
			frames[i] = new Curve.Frame( samples[i].Time, samples[i].Value ) { Mode = Curve.HandleMode.Linear };
		return new Curve( frames );
	}

	/// <summary>
	/// Volume over distance (as a fraction of the maximum distance) the way Halo fades a sound:
	/// full within the minimum distance, then a straight line down to nothing at the maximum. Halo
	/// also plays 3D sounds with an inverse distance rolloff from the minimum distance (the
	/// minimum over the distance), and the two multiply.
	/// </summary>
	/// <param name="minimum">The minimum distance as a fraction of the maximum.</param>
	public static Curve Falloff( float minimum )
	{
		static Curve.Frame Frame( float time, float value ) => new( time, value ) { Mode = Curve.HandleMode.Linear };

		// s&box reads the curve at the distance over the maximum clamped to 1, so beyond the maximum
		// it plays at the curve's last value: that has to be 0. A sound whose minimum distance is its
		// maximum (b40's som, 1.5 and 1.5) plays at full volume up to the maximum, then not at all.
		var frames = new List<Curve.Frame> { Frame( 0, 1 ) };
		if ( minimum >= 1 )
			return new Curve( Frame( 0, 1 ), Frame( 0.999f, 1 ), Frame( 1, 0 ) );

		if ( minimum > 0 )
			frames.Add( Frame( minimum, 1 ) );

		const int steps = 16;
		for ( var i = 1; i <= steps; i++ )
		{
			var x = minimum + (1 - minimum) * i / steps;
			var linear = 1 - (x - minimum) / (1 - minimum);
			var inverse = minimum > 0 ? Math.Min( 1, minimum / x ) : 1;
			frames.Add( Frame( x, linear * inverse ) );
		}

		return new Curve( frames.ToArray() );
	}

	/// <summary>
	/// Halo 3's 4-point distance envelope (silence / attack / minimum / maximum): completely silent
	/// inside <paramref name="dontPlay"/>, ramping up to full volume at <paramref name="attack"/>
	/// (mirroring sound_manager_calculate_fancy_distance_attenuation), flat to <paramref name="minimum"/>,
	/// then Halo's linear × inverse rolloff to 0 at 1.
	/// </summary>
	public static Curve Falloff( float dontPlay, float attack, float minimum )
	{
		if ( dontPlay <= 0 && attack <= 0 )
			return Falloff( minimum );

		static Curve.Frame Frame( float time, float value ) => new( time, value ) { Mode = Curve.HandleMode.Linear };
		var atk = Math.Clamp( MathF.Max( dontPlay, attack ), 0, 0.999f );
		var min = Math.Clamp( MathF.Max( atk, minimum ), 0, 0.999f );
		var frames = new List<Curve.Frame> { Frame( 0, 0 ) };
		if ( dontPlay > 0 )
			frames.Add( Frame( MathF.Min( dontPlay, atk ), 0 ) );

		if ( atk > dontPlay )
		{
			const int attackSteps = 8;
			var invMin = 1 - atk;
			var invMax = 1 - dontPlay;
			for ( var i = 1; i <= attackSteps; i++ )
			{
				var x = dontPlay + (atk - dontPlay) * i / attackSteps;
				var rev = 1 - x;
				var linear = 1 - (rev - invMin) / MathF.Max( 0.0001f, invMax - invMin );
				var inverse = invMin > 0 ? MathF.Min( 1, invMin / MathF.Max( 0.0001f, rev ) ) : 1;
				frames.Add( Frame( x, Math.Clamp( linear * inverse, 0, 1 ) ) );
			}
		}
		else
		{
			frames.Add( Frame( MathF.Min( atk + 0.001f, min ), 1 ) );
		}

		if ( min > atk )
			frames.Add( Frame( min, 1 ) );

		if ( min >= 0.999f )
		{
			frames.Add( Frame( 1, 0 ) );
			return new Curve( frames.ToArray() );
		}

		const int steps = 16;
		for ( var i = 1; i <= steps; i++ )
		{
			var x = min + (1 - min) * i / steps;
			var linear = 1 - (x - min) / (1 - min);
			var inverse = min > 0 ? MathF.Min( 1, min / x ) : 1;
			frames.Add( Frame( x, linear * inverse ) );
		}

		return new Curve( frames.ToArray() );
	}
}

/// <summary>
/// A looping sound as a soundscape, for cluster background sounds: Halo plays the background sound
/// of the cluster the camera is in, without a position, with its detail sounds around the listener.
/// </summary>
sealed class SoundscapeLoader( LoopingSoundResources resources ) : ResourceLoader<BaseGameMount>
{
	protected override object Load()
	{
		resources.Prefetch( background: true );

		var soundscape = new Soundscape();
		foreach ( var track in resources.Tracks )
		{
			var file = SoundFile.Load( track.BackgroundFile.Path );
			if ( file is null )
				continue;

			// MCC plays sounds without a position at half volume when they're mono; a stereo sound
			// plays as it is.
			soundscape.LoopedSounds.Add( new Soundscape.LoopedSound
			{
				SoundFile = file,
				Volume = track.BackgroundVolume * (track.BackgroundFile.Channels >= 2 ? 1 : 0.5f),
			} );
		}

		foreach ( var detail in resources.Details )
		{
			var soundEvent = GameResource.Load<SoundEvent>( detail.Event.Path );
			if ( soundEvent is null )
				continue;

			// Details of a sound without a position are offset from the listener. Every MCC map has
			// distance bounds of 0 (played at the listener), which the soundscape does at distance 0.
			soundscape.StingSounds.Add( new Soundscape.StingSound
			{
				SoundFile = soundEvent,
				InstanceCount = 1,
				RepeatTime = new RangedFloat( detail.MinPeriod, detail.MaxPeriod ),
				Distance = new RangedFloat( detail.Detail.DistanceMin * MccMount.WorldScale, MathF.Max( detail.Detail.DistanceMin, detail.Detail.DistanceMax ) * MccMount.WorldScale ),
			} );
		}

		return soundscape;
	}
}
