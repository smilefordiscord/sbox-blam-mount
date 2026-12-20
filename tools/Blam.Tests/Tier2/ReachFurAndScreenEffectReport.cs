using System.Text;
using Blam.Gen3;
using Blam.Gen3.Tags;
using Blam.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace Blam.Tests.Tier2;

// Inspects Reach rmfs/rmfu tag usage and Gen3 sefc camera/owner flags across MCC maps; runs when BLAM_MCC_TESTS=1.
[Trait( "Category", "Mcc" )]
public sealed class ReachFurAndScreenEffectReport( ITestOutputHelper output )
{
	[SkippableFact]
	public void InspectReachFurStencilAndGen3ScreenEffectFlags()
	{
		Skip.IfNot( Environment.GetEnvironmentVariable( "BLAM_MCC_TESTS" ) == "1", "set BLAM_MCC_TESTS=1" );

		var reachDir = Mcc.MapsDirectory( "haloreach" );
		Skip.If( reachDir is null, "MCC haloreach maps not found" );

		var sb = new StringBuilder();
		var furStencilMaps = new SortedDictionary<string, List<string>>( StringComparer.OrdinalIgnoreCase );
		var furStencilModels = new SortedSet<string>( StringComparer.OrdinalIgnoreCase );
		var reachFlaggedSefc = new SortedDictionary<string, (uint Flags, int Maps)>( StringComparer.OrdinalIgnoreCase );

		using ( var store = new ResourceStore() )
		{
			foreach ( var path in Directory.EnumerateFiles( reachDir, "*.map" ).Order() )
			{
				var name = Path.GetFileNameWithoutExtension( path );
				if ( name.StartsWith( "forge_halo -", StringComparison.OrdinalIgnoreCase ) || name is "shared" or "campaign" or "mainmenu" )
					continue;

				using var cache = CacheFile.Open( path, Gen3Game.HaloReach, store );
				if ( !cache.HasTags )
					continue;

				var mapFurTags = new List<string>();
				foreach ( var tag in cache.Tags )
				{
					if ( tag.Address == 0 )
						continue;
					var cls = tag.Class.ToString();
					if ( cls == "rmfs" )
					{
						var rm = ShaderTag.Get( tag );
						Assert.NotNull( rm );
						Assert.Equal( "fur_stencil", rm.Kind );
						var mapped = Gen3MaterialModes.Map( rm ).ToList();
						Assert.NotEmpty( mapped );
						foreach ( var (category, option, match) in mapped )
							Assert.Equal( Gen3MaterialMatch.Native, match );
						var mapPath = rm.Texture( "alpha_test_map" )?.Bitmap?.Path ?? "-";
						mapFurTags.Add( $"{tag.Path} (options: {string.Join( ", ", mapped.Select( o => $"{o.Category}={o.Option}" ) )}; alpha_test_map={mapPath})" );
					}
					else if ( cls == "mode" )
					{
						var model = new RenderModelTag( tag );
						if ( model.Materials.Any( m => m?.Class.ToString() is "rmfs" or "rmfu" ) )
						{
							var mats = string.Join( ", ", model.Materials.Where( m => m is not null ).Select( m => $"{m.Class}:{m.Path}" ) );
							furStencilModels.Add( $"{name} | {tag.Path} -> [{mats}]" );
						}
					}
					else if ( cls == "sefc" )
					{
						var sefc = new ScreenEffectTag( tag );
						for ( var i = 0; i < sefc.Effects.Count; i++ )
						{
							var e = sefc.Effects[i];
							if ( (e.Flags & 0x5C) == 0 )
								continue;
							var key = $"{tag.Path}[{i}]";
							var count = reachFlaggedSefc.TryGetValue( key, out var prev ) ? prev.Maps + 1 : 1;
							reachFlaggedSefc[key] = (e.Flags, count);
						}
					}
				}

				if ( mapFurTags.Count > 0 )
					furStencilMaps[name] = mapFurTags;
			}
		}

		sb.AppendLine( $"Reach maps with rmfs ({furStencilMaps.Count}):" );
		foreach ( var (map, tags) in furStencilMaps )
		{
			foreach ( var t in tags )
				sb.AppendLine( $"  {map}: {t}" );
		}

		sb.AppendLine( $"Reach models using rmfs/rmfu ({furStencilModels.Count}):" );
		foreach ( var m in furStencilModels )
			sb.AppendLine( $"  {m}" );

		sb.AppendLine( $"Reach sefc elements with camera/owner flags (0x5C) ({reachFlaggedSefc.Count}):" );
		foreach ( var (key, info) in reachFlaggedSefc )
			sb.AppendLine( $"  {key}: flags=0x{info.Flags:X4} ({info.Maps} maps)" );

		foreach ( var (ident, game) in new[] { ("halo3", Gen3Game.Halo3), ("halo3odst", Gen3Game.Halo3Odst) } )
		{
			var dir = Mcc.MapsDirectory( ident );
			if ( dir is null )
				continue;
			var flagged = new SortedDictionary<string, (uint Flags, int Maps)>( StringComparer.OrdinalIgnoreCase );
			using var store = new ResourceStore();
			foreach ( var path in Directory.EnumerateFiles( dir, "*.map" ).Order() )
			{
				var name = Path.GetFileNameWithoutExtension( path );
				if ( name.StartsWith( "forge_halo -", StringComparison.OrdinalIgnoreCase ) || name is "shared" or "campaign" or "mainmenu" )
					continue;
				using var cache = CacheFile.Open( path, game, store );
				if ( !cache.HasTags )
					continue;
				foreach ( var tag in cache.Tags )
				{
					if ( tag.Address == 0 || tag.Class != ScreenEffectTag.Class )
						continue;
					var sefc = new ScreenEffectTag( tag );
					for ( var i = 0; i < sefc.Effects.Count; i++ )
					{
						var e = sefc.Effects[i];
						if ( !e.FirstPersonOnly && !e.ThirdPersonOnly )
							continue;
						var key = $"{tag.Path}[{i}]";
						var count = flagged.TryGetValue( key, out var prev ) ? prev.Maps + 1 : 1;
						flagged[key] = (e.Flags, count);
					}
				}
			}
			sb.AppendLine( $"{ident} sefc elements with FirstPersonOnly/ThirdPersonOnly ({flagged.Count}):" );
			foreach ( var (key, info) in flagged )
				sb.AppendLine( $"  {key}: flags=0x{info.Flags:X4} ({info.Maps} maps)" );
		}

		output.WriteLine( sb.ToString() );
		Assert.NotEmpty( furStencilMaps );
		Assert.NotEmpty( reachFlaggedSefc );
	}
}
