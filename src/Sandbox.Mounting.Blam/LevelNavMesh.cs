namespace Sandbox.Mounting.Blam;

// s&box's navmesh leaves out bodies tagged nonav: level helpers nobody walks on (sky walls, water volumes) would otherwise stretch its bounds over the whole sky, Reach forge_halo's to ~830k tiles.
static class LevelNavMesh
{
	public const string ExcludedTag = "nonav";

	// Room kept around the safe zones, in world units, so ground at their edges still gets navmesh.
	const float MarginWu = 2f;

	// The space a multiplayer level lets players live in, its scenario safe zones grown by a margin, in inches; null for levels without any (campaign).
	public static BBox? PlayableBounds( IReadOnlyList<global::Blam.KillVolumeBox> safeZones )
	{
		if ( safeZones.Count == 0 )
			return null;

		var min = new System.Numerics.Vector3( float.MaxValue );
		var max = new System.Numerics.Vector3( float.MinValue );
		foreach ( var zone in safeZones )
		{
			for ( var i = 0; i < 8; i++ )
			{
				var corner = zone.Position
					+ zone.Forward * ((i & 1) != 0 ? zone.Extents.X : 0f)
					+ zone.Left * ((i & 2) != 0 ? zone.Extents.Y : 0f)
					+ zone.Up * ((i & 4) != 0 ? zone.Extents.Z : 0f);
				min = System.Numerics.Vector3.Min( min, corner );
				max = System.Numerics.Vector3.Max( max, corner );
			}
		}

		var scale = global::Blam.WorldUnits.SboxScale;
		var margin = new Vector3( MarginWu );
		return new BBox( (new Vector3( min.X, min.Y, min.Z ) - margin) * scale, (new Vector3( max.X, max.Y, max.Z ) + margin) * scale );
	}

	// Splits collision triangles into those touching the playable space and the rest, which go on a body tagged nonav so the navmesh's bounds stay on the playable space (forge_halo's shared BSP spans 665k inches); null when none are outside.
	public static (List<int> Near, List<string> NearMaterials, List<int> Far, List<string> FarMaterials)? Split( List<Vector3> vertices, List<int> indices, List<string> materials, BBox bounds )
	{
		var near = new List<int>( indices.Count );
		var nearMaterials = new List<string>( materials.Count );
		var far = new List<int>();
		var farMaterials = new List<string>();
		for ( int t = 0, i = 0; i + 2 < indices.Count; t++, i += 3 )
		{
			var (a, b, c) = (vertices[indices[i]], vertices[indices[i + 1]], vertices[indices[i + 2]]);
			var min = Vector3.Min( a, Vector3.Min( b, c ) );
			var max = Vector3.Max( a, Vector3.Max( b, c ) );
			var touches = min.x <= bounds.Maxs.x && max.x >= bounds.Mins.x && min.y <= bounds.Maxs.y && max.y >= bounds.Mins.y && min.z <= bounds.Maxs.z && max.z >= bounds.Mins.z;
			var (list, mats) = touches ? (near, nearMaterials) : (far, farMaterials);
			list.Add( indices[i] );
			list.Add( indices[i + 1] );
			list.Add( indices[i + 2] );
			mats.Add( materials[t] );
		}
		return far.Count == 0 ? null : (near, nearMaterials, far, farMaterials);
	}
}
