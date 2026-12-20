using System;
using System.Threading.Tasks;
using Halo2.Data;
using HaloShared;

namespace Halo2.Combat;

// Loads, caches and plays the mount's sound events, which the mount builds on demand.
// A sound tag's event is the sound at scale 0; a looping sound's "<lsnd>__track<n>" and "__detail<n>" are at scale 1.
// Everything the game data refers to is preloaded when a match starts.
// A sound asked for while loading still plays if it's ready within a moment.
public static class HaloSounds {
	// The mount's sound events, loaded on demand.
	static readonly SoundEvents Events = new();

	// A looping sound tag plays its first track.
	static string PathOf( string soundTag ) {
		if ( string.IsNullOrEmpty( soundTag ) ) return null;
		if ( soundTag.EndsWith( ".lsnd" ) )
			return HaloResources.SoundPath( $"{HaloEffects.WithoutExtension( soundTag )}__track0" );
		return HaloResources.SoundPath( soundTag );
	}

	// Null unless it started right away: still loading, over Halo's copy limits, or skipped at this scale.
	// source is the object it plays from, for the per-object limit.
	// own marks the local player's unit, what it holds or what it rides, whose sounds of every class MCC plays unspatialized.
	// scale runs from 0 to 1; Halo 2 plays effect, animation and most other one shots at 1.
	public static SoundHandle Play( string soundTag, Vector3 position, float volume = 1, object source = null, bool own = false, float scale = 1 ) {
		var path = PathOf( soundTag );
		if ( path is null ) return null;
		var definition = DefinitionOf( soundTag );
		if ( RemasteredOnly( definition ) ) return null;
		var loop = soundTag.EndsWith( ".lsnd" );
		var gain = 1f;
		var pitch = 1f;
		if ( !loop && !ScaleOf( TagOf( definition ), scale, out gain, out pitch ) ) return null;
		var local = own && !Spatialized( definition );
		return Begin( path, definition, position, volume * gain, pitch, local, source, loop ? TrackFadeIn( soundTag ) : 0 );
	}

	// Unpositioned, for the local player only: HUD sounds and pickups.
	public static SoundHandle PlayLocal( string soundTag, float volume = 1, object source = null, float scale = 1 ) {
		var path = PathOf( soundTag );
		if ( path is null ) return null;
		var definition = DefinitionOf( soundTag );
		if ( RemasteredOnly( definition ) || !ScaleOf( TagOf( definition ), scale, out var gain, out var pitch ) ) return null;
		return Begin( path, definition, Vector3.Zero, volume * gain, pitch, true, source, 0 );
	}

	// An impulse sound still loading plays once loaded, if that's soon enough.
	// A looping track starts only once loaded, since callers retry and deferred starts would stack copies.
	static SoundHandle Begin( string path, string definition, Vector3 position, float volume, float pitch, bool local, object source, float fadeIn ) {
		if ( Events.TryLoaded( path, out var e ) )
			return Start( e, definition, position, volume, pitch, local, source, fadeIn );

		if ( fadeIn > 0 ) Events.Request( path );
		else _ = PlayWhenLoaded( path, definition, position, volume, pitch, local, source );
		return null;
	}

	static async Task PlayWhenLoaded( string path, string definition, Vector3 position, float volume, float pitch, bool local, object source ) {
		if ( await Events.LoadedInTime( path ) is { } e ) Start( e, definition, position, volume, pitch, local, source, 0 );
	}

	// The change from the mount's event, which is the sound at scale 0, to the scale asked for.
	// The pitch modifier adds cents and the gain modifier decibels to the class's gain bounds, which blend by amplitude.
	// The whole sound is skipped by its skip fraction times the scaled skip modifier.
	static bool ScaleOf( SoundTagFile tag, float scale, out float gain, out float pitch ) {
		gain = 1;
		pitch = 1;
		if ( tag is null ) return true;
		scale = Math.Clamp( scale, 0, 1 );

		var skip = tag.SkipFraction * Lerp( tag.SkipFractionModifier, scale, 1 );
		if ( skip > 0 && Game.Random.Float( 0, 1 ) < skip ) return false;

		gain = Decibels( tag.GainAt( scale ) - tag.GainAt( 0 ) );
		pitch = MathF.Pow( 2, (Lerp( tag.PitchModifier, scale, 0 ) - Lerp( tag.PitchModifier, 0, 0 )) / 1200 );
		return true;
	}

	static float Lerp( float[] bounds, float t, float fallback ) => bounds is { Length: > 1 } b ? b[0] + (b[1] - b[0]) * t : fallback;

	static float Decibels( float decibels ) => MathF.Pow( 10, decibels / 20 );

	// Halo's limits on copies of a sound

	// Every Halo sound playing, tracked on Halo's channels for its copy limits.
	static readonly SoundChannels Channels = new( SoundStealing.Oldest );

	// A canonical sound tag key: no extension, forward slashes, a looping sound as its first track's loop. Null if none.
	static string DefinitionOf( string soundTag ) {
		if ( string.IsNullOrEmpty( soundTag ) ) return null;
		if ( soundTag.EndsWith( ".lsnd" ) ) soundTag = LoopingSoundOf( HaloEffects.WithoutExtension( soundTag ) )?.Tracks?.FirstOrDefault()?.Loop;
		return HaloEffects.WithoutExtension( soundTag )?.ToLowerInvariant();
	}

	// An index into SoundClasses.Names, or -1 if the mount doesn't export the tag.
	static int ClassOf( string definition ) => TagOf( definition ) is { } tag ? SoundClasses.IndexOf( tag.Class ) : -1;

	static readonly Dictionary<string, SoundTagFile> Tags = new( StringComparer.OrdinalIgnoreCase );
	static readonly Dictionary<string, LoopingSoundFile> LoopingSounds = new( StringComparer.OrdinalIgnoreCase );
	static int _tagsGeneration;

	// The mount's tags/<path>.snd!.json, or null. Read once per tag.
	static SoundTagFile TagOf( string definition ) => definition is null ? null : ReadTag( Tags, $"tags/{definition}.snd!.json", definition );

	// The mount's tags/<path>.lsnd.json, or null.
	static LoopingSoundFile LoopingSoundOf( string stem ) => stem is null ? null : ReadTag( LoopingSounds, $"tags/{stem}.lsnd.json", stem );

	static T ReadTag<T>( Dictionary<string, T> cache, string path, string key ) where T : class {
		if ( _tagsGeneration != HaloDataStore.Generation ) {
			_tagsGeneration = HaloDataStore.Generation;
			Tags.Clear();
			LoopingSounds.Clear();
		}
		if ( cache.TryGetValue( key, out var cached ) ) return cached;

		var json = HaloDataStore.ReadMount( path );
		var tag = string.IsNullOrEmpty( json ) ? null : Json.Deserialize<T>( json );
		cache[key] = tag;
		return tag;
	}

	// Null, meaning no limits, if the mount doesn't export the tag's class.
	static SoundClassLimits? LimitsOf( string definition ) => SoundClasses.Get( ClassOf( definition ) );

	// MCC's classic audio never plays a sound only its remastered audio uses, which the mount leaves out.
	static bool RemasteredOnly( string definition ) => TagOf( definition )?.Flags?.Contains( "play only in remastered mode" ) ?? false;

	// MCC plays the local player's own sounds unspatialized, unless the sound is flagged "always spatialize".
	static bool Spatialized( string definition ) => TagOf( definition )?.Flags?.Contains( "always spatialize" ) ?? false;

	// A looping sound's first track fades in by its fade in duration if flagged "fade in at start".
	static float TrackFadeIn( string soundTag ) =>
		LoopingSoundOf( HaloEffects.WithoutExtension( soundTag ) )?.Tracks?.FirstOrDefault() is { } track && track.Flags.Contains( "fade in at start" ) ? track.FadeInDuration : 0;

	// In world units: the effective distance, the sound's own or its class's. 0 if the mount doesn't export the tag.
	public static float MaximumDistance( string soundTag ) => TagOf( DefinitionOf( soundTag ) )?.MaximumDistance ?? 0;

	// The fields of the mount's snd! document this reads. Gains are dB, pitches cents, distances world units.
	// Each modifier is [at scale 0, at scale 1].
	sealed class SoundTagFile {
		public string Class { get; set; }
		public string[] Flags { get; set; } = Array.Empty<string>();
		public float MaximumDistance { get; set; }
		public float SkipFraction { get; set; }
		public float GainBase { get; set; }
		public float GainVariance { get; set; }
		public float[] GainModifier { get; set; }
		public float[] PitchModifier { get; set; }
		public float[] SkipFractionModifier { get; set; }
		public float[] ClassGainBounds { get; set; }
		public List<SoundPitchRangeFile> PitchRanges { get; set; }

		// The quietest gain the sound plays at a scale, dB: the mount's event at scale 0 is this, up to its variance.
		public float GainAt( float scale ) {
			var at0 = (ClassGainBounds?.ElementAtOrDefault( 0 ) ?? 0) + (GainModifier?.ElementAtOrDefault( 0 ) ?? 0);
			var at1 = (ClassGainBounds?.ElementAtOrDefault( 1 ) ?? 0) + (GainModifier?.ElementAtOrDefault( 1 ) ?? 0);
			var amplitude = Decibels( at0 ) + (Decibels( at1 ) - Decibels( at0 )) * scale;
			var classGain = amplitude > 0 ? Math.Clamp( 20 * MathF.Log10( amplitude ), -64, 0 ) : -64;
			return MathF.Min( 0, GainBase + MathF.Min( 0, GainVariance ) + classGain );
		}
	}

	sealed class SoundPitchRangeFile {
		public List<SoundPermutationFile> Permutations { get; set; }
	}

	sealed class SoundPermutationFile {
		public float SkipFraction { get; set; }
	}

	sealed class LoopingSoundFile {
		public List<LoopingSoundTrack> Tracks { get; set; }
	}

	sealed class LoopingSoundTrack {
		public string[] Flags { get; set; } = Array.Empty<string>();
		public float FadeInDuration { get; set; }
		public string Loop { get; set; }
	}

	// Call before enabling a prefab, such as a projectile's. Removes the looping sound tracks Halo's copy limits wouldn't
	// play and takes channels for the rest. The mount makes a track's event at scale 1 already.
	// The local player's own sounds are played unspatialized instead.
	public static void LimitLoopingSounds( GameObject prefab, object source, bool own = false ) {
		foreach ( var sound in prefab.GetComponentsInChildren<SoundPointComponent>( true ) ) {
			if ( !sound.PlayOnStart || sound.SoundEvent is null ) continue;
			var definition = DefinitionOfTrack( sound.SoundEvent.ResourcePath );

			// The component's Force2d parks the sound at a fixed world spot, so play it listener-local instead.
			if ( own && !Spatialized( definition ) ) {
				Start( sound.SoundEvent, definition, sound.WorldPosition, 1, 1, true, source, 0 );
				sound.Destroy();
				continue;
			}
			var limits = LimitsOf( definition );
			var channel = Channels.Admit( definition, limits, source, RealTime.Now );
			if ( channel < 0 ) {
				sound.Destroy();
				continue;
			}
			Channels.Assign( channel, definition, limits, source, RealTime.Now, new ComponentSound( sound ) );
		}
	}

	// A looping sound's track event, "mount://halo2/sound/sfx/x__track0.sound", maps to the sound tag it plays.
	static string DefinitionOfTrack( string resourcePath ) {
		var definition = SoundEvents.DefinitionOfEvent( resourcePath );
		if ( Suffixed( definition, "__track", out var stem, out var track ) )
			return DefinitionOf( LoopingSoundOf( stem )?.Tracks?.ElementAtOrDefault( track )?.Loop );
		return definition;
	}

	// "<stem><marker><n>" split into the stem and n.
	static bool Suffixed( string definition, string marker, out string stem, out int index ) {
		stem = null;
		index = -1;
		var mark = definition?.LastIndexOf( marker ) ?? -1;
		if ( mark < 0 || !int.TryParse( definition[(mark + marker.Length)..], out index ) ) return false;
		stem = definition[..mark];
		return true;
	}

	static SoundHandle Start( SoundEvent e, string definition, Vector3 position, float volume, float pitch, bool local, object source, float fadeIn ) {
		if ( Application.IsHeadless ) return null;
		var limits = LimitsOf( definition );
		var channel = Channels.Admit( definition, limits, source, RealTime.Now );
		if ( channel < 0 ) return null;

		var file = Events.NextPermutation( e, TagOf( definition )?.PitchRanges is { Count: 1 } ranges ? ranges[0].Permutations : null, p => p.SkipFraction );
		var handle = SoundEvents.PlayPermutation( e, file, fadeIn );
		if ( handle is null ) return null;
		if ( !local ) handle.Position = position;
		Channels.Assign( channel, definition, limits, source, RealTime.Now, new HandleSound( handle ) );

		// Halo 2 gives an unspatialized sound, mono or stereo, the level of one positioned in front of the listener.
		// s&box still measures a listener-local sound's distance from the origin, so it gets none.
		if ( local ) {
			handle.ListenLocal = true;
			handle.SpacialBlend = 0;
			handle.DistanceAttenuation = false;
			handle.AirAbsorption = false;
		}
		if ( volume != 1 ) handle.Volume *= volume;
		if ( pitch != 1 ) handle.Pitch *= pitch;
		return handle;
	}

	// The Halo 2 rules LoopingSoundPlayer plays looping sounds by: classic gains as they are, doppler (Halo 2's per-frame pitch code applies the class's doppler factor, 1 for every vehicle class), the class's channel limits, details as one-shots.
	sealed class LoopingGame : ILoopingSoundGame {
		public static readonly LoopingGame Instance = new();

		public SoundEvents Events => HaloSounds.Events;

		public float MakeupDecibels( int soundClass ) => 0;

		public float DopplerFactor( int soundClass ) => 1;

		public bool Admit( string loopTag, object source, IChannelSound sound ) {
			var definition = DefinitionOf( loopTag?.Replace( '\\', '/' ) );
			var limits = LimitsOf( definition );
			var channel = Channels.Admit( definition, limits, source, RealTime.Now );
			if ( channel < 0 ) return false;
			Channels.Assign( channel, definition, limits, source, RealTime.Now, sound );
			return true;
		}

		public void PlayDetail( string soundTag, Vector3 position, float scale, object source, float volume = 1f, global::Blam.Gen3.SoundDistances? overrideDistances = null, bool applyMakeup = true ) =>
			Play( $"{soundTag.Replace( '\\', '/' )}.snd!", position, volume: volume, source: source, scale: scale );
	}

	// A looping sound as LoopingSoundPlayer plays it, or null for a tag the mount doesn't play.
	internal static LoopingSoundPlayer CreateLoop( string lsndTag, object source ) {
		if ( Application.IsHeadless || string.IsNullOrEmpty( lsndTag ) ) return null;
		var key = HaloEffects.WithoutExtension( lsndTag ).Replace( '/', '\\' );
		if ( global::Sandbox.Mounting.Blam.MccMount.Find<global::Sandbox.Mounting.Blam.Halo2.Halo2Mount>( "halo2" )?.Sounds?.GetPlayable( key ) is not { } asset ) return null;
		return new LoopingSoundPlayer( LoopingGame.Instance, asset, source );
	}

	// Starts loading a weapon's sounds (first person animations, melee impacts, pickup/zoom) so its first swing and hit don't miss the late-start window.
	public static void PreloadWeapon( string weaponPath ) {
		var game = HaloDataStore.Game;
		if ( game is null || string.IsNullOrEmpty( weaponPath ) || game.Weapon( weaponPath ) is not { } w ) return;

		var tags = new HashSet<string>();
		tags.Add( w.PickupSound );
		tags.Add( w.ZoomInSound );
		tags.Add( w.ZoomOutSound );
		if ( w.MeleeOnly && game.MaterialEffectsEntry( w.MaterialEffects, MaterialEffectsTag.MeleeImpact ) is { } melee ) {
			foreach ( var s in melee.Sounds ) {
				tags.Add( s.Tag );
				tags.Add( s.SecondaryTag );
			}
		}
		else {
			tags.Add( game.DamageEffect( w.FirstHitMeleeDamage ?? w.PlayerMeleeDamage )?.Sound );
			tags.Add( game.DamageEffect( w.LungeMeleeDamage )?.Sound );
		}
		foreach ( var s in FirstPersonGraph.For( weaponPath )?.Sounds ?? Enumerable.Empty<string>() )
			tags.Add( s );

		foreach ( var path in tags.Where( x => !RemasteredOnly( DefinitionOf( x ) ) ).Select( PathOf ).Where( x => x is not null ).Distinct() )
			if ( !Events.TryLoaded( path, out _ ) ) Events.Request( path );
	}

	// Loads every sound the game data uses.
	public static async Task PreloadAll() {
		var game = HaloDataStore.Game;
		if ( game is null ) return;

		var tags = new HashSet<string>();
		foreach ( var list in game.Footsteps?.Effects.SelectMany( x => x.Sounds.Values ) ?? Enumerable.Empty<List<string>>() )
			foreach ( var s in list.Where( x => x is not null ) )
				tags.Add( s );
		foreach ( var s in game.UnitHudSounds )
			tags.Add( s.Sound );
		tags.Add( game.Globals?.Player?.BinocularsZoomInSound );
		tags.Add( game.Globals?.Player?.BinocularsZoomOutSound );
		foreach ( var (path, w) in game.Weapons ) {
			tags.Add( w.PickupSound );
			tags.Add( w.ZoomInSound );
			tags.Add( w.ZoomOutSound );
			if ( w.MeleeOnly && game.MaterialEffectsEntry( w.MaterialEffects, MaterialEffectsTag.MeleeImpact ) is { } melee ) {
				foreach ( var s in melee.Sounds ) {
					tags.Add( s.Tag );
					tags.Add( s.SecondaryTag );
				}
			}
			// First person animation sounds: readies, reloads, melees.
			foreach ( var s in FirstPersonGraph.For( path )?.Sounds ?? Enumerable.Empty<string>() )
				tags.Add( s );
		}
		foreach ( var e in game.Equipment.Values )
			tags.Add( e.PickupSound );
		foreach ( var p in game.Projectiles.Values ) {
			tags.Add( p.FlybySound );
			tags.Add( p.DetonationSound );
		}
		// Damage effect sounds, such as melee impacts, and each material's melee hit and impact sweetener sounds.
		foreach ( var d in game.DamageEffects.Values )
			tags.Add( d.Sound );
		foreach ( var m in game.Globals?.Materials ?? new() ) {
			tags.Add( m?.SoundSweetenerMelee );
			tags.Add( m?.SoundSweetenerSmall );
		}
		// Effects' sound parts, such as firing sounds.
		foreach ( var part in game.Effects.Values.SelectMany( x => x.Parts ).Where( x => x.Tag?.EndsWith( ".snd!" ) ?? false ) )
			tags.Add( part.Tag );

		await Events.LoadAll( tags.Where( x => !RemasteredOnly( DefinitionOf( x ) ) ).Select( PathOf ).Where( x => x is not null ).Distinct().ToList() );
	}
}
