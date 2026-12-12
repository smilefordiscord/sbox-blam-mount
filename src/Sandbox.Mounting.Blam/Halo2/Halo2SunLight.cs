using Blam.Halo2;
using Blam.Halo2.Tags;

namespace Sandbox.Mounting.Blam.Halo2;

// The sun of a Halo 2 scene: a directional light whose only job is its shadow map, which halo2_opaque reads for objects' shadows (on the level and on each other, themselves included).
// MCC draws each object's shadow along its own lightmap-sampled direction (shadow_dir = normalize(-n.x, -n.y, min(-n.z, -0.75))) into a shadow buffer and darkens the frame inside the object's bounds; here one directional light stands for them all, as the CE and Halo 3 mounts do (Halo1/ScenarioSceneLoader.BuildLighting, Halo3SunLight).
// Its direction comes from the BSPs' baked floor incident light (area- and directionality-weighted), so outdoor maps follow the sun while indoor/skylight maps like Ivory Tower, Midship and Warlock cast from overhead instead of a blocked sky sun.
static class Halo2SunLight
{
	public const string ObjectName = "sun";

	public static void Build( ScenarioTag scenario, IReadOnlyList<StructureBspTag> bsps )
	{
		var toLight = SunDirection( scenario, bsps );

		// Shadows fall at least 45 degrees below the horizontal, as the CE and Halo 3 mounts keep them (Halo 2 clamps shadow_dir.z to -0.75): a low sun would otherwise throw them across the level.
		var across = new Vector2( -toLight.x, -toLight.y );
		var length = across.Length;
		var travel = length < 0.707f
			? new Vector3( across.x, across.y, -MathF.Sqrt( MathF.Max( 0, 1 - length * length ) ) )
			: new Vector3( across.x * 0.707f / length, across.y * 0.707f / length, -0.707f );

		var go = new GameObject( true, ObjectName );
		go.Tags.Add( "halo2_sun" );
		// Overhead maps (Ivory Tower, Midship, Elongation) point nearly straight down, so avoid a degenerate LookAt up axis.
		go.WorldRotation = Rotation.LookAt( travel, MathF.Abs( travel.z ) > 0.99f ? Vector3.Forward : Vector3.Up );

		var directional = go.AddComponent<DirectionalLight>();
		// Next to black: the level's shadows are baked and not in the map, so a game's objects take the map's light from ObjectLightProbes, as Halo lights its objects (Borealis lights stock materials with the primary sun whatever its Contribution, and casts no cascades for a black one).
		directional.LightColor = new Color( 1e-4f, 1e-4f, 1e-4f );
		directional.Shadows = true;
		// As the CE and Halo 3 mounts: the default split (0.91) gives the last cascade everything from about 20 world units out, where a vehicle's shadow loses half its darkness.
		directional.ShadowCascadeSplitRatio = 0.85f;
		// Screen-space contact shadows trace the depth buffer, level included, whose shadows are baked.
		directional.ContactShadows = false;
	}

	// Direction toward the level's dominant baked light: the area- and directionality-weighted mean of upward-facing cluster surfaces' incident light, falling back to the first sky's sun light, else straight up.
	static Vector3 SunDirection( ScenarioTag scenario, IReadOnlyList<StructureBspTag> bsps )
	{
		var sum = System.Numerics.Vector3.Zero;
		foreach ( var bsp in bsps )
		{
			foreach ( var cluster in bsp.Clusters )
			{
				if ( cluster.IsEmpty || cluster.Positions is null || cluster.IncidentDirections is null )
					continue;

				var positions = cluster.Positions;
				var directions = cluster.IncidentDirections;
				foreach ( var part in cluster.Parts )
				{
					if ( !part.IsDrawn )
						continue;

					foreach ( var (a, b, c) in cluster.Triangles( part ) )
					{
						var cross = System.Numerics.Vector3.Cross( positions[b] - positions[a], positions[c] - positions[a] );
						var area = cross.Length();
						if ( area < 1e-6f || cross.Z / area < 0.5f )
							continue;

						var incident = (directions[a] + directions[b] + directions[c]) * (1f / 3f);
						var len = incident.Length();
						if ( len < 0.05f )
							continue;

						sum += incident * (area * len);
					}
				}
			}
		}

		if ( sum.LengthSquared() > 1e-6f )
			return (Vector3)System.Numerics.Vector3.Normalize( sum );

		var skyTag = scenario.Skies.FirstOrDefault( s => s is not null && s.Class == SkyTag.Class && s.Address != 0 );
		if ( skyTag is not null )
		{
			var data = skyTag.Cache.TagData;
			var rotation = data.F32( skyTag.Address + 0x80 );
			foreach ( var light in data.Elements( skyTag.Address + 0x78, 0x34 ) )
			{
				var yaw = data.F32( light + 0xC ) + rotation;
				var pitch = data.F32( light + 0x10 );
				return new Vector3( MathF.Cos( yaw ) * MathF.Cos( pitch ), MathF.Sin( yaw ) * MathF.Cos( pitch ), MathF.Sin( pitch ) );
			}
		}

		return Vector3.Up;
	}
}
