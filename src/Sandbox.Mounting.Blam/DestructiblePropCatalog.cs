using System.Collections.Concurrent;
using Blam;

namespace Sandbox.Mounting.Blam;

// Registry of Halo 2 and Halo 3 non-explosive destructible prop definitions collected by their mounts,
// keyed by (gameIdent, hlmt tag path). Automatically excludes anything registered as an explosive barrel.
public static class DestructiblePropCatalog
{
	static readonly ConcurrentDictionary<(string Game, string Model), (DestructiblePropDefinition Definition, bool Preferred)> ByModel = new( KeyComparer.Instance );

	sealed class KeyComparer : IEqualityComparer<(string Game, string Model)>
	{
		public static readonly KeyComparer Instance = new();

		public bool Equals( (string Game, string Model) x, (string Game, string Model) y ) =>
			string.Equals( x.Game, y.Game, StringComparison.OrdinalIgnoreCase )
			&& string.Equals( x.Model, y.Model, StringComparison.OrdinalIgnoreCase );

		public int GetHashCode( (string Game, string Model) obj ) =>
			HashCode.Combine(
				StringComparer.OrdinalIgnoreCase.GetHashCode( obj.Game ?? "" ),
				StringComparer.OrdinalIgnoreCase.GetHashCode( obj.Model ?? "" ) );
	}

	public static int Count => ByModel.Count;

	public static void AddRange( IEnumerable<DestructiblePropDefinition> definitions, bool preferred = false )
	{
		foreach ( var def in definitions )
		{
			var key = (def.GameIdent, def.ModelPath);
			ByModel.AddOrUpdate( key, (def, preferred), ( _, existing ) => preferred && !existing.Preferred ? (def, true) : existing );
		}
	}

	public static void Clear( string gameIdent )
	{
		foreach ( var key in ByModel.Keys.ToList() )
		{
			if ( string.Equals( key.Game, gameIdent, StringComparison.OrdinalIgnoreCase ) )
				ByModel.TryRemove( key, out _ );
		}
	}

	public static DestructiblePropDefinition FindByModel( string modelName ) =>
		ExplosiveBarrelPaths.TryParseModelName( modelName, out var game, out var path )
			? Find( game, path )
			: null;

	public static DestructiblePropDefinition Find( string gameIdent, string modelPath )
	{
		if ( string.IsNullOrEmpty( gameIdent ) || string.IsNullOrEmpty( modelPath ) )
			return null;
		// Never double-handle models already owned by ExplosiveBarrelCatalog.
		if ( ExplosiveBarrelCatalog.Find( gameIdent, modelPath ) is not null )
			return null;
		return ByModel.TryGetValue( (gameIdent, modelPath), out var entry ) ? entry.Definition : null;
	}
}
