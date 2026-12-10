using System;
using Halo.Data;
using HaloShared;

namespace Halo.Combat;

// Plays Halo effect tags, through the mount's effect prefab when there is one.
// Without a prefab, sounds, decals and a short light flash are played here.
// Damage parts are applied by the host in HaloCombat, never here.
public static class HaloEffects {
	[ConVar( "halo_decals", Help = "Bullet holes and scorch marks from Halo's decal tags.", Saved = true )]
	public static bool DecalsEnabled { get; set; } = true;

	static readonly MountPrefabs Prefabs = new( () => HaloMountCheck.Mount, HaloMountCheck.Ident, waitsForMount: false );

	// A mount prefab by tag path without extension, or null.
	public static PrefabFile Prefab( string tagPathWithoutExtension ) => Prefabs.Get( tagPathWithoutExtension );

	public static string WithoutExtension( string tagPath ) => HaloPaths.WithoutExtension( tagPath );

	// +X is Halo's forward: the surface normal for impacts, the firing direction for muzzle flashes. It cleans itself up.
	// Sounds play from source under Halo's copy limits; source is null for an effect not on an object.
	public static GameObject SpawnPrefab( PrefabFile prefab, Vector3 position, Vector3 forward, GameObject parent = null, object source = null ) =>
		Spawn( prefab, position, forward, parent, source, null, default );

	// With effectPath set, decals are placed as Halo does instead of where the prefab has them.
	// velocity is an impact's projectile velocity. own marks the local player's unit as owner.
	static GameObject Spawn( PrefabFile prefab, Vector3 position, Vector3 forward, GameObject parent, object source, string effectPath, Vector3 velocity, bool own = false ) {
		if ( prefab is null ) return null;
		using var perf = HaloPerf.Measure( "Effects.Spawn" );
		if ( forward.LengthSquared < 0.0001f ) forward = Vector3.Up;

		// Cloned disabled so no sound starts before Halo's limits are applied.
		var go = GameObject.Clone( prefab, new Transform( position, Rotation.LookAt( forward.Normal ) ), null, false );
		if ( !go.IsValid() ) return null;

		go.MakeLocal();
		HaloSounds.LimitEffectSounds( go, source, own );
		if ( effectPath is not null ) RemoveDecals( go );
		go.Enabled = true;
		if ( parent.IsValid() ) {
			// Parented during a tick, it would otherwise ease in from its world position read as local.
			go.SetParent( parent, true );
			go.Transform.ClearInterpolation();
		}
		if ( effectPath is not null ) PlaceDecals( effectPath, position, forward.Normal, velocity );
		return go;
	}

	// The prefab's decals project from wherever the effect is, which isn't how Halo places them.
	// PlaceDecals puts them where Halo would instead.
	static void RemoveDecals( GameObject effect ) {
		var decals = effect.GetComponentsInChildren<Decal>( true )
			.Select( x => x.GameObject )
			.Where( x => x.Parent is null || x.Parent.Components.Get<Decal>() is null )
			.Distinct()
			.ToList();

		foreach ( var decal in decals ) {
			decal.Enabled = false;
			decal.Destroy();
		}
	}

	// The child of an effect root through which the mount's particle runtime reads Halo's scales A and B.
	const string ControlsName = "halo controls";

	// Sets a spawned effect's scales A and B, which the mount's runtime reads each tick.
	public static void SetScales( GameObject effect, float a, float b = 1 ) {
		if ( !effect.IsValid() ) return;
		foreach ( var child in effect.Children ) {
			if ( child.Name != ControlsName ) continue;
			child.LocalPosition = new Vector3( Math.Clamp( a, 0, 1 ), Math.Clamp( b, 0, 1 ), 0 );
			return;
		}
	}

	// The child through which the mount's particle runtime reads how fast an effect's carrier moves as it spawns, before it has seen it move.
	const string VelocityName = "halo velocity";

	// Halo passes the velocity of the object an effect is on to its loose particles; velocity is in inches per second.
	public static void SetCarrierVelocity( GameObject effect, Vector3 velocity ) {
		if ( !effect.IsValid() ) return;
		var child = new GameObject( effect, true, VelocityName ) { NetworkMode = NetworkMode.Never };
		child.LocalPosition = velocity / HaloUnits.WorldScale;
	}

	// Draws the effect's first person only particles with the view model, hidden only by it.
	public static void DrawWithViewModel( GameObject effect ) {
		if ( effect.IsValid() ) effect.Tags.Add( "halo_view_model" );
	}

	// Plays an effect on an object, like a vehicle gun firing: it rides the object, its locations at the object's markers.
	// Sounds play on the object. False when the mount has no prefab.
	public static bool PlayOnObject( GameObject owner, string effectPath, Vector3 position, Vector3 forward, Func<string, GameObject> marker, object source ) {
		if ( SpawnEffect( effectPath, position, forward, parent: owner, source: source ) is not { } fx ) return false;
		SoundsOn( fx, owner );
		PlaceLocations( fx, marker );
		return true;
	}

	// Plays the mount's prefab for an effect, or a variant like "__fp". False when there is none.
	// own marks the local player's unit as owner, so its sounds play as MCC plays the local player's own.
	public static bool PlayPrefab( string effectPath, Vector3 position, Vector3 forward, string variant = null, GameObject parent = null, object source = null, bool own = false ) =>
		SpawnEffect( effectPath, position, forward, variant, parent, source, own ) is not null;

	// Null when the mount has no prefab for the effect.
	public static GameObject SpawnEffect( string effectPath, Vector3 position, Vector3 forward, string variant = null, GameObject parent = null, object source = null, bool own = false ) {
		var name = WithoutExtension( effectPath );
		var prefab = variant is not null ? Prefab( $"{name}{variant}" ) ?? Prefab( name ) : Prefab( name );
		return Spawn( prefab, position, forward, parent, source, effectPath, default, own );
	}

	// Halo plays effect sounds on the object itself, never at first person markers.
	// So a first person weapon's firing sound comes from the held weapon, and zooming never cuts it off.
	// The sounds leave the effect's hierarchy so hiding or destroying the view model can't stop them.
	public static void SoundsOn( GameObject effect, GameObject target ) {
		if ( !effect.IsValid() ) return;
		var sounds = effect.GetComponentsInChildren<BaseSoundComponent>( true ).Where( x => x.GameObject != effect ).ToList();
		if ( sounds.Count == 0 ) return;

		var holder = effect.Scene.CreateLocalObject( "effect sounds" );
		holder.WorldPosition = target.IsValid() ? target.WorldPosition : effect.WorldPosition;
		if ( target.IsValid() ) holder.WorldRotation = target.WorldRotation;
		if ( target.IsValid() ) holder.AddComponent<SoundAnchor>().Target = target;
		foreach ( var sound in sounds )
			sound.GameObject.SetParent( holder, true );

		// Lives for the effect's lifetime, then as long as its sounds still play.
		var lifetime = holder.AddComponent<TemporaryEffect>( false );
		// A looping effect's marker never expires, so its sounds' holder goes once they've played.
		var seconds = effect.GetComponent<TemporaryEffect>()?.DestroyAfterSeconds ?? 0.1f;
		lifetime.DestroyAfterSeconds = seconds < 3600 ? seconds : 0.1f;
		lifetime.WaitForChildEffects = true;
		lifetime.Enabled = true;
	}

	// velocity is an impact's projectile velocity, which aims the shot-relative locations.
	// source is the object the effect's sounds play on. own is as in PlayPrefab.
	public static void Play( string effectPath, Vector3 position, Vector3 normal = default, float volume = 1, Vector3 velocity = default, object source = null, bool own = false ) =>
		PlayObject( effectPath, position, normal, volume, velocity, source, own );

	// Returns the spawned prefab so it can follow what it's attached to. Null when played without one.
	public static GameObject PlayObject( string effectPath, Vector3 position, Vector3 normal = default, float volume = 1, Vector3 velocity = default, object source = null, bool own = false ) {
		// The prefab brings particles, lights and sounds; decals are placed as Halo does.
		if ( Spawn( Prefab( WithoutExtension( effectPath ) ), position, normal, null, source, effectPath, velocity, own ) is { } spawned ) {
			AimLocations( spawned, normal, velocity );
			return spawned;
		}

		var game = HaloDataStore.Game;
		var effect = game?.Effect( effectPath );
		if ( effect is null ) return null;

		var flash = false;
		foreach ( var part in effect.Parts ) {
			if ( part.IsSound ) {
				var delay = part.Delay is { Length: > 0 } d ? d[0] : 0;
				PlaySound( part.Tag, position, volume, delay, source, own );
			}
			else if ( part.IsDamage ) {
				flash |= game.DamageEffect( part.Tag )?.CutoffRadius > 0.5f;
			}
			else if ( part.Tag?.EndsWith( ".ligh" ) ?? false ) {
				flash = true;
			}
		}

		PlaceDecals( effectPath, position, normal, velocity );

		if ( flash )
			Flash( position + normal * 8, effect.MaximumDamageRadius > 0 ? effect.MaximumDamageRadius : 2, new Color( 1f, 0.75f, 0.45f ) );
		return null;
	}

	static void AimLocations( GameObject effect, Vector3 normal, Vector3 velocity ) => EffectLocations.Aim( effect, normal, velocity );

	// Call after SoundsOn so sounds aren't copied with the location.
	public static void PlaceLocations( GameObject effect, Func<string, GameObject> marker ) => EffectLocations.Place( effect, marker, ' ' );

	public static void PlaySound( string soundTag, Vector3 position, float volume = 1, float delay = 0, object source = null, bool own = false ) {
		if ( delay > 0.01f ) {
			HaloTickSystem.After( Game.ActiveScene, delay, () => HaloSounds.Play( soundTag, position, volume, source, own ) );
			return;
		}

		HaloSounds.Play( soundTag, position, volume, source, own );
	}

	// Unpositioned, for the local player only, like pickups and HUD beeps.
	public static void PlayLocal( string soundTag, float volume = 1 ) => HaloSounds.PlayLocal( soundTag, volume );

	static readonly Dictionary<string, PrefabFile> Decals = new();
	static readonly Dictionary<string, EffectDefinitionTag> Definitions = new();

	// One pass of a looping effect's events.
	public static float LoopPeriod( string effectPath ) => EffectEvent.LoopPeriod( Definition( effectPath )?.Events );

	// The effect tag's own export, which has the part details game.json leaves out. Null if the mount lacks it.
	static EffectDefinitionTag Definition( string effectPath ) {
		if ( string.IsNullOrEmpty( effectPath ) ) return null;
		var path = effectPath.Replace( '\\', '/' );
		if ( Definitions.TryGetValue( path, out var cached ) ) return cached;

		var definition = HaloDataStore.Tag<EffectDefinitionTag>( path );
		if ( definition is not null || HaloDataStore.IsAvailable ) Definitions[path] = definition;
		return definition;
	}

	// Halo's decal placement: each event's decal parts fire after its delay, along the part's location direction.
	// Each part gets a random velocity, and that segment in world units must hit the level for the decal to appear.
	// So a bullet hole at "negative incident" lands where the shot hit, and a splat at "incident" never shows.
	// forward is the effect's forward; velocity is an impact's projectile velocity.
	static void PlaceDecals( string effectPath, Vector3 origin, Vector3 forward, Vector3 velocity ) {
		if ( !DecalsEnabled ) return;
		var definition = Definition( effectPath );
		if ( definition?.Events is not { Count: > 0 } events ) return;

		var time = 0f;
		for ( var e = 0; e < events.Count; e++ ) {
			var ev = events[e];

			// Each event after the first is skipped by its skip fraction.
			if ( e > 0 && Game.Random.Float( 0, 1 ) < ev.SkipFraction ) continue;

			time += RandomRange( ev.DelayBounds );
			foreach ( var part in ev.Parts ) {
				if ( !part.IsDecal || !PartAllowed( part ) ) continue;
				if ( part.Location is not { } location || location < 0 || location >= definition.Locations.Count ) continue;

				var direction = part.HasFlag( "face down regardless of location decals" )
					? Vector3.Down
					: EffectLocations.ShotDirection( definition.Locations[location].MarkerName, forward, velocity ) ?? forward;

				var decalVelocity = RandomTranslationalVelocity( direction, part );
				var radiusModifier = RandomRange( part.RadiusModifierBounds );

				if ( time > 0.001f ) HaloTickSystem.After( Game.ActiveScene, time, () => DecalNew( part.Type, origin, decalVelocity, radiusModifier ) );
				else DecalNew( part.Type, origin, decalVelocity, radiusModifier );
			}
			time += RandomRange( ev.DurationBounds );
		}
	}

	// Effects here are never nonviolent, which in Halo only corpses' are.
	// There's no water, so "water only" parts never play, and "space only" never does in Halo either.
	static bool PartAllowed( EffectPartDefinitionTag part ) =>
		part.ViolenceMode != "nonviolent mode only" && part.CreateIn is not ("water only" or "space only");

	// A speed within the part's bounds, along forward turned by a random fraction of the cone about a random axis.
	// In world units. Effect scales A and B are taken as 1, since no stock decal part uses them.
	static Vector3 RandomTranslationalVelocity( Vector3 forward, EffectPartDefinitionTag part ) {
		var bounds = part.VelocityBounds;
		var lower = bounds is { Length: > 0 } ? bounds[0] : 0;
		var upper = bounds is { Length: > 1 } ? bounds[1] : lower;
		var magnitude = Game.Random.Float( 0, upper - lower ) + lower;

		var angle = Game.Random.Float( 0, 1 ) * part.VelocityConeAngle.DegreeToRadian();
		var direction = forward;
		if ( angle != 0 )
			direction = RotateAboutAxis( direction, RandomDirection(), MathF.Sin( angle ), MathF.Cos( angle ) );

		return direction * magnitude;
	}

	// Written exactly as Halo's math does it.
	static Vector3 RotateAboutAxis( Vector3 v, Vector3 n, float sine, float cosine ) {
		var oneMinusCosineTimesVDotN = Vector3.Dot( n, v ) * (1 - cosine);
		var vCrossN = new Vector3( n.z * v.y - v.z * n.y, n.x * v.z - v.x * n.z, n.y * v.x - v.y * n.x );
		return cosine * v + oneMinusCosineTimesVDotN * n - sine * vCrossN;
	}

	// Halo picks a vertex of a 16 segment geosphere; a uniform direction is the same without the table.
	static Vector3 RandomDirection() {
		var z = Game.Random.Float( -1, 1 );
		var angle = Game.Random.Float( 0, MathF.PI * 2 );
		var r = MathF.Sqrt( 1 - z * z );
		return new Vector3( r * MathF.Cos( angle ), r * MathF.Sin( angle ), z );
	}

	// lower + random(0, upper - lower).
	static float RandomRange( float[] bounds ) {
		var lower = bounds is { Length: > 0 } ? bounds[0] : 0;
		var upper = bounds is { Length: > 1 } ? bounds[1] : lower;
		return upper == lower ? lower : Game.Random.Float( 0, upper - lower ) + lower;
	}

	// Casts velocity, in world units, from origin against the level's front faces and decals the hit flat on its plane.
	// A miss, including zero velocity, makes no decal. radiusModifier 0 means 1.
	static void DecalNew( string decalTag, Vector3 origin, Vector3 velocity, float radiusModifier ) {
		if ( !DecalsEnabled || string.IsNullOrEmpty( decalTag ) ) return;
		var prefab = DecalPrefab( decalTag );
		if ( prefab is null ) return;
		if ( !DecalSurface( origin, velocity * HaloUnits.WorldScale, out var point, out var normal ) ) return;

		// Set up before enabling, since the decal is built from its transform then.
		var go = GameObject.Clone( prefab, new Transform( point, Rotation.LookAt( -normal ) ), null, false );
		if ( !go.IsValid() ) return;

		go.MakeLocal();
		if ( radiusModifier != 0 && radiusModifier != 1 )
			go.LocalScale = radiusModifier;

		// A "no random rotation" decal runs u along the velocity across the surface when heading into it.
		// Otherwise it gets a random spin. The map runs u along -Y and v along -Z.
		if ( go.GetComponent<Decal>( true ) is { } decal && decal.Rotation.IsNearlyZero() ) {
			var along = velocity - normal * Vector3.Dot( velocity, normal );
			go.WorldRotation = Vector3.Dot( normal, velocity ) < -0.0001f && along.LengthSquared > 1e-8f
				? Rotation.LookAt( -normal, Vector3.Cross( normal, along.Normal ) )
				: Rotation.LookAt( -normal ) * Rotation.FromRoll( Game.Random.Float( 0, 360 ) );
		}

		go.Enabled = true;
	}

	// Halo decals only test the structure BSP, so every placed object kind is skipped.
	// s&box traces only honour the first 8 WithoutTags.
	static readonly string[] DecalIgnoreTags =
	[
		"scenery", "machine", "control", "light_fixture", "vehicle", "biped", "weapon", "equipment",
	];

	// Starts the ray a little behind the origin, which can sit just past the surface hit.
	const float DecalTraceBackoff = 0.25f;

	// The first front-facing level surface the segment hits.
	static bool DecalSurface( Vector3 origin, Vector3 segment, out Vector3 point, out Vector3 normal ) {
		point = default;
		normal = default;

		var scene = Game.ActiveScene;
		var length = segment.Length;
		if ( scene is null || length < 0.001f ) return false;

		var direction = segment / length;
		var tr = scene.Trace.Ray( origin - direction * DecalTraceBackoff, origin + segment )
			.WithTag( "halo_map" )
			.WithoutTags( DecalIgnoreTags )
			.Run();

		if ( !tr.Hit || tr.StartedSolid || Vector3.Dot( tr.Normal, direction ) >= 0 ) return false;

		point = tr.HitPosition;
		normal = tr.Normal;
		return true;
	}

	static PrefabFile DecalPrefab( string decalTag ) {
		// Reloaded once destroyed, like Prefab's cache.
		if ( !Decals.TryGetValue( decalTag, out var prefab ) || (prefab is not null && !prefab.IsValid) ) {
			prefab = Prefab( WithoutExtension( decalTag ) );
			Decals[decalTag] = prefab;
		}
		return prefab;
	}

	// A brief point light, for muzzle flashes and explosions.
	public static void Flash( Vector3 position, float radiusWu, Color color, float duration = 0.12f ) {
		var scene = Game.ActiveScene;
		if ( scene is null ) return;

		var go = scene.CreateLocalObject( "flash" );
		go.WorldPosition = position;
		var light = go.AddComponent<PointLight>();
		light.Radius = HaloUnits.ToInches( MathF.Max( 1, radiusWu * 2 ) );
		light.LightColor = color * 4;
		light.Shadows = false;
		go.AddComponent<TimedDestroy>().Seconds = duration;
	}

	// Picks the firing effect for a trigger, given how many shots it's fired in a row.
	public static string FiringEffect( TriggerTag trigger, int shotCount ) => FiringEffects( trigger, shotCount )?.FiringEffect;

	// The damage effect a shot applies to its shooter, i.e. the camera shake.
	public static DamageEffectTag FiringDamage( TriggerTag trigger, int shotCount ) =>
		HaloDataStore.Game?.DamageEffect( FiringEffects( trigger, shotCount )?.FiringDamage );

	static FiringEffectTag FiringEffects( TriggerTag trigger, int shotCount ) => FiringEffectEntry.ForShot( trigger?.FiringEffects, shotCount );
}

// Halo's firing effect rotation, one per trigger (FiringEffectRotation); "random firing effects" starts each turn from a random entry.
public sealed class FiringEffectCycle {
	readonly FiringEffectRotation _rotation = new();

	public string Next( TriggerTag trigger ) => NextEntry( trigger )?.FiringEffect;

	public FiringEffectTag NextEntry( TriggerTag trigger ) {
		if ( trigger?.FiringEffects is not { Count: > 0 } effects ) return null;
		return effects[_rotation.Next( trigger, effects, trigger.HasFlag( "random firing effects" ) )];
	}
}

// Destroys its GameObject after a delay.
public sealed class TimedDestroy : Component {
	[Property] public float Seconds { get; set; } = 1;

	TimeSince _alive;

	protected override void OnStart() => _alive = 0;

	protected override void OnUpdate() {
		if ( _alive >= Seconds )
			GameObject.Destroy();
	}
}

// Keeps effect sounds on their object until it's deleted or hidden, then lets them play out where it was, as Halo does.
// They turn with the object too, so a gun's next shot plays where the last one is and takes its channel.
// Halo keeps following a weapon dropped on death as it falls; here the sound stays where it was held.
public sealed class SoundAnchor : Component {
	public GameObject Target { get; set; }

	protected override void OnUpdate() {
		if ( Target is null ) return;
		if ( Target.IsValid() && Target.Active ) {
			WorldPosition = Target.WorldPosition;
			WorldRotation = Target.WorldRotation;
		}
		else Target = null;
	}
}
