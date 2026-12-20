using Blam.Tests.Support;
using Blam.Vehicles;
using Xunit;
using Xunit.Abstractions;

namespace Blam.Tests.Tier2;

// The model animation graph's vehicle suspension as both vehicle readers give it: a ray per wheel marker and the frames of the nodes its animation moves.
[Trait( "Category", "Mcc" ), Collection( Tier2Settings.Collection )]
public sealed class VehicleSuspensionTests( ITestOutputHelper output )
{
	static HavokVehicleDefinition Read( string game, string map, string vehicle )
	{
		Tier2Settings.SkipUnlessEnabled();
		Skip.If( Mcc.Game( game ) is null, $"{game} isn't installed" );
		var path = Path.Combine( Mcc.MapsDirectory( game ), $"{map}.map" );
		if ( game == "halo3" )
		{
			using var store = new Halo3.ResourceStore();
			using var cache = Halo3.CacheFile.Open( path, Halo3.Gen3Game.Halo3, store );
			return Halo3.VehicleReader.Read( cache.TagsOf( "vehi" ).First( t => t.Path?.EndsWith( vehicle, StringComparison.OrdinalIgnoreCase ) == true ) );
		}
		var h2 = Halo2.CacheFile.Open( path );
		return Halo2.VehicleReader.Read( h2.Tags.First( t => t.Class == new TagClass( "vehi" ) && t.Path?.EndsWith( vehicle, StringComparison.OrdinalIgnoreCase ) == true ) );
	}

	[SkippableTheory]
	[InlineData( "halo3", "shrine", @"vehicles\warthog\warthog" )]
	[InlineData( "halo2", "shared", @"vehicles\warthog\warthog" )]
	public void WarthogWheelsFollowTheirSuspensionAnimations( string game, string map, string vehicle )
	{
		var def = Read( game, map, vehicle );
		Assert.Equal( 4, def.Suspensions.Count );
		foreach ( var s in def.Suspensions )
		{
			output.WriteLine( $"{s.Animation} marker {s.MarkerName} region {s.RegionName} offset {s.MassPointOffset} extension {s.FullExtensionGroundDepth} compression {s.FullCompressionGroundDepth}" );
			foreach ( var t in s.Tracks )
				output.WriteLine( $"  {t.NodeName}: frames {t.Translations.Length}, first {t.Translations[0]} {t.Rotations[0]}, last {t.Translations[^1]} {t.Rotations[^1]}" );
			Assert.True( def.FindMarker( s.MarkerName ) is { NodeIndex: 0 }, $"{s.MarkerName} isn't on the root node" );
			Assert.True( s.FullExtensionGroundDepth > s.FullCompressionGroundDepth );
			Assert.NotEmpty( s.Tracks );
		}
	}
}
