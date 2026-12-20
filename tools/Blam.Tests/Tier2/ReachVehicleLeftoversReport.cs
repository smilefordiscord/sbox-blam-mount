using System.Text;
using Blam.Gen3;
using Blam.Gen3.Tags;
using Blam.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace Blam.Tests.Tier2;

// Prints the Reach tag data behind the vehicle leftovers: seat acceleration springs, blend screen rates, EMP times, the space fighter look block and EMP damage effects. Runs only when BLAM_REACH_VEHICLE_REPORT=1.
[Trait( "Category", "Mcc" )]
public sealed class ReachVehicleLeftoversReport( ITestOutputHelper output )
{
	// forge_halo's vehicles as the reader gives them: lean springs, eased screens, EMP times and the Sabre's look block.
	[SkippableFact]
	public void ForgeHaloVehiclesCarryTheLeftovers()
	{
		var dir = Mcc.MapsDirectory( "haloreach" );
		Skip.If( dir is null || Environment.GetEnvironmentVariable( "BLAM_MCC_TESTS" ) != "1", "set BLAM_MCC_TESTS=1 with Reach installed" );
		var path = Path.Combine( dir, "forge_halo.map" );
		Skip.IfNot( File.Exists( path ), "forge_halo.map missing" );
		using var store = new ResourceStore();
		using var cache = CacheFile.Open( path, Gen3Game.HaloReach, store );
		var tags = cache.TagsOf( "vehi" ).Where( t => t.Address != 0 ).GroupBy( t => Path.GetFileName( t.Path.Replace( '/', '\\' ) ) ).ToDictionary( g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase );
		var ghost = VehicleReader.Read( tags["ghost"] );
		Assert.Equal( 3f, ghost.EmpDisabledTime );
		Assert.NotNull( ghost.SeatAcceleration?.Forward );
		Assert.Equal( 5.5f, ghost.SeatAcceleration.Forward.InputScale );
		Assert.Equal( 10f, ghost.SeatAcceleration.Forward.VelocityLimit );
		var lean = Assert.Single( ghost.BlendScreens, s => s.YawSource == Blam.Vehicles.HavokBlendSource.AccelerationYaw );
		Assert.Equal( Blam.Vehicles.HavokBlendSource.AccelerationPitch, lean.PitchSource );
		Assert.Equal( 2, lean.WeightSource );
		Assert.Equal( 0.66f, ghost.BlendScreens.Single( s => s.Label == "steering" ).InterpolationRate, 4 );
		var falcon = VehicleReader.Read( tags["falcon"] );
		Assert.All( falcon.BlendScreens.Where( s => s.Label is "steering" or "throttle" ), s => Assert.Equal( 0.05f, s.InterpolationRate, 4 ) );
		Assert.Equal( 4f, VehicleReader.Read( tags["banshee"] ).EmpDisabledTime );
		var look = VehicleReader.Read( tags["sabre"] ).SpaceFighter?.Look;
		Assert.NotNull( look );
		Assert.Equal( 2.0944f, look.RollRate, 4 );
		Assert.Equal( 0.01f, look.AutoLevelDelay, 4 );
		Assert.Equal( 1.5f, look.AutoLevelSpringK, 4 );
		output.WriteLine( $"ghost screens: {string.Join( ", ", ghost.BlendScreens.Select( s => $"{s.Label} {s.YawSource}/{s.PitchSource} w{s.WeightSource} r{s.InterpolationRate}" ) )}" );
	}

	[SkippableFact]
	public void Report()
	{
		Skip.IfNot( Environment.GetEnvironmentVariable( "BLAM_REACH_VEHICLE_REPORT" ) == "1", "set BLAM_REACH_VEHICLE_REPORT=1" );
		var dir = Mcc.MapsDirectory( "haloreach" );
		Skip.If( dir is null, "Reach isn't installed" );
		var sb = new StringBuilder();
		var seen = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		using var store = new ResourceStore();
		foreach ( var name in new[] { "forge_halo", "m45", "m10", "m35" } )
		{
			var path = Path.Combine( dir, name + ".map" );
			if ( !File.Exists( path ) ) continue;
			using var cache = CacheFile.Open( path, Gen3Game.HaloReach, store );
			sb.AppendLine( $"== {name}" );
			foreach ( var tag in cache.TagsOf( "vehi" ) )
			{
				if ( tag.Address == 0 || !seen.Add( tag.Path ) ) continue;
				var d = tag.Data;
				sb.AppendLine( $"-- {tag.Path}: emp disabled time {d.F32( 0x458 )}, effect {d.Reference( 0x45C )?.Path}" );
				Acceleration( sb, "unit", d.Reference( 0x2B4 ) );
				foreach ( var seat in d.Block( 0x444, 0x12C ) )
					if ( seat.Reference( 0x28 ) is { } seatAcceleration ) Acceleration( sb, $"seat {seat.StringId( 0x4 )}", seatAcceleration );
				if ( d.Block( 0x56C, 0xC4 ) is { Count: > 0 } space )
				{
					var b = space[0];
					sb.Append( "   space fighter 0x5C..0xB0:" );
					for ( var o = 0x5C; o <= 0xB0; o += 4 ) sb.Append( $" {o:X}={b.F32( o ):G6}" );
					sb.AppendLine( $" flags A8={b.U32( 0xA8 ):X}" );
				}
				if ( new ObjectTag( tag ).Model is { Address: not 0 } model && new ObjectModel( model ).Animation is { Address: not 0 } graph )
				{
					var functions = graph.Data.Block( 0x30, 0x18 );
					foreach ( var s in graph.Data.Block( 0xA0, 0x2C ) )
						sb.AppendLine( $"   screen {s.StringId( 0 )}: flags {s.I32( 0x4 ):X} weight {s.F32( 0x8 )} rate {s.F32( 0xC )} yaw {s.U16( 0x12 )} pitch {s.U16( 0x14 )} weightsrc {s.U16( 0x16 )} fns {s.StringId( 0x18 )}/{s.StringId( 0x1C )}/{s.StringId( 0x20 )} weightfn {s.I16( 0x24 )} of {functions.Count}" );
				}
			}
			foreach ( var tag in cache.TagsOf( "jpt!" ) )
			{
				if ( tag.Address == 0 || !seen.Add( tag.Path ) ) continue;
				var d = tag.Data;
				var flags = d.U32( 0x18 );
				if ( d.U16( 0x10 ) == 3 || (flags & (1u << 10)) != 0 || (flags & (1u << 18)) != 0 )
					sb.AppendLine( $"jpt {tag.Path}: side effect {d.U16( 0x10 )} flags {flags:X} emp radius {d.F32( 0x94 )}" );
			}
		}
		output.WriteLine( sb.ToString() );
		Directory.CreateDirectory( @"C:\Users\smile4\Desktop\sbox-blam-mount\scratch\reach-vehicle-leftovers" );
		File.WriteAllText( @"C:\Users\smile4\Desktop\sbox-blam-mount\scratch\reach-vehicle-leftovers\report.txt", sb.ToString() );
	}

	// A seat acceleration tag: its 0x48-byte spring block at +0 and the three axis indices at +0xC.
	static void Acceleration( StringBuilder sb, string owner, TagEntry tag )
	{
		if ( tag is not { Address: not 0 } ) return;
		var d = tag.Data;
		sb.AppendLine( $"   {owner} acceleration {tag.Class} {tag.Path}: axes {d.I16( 0xC )} {d.I16( 0xE )} {d.I16( 0x10 )}" );
		var springs = d.Block( 0x0, 0x48 );
		for ( var i = 0; i < springs.Count; i++ )
		{
			var s = springs[i];
			sb.Append( $"     spring {i}:" );
			foreach ( var o in new[] { 0x0, 0x4, 0x8, 0xC, 0x24, 0x28, 0x2C, 0x44 } ) sb.Append( $" {o:X}={s.F32( o ):G6}" );
			sb.AppendLine( $" fn10 {Hex( s.Data( 0x10 ) )} fn30 {Hex( s.Data( 0x30 ) )}" );
		}
	}

	static string Hex( ReadOnlySpan<byte> bytes ) => bytes.Length == 0 ? "-" : Convert.ToHexString( bytes[..Math.Min( bytes.Length, 48 )] );
}
