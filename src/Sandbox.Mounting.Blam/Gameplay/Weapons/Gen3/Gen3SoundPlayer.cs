using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Blam.Gen3;
using Halo2.Data;
using HaloShared;
using Sandbox.Mounting.Blam;
using Sandbox.Mounting.Blam.Gen3;

namespace HaloWeapons;

// Halo 3 runtime sound playback: enforces sncl channel copy limits, non-repeating permutations
// with skip fractions, 4-point dont_play silence gating (silencing *_lod_far distant echoes at
// point-blank range), unspatialized 2D first-person playback, scale 0..1 gain/pitch modulation
// with Halo 3 combat-class makeup gain; looping sounds play through LoopingSoundPlayer.
internal static class Gen3SoundPlayer
{
	internal static readonly SoundEvents Events = new();
	static readonly SoundChannels Channels = new( SoundStealing.Oldest );

	static float Decibels( float db ) => MathF.Pow( 10f, db / 20f );

	static float Amplitude( float db ) => MathF.Pow( 10f, Math.Clamp( db, -64f, 0f ) / 20f );

	static float ClassGainAt( Gen3Sounds.SoundMeta meta, float scale )
	{
		var at0 = (meta.ClassInfo?.GainMin ?? 0) + meta.Scale.GainMin;
		var at1 = (meta.ClassInfo?.GainMax ?? 0) + meta.Scale.GainMax;
		var amp = Amplitude( at0 ) + (Amplitude( at1 ) - Amplitude( at0 )) * Math.Clamp( scale, 0f, 1f );
		return amp > 0 ? Math.Clamp( 20f * MathF.Log10( amp ), -64f, 0f ) : -64f;
	}

	static float BaseGainDb( Gen3Sounds.SoundMeta meta, float scale ) =>
		MathF.Min( 0f, meta.Playback.GainBase + MathF.Min( 0f, meta.Playback.GainVariance ) + ClassGainAt( meta, scale ) );

	static SoundClassLimits? LimitsOf( Gen3Sounds.SoundMeta meta )
	{
		if ( meta?.ClassInfo is not { } c || (c.MaxPerTag <= 0 && c.MaxPerObject <= 0) ) return null;
		return new SoundClassLimits( Math.Max( 1, c.MaxPerTag ), Math.Max( 1, c.MaxPerObject ), Math.Max( 0, c.PreemptionMs ), c.Multilingual );
	}

	static bool ComputeScale( Gen3Game game, Gen3Sounds.SoundMeta meta, float scale, bool applyMakeup, out float volumeScale, out float pitchScale )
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
		var makeup = applyMakeup ? game.SoundMakeupDecibels( meta.SoundClass ) : 0f;
		var targetDb = MathF.Min( 0f, gainS + makeup );
		volumeScale = Decibels( targetDb - gain0 );

		var pitchDelta = meta.Scale.PitchAt( scale ) - meta.Scale.PitchAt( 0f );
		if ( MathF.Abs( pitchDelta ) > 0.01f )
			pitchScale = MathF.Pow( 2f, pitchDelta / 1200f );
		return true;
	}

	// A sound's channel key: its tag, within its game.
	static string ChannelKey( string game, string key ) => $"{game}:{key}";

	public static float MaximumDistance( string game, string tagPath ) =>
		Gen3Mount.Find( game )?.Sounds.GetMeta( tagPath )?.MaximumDistance ?? 0f;

	// Plays a Gen3 game's snd! tag (either "sound/..." or "sound\...\x.snd!").
	// dualPan: -1 for dual-wield left hand, +1 for dual-wield right hand, 0 for single-wield centered.
	public static SoundHandle Play( string game, string tagPath, Vector3 position, bool firstPerson = false, object source = null,
		float scale = 1f, float volume = 1f, int dualPan = 0, GameObject follow = null, SoundDistances? overrideDistances = null, bool applyMakeup = true )
	{
		if ( Application.IsHeadless || string.IsNullOrEmpty( tagPath ) ) return null;
		var key = Gen3Sounds.NormalizeTagKey( tagPath );
		if ( string.IsNullOrEmpty( key ) || Gen3Mount.Find( game ) is not { } mount ) return null;

		var meta = mount.Sounds.GetMeta( key );
		if ( meta is not null )
		{
			SoundDistances? mergedDistances = null;
			var dontPlay = meta.DontPlayDistance;
			if ( overrideDistances is { } ov && ov.Overrides( meta.Distances ) )
			{
				var merged = meta.Distances.Merge( ov ).Clamped();
				mergedDistances = merged;
				dontPlay = merged.DontPlay;
			}

			// Halo 3's 4-point distance envelope: completely silent inside dont_play_distance.
			// Silences *_lod_far distant echoes (weapon_fire_lod / projectile_detonation_lod) on point-blank shots.
			if ( dontPlay > 0 )
			{
				if ( firstPerson ) return null;
				if ( SoundEvents.ListenerDistanceSquared( position ) < dontPlay * dontPlay )
					return null;
			}
			if ( !ComputeScale( mount.Game, meta, scale, applyMakeup, out var scaleVol, out var scalePitch ) ) return null;
			volume *= scaleVol;
			var local = firstPerson && !meta.AlwaysSpatialize;
			var eventPath = mount.SoundPath( key );
			return Begin( eventPath, ChannelKey( game, key ), meta, position, volume, scalePitch, local, dualPan, source, follow, mergedDistances );
		}

		// Fallback if tag wasn't in metadata map (e.g. direct path).
		var fallbackPath = tagPath.StartsWith( "mount://", StringComparison.OrdinalIgnoreCase )
			? tagPath : mount.SoundPath( key );
		return Begin( fallbackPath, ChannelKey( game, key ), null, position, volume, 1f, firstPerson, dualPan, source, follow, null );
	}

	static SoundHandle Begin( string eventPath, string definition, Gen3Sounds.SoundMeta meta, Vector3 position,
		float volume, float pitch, bool local, int dualPan, object source, GameObject follow, SoundDistances? mergedDistances )
	{
		if ( Events.TryLoaded( eventPath, out var e ) )
			return Start( e, definition, meta, position, volume, pitch, local, dualPan, source, follow, mergedDistances );

		_ = PlayWhenLoaded( eventPath, definition, meta, position, volume, pitch, local, dualPan, source, follow, mergedDistances );
		return null;
	}

	static async Task PlayWhenLoaded( string eventPath, string definition, Gen3Sounds.SoundMeta meta, Vector3 position,
		float volume, float pitch, bool local, int dualPan, object source, GameObject follow, SoundDistances? mergedDistances )
	{
		if ( await Events.LoadedInTime( eventPath ) is { } e )
			Start( e, definition, meta, follow.IsValid() ? follow.WorldPosition : position, volume, pitch, local, dualPan, source, follow, mergedDistances );
	}

	static SoundHandle Start( SoundEvent e, string definition, Gen3Sounds.SoundMeta meta, Vector3 position,
		float volume, float pitch, bool local, int dualPan, object source, GameObject follow, SoundDistances? mergedDistances )
	{
		if ( Application.IsHeadless || e is null ) return null;
		var limits = LimitsOf( meta );
		var channel = Channels.Admit( definition, limits, source, RealTime.Now );
		if ( channel < 0 ) return null;

		var file = Events.NextPermutation( e, meta?.PermutationSkips, static s => s );
		var handle = SoundEvents.PlayPermutation( e, file, 0f );
		if ( handle is null ) return null;

		Channels.Assign( channel, definition, limits, source, RealTime.Now, new HandleSound( handle, local ) );
		ConfigureHandle( handle, meta, position, volume, pitch, local, dualPan, follow, mergedDistances );
		return handle;
	}

	static void ConfigureHandle( SoundHandle handle, Gen3Sounds.SoundMeta meta, Vector3 position, float volume, float pitch, bool local, int dualPan, GameObject follow, SoundDistances? mergedDistances )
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
			if ( mergedDistances is { Maximum: > 0f } d )
			{
				handle.DistanceAttenuation = true;
				handle.Distance = d.Maximum * MccMount.WorldScale;
				handle.Falloff = SoundEventLoader.BuildFalloff( d, meta?.ReachFalloff ?? false );
				handle.FalloffMode = SoundFalloffMode.Curve;
			}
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

	// The Gen3 rules LoopingSoundPlayer plays a game's looping sounds by: per-game combat makeup, the class's channel limits, details as one-shots; no doppler.
	sealed class LoopingGame( string game ) : ILoopingSoundGame
	{
		static readonly System.Collections.Concurrent.ConcurrentDictionary<string, LoopingGame> Games = new();
		readonly Gen3Game _game = Gen3Game.For( game ) ?? Gen3Game.Halo3;

		public static LoopingGame For( string game ) => Games.GetOrAdd( game, g => new LoopingGame( g ) );

		public SoundEvents Events => Gen3SoundPlayer.Events;

		public float MakeupDecibels( int soundClass ) => _game.SoundMakeupDecibels( soundClass );

		public float DopplerFactor( int soundClass ) => 0;

		public bool Admit( string loopTag, object source, IChannelSound sound )
		{
			var key = Gen3Sounds.NormalizeTagKey( loopTag );
			var limits = LimitsOf( Gen3Mount.Find( game )?.Sounds.GetMeta( key ) );
			var channelKey = ChannelKey( game, key );
			var channel = Channels.Admit( channelKey, limits, source, RealTime.Now );
			if ( channel < 0 ) return false;
			Channels.Assign( channel, channelKey, limits, source, RealTime.Now, sound );
			return true;
		}

		public void PlayDetail( string soundTag, Vector3 position, float scale, object source, float volume = 1f, SoundDistances? overrideDistances = null, bool applyMakeup = true ) =>
			Play( game, soundTag, position, source: source, scale: scale, volume: volume, overrideDistances: overrideDistances, applyMakeup: applyMakeup );
	}

	// A Gen3 looping sound (lsnd) its owner moves and scales until it stops it.
	internal sealed class ActiveLoop( LoopingSoundPlayer player )
	{
		public bool IsActive => player.Active;

		public void Update( Vector3 position, float scale = 1f )
		{
			if ( !player.Active ) return;
			player.Position = position;
			player.Scale = scale;
		}

		public void Stop( Vector3 position, bool playEnd = true )
		{
			player.Position = position;
			player.Release( fade: true, playEnd );
		}
	}

	// A looping sound as LoopingSoundPlayer plays it, or null for a tag the mount doesn't play.
	internal static LoopingSoundPlayer CreateLoop( string game, string lsndTag, object source, bool firstPerson = false, int dualPan = 0, GameObject follow = null,
		bool applyMakeup = true, SoundDistances? overrideDistances = null, Scene scene = null )
	{
		if ( Application.IsHeadless || Gen3Mount.Find( game )?.Sounds.GetPlayable( lsndTag ) is not { } asset ) return null;
		return new LoopingSoundPlayer( LoopingGame.For( game ), asset, source, scene )
		{
			Local = firstPerson,
			DualPan = dualPan,
			Follow = follow,
			ApplyMakeup = applyMakeup,
			OverrideDistances = overrideDistances,
		};
	}

	// Starts a Gen3 lsnd looping sound at scale 1.
	public static ActiveLoop StartLoop( string game, string lsndTag, Vector3 position, bool firstPerson = false, object source = null,
		int dualPan = 0, GameObject follow = null )
	{
		if ( CreateLoop( game, lsndTag, source, firstPerson, dualPan, follow ) is not { } player ) return null;
		player.Position = follow.IsValid() ? follow.WorldPosition : position;
		player.Scale = 1;
		player.Active = true;
		return new ActiveLoop( player );
	}

	// Preloads a weapon's sounds (FP animation cues, firing effects, zoom/pickup/dryfire, lsnd attachments) off-thread.
	public static void PreloadWeapon( string game, Gen3CombatData data, string weaponTag )
	{
		if ( Application.IsHeadless || data is null || string.IsNullOrEmpty( weaponTag ) || Gen3Mount.Find( game ) is not { } mount ) return;
		var tag = data.Weapon( weaponTag );
		if ( tag is null ) return;

		var events = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		void AddTag( string path )
		{
			if ( string.IsNullOrEmpty( path ) ) return;
			var key = Gen3Sounds.NormalizeTagKey( path );
			if ( path.EndsWith( ".lsnd", StringComparison.OrdinalIgnoreCase ) )
			{
				if ( mount.Sounds.GetPlayable( key ) is { } asset )
				{
					foreach ( var list in asset.Loops.Concat( asset.Starts ).Concat( asset.Ends ) )
						events.UnionWith( list.Where( x => x is not null ) );
				}
				return;
			}
			if ( path.EndsWith( ".effe", StringComparison.OrdinalIgnoreCase ) )
			{
				var token = Gen3ParticleLibrary.Token( game, key );
				if ( mount.Particles.Get( token, firstPerson: true ) is { } def )
				{
					foreach ( var ev in def.Events )
						foreach ( var s in ev.Sounds )
							events.Add( s.Event );
					if ( !string.IsNullOrEmpty( def.LoopingSound ) ) AddTag( def.LoopingSound + ".lsnd" );
				}
				return;
			}
			if ( mount.Sounds.GetMeta( key ) is not null )
				events.Add( mount.SoundPath( key ) );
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
		foreach ( var soundPath in mount.FirstPerson?.AllSoundPaths( weaponTag ) ?? [] )
			AddTag( soundPath );

		foreach ( var ev in events )
			if ( !Events.TryLoaded( ev, out _ ) ) Events.Request( ev );
	}
}
