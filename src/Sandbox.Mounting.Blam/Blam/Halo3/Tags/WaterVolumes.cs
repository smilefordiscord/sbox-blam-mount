using System.Collections.Generic;

namespace Blam.Halo3.Tags;

using Vector3 = System.Numerics.Vector3;
using Vector4 = System.Numerics.Vector4;

// Where a game keeps the structure design (sddt) water fields; Halo 3's by default.
public sealed record WaterVolumesOffsets
{
	public int Groups { get; init; } = 0x28;
	public int Instances { get; init; } = 0x34;
	public int InstanceSize { get; init; } = 0x2C;
	public int InstancePlanes { get; init; } = 0x14;

	// An instance's own fog colour and murkiness (Reach), -1 where only the sky atmosphere has them.
	public int InstanceFogColor { get; init; } = -1;
	public int InstanceFogMurkiness { get; init; } = -1;

	// The sky atmosphere's underwater settings (skya, 0x14: name, murkiness, colour), -1 where it has none.
	public int SkyUnderwater { get; init; } = 0x40;
}

// The water physics volumes the camera can be under: each BSP's structure design (scnr +0x18 bsp element +0x10, sddt; Reach a block of its own at +0x5C) water instances (+0x34, 0x2C: i16 group, +0x14 planes as normal and distance) inside all of whose planes a point is underwater, the group (+0x28 names) picking the sky atmosphere's underwater setting (skya +0x40, 0x14: name, murkiness, colour) or Halo 3's default murkiness 0.8 and colour (0.1, 0.2, 0.12).
// Reach's instances (0x54) carry their own fog colour and murkiness, used where they're set.
public sealed class WaterVolumes
{
	public sealed record Volume( IReadOnlyList<Vector4> Planes, float Murkiness, Vector3 Color );

	public const float DefaultMurkiness = 0.8f;
	public static readonly Vector3 DefaultColor = new( 0.1f, 0.2f, 0.12f );

	public IReadOnlyList<Volume> Volumes { get; }

	public WaterVolumes( CacheFile cache )
	{
		var volumes = new List<Volume>();
		var scenario = cache?.Scenario?.Data ?? default;
		if ( !scenario.IsNull )
		{
			var at = cache.Game.Offsets.Scenario;
			var water = cache.Game.Offsets.WaterVolumes;
			var settings = new Dictionary<string, (float Murkiness, Vector3 Color)>();
			var skya = scenario.Reference( at.SkyParameters );
			if ( skya is not null && !skya.Data.IsNull && water.SkyUnderwater >= 0 )
			{
				foreach ( var u in skya.Data.Block( water.SkyUnderwater, 0x14 ) )
					settings.TryAdd( u.StringId( 0x00 ) ?? "", (u.F32( 0x04 ), u.Vec3( 0x08 )) );
			}

			foreach ( var entry in scenario.Block( at.StructureDesigns, at.StructureDesignSize ) )
			{
				var design = entry.Reference( at.StructureDesign );
				if ( design is null || design.Data.IsNull )
					continue;

				var groups = new List<string>();
				foreach ( var g in design.Data.Block( water.Groups, 0x4 ) )
					groups.Add( g.StringId( 0x00 ) ?? "" );

				foreach ( var instance in design.Data.Block( water.Instances, water.InstanceSize ) )
				{
					var planes = new List<Vector4>();
					foreach ( var p in instance.Block( water.InstancePlanes, 0x10 ) )
						planes.Add( new Vector4( p.Vec3( 0x00 ), p.F32( 0x0C ) ) );
					if ( planes.Count == 0 )
						continue;

					var group = instance.I16( 0x00 );
					var name = group >= 0 && group < groups.Count ? groups[group] : "";
					var (murkiness, color) = settings.TryGetValue( name, out var setting ) ? setting : (DefaultMurkiness, DefaultColor);
					if ( water.InstanceFogMurkiness >= 0 && instance.F32( water.InstanceFogMurkiness ) > 0 )
						(murkiness, color) = (instance.F32( water.InstanceFogMurkiness ), instance.Vec3( water.InstanceFogColor ));
					volumes.Add( new Volume( planes, murkiness, color ) );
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
