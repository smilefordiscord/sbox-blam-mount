using Blam.Halo3;
using CeLoopingSoundDetail = global::Blam.Halo1.Tags.LoopingSoundDetail;
using PcmClip = global::Blam.Audio.PcmClip;

namespace Sandbox.Mounting.Blam.Halo3;

// Halo 3's sounds, from MCC's FMOD banks (halo3/fmod/pc), as Halo 2's (SoundRegistry): every snd! is a sound event mount://halo3/<tag path>.sound picking one of its permutations at random, and looping sounds get <tag>__track<n>.sound, <tag>__detail<n>.sound and <tag>.sndscape.
// Registering reads tags only; banks open and samples decode (on the thread pool) when a sound first loads. Dialog is English.
static class Halo3Sounds
{
	const SoundLanguage Language = SoundLanguage.English;

	// Compact runtime metadata kept per registered Halo 3 snd! and lsnd tag for Halo3SoundPlayer.
	internal sealed record SoundMeta( int SoundClass, SoundClass ClassInfo, bool AlwaysSpatialize,
		float DontPlayDistance, float AttackDistance, float MaximumDistance, SoundPlayback Playback, SoundScale Scale, List<float> PermutationSkips );

	internal sealed record LoopTrackMeta( int Index, string TrackEvent, string EndEvent, string LoopTagPath,
		float FadeIn, float FadeOut, bool FadeInAtStart, bool FadeOutAtStop, float DontPlayDistance, bool AlwaysSpatialize, int SoundClass );

	static readonly System.Threading.Lock _lock = new();
	static readonly SoundRegistry _registry = new();
	static readonly Dictionary<string, SoundMeta> _meta = new( StringComparer.OrdinalIgnoreCase );
	static readonly Dictionary<string, LoopTrackMeta[]> _loops = new( StringComparer.OrdinalIgnoreCase );
	static SoundBanks _banks;
	static bool _missingBanks;

	public static string EventPath( string tagPath ) => $"mount://halo3/{Halo3Mount.ResourcePath( tagPath )}.sound";

	public static string ScaleOneEventPath( string tagPath ) => $"mount://halo3/{Halo3Mount.ResourcePath( tagPath )}__scale1.sound";

	public static string NormalizeTagKey( string tagPath )
	{
		if ( string.IsNullOrEmpty( tagPath ) ) return null;
		var key = tagPath.Replace( '/', '\\' );
		if ( key.EndsWith( ".snd!", StringComparison.OrdinalIgnoreCase ) ) key = key[..^5];
		else if ( key.EndsWith( ".lsnd", StringComparison.OrdinalIgnoreCase ) ) key = key[..^5];
		return key;
	}

	internal static SoundMeta GetMeta( string tagPath )
	{
		var key = NormalizeTagKey( tagPath );
		if ( key is null ) return null;
		lock ( _lock )
			return _meta.TryGetValue( key, out var meta ) ? meta : null;
	}

	internal static LoopTrackMeta[] GetLoopMeta( string tagPath )
	{
		var key = NormalizeTagKey( tagPath );
		if ( key is null ) return null;
		lock ( _lock )
			return _loops.TryGetValue( key, out var tracks ) ? tracks : null;
	}

	// Registers a sound tag's scale 1 event (<tag>__scale1.sound), for surface footsteps.
	public static bool RegisterScaleOne( MountContext context, string tagPath ) => _registry.RegisterScaleOne( context, tagPath );

	internal static SoundBanks Banks => _banks;

	internal static SoundRegistry.LoopableSound GetSound( string tagPath ) => _registry.GetSound( tagPath );

	internal static bool IsLooped( string tagPath ) => _registry.IsLooped( tagPath );

	// The resources registered for a looping sound tag, or null if none of its sounds play.
	internal static LoopingSoundResources GetLoopingSound( string tagPath ) => _registry.GetLoopingSound( tagPath );

	public static void Register( MountContext context, CacheFile cache, HashSet<string> registered )
	{
		var mount = Halo3Mount.Current;
		if ( !OpenBanks( mount ) )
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
	static bool OpenBanks( Halo3Mount mount )
	{
		lock ( _lock )
		{
			if ( _banks is not null )
				return true;
			if ( _missingBanks )
				return false;

			var dll = System.IO.Path.GetFullPath( System.IO.Path.Combine( mount.FmodDirectory, "..", "..", "halo3.dll" ) );
			var banks = new SoundBanks( mount.FmodDirectory, dll, Language );
			if ( !banks.Exists || !File.Exists( dll ) )
			{
				mount.Logger.Warning( $"Couldn't find Halo 3's FMOD banks in {mount.FmodDirectory} (or halo3.dll), sounds won't be available" );
				_missingBanks = true;
				return false;
			}

			global::Blam.Audio.Fsb5Vorbis.OggDecoder ??= EngineInternals.DecodeOgg;
			if ( global::Blam.Audio.Fsb5Vorbis.OggDecoder is null )
			{
				mount.Logger.Warning( "This s&box build has no Ogg Vorbis decoder the mount can call (Sandbox.SoundData.FromOGG), Halo 3 sounds won't be available" );
				_missingBanks = true;
				return false;
			}

			_banks = banks;
			return true;
		}
	}

	static void Register( MountContext context, SoundTag sound, SoundClasses classes )
	{
		var tag = sound.Tag;
		var soundClass = classes?.Get( sound.SoundClass );
		var (rangeFiles, skipFractions) = _registry.AddFiles( context, tag.Path, sound.PitchRanges, r => r.Permutations, p => p.SkipFraction, p => new Halo3SoundFileLoader( tag.Path, p ) );

		// As Halo 2 plays a sound (Halo2Sounds): gain = base + r * variance + the class's gain at the scale (at most 0 dB), pitch = random pitch + the scale's pitch from the first pitch range whose maximum gain bounds hold it. The event is the sound at scale 0.
		var playback = sound.Playback;
		var (dontPlayDistance, attackDistance, minimumDistance, maximumDistance) = sound.GetFullDistances( soundClass );
		var playing = sound.ChoosePitchRange( sound.Scale.PitchAt( 0 ) + (playback.RandomPitchMin + playback.RandomPitchMax) * 0.5f, r => rangeFiles[r].Count > 0 );
		if ( playing < 0 )
			return;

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
		_registry.AddSound( context, tag.Path, rangeFiles, skipFractions, playing, At, sound.ClassGainAt( soundClass, 1 ), skip, minimumDistance, maximumDistance,
			r => (sound.PitchRanges[r].RateAt( sound.PitchRanges[r].NaturalPitch + playback.RandomPitchMin ), sound.PitchRanges[r].RateAt( sound.PitchRanges[r].NaturalPitch + playback.RandomPitchMax )),
			dontPlayDistance, attackDistance );

		var skips = skipFractions[playing];
		lock ( _lock )
			_meta[tag.Path] = new SoundMeta( sound.SoundClass, soundClass, sound.AlwaysSpatialize, dontPlayDistance, attackDistance, maximumDistance, playback, sound.Scale, skips );
	}

	// As Halo 2's, with each track's loop marked as looping seamlessly here and optional end ("out") tail registered.
	static void RegisterLoopingSound( MountContext context, LoopingSoundTag lsnd )
	{
		var tracks = lsnd.Tracks.Select( ( t, i ) => new SoundRegistry.Track( i, t.Start?.Path, t.GetLoop( alternate: false )?.Path, t.GainDecibels, t.End?.Path ) ).ToList();
		var details = lsnd.DetailSounds.Select( ( d, i ) => (Detail: d, Index: i) ).Where( d => d.Detail.PlaysWith( alternate: false ) ).Select( d => new SoundRegistry.Detail( d.Index, d.Detail.Sound.Path,
			new CeLoopingSoundDetail( null, d.Detail.PeriodMin, d.Detail.PeriodMax, 1, d.Detail.Flags, d.Detail.YawMin, d.Detail.YawMax, d.Detail.PitchMin, d.Detail.PitchMax, d.Detail.DistanceMin, d.Detail.DistanceMax ) ) );
		_registry.AddLoopingSound( context, lsnd.Tag.Path, tracks, details, markLoops: true );

		var basePath = Halo3Mount.ResourcePath( lsnd.Tag.Path );
		var loopForce3D = (lsnd.Flags & (1u << 3)) != 0;
		var metas = new List<LoopTrackMeta>();
		for ( var i = 0; i < lsnd.Tracks.Count; i++ )
		{
			var t = lsnd.Tracks[i];
			var loopPath = t.GetLoop( alternate: false )?.Path;
			if ( string.IsNullOrEmpty( loopPath ) || _registry.GetSound( loopPath ) is null ) continue;
			var loopMeta = GetMeta( loopPath );
			var endEvent = !string.IsNullOrEmpty( t.End?.Path ) && _registry.GetSound( t.End.Path ) is not null
				? $"mount://halo3/{basePath}__track{i}_end.sound" : null;
			metas.Add( new LoopTrackMeta( i, $"mount://halo3/{basePath}__track{i}.sound", endEvent, loopPath,
				t.FadeInDuration, t.FadeOutDuration, (t.Flags & 1) != 0, (t.Flags & 2) != 0,
				loopMeta?.DontPlayDistance ?? 0, loopForce3D || (loopMeta?.AlwaysSpatialize ?? false),
				lsnd.SoundClass >= 0 ? lsnd.SoundClass : loopMeta?.SoundClass ?? 0 ) );
		}
		if ( metas.Count > 0 )
			lock ( _lock )
				_loops[lsnd.Tag.Path] = metas.ToArray();
	}

	internal static float Decibels( float decibels ) => SoundRegistry.Decibels( decibels );

	public static void Shutdown()
	{
		lock ( _lock )
		{
			_banks?.Dispose();
			_banks = null;
			_missingBanks = false;
			_registry.Clear();
			_meta.Clear();
			_loops.Clear();
		}
	}

	// One permutation as a sound file, its gain baked in; sounds a looping sound plays as its loop loop seamlessly.
	sealed class Halo3SoundFileLoader( string tagPath, SoundPermutation permutation ) : PermutationFileLoader
	{
		protected internal override MccMount Reader => Halo3Mount.Current;

		public override double Seconds
		{
			get
			{
				var sample = _banks?.Find( permutation.Hash )?.Sample;
				return sample is { SampleRate: > 0 } ? (double)sample.SampleCount / sample.SampleRate : 0;
			}
		}

		public override PcmClip DecodeClip()
		{
			var banks = _banks;
			if ( banks is null || !banks.Contains( permutation.Hash ) )
				return new PcmClip( [], 1, 48000 );

			var samples = banks.Decode( permutation.Hash );
			var pcm = samples.Pcm;
			if ( IsLooped( tagPath ) )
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

		protected override DecodedSound Decode() => new( DecodeClip(), IsLooped( tagPath ) ? 0 : -1 );
	}
}
