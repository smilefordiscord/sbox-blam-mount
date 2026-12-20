using Blam;
using Blam.Gen3;
using Blam.Gen3.TagData;
using Blam.Gen3.Tags;
using GlobalsTag = Blam.Gen3.Tags.GlobalsTag;
using Halo2.Combat;
using Halo2.Data;
using HaloShared;
using Sandbox.Mounting.Blam.Gen3;
using System.Text.Json;

namespace HaloWeapons;

public sealed class Halo3Game : IHaloGame {
	public static string Ident => "halo3";
	public static bool LocalObjectsStayBehind => true;
	public static bool CameraShakeEasesBetweenTicks => true;
	public static float FadeFunction( string function, float value ) => HaloFunctions.Fade( function, value );
}

// Local player's Halo 3 camera shake and directional impulse, stepped at 30 Hz and eased between ticks.
public sealed class Gen3CameraShake : CameraShaker<Halo3Game> {
	Gen3CameraShake() { }
}

// Gen3 damage_response_definition (drdf) and Reach camera_shake (csdt) camera impulse and shake.
// Camera impulse/shake fade enums use Halo's TransitionFunction order ("very early" at index 4 = t^4), matching HaloFunctions.Fade.
sealed class Gen3DamageResponse : ICameraShakeTag {
	static readonly string[] Transitions = TagLayouts.Options.TransitionFunction;
	static readonly string[] Waves = ["one", "zero", "cosine", "cosine variable period", "diagonal wave", "diagonal wave variable period", "slide", "slide variable period", "noise", "jitter", "wander", "spark"];

	public float CameraShakingDuration { get; init; }
	public float CameraShakingWobblePeriod { get; init; }
	public string CameraShakingFalloffFunction { get; init; }
	public string CameraShakingWobbleFunction { get; init; }
	public float CameraShakingWobbleWeight { get; init; }
	public float CameraShakingRandomTranslation { get; init; }
	public float CameraShakingRandomRotation { get; init; }
	public float TemporaryCameraImpulseDuration { get; init; }
	public string TemporaryCameraImpulseFadeFunction { get; init; }
	public float TemporaryCameraImpulseRotation { get; init; }
	public float TemporaryCameraImpulsePushback { get; init; }
	public float[] TemporaryCameraImpulseJitter { get; init; }

	public static Gen3DamageResponse Read( TagEntry tag ) {
		if ( DamageResponseCamera.Read( tag ) is not { } c ) return null;

		const float RadToDeg = 180f / MathF.PI;
		static string Pick( string[] names, int index ) => (uint)index < (uint)names.Length ? names[index] : names[0];

		if ( c.ImpulseDuration <= 0 && c.ShakeDuration <= 0 ) return null;

		return new Gen3DamageResponse {
			TemporaryCameraImpulseDuration = c.ImpulseDuration,
			TemporaryCameraImpulseFadeFunction = Pick( Transitions, c.ImpulseFadeFunction ),
			TemporaryCameraImpulseRotation = c.ImpulseRotation * RadToDeg,
			TemporaryCameraImpulsePushback = c.ImpulsePushback,
			TemporaryCameraImpulseJitter = [c.ImpulseJitter.X, c.ImpulseJitter.Y],
			CameraShakingDuration = c.ShakeDuration,
			CameraShakingFalloffFunction = Pick( Transitions, c.ShakeFalloffFunction ),
			CameraShakingRandomTranslation = c.ShakeRandomTranslation,
			CameraShakingRandomRotation = c.ShakeRandomRotation * RadToDeg,
			CameraShakingWobbleFunction = Pick( Waves, c.ShakeWobbleFunction ),
			CameraShakingWobblePeriod = c.ShakeWobblePeriod,
			CameraShakingWobbleWeight = c.ShakeWobbleWeight,
		};
	}
}

// Per mount, so identical paths on the Halo 2 and Halo 3 mounts never share a tag or an animation.
// Keep the multiplayer tags in game.json order and deserialize only the documents actually used.
sealed class Gen3CombatData( FirstPersonViews views, string ident ) : ICombatData {
	static readonly HashSet<TagClass> Classes = [new( "weap" ), new( "proj" ), new( "jpt!" ), new( "drdf" ), new( "csdt" ), new( "foot" ), new( "effe" ), new( "ligh" )];
	public readonly record struct WeaponAttachmentDef( string Tag, string Kind, string Marker, string PrimaryScale, string SecondaryScale );

	readonly Dictionary<string, TagEntry> _tags = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<string, object> _parsed = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<string, string> _parents = new();
	readonly Dictionary<string, WeaponAttachmentDef[]> _attachments = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<string, Blam.Gen3.Tags.ObjectFunctionSet> _functions = new( StringComparer.OrdinalIgnoreCase );
	public PlayerDamage Spartan { get; private set; }
	public PlayerInformationTag Player { get; private set; }
	public ReachArmorAbilityCatalog ReachAbilities { get; private set; }
	public string[] GrenadeThrowingEffects { get; private set; } = [];
	public float GrenadeVelocity { get; private set; } = 10;
	public Blam.Gen3.Tags.WeaponHudData Hud { get; } = new();
	public bool Halo2CancelsAndBuffering => false;
	// matg lists one grenade per type (four in Halo 3 and ODST); the combat state holds at most four.
	public int GrenadeTypes => GrenadeThrowingEffects.Length is > 0 and <= 4 and var types ? types : 4;
	public readonly MountPrefabs Effects = new( () => Gen3Mount.Find( ident ), ident, waitsForMount: true );

	// The mount ident of the game the data comes from.
	public string Game => ident;

	public void Collect( CacheFile cache ) {
		Hud.Collect( cache );
		foreach ( var tag in cache.Tags ) {
			if ( tag.Address == 0 || string.IsNullOrEmpty( tag.Path ) || !Classes.Contains( tag.Class ) ) continue;
			_tags.TryAdd( $"{tag.Path.Replace( '\\', '/' )}.{tag.Class}", tag );
		}
		if ( Spartan is null ) {
			Spartan = PlayerDamage.Read( cache );
			if ( PlayerRepresentation.SpartanUnit( cache ) is { Address: not 0 } unit )
				GrenadeVelocity = unit.Data.F32( cache.Layouts.Biped.Offset( "grenade velocity" ) );
		}
		if ( Player is null && cache.Globals is { Address: not 0 } ) {
			// Run speed, first-person idle timer, binoculars zoom and sounds.
			static string RefPath( TagEntry t ) => t is { Address: not 0, Path.Length: > 0 } ? $"{t.Path.Replace( '\\', '/' )}.{t.Class}" : null;
			if ( GlobalsTag.PlayerInformation( cache ) is { } pi ) {
				Player = new PlayerInformationTag {
					RunForward = pi.RunForward is > 0 and var rf ? rf : 2.25f,
					FirstPersonIdleTime = [pi.FirstPersonIdleTime.X, pi.FirstPersonIdleTime.Y],
					FirstPersonSkipFraction = pi.FirstPersonSkipFraction,
					BinocularsZoomCount = pi.BinocularsZoomCount,
					BinocularsZoomRange = [pi.BinocularsZoomRange.X, pi.BinocularsZoomRange.Y],
					BinocularsZoomInSound = RefPath( pi.BinocularsZoomInSound ),
					BinocularsZoomOutSound = RefPath( pi.BinocularsZoomOutSound ),
				};
			}
			var grenades = GlobalsTag.GrenadeThrowingEffects( cache );
			if ( grenades.Count > 0 )
				GrenadeThrowingEffects = grenades.Select( RefPath ).ToArray();
		}
		if ( _parents.Count == 0 )
			foreach ( var material in GlobalsTag.Materials( cache ) )
				if ( material.Name is { Length: > 0 } name ) _parents.TryAdd( name, material.Parent );
		if ( ReachAbilities is null && cache.Game.Ident == Gen3Game.HaloReach.Ident )
			ReachAbilities = ReachArmorAbilityReader.Read( cache );
	}

	public WeaponAttachmentDef[] WeaponAttachments( string path ) {
		if ( string.IsNullOrEmpty( path ) ) return [];
		if ( _attachments.TryGetValue( path, out var cached ) ) return cached;
		if ( !_tags.TryGetValue( path, out var tag ) ) return _attachments[path] = [];
		var list = new List<WeaponAttachmentDef>();
		foreach ( var a in ObjectAttachment.Read( tag ) ) {
			var target = a.Type;
			if ( target is not { Address: not 0, Path.Length: > 0 } ) continue;
			var kind = target.Class.ToString();
			if ( kind is not ("lsnd" or "effe" or "ligh") ) continue;
			list.Add( new WeaponAttachmentDef( $"{target.Path.Replace( '\\', '/' )}.{kind}", kind, a.Marker, a.PrimaryScale, a.SecondaryScale ) );
		}
		return _attachments[path] = list.ToArray();
	}

	public Blam.Gen3.Tags.ObjectFunctionSet WeaponFunctions( string path ) {
		if ( string.IsNullOrEmpty( path ) ) return null;
		if ( _functions.TryGetValue( path, out var cached ) ) return cached;
		return _functions[path] = _tags.TryGetValue( path, out var tag ) ? new Blam.Gen3.Tags.ObjectFunctionSet( tag ) : null;
	}

	public Blam.Gen3.Tags.LightTag Light( string path ) {
		if ( string.IsNullOrEmpty( path ) ) return null;
		if ( _parsed.TryGetValue( path, out var cached ) ) return cached as Blam.Gen3.Tags.LightTag;
		var light = _tags.TryGetValue( path, out var tag ) && Blam.Gen3.Tags.LightTag.IsLight( tag )
			? new Blam.Gen3.Tags.LightTag( tag ) : null;
		_parsed[path] = light;
		return light;
	}

	T Read<T>( string path ) where T : class {
		if ( string.IsNullOrEmpty( path ) ) return null;
		if ( _parsed.TryGetValue( path, out var value ) ) return value as T;
		if ( !_tags.TryGetValue( path, out var tag ) ) return null;
		T data = null;
		try {
			var json = typeof( T ) == typeof( MaterialEffectsTag )
				? TagJson.Write( w => new TagJsonWriter<TagEntry>( new CacheTagSource( tag.Cache ) ).WriteTag( w, tag, tag.Cache.Layouts.MaterialEffects ) )
				: TagExport.Tag( tag );
			data = JsonSerializer.Deserialize<T>( json );
			// Halo 3's jpt! calls the damage flags Flags and the radial flags EffectFlags.
			if ( data is DamageEffectTag damage ) {
				damage.DamageFlags = damage.Flags;
				damage.Flags = damage.EffectFlags;
			}
			if ( data is WeaponTag weapon ) Adapt( weapon, tag.Cache.Game );
		}
		catch ( Exception e ) {
			Log.Warning( $"Could not read Halo 3 combat tag {path}: {e.Message}" );
		}
		_parsed[path] = data;
		return data;
	}

	// Reach's melee block fills Halo 3's melee fields; a game without dual wielding or weapon binoculars drops those flags.
	static void Adapt( WeaponTag weapon, Gen3Game game ) {
		weapon.UseMeleeParameters();
		var flags = weapon.WeaponFlags ?? [];
		if ( !game.DualWielding ) flags = flags.Where( f => f is not ("can be dual wielded" or "can only be dual wielded") ).ToArray();
		if ( !game.WeaponBinoculars && !flags.Contains( "forces no binoculars" ) ) flags = [.. flags, "forces no binoculars"];
		weapon.WeaponFlags = flags;
	}

	// Halo 3 flags the projectiles that move on their firing tick and the needles that combine; Reach's game has no such flags, so its projectiles do both unless flagged otherwise.
	bool HasProjectileFlag( string flag ) => Gen3Game.For( ident )?.Layouts.Projectile.Field( "projectile flags" ).Options?.Contains( flag ) ?? true;
	public bool MovesOnFiringTick( WeaponProjectile p ) =>
		HasProjectileFlag( "travels instantaneously" ) ? p.Instant : !p.ProjectileFlags.Contains( "disable instantaneous first tick" );
	public bool SuperCombines( WeaponProjectile p ) => p.SuperDetonationProjectileCount > 0
		&& (!HasProjectileFlag( "has super combining explosion" ) || p.ProjectileFlags.Contains( "has super combining explosion" ));

	public WeaponTag Weapon( string path ) => Read<WeaponTag>( path );
	public WeaponProjectile Projectile( string path ) => Read<WeaponProjectile>( path );
	public DamageEffectTag Damage( string path ) => Read<DamageEffectTag>( path );

	// Resolves camera impulse & shake from either a drdf tag directly (weapon firing/melee/overheat responses)
	// or a jpt! tag (which references a drdf at +0x84 in Halo 3, falling back to inline jpt! fields).
	public ICameraShakeTag CameraResponse( string path ) {
		if ( string.IsNullOrEmpty( path ) ) return null;
		if ( path.EndsWith( ".drdf", StringComparison.OrdinalIgnoreCase ) || path.EndsWith( ".csdt", StringComparison.OrdinalIgnoreCase ) ) {
			if ( _parsed.TryGetValue( path, out var cached ) ) return cached as ICameraShakeTag;
			var drdf = _tags.TryGetValue( path, out var tag ) ? Gen3DamageResponse.Read( tag ) : null;
			_parsed[path] = drdf;
			return drdf;
		}
		if ( _tags.TryGetValue( path, out var jpt ) && jpt.Class.ToString() == "jpt!" ) {
			if ( jpt.Data.Reference( jpt.Cache.Layouts.DamageEffect.Offset( "damage response" ) ) is { Address: not 0, Path.Length: > 0 } drdfRef ) {
				var drdfPath = $"{drdfRef.Path.Replace( '\\', '/' )}.{drdfRef.Class}";
				if ( CameraResponse( drdfPath ) is { } response ) return response;
			}
		}
		return Damage( path );
	}
	public string ParentMaterial( string name ) => _parents.GetValueOrDefault( name );

	// Some projectile detonations spawn other projectiles. Read only the gameplay parts,
	// leaving the emitter and particle blocks to the mounted effect prefab.
	public readonly record struct ShotPart( Blam.Gen3.Tags.EffectPart Part, int Delay );
	public ShotPart[] ShotParts( string path ) {
		if ( string.IsNullOrEmpty( path ) || !_tags.TryGetValue( path, out var tag ) ) return [];
		if ( !_parsed.TryGetValue( path, out var parts ) )
			_parsed[path] = parts = Blam.Gen3.Tags.EffectTag.EnabledParts( tag )
				.Where( p => p.Part.Type?.Path is not null && p.Part.Type.Class.ToString() is "proj" or "jpt!" )
				.Select( p => new ShotPart( p.Part, HaloShared.WorldUnits.SecondsToTicks( p.Delay ) ) ).ToArray();
		return (ShotPart[])parts;
	}

	public AnimationTiming? FirstPerson( string weapon, string label, bool dual ) {
		if ( views.Timing( weapon, label, dual ) is { } timing ) return timing;
		// Without a graph the sim still needs a reload keyframe, or an empty gun can never refill.
		if ( !label.StartsWith( "reload_" ) ) return null;
		var mag = Weapon( weapon )?.Magazine( 0 );
		var frames = mag?.ReloadTime > 0 ? HaloShared.WorldUnits.SecondsToTicks( mag.ReloadTime ) : 60;
		return new( frames, frames, 0, 0 );
	}

	public AnimationTiming? ThirdPerson( WeaponTag weapon, string label ) => null;
	public AnimationTiming? WeaponModel( WeaponTag weapon, string label, bool dual ) => null;

	// Sound and particles can come from different levels in the material hierarchy.
	public (MaterialEffectPart Sound, MaterialEffectPart Effect) Impact( string foot, string material, int kind ) {
		var entry = Read<MaterialEffectsTag>( foot )?.Effects.ElementAtOrDefault( kind );
		if ( entry is null ) return default;
		MaterialEffectPart sound = null, effect = null;
		material ??= "default_material";
		for ( int i = 0; i < 32; i++ ) {
			sound ??= entry.Sounds.FirstOrDefault( x => x.MaterialName == material && x.Plays );
			effect ??= entry.Effects.FirstOrDefault( x => x.MaterialName == material && x.Plays );
			if ( sound is not null && effect is not null || material == "default_material" ) break;
			material = _parents.GetValueOrDefault( material ) is { Length: > 0 } parent ? parent : "default_material";
		}
		return (sound, effect);
	}
}
