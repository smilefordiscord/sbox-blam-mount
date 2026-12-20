using Blam.Audio;
using Blam.Gen3;
using CeLoopingSoundDetail = global::Blam.Halo1.Tags.LoopingSoundDetail;
using PcmClip = global::Blam.Audio.PcmClip;

namespace Sandbox.Mounting.Blam.Gen3;

// A Gen3 game's sounds, from MCC's FMOD banks (<game>/fmod/pc), as Halo 2's (SoundRegistry): every snd! is a sound event mount://<ident>/<tag path>.sound picking one of its permutations at random, and looping sounds get <tag>__track<n>.sound, <tag>__detail<n>.sound and <tag>.sndscape.
// Registering reads tags only; banks open and samples decode (on the thread pool) when a sound first loads. Dialog is English.
sealed class Gen3Sounds( Gen3Mount mount )
{
	const SoundLanguage Language = SoundLanguage.English;

	// Compact runtime metadata kept per registered snd! and lsnd tag for Gen3SoundPlayer.
	internal sealed record SoundMeta( int SoundClass, SoundClass ClassInfo, bool AlwaysSpatialize,
		float DontPlayDistance, float AttackDistance, float MaximumDistance, SoundPlayback Playback, SoundScale Scale, List<float> PermutationSkips,
		SoundDistances Distances = default, bool ReachFalloff = false );

	readonly System.Threading.Lock _lock = new();
	readonly SoundRegistry _registry = new( mount.Ident );
	readonly Dictionary<string, SoundMeta> _meta = new( StringComparer.OrdinalIgnoreCase );
	SoundBanks _banks;
	bool _missingBanks;

	public string ScaleOneEventPath( string tagPath ) => $"mount://{mount.Ident}/{MccMount.ResourcePath( tagPath )}__scale1.sound";

	public static string NormalizeTagKey( string tagPath )
	{
		if ( string.IsNullOrEmpty( tagPath ) ) return null;
		var key = tagPath.Replace( '/', '\\' );
		if ( key.EndsWith( ".snd!", StringComparison.OrdinalIgnoreCase ) ) key = key[..^5];
		else if ( key.EndsWith( ".lsnd", StringComparison.OrdinalIgnoreCase ) ) key = key[..^5];
		return key;
	}

	internal SoundMeta GetMeta( string tagPath )
	{
		var key = NormalizeTagKey( tagPath );
		if ( key is null ) return null;
		lock ( _lock )
			return _meta.TryGetValue( key, out var meta ) ? meta : null;
	}

	// Registers a sound tag's scale 1 event (<tag>__scale1.sound), for surface footsteps.
	public bool RegisterScaleOne( MountContext context, string tagPath ) => _registry.RegisterScaleOne( context, tagPath );

	internal SoundBanks Banks => _banks;

	internal SoundRegistry.LoopableSound GetSound( string tagPath ) => _registry.GetSound( tagPath );

	internal bool IsLooped( string tagPath ) => _registry.IsLooped( tagPath );

	// The resources registered for a looping sound tag, or null if none of its sounds play.
	internal LoopingSoundResources GetLoopingSound( string tagPath ) => _registry.GetLoopingSound( tagPath );

	// A looping sound as LoopingSoundPlayback plays it, or null.
	internal LoopingSoundAsset GetPlayable( string tagPath ) => _registry.GetPlayable( NormalizeTagKey( tagPath ) );

	public void Register( MountContext context, CacheFile cache, HashSet<string> registered )
	{
		if ( !OpenBanks() )
			return;

		var gestalt = SoundGestalt.ForCache( cache );
		if ( gestalt is null )
			return;

		var classes = SoundClasses.ForCache( cache );
		foreach ( var tag in cache.TagsOf( "snd!" ) )
		{
			if ( tag.Address == 0 || string.IsNullOrEmpty( tag.Path ) || !registered.Add( $"{tag.Path}.snd!" ) )
				continue;

			try
			{
				Register( context, new SoundTag( tag, gestalt ), classes );
			}
			catch ( Exception e )
			{
				mount.Logger.Warning( e, $"Skipping sound {tag.Path}: {e.Message}" );
			}
		}

		foreach ( var tag in cache.TagsOf( "lsnd" ) )
		{
			if ( tag.Address == 0 || string.IsNullOrEmpty( tag.Path ) || !registered.Add( $"{tag.Path}.lsnd" ) )
				continue;

			try
			{
				RegisterLoopingSound( context, new LoopingSoundTag( tag ) );
			}
			catch ( Exception e )
			{
				mount.Logger.Warning( e, $"Skipping looping sound {tag.Path}: {e.Message}" );
			}
		}
	}
	bool OpenBanks()
	{
		lock ( _lock )
		{
			if ( _banks is not null )
				return true;
			if ( _missingBanks )
				return false;

			var dll = System.IO.Path.GetFullPath( System.IO.Path.Combine( mount.FmodDirectory, "..", "..", mount.Game.DllName ) );
			var banks = new SoundBanks( mount.FmodDirectory, dll, Language );
			if ( !banks.Exists || !File.Exists( dll ) )
			{
				mount.Logger.Warning( $"Couldn't find {mount.Title}'s FMOD banks in {mount.FmodDirectory} (or {mount.Game.DllName}), sounds won't be available" );
				_missingBanks = true;
				return false;
			}

			global::Blam.Audio.Fsb5Vorbis.OggDecoder ??= EngineInternals.DecodeOgg;
			if ( global::Blam.Audio.Fsb5Vorbis.OggDecoder is null )
			{
				mount.Logger.Warning( $"This s&box build has no Ogg Vorbis decoder the mount can call (Sandbox.SoundData.FromOGG), {mount.Title} sounds won't be available" );
				_missingBanks = true;
				return false;
			}

			_banks = banks;
			return true;
		}
	}

	void Register( MountContext context, SoundTag sound, SoundClasses classes )
	{
		var tag = sound.Tag;
		var soundClass = classes?.Get( sound.SoundClass );
		var (rangeFiles, skipFractions) = _registry.AddFiles( context, tag.Path, sound.PitchRanges, r => r.Permutations, p => p.SkipFraction,
			p => _banks.Contains( p.Hash ) ? new Gen3SoundFileLoader( this, tag.Path, p ) : null );

		// As Halo 2 plays a sound (Halo2Sounds): gain = base + r * variance + the class's gain at the scale (at most 0 dB), pitch = random pitch + the scale's pitch from the first pitch range whose maximum gain bounds hold it. The event is the sound at scale 0.
		var playback = sound.Playback;
		var playing = sound.ChoosePitchRange( sound.Scale.PitchAt( 0 ) + (playback.RandomPitchMin + playback.RandomPitchMax) * 0.5f, r => rangeFiles[r].Count > 0 );
		if ( playing < 0 )
			return;

		var reachFalloff = sound.Tag.Cache.Game.Offsets.SoundTag.ZeroInheritsClassDistances;
		var distances = sound.GetRangeDistances( soundClass, playing );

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

		// What looping sounds play it with: scale 1, tracks at the random pitch's lower bound (as Halo 2).
		var skip = Math.Clamp( playback.SkipFraction * sound.Scale.SkipMax, 0, 0.95f );
		_registry.AddSound( context, tag.Path, rangeFiles, skipFractions, playing, At, sound.ClassGainAt( soundClass, 1 ), skip,
			r => sound.GetRangeDistances( soundClass, r ),
			r => (sound.PitchRanges[r].RateAt( sound.PitchRanges[r].NaturalPitch + playback.RandomPitchMin ), sound.PitchRanges[r].RateAt( sound.PitchRanges[r].NaturalPitch + playback.RandomPitchMax )),
			reachFalloff, LoopPart( sound, soundClass, rangeFiles ) );

		var skips = skipFractions[playing];
		lock ( _lock )
			_meta[tag.Path] = new SoundMeta( sound.SoundClass, soundClass, sound.AlwaysSpatialize, distances.DontPlay, distances.Attack, distances.Maximum, playback, sound.Scale, skips, distances, reachFalloff );
	}

	// The sound as a looping sound plays it (LoopingSoundPlayback).
	static LoopSoundPart LoopPart( SoundTag sound, SoundClass soundClass, List<List<DecodedSoundLoader>> rangeFiles ) => new(
		sound.PitchRanges.Select( ( r, i ) => new LoopPitchRange( r.NaturalPitch, r.BendMin, r.BendMax, r.MaxGainMin, r.MaxGainMax, rangeFiles[i].Count > 0 ) ).ToList(),
		sound.BlendsPitchRanges, sound.Playback.MaximumBendPerSecond, sound.Scale.PitchMin, sound.Scale.PitchMax, sound.Scale.GainMin, sound.Scale.GainMax,
		soundClass?.GainMin ?? 0, soundClass?.GainMax ?? 0, sound.Playback.RandomPitchMin, sound.Playback.RandomPitchMax, sound.SoundClass, 0 );

	// As Halo 2's, with each track's loop marked as looping seamlessly here; lsnd flag bit 3 or the loop's own flag keeps a track spatialized for first-person playback.
	void RegisterLoopingSound( MountContext context, LoopingSoundTag lsnd )
	{
		var spatialized = (lsnd.Flags & (1u << 3)) != 0;
		var tracks = lsnd.Tracks.Select( ( t, i ) => new SoundRegistry.Track( i, t.Start?.Path, t.GetLoop( alternate: false )?.Path, t.GainDecibels, t.End?.Path,
			t.FadeInDuration, t.FadeOutDuration, (t.Flags & 1) != 0, (t.Flags & 2) != 0, spatialized || (GetMeta( t.GetLoop( alternate: false )?.Path )?.AlwaysSpatialize ?? false) ) ).ToList();
		var details = lsnd.DetailSounds.Select( ( d, i ) => (Detail: d, Index: i) ).Where( d => d.Detail.PlaysWith( alternate: false ) ).Select( d => new SoundRegistry.Detail( d.Index, d.Detail.Sound.Path,
			new CeLoopingSoundDetail( null, d.Detail.PeriodMin, d.Detail.PeriodMax, 1, d.Detail.Flags, d.Detail.YawMin, d.Detail.YawMax, d.Detail.PitchMin, d.Detail.PitchMax, d.Detail.DistanceMin, d.Detail.DistanceMax ) ) );
		_registry.AddLoopingSound( context, lsnd.Tag.Path, tracks, details, markLoops: true );

	}

	internal static float Decibels( float decibels ) => SoundRegistry.Decibels( decibels );

	public void Shutdown()
	{
		lock ( _lock )
		{
			_banks?.Dispose();
			_banks = null;
			_missingBanks = false;
			_registry.Clear();
			_meta.Clear();
		}
	}

	// One permutation as a sound file, its gain baked in; sounds a looping sound plays as its loop loop seamlessly.
	sealed class Gen3SoundFileLoader( Gen3Sounds sounds, string tagPath, SoundPermutation permutation ) : PermutationFileLoader
	{
		protected internal override MccMount Reader => Host as MccMount;

		public override double Seconds
		{
			get
			{
				var sample = sounds._banks?.Find( permutation.Hash )?.Sample;
				return sample is { SampleRate: > 0 } ? (double)sample.SampleCount / sample.SampleRate : 0;
			}
		}

		public override PcmClip DecodeClip()
		{
			var banks = sounds._banks;
			if ( banks is null || !banks.Contains( permutation.Hash ) )
				return new PcmClip( [], 1, 48000 );

			var samples = banks.Decode( permutation.Hash );
			var pcm = samples.Pcm;
			if ( sounds.IsLooped( tagPath ) )
			{
				var loopEnd = (int)banks.LoopEnd( permutation.Hash );
				var trimmed = loopEnd * samples.Channels;
				if ( loopEnd > 0 && trimmed > 0 && trimmed < pcm.Length )
					pcm = pcm[..trimmed];
			}
			if ( permutation.GainDecibels != 0 )
			{
				var scale = Decibels( permutation.GainDecibels );
				for ( var i = 0; i < pcm.Length; i++ )
					pcm[i] = (short)Math.Clamp( MathF.Round( pcm[i] * scale ), short.MinValue, short.MaxValue );
			}

			return new PcmClip( pcm, samples.Channels, samples.SampleRate );
		}

		protected override DecodedSound Decode() => new( DecodeClip(), sounds.IsLooped( tagPath ) ? 0 : -1 );
	}
}
