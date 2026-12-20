using System;

namespace HaloShared;

// Reads the gameplay data a game's Blam mount exports from the MCC install: mount://<ident>/game.json, maps/<map>.json and tags/<tag>.json.
// Each game's HaloDataStore derives from it and keeps its own parsed game data.
// The same data for a game a component names at run time by its mount ident.
public static class MountData {
	// A text resource from the mount's data export; its loader is synchronous, so the task has already finished.
	public static string ReadMount( string ident, string path ) {
		try {
			var loader = Sandbox.Mounting.Directory.Get( ident )?.GetByPath( $"mount://{ident}/{path}" );
			return loader?.GetOrCreate().Result as string;
		}
		catch ( Exception e ) {
			Log.Warning( $"Couldn't read mount://{ident}/{path}: {e.Message}" );
			return null;
		}
	}
}

public abstract class MountData<TGame> where TGame : IHaloGame {
	protected MountData() { }

	// A text resource from the mount's data export; its loader is synchronous, so the task has already finished.
	public static string ReadMount( string path ) => MountData.ReadMount( TGame.Ident, path );

	protected static T Parse<T>( string json ) where T : class {
		if ( string.IsNullOrEmpty( json ) ) return null;
		try {
			return Json.Deserialize<T>( json );
		}
		catch ( Exception e ) {
			Log.Warning( $"Couldn't read Halo data ({typeof( T ).Name}): {e.Message}" );
			return null;
		}
	}

	// One tag from the mount's export, e.g. Tag<WeaponTag>( "weapons/pistol/pistol.weap" ).
	public static T Tag<T>( string tagPath ) where T : class => Parse<T>( ReadMount( $"tags/{tagPath}.json" ) );

	// Every tag of one class the mount exports, campaign-only ones included, e.g. TagPaths( "weap" ).
	public static IEnumerable<string> TagPaths( string tagClass ) {
		var root = $"mount://{TGame.Ident}/tags/";
		var suffix = $".{tagClass}.json";
		return (GameMount<TGame>.Mount?.Resources ?? []).Select( r => r.Path )
			.Where( p => p.StartsWith( root, StringComparison.Ordinal ) && p.EndsWith( suffix, StringComparison.Ordinal ) )
			.Select( p => p[root.Length..^".json".Length] );
	}

	// A map's data, cached; a failed read isn't retried until the mount's state changes.
	protected static TMap ReadMap<TMap>( Dictionary<string, (TMap Data, int State)> cache, string mapName ) where TMap : class {
		var state = GameMount<TGame>.MountState;
		if ( cache.TryGetValue( mapName, out var cached ) && (cached.Data is not null || cached.State == state) )
			return cached.Data;

		var data = Parse<TMap>( ReadMount( $"maps/{mapName}.json" ) );
		cache[mapName] = (data, state);
		return data;
	}
}
