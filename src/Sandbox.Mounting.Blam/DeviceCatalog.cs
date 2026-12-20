using System.Collections.Concurrent;
using Blam;
using Sandbox.Mounting.Blam.Halo1;
using Sandbox.Mounting.Blam.Halo2;
using Sandbox.Mounting.Blam.Halo3;

namespace Sandbox.Mounting.Blam;

/// <summary>
/// Thread-safe lazy cache of <see cref="DeviceMapData"/> keyed by <c>(gameIdent, mapName)</c>,
/// loading directly from <see cref="HaloCeMount"/>, <see cref="Halo2Mount"/> and <see cref="Halo3Mount"/>.
/// </summary>
public static class DeviceCatalog
{
	static readonly ConcurrentDictionary<(string Game, string Map), DeviceMapData> Cache = new( KeyComparer.Instance );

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

	/// <summary>
	/// Returns cached device data for <paramref name="mapName"/> in <paramref name="gameIdent"/>
	/// (<c>"haloce"</c>, <c>"halo2"</c> or <c>"halo3"</c>), or reads and caches it on first request.
	/// Returns null if the mount is not currently loaded or the map file cannot be found.
	/// </summary>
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

	static DeviceMapData Load( string gameIdent, string mapName )
	{
		if ( string.Equals( gameIdent, "haloce", StringComparison.OrdinalIgnoreCase ) )
			return LoadHaloCe( mapName );
		if ( string.Equals( gameIdent, "halo2", StringComparison.OrdinalIgnoreCase ) )
			return LoadHalo2( mapName );
		if ( string.Equals( gameIdent, "halo3", StringComparison.OrdinalIgnoreCase ) )
			return LoadHalo3( mapName );
		return null;
	}

	static DeviceMapData LoadHaloCe( string mapName )
	{
		var mount = MccMount.Find<HaloCeMount>( "haloce" );
		if ( mount is null || mount.IsClosed )
			return null;

		try
		{
			return mount.Read( () =>
			{
				if ( mount.Bitmaps?.FilePath is { } bitmapsPath )
				{
					var dir = System.IO.Path.GetDirectoryName( bitmapsPath );
					var mapPath = dir is null ? null : System.IO.Path.Combine( dir, $"{mapName}.map" );
					if ( mapPath is not null && File.Exists( mapPath ) )
						return global::Blam.Halo1.DeviceReader.Read( mount.GetCache( mapPath ) );
				}

				if ( Halo1.MovingObjectLights.Level?.Cache is { } activeCache
					&& string.Equals( activeCache.Name, mapName, StringComparison.OrdinalIgnoreCase ) )
					return global::Blam.Halo1.DeviceReader.Read( activeCache );

				return null;
			} );
		}
		catch ( Exception e )
		{
			mount.Logger.Warning( e, $"DeviceCatalog: couldn't read Halo CE devices for {mapName}: {e.Message}" );
			return null;
		}
	}

	static DeviceMapData LoadHalo2( string mapName )
	{
		var mount = MccMount.Find<Halo2Mount>( "halo2" );
		if ( mount is null || mount.IsClosed )
			return null;

		try
		{
			return mount.Read( () => mount.GetMap( mapName ) is { } cache ? global::Blam.Halo2.DeviceReader.Read( cache ) : null );
		}
		catch ( Exception e )
		{
			mount.Logger.Warning( e, $"DeviceCatalog: couldn't read Halo 2 devices for {mapName}: {e.Message}" );
			return null;
		}
	}

	static DeviceMapData LoadHalo3( string mapName )
	{
		var mount = Gen3Mount.Find( global::Blam.Halo3.Gen3Game.Halo3.Ident );
		if ( mount is null || mount.IsClosed )
			return null;

		try
		{
			return mount.Read( () => mount.GetMap( mapName ) is { } cache ? global::Blam.Halo3.DeviceReader.Read( cache ) : null );
		}
		catch ( Exception e )
		{
			mount.Logger.Warning( e, $"DeviceCatalog: couldn't read Halo 3 devices for {mapName}: {e.Message}" );
			return null;
		}
	}
}
