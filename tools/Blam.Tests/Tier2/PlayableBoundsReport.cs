using System.Numerics;
using System.Text;
using Blam.Gen3;
using Blam.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace Blam.Tests.Tier2;

// Prints each Gen3 map's safe zone and soft-kill ceiling bounds, to choose the navmesh bound. Runs only when BLAM_PLAYABLE_BOUNDS=1.
[Trait( "Category", "Mcc" )]
public sealed class PlayableBoundsReport( ITestOutputHelper output )
{
	[SkippableFact]
	public void Report()
	{
		Skip.IfNot( Environment.GetEnvironmentVariable( "BLAM_PLAYABLE_BOUNDS" ) == "1", "set BLAM_PLAYABLE_BOUNDS=1" );
		var sb = new StringBuilder();
		foreach ( var (ident, game) in new[] { ("haloreach", Gen3Game.HaloReach), ("halo3", Gen3Game.Halo3), ("halo3odst", Gen3Game.Halo3Odst) } )
		{
			var dir = Mcc.MapsDirectory( ident );
			if ( dir is null )
				continue;
			using var store = new ResourceStore();
			foreach ( var path in Directory.EnumerateFiles( dir, "*.map" ).Order() )
			{
				var name = Path.GetFileNameWithoutExtension( path );
				if ( name.StartsWith( "forge_halo -", StringComparison.OrdinalIgnoreCase ) || name is "shared" or "campaign" or "mainmenu" )
					continue;
				try
				{
					using var cache = CacheFile.Open( path, game, store );
					if ( !cache.HasTags )
						continue;
					var kv = KillVolumes.Read( cache );
					var safe = Box( kv.SafeZones.SelectMany( Corners ) );
					var soft = Box( kv.SoftKillTriangles.SelectMany( t => new[] { t.V0, t.V1, t.V2 } ) );
					var kill = Box( kv.Volumes.SelectMany( Corners ) );
					sb.AppendLine( $"{ident}/{name}: safe {kv.SafeZones.Count} {safe} | soft {kv.SoftKillTriangles.Count} {soft} | kill {kv.Volumes.Count} {kill} | abyss {kv.AbyssZ}" );
				}
				catch ( Exception e )
				{
					sb.AppendLine( $"{ident}/{name}: {e.GetType().Name} {e.Message}" );
				}
			}
		}
		output.WriteLine( sb.ToString() );
		File.WriteAllText( @"C:\Users\smile4\Desktop\sbox-blam-mount\scratch\playable-bounds.txt", sb.ToString() );
	}

	static IEnumerable<Vector3> Corners( global::Blam.KillVolumeBox b )
	{
		for ( var i = 0; i < 8; i++ )
			yield return b.Position + b.Forward * ((i & 1) != 0 ? b.Extents.X : 0) + b.Left * ((i & 2) != 0 ? b.Extents.Y : 0) + b.Up * ((i & 4) != 0 ? b.Extents.Z : 0);
	}

	static string Box( IEnumerable<Vector3> points )
	{
		var min = new Vector3( float.MaxValue );
		var max = new Vector3( float.MinValue );
		var any = false;
		foreach ( var p in points )
		{
			min = Vector3.Min( min, p );
			max = Vector3.Max( max, p );
			any = true;
		}
		if ( !any )
			return "-";
		var s = max - min;
		return $"[{min.X:F0},{min.Y:F0},{min.Z:F0}]..[{max.X:F0},{max.Y:F0},{max.Z:F0}] size {s.X:F0}x{s.Y:F0}x{s.Z:F0}";
	}
}
