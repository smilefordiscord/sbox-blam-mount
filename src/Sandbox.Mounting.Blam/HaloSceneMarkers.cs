namespace Sandbox.Mounting.Blam;

// The marker each game's scene loader leaves at a map's root, and what it says: the game (mount ident) and the map. Everything that needs a scene's Halo map reads it here.
public static class HaloSceneMarkers
{
	// CE's marker (Halo1.MovingObjectLights.MapTag), also tagged halo_map_<map>.
	public const string CeTag = "halo_map";
	const string CeMapTagPrefix = "halo_map_";

	// Halo 2's marker (Halo2.SceneUpkeep), named "halo2 map: <map>".
	public const string Halo2Tag = "halo2_map";
	public const string Halo2Prefix = "halo2 map: ";

	// A Gen3 game's marker (Halo3SceneUpkeep), named "halo3 screen effects: <map>" and tagged halo_game_<ident>.
	public const string Gen3Tag = "halo3_screen_effects";
	public const string Gen3Prefix = "halo3 screen effects: ";

	// Marks a fixed zone-set scene (ODST Firefight) so upkeep skips dynamic zone-set switching and campaign scripts.
	public const string FixedZoneSetTag = "halo_fixed_zoneset";

	// Names the fixed zone-set scene key so upkeep rebuilds the matching ScenarioPlan for object lighting and change colours.
	public const string ZoneSetTagPrefix = "halo_zoneset_";

	public static string ZoneSetTag( string sceneKey ) => ZoneSetTagPrefix + sceneKey;

	// The fixed zone-set scene key tagged on the marker, or null.
	public static string ZoneSetOf( GameObject go ) =>
		go?.Tags.TryGetAll().FirstOrDefault( t => t.Length > ZoneSetTagPrefix.Length && t.StartsWith( ZoneSetTagPrefix, StringComparison.Ordinal ) )?[ZoneSetTagPrefix.Length..];

	// Names the game of a Gen3 scene object: its map marker and its effect roots.
	public const string GameTagPrefix = "halo_game_";

	public static string GameTag( string ident ) => GameTagPrefix + ident;

	// The game a halo_game_<ident> tag on the object names, or null.
	public static string GameOf( GameObject go ) =>
		go?.Tags.TryGetAll().FirstOrDefault( t => t.Length > GameTagPrefix.Length && t.StartsWith( GameTagPrefix, StringComparison.Ordinal ) )?[GameTagPrefix.Length..];

	public readonly record struct Marker( GameObject Object, string Game, string Map );

	// What a map marker says, or null for any other object (or a Gen3 marker without its game).
	public static Marker? Read( GameObject go )
	{
		if ( !go.IsValid() )
			return null;

		if ( go.Tags.Has( CeTag, false ) )
		{
			var tag = go.Tags.TryGetAll().FirstOrDefault( t => t.StartsWith( CeMapTagPrefix, StringComparison.OrdinalIgnoreCase ) );
			return Named( go, "haloce", tag is not null ? tag[CeMapTagPrefix.Length..] : go.Name );
		}

		if ( go.Tags.Has( Halo2Tag, false ) )
			return Named( go, "halo2", Unprefixed( go.Name, Halo2Prefix ) );

		if ( go.Tags.Has( Gen3Tag, false ) && GameOf( go ) is { } game )
			return Named( go, game, Unprefixed( go.Name, Gen3Prefix ) );

		return null;
	}

	// The first map marker among root's children: the scene's own, or a Sandbox MapInstance's.
	public static Marker? FindIn( GameObject root )
	{
		if ( !root.IsValid() )
			return null;

		foreach ( var child in root.Children )
		{
			if ( Read( child ) is { } marker )
				return marker;
		}
		return null;
	}

	// The game of the map an object came with: the marker beside the nearest ancestor that has one.
	public static string GameAt( GameObject go )
	{
		for ( var parent = go?.Parent; parent.IsValid(); parent = parent.Parent )
		{
			if ( FindIn( parent ) is { } marker )
				return marker.Game;
		}
		return null;
	}

	// The Gen3 map markers in a scene, only those naming their game, as Read takes them.
	public static IEnumerable<GameObject> Gen3Markers( Scene scene ) => scene.FindAllWithTag( Gen3Tag ).Where( go => GameOf( go ) is not null );

	// Whether a scene holds a Gen3 map.
	public static bool HasGen3Map( Scene scene ) => scene is not null && Gen3Markers( scene ).Any();

	static Marker? Named( GameObject go, string game, string map ) => string.IsNullOrEmpty( map ) ? null : new Marker( go, game, map );

	static string Unprefixed( string name, string prefix ) =>
		(name.StartsWith( prefix, StringComparison.OrdinalIgnoreCase ) ? name[prefix.Length..] : name).Trim();
}
