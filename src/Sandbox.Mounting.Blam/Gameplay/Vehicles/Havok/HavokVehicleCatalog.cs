using System;
using System.Collections.Concurrent;
using Blam.Vehicles;

namespace HaloWeapons;

// Thread-safe runtime lookup of normalized Halo 2 and Halo 3 vehicle definitions from the mounted cache files.
public static class HavokVehicleCatalog
{
	static readonly ConcurrentDictionary<string, Func<string, string, HavokVehicleDefinition>> Readers = new( StringComparer.OrdinalIgnoreCase );
	static readonly ConcurrentDictionary<(string Game, string Tag, string Variant), HavokVehicleDefinition> Cache = new();

	public static void RegisterReader( string gameIdent, Func<string, string, HavokVehicleDefinition> reader )
	{
		if ( string.IsNullOrEmpty( gameIdent ) || reader is null ) return;
		Readers[gameIdent] = reader;
		Clear( gameIdent );
	}

	public static void Clear( string gameIdent = null )
	{
		if ( string.IsNullOrEmpty( gameIdent ) )
		{
			Cache.Clear();
			return;
		}
		foreach ( var key in Cache.Keys )
			if ( string.Equals( key.Game, gameIdent, StringComparison.OrdinalIgnoreCase ) )
				Cache.TryRemove( key, out _ );
	}

	public static HavokVehicleDefinition Get( string gameIdent, string tagPath, string variant = null )
	{
		if ( string.IsNullOrEmpty( gameIdent ) || string.IsNullOrEmpty( tagPath ) ) return null;
		var normTag = tagPath.Replace( '\\', '/' ).Trim();
		var normVariant = string.IsNullOrWhiteSpace( variant ) ? "" : variant.Trim().ToLowerInvariant();
		var key = (gameIdent.ToLowerInvariant(), normTag.ToLowerInvariant(), normVariant);
		if ( Cache.TryGetValue( key, out var cached ) ) return cached;
		if ( !Readers.TryGetValue( gameIdent, out var reader ) ) return null;

		var def = reader( normTag, string.IsNullOrEmpty( normVariant ) ? null : normVariant );
		if ( def is not null ) Cache[key] = def;
		return def;
	}
}
