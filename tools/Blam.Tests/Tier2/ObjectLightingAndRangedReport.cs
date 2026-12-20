using System.Text;
using Blam.Gen3;
using Blam.Gen3.Tags;
using Blam.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace Blam.Tests.Tier2;

// Lists Reach's ranged object functions with their curves and consumers, and the render models' volume samples (object-hit lighting); runs when BLAM_MCC_TESTS=1.
[Trait( "Category", "Mcc" )]
public sealed class ObjectLightingAndRangedReport( ITestOutputHelper output )
{
	const string Out = @"C:\Users\smile4\Desktop\sbox-blam-mount\scratch\rangedfn";

	static IEnumerable<string> Maps( string game, string fallback )
	{
		var dir = Mcc.MapsDirectory( game );
		if ( dir is null )
			return [];
		var names = (Environment.GetEnvironmentVariable( "BLAM_REPORT_MAPS_" + game.ToUpperInvariant() ) ?? fallback).Split( ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries );
		return names.Where( n => !n.StartsWith( "forge_halo -", StringComparison.OrdinalIgnoreCase ) ).Select( n => Path.Combine( dir, n + ".map" ) ).Where( File.Exists );
	}

	[SkippableFact]
	public void RangedFunctions()
	{
		Skip.IfNot( Environment.GetEnvironmentVariable( "BLAM_MCC_TESTS" ) == "1", "set BLAM_MCC_TESTS=1" );
		var sb = new StringBuilder();
		var seen = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		using var store = new ResourceStore();
		foreach ( var path in Maps( "haloreach", "20_sword_slayer,m35,m10,m70,m45,m50" ) )
		{
			using var cache = CacheFile.Open( path, Gen3Game.HaloReach, store );
			if ( !cache.HasTags )
				continue;
			var l = cache.Layouts.ObjectDefinition;
			var e = l.Element( "functions" );
			var a = l.Element( "attachments" );
			var rangeCurves = 0;
			var functions = 0;
			foreach ( var tag in cache.Tags.Where( ObjectTag.IsObject ) )
			{
				var raw = tag.Data.Block( l.Offset( "functions" ), e.Size );
				var set = new ObjectFunctionSet( tag );
				for ( var i = 0; i < raw.Count; i++ )
				{
					functions++;
					if ( set.Functions[i].Curve.IsRange )
						rangeCurves++;
				}
				for ( var i = 0; i < raw.Count; i++ )
				{
					var ranged = raw[i].StringId( 0x10 ) ?? "";
					if ( ranged.Length == 0 || !seen.Add( $"{tag.Path}.{tag.Class}#{i}" ) )
						continue;
					var f = set.Functions[i];
					var curve = f.Curve;
					sb.AppendLine( $"{Path.GetFileNameWithoutExtension( path )} {tag.Path}.{tag.Class}#{i}: import '{f.Import}' export '{f.Export}' ranged '{ranged}' scale by '{f.ScaleBy}' turn off '{f.TurnOffWith}' flags {f.Flags:X} min {f.MinValue}" );
					sb.AppendLine( $"  curve {curve} type {curve.Type} flags {curve.Flags:X} range {curve.IsRange} shape {curve.Shape} freq {curve.Frequency} phase {curve.Phase} curve min/max {curve.CurveMinimum}/{curve.CurveMaximum}" );
					sb.AppendLine( "  x=1: " + string.Join( ", ", new[] { 0f, 0.25f, 0.5f, 0.75f, 1f }.Select( y => $"y {y}: {curve.Evaluate( 1, y ):0.####}" ) ) );
					sb.AppendLine( "  bytes " + Convert.ToHexString( raw[i].Data( 0x18 ).ToArray() ) );
					foreach ( var other in set.Functions.Where( o => string.Equals( o.Import, f.Export, StringComparison.OrdinalIgnoreCase ) || string.Equals( o.ScaleBy, f.Export, StringComparison.OrdinalIgnoreCase ) ) )
						sb.AppendLine( $"  read by function '{other.Export}' (import '{other.Import}', scale by '{other.ScaleBy}', curve {other.Curve})" );
					foreach ( var at in tag.Data.Block( l.Offset( "attachments" ), a.Size ) )
					{
						var primary = at.StringId( a.Offset( "primary scale" ) ) ?? "";
						var secondary = at.StringId( a.Offset( "secondary scale" ) ) ?? "";
						if ( !string.Equals( primary, f.Export, StringComparison.OrdinalIgnoreCase ) && !string.Equals( secondary, f.Export, StringComparison.OrdinalIgnoreCase ) )
							continue;
						var type = at.Reference( 0 );
						var line = $"  attachment {type?.Path}.{type?.Class} marker '{at.StringId( a.Offset( "marker" ) )}' primary '{primary}' secondary '{secondary}'";
						if ( LightTag.IsLight( type ) )
						{
							var light = new LightTag( type );
							line += $" | light colour input '{light.ColorInput}' {light.Color}, intensity input '{light.IntensityInput}' {light.Intensity}";
						}
						sb.AppendLine( line );
					}
				}
			}
			sb.AppendLine( $"{Path.GetFileNameWithoutExtension( path )}: {functions} object functions, {rangeCurves} with a range curve" );
		}
		output.WriteLine( sb.ToString() );
		Directory.CreateDirectory( Out );
		File.WriteAllText( Path.Combine( Out, "ranged-report.txt" ), sb.ToString() );
	}

	// Render models' volume samples (Halo 3 mode +0x1B4, Reach +0x24C; 0x150 each: a point and 81 transfer floats) and the occlusion factor the first transfer term gives.
	[SkippableFact]
	public void VolumeSamples()
	{
		Skip.IfNot( Environment.GetEnvironmentVariable( "BLAM_MCC_TESTS" ) == "1", "set BLAM_MCC_TESTS=1" );
		var sb = new StringBuilder();
		using var store = new ResourceStore();
		foreach ( var (game, maps, offset) in new[] { ("halo3", "guardian,sandtrap,110_hc,030_outskirts", 0x1B4), ("halo3odst", "h100,l200", 0x1B4), ("haloreach", "20_sword_slayer,m35,m10,m70", 0x24C) } )
		{
			foreach ( var path in Maps( game, maps ) )
			{
				using var cache = CacheFile.Open( path, Gen3Game.For( game ), store );
				if ( !cache.HasTags )
					continue;
				int models = 0, withSamples = 0;
				foreach ( var tag in cache.Tags.Where( t => t.Class == new TagClass( "mode" ) ) )
				{
					models++;
					var samples = tag.Data.Block( offset, 0x150 );
					if ( samples.Count == 0 )
						continue;
					withSamples++;
					var factors = samples.Select( s => s.F32( 0xC ) * 3.545f ).ToList();
					sb.AppendLine( $"{game}/{Path.GetFileNameWithoutExtension( path )} {tag.Path}: {samples.Count} samples, first {Fmt( samples[0] )}, factor {factors.Min():0.###}..{factors.Max():0.###}" );
					var parsed = new RenderModelTag( tag ).VolumeSamples();
					Assert.Equal( samples.Count, parsed.Length );
					var atSamples = parsed.Select( p => ObjectHitLighting.Occlusion( parsed, p.Position ) ).ToList();
					sb.AppendLine( $"  occlusion at the samples (clamped 0.1..1): {string.Join( " ", atSamples.Select( o => o?.ToString( "0.##" ) ?? "-" ) )}" );
					foreach ( var p in parsed.OrderBy( p => p.Position.Z ).ThenBy( p => p.Position.X ) )
						sb.AppendLine( $"    ({p.Position.X:0.##},{p.Position.Y:0.##},{p.Position.Z:0.##}) t0 {p.Transfer:0.###}" );
				}
				sb.AppendLine( $"{game}/{Path.GetFileNameWithoutExtension( path )}: {withSamples} of {models} render models with volume samples" );
			}
		}
		output.WriteLine( sb.ToString() );
		Directory.CreateDirectory( Out );
		File.WriteAllText( Path.Combine( Out, "volume-samples.txt" ), sb.ToString() );
	}

	static string Fmt( TagView s ) => $"({s.F32( 0 ):0.###},{s.F32( 4 ):0.###},{s.F32( 8 ):0.###}) t {string.Join( " ", Enumerable.Range( 0, 4 ).Select( k => s.F32( 0xC + 4 * k ).ToString( "0.###" ) ) )}";
}
