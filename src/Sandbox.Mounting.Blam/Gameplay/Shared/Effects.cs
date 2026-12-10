using System;

namespace HaloShared;

// A game's mount prefabs by path without extension, cached including misses.
// Joining a game resets the resource library and destroys cached prefabs, which then break on every clone, so a cached prefab is reused only while still valid and reloaded otherwise.
// waitsForMount keeps a miss uncached until the mount is up and a failed load uncached (Halo 2's); without it every result is cached (Halo CE's).
public sealed class MountPrefabs( Func<BaseGameMount> mount, string ident, bool waitsForMount ) {
	readonly Dictionary<string, PrefabFile> _prefabs = new();

	public PrefabFile Get( string pathWithoutExtension ) {
		if ( string.IsNullOrEmpty( pathWithoutExtension ) ) return null;
		if ( _prefabs.TryGetValue( pathWithoutExtension, out var cached ) && (cached is null || cached.IsValid) ) return cached;

		var path = $"mount://{ident}/{pathWithoutExtension.Replace( '\\', '/' )}.prefab";
		PrefabFile prefab = null;
		try {
			var exists = mount()?.GetByPath( path ) is not null;
			if ( exists ) prefab = PrefabFile.Load( path );
		}
		catch ( Exception e ) {
			Log.Warning( $"Couldn't load {path}: {e.Message}" );
			if ( waitsForMount ) return null;
		}

		if ( !waitsForMount || prefab is not null || mount() is { IsMounted: true } ) _prefabs[pathWithoutExtension] = prefab;
		return prefab;
	}
}

// An effect prefab's named location children, tagged halo_effect_location, whose +X is the direction.
public static class EffectLocations {
	const string Tag = "halo_effect_location";

	// Aims the locations by the surface normal and an impact's projectile velocity. The root stays along the surface normal.
	public static void Aim( GameObject effect, Vector3 normal, Vector3 velocity ) {
		foreach ( var location in effect.Children ) {
			if ( !location.Tags.Has( Tag ) ) continue;

			if ( ShotDirection( location.Name, normal, velocity ) is { } d && d.LengthSquared > 0.01f ) {
				location.WorldRotation = Rotation.LookAt( d );
				// Impacts play during fixed update, so the first burst must leave the way it's aimed.
				location.Transform.ClearInterpolation();
			}
		}
	}

	// "gravity" points down. With a shot, "incident" points back along it and "negative incident" along it.
	// "reflection" is the shot mirrored off the surface. Other names return null and sit at the "normal" marker.
	public static Vector3? ShotDirection( string name, Vector3 normal, Vector3 velocity ) => name switch {
		"gravity" => Vector3.Down,
		"incident" when velocity.LengthSquared > 1 => -velocity.Normal,
		"negative incident" when velocity.LengthSquared > 1 => velocity.Normal,
		"reflection" when velocity.LengthSquared > 1 && normal.LengthSquared > 0.01f
			=> (velocity - 2 * Vector3.Dot( velocity, normal.Normal ) * normal.Normal).Normal,
		_ => null,
	};

	// Moves each location onto the object's marker of the same name, since the prefab has them all at the root.
	// A marker repeated on the model (CE's "vent", "vent 1"..., Halo 2's "vent", "vent_1"..., by separator) gets a copy of the location at each.
	// Placed once; the locations ride with the root.
	public static void Place( GameObject effect, Func<string, GameObject> marker, char separator ) {
		if ( !effect.IsValid() || marker is null ) return;

		foreach ( var location in effect.Children.ToList() ) {
			if ( !location.Tags.Has( Tag ) ) continue;
			if ( marker( location.Name ) is not { } m || !m.IsValid() ) continue;

			for ( var instance = 1; instance < 32 && marker( $"{location.Name}{separator}{instance}" ) is { } more && more.IsValid(); instance++ ) {
				var copy = location.Clone( new Transform(), location.Parent, false, location.Name );
				if ( !copy.IsValid() ) break;
				copy.WorldPosition = more.WorldPosition;
				copy.WorldRotation = more.WorldRotation;
				copy.Enabled = true;
			}

			location.WorldPosition = m.WorldPosition;
			location.WorldRotation = m.WorldRotation;
			// Shots fire during the fixed update, so the first burst must leave from the marker.
			location.Transform.ClearInterpolation();
		}
	}

	// Moves an effect's locations onto their markers again, each instance onto its own, as Place laid them out.
	public static void Follow( GameObject effect, Func<string, GameObject> marker, char separator ) {
		if ( !effect.IsValid() || marker is null ) return;
		foreach ( var group in effect.Children.Where( x => x.Tags.Has( Tag ) ).GroupBy( x => x.Name ) ) {
			var instance = 0;
			foreach ( var location in group ) {
				var m = marker( instance == 0 ? group.Key : $"{group.Key}{separator}{instance}" );
				instance++;
				if ( m is null || !m.IsValid() ) continue;
				location.WorldPosition = m.WorldPosition;
				location.WorldRotation = m.WorldRotation;
			}
		}
	}
}

// One-shot effects riding an object that gets hidden, such as the first person weapon while zoomed.
// The mount plays an effect again when its root is turned off and on, so they're left in place before the object hides.
// Their locations ride the object's markers as it animates, as Halo moves an effect's locations with its object's markers; separator is the game's for repeated markers (EffectLocations.Place).
public sealed class CarriedEffects( char separator ) {
	readonly List<(GameObject Effect, Func<string, GameObject> Marker)> _effects = new();

	// marker finds the object's markers for Follow, null for effects that stay as placed.
	public void Add( GameObject effect, Func<string, GameObject> marker = null ) {
		_effects.RemoveAll( x => !x.Effect.IsValid() );
		if ( effect.IsValid() ) _effects.Add( (effect, marker) );
	}

	// Puts each effect's locations on their markers where the object is now drawn.
	public void Follow() {
		foreach ( var (effect, marker) in _effects )
			EffectLocations.Follow( effect, marker, separator );
	}

	// Each plays out where it is, no longer following the object.
	public void Drop() {
		foreach ( var (effect, _) in _effects )
			if ( effect.IsValid() ) effect.SetParent( null, true );
		_effects.Clear();
	}
}

// The timing of an effect tag's event, as both games export it.
public class EffectEvent {
	public float SkipFraction { get; set; }
	public float[] DelayBounds { get; set; }
	public float[] DurationBounds { get; set; }

	// One pass of a looping effect's events, each a random delay plus a random duration, at least a tick.
	// Weapon overheat effects are one 0.05 s event, so they emit 20 times a second until stopped.
	public static float LoopPeriod( IEnumerable<EffectEvent> events ) {
		var period = 0f;
		foreach ( var e in events ?? Enumerable.Empty<EffectEvent>() ) {
			if ( e is null || (e.SkipFraction > 0 && Game.Random.Float() < e.SkipFraction) ) continue;
			period += RandomInBounds( e.DelayBounds ) + RandomInBounds( e.DurationBounds );
		}
		return MathF.Max( period, WorldUnits.TickInterval );
	}

	static float RandomInBounds( float[] bounds ) => bounds switch {
		{ Length: >= 2 } => Game.Random.Float( bounds[0], MathF.Max( bounds[0], bounds[1] ) ),
		{ Length: 1 } => bounds[0],
		_ => 0,
	};
}

// A weapon trigger's or barrel's firing effect entry, as both games export it.
public class FiringEffectEntry {
	public int ShotCountLowerBound { get; set; }
	public int ShotCountUpperBound { get; set; }
	public string FiringEffect { get; set; }
	// The dry fire click, which some Halo 2 weapons play as a sound tag rather than an effect.
	public string EmptyEffect { get; set; }
	// Applied to the firer for camera shake and rumble only, no damage.
	public string FiringDamage { get; set; }

	// The entry whose shot count bounds hold the shot, else the last; null without entries.
	public static T ForShot<T>( List<T> effects, int shotCount ) where T : FiringEffectEntry {
		if ( effects is not { Count: > 0 } ) return null;

		foreach ( var e in effects ) {
			if ( shotCount >= e.ShotCountLowerBound && (e.ShotCountUpperBound <= 0 || shotCount <= e.ShotCountUpperBound) )
				return e;
		}
		return effects[^1];
	}
}

// Halo's firing effect rotation, one per trigger or barrel. Each entry plays for a random shot count, then the next takes over, and every entry plays once before any repeats.
// randomStart (CE's "random firing effects") starts each turn from a random entry; the plasma rifle's two one-shot entries alternate its upper and lower barrels.
public sealed class FiringEffectRotation {
	object _owner;
	int _index;
	int _remaining;
	int _used;

	// The entry for the next shot of the owner's effects, which must have at least one.
	public int Next( object owner, IReadOnlyList<FiringEffectEntry> effects, bool randomStart ) {
		var count = Math.Min( effects.Count, 30 );

		// Reset on a new owner, or a weapon with fewer firing effects would never find an unused one.
		if ( owner != _owner ) {
			_owner = owner;
			_index = 0;
			_remaining = 0;
			_used = 0;
		}

		if ( _remaining <= 0 ) {
			var start = Math.Clamp( _index, 0, count - 1 );
			var index = randomStart ? Game.Random.Int( 0, count - 1 ) : start;
			do {
				if ( _used == (1 << count) - 1 ) _used = 0;
				do {
					index = index + 1 >= count ? 0 : index + 1;
				}
				while ( (_used & (1 << index)) != 0 );

				_index = index;
				_used |= 1 << index;
				var e = effects[index];
				_remaining = Game.Random.Int( e.ShotCountLowerBound, Math.Max( e.ShotCountLowerBound, e.ShotCountUpperBound ) );
			}
			while ( _remaining <= 0 && index != start );
		}

		_remaining--;
		return Math.Clamp( _index, 0, count - 1 );
	}
}
