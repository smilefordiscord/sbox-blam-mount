using Blam;
using Blam.Halo3;
using Blam.Halo3.TagData;
using Halo2.Combat;
using Halo2.Data;
using HaloShared;
using Sandbox.Mounting.Blam.Halo3;
using System.Text.Json;

namespace HaloWeapons;

public sealed class Halo3Game : IHaloGame {
	public static string Ident => "halo3";
	public static bool LocalObjectsStayBehind => true;
	public static bool CameraShakeEasesBetweenTicks => true;
	public static float FadeFunction( string function, float value ) => HaloFunctions.Fade( function, value );
}

// Local player's Halo 3 camera shake and directional impulse, stepped at 30 Hz and eased between ticks.
public sealed class Halo3CameraShake : CameraShaker<Halo3Game> {
	Halo3CameraShake() { }
}

// Halo 3 damage_response_definition (drdf): camera impulse and camera shake parsed from classes[+0x00, stride 0xC0].
// Camera impulse/shake fade enums use Halo's TransitionFunction order ("very early" at index 4 = t^4), matching HaloFunctions.Fade.
sealed class Halo3DamageResponse : ICameraShakeTag {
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

	public static Halo3DamageResponse Read( TagEntry tag ) {
		if ( tag is null || tag.Address == 0 ) return null;
		TagView chosen = default;
		foreach ( var c in tag.Data.Block( 0x0, 0xC0 ) ) {
			var type = c.I16( 0x0 );
			if ( type == 2 ) { chosen = c; break; } // "all"
			if ( chosen.IsNull || type == 0 ) chosen = c; // prefer "shielded" over "unshielded"
		}
		if ( chosen.IsNull ) return null;

		const float RadToDeg = 180f / MathF.PI;
		static string Pick( string[] names, int index ) => (uint)index < (uint)names.Length ? names[index] : names[0];

		var impDur = chosen.F32( 0x8C );
		var impRot = chosen.F32( 0x94 ) * RadToDeg;
		var impPush = chosen.F32( 0x98 );
		var impJitLo = chosen.F32( 0x9C );
		var impJitHi = chosen.F32( 0xA0 );
		var shkDur = chosen.F32( 0xA4 );
		var shkTrans = chosen.F32( 0xAC );
		var shkRot = chosen.F32( 0xB0 ) * RadToDeg;
		if ( impDur <= 0 && shkDur <= 0 ) return null;

		return new Halo3DamageResponse {
			TemporaryCameraImpulseDuration = impDur,
			TemporaryCameraImpulseFadeFunction = Pick( Transitions, chosen.I16( 0x90 ) ),
			TemporaryCameraImpulseRotation = impRot,
			TemporaryCameraImpulsePushback = impPush,
			TemporaryCameraImpulseJitter = [impJitLo, impJitHi],
			CameraShakingDuration = shkDur,
			CameraShakingFalloffFunction = Pick( Transitions, chosen.I16( 0xA8 ) ),
			CameraShakingRandomTranslation = shkTrans,
			CameraShakingRandomRotation = shkRot,
			CameraShakingWobbleFunction = Pick( Waves, chosen.I16( 0xB4 ) ),
			CameraShakingWobblePeriod = chosen.F32( 0xB8 ),
			CameraShakingWobbleWeight = chosen.F32( 0xBC ),
		};
	}
}

// Per mount, so identical paths on the Halo 2 and Halo 3 mounts never share a tag or an animation.
// Keep the multiplayer tags in game.json order and deserialize only the documents actually used.
sealed class Halo3CombatData : ICombatData {
	static readonly HashSet<TagClass> Classes = [new( "weap" ), new( "proj" ), new( "jpt!" ), new( "drdf" ), new( "foot" ), new( "effe" ), new( "ligh" )];
	public readonly record struct WeaponAttachmentDef( string Tag, string Kind, string Marker, string PrimaryScale, string SecondaryScale );

	readonly Dictionary<string, TagEntry> _tags = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<string, object> _parsed = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<string, string> _parents = new();
	readonly Dictionary<string, WeaponAttachmentDef[]> _attachments = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<string, Blam.Halo3.Tags.ObjectFunctionSet> _functions = new( StringComparer.OrdinalIgnoreCase );
	public PlayerDamage Spartan { get; private set; }
	public PlayerInformationTag Player { get; private set; }
	public string[] GrenadeThrowingEffects { get; private set; } = [];
	public float GrenadeVelocity { get; private set; } = 10;
	public Blam.Halo3.Tags.WeaponHudData Hud { get; } = new();
	public bool Halo2CancelsAndBuffering => false;
	public int GrenadeTypes => 4;
	public readonly MountPrefabs Effects = new( () => Sandbox.Mounting.Blam.MccMount.Find<Halo3Mount>( "halo3" ), Halo3Game.Ident, waitsForMount: true );

	public void Collect( CacheFile cache ) {
		Hud.Collect( cache );
		foreach ( var tag in cache.Tags ) {
			if ( tag.Address == 0 || string.IsNullOrEmpty( tag.Path ) || !Classes.Contains( tag.Class ) ) continue;
			_tags.TryAdd( $"{tag.Path.Replace( '\\', '/' )}.{tag.Class}", tag );
		}
		if ( Spartan is null ) {
			Spartan = PlayerDamage.Read( cache );
			var player = PlayerRepresentation.Spartan( cache );
			if ( !player.IsNull && player.Reference( 0x28 ) is { Address: not 0 } unit )
				GrenadeVelocity = unit.Data.F32( TagLayouts.Biped.Offset( "grenade velocity" ) );
		}
		if ( Player is null && cache.Globals is { Address: not 0 } globals ) {
			// matg +0x434: player_information (0xC0) — run speed, FP idle timer, binoculars zoom & sounds.
			var pi = globals.Data.Element( 0x434, 0xC0, 0 );
			if ( !pi.IsNull ) {
				static string RefPath( TagEntry t ) => t is { Address: not 0, Path.Length: > 0 } ? $"{t.Path.Replace( '\\', '/' )}.{t.Class}" : null;
				Player = new PlayerInformationTag {
					RunForward = pi.F32( 0x4 ) is > 0 and var rf ? rf : 2.25f,
					FirstPersonIdleTime = [pi.F32( 0x48 ), pi.F32( 0x4C )],
					FirstPersonSkipFraction = pi.F32( 0x50 ),
					BinocularsZoomCount = pi.I32( 0x84 ),
					BinocularsZoomRange = [pi.F32( 0x88 ), pi.F32( 0x8C )],
					BinocularsZoomInSound = RefPath( pi.Reference( 0x90 ) ),
					BinocularsZoomOutSound = RefPath( pi.Reference( 0xA0 ) ),
				};
			}
			// matg +0x41C: grenades (stride 0x34, +0x4 throwing_effect).
			var grenades = globals.Data.Block( 0x41C, 0x34 );
			if ( grenades.Count > 0 ) {
				var list = new string[grenades.Count];
				var i = 0;
				foreach ( var g in grenades ) {
					if ( g.Reference( 0x4 ) is { Address: not 0, Path.Length: > 0 } eff )
						list[i] = $"{eff.Path.Replace( '\\', '/' )}.{eff.Class}";
					i++;
				}
				GrenadeThrowingEffects = list;
			}
		}
		if ( _parents.Count == 0 )
			foreach ( var material in cache.Globals?.Data.Block( 0x464, 0x170 ) ?? [] )
				if ( material.StringId( 0 ) is { Length: > 0 } name ) _parents.TryAdd( name, material.StringId( 4 ) );
	}

	public WeaponAttachmentDef[] WeaponAttachments( string path ) {
		if ( string.IsNullOrEmpty( path ) ) return [];
		if ( _attachments.TryGetValue( path, out var cached ) ) return cached;
		if ( !_tags.TryGetValue( path, out var tag ) ) return _attachments[path] = [];
		var list = new List<WeaponAttachmentDef>();
		foreach ( var a in tag.Data.Block( 0xBC, 0x20 ) ) {
			var target = a.Reference( 0x0 );
			if ( target is not { Address: not 0, Path.Length: > 0 } ) continue;
			var kind = target.Class.ToString();
			if ( kind is not ("lsnd" or "effe" or "ligh") ) continue;
			list.Add( new WeaponAttachmentDef(
				$"{target.Path.Replace( '\\', '/' )}.{kind}", kind,
				a.StringId( 0x10 ) ?? "", a.StringId( 0x18 ) ?? "", a.StringId( 0x1C ) ?? "" ) );
		}
		return _attachments[path] = list.ToArray();
	}

	public Blam.Halo3.Tags.ObjectFunctionSet WeaponFunctions( string path ) {
		if ( string.IsNullOrEmpty( path ) ) return null;
		if ( _functions.TryGetValue( path, out var cached ) ) return cached;
		return _functions[path] = _tags.TryGetValue( path, out var tag ) ? new Blam.Halo3.Tags.ObjectFunctionSet( tag ) : null;
	}

	public Blam.Halo3.Tags.LightTag Light( string path ) {
		if ( string.IsNullOrEmpty( path ) ) return null;
		if ( _parsed.TryGetValue( path, out var cached ) ) return cached as Blam.Halo3.Tags.LightTag;
		var light = _tags.TryGetValue( path, out var tag ) && Blam.Halo3.Tags.LightTag.IsLight( tag )
			? new Blam.Halo3.Tags.LightTag( tag ) : null;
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
				? TagJson.Write( w => new TagJsonWriter<TagEntry>( new CacheTagSource( tag.Cache ) ).WriteTag( w, tag, TagLayouts.MaterialEffects ) )
				: TagExport.Tag( tag );
			data = JsonSerializer.Deserialize<T>( json );
			// Halo 3's jpt! calls the damage flags Flags and the radial flags EffectFlags.
			if ( data is DamageEffectTag damage ) {
				damage.DamageFlags = damage.Flags;
				damage.Flags = damage.EffectFlags;
			}
		}
		catch ( Exception e ) {
			Log.Warning( $"Could not read Halo 3 combat tag {path}: {e.Message}" );
		}
		_parsed[path] = data;
		return data;
	}

	public WeaponTag Weapon( string path ) => Read<WeaponTag>( path );
	public WeaponProjectile Projectile( string path ) => Read<WeaponProjectile>( path );
	public DamageEffectTag Damage( string path ) => Read<DamageEffectTag>( path );

	// Resolves camera impulse & shake from either a drdf tag directly (weapon firing/melee/overheat responses)
	// or a jpt! tag (which references a drdf at +0x84 in Halo 3, falling back to inline jpt! fields).
	public ICameraShakeTag CameraResponse( string path ) {
		if ( string.IsNullOrEmpty( path ) ) return null;
		if ( path.EndsWith( ".drdf", StringComparison.OrdinalIgnoreCase ) ) {
			if ( _parsed.TryGetValue( path, out var cached ) ) return cached as ICameraShakeTag;
			var drdf = _tags.TryGetValue( path, out var tag ) ? Halo3DamageResponse.Read( tag ) : null;
			_parsed[path] = drdf;
			return drdf;
		}
		if ( _tags.TryGetValue( path, out var jpt ) && jpt.Class.ToString() == "jpt!" ) {
			if ( jpt.Data.Reference( 0x84 ) is { Address: not 0, Path.Length: > 0 } drdfRef ) {
				var drdfPath = $"{drdfRef.Path.Replace( '\\', '/' )}.{drdfRef.Class}";
				if ( CameraResponse( drdfPath ) is { } response ) return response;
			}
		}
		return Damage( path );
	}
	public string ParentMaterial( string name ) => _parents.GetValueOrDefault( name );

	// Some projectile detonations spawn other projectiles. Read only the gameplay parts,
	// leaving the emitter and particle blocks to the mounted effect prefab.
	public readonly record struct ShotPart( Blam.Halo3.Tags.EffectPart Part, int Delay );
	public ShotPart[] ShotParts( string path ) {
		if ( string.IsNullOrEmpty( path ) || !_tags.TryGetValue( path, out var tag ) ) return [];
		if ( !_parsed.TryGetValue( path, out var parts ) )
			_parsed[path] = parts = tag.Data.Block( 0x2C, Blam.Halo3.Tags.EffectEvent.Size )
				.Where( e => (e.I32( 4 ) & 1) == 0 )
				.SelectMany( e => e.Block( 0x20, Blam.Halo3.Tags.EffectPart.Size )
					.Select( Blam.Halo3.Tags.EffectPart.Read )
					.Where( p => p.Type?.Path is not null && p.Type.Class.ToString() is "proj" or "jpt!" )
					.Select( p => new ShotPart( p, HaloShared.WorldUnits.SecondsToTicks( e.F32( 0x10 ) ) ) ) ).ToArray();
		return (ShotPart[])parts;
	}

	public AnimationTiming? FirstPerson( string weapon, string label, bool dual ) {
		if ( FirstPersonViews.Timing( weapon, label, dual ) is { } timing ) return timing;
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
