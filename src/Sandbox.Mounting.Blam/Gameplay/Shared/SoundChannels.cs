using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Sandbox;

namespace HaloShared;

// A Halo sound class's limits on copies of one sound, in all and per object.
// PreemptionMilliseconds is how long a copy must play before a new one may take its place.
public readonly record struct SoundClassLimits( int MaximumPerDefinition, int MaximumPerObject, int PreemptionMilliseconds, bool Speech );

// A sound playing on one of SoundChannels' channels.
public interface IChannelSound {
	// Still holding its channel: not finished or stopped.
	bool IsPlaying { get; }

	// Squared distance to the listener in world units, 0 for a sound without a position; only CE's stealing rule reads it.
	float DistanceSquared => 0;

	void Stop();
}

// Which copy a sound over its class's limit takes the channel of.
public enum SoundStealing {
	// Halo CE: the first like channel past its preemption time and no farther away; a looping track only one more than a squared world unit farther, as MCC does.
	Nearest,

	// Halo 2: the oldest like copy past its preemption time, and a copy on the same object started in the same millisecond is refused.
	Oldest,
}

// Halo's limit on copies of one sound, per object and per definition, by each game's stealing rule.
// Over the object's limit it steals from that object's copies, over the definition's from any; with none to steal, the new sound doesn't play.
// Speech replaces its source's last line; channel numbers match Halo's so "first" picks the same channel.
public sealed class SoundChannels( SoundStealing stealing ) {
	// Each scene has its own channels, so the sounds a stopped scene played last don't keep it alive.
	readonly ConditionalWeakTable<Scene, SoundChannelBank> _byScene = new();
	readonly SoundChannelBank _sceneless = new( stealing );

	SoundChannelBank Current => Game.ActiveScene is { } scene ? _byScene.GetValue( scene, _ => new SoundChannelBank( stealing ) ) : _sceneless;

	// Channels holding a sound.
	public int Count => Current.Count;

	// The channel a new sound plays on, or -1 if it doesn't play; a sound it takes the channel of is stopped.
	// Call Assign with the channel once the sound has started.
	// Null limits play it on a free channel; source is compared with Equals.
	public int Admit( string definition, SoundClassLimits? limits, object source, double now ) => Current.Admit( definition, limits, source, 0, false, now );

	// distanceSquared and loopTrack only matter to SoundStealing.Nearest.
	public int Admit( string definition, SoundClassLimits? limits, object source, float distanceSquared, bool loopTrack, double now ) =>
		Current.Admit( definition, limits, source, distanceSquared, loopTrack, now );

	// Records the sound started on a channel Admit gave.
	public void Assign( int channel, string definition, SoundClassLimits? limits, object source, double now, IChannelSound sound ) =>
		Current.Assign( channel, definition, limits, source, now, sound );

	// The line an object is saying, or null.
	public IChannelSound SpeechOf( object source ) => Current.SpeechOf( source );

	public void Clear() => Current.Clear();
}

// One scene's channels.
sealed class SoundChannelBank( SoundStealing stealing ) {
	sealed class Channel {
		public string Definition;
		public object Source;
		public bool Speech;
		public double StartTime;
		public IChannelSound Sound;
	}

	readonly List<Channel> _channels = new();
	readonly List<int> _like = new();
	readonly List<int> _likeSource = new();

	public int Count {
		get {
			Release();
			var count = 0;
			foreach ( var c in _channels )
				if ( c is not null ) count++;
			return count;
		}
	}

	public int Admit( string definition, SoundClassLimits? limits, object source, float distanceSquared, bool loopTrack, double now ) {
		Release();
		if ( limits is not { } c ) return FreeChannel();

		if ( c.Speech ) {
			if ( source is null ) return FreeChannel();
			for ( var i = 0; i < _channels.Count; i++ ) {
				var other = _channels[i];
				if ( other is not null && other.Speech && Equals( other.Source, source ) ) {
					Take( i );
					return i;
				}
			}
			return FreeChannel();
		}

		_like.Clear();
		_likeSource.Clear();
		for ( var i = 0; i < _channels.Count; i++ ) {
			var other = _channels[i];
			if ( other is null || other.Definition != definition ) continue;
			_like.Add( i );
			if ( source is null || !Equals( other.Source, source ) ) continue;
			if ( stealing == SoundStealing.Oldest && (now - other.StartTime) * 1000.0 < 1 ) return -1;
			_likeSource.Add( i );
		}

		if ( _likeSource.Count >= c.MaximumPerObject )
			return Steal( _likeSource, c, distanceSquared, loopTrack, now );
		if ( _like.Count >= c.MaximumPerDefinition )
			return Steal( _like, c, distanceSquared, loopTrack, now );
		return FreeChannel();
	}

	public void Assign( int channel, string definition, SoundClassLimits? limits, object source, double now, IChannelSound sound ) {
		if ( channel < 0 || sound is null ) return;
		while ( _channels.Count <= channel ) _channels.Add( null );
		_channels[channel] = new Channel {
			Definition = definition,
			Source = source,
			Speech = limits?.Speech ?? false,
			StartTime = now,
			Sound = sound,
		};
	}

	public IChannelSound SpeechOf( object source ) {
		if ( source is null ) return null;
		foreach ( var c in _channels )
			if ( c is not null && c.Speech && c.Sound.IsPlaying && Equals( c.Source, source ) ) return c.Sound;
		return null;
	}

	public void Clear() => _channels.Clear();

	int Steal( List<int> channels, SoundClassLimits limits, float distanceSquared, bool loopTrack, double now ) =>
		stealing == SoundStealing.Oldest ? StealOldest( channels, limits, now ) : StealNearest( channels, limits, distanceSquared, loopTrack, now );

	// The first of the channels past the class's preemption time and no farther away.
	int StealNearest( List<int> channels, SoundClassLimits limits, float distanceSquared, bool loopTrack, double now ) {
		foreach ( var i in channels ) {
			var other = _channels[i];
			if ( (now - other.StartTime) * 1000.0 < limits.PreemptionMilliseconds ) continue;

			var otherDistanceSquared = other.Sound.DistanceSquared;
			var takes = loopTrack ? otherDistanceSquared - distanceSquared > 1f : distanceSquared - otherDistanceSquared < 1f;
			if ( !takes ) continue;

			Take( i );
			return i;
		}
		return -1;
	}

	// The oldest of the channels that has played past the class's preemption time.
	int StealOldest( List<int> channels, SoundClassLimits limits, double now ) {
		var oldest = -1;
		foreach ( var i in channels ) {
			var other = _channels[i];
			if ( (now - other.StartTime) * 1000.0 < limits.PreemptionMilliseconds ) continue;
			if ( oldest < 0 || other.StartTime < _channels[oldest].StartTime ) oldest = i;
		}
		if ( oldest >= 0 ) Take( oldest );
		return oldest;
	}

	void Take( int channel ) {
		var other = _channels[channel];
		_channels[channel] = null;
		other?.Sound.Stop();
	}

	int FreeChannel() {
		var index = _channels.IndexOf( null );
		if ( index >= 0 ) return index;
		_channels.Add( null );
		return _channels.Count - 1;
	}

	// Frees the channels of sounds that have finished.
	void Release() {
		for ( var i = 0; i < _channels.Count; i++ ) {
			if ( _channels[i] is { } c && !c.Sound.IsPlaying )
				_channels[i] = null;
		}
		while ( _channels.Count > 0 && _channels[^1] is null )
			_channels.RemoveAt( _channels.Count - 1 );
	}
}
