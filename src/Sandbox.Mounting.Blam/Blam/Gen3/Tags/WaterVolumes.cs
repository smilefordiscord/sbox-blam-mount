using System.Collections.Generic;

namespace Blam.Gen3.Tags;

using Vector3 = System.Numerics.Vector3;
using Vector4 = System.Numerics.Vector4;

// The water physics volumes the camera can be under: each BSP's structure design (scnr +0x18 bsp element +0x10, sddt) water instances (+0x34, 0x2C: i16 group, +0x14 planes as normal and distance) inside all of whose planes a point is underwater, the group (+0x28 names) picking the sky atmosphere's underwater setting (skya +0x40, 0x14: name, murkiness, colour) or Halo 3's default murkiness 0.8 and colour (0.1, 0.2, 0.12).
public sealed class WaterVolumes
{
	public sealed record Volume( IReadOnlyList<Vector4> Planes, float Murkiness, Vector3 Color )
	{
		internal Vector3 FlowVelocityValue { get; init; }

		internal Vector3 FlowVelocity() => FlowVelocityValue;
	}

	public const float DefaultMurkiness = 0.8f;
	public static readonly Vector3 DefaultColor = new( 0.1f, 0.2f, 0.12f );

	public IReadOnlyList<Volume> Volumes { get; }

	public WaterVolumes( CacheFile cache, uint? bspMask = null, uint? designMask = null )
	{
		var volumes = new List<Volume>();
		var scenario = cache?.Scenario?.Data ?? default;
		if ( !scenario.IsNull )
		{
			var at = cache.Game.Offsets.Scenario;
			var settings = new Dictionary<string, (float Murkiness, Vector3 Color)>();
			var atgf = at.AtmosphereGlobals >= 0 ? scenario.Reference( at.AtmosphereGlobals ) : null;
			if ( atgf is not null && !atgf.Data.IsNull )
			{
				foreach ( var u in atgf.Data.Block( 0x24, 0x14 ) )
					settings.TryAdd( u.StringId( 0x00 ) ?? "", (u.F32( 0x04 ), u.Vec3( 0x08 )) );
			}
			var skya = scenario.Reference( at.SkyParameters );
			if ( skya is not null && !skya.Data.IsNull )
			{
				foreach ( var u in skya.Data.Block( at.AtmosphereGlobals >= 0 ? 0x38 : 0x40, 0x14 ) )
					settings.TryAdd( u.StringId( 0x00 ) ?? "", (u.F32( 0x04 ), u.Vec3( 0x08 )) );
			}

			void ReadDesign( TagEntry design )
			{
				if ( design is null || design.Data.IsNull )
					return;

				var groups = new List<string>();
				foreach ( var g in design.Data.Block( at.WaterGroups, 0x4 ) )
					groups.Add( g.StringId( 0x00 ) ?? "" );

				foreach ( var instance in design.Data.Block( at.WaterInstances, at.WaterInstanceSize ) )
				{
					var planes = new List<Vector4>();
					foreach ( var p in instance.Block( at.WaterInstancePlanes, 0x10 ) )
						planes.Add( new Vector4( p.Vec3( 0x00 ), p.F32( 0x0C ) ) );
					if ( planes.Count == 0 )
						continue;

					var group = instance.I16( 0x00 );
					var name = group >= 0 && group < groups.Count ? groups[group] : "";
					var (murkiness, color) = settings.TryGetValue( name, out var setting ) ? setting : (DefaultMurkiness, DefaultColor);
					if ( at.WaterInstanceFogMurkiness >= 0 && at.WaterInstanceFogColor >= 0 )
					{
						var instMurkiness = instance.F32( at.WaterInstanceFogMurkiness );
						if ( instMurkiness > 0 )
						{
							murkiness = instMurkiness;
							color = instance.Vec3( at.WaterInstanceFogColor );
						}
					}
					volumes.Add( new Volume( planes, murkiness, color ) { FlowVelocityValue = instance.Vec3( 0x04 ) } );
				}
			}

			if ( at.StructureDesigns >= 0 )
			{
				var designs = scenario.Block( at.StructureDesigns, at.StructureDesignSize );
				for ( var i = 0; i < designs.Count; i++ )
				{
					if ( designMask is { } mask && (i >= 32 || (mask & 1u << i) == 0) )
						continue;
					ReadDesign( designs[i].Reference( 0 ) );
				}
			}
			else if ( at.StructureBspDesign >= 0 )
			{
				var bsps = scenario.Block( at.StructureBsps, at.StructureBspSize );
				for ( var i = 0; i < bsps.Count; i++ )
				{
					if ( bspMask is { } mask && (i >= 32 || (mask & 1u << i) == 0) )
						continue;
					ReadDesign( bsps[i].Reference( at.StructureBspDesign ) );
				}
			}
		}
		Volumes = volumes;
	}

	// The volume containing p (world units), or null.
	public Volume At( Vector3 p )
	{
		foreach ( var volume in Volumes )
		{
			var inside = true;
			foreach ( var plane in volume.Planes )
			{
				if ( plane.X * p.X + plane.Y * p.Y + plane.Z * p.Z - plane.W > 0 )
				{
					inside = false;
					break;
				}
			}
			if ( inside )
				return volume;
		}
		return null;
	}
}
