namespace Sandbox.Mounting.Blam;

// Level collision that bipeds, props and vehicles move through but shots hit: Halo 3 instances without the collidable flag (bushes, roots, camo netting), which get no Havok shape but stay in Halo's collision tests.
// Sandbox's nocollide_props tag does exactly that: it ignores every tag by default (players, props, ragdolls) and collides with bullet traces; the mount's own projectile traces filter by tag and hit it.
public static class WalkThroughCollision
{
	public const string Tag = "nocollide_props";

	// Adds the walk-through collision beside a level object, keeping its non-world tags (its BSP's, for zone set switching).
	public static void Add( GameObject level, Model model )
	{
		if ( model is null )
			return;

		var go = new GameObject( true, $"{level.Name} walk through" );
		foreach ( var tag in level.Tags.TryGetAll( false ) )
		{
			if ( tag != "world" )
				go.Tags.Add( tag );
		}
		go.Tags.Add( Tag );
		var collider = go.AddComponent<ModelCollider>();
		collider.Model = model;
		collider.Static = true;
	}

	public static bool IsWalkThrough( in SceneTraceResult hit ) => hit.GameObject?.Tags.Has( Tag ) == true;

	// The first hit that isn't walk-through collision, for traces that already skip the 8 tags s&box honours.
	public static SceneTraceResult Run( SceneTrace trace )
	{
		foreach ( var hit in trace.RunAll() )
		{
			if ( !IsWalkThrough( hit ) )
				return hit;
		}
		return default;
	}
}
