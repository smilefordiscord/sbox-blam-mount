using System;
using System.Collections.Generic;

namespace Blam.Audio;

// How Halo 2 and Halo 3 play a looping sound (lsnd), engine-free: docs/halo3/vehicles/audio.md section 3 (halo2.dll track update, start/stop, range choice and per-frame pitch/gain; halo3.dll's copy of the track update).
// The caller gives a scale and whether the looping sound is active every update and plays the voices and cues this produces.

// One pitch range of a sound (cents): recorded at NaturalPitch, played within the bend bounds, at full gain within the maximum gain bounds.
public sealed record LoopPitchRange( float NaturalPitch, float BendMin, float BendMax, float MaxGainMin, float MaxGainMax, bool HasSamples )
{
	public bool HasFullGainAt( float pitch ) => pitch >= MaxGainMin && pitch <= MaxGainMax;

	public bool Bends( float pitch ) => pitch >= BendMin && pitch <= BendMax;

	public float DistanceTo( float pitch ) => pitch < BendMin ? BendMin - pitch : pitch > BendMax ? pitch - BendMax : 0;

	public float RateAt( float pitch ) => MathF.Pow( 2, (pitch - NaturalPitch) / 1200 );

	// A blended range's gain as amplitude: full inside the maximum gain bounds, an equal-power ramp from -64 dB at the bend bounds.
	public float BlendAmplitude( float pitch )
	{
		if ( HasFullGainAt( pitch ) )
			return 1;

		var (edge, full) = pitch < MaxGainMin ? (BendMin, MaxGainMin) : (BendMax, MaxGainMax);
		var t = full == edge ? 1 : Math.Clamp( (pitch - edge) / (full - edge), 0, 1 );
		var silent = LoopSoundPart.Amplitude( LoopSoundPart.Silence );
		return silent + (1 - silent) * MathF.Sqrt( t );
	}
}

// A sound (snd!) as a looping sound plays it: pitch ranges in the tag's order, the scale's pitch (cents) and gain (dB) modifiers, its class's gain bounds (dB), random pitch (cents), how fast range choice follows the scale, and whether ranges blend or switch.
public sealed record LoopSoundPart( IReadOnlyList<LoopPitchRange> Ranges, bool Blend, float MaximumBendPerSecond,
	float PitchMin, float PitchMax, float GainMin, float GainMax, float ClassGainMin, float ClassGainMax,
	float RandomPitchMin, float RandomPitchMax, int SoundClass, float Seconds )
{
	public const float Silence = -64;

	public static float Amplitude( float decibels ) => MathF.Pow( 10, Math.Clamp( decibels, Silence, 0 ) / 20 );

	public float PitchAt( float scale ) => PitchMin + (PitchMax - PitchMin) * scale;

	// The class gain plus the scale's gain modifier (dB), interpolated by amplitude between scale 0 and 1 as Halo 2 does.
	public float GainAt( float scale )
	{
		var at0 = Amplitude( ClassGainMin + GainMin );
		var at1 = Amplitude( ClassGainMax + GainMax );
		var amplitude = at0 + (at1 - at0) * Math.Clamp( scale, 0, 1 );
		return amplitude > 0 ? Math.Clamp( 20 * MathF.Log10( amplitude ), Silence, 0 ) : Silence;
	}

	// Keeps the preferred range while the pitch is inside its maximum gain bounds, else the first range whose maximum gain bounds hold it, else the nearest by bend bounds; -1 without samples.
	public int ChooseRange( float pitch, int preferred = -1 )
	{
		if ( preferred >= 0 && preferred < Ranges.Count && Ranges[preferred].HasSamples && Ranges[preferred].HasFullGainAt( pitch ) )
			return preferred;

		for ( var r = 0; r < Ranges.Count; r++ )
		{
			if ( Ranges[r].HasSamples && Ranges[r].HasFullGainAt( pitch ) )
				return r;
		}

		var best = -1;
		for ( var r = 0; r < Ranges.Count; r++ )
		{
			if ( Ranges[r].HasSamples && (best < 0 || Ranges[r].DistanceTo( pitch ) < Ranges[best].DistanceTo( pitch )) )
				best = r;
		}
		return best;
	}
}

// One track of a looping sound: its gain (dB), fades (seconds) and start ("in"), loop and end ("out") sounds; Start and End may be null.
public sealed record LoopTrackDefinition( float Gain, float FadeIn, float FadeOut, bool FadeInAtStart, bool FadeOutAtStop,
	LoopSoundPart Start, LoopSoundPart Loop, LoopSoundPart End );

// A detail sound, played every random period while the looping sound plays, at a random direction and distance (radians, world units).
public sealed record LoopDetailDefinition( string SoundPath, float PeriodMin, float PeriodMax, bool StartImmediately,
	float YawMin, float YawMax, float PitchMin, float PitchMax, float DistanceMin, float DistanceMax );

public sealed record LoopingSoundDefinition( IReadOnlyList<LoopTrackDefinition> Tracks, IReadOnlyList<LoopDetailDefinition> Details );

// One playing pitch range of a track's loop: its amplitude (before distance) and playback rate this update.
public sealed class LoopVoice
{
	public int Track { get; init; }
	public int Range { get; init; }
	public float RandomPitch { get; init; }
	public float Amplitude { get; internal set; }
	public float Rate { get; internal set; }

	// Switch-mode crossfade, linear in amplitude.
	internal float Mix;
	internal float MixTarget;
}

public enum LoopCueKind
{
	Start,
	End,
	Detail,
}

// A one-shot to play this update: a track's start or end sound at a range, amplitude and rate, or a detail at a direction and distance.
public readonly record struct LoopCue( LoopCueKind Kind, int Index, int Range, float Amplitude, float Rate,
	float Yaw = 0, float Pitch = 0, float Distance = 0 );

public sealed class LoopingSoundPlayback
{
	// How long a switching loop crossfades from one pitch range to the next.
	public const float CrossfadeSeconds = 0.75f;

	enum Phase
	{
		Off,
		Waiting,
		Playing,
		Stopping,
	}

	sealed class TrackState
	{
		public Phase Phase;
		public float Bent;
		public float Fade;
		public float Wait;
		public int Range = -1;
		public readonly List<LoopVoice> Voices = new();
	}

	readonly TrackState[] _tracks;
	readonly float[] _detailTimers;
	readonly Func<float> _random;
	readonly List<LoopVoice> _voices = new();
	readonly List<LoopCue> _cues = new();

	public LoopingSoundDefinition Definition { get; }
	public bool Active { get; private set; }
	public float Scale { get; private set; }

	// Every voice of every track, rebuilt each update.
	public IReadOnlyList<LoopVoice> Voices => _voices;

	// The one-shots this update started.
	public IReadOnlyList<LoopCue> Cues => _cues;

	public bool Finished => !Active && Array.TrueForAll( _tracks, t => t.Phase == Phase.Off );

	// random returns a number in [0, 1).
	public LoopingSoundPlayback( LoopingSoundDefinition definition, Func<float> random = null )
	{
		Definition = definition;
		_random = random ?? (() => Random.Shared.NextSingle());
		_tracks = new TrackState[definition.Tracks.Count];
		for ( var i = 0; i < _tracks.Length; i++ )
			_tracks[i] = new TrackState();
		_detailTimers = new float[definition.Details.Count];
	}

	public float BentScale( int track ) => _tracks[track].Bent;

	public void Update( float dt, bool active, float scale )
	{
		_cues.Clear();
		Scale = scale = Math.Clamp( scale, 0, 1 );
		dt = MathF.Max( dt, 0 );

		if ( active && !Active )
			Begin( scale );
		else if ( !active && Active )
			End( scale, playEnd: true );
		Active = active;

		for ( var i = 0; i < _tracks.Length; i++ )
			UpdateTrack( i, dt, scale );

		if ( Active )
			UpdateDetails( dt );

		_voices.Clear();
		foreach ( var track in _tracks )
			_voices.AddRange( track.Voices );
	}

	// Stops at once, without fades; playEnd plays the end sounds.
	public void Stop( bool playEnd )
	{
		_cues.Clear();
		if ( Active )
			End( Scale, playEnd );
		Active = false;
		foreach ( var track in _tracks )
		{
			track.Phase = Phase.Off;
			track.Voices.Clear();
			track.Range = -1;
		}
		_voices.Clear();
	}

	void Begin( float scale )
	{
		for ( var i = 0; i < _tracks.Length; i++ )
		{
			var state = _tracks[i];
			var track = Definition.Tracks[i];
			var fadeIn = track.FadeInAtStart && track.FadeIn > 0;

			// Started again while fading out: the loop keeps playing and fades back in.
			if ( state.Phase == Phase.Stopping )
			{
				state.Phase = Phase.Playing;
				if ( !fadeIn ) state.Fade = 1;
				continue;
			}
			if ( state.Phase != Phase.Off )
				continue;

			state.Bent = scale;
			state.Range = -1;
			state.Fade = fadeIn ? 0 : 1;
			state.Phase = Phase.Playing;
			if ( track.Start is { } start && OneShot( LoopCueKind.Start, i, track, start, scale ) && !fadeIn )
			{
				// Without a fade in the loop waits for the start sound to finish.
				state.Phase = Phase.Waiting;
				state.Wait = start.Seconds;
			}
		}

		for ( var d = 0; d < _detailTimers.Length; d++ )
			_detailTimers[d] = Definition.Details[d].StartImmediately ? 0 : Period( Definition.Details[d] );
	}

	void End( float scale, bool playEnd )
	{
		for ( var i = 0; i < _tracks.Length; i++ )
		{
			var state = _tracks[i];
			var track = Definition.Tracks[i];
			if ( state.Phase is Phase.Off or Phase.Stopping )
				continue;

			if ( playEnd && track.End is { } end )
				OneShot( LoopCueKind.End, i, track, end, scale );

			if ( state.Phase == Phase.Playing && track.FadeOutAtStop && track.FadeOut > 0 )
			{
				state.Phase = Phase.Stopping;
				continue;
			}
			state.Phase = Phase.Off;
			state.Voices.Clear();
			state.Range = -1;
		}
	}

	bool OneShot( LoopCueKind kind, int index, LoopTrackDefinition track, LoopSoundPart part, float scale )
	{
		var random = part.RandomPitchMin + (part.RandomPitchMax - part.RandomPitchMin) * _random();
		var pitch = part.PitchAt( scale ) + random;
		var range = part.ChooseRange( pitch );
		if ( range < 0 )
			return false;

		var amplitude = LoopSoundPart.Amplitude( track.Gain + part.GainAt( scale ) );
		_cues.Add( new LoopCue( kind, index, range, amplitude, part.Ranges[range].RateAt( pitch ) ) );
		return true;
	}

	void UpdateTrack( int index, float dt, float scale )
	{
		var state = _tracks[index];
		var track = Definition.Tracks[index];
		var loop = track.Loop;
		if ( state.Phase == Phase.Off || loop is null )
			return;

		// Range choice follows the scale at most the loop's bend per second; pitch and gain follow it at once.
		var bend = loop.MaximumBendPerSecond;
		state.Bent = MathF.Abs( bend ) < 0.0001f ? scale : state.Bent + Math.Clamp( scale - state.Bent, -MathF.Abs( bend ) * dt, MathF.Abs( bend ) * dt );

		if ( state.Phase == Phase.Waiting )
		{
			state.Wait -= dt;
			if ( state.Wait > 0 )
				return;
			state.Phase = Phase.Playing;
		}

		if ( state.Phase == Phase.Stopping )
		{
			state.Fade -= dt / track.FadeOut;
			if ( state.Fade <= 0 )
			{
				state.Phase = Phase.Off;
				state.Voices.Clear();
				state.Range = -1;
				return;
			}
		}
		else if ( state.Fade < 1 )
		{
			state.Fade = track.FadeInAtStart && track.FadeIn > 0 ? MathF.Min( 1, state.Fade + dt / track.FadeIn ) : 1;
		}

		var randomPitch = loop.RandomPitchMin;
		var chosenPitch = loop.PitchAt( state.Bent ) + randomPitch;
		if ( loop.Blend )
			Blend( state, index, loop, chosenPitch, randomPitch );
		else
			Switch( state, index, loop, chosenPitch, randomPitch, dt );

		// Each voice's pitch and gain follow the unbent scale.
		var gain = LoopSoundPart.Amplitude( track.Gain + loop.GainAt( scale ) ) * state.Fade;
		var pitch = loop.PitchAt( scale );
		foreach ( var voice in state.Voices )
		{
			var range = loop.Ranges[voice.Range];
			var blend = loop.Blend ? range.BlendAmplitude( chosenPitch ) : 1;
			voice.Amplitude = gain * blend * voice.Mix;
			voice.Rate = range.RateAt( pitch + voice.RandomPitch );
		}
	}

	// Every range whose bend bounds hold the pitch plays; the nearest range plays alone when none does.
	static void Blend( TrackState state, int track, LoopSoundPart loop, float pitch, float randomPitch )
	{
		var any = false;
		for ( var r = 0; r < loop.Ranges.Count; r++ )
			any |= loop.Ranges[r].HasSamples && loop.Ranges[r].Bends( pitch );
		var fallback = any ? -1 : loop.ChooseRange( pitch, state.Range );

		for ( var r = 0; r < loop.Ranges.Count; r++ )
		{
			var plays = r == fallback || (loop.Ranges[r].HasSamples && loop.Ranges[r].Bends( pitch ));
			var voice = state.Voices.Find( v => v.Range == r );
			if ( plays && voice is null )
				state.Voices.Add( new LoopVoice { Track = track, Range = r, RandomPitch = randomPitch, Mix = 1, MixTarget = 1 } );
			else if ( !plays && voice is not null )
				state.Voices.Remove( voice );
		}
		state.Range = fallback >= 0 ? fallback : loop.ChooseRange( pitch, state.Range );
	}

	// One range at a time; a new range crossfades in while the old one fades out.
	static void Switch( TrackState state, int track, LoopSoundPart loop, float pitch, float randomPitch, float dt )
	{
		var range = loop.ChooseRange( pitch, state.Range );
		if ( range >= 0 && range != state.Range )
		{
			var first = state.Range < 0;
			foreach ( var old in state.Voices )
				old.MixTarget = 0;
			state.Voices.Add( new LoopVoice { Track = track, Range = range, RandomPitch = randomPitch, Mix = first ? 1 : 0, MixTarget = 1 } );
			state.Range = range;
		}

		var step = dt / CrossfadeSeconds;
		for ( var i = state.Voices.Count - 1; i >= 0; i-- )
		{
			var voice = state.Voices[i];
			voice.Mix = voice.MixTarget > voice.Mix ? MathF.Min( voice.MixTarget, voice.Mix + step ) : MathF.Max( voice.MixTarget, voice.Mix - step );
			if ( voice.MixTarget <= 0 && voice.Mix <= 0 )
				state.Voices.RemoveAt( i );
		}
	}

	void UpdateDetails( float dt )
	{
		for ( var d = 0; d < _detailTimers.Length; d++ )
		{
			_detailTimers[d] -= dt;
			if ( _detailTimers[d] > 0 )
				continue;

			var detail = Definition.Details[d];
			_detailTimers[d] += Period( detail );
			if ( _detailTimers[d] <= 0 )
				_detailTimers[d] = Period( detail );
			_cues.Add( new LoopCue( LoopCueKind.Detail, d, -1, 1, 1,
				Between( detail.YawMin, detail.YawMax ), Between( detail.PitchMin, detail.PitchMax ), Between( detail.DistanceMin, detail.DistanceMax ) ) );
		}
	}

	// Start to start, at least a tick so a zero period can't spin.
	float Period( LoopDetailDefinition detail ) => MathF.Max( 1 / 30f, Between( detail.PeriodMin, MathF.Max( detail.PeriodMin, detail.PeriodMax ) ) );

	float Between( float min, float max ) => min + (max - min) * _random();
}
