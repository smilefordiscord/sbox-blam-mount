namespace Sandbox.Mounting.Blam;

// Level collision that sound passes through: the sky's walls and ceiling (structure surfaces without a material) and invisible walls (player clip).
// s&box's acoustic simulation traces the physics world for reverb and occlusion; with the sky sealing the level, every map reads as one closed hall with a long tail, and an invisible wall muffles what's behind it.
// The default mixers' traces skip bodies tagged passaudio, so these triangles collide on a body of their own under that tag: players and projectiles still hit them.
static class AcousticCollision
{
	public const string Tag = "passaudio";

	// Halo's collision surface flag for invisible walls, the same bit in Halo CE, 2 and 3.
	public const int InvisibleFlag = 2;

	// Moves the triangles sound passes through out of a collision mesh, with their per-triangle surface data; returns them as their own mesh over the same vertices.
	public static (List<int> Indices, List<T> Surfaces) Split<T>( List<int> indices, List<T> surfaces, IReadOnlyList<bool> open )
	{
		var solidIndices = new List<int>( indices.Count );
		var solidSurfaces = new List<T>( surfaces.Count );
		var openIndices = new List<int>();
		var openSurfaces = new List<T>();
		for ( var t = 0; t < surfaces.Count; t++ )
		{
			var (toIndices, toSurfaces) = open[t] ? (openIndices, openSurfaces) : (solidIndices, solidSurfaces);
			toIndices.Add( indices[t * 3] );
			toIndices.Add( indices[t * 3 + 1] );
			toIndices.Add( indices[t * 3 + 2] );
			toSurfaces.Add( surfaces[t] );
		}

		indices.Clear();
		indices.AddRange( solidIndices );
		surfaces.Clear();
		surfaces.AddRange( solidSurfaces );
		return (openIndices, openSurfaces);
	}

	// Adds the collision sound passes through beside a level object, keeping its non-world tags so open surfaces aren't tagged world.
	public static void Add( GameObject level, Model open )
	{
		if ( open is null )
			return;

		var go = new GameObject( true, $"{level.Name} sound passes through" );
		foreach ( var tag in level.Tags.TryGetAll( false ) )
		{
			if ( tag != "world" )
				go.Tags.Add( tag );
		}
		go.Tags.Add( Tag );
		go.Tags.Add( LevelNavMesh.ExcludedTag );
		var collider = go.AddComponent<ModelCollider>();
		collider.Model = open;
		collider.Static = true;
	}
}
