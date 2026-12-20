using System.Diagnostics;
using Blam.Gen3;
using Blam.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace Blam.Tests.Tier2;

// Stands in for a scene build on three Gen3 mounts: decodes forge_halo, h100 and guardian as the golden snapshot does, keeps every game's store open as live mounts do, and reports each map's time and the peak of the page temp files (BLAM_PAGE_REPORT=1).
[Trait( "Category", "Mcc" ), Collection( Tier2Settings.Collection )]
public sealed class PageCacheReport( ITestOutputHelper output )
{
	[SkippableFact]
	public void ForgeHaloH100Guardian()
	{
		Skip.IfNot( Environment.GetEnvironmentVariable( "BLAM_PAGE_REPORT" ) == "1", "set BLAM_PAGE_REPORT=1" );
		(string Game, Gen3Game Gen3, string Map)[] runs = [("haloreach", Gen3Game.HaloReach, "forge_halo"), ("halo3odst", Gen3Game.Halo3Odst, "h100"), ("halo3", Gen3Game.Halo3, "guardian")];

		var snapshots = new List<Halo3Snapshot>();
		long peak = 0, peakBytes = 0;
		using var sampler = new System.Threading.Timer( _ =>
		{
			lock ( snapshots )
			{
				peak = Math.Max( peak, snapshots.Sum( s => s.Store.FileBytes ) );
				peakBytes = Math.Max( peakBytes, snapshots.Sum( s => s.Store.Bytes ) );
			}
		}, null, 0, 20 );

		var total = Stopwatch.StartNew();
		try
		{
			foreach ( var (game, gen3, map) in runs )
			{
				var directory = Mcc.Game( game );
				Skip.If( directory is null, $"{game} isn't installed" );
				var snapshot = new Halo3Snapshot( directory, gen3 );
				lock ( snapshots ) snapshots.Add( snapshot );
				var clock = Stopwatch.StartNew();
				var result = snapshot.Take( Path.Combine( directory, "maps", map + ".map" ) );
				output.WriteLine( $"{map}: {clock.Elapsed.TotalSeconds:0.0} s, {result.ItemCount} items, {result.Failures.Count()} failed, store {snapshot.Store.Bytes / 1048576} MiB in {snapshot.Store.FileBytes / 1048576} MiB of files; every store {string.Join( " + ", snapshots.Select( s => s.Store.FileBytes / 1048576 ) )} MiB of files, {PageCache.Shared.Bytes / 1048576} MiB cached" );
			}
		}
		finally
		{
			// What stays once dropped pages are collected and their reuse delay is over.
			var settle = Stopwatch.StartNew();
			while ( settle.Elapsed.TotalSeconds < 20 )
			{
				GC.Collect();
				GC.WaitForPendingFinalizers();
				System.Threading.Thread.Sleep( 2000 );
			}
			output.WriteLine( $"settled: temp files {Blam.IO.ScratchMemory.ProcessFileBytes / 1048576} MiB, cached {PageCache.Shared.Bytes / 1048576} MiB" );
			lock ( snapshots )
			{
				peak = Math.Max( peak, snapshots.Sum( s => s.Store.FileBytes ) );
				output.WriteLine( $"total {total.Elapsed.TotalSeconds:0.0} s, peak temp files {peak / 1048576} MiB, peak page bytes {peakBytes / 1048576} MiB, gen2 GCs {GC.CollectionCount( 2 )}, budget {PageCache.Shared.Budget / 1048576} MiB, {PageCache.Shared.Evictions} evictions, process peak {Blam.IO.ScratchMemory.ProcessPeakFileBytes / 1048576} MiB" );
				foreach ( var snapshot in snapshots )
					snapshot.Dispose();
			}
		}
	}
}
