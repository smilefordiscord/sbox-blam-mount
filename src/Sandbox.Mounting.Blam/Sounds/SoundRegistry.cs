using CeLoopingSoundDetail = global::Blam.Halo1.Tags.LoopingSoundDetail;

namespace Sandbox.Mounting.Blam;

// Sound and looping sound tags as resources the way Halo 2 plays them, which Halo 3 does too: every snd! is a sound event <tag path>.sound picking one of its permutations at random, each permutation a sound file <tag path>.vsnd (first) or <tag path>_<n>.vsnd.
// Looping sounds (lsnd) get <tag>__track<n>.sound, <tag>__detail<n>.sound and <tag>.sndscape (see AddLoopingSound). Each game reads its own tags and hands the numbers here.
sealed class SoundRegistry
{
	readonly System.Threading.Lock _lock = new();
	readonly HashSet<string> _fileNames = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<string, LoopableSound> _sounds = new( StringComparer.OrdinalIgnoreCase );

	// Each sound tag's one-shot event, for aliases, and which tags already have a scale 1 event registered.
	readonly Dictionary<string, SoundEventLoader> _events = new( StringComparer.OrdinalIgnoreCase );
	readonly HashSet<string> _scaleOneEvents = new( StringComparer.OrdinalIgnoreCase );

	// Sounds some looping sound plays as its loop, whose files loop seamlessly.
	readonly HashSet<string> _looped = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<string, LoopingSoundResources> _loopingSounds = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<(string Start, string Loop, float Rate), LoopTrackFileLoader> _trackFiles = new();

	// A sound tag's event as a looping sound's detail plays it (scale 1, not registered itself), the sound class's gain at scale 1 (dB), its rate as a track (scale 1, the random pitch's lower bound) and the chance it's dropped at scale 1.
	public sealed record LoopableSound( SoundEventLoader Event, float ClassGain1, float TrackRate, float Skip );

	// A sound's gain range, random rates and chosen pitch range at a scale.
	public readonly record struct Playing( float Gain, float MaxGain, float MinRate, float MaxRate, int Range );

	// One track of a looping sound: its start sound (null for none), its loop, optional end ("out") sound and its gain.
	public readonly record struct Track( int Index, string StartPath, string LoopPath, float GainDecibels, string EndPath = null );

	// One detail sound of a looping sound, one that plays without the alternate loop.
	public readonly record struct Detail( int Index, string SoundPath, CeLoopingSoundDetail Values );

	public static float Decibels( float decibels ) => MathF.Pow( 10, decibels / 20 );

	static string NormalizeKey( string tagPath ) => tagPath?.Replace( '/', '\\' );

	public LoopableSound GetSound( string tagPath )
	{
		var key = NormalizeKey( tagPath );
		lock ( _lock )
			return key is not null && _sounds.TryGetValue( key, out var sound ) ? sound : null;
	}

	public bool IsLooped( string tagPath )
	{
		var key = NormalizeKey( tagPath );
		lock ( _lock )
			return key is not null && _looped.Contains( key );
	}

	public void MarkLooped( string tagPath )
	{
		var key = NormalizeKey( tagPath );
		if ( key is null ) return;
		lock ( _lock )
			_looped.Add( key );
	}

	// The resources registered for a looping sound tag, or null if none of its sounds play.
	public LoopingSoundResources GetLoopingSound( string tagPath )
	{
		var key = NormalizeKey( tagPath );
		lock ( _lock )
			return key is not null && _loopingSounds.TryGetValue( key, out var resources ) ? resources : null;
	}

	// The sound files of a sound tag's permutations by pitch range, with their skip fractions; loader is null for a permutation without samples, which still takes its number.
	public (List<List<DecodedSoundLoader>> Files, List<List<float>> Skips) AddFiles<TRange, TPermutation>( MountContext context, string tagPath, IEnumerable<TRange> ranges,
		Func<TRange, IEnumerable<TPermutation>> permutations, Func<TPermutation, float> skipFraction, Func<TPermutation, DecodedSoundLoader> loader )
	{
		var basePath = MccMount.ResourcePath( tagPath );
		var fileIndex = 0;
		var rangeFiles = new List<List<DecodedSoundLoader>>();
		var skipFractions = new List<List<float>>();
		foreach ( var range in ranges )
		{
			var files = new List<DecodedSoundLoader>();
			var skips = new List<float>();
			foreach ( var permutation in permutations( range ) )
			{
				var name = fileIndex == 0 ? basePath : $"{basePath}_{fileIndex}";
				fileIndex++;
				if ( loader( permutation ) is not { } file || !ClaimFileName( name ) )
					continue;

				context.Add( ResourceType.Sound, name, file );
				files.Add( file );
				skips.Add( skipFraction( permutation ) );
			}

			rangeFiles.Add( files );
			skipFractions.Add( skips );
		}

		return (rangeFiles, skipFractions);
	}

	// The sound's events: <tag>.sound at scale 0 from the pitch range it plays (as effects and scripts start most sounds), what looping sounds play it with at scale 1, and with several pitch ranges (vehicle engines) <tag>__pitch<n>.sound at each range's rates, for a game to cross-fade between as its pitch changes.
	public void AddSound( MountContext context, string tagPath, List<List<DecodedSoundLoader>> rangeFiles, List<List<float>> skipFractions, int playing, Func<float, Playing> at,
		float classGain1, float skip, float minimumDistance, float maximumDistance, Func<int, (float MinRate, float MaxRate)> rangeRates, float dontPlayDistance = 0, float attackDistance = 0 )
	{
		var basePath = MccMount.ResourcePath( tagPath );
		var zero = at( 0 );
		var soundEvent = new SoundEventLoader( rangeFiles[playing], skipFractions[playing], zero.MinRate, zero.MaxRate, minimumDistance, maximumDistance, zero.Gain, zero.MaxGain, dontPlayDistance, attackDistance );
		context.Add( ResourceType.GameResource, $"{basePath}.sound", soundEvent );

		var one = at( 1 );
		var loopEvent = new SoundEventLoader( rangeFiles[one.Range], skipFractions[one.Range], one.MinRate, one.MaxRate, minimumDistance, maximumDistance, one.Gain, one.MaxGain, dontPlayDistance, attackDistance );
		lock ( _lock )
		{
			_events[tagPath] = soundEvent;
			_sounds[tagPath] = new LoopableSound( loopEvent, classGain1, MathF.Min( one.MinRate, one.MaxRate ), skip );
		}

		if ( rangeFiles.Count <= 1 )
			return;

		for ( var r = 0; r < rangeFiles.Count; r++ )
		{
			if ( rangeFiles[r].Count == 0 )
				continue;

			var (minRate, maxRate) = rangeRates( r );
			context.Add( ResourceType.GameResource, $"{basePath}__pitch{r}.sound", new SoundEventLoader( rangeFiles[r], skipFractions[r], minRate, maxRate, minimumDistance, maximumDistance, zero.Gain, zero.MaxGain, dontPlayDistance, attackDistance ) );
		}
	}

	// Registers a sound tag's event under another name too (an effect role); false if the sound has none.
	public bool Alias( MountContext context, string name, string tagPath )
	{
		SoundEventLoader e;
		lock ( _lock )
		{
			if ( !_events.TryGetValue( tagPath, out e ) )
				return false;
		}

		context.Add( ResourceType.GameResource, name, new SoundEventLoader( e.Files, e.SkipFractions, e.MinRate, e.MaxRate, e.MinimumDistance, e.MaximumDistance, e.Gain, e.MaxGain, e.DontPlayDistance, e.AttackDistance ) );
		return true;
	}

	// Registers a sound tag's scale 1 event as <tag>__scale1.sound, for callers without a runtime scale (surface footsteps, which Halo 2 and Halo 3 play at scale 1 for running, jumping and landing).
	public bool RegisterScaleOne( MountContext context, string tagPath )
	{
		LoopableSound sound;
		lock ( _lock )
		{
			if ( !_sounds.TryGetValue( tagPath, out sound ) || !_scaleOneEvents.Add( tagPath ) )
				return false;
		}

		var e = sound.Event;
		context.Add( ResourceType.GameResource, $"{MccMount.ResourcePath( tagPath )}__scale1.sound",
			new SoundEventLoader( e.Files, e.SkipFractions, e.MinRate, e.MaxRate, e.MinimumDistance, e.MaximumDistance, e.Gain, e.MaxGain, e.DontPlayDistance, e.AttackDistance ) );
		return true;
	}

	// What a level needs to play a looping sound, named after the tag:
	// <tag>__track<n>.sound, a track at the track's gain plus its loop's class gain at scale 1, the loop's lowest random pitch and its distances: one sound file, the start ("in") sound, then a sequence of the loop's permutations that repeats.
	// <tag>__detail<n>.sound, a detail as a one-shot at scale 1; <tag>.sndscape, all of it as a soundscape for cluster background sounds.
	// Alternate loops and end sounds are left out (placed looping sounds never switch or stop); markLoops marks each track's loop as looping seamlessly.
	public void AddLoopingSound( MountContext context, string tagPath, IEnumerable<Track> tracks, IEnumerable<Detail> details, bool markLoops )
	{
		var basePath = MccMount.ResourcePath( tagPath );
		var resources = new LoopingSoundResources();

		foreach ( var track in tracks )
		{
			var loop = GetSound( track.LoopPath );
			if ( loop is null || loop.Event.Files.Count == 0 )
				continue;

			if ( markLoops )
				MarkLooped( track.LoopPath );

			var start = GetSound( track.StartPath );
			if ( start is not null && start.Event.Files.Count == 0 )
				start = null;

			// Halo 2 plays a track with the track's gain instead of the sound's gain base and variance, plus the sound class's gain at the looping sound's scale (1), at the random pitch's lower bound.
			var startPath = start is null ? null : track.StartPath;
			var file = GetTrackFile( context, startPath, track.LoopPath, start, loop, bakeRate: false );
			if ( file is null )
				continue;

			var gain = Decibels( MathF.Min( 0, track.GainDecibels + loop.ClassGain1 ) );
			var trackEvent = new SoundEventLoader( [file], null, loop.TrackRate, loop.TrackRate, loop.Event.MinimumDistance, loop.Event.MaximumDistance, gain, 0, loop.Event.DontPlayDistance, loop.Event.AttackDistance );
			context.Add( ResourceType.GameResource, $"{basePath}__track{track.Index}.sound", trackEvent );

			// Register the track's optional end ("out") tail sound with the track's gain plus the end sound's own class/scale gain.
			if ( GetSound( track.EndPath ) is { Event.Files.Count: > 0 } end )
			{
				var endGain = Decibels( MathF.Min( 0, track.GainDecibels + end.ClassGain1 ) );
				var endEvent = new SoundEventLoader( end.Event.Files, end.Event.SkipFractions, end.Event.MinRate, end.Event.MaxRate,
					loop.Event.MinimumDistance, loop.Event.MaximumDistance, endGain, 0, loop.Event.DontPlayDistance, loop.Event.AttackDistance );
				context.Add( ResourceType.GameResource, $"{basePath}__track{track.Index}_end.sound", endEvent );
			}

			// Cluster background sounds play through a soundscape, which plays the file as it is, so the track's pitch goes into a file of its own.
			var backgroundFile = GetTrackFile( context, startPath, track.LoopPath, start, loop, bakeRate: true );
			resources.Tracks.Add( new LoopingTrackResource( track.Index, file, trackEvent, backgroundFile, gain ) );
		}

		foreach ( var detail in details )
		{
			// A detail plays like any sound (one-shot gain, random pitch, its own distances unless a placement overrides them).
			var sound = GetSound( detail.SoundPath );
			if ( sound is null || sound.Event.Files.Count == 0 )
				continue;

			var e = sound.Event;
			var detailEvent = new SoundEventLoader( e.Files, e.SkipFractions, e.MinRate, e.MaxRate, e.MinimumDistance, e.MaximumDistance, e.Gain, e.MaxGain, e.DontPlayDistance, e.AttackDistance );
			context.Add( ResourceType.GameResource, $"{basePath}__detail{detail.Index}.sound", detailEvent );

			// Start to start, a random period within the bounds; the sound's length isn't added. A start the sound's skip fraction drops waits another period, which on average stretches the period by 1 / (1 - skip).
			var values = detail.Values;
			var stretch = 1 / (1 - sound.Skip);
			resources.Details.Add( new LoopingDetailResource( detail.Index, detailEvent, MathF.Max( 0, values.PeriodMin ) * stretch, MathF.Max( values.PeriodMin, values.PeriodMax ) * stretch, values ) );
		}

		if ( resources.Tracks.Count == 0 && resources.Details.Count == 0 )
			return;

		resources.Soundscape = new SoundscapeLoader( resources );
		context.Add( ResourceType.GameResource, $"{basePath}.sndscape", resources.Soundscape );
		lock ( _lock )
			_loopingSounds[tagPath] = resources;
	}

	// The sound file of a start and loop sound pair, <loop tag>__loop<n>.vsnd, shared by every track that plays them; bakeRate for a soundscape, which plays files as they are, so the track's pitch is baked in.
	LoopTrackFileLoader GetTrackFile( MountContext context, string startPath, string loopPath, LoopableSound start, LoopableSound loop, bool bakeRate )
	{
		var rate = bakeRate ? MathF.Round( loop.TrackRate, 4 ) : 1;
		var key = (startPath ?? "", loopPath, rate);
		lock ( _lock )
		{
			if ( _trackFiles.TryGetValue( key, out var kept ) )
				return kept;
		}

		if ( loop.Event.Files.Count == 0 )
			return null;

		// The sequence plays at the loop's track pitch; LoopTrackFileLoader resamples the start sound by the ratio of the two events' rates, so they carry the tracks' rates.
		var loopEvent = new SoundEventLoader( loop.Event.Files, loop.Event.SkipFractions, loop.TrackRate, loop.TrackRate, 0, 0, 1 );
		var startEvent = start is null ? null : new SoundEventLoader( start.Event.Files, null, start.TrackRate, start.TrackRate, 0, 0, 1 );

		var basePath = MccMount.ResourcePath( loopPath );
		for ( var n = 0; ; n++ )
		{
			var name = $"{basePath}__loop{n}";
			if ( !ClaimFileName( name ) )
				continue;

			var file = new LoopTrackFileLoader( startEvent, loopEvent, rate );
			context.Add( ResourceType.Sound, name, file );
			lock ( _lock )
				return _trackFiles[key] = file;
		}
	}

	bool ClaimFileName( string name )
	{
		lock ( _lock )
			return _fileNames.Add( name );
	}

	public void Clear()
	{
		lock ( _lock )
		{
			_fileNames.Clear();
			_sounds.Clear();
			_events.Clear();
			_scaleOneEvents.Clear();
			_looped.Clear();
			_loopingSounds.Clear();
			_trackFiles.Clear();
		}
	}
}
