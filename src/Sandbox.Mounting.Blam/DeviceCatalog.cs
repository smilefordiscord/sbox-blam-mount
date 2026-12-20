using System.Collections.Concurrent;
using Blam;

namespace Sandbox.Mounting.Blam;

// Thread-safe lazy cache of DeviceMapData keyed by (gameIdent, mapName), read by the reader each mount registers for its ident.
public static class DeviceCatalog
{
	static readonly ConcurrentDictionary<(string Game, string Map), DeviceMapData> Cache = new( KeyComparer.Instance );
	static readonly ConcurrentDictionary<string, Func<string, DeviceMapData>> Readers = new( StringComparer.OrdinalIgnoreCase );

	// How a mount reads a map's devices by map name; null when it can't (not mounted, no such map).
	public static void RegisterReader( string gameIdent, Func<string, DeviceMapData> reader )
	{
		if ( string.IsNullOrEmpty( gameIdent ) || reader is null ) return;
		Readers[gameIdent] = reader;
		Clear( gameIdent );
	}

	sealed class KeyComparer : IEqualityComparer<(string Game, string Map)>
	{
		public static readonly KeyComparer Instance = new();

		public bool Equals( (string Game, string Map) x, (string Game, string Map) y ) =>
			string.Equals( x.Game, y.Game, StringComparison.OrdinalIgnoreCase )
			&& string.Equals( x.Map, y.Map, StringComparison.OrdinalIgnoreCase );

		public int GetHashCode( (string Game, string Map) obj ) =>
			HashCode.Combine(
				StringComparer.OrdinalIgnoreCase.GetHashCode( obj.Game ?? "" ),
				StringComparer.OrdinalIgnoreCase.GetHashCode( obj.Map ?? "" ) );
	}

	public static int Count => Cache.Count;

	// The cached device data of a game's map, read and cached on first request; null if the mount isn't loaded or has no such map.
	public static DeviceMapData GetOrLoad( string gameIdent, string mapName )
	{
		if ( string.IsNullOrWhiteSpace( gameIdent ) || string.IsNullOrWhiteSpace( mapName ) )
			return null;

		var key = (gameIdent, mapName);
		if ( Cache.TryGetValue( key, out var cached ) )
			return cached;

		var loaded = Load( gameIdent, mapName );
		if ( loaded is not null )
			Cache.TryAdd( key, loaded );
		return loaded;
	}

	public static void Clear( string gameIdent )
	{
		foreach ( var key in Cache.Keys.ToList() )
		{
			if ( string.Equals( key.Game, gameIdent, StringComparison.OrdinalIgnoreCase ) )
				Cache.TryRemove( key, out _ );
		}
	}

	public static void Clear() => Cache.Clear();

	static DeviceMapData Load( string gameIdent, string mapName ) =>
		Readers.TryGetValue( gameIdent, out var reader ) ? reader( mapName ) : null;
}
