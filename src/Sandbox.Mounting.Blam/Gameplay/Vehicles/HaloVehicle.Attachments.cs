using System;
using Halo;
using Halo.Combat;
using Halo.Data;
using Halo.Vehicles;
using HaloShared;

namespace HaloWeapons;

// The vehicle's looping sounds (the engine) and contrails, driven by its functions, from halo1sbox's Vehicle.Attachments; lights and other effects are ObjectAttachments.
// A looping sound plays while its function is active, the function's value scaling its gain and pitch.
// A contrail lays points at its marker while its function is active; once stopped, the trail lives out its points.
public sealed partial class HaloVehicle {
	sealed class TagFile {
		public PrefabData AttachmentsPrefab { get; set; }
	}

	sealed class PrefabData {
		public List<ChildData> Children { get; set; } = new();
	}

	sealed class ChildData {
		public string Name { get; set; }
		public string Kind { get; set; }
		public string Tag { get; set; }
		public string ModelAttachment { get; set; }
		public string PrimaryScale { get; set; }
		public List<string> Sounds { get; set; } = new();
	}

	// A looping sound tag (lsnd) as the mount exports it.
	sealed class LoopingSoundFile {
		public List<TrackData> Tracks { get; set; } = new();
	}

	sealed class TrackData {
		public string[] Flags { get; set; } = Array.Empty<string>();
		public float Gain { get; set; } = 1;
		public float FadeInDuration { get; set; }
		public float FadeOutDuration { get; set; }
		public string Start { get; set; }
		public string Loop { get; set; }
		public string End { get; set; }
	}

	// A sound tag's scale modifiers.
	sealed class SoundFile {
		public float GainModifierAtZero { get; set; } = 1;
		public float GainModifierAtOne { get; set; } = 1;
		public float PitchModifierAtZero { get; set; } = 1;
		public float PitchModifierAtOne { get; set; } = 1;
		public float MaximumBendPerSecond { get; set; }
		public List<PitchRangeData> PitchRanges { get; set; }
	}

	sealed class PitchRangeData {
		public float NaturalPitch { get; set; } = 1;
		public float[] BendBounds { get; set; }
		public int ActualPermutationCount { get; set; } = 1;
	}

	// One pitch range of a multi-range loop, with its own mount sound (<loop>__pitch<n>.sound).
	sealed class PitchRange {
		public string Event;
		public float Lower;
		public float Upper;
		public bool HasSamples;
	}

	// One pitch range's sound for a track, crossfading as the pitch moves between ranges.
	sealed class RangeVoice {
		public int Range;
		public SoundHandle Handle;
		public float BaseVolume;
		public float BasePitch;
		public float Fade;
		public float Target;
	}

	sealed class LoopingTrack {
		public string Event;
		public TrackData Data;
		public SoundFile Loop;
		public SoundHandle Handle;
		public float BaseVolume;
		public float BasePitch;
		public float Pitch = -1;
		public float Fade;
		public bool Stopping;

		// Set when the loop has several pitch ranges and the mount has a sound for each.
		public List<PitchRange> Ranges;
		public List<RangeVoice> Voices;
		public int Range = -1;
		public bool Started;
		public float LoopAt;
	}

	sealed class LoopingSound {
		public string Tag;
		public int Function;
		public List<LoopingTrack> Tracks = new();
		public bool Playing;
	}

	sealed class VehicleContrail {
		public string Tag;
		public string Attachment;
		public int Function;
		public Contrail Contrail;
	}

	readonly List<LoopingSound> _loopingSounds = new();
	readonly List<VehicleContrail> _contrails = new();

	// Start and end sounds still playing, kept so they follow the vehicle.
	readonly List<SoundHandle> _trackSounds = new();

	static readonly Dictionary<string, SoundEvent> SoundEvents = new();

	static int FunctionIndex( string scale ) => scale is { Length: 1 } && scale[0] is >= 'a' and <= 'd' ? scale[0] - 'a' : -1;

	void BuildObjectAttachments( VehicleDefinition def ) {
		_loopingSounds.Clear();
		foreach ( var c in _contrails ) Release( c );
		_contrails.Clear();

		var file = HaloDataStore.Tag<TagFile>( def.Path );
		foreach ( var child in file?.AttachmentsPrefab?.Children ?? new() ) {
			if ( child.Kind == "looping_sound" ) {
				var lsnd = HaloDataStore.Tag<LoopingSoundFile>( child.Tag );
				var sound = new LoopingSound { Tag = child.Tag, Function = FunctionIndex( child.PrimaryScale ) };
				foreach ( var path in child.Sounds ?? new() ) {
					// The track index from "...ghost__track0.sound".
					var at = path.LastIndexOf( "__track" );
					var index = at >= 0 && int.TryParse( System.IO.Path.GetFileNameWithoutExtension( path[(at + 7)..] ), out var i ) ? i : -1;
					var data = lsnd?.Tracks.ElementAtOrDefault( index );
					var loopFile = data?.Loop is { } loop ? HaloDataStore.Tag<SoundFile>( loop ) : null;
					var track = new LoopingTrack { Event = path, Data = data, Loop = loopFile, Ranges = PitchRanges( data?.Loop, loopFile ) };
					sound.Tracks.Add( track );
					HaloSounds.Get( data?.Start );
					HaloSounds.Get( data?.End );
					if ( track.Ranges is not null )
						foreach ( var range in track.Ranges ) RequestEvent( range.Event );
					else
						RequestEvent( path );
				}
				_loopingSounds.Add( sound );
			}
			else if ( child.Kind == "contrail" ) {
				_contrails.Add( new VehicleContrail { Tag = child.Tag, Attachment = child.ModelAttachment, Function = FunctionIndex( child.PrimaryScale ) } );
			}
		}

		if ( _contrails.Count > 0 && _renderer.IsValid() ) _renderer.CreateAttachments = true;
	}

	// Null unless the loop has several ranges and the mount has a sound for each; then the track sound plays.
	static List<PitchRange> PitchRanges( string loopTag, SoundFile loop ) {
		if ( string.IsNullOrEmpty( loopTag ) || loop?.PitchRanges is not { Count: > 1 } ranges ) return null;
		var stem = HaloEffects.WithoutExtension( loopTag.Replace( '\\', '/' ) );
		var list = new List<PitchRange>();
		for ( var i = 0; i < ranges.Count; i++ ) {
			var path = $"mount://haloce/{stem}__pitch{i}.sound";
			if ( !HaloResources.MountHas( path ) ) return null;
			var bounds = ranges[i].BendBounds;
			list.Add( new PitchRange {
				Event = path,
				Lower = bounds is { Length: >= 1 } ? bounds[0] : 0,
				Upper = bounds is { Length: >= 2 } ? bounds[1] : float.MaxValue,
				HasSamples = ranges[i].ActualPermutationCount > 0,
			} );
		}
		return list;
	}

	// Keeps the current range while the pitch is inside its bend bounds.
	// Otherwise picks the first range holding the pitch, or the nearest by ratio.
	static int FindRange( List<PitchRange> ranges, float pitch, int current ) {
		if ( current >= 0 && current < ranges.Count && ranges[current].HasSamples && ranges[current].Lower <= pitch && pitch <= ranges[current].Upper )
			return current;

		var result = -1;
		var closest = float.MaxValue;
		for ( var i = 0; i < ranges.Count; i++ ) {
			var range = ranges[i];
			if ( !range.HasSamples ) continue;
			if ( range.Lower <= pitch && pitch <= range.Upper ) return i;
			var ratio = range.Upper < pitch ? pitch / MathF.Max( range.Upper, 0.0001f ) : range.Lower / MathF.Max( pitch, 0.0001f );
			if ( ratio < closest ) {
				closest = ratio;
				result = i;
			}
		}
		return result;
	}

	// How long Halo's sound manager crossfades a loop from one pitch range to the next.
	const float PitchRangeFadeTime = 0.5f;

	static SoundEvent RequestEvent( string path ) {
		// Joining a game resets the resource library, so a destroyed cached event loads again.
		if ( SoundEvents.TryGetValue( path, out var e ) && (e is null || e.IsValid) ) return e;
		SoundEvents[path] = null;
		_ = LoadEvent( path );
		return null;
	}

	static async System.Threading.Tasks.Task LoadEvent( string path ) {
		try {
			SoundEvents[path] = await ResourceLibrary.LoadAsync<SoundEvent>( path );
		}
		catch ( Exception e ) {
			Log.Warning( $"Couldn't load {path}: {e.Message}" );
		}
	}

	// Whether the local player rides this vehicle: its sounds are then heard as at the vehicle, not faded over the follow camera's 5 world units.
	bool _heardFromInside;

	void UpdateObjectAttachments( VehicleDefinition def ) {
		var position = WorldPosition;
		_heardFromInside = SeatOf( PlayerController.FindLocalPlayer()?.Controller ) is not null;
		for ( var i = _trackSounds.Count - 1; i >= 0; i-- ) {
			var handle = _trackSounds[i];
			if ( handle is null || !handle.IsValid || handle.Finished ) _trackSounds.RemoveAt( i );
			else Follow( handle, position );
		}

		foreach ( var sound in _loopingSounds ) {
			var active = sound.Function < 0 || (sound.Function < _functions.FunctionCount && _functions.Active[sound.Function]);
			var scale = sound.Function < 0 ? 1 : sound.Function < _functions.FunctionCount ? _functions.Outputs[sound.Function] : 0;
			UpdateLoopingSound( sound, active, Math.Clamp( scale, 0, 1 ), position );
		}

		foreach ( var c in _contrails )
			UpdateContrail( c );
	}

	void UpdateLoopingSound( LoopingSound sound, bool active, float scale, Vector3 position ) {
		var dt = Time.Delta;
		if ( active && !sound.Playing ) {
			sound.Playing = true;
			foreach ( var track in sound.Tracks ) track.Stopping = false;
		}
		else if ( !active && sound.Playing ) {
			sound.Playing = false;
			foreach ( var track in sound.Tracks ) {
				if ( track.Handle is null && !track.Started ) continue;
				// Play the end sound, and fade the loop out if flagged.
				if ( !string.IsNullOrEmpty( track.Data?.End ) )
					PlayTrackSound( track, track.Data.End, scale, position );
				track.Stopping = true;
				if ( !(track.Data?.Flags?.Contains( "fade out at stop" ) ?? false) || track.Data.FadeOutDuration <= 0 )
					StopTrack( track );
			}
		}

		foreach ( var track in sound.Tracks ) {
			if ( track.Ranges is not null ) {
				UpdateRangedTrack( track, sound.Playing, scale, position, dt );
				continue;
			}

			if ( sound.Playing && (track.Handle is null || !track.Handle.IsValid || track.Handle.Finished) && !track.Stopping ) {
				var e = RequestEvent( track.Event );
				if ( e is null ) continue;
				track.Handle = Sound.Play( e, position );
				if ( track.Handle is null ) continue;
				track.BaseVolume = track.Handle.Volume;
				track.BasePitch = track.Handle.Pitch;
				track.Pitch = -1;
				var fadeIn = (track.Data?.Flags?.Contains( "fade in at start" ) ?? false) && track.Data.FadeInDuration > 0;
				track.Fade = fadeIn ? 0 : 1;
			}

			var handle = track.Handle;
			if ( handle is null ) continue;
			if ( !handle.IsValid ) {
				track.Handle = null;
				continue;
			}

			if ( track.Stopping ) {
				var duration = track.Data?.FadeOutDuration ?? 0;
				track.Fade = duration > 0 ? track.Fade - dt / duration : 0;
				if ( track.Fade <= 0 ) {
					handle.Stop( 0 );
					track.Handle = null;
					track.Stopping = false;
					continue;
				}
			}
			else if ( track.Fade < 1 ) {
				var duration = track.Data?.FadeInDuration ?? 0;
				track.Fade = duration > 0 ? MathF.Min( 1, track.Fade + dt / duration ) : 1;
			}

			var gain = ScalePitchAndGain( track, scale, dt );
			Follow( handle, position );
			handle.Volume = track.BaseVolume * gain * track.Fade;
			handle.Pitch = track.BasePitch * track.Pitch;
		}
	}

	// Gain and pitch go from the tag's "at zero" to "at one" modifiers by the scale.
	// Pitch bends at most the tag's maximum bend per tick. Updates the track's pitch and returns the gain.
	static float ScalePitchAndGain( LoopingTrack track, float scale, float dt ) {
		var loop = track.Loop;
		var gain = loop is null ? 1 : (loop.GainModifierAtOne - loop.GainModifierAtZero) * scale + loop.GainModifierAtZero;
		var desired = loop is null ? 1 : (loop.PitchModifierAtOne - loop.PitchModifierAtZero) * scale + loop.PitchModifierAtZero;
		if ( track.Pitch < 0 ) track.Pitch = desired;
		var bend = loop?.MaximumBendPerSecond ?? 0;
		if ( bend > 1 && desired != track.Pitch ) {
			var ticks = MathF.Max( dt * HaloUnits.TicksPerSecond, 0 );
			var limit = MathF.Pow( bend, ticks );
			track.Pitch = desired > track.Pitch ? MathF.Min( desired, track.Pitch * limit ) : MathF.Max( desired, track.Pitch / limit );
		}
		else {
			track.Pitch = desired;
		}
		return gain;
	}

	// A track with several pitch ranges, like the Warthog engine's four, looping the current range's sound.
	// When the pitch leaves a range, the next range's sound crossfades in over half a second, as in Halo.
	void UpdateRangedTrack( LoopingTrack track, bool playing, float scale, Vector3 position, float dt ) {
		track.Voices ??= new();
		if ( playing && !track.Started && !track.Stopping ) {
			track.Started = true;
			track.Range = -1;
			track.Pitch = -1;
			var fadeIn = (track.Data?.Flags?.Contains( "fade in at start" ) ?? false) && track.Data.FadeInDuration > 0;
			track.Fade = fadeIn ? 0 : 1;
			track.LoopAt = Time.Now;
			if ( !string.IsNullOrEmpty( track.Data?.Start ) ) {
				PlayTrackSound( track, track.Data.Start, scale, position );
				// A fade-in track fades its loop in over the start sound; otherwise the loop waits for it to end.
				if ( !fadeIn )
					track.LoopAt = Time.Now + HaloSounds.LongestPermutationMilliseconds( track.Data.Start ) / 1000f;
			}
		}
		if ( !track.Started ) return;

		if ( track.Stopping ) {
			var duration = track.Data?.FadeOutDuration ?? 0;
			track.Fade = duration > 0 ? track.Fade - dt / duration : 0;
			if ( track.Fade <= 0 ) {
				StopTrack( track );
				return;
			}
		}
		else if ( track.Fade < 1 ) {
			var duration = track.Data?.FadeInDuration ?? 0;
			track.Fade = duration > 0 ? MathF.Min( 1, track.Fade + dt / duration ) : 1;
		}

		var gain = ScalePitchAndGain( track, scale, dt );
		// The mount bakes the track's gain into the track sound but not into the pitch range sounds.
		var trackGain = track.Data?.Gain ?? 1;

		if ( Time.Now >= track.LoopAt ) {
			var range = FindRange( track.Ranges, track.Pitch, track.Range );
			if ( range >= 0 && range != track.Range && RequestEvent( track.Ranges[range].Event ) is { } e ) {
				var handle = Sound.Play( e, position );
				if ( handle is not null ) {
					foreach ( var old in track.Voices ) old.Target = 0;
					track.Voices.Add( new RangeVoice { Range = range, Handle = handle, BaseVolume = handle.Volume, BasePitch = handle.Pitch, Fade = track.Range < 0 ? 1 : 0, Target = 1 } );
					track.Range = range;
				}
			}
		}

		for ( var i = track.Voices.Count - 1; i >= 0; i-- ) {
			var voice = track.Voices[i];
			voice.Fade = voice.Target > voice.Fade ? MathF.Min( 1, voice.Fade + dt / PitchRangeFadeTime ) : MathF.Max( voice.Target, voice.Fade - dt / PitchRangeFadeTime );
			if ( voice.Handle is null || !voice.Handle.IsValid || (voice.Target == 0 && voice.Fade <= 0) ) {
				voice.Handle?.Stop( 0 );
				track.Voices.RemoveAt( i );
				continue;
			}
			Follow( voice.Handle, position );
			voice.Handle.Volume = voice.BaseVolume * trackGain * gain * track.Fade * voice.Fade;
			voice.Handle.Pitch = voice.BasePitch * track.Pitch;
		}
	}

	// A start or end sound at the track's gain, following the vehicle.
	void PlayTrackSound( LoopingTrack track, string soundTag, float scale, Vector3 position ) {
		var handle = HaloSounds.Play( soundTag, position, volume: track.Data?.Gain ?? 1, source: GameObject.Id, scale: scale );
		if ( handle is null ) return;
		Follow( handle, position );
		_trackSounds.Add( handle );
	}

	void Follow( SoundHandle handle, Vector3 position ) {
		handle.Position = position;
		handle.DistanceAttenuation = !_heardFromInside;
	}

	static void StopTrack( LoopingTrack track ) {
		track.Handle?.Stop( 0 );
		track.Handle = null;
		if ( track.Voices is not null ) {
			foreach ( var voice in track.Voices ) voice.Handle?.Stop( 0 );
			track.Voices.Clear();
		}
		track.Range = -1;
		track.Started = false;
		track.Stopping = false;
	}

	void UpdateContrail( VehicleContrail c ) {
		var active = c.Function < 0 || (c.Function < _functions.FunctionCount && _functions.Active[c.Function]);
		var marker = _renderer.IsValid() && !string.IsNullOrEmpty( c.Attachment ) ? _renderer.GetAttachmentObject( c.Attachment ) : null;
		if ( marker is null || !marker.IsValid() ) active = false;

		if ( !active ) {
			Release( c );
			return;
		}

		var transform = marker.WorldTransform;
		if ( c.Contrail is null ) {
			var definition = ContrailDefinitions.Get( c.Tag, null );
			c.Contrail = ContrailSystem.Get( Scene )?.Create( definition, transform.Position, transform.Rotation, SimVelocity );
			return;
		}
		c.Contrail.Advance( Time.Delta, transform.Position, transform.Rotation, SimVelocity );
	}

	// Orphans the contrail: it stops laying points and the laid ones live out.
	void Release( VehicleContrail c ) {
		if ( c.Contrail is null ) return;
		c.Contrail.OwnerCollision( true, 0, c.Contrail.NewestPoint, Rotation.Identity, Vector3.Zero );
		c.Contrail = null;
	}

	// For a removed vehicle.
	void StopObjectSounds() {
		foreach ( var sound in _loopingSounds ) {
			sound.Playing = false;
			foreach ( var track in sound.Tracks )
				StopTrack( track );
		}
		foreach ( var c in _contrails ) Release( c );
		foreach ( var handle in _trackSounds ) handle?.Stop( 0 );
		_trackSounds.Clear();
	}

	protected override void OnDestroy() => StopObjectSounds();

	protected override void OnDisabled() => StopObjectSounds();
}
