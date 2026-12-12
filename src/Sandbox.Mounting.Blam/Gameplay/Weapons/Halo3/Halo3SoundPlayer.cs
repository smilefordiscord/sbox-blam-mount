using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Blam.Halo3;
using Halo2.Data;
using HaloShared;
using Sandbox.Mounting.Blam;
using Sandbox.Mounting.Blam.Halo3;

namespace HaloWeapons;

// Halo 3 runtime sound playback: enforces sncl channel copy limits, non-repeating permutations
// with skip fractions, 4-point dont_play silence gating (silencing *_lod_far distant echoes at
// point-blank range), unspatialized 2D first-person playback, scale 0..1 gain/pitch modulation
// with Halo 3 combat-class makeup gain, and looping tracks with fade-in/out and end ("out") tails.
internal static class Halo3SoundPlayer
{
	static readonly SoundEvents Events = new();
	static readonly SoundChannels Channels = new( SoundStealing.Oldest );

	// Halo 3's sncl authors combat classes (-12..-15 dB) ~10 dB lower than Halo 2 (-2 dB)
	// for Halo 3's Xbox 360 master compressor headroom; music/ambient/dialog sit at -3..-6 dB.
	const float CombatMakeupDb = 10f;

	static bool IsCombatClass( int soundClass ) =>
		soundClass is (>= 0 and <= 15) or (>= 20 and <= 26) or 37 or 50 or 51;

	static float Decibels( float db ) => MathF.Pow( 10f, db / 20f );

	static float Amplitude( float db ) => MathF.Pow( 10f, Math.Clamp( db, -64f, 0f ) / 20f );

	static float ClassGainAt( Halo3Sounds.SoundMeta meta, float scale )
	{
		var at0 = (meta.ClassInfo?.GainMin ?? 0) + meta.Scale.GainMin;
		var at1 = (meta.ClassInfo?.GainMax ?? 0) + meta.Scale.GainMax;
		var amp = Amplitude( at0 ) + (Amplitude( at1 ) - Amplitude( at0 )) * Math.Clamp( scale, 0f, 1f );
		return amp > 0 ? Math.Clamp( 20f * MathF.Log10( amp ), -64f, 0f ) : -64f;
	}

	static float BaseGainDb( Halo3Sounds.SoundMeta meta, float scale ) =>
		MathF.Min( 0f, meta.Playback.GainBase + MathF.Min( 0f, meta.Playback.GainVariance ) + ClassGainAt( meta, scale ) );

	static SoundClassLimits? LimitsOf( Halo3Sounds.SoundMeta meta )
	{
		if ( meta?.ClassInfo is not { } c || (c.MaxPerTag <= 0 && c.MaxPerObject <= 0) ) return null;
		return new SoundClassLimits( Math.Max( 1, c.MaxPerTag ), Math.Max( 1, c.MaxPerObject ), Math.Max( 0, c.PreemptionMs ), c.Multilingual );
	}

	static bool ComputeScale( Halo3Sounds.SoundMeta meta, float scale, out float volumeScale, out float pitchScale )
	{
		volumeScale = 1f;
		pitchScale = 1f;
		if ( meta is null ) return true;
		scale = Math.Clamp( scale, 0f, 1f );

		var skipMod = meta.Scale.SkipMin + (meta.Scale.SkipMax - meta.Scale.SkipMin) * scale;
		var skip = Math.Clamp( meta.Playback.SkipFraction * skipMod, 0f, 0.99f );
		if ( skip > 0 && Game.Random.Float( 0f, 1f ) < skip ) return false;

		var gain0 = BaseGainDb( meta, 0f );
		var gainS = BaseGainDb( meta, scale );
		var makeup = IsCombatClass( meta.SoundClass ) ? CombatMakeupDb : 0f;
		var targetDb = MathF.Min( 0f, gainS + makeup );
		volumeScale = Decibels( targetDb - gain0 );

		var pitchDelta = meta.Scale.PitchAt( scale ) - meta.Scale.PitchAt( 0f );
		if ( MathF.Abs( pitchDelta ) > 0.01f )
			pitchScale = MathF.Pow( 2f, pitchDelta / 1200f );
		return true;
	}

	public static float MaximumDistance( string tagPath ) =>
		Halo3Sounds.GetMeta( tagPath )?.MaximumDistance ?? 0f;

	// Plays a Halo 3 snd! tag (either "sound/..." or "sound\...\x.snd!").
	// dualPan: -1 for dual-wield left hand, +1 for dual-wield right hand, 0 for single-wield centered.
	public static SoundHandle Play( string tagPath, Vector3 position, bool firstPerson = false, object source = null,
		float scale = 1f, float volume = 1f, int dualPan = 0, GameObject follow = null )
	{
		if ( Application.IsHeadless || string.IsNullOrEmpty( tagPath ) ) return null;
		var key = Halo3Sounds.NormalizeTagKey( tagPath );
		if ( string.IsNullOrEmpty( key ) ) return null;

		var meta = Halo3Sounds.GetMeta( key );
		if ( meta is not null )
		{
			// Halo 3's 4-point distance envelope: completely silent inside dont_play_distance.
			// Silences *_lod_far distant echoes (weapon_fire_lod / projectile_detonation_lod) on point-blank shots.
			if ( meta.DontPlayDistance > 0 )
			{
				if ( firstPerson ) return null;
				if ( SoundEvents.ListenerDistanceSquared( position ) < meta.DontPlayDistance * meta.DontPlayDistance )
					return null;
			}
			if ( !ComputeScale( meta, scale, out var scaleVol, out var scalePitch ) ) return null;
			volume *= scaleVol;
			var local = firstPerson && !meta.AlwaysSpatialize;
			var eventPath = Halo3Sounds.EventPath( key );
			return Begin( eventPath, key, meta, position, volume, scalePitch, local, dualPan, source, follow );
		}

		// Fallback if tag wasn't in metadata map (e.g. direct path).
		var fallbackPath = tagPath.StartsWith( "mount://", StringComparison.OrdinalIgnoreCase )
			? tagPath : Halo3Sounds.EventPath( key );
		return Begin( fallbackPath, key, null, position, volume, 1f, firstPerson, dualPan, source, follow );
	}

	static SoundHandle Begin( string eventPath, string definition, Halo3Sounds.SoundMeta meta, Vector3 position,
		float volume, float pitch, bool local, int dualPan, object source, GameObject follow )
	{
		if ( Events.TryLoaded( eventPath, out var e ) )
			return Start( e, definition, meta, position, volume, pitch, local, dualPan, source, follow );

		_ = PlayWhenLoaded( eventPath, definition, meta, position, volume, pitch, local, dualPan, source, follow );
		return null;
	}

	static async Task PlayWhenLoaded( string eventPath, string definition, Halo3Sounds.SoundMeta meta, Vector3 position,
		float volume, float pitch, bool local, int dualPan, object source, GameObject follow )
	{
		if ( await Events.LoadedInTime( eventPath ) is { } e )
			Start( e, definition, meta, follow.IsValid() ? follow.WorldPosition : position, volume, pitch, local, dualPan, source, follow );
	}

	static SoundHandle Start( SoundEvent e, string definition, Halo3Sounds.SoundMeta meta, Vector3 position,
		float volume, float pitch, bool local, int dualPan, object source, GameObject follow )
	{
		if ( Application.IsHeadless || e is null ) return null;
		var limits = LimitsOf( meta );
		var channel = Channels.Admit( definition, limits, source, RealTime.Now );
		if ( channel < 0 ) return null;

		var file = Events.NextPermutation( e, meta?.PermutationSkips, static s => s );
		var handle = SoundEvents.PlayPermutation( e, file, 0f );
		if ( handle is null ) return null;

		Channels.Assign( channel, definition, limits, source, RealTime.Now, new HandleSound( handle, local ) );
		ConfigureHandle( handle, position, volume, pitch, local, dualPan, follow );
		return handle;
	}

	static void ConfigureHandle( SoundHandle handle, Vector3 position, float volume, float pitch, bool local, int dualPan, GameObject follow )
	{
		if ( local )
		{
			handle.ListenLocal = true;
			handle.DistanceAttenuation = false;
			handle.AirAbsorption = false;
			handle.OcclusionEnabled = false;
			if ( dualPan != 0 )
			{
				// Halo 3 first_person_impulse_sound_new_for_weapon pans dual-wield hands left/right.
				handle.SpacialBlend = 0.35f;
				handle.Position = new Vector3( 16f, -dualPan * 14f, 0f );
			}
			else
			{
				handle.SpacialBlend = 0f;
			}
		}
		else
		{
			handle.OcclusionEnabled = false;
			handle.Position = position;
			if ( follow.IsValid() )
			{
				handle.Parent = follow;
				handle.FollowParent = true;
			}
		}
		if ( volume != 1f ) handle.Volume *= volume;
		if ( pitch != 1f ) handle.Pitch *= pitch;
	}

	// Active handle for a Halo 3 looping sound (lsnd) with all tracks, fade-out and end ("out") tails.
	internal sealed class ActiveLoop
	{
		readonly string _tagPath;
		readonly Halo3Sounds.LoopTrackMeta[] _tracks;
		readonly SoundHandle[] _handles;
		readonly Halo3Sounds.SoundMeta[] _metas;
		readonly float[] _baseVolumes;
		readonly float[] _basePitches;
		readonly bool _local;
		readonly int _dualPan;
		readonly object _source;
		readonly GameObject _follow;
		bool _stopped;

		public bool IsActive => !_stopped && _handles.Any( h => h is not null && h.IsValid && !h.IsStopped && !h.Finished );

		internal ActiveLoop( string tagPath, Halo3Sounds.LoopTrackMeta[] tracks, bool local, int dualPan, object source, GameObject follow )
		{
			_tagPath = tagPath;
			_tracks = tracks;
			_handles = new SoundHandle[tracks.Length];
			_metas = new Halo3Sounds.SoundMeta[tracks.Length];
			_baseVolumes = new float[tracks.Length];
			_basePitches = new float[tracks.Length];
			_local = local;
			_dualPan = dualPan;
			_source = source;
			_follow = follow;
		}

		internal void SetHandle( int i, SoundHandle handle, Halo3Sounds.SoundMeta meta )
		{
			_handles[i] = handle;
			_metas[i] = meta;
			_baseVolumes[i] = handle?.Volume ?? 1f;
			_basePitches[i] = handle?.Pitch ?? 1f;
		}

		public void Update( Vector3 position, float scale = 1f )
		{
			if ( _stopped ) return;
			scale = Math.Clamp( scale, 0f, 1f );
			for ( var i = 0; i < _handles.Length; i++ )
			{
				var h = _handles[i];
				if ( h is null || !h.IsValid || h.IsStopped ) continue;
				if ( !_local && !_follow.IsValid() ) h.Position = position;
				var meta = _metas[i];
				if ( meta is not null )
				{
					var gainDelta = ClassGainAt( meta, scale ) - ClassGainAt( meta, 1f );
					h.Volume = MathF.Min( 1f, _baseVolumes[i] * Decibels( gainDelta ) );
					var pitchDelta = meta.Scale.PitchAt( scale ) - meta.Scale.PitchAt( 1f );
					h.Pitch = MathF.Abs( pitchDelta ) > 0.01f ? _basePitches[i] * MathF.Pow( 2f, pitchDelta / 1200f ) : _basePitches[i];
				}
			}
		}

		public void Stop( Vector3 position, bool playEnd = true )
		{
			if ( _stopped ) return;
			_stopped = true;
			for ( var i = 0; i < _tracks.Length; i++ )
			{
				var t = _tracks[i];
				var h = _handles[i];
				if ( h is not null && h.IsValid && !h.IsStopped )
				{
					var fadeOut = t.FadeOutAtStop && t.FadeOut > 0 ? t.FadeOut : 0.04f;
					h.Stop( fadeOut );
				}
				_handles[i] = null;

				if ( playEnd && !string.IsNullOrEmpty( t.EndEvent ) )
				{
					if ( t.DontPlayDistance > 0 && (_local || SoundEvents.ListenerDistanceSquared( position ) < t.DontPlayDistance * t.DontPlayDistance) )
						continue;
					var makeup = IsCombatClass( t.SoundClass ) ? Decibels( CombatMakeupDb ) : 1f;
					if ( Events.TryLoaded( t.EndEvent, out var endEv ) )
					{
						var file = Events.NextPermutation( endEv, (List<float>)null, static s => s );
						var endHandle = SoundEvents.PlayPermutation( endEv, file, 0f );
						if ( endHandle is not null )
						{
							ConfigureHandle( endHandle, _follow.IsValid() ? _follow.WorldPosition : position, makeup, 1f, _local && !t.AlwaysSpatialize, _dualPan, _follow );
							if ( endHandle.Volume > 1f ) endHandle.Volume = 1f;
						}
					}
					else
					{
						Events.Request( t.EndEvent );
					}
				}
			}
		}
	}

	// Starts a Halo 3 lsnd looping sound (if loaded; requests load otherwise so callers don't stack copies).
	public static ActiveLoop StartLoop( string lsndTag, Vector3 position, bool firstPerson = false, object source = null,
		int dualPan = 0, GameObject follow = null )
	{
		if ( Application.IsHeadless || string.IsNullOrEmpty( lsndTag ) ) return null;
		var key = Halo3Sounds.NormalizeTagKey( lsndTag );
		if ( Halo3Sounds.GetLoopMeta( key ) is not { Length: > 0 } tracks ) return null;

		var startedAny = false;
		var ready = true;
		foreach ( var t in tracks )
		{
			if ( t.DontPlayDistance > 0 && firstPerson ) continue;
			if ( !Events.TryLoaded( t.TrackEvent, out _ ) )
			{
				Events.Request( t.TrackEvent );
				ready = false;
			}
			if ( !string.IsNullOrEmpty( t.EndEvent ) && !Events.TryLoaded( t.EndEvent, out _ ) )
				Events.Request( t.EndEvent );
		}
		if ( !ready ) return null;

		var loop = new ActiveLoop( key, tracks, firstPerson, dualPan, source, follow );
		for ( var i = 0; i < tracks.Length; i++ )
		{
			var t = tracks[i];
			if ( t.DontPlayDistance > 0 )
			{
				if ( firstPerson ) continue;
				if ( SoundEvents.ListenerDistanceSquared( position ) < t.DontPlayDistance * t.DontPlayDistance )
					continue;
			}
			if ( !Events.TryLoaded( t.TrackEvent, out var ev ) ) continue;

			var loopMeta = Halo3Sounds.GetMeta( t.LoopTagPath );
			var limits = LimitsOf( loopMeta );
			var channel = Channels.Admit( t.LoopTagPath, limits, source, RealTime.Now );
			if ( channel < 0 ) continue;

			var fadeIn = t.FadeInAtStart && t.FadeIn > 0 ? t.FadeIn : 0f;
			var file = ev.Sounds?.FirstOrDefault();
			var handle = SoundEvents.PlayPermutation( ev, file, fadeIn );
			if ( handle is null ) continue;

			var local = firstPerson && !t.AlwaysSpatialize;
			var makeup = IsCombatClass( t.SoundClass ) ? Decibels( CombatMakeupDb ) : 1f;
			Channels.Assign( channel, t.LoopTagPath, limits, source, RealTime.Now, new HandleSound( handle, local ) );
			ConfigureHandle( handle, position, makeup, 1f, local, dualPan, follow );
			if ( handle.Volume > 1f ) handle.Volume = 1f;
			loop.SetHandle( i, handle, loopMeta );
			startedAny = true;
		}
		return startedAny ? loop : null;
	}

	// Preloads a weapon's sounds (FP animation cues, firing effects, zoom/pickup/dryfire, lsnd attachments) off-thread.
	public static void PreloadWeapon( Halo3CombatData data, string weaponTag )
	{
		if ( Application.IsHeadless || data is null || string.IsNullOrEmpty( weaponTag ) ) return;
		var tag = data.Weapon( weaponTag );
		if ( tag is null ) return;

		var events = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		void AddTag( string path )
		{
			if ( string.IsNullOrEmpty( path ) ) return;
			var key = Halo3Sounds.NormalizeTagKey( path );
			if ( path.EndsWith( ".lsnd", StringComparison.OrdinalIgnoreCase ) )
			{
				if ( Halo3Sounds.GetLoopMeta( key ) is { } tracks )
				{
					foreach ( var t in tracks )
					{
						events.Add( t.TrackEvent );
						if ( !string.IsNullOrEmpty( t.EndEvent ) ) events.Add( t.EndEvent );
					}
				}
				return;
			}
			if ( path.EndsWith( ".effe", StringComparison.OrdinalIgnoreCase ) )
			{
				var token = Halo3ParticleLibrary.Token( key );
				if ( Halo3ParticleLibrary.Get( token, firstPerson: true ) is { } def )
				{
					foreach ( var ev in def.Events )
						foreach ( var s in ev.Sounds )
							events.Add( s.Event );
					if ( !string.IsNullOrEmpty( def.LoopingSound ) ) AddTag( def.LoopingSound + ".lsnd" );
				}
				return;
			}
			if ( Halo3Sounds.GetMeta( key ) is not null )
				events.Add( Halo3Sounds.EventPath( key ) );
		}

		AddTag( tag.PickupSound );
		AddTag( tag.ZoomInSound );
		AddTag( tag.ZoomOutSound );
		AddTag( tag.Overheated );
		if ( data.Player is { } player )
		{
			AddTag( player.BinocularsZoomInSound );
			AddTag( player.BinocularsZoomOutSound );
		}
		foreach ( var barrel in tag.Barrels )
		{
			foreach ( var fe in barrel.FiringEffects )
			{
				AddTag( fe.FiringEffect );
				AddTag( fe.EmptyEffect );
			}
		}
		foreach ( var mag in tag.Magazines )
		{
			AddTag( mag.ReloadingEffect );
			AddTag( mag.ChamberingEffect );
		}
		foreach ( var att in data.WeaponAttachments( weaponTag ) )
			AddTag( att.Tag );
		foreach ( var soundPath in FirstPersonViews.AllSoundPaths( weaponTag ) )
			AddTag( soundPath );

		foreach ( var ev in events )
			if ( !Events.TryLoaded( ev, out _ ) ) Events.Request( ev );
	}
}
