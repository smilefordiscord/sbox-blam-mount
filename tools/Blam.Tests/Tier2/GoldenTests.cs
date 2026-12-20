using System.Diagnostics;
using Blam.Gen3;
using Blam.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace Blam.Tests.Tier2;

// Tier 2: decodes every map of every installed game and compares hashes of the results with Golden/mcc.txt.
// Opt-in (BLAM_MCC_TESTS=1, see Tier2Settings); skips a game that isn't installed; BLAM_REGENERATE_GOLDEN=1 rewrites the game's golden lines from this run instead.
[Trait( "Category", "Mcc" ), Collection( Tier2Settings.Collection )]
public sealed class GoldenTests( ITestOutputHelper output )
{

	[SkippableFact] public void Halo1() => Run( "halo1", dir => new Halo1Snapshot( dir ) );
	[SkippableFact] public void Halo2() => Run( "halo2", dir => new Halo2Snapshot( dir ) );
	[SkippableFact] public void Halo3() => Run( "halo3", dir => new Halo3Snapshot( dir, Gen3Game.Halo3 ) );
	[SkippableFact] public void Halo3Odst() => Run( "halo3odst", dir => new Halo3Snapshot( dir, Gen3Game.Halo3Odst ) );

	void Run<T>( string game, Func<string, T> open ) where T : IGameSnapshot
	{
		Tier2Settings.SkipUnlessEnabled();
		var directory = Mcc.Game( game );
		Skip.If( directory is null, Mcc.Directory is null ? "MCC isn't installed" : $"{game} isn't installed" );

		var clock = Stopwatch.StartNew();
		using var snapshot = open( directory );
		var maps = snapshot.MapPaths.Where( Tier2Settings.Includes ).ToList();
		Skip.If( maps.Count == 0, $"no {game} maps match {Tier2Settings.MapsVariable}" );
		var results = new List<MapSnapshot>();
		var times = new List<(string Map, double Seconds)>();
		// One map at a time; each map reads its tags with Tier2Settings.Parallelism threads.
		foreach ( var path in maps )
		{
			var mapClock = Stopwatch.StartNew();
			results.Add( snapshot.Take( path ) );
			times.Add( (Path.GetFileNameWithoutExtension( path ), mapClock.Elapsed.TotalSeconds) );
		}

		var lines = results.SelectMany( r => r.Lines() ).Order( StringComparer.Ordinal ).ToList();
		var failures = results.SelectMany( r => r.Failures.Select( f => $"{r.Map}: {f}" ) ).Order( StringComparer.Ordinal ).ToList();
		output.WriteLine( $"{game}: {maps.Count} maps, {lines.Count} sections, {results.Sum( r => r.ItemCount )} items, {failures.Count} failed reads, {snapshot.Summary} in {clock.Elapsed.TotalSeconds:0.0} s on {Tier2Settings.Parallelism} threads" );
		foreach ( var (map, seconds) in times.OrderByDescending( t => t.Seconds ).Take( 5 ) )
			output.WriteLine( $"  {map} {seconds:0.0} s" );
		foreach ( var (item, seconds) in results.SelectMany( r => r.Slowest( 5 ).Select( s => (r.Map + " " + s.Item, s.Seconds) ) ).OrderByDescending( s => s.Item2 ).Take( 8 ) )
			output.WriteLine( $"  slowest: {item} {seconds:0.0} s" );
		foreach ( var failure in failures.Take( 40 ) )
			output.WriteLine( "  failed: " + failure );

		if ( Golden.Regenerating )
		{
			Golden.Write( game, results.Select( r => r.Map ).ToList(), lines );
			output.WriteLine( $"Wrote {lines.Count} lines to {Golden.FilePath}" );
			return;
		}

		var names = results.Select( r => r.Map ).ToList();
		var differences = Golden.Compare( game, names, lines );
		Assert.True( differences.Count == 0, $"{differences.Count} golden lines differ for {game} (- golden only, + this run only, ~ changed); if the change is intended, regenerate with {Golden.RegenerateVariable}=1:\n{string.Join( "\n", differences.Take( 60 ) )}" );
	}
}

public interface IGameSnapshot : IDisposable
{
	IReadOnlyList<string> MapPaths { get; }
	MapSnapshot Take( string mapPath );
	string Summary { get; }
}

// How tier 2 runs: only when asked to, over the maps asked for, on at most two threads.
public static class Tier2Settings
{
	public const string Collection = "Mcc";

	// Set to 1 to run the tests that read MCC's maps; without it they skip.
	public const string EnableVariable = "BLAM_MCC_TESTS";

	// A comma-separated list of map names to limit a run (and a regeneration) to.
	public const string MapsVariable = "BLAM_MAPS";

	// Threads reading one map's tags: 1 or 2 (default 2).
	public const string ParallelismVariable = "BLAM_MCC_THREADS";

	public static bool Enabled => Environment.GetEnvironmentVariable( EnableVariable ) is "1" or "true" || Golden.Regenerating;

	public static int Parallelism => int.TryParse( Environment.GetEnvironmentVariable( ParallelismVariable ), out var n ) ? Math.Clamp( n, 1, 2 ) : 2;

	public static ParallelOptions Options => new() { MaxDegreeOfParallelism = Parallelism };

	// The shared page cache's budget in MiB for a run, so a small one checks that reads which evict give the same results.
	public const string PageBudgetVariable = "BLAM_PAGE_BUDGET_MB";

	public static void ApplyPageBudget()
	{
		if ( long.TryParse( Environment.GetEnvironmentVariable( PageBudgetVariable ), out var mib ) )
			PageCache.Shared.Budget = mib << 20;
	}

	public static void SkipUnlessEnabled() => Skip.IfNot( Enabled, $"reads MCC's maps; set {EnableVariable}=1 to run" );

	public static bool Includes( string mapPath )
	{
		var only = Environment.GetEnvironmentVariable( MapsVariable )?.Split( ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries );
		return only is not { Length: > 0 } || only.Contains( Path.GetFileNameWithoutExtension( mapPath ), StringComparer.OrdinalIgnoreCase );
	}
}

[CollectionDefinition( Tier2Settings.Collection, DisableParallelization = true )]
public sealed class Tier2Collection;
