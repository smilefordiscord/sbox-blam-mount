using System.Globalization;
using System.Reflection;
using System.Text;

namespace Blam.Tests.Support;

// Golden/mcc.txt: one line per game, map and section, "<game>/<map> <section> <items> <failed> <hash>", sorted; hashes only, never data.
public static class Golden
{
	// Set to 1 to rewrite the golden lines of every game the run covers instead of comparing them.
	public const string RegenerateVariable = "BLAM_REGENERATE_GOLDEN";

	static readonly object WriteLock = new();

	public static bool Regenerating => Environment.GetEnvironmentVariable( RegenerateVariable ) is "1" or "true";

	public static string SourceDirectory => typeof( Golden ).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First( a => a.Key == "BlamTestsSourceDirectory" ).Value;

	public static string FilePath => Path.Combine( SourceDirectory, "Golden", "mcc.txt" );

	public static string Line( string game, string map, string section, int items, int failed, ulong hash ) =>
		string.Create( CultureInfo.InvariantCulture, $"{game}/{map} {section} {items} {failed} {hash:X16}" );

	public static string Owner( string line ) => line[..line.IndexOf( ' ' )];

	public static IReadOnlyList<string> Read() => File.Exists( FilePath )
		? File.ReadAllLines( FilePath ).Where( l => l.Length > 0 && !l.StartsWith( '#' ) ).ToList()
		: [];

	// Replaces the lines of the given maps of a game, keeping every other line and the header.
	public static void Write( string game, IReadOnlyCollection<string> maps, IEnumerable<string> lines )
	{
		lock ( WriteLock )
		{
			var covered = new HashSet<string>( maps.Select( m => $"{game}/{m}" ), StringComparer.Ordinal );
			var kept = Read().Where( l => !covered.Contains( Owner( l ) ) );
			var all = kept.Concat( lines ).Order( StringComparer.Ordinal ).ToList();
			var text = new StringBuilder();
			text.Append( "# Hashes of what the Blam readers decode from an installed MCC, one line per game/map and section: items, items that threw, hash.\n" );
			text.Append( "# Regenerate with BLAM_REGENERATE_GOLDEN=1 dotnet test tests/Blam.Tests --filter Category=Mcc (see docs/testing.md). Hashes only, no game data.\n" );
			foreach ( var line in all )
				text.Append( line ).Append( '\n' );
			Directory.CreateDirectory( Path.GetDirectoryName( FilePath ) );
			File.WriteAllText( FilePath, text.ToString() );
		}
	}

	// Differences between the golden lines and this run's, for the maps the run covered; empty when they match.
	public static List<string> Compare( string game, IReadOnlyCollection<string> maps, IReadOnlyList<string> actual )
	{
		var covered = new HashSet<string>( maps.Select( m => $"{game}/{m}" ), StringComparer.Ordinal );
		var expected = Read().Where( l => covered.Contains( Owner( l ) ) ).ToDictionary( Key, StringComparer.Ordinal );
		var got = actual.ToDictionary( Key, StringComparer.Ordinal );
		var differences = new List<string>();
		foreach ( var (key, line) in expected.OrderBy( e => e.Key, StringComparer.Ordinal ) )
		{
			if ( !got.TryGetValue( key, out var now ) )
				differences.Add( $"- {line}" );
			else if ( now != line )
				differences.Add( $"~ {line}  ->  {Fields( now )}" );
		}
		foreach ( var (key, line) in got.OrderBy( e => e.Key, StringComparer.Ordinal ) )
		{
			if ( !expected.ContainsKey( key ) )
				differences.Add( $"+ {line}" );
		}
		return differences;
	}

	static string Key( string line )
	{
		var parts = line.Split( ' ' );
		return parts[0] + " " + parts[1];
	}

	static string Fields( string line ) => string.Join( ' ', line.Split( ' ' ).Skip( 2 ) );
}
