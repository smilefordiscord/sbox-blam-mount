using System.Collections.Concurrent;
using System.Globalization;
using Blam.Tests.Support;

namespace Blam.Tests.Tier2;

// What one map decodes to, as golden lines: per section (a tag class's reader, bitmaps, sounds, geometry...), how many items, how many threw, and a hash over every item's key and result hash.
public sealed class MapSnapshot( string game, string map )
{
	readonly ConcurrentDictionary<string, ConcurrentBag<(string Key, ulong Hash, bool Failed)>> _sections = new( StringComparer.Ordinal );
	readonly ConcurrentQueue<string> _failures = new();

	public string Game { get; } = game;
	public string Map { get; } = map;

	public int ItemCount => _sections.Values.Sum( s => s.Count );

	// Failures as "section key: exception", for the test output.
	public IEnumerable<string> Failures => _failures;

	// Hashes what read returns; an exception counts as a failed item hashed by its type.
	public void Read( string section, string key, Func<object> read ) => Record( section, key, () => StableHasher.Hash( read() ) );

	public void Record( string section, string key, Func<ulong> hash )
	{
		var clock = System.Diagnostics.Stopwatch.StartNew();
		ulong value;
		var failed = false;
		try
		{
			value = hash();
		}
		catch ( Exception e )
		{
			failed = true;
			var inner = e is AggregateException { InnerException: { } a } ? a : e is System.Reflection.TargetInvocationException { InnerException: { } t } ? t : e;
			value = StableHasher.Hash( "!" + inner.GetType().Name );
			_failures.Enqueue( $"{section} {key}: {inner.GetType().Name}: {inner.Message}" );
		}
		_sections.GetOrAdd( section, _ => new() ).Add( (key, value, failed) );
		_times.Add( (section + " " + key, clock.Elapsed.TotalSeconds) );
	}

	readonly ConcurrentBag<(string Item, double Seconds)> _times = new();

	// The items that took longest, for finding what makes a run slow.
	public IEnumerable<(string Item, double Seconds)> Slowest( int count ) => _times.OrderByDescending( t => t.Seconds ).Take( count );

	public IEnumerable<string> Lines()
	{
		foreach ( var (section, items) in _sections.OrderBy( s => s.Key, StringComparer.Ordinal ) )
		{
			var hasher = new StableHasher();
			var sorted = items.OrderBy( i => i.Key, StringComparer.Ordinal ).ThenBy( i => i.Hash ).ToList();
			foreach ( var item in sorted )
			{
				hasher.Add( item.Key );
				hasher.AddRaw( item.Hash );
			}
			yield return Golden.Line( Game, Map, section, sorted.Count, sorted.Count( i => i.Failed ), hasher.Digest );
		}
	}
}

// Results computed once per game and shared by every map that uses them (sound bank samples, shared bitmaps).
public sealed class Memo<TKey>
{
	readonly ConcurrentDictionary<TKey, Lazy<ulong>> _values = new();

	public ulong Get( TKey key, Func<ulong> compute ) => _values.GetOrAdd( key, _ => new Lazy<ulong>( compute ) ).Value;

	public int Count => _values.Count;
}

public static class Hashes
{
	public static string Hex( ulong value ) => value.ToString( "X16", CultureInfo.InvariantCulture );

	// One hash of several, in order.
	public static ulong Combine( IEnumerable<ulong> hashes )
	{
		var hasher = new StableHasher();
		foreach ( var h in hashes )
			hasher.AddRaw( h );
		return hasher.Digest;
	}
}
