using Blam.Gen3;
using Blam.Gen3.Tags;

namespace Sandbox.Mounting.Blam.Gen3;

/// <summary>
/// Builds s&amp;box <c>water</c> trigger <see cref="HullCollider"/> volumes for Halo 3's <c>sddt</c> water physics
/// volumes (<see cref="WaterVolumes"/>), tagged <c>water</c> and <c>halo3_water</c> with Halo 3's water physics
/// surface so s&amp;box swimming (<c>MoveModeSwim</c>), Sandbox buoyancy (<c>WaterVolume</c>), and splashes work.
/// </summary>
static class WaterVolumeTriggers
{
	public const string Tag = "water";
	public const string Halo3Tag = "halo3_water";

	public static void Build( Gen3Mount host, CacheFile cache, uint? bspMask = null, uint? designMask = null )
	{
		if ( cache is null )
			return;

		WaterVolumes water;
		try
		{
			water = new WaterVolumes( cache, bspMask, designMask );
		}
		catch ( Exception e )
		{
			host?.Logger.Warning( e, $"{cache.Name}: couldn't read water volumes: {e.Message}" );
			return;
		}

		if ( water.Volumes.Count == 0 )
			return;

		GameObject root = null;
		var surface = host?.Surfaces.Get( "liquid_thin_water" )
			?? host?.Surfaces.Get( "liquid" )
			?? Surface.FindByName( "water" );

		for ( var i = 0; i < water.Volumes.Count; i++ )
		{
			var volume = water.Volumes[i];
			if ( !global::Blam.Gen3.ConvexPlaneBounds.TryComputeBounds( volume.Planes, out var minWu, out var maxWu ) )
				continue;

			var min = (Vector3)minWu * Halo3Mount.WorldScale;
			var max = (Vector3)maxWu * Halo3Mount.WorldScale;
			var size = max - min;
			if ( size.x <= 0.1f || size.y <= 0.1f || size.z <= 0.1f )
				continue;

			root ??= new GameObject( true, "water" );
			var go = new GameObject( root, true, $"{cache.Name} water {i}" );
			go.Tags.Add( Tag );
			go.Tags.Add( Halo3Tag );
			go.Tags.Add( LevelNavMesh.ExcludedTag );
			var center = (min + max) * 0.5f;
			go.WorldPosition = center;

			// The volume's own convex shape: its bounding box reaches over land wherever the volume is a slanted wedge (Forge World's sea).
			var hull = go.AddComponent<HullCollider>();
			hull.Type = HullCollider.PrimitiveType.Points;
			hull.Points = global::Blam.Gen3.ConvexPlaneBounds.ComputeVertices( volume.Planes ).Select( v => (Vector3)v * Halo3Mount.WorldScale - center ).ToList();
			hull.IsTrigger = true;
			hull.Static = true;
			hull.Surface = surface;
		}
	}
}
