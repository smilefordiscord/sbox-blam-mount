using System.Numerics;
using Blam.Gen3;
using Blam.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace Blam.Tests.Tier2;

// Measures a map's lightmap sampler (managed bytes) and hashes a grid of object samples, to check sampler changes keep results. Runs only when BLAM_SAMPLER_REPORT=1 (BLAM_SAMPLER_MAP picks the map, default haloreach/forge_halo).
[Trait( "Category", "Mcc" )]
public sealed class LightmapSamplerReport( ITestOutputHelper output )
{
	[SkippableFact]
	public void Report()
	{
		Skip.IfNot( Environment.GetEnvironmentVariable( "BLAM_SAMPLER_REPORT" ) == "1", "set BLAM_SAMPLER_REPORT=1" );
		var parts = (Environment.GetEnvironmentVariable( "BLAM_SAMPLER_MAP" ) ?? "haloreach/forge_halo").Split( '/' );
		var game = Gen3Game.For( parts[0] );
		using var store = new ResourceStore();
		using var cache = CacheFile.Open( Path.Combine( Mcc.MapsDirectory( parts[0] ), parts[1] + ".map" ), game, store );
		GC.Collect();
		GC.WaitForPendingFinalizers();
		GC.Collect();
		var before = GC.GetTotalMemory( true );
		var sampler = LightmapSampler.For( cache );
		var after = GC.GetTotalMemory( true );
		var text = new System.Text.StringBuilder();
		var hits = 0;
		foreach ( var (min, max) in sampler.Extents )
		{
			for ( var y = 0; y <= 60; y++ )
			for ( var x = 0; x <= 60; x++ )
			{
				var p = new Vector3( min.X + (max.X - min.X) * x / 60f, min.Y + (max.Y - min.Y) * y / 60f, max.Z + 1 );
				if ( sampler.SampleObject( p, (max.Z - min.Z) / 10f ) is { } s )
				{
					hits++;
					text.Append( s.ToString() ).Append( '\n' );
				}
			}
		}
		var line = $"{parts[0]}/{parts[1]}: sampler {(after - before) / 1048576.0:F1} MB, {sampler.TriangleCount} triangles, {hits} hits, hash {Convert.ToHexString( System.Security.Cryptography.SHA1.HashData( System.Text.Encoding.UTF8.GetBytes( text.ToString() ) ) )[..12]}";
		output.WriteLine( line );
		File.AppendAllText( @"C:\Users\smile4\Desktop\sbox-blam-mount\scratch\sampler-report.txt", line + Environment.NewLine );
		GC.KeepAlive( sampler );
	}
}
