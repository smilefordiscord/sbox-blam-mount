using Blam.Halo3;
using Blam.Halo3.Tags;
using Blam.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace Blam.Tests.Tier2;

[Trait( "Category", "Mcc" )]
public sealed class VehicleBodyDump( ITestOutputHelper output )
{
	[SkippableFact]
	public void Dump()
	{
		Skip.IfNot( Environment.GetEnvironmentVariable( "BLAM_VEHTEL_EXPORT" ) == "1", "" );
		using var map = CacheFile.Open( Path.Combine( Mcc.MapsDirectory( "halo3" ), "sandbox.map" ) );
		foreach ( var (name, tagPath) in VehicleFixtures.Halo3Tags )
		{
			var tag = map.TagsOf( "vehi" ).First( t => string.Equals( t.Path?.Replace( ".vehi", "" ), tagPath, StringComparison.OrdinalIgnoreCase ) );
			var obj = new ObjectTag( tag );
			var hlmt = new ObjectModel( obj.Model );
			var render = new RenderModelTag( hlmt.RenderModel );
			var phmo = PhysicsModelTag.For( hlmt.PhysicsModel );
			var plan = PhysicsModelPlan.For( phmo, render );
			output.WriteLine( $"phmo mass {phmo.Mass}" );
			foreach ( var r in phmo.RigidBodies ) output.WriteLine( $"  rb node {r.Node} region {r.Region} perm {r.Permutation} motion {r.Motion} mass {r.Mass}" );
			output.WriteLine( name );
			foreach ( var b in plan.Bodies )
				output.WriteLine( $"  {b.Node} render {b.RenderNode} onbone {b.OnBone} bind {b.BindPosition} {b.BindRotation} motion {b.Motion} mass {b.Mass} com {b.CenterOfMass}" );
			foreach ( var j in plan.Joints ) output.WriteLine( $"  joint {j.Kind} {j.Name} {j.BodyA}-{j.BodyB} rigid {j.Rigid}" );
		}
	}
}
