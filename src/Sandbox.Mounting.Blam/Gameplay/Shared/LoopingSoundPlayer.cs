using System;
using Blam.Audio;
using Blam.Gen3;
using Sandbox.Mounting.Blam;

namespace HaloShared;

// What differs between the games that play looping sounds through LoopingSoundPlayer.
interface ILoopingSoundGame
{
	SoundEvents Events { get; }

	// Level added to a sound class's sounds, in dB.
	float MakeupDecibels( int soundClass );

	// Doppler for a sound class: 0 for none, 1 for Halo's full shift.
	float DopplerFactor( int soundClass );

	// Takes one of Halo's channels for a track's loop, false if its class's limits refuse it.
	bool Admit( string loopTag, object source, IChannelSound sound );

	void PlayDetail( string soundTag, Vector3 position, float scale, object source, float volume = 1f, SoundDistances? overrideDistances = null, bool applyMakeup = true );
}

// Plays a looping sound (LoopingSoundPlayback) as s&box sound handles: one per voice and cue, each at the rate and amplitude the playback gives it.
// The owner sets Active, Scale and Position; LoopingSoundPlayers ticks every player once a frame, also after the owner lets go, until it has faded out.
sealed class LoopingSoundPlayer
{
	// Halo 2's speed of sound, world units per second.
	internal const float SpeedOfSound = 111.549f;

	sealed class TrackChannel( LoopingSoundPlayer player, int track ) : IChannelSound
	{
		public bool IsPlaying => !player._released && player.HasVoiceForTrack( track );

		public void Stop() => player.Refuse( track );
	}

	readonly ILoopingSoundGame _game;
	readonly LoopingSoundAsset _asset;
	readonly object _source;
	readonly Dictionary<LoopVoice, SoundHandle> _voices = new();
	readonly List<LoopVoice> _removeVoices = new();
	readonly List<SoundHandle> _oneShots = new();
	readonly List<(SoundHandle Handle, int Track)> _starts = new();
	readonly bool[] _admitted;
	readonly bool[] _refused;
	readonly bool[] _trackActive;
	bool _released;
	Vector3 _listenerVelocity;

	public LoopingSoundPlayback Playback { get; }
	public bool Active { get; set; }
	public float Scale { get; set; }
	public Vector3 Position { get; set; }

	// Inches per second, for doppler.
	public Vector3 Velocity { get; set; }

	// Unspatialized first-person playback, panned for a dual-wielded hand (-1 left, 1 right).
	public bool Local { get; init; }
	public int DualPan { get; init; }

	// Handles parented to this object follow it instead of Position.
	public GameObject Follow { get; init; }

	// Additional linear gain multiplier (e.g. directional cone attenuation) and optional per-track overrides.
	public float GainScale { get; set; } = 1f;
	public float[] TrackGainScales { get; set; }

	// Whether combat makeup gain applies (false for ambient sound scenery and object loops).
	public bool ApplyMakeup { get; init; } = true;

	// Optional placement distance envelope merged over each track's and detail's own distances.
	public SoundDistances? OverrideDistances { get; init; }

	public bool Finished => _released && Playback.Finished && _oneShots.Count == 0;

	public LoopingSoundPlayer( ILoopingSoundGame game, LoopingSoundAsset asset, object source, Scene scene = null )
	{
		_game = game;
		_asset = asset;
		_source = source;
		Playback = new LoopingSoundPlayback( asset.Definition );
		_admitted = new bool[asset.Definition.Tracks.Count];
		_refused = new bool[asset.Definition.Tracks.Count];
		_trackActive = new bool[asset.Definition.Tracks.Count];
		Preload( game.Events, asset );
		LoopingSoundPlayers.Register( scene, this );
	}

	// Starts loading every event the looping sound can play.
	public static void Preload( SoundEvents events, LoopingSoundAsset asset )
	{
		foreach ( var list in asset.Loops.Concat( asset.Starts ).Concat( asset.Ends ) )
		{
			foreach ( var path in list )
			{
				if ( path is not null && !events.TryLoaded( path, out _ ) )
					events.Request( path );
			}
		}
	}

	// The owner is done: it stops (fading out and playing its end sounds, or at once) and is dropped once silent.
	public void Release( bool fade = true, bool playEnd = true )
	{
		Active = false;
		_released = true;
		if ( !fade )
		{
			Playback.Stop( playEnd );
			StopStarts();
			PlayCues();
			Sync();
		}
	}

	internal void Tick( float dt, Vector3 listenerVelocity )
	{
		if ( Application.IsHeadless ) return;
		_listenerVelocity = listenerVelocity;
		Playback.Update( dt, Active && !_released, Scale );
		if ( !Playback.Active ) StopStarts();
		PlayCues();
		Sync();
	}

	bool HasVoiceForTrack( int track )
	{
		foreach ( var voice in _voices.Keys )
			if ( voice.Track == track ) return true;
		return false;
	}

	static bool ContainsVoice( IReadOnlyList<LoopVoice> voices, LoopVoice target )
	{
		for ( var i = 0; i < voices.Count; i++ )
			if ( ReferenceEquals( voices[i], target ) ) return true;
		return false;
	}

	void Refuse( int track )
	{
		_refused[track] = true;
		if ( _voices.Count == 0 ) return;
		_removeVoices.Clear();
		foreach ( var (voice, handle) in _voices )
		{
			if ( voice.Track != track ) continue;
			handle?.Stop( 0 );
			_removeVoices.Add( voice );
		}
		for ( var i = 0; i < _removeVoices.Count; i++ )
			_voices.Remove( _removeVoices[i] );
		_removeVoices.Clear();
	}

	void Sync()
	{
		var doppler = DopplerRatio();
		var activeVoices = Playback.Voices;
		if ( _voices.Count > 0 )
		{
			_removeVoices.Clear();
			foreach ( var (voice, handle) in _voices )
			{
				if ( ContainsVoice( activeVoices, voice ) && handle is { IsValid: true } ) continue;
				handle?.Stop( 0.02f );
				_removeVoices.Add( voice );
			}
			for ( var i = 0; i < _removeVoices.Count; i++ )
				_voices.Remove( _removeVoices[i] );
			_removeVoices.Clear();
		}

		Array.Clear( _trackActive );
		for ( var i = 0; i < activeVoices.Count; i++ )
			_trackActive[activeVoices[i].Track] = true;
		for ( var t = 0; t < _admitted.Length; t++ )
		{
			if ( _trackActive[t] ) continue;
			_admitted[t] = false;
			_refused[t] = false;
		}

		for ( var i = 0; i < activeVoices.Count; i++ )
		{
			var voice = activeVoices[i];
			if ( _refused[voice.Track] || (Local && _asset.Distant[voice.Track]) ) continue;
			var part = Playback.Definition.Tracks[voice.Track].Loop;
			if ( !_voices.TryGetValue( voice, out var handle ) )
			{
				var loops = _asset.Loops[voice.Track];
				if ( (uint)voice.Range >= (uint)loops.Length || loops[voice.Range] is not { } path || !_game.Events.TryLoaded( path, out var e ) )
					continue;
				if ( !_admitted[voice.Track] )
				{
					if ( !_game.Admit( _asset.LoopTags[voice.Track], _source, new TrackChannel( this, voice.Track ) ) )
					{
						_refused[voice.Track] = true;
						continue;
					}
					_admitted[voice.Track] = true;
				}
				handle = SoundEvents.PlayPermutation( e, e.Sounds?.FirstOrDefault(), 0 );
				if ( handle is null ) continue;
				Configure( handle, voice.Track, voice.Range );
				_voices[voice] = handle;
			}

			if ( !IsLocal( voice.Track ) && !Follow.IsValid() ) handle.Position = Position;
			handle.Volume = Volume( voice.Amplitude, part.SoundClass, voice.Track );
			handle.Pitch = voice.Rate * Doppler( doppler, part.SoundClass );
		}

		for ( var i = _oneShots.Count - 1; i >= 0; i-- )
		{
			var handle = _oneShots[i];
			if ( !handle.IsValid || handle.IsStopped || handle.Finished ) _oneShots.RemoveAt( i );
			else if ( !handle.ListenLocal && !Follow.IsValid() ) handle.Position = Position;
		}
	}

	void PlayCues()
	{
		var cues = Playback.Cues;
		for ( var i = 0; i < cues.Count; i++ )
		{
			var cue = cues[i];
			if ( cue.Kind == LoopCueKind.Detail )
			{
				var detail = Playback.Definition.Details[cue.Index];
				var offset = new Vector3( MathF.Cos( cue.Pitch ) * MathF.Cos( cue.Yaw ), MathF.Cos( cue.Pitch ) * MathF.Sin( cue.Yaw ), MathF.Sin( cue.Pitch ) ) * WorldUnits.ToInches( cue.Distance );
				_game.PlayDetail( detail.SoundPath, Position + offset, Playback.Scale, _source, Math.Clamp( GainScale, 0f, 1f ), OverrideDistances, ApplyMakeup );
				continue;
			}

			var track = Playback.Definition.Tracks[cue.Index];
			var (paths, part) = cue.Kind == LoopCueKind.Start ? (_asset.Starts[cue.Index], track.Start) : (_asset.Ends[cue.Index], track.End);
			if ( Local && _asset.Distant[cue.Index] ) continue;
			if ( paths.ElementAtOrDefault( cue.Range ) is not { } path || !_game.Events.TryLoaded( path, out var e ) ) continue;
			var handle = SoundEvents.PlayPermutation( e, _game.Events.NextPermutation( e, (List<float>)null, static s => s ), 0 );
			if ( handle is null ) continue;
			Configure( handle, cue.Index, cue.Range );
			handle.Volume = Volume( cue.Amplitude, part.SoundClass, cue.Index );
			handle.Pitch = cue.Rate;
			_oneShots.Add( handle );
			if ( cue.Kind == LoopCueKind.Start ) _starts.Add( (handle, cue.Index) );
		}
	}

	// A start sound still playing when the looping sound stops goes with its track, over the track's fade out.
	void StopStarts()
	{
		foreach ( var (handle, track) in _starts )
		{
			if ( !handle.IsValid || handle.IsStopped || handle.Finished ) continue;
			var definition = Playback.Definition.Tracks[track];
			handle.Stop( definition.FadeOutAtStop ? MathF.Max( 0.02f, definition.FadeOut ) : 0.02f );
		}
		_starts.Clear();
	}

	float Volume( float amplitude, int soundClass, int track )
	{
		var makeup = ApplyMakeup ? SoundRegistry.Decibels( _game.MakeupDecibels( soundClass ) ) : 1f;
		var scale = TrackGainScales is { } ts && (uint)track < (uint)ts.Length ? ts[track] : GainScale;
		return MathF.Min( 1f, amplitude * makeup ) * Math.Clamp( scale, 0f, 1f );
	}

	float Doppler( float ratio, int soundClass )
	{
		var factor = _game.DopplerFactor( soundClass );
		return factor <= 0 || ratio == 1 ? 1 : MathF.Pow( ratio, factor );
	}

	// Halo 2's doppler: (c - listener velocity) / (c - source velocity) along the line from the sound to the listener, between 1/8 and 4.
	float DopplerRatio()
	{
		if ( Local ) return 1;
		var listener = Sound.Listener.Position;
		var toListener = listener - Position;
		if ( toListener.LengthSquared < 1 ) return 1;
		var direction = toListener.Normal;
		var source = WorldUnits.ToWorldUnits( Vector3.Dot( Velocity, direction ) );
		var heard = WorldUnits.ToWorldUnits( Vector3.Dot( _listenerVelocity, direction ) );
		return Math.Clamp( (SpeedOfSound - heard) / MathF.Max( 0.001f, SpeedOfSound - source ), 0.125f, 4 );
	}

	bool IsLocal( int track ) => Local && !_asset.Spatialized[track];

	void Configure( SoundHandle handle, int track, int range )
	{
		handle.OcclusionEnabled = false;
		if ( IsLocal( track ) )
		{
			handle.ListenLocal = true;
			handle.DistanceAttenuation = false;
			handle.AirAbsorption = false;
			handle.SpacialBlend = DualPan != 0 ? 0.35f : 0;
			if ( DualPan != 0 ) handle.Position = new Vector3( 16, -DualPan * 14, 0 );
			return;
		}
		if ( OverrideDistances is { } over && _asset.RangeDistances is { } rd && (uint)track < (uint)rd.Length && rd[track] is { } ranges && (uint)range < (uint)ranges.Length && over.Overrides( ranges[range] ) )
		{
			var merged = ranges[range].Merge( over ).Clamped();
			if ( merged.Maximum > 0f )
			{
				handle.DistanceAttenuation = true;
				handle.Distance = merged.Maximum * MccMount.WorldScale;
				handle.Falloff = SoundEventLoader.BuildFalloff( merged, _asset.ReachFalloff );
				handle.FalloffMode = SoundFalloffMode.Curve;
			}
		}
		handle.Position = Follow.IsValid() ? Follow.WorldPosition : Position;
		if ( Follow.IsValid() )
		{
			handle.Parent = Follow;
			handle.FollowParent = true;
		}
	}

	internal void StopAll()
	{
		foreach ( var handle in _voices.Values ) handle?.Stop( 0 );
		_voices.Clear();
		foreach ( var handle in _oneShots ) handle?.Stop( 0 );
		_oneShots.Clear();
		_starts.Clear();
	}
}

// Ticks every looping sound player of the scene once a frame.
sealed class LoopingSoundPlayers : GameObjectSystem<LoopingSoundPlayers>
{
	static readonly List<LoopingSoundPlayer> Pending = new();
	readonly List<LoopingSoundPlayer> _players = new();
	Vector3 _listener;
	bool _hasListener;

	// This scene's listener in inches per second, smoothed over a few frames; each scene has its own listener, so a shared one mixed the play scene's with the editor scene's origin.
	Vector3 _listenerVelocity;

	public LoopingSoundPlayers( Scene scene ) : base( scene )
	{
		Listen( Stage.FinishUpdate, 0, Tick, "Halo.LoopingSounds" );
	}

	public static void Register( LoopingSoundPlayer player ) => Register( null, player );

	public static void Register( Scene scene, LoopingSoundPlayer player )
	{
		if ( (scene ?? Game.ActiveScene) is { } target && Get( target ) is { } system ) system._players.Add( player );
		else Pending.Add( player );
	}

	void Tick()
	{
		if ( Scene != Game.ActiveScene ) return;
		_players.AddRange( Pending );
		Pending.Clear();

		var dt = Time.Delta;
		var listener = Sound.Listener.Position;
		if ( dt > 0 )
		{
			var velocity = _hasListener ? (listener - _listener) / dt : Vector3.Zero;
			// A listener faster than sound has cut to a new view, which has no doppler.
			if ( WorldUnits.ToWorldUnits( velocity.Length ) >= LoopingSoundPlayer.SpeedOfSound ) velocity = _listenerVelocity = Vector3.Zero;
			_listenerVelocity = Vector3.Lerp( _listenerVelocity, velocity, 1 - MathF.Exp( -10 * dt ) );
		}
		_listener = listener;
		_hasListener = true;

		for ( var i = _players.Count - 1; i >= 0; i-- )
		{
			var player = _players[i];
			player.Tick( dt, _listenerVelocity );
			if ( player.Finished ) _players.RemoveAt( i );
		}
	}

	public override void Dispose()
	{
		foreach ( var player in _players ) player.StopAll();
		_players.Clear();
		base.Dispose();
	}
}
