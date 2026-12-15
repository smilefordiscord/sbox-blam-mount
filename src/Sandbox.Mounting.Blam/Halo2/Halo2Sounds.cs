using Blam.Audio;
using Blam.Halo2;
using Blam.Halo2.Tags;
using CeLoopingSoundDetail = global::Blam.Halo1.Tags.LoopingSoundDetail;
using PcmClip = global::Blam.Audio.PcmClip;

namespace Sandbox.Mounting.Blam.Halo2;

// Halo 2's classic sounds as s&box resources (SoundRegistry): samples come from sounds_*.dat (SoundSamples), decoded on a worker thread when first loaded.
// Sounds only MCC's remastered audio plays are left out, as are the two WMA main menu themes. Dialog is English.
sealed class Halo2Sounds : IDisposable
{
	const SoundLanguage Language = SoundLanguage.English;

	readonly SoundSamples _samples;
	readonly Dictionary<string, bool> _sampleFiles = new( StringComparer.OrdinalIgnoreCase );
	readonly HashSet<string> _registered = new( StringComparer.OrdinalIgnoreCase );
	readonly HashSet<string> _registeredLoopingSounds = new( StringComparer.OrdinalIgnoreCase );
	readonly SoundRegistry _registry = new( "halo2" );

	Halo2Sounds( SoundSamples samples ) => _samples = samples;

	/// <summary>
	/// Opens the sample files beside the maps, or returns null if they're missing.
	/// </summary>
	public static Halo2Sounds Open( string mapsDirectory, Sandbox.Diagnostics.Logger log )
	{
		if ( !File.Exists( System.IO.Path.Combine( mapsDirectory, "sounds_neutral.dat" ) ) )
		{
			log.Warning( $"Couldn't find sounds_neutral.dat in {mapsDirectory}, sounds won't be available" );
			return null;
		}

		return new Halo2Sounds( new SoundSamples( mapsDirectory, EngineInternals.OpenOpus ) );
	}

	/// <summary>
	/// Full path to load a sound tag's sound event with.
	/// </summary>
	public static string EventPath( string tagPath ) => $"mount://halo2/{Halo2Mount.ResourcePath( tagPath )}.sound";

	/// <summary>
	/// Full path to a sound tag's scale 1 sound event (<see cref="RegisterScaleOne"/>).
	/// </summary>
	public static string ScaleOneEventPath( string tagPath ) => $"mount://halo2/{Halo2Mount.ResourcePath( tagPath )}__scale1.sound";

	/// <summary>
	/// Registers the sound and looping sound tags a map holds that an earlier map hasn't registered.
	/// </summary>
	public void Register( MountContext context, CacheFile cache, Sandbox.Diagnostics.Logger log )
	{
		try
		{
			foreach ( var loop in LoopingSoundTag.FindLoopedSounds( cache ) )
				_registry.MarkLooped( loop.Path );
		}
		catch ( Exception e )
		{
			log.Warning( e, $"{cache.Name}: couldn't read the looping sounds: {e.Message}" );
		}

		var classes = SoundClassesTag.ForCache( cache );
		foreach ( var tag in cache.Tags )
		{
			if ( tag.Class != SoundTag.Class || tag.Cache != cache || string.IsNullOrEmpty( tag.Path ) || !_registered.Add( tag.Path ) )
				continue;

			try
			{
				Register( context, tag, classes );
			}
			catch ( Exception e )
			{
				log.Warning( e, $"Skipping sound {tag.Path}: {e.Message}" );
			}
		}

		foreach ( var tag in cache.Tags )
		{
			if ( tag.Class != LoopingSoundTag.Class || tag.Cache != cache || tag.Address == 0 || string.IsNullOrEmpty( tag.Path ) || !_registeredLoopingSounds.Add( tag.Path ) )
				continue;

			try
			{
				RegisterLoopingSound( context, new LoopingSoundTag( tag ) );
			}
			catch ( Exception e )
			{
				log.Warning( e, $"Skipping looping sound {tag.Path}: {e.Message}" );
			}
		}
	}

	void Register( MountContext context, TagEntry tag, SoundClassesTag classes )
	{
		var sound = new SoundTag( tag, Language );
		if ( sound.IsRemasteredOnly || !_samples.CanDecode( sound.Compression, sound.Channels ) )
			return;

		var soundClass = classes?.Get( sound.SoundClass );
		var fileName = SoundSamples.FileName( sound, soundClass?.Multilingual ?? false, Language );
		if ( fileName is null || !SampleFileExists( fileName ) )
			return;

		var (rangeFiles, skipFractions) = _registry.AddFiles( context, tag.Path, sound.PitchRanges, r => r.Permutations, p => p.SkipFraction,
			p => p.Chunks.Count == 0 ? null : new Halo2SoundFileLoader( this, tag.Path, _samples, fileName, sound.Compression, sound.Channels, sound.PlaybackSampleRate, p ) );

		// As Halo 2 plays a sound: distances from the playback
		// parameters or the sound class (snd! flags 0x1000/0x2000); gain = gain base + r * variance (r in [0, 1)) + the
		// sound class's gain at the scale (its gain bounds are the gain at scale 0 and 1) + the permutation's gain (baked
		// into the files), at most 0 dB; pitch = random pitch + the scale's pitch modifier, from the first pitch range
		// whose maximum gain bounds hold it, at 2^((pitch - natural) / 1200). The event is the sound played without a
		// scale (0), as effects and scripts start most sounds.
		var playback = sound.Playback;
		var (minimumDistance, maximumDistance) = sound.GetDistances( soundClass );
		var playing = sound.ChoosePitchRange( sound.Scale.PitchAt( 0 ) + (playback.RandomPitchMin + playback.RandomPitchMax) * 0.5f, r => rangeFiles[r].Count > 0 );
		if ( playing < 0 )
			return;

		// The variance can be negative (gulls: -3 dB down to -33 dB).
		SoundRegistry.Playing At( float scale )
		{
			var classGain = sound.ClassGainAt( soundClass, scale );
			var pitch = sound.Scale.PitchAt( scale );
			var rangeIndex = sound.ChoosePitchRange( pitch + (playback.RandomPitchMin + playback.RandomPitchMax) * 0.5f, r => rangeFiles[r].Count > 0 );
			if ( rangeIndex < 0 )
				rangeIndex = playing;
			var range = sound.PitchRanges[rangeIndex];
			return new( Decibels( MathF.Min( 0, playback.GainBase + MathF.Min( 0, playback.GainVariance ) + classGain ) ),
				Decibels( MathF.Min( 0, playback.GainBase + MathF.Max( 0, playback.GainVariance ) + classGain ) ),
				range.RateAt( pitch + playback.RandomPitchMin ), range.RateAt( pitch + playback.RandomPitchMax ), rangeIndex );
		}

		// What looping sounds play it with. MCC plays sound scenery and cluster background sounds at scale 1 (live:
		// every looping sound instance on Zanzibar has scale 1.0), and details go through the one-shot path at their
		// looping sound's scale; tracks take the track's gain instead of the gain base and variance, and the random
		// pitch's lower bound (live: zanzibar\loop plays at -400 cents, -24 dB = the track gain).
		var skip = Math.Clamp( playback.SkipFraction * sound.Scale.SkipMax, 0, 0.95f );
		_registry.AddSound( context, tag.Path, rangeFiles, skipFractions, playing, At, sound.ClassGainAt( soundClass, 1 ), skip, minimumDistance, maximumDistance,
			r => (sound.PitchRanges[r].RateAt( sound.PitchRanges[r].NaturalPitch + playback.RandomPitchMin ), sound.PitchRanges[r].RateAt( sound.PitchRanges[r].NaturalPitch + playback.RandomPitchMax )),
			part: LoopPart( sound, soundClass, rangeFiles ) );
	}

	// The sound as a looping sound plays it (LoopingSoundPlayback).
	static LoopSoundPart LoopPart( SoundTag sound, SoundClass soundClass, List<List<DecodedSoundLoader>> rangeFiles ) => new(
		sound.PitchRanges.Select( ( r, i ) => new LoopPitchRange( r.NaturalPitch, r.BendMin, r.BendMax, r.MaxGainMin, r.MaxGainMax, rangeFiles[i].Count > 0 ) ).ToList(),
		sound.BlendsPitchRanges, sound.Playback.MaximumBendPerSecond, sound.Scale.PitchMin, sound.Scale.PitchMax, sound.Scale.GainMin, sound.Scale.GainMax,
		soundClass?.GainMin ?? 0, soundClass?.GainMax ?? 0, sound.Playback.RandomPitchMin, sound.Playback.RandomPitchMax, sound.SoundClass, 0 );

	// Remastered-only looping sounds are left out (the classic one is the tag levels reference; its remastered twin is at +0x0), as are details flagged for the alternate loop only; Halo 2 never reads the detail's gain field (+0x14).
	void RegisterLoopingSound( MountContext context, LoopingSoundTag lsnd )
	{
		if ( lsnd.IsRemasteredOnly )
			return;

		var tracks = lsnd.Tracks.Select( ( t, i ) => new SoundRegistry.Track( i, t.Start?.Path, t.GetLoop( alternate: false )?.Path, t.GainDecibels, t.End?.Path,
			t.FadeInDuration, t.FadeOutDuration, (t.Flags & 1) != 0, (t.Flags & 2) != 0 ) );
		var details = lsnd.DetailSounds.Select( ( d, i ) => (Detail: d, Index: i) ).Where( d => d.Detail.PlaysWith( alternate: false ) ).Select( d => new SoundRegistry.Detail( d.Index, d.Detail.Sound.Path,
			new CeLoopingSoundDetail( null, d.Detail.PeriodMin, d.Detail.PeriodMax, 1, d.Detail.Flags, d.Detail.YawMin, d.Detail.YawMax, d.Detail.PitchMin, d.Detail.PitchMax, d.Detail.DistanceMin, d.Detail.DistanceMax ) ) );
		_registry.AddLoopingSound( context, lsnd.Tag.Path, tracks, details, markLoops: false );
	}

	// Registers a sound tag's event under another name too (an effect role, see EffectRoles); false if the sound has none.
	public bool Alias( MountContext context, string name, string tagPath ) => _registry.Alias( context, name, tagPath );

	// Registers a sound tag's scale 1 event (<tag>__scale1.sound), for surface footsteps.
	public bool RegisterScaleOne( MountContext context, string tagPath ) => _registry.RegisterScaleOne( context, tagPath );

	/// <summary>
	/// The resources registered for a looping sound tag, or null if none of its sounds have samples.
	/// </summary>
	public LoopingSoundResources GetLoopingSound( string tagPath ) => _registry.GetLoopingSound( tagPath );

	// A looping sound as LoopingSoundPlayback plays it, or null.
	public LoopingSoundAsset GetPlayable( string tagPath ) => _registry.GetPlayable( tagPath );

	public bool IsLooped( string tagPath ) => _registry.IsLooped( tagPath );

	bool SampleFileExists( string fileName )
	{
		if ( !_sampleFiles.TryGetValue( fileName, out var exists ) )
			_sampleFiles[fileName] = exists = _samples.Exists( fileName );

		return exists;
	}

	internal static float Decibels( float decibels ) => SoundRegistry.Decibels( decibels );

	public void Dispose() => _samples.Dispose();

	/// <summary>
	/// One permutation of a sound tag as a sound file, its gain baked in (Halo multiplies a sound's gain by its
	/// permutation's). Sounds a looping sound plays as its loop loop seamlessly.
	/// </summary>
	sealed class Halo2SoundFileLoader( Halo2Sounds sounds, string tagPath, SoundSamples samples, string fileName, SoundCompression compression, int channels, int sampleRate, SoundPermutation permutation ) : PermutationFileLoader
	{
		protected internal override MccMount Reader => Halo2Mount.Current;
		public override double Seconds => channels > 0 && sampleRate > 0 ? (double)permutation.PcmBytes / (2 * channels) / sampleRate : 0;

		public override PcmClip DecodeClip()
		{
			var pcm = samples.Decode( fileName, compression, channels, permutation.Chunks );
			if ( permutation.GainDecibels != 0 )
			{
				var gain = Decibels( permutation.GainDecibels );
				for ( var i = 0; i < pcm.Length; i++ )
					pcm[i] = (short)Math.Clamp( MathF.Round( pcm[i] * gain ), short.MinValue, short.MaxValue );
			}

			return new PcmClip( pcm, channels, sampleRate );
		}

		protected override DecodedSound Decode() => new( DecodeClip(), sounds.IsLooped( tagPath ) ? 0 : -1 );
	}
}
