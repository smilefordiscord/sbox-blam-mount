using Blam.Halo3;

namespace Sandbox.Mounting.Blam.Halo3;

// Halo 3's global materials (matg +0x464) as s&box physics surfaces, mount://halo3/surfaces/halo3_<material>.surface, named like Halo 2's (hard_metal_thick_hum_warthog...), so traces say what they hit.
static class Halo3Surfaces
{
	// Physical properties and kind by material name prefix, the first match; as Halo2Surfaces.
	static readonly MaterialSurfaces<Halo3Mount> Surfaces = new( "halo3", "Halo 3", "halo3",
	[
		new( "liquid", 0.1f, 0.00f, 1000, AudioSurface.Water, "water" ),
		new( "soft_organic_flesh", 0.6f, 0.05f, 1000, AudioSurface.Leather, "flesh" ),
		new( "tough_organic_flesh", 0.6f, 0.05f, 1000, AudioSurface.Leather, "flesh" ),
		new( "tough_organic_bone", 0.6f, 0.10f, 1900, AudioSurface.Leather, "flesh" ),
		new( "soft_floodflesh", 0.6f, 0.05f, 1000, AudioSurface.Leather, "flesh" ),
		new( "tough_floodflesh", 0.6f, 0.05f, 1000, AudioSurface.Leather, "flesh" ),
		new( "hard_floodflesh", 0.6f, 0.05f, 1000, AudioSurface.Leather, "flesh" ),
		new( "tough_terrain_floodflesh", 0.6f, 0.05f, 1000, AudioSurface.Leather, "flesh" ),
		new( "soft_organic_cloth", 0.7f, 0.05f, 300, AudioSurface.Generic, "cloth" ),
		new( "soft_organic_plant", 0.7f, 0.05f, 300, AudioSurface.Generic, "foliage" ),
		new( "soft_inorganic", 0.9f, 0.50f, 1100, AudioSurface.Generic, "rubber" ),
		new( "soft_terrain_snow", 0.35f, 0.05f, 400, AudioSurface.Snow, "ground" ),
		new( "soft_terrain_beach", 0.7f, 0.05f, 1600, AudioSurface.Sand, "ground" ),
		new( "soft_terrain", 0.8f, 0.10f, 1600, AudioSurface.Soil, "ground" ),
		new( "tough_organic_wood", 0.6f, 0.25f, 700, AudioSurface.Wood, "wood" ),
		new( "tough_terrain_woodfloor", 0.6f, 0.25f, 700, AudioSurface.Wood, "wood" ),
		new( "tough_inorganic_rubber", 0.9f, 0.70f, 1100, AudioSurface.Generic, "rubber" ),
		new( "tough_inorganic_plastic", 0.5f, 0.30f, 950, AudioSurface.Generic, "plastic" ),
		new( "tough_inorganic_armor", 0.5f, 0.20f, 2000, AudioSurface.Metal, "armor" ),
		new( "tough_terrain_sand", 0.7f, 0.05f, 1600, AudioSurface.Sand, "ground" ),
		new( "tough_terrain_gravel", 0.8f, 0.15f, 1800, AudioSurface.Rock, "ground" ),
		new( "tough_terrain_carpet", 0.8f, 0.05f, 300, AudioSurface.Generic, "ground" ),
		new( "tough_terrain", 0.8f, 0.10f, 1600, AudioSurface.Soil, "ground" ),
		new( "hard_metal_thin", 0.5f, 0.30f, 2700, AudioSurface.Metal, "metal" ),
		new( "hard_metal", 0.5f, 0.25f, 7800, AudioSurface.Steel, "metal" ),
		new( "hard_terrain_ice", 0.8f * 0.12f, 0.10f, 917, AudioSurface.Glass, "ground" ),
		new( "hard_terrain_glass", 0.3f, 0.20f, 2500, AudioSurface.Glass, "glass" ),
		new( "hard_terrain", 0.8f, 0.20f, 2600, AudioSurface.Rock, "ground" ),
		new( "brittle_glass", 0.3f, 0.20f, 2500, AudioSurface.Glass, "glass" ),
		new( "brittle", 0.5f, 0.30f, 2700, AudioSurface.Metal, "metal" ),
		new( "energy", 0.2f, 0.30f, 1000, AudioSurface.Generic, "shield" ),
		new( "bounds", 0.6f, 0.20f, 1000, AudioSurface.Generic, "bounds" ),
	] );

	public static string ResourceName( string material ) => Surfaces.ResourceName( material );

	// The global materials' names by index.
	public static List<string> MaterialNames( CacheFile cache ) =>
		cache.Globals?.Data.Block( 0x464, 0x170 ).Select( m => m.StringId( 0 ) ).ToList() ?? new List<string>();

	// Each global material's parent by name.
	static Dictionary<string, string> MaterialParents( CacheFile cache )
	{
		var parents = new Dictionary<string, string>( StringComparer.Ordinal );
		foreach ( var material in cache.Globals?.Data.Block( 0x464, 0x170 ) ?? [] )
		{
			if ( material.StringId( 0 ) is { Length: > 0 } name )
				parents.TryAdd( name, material.StringId( 4 ) );
		}

		return parents;
	}

	// Forgets the last mount's footsteps; the first map with a player's footsteps sets them again.
	public static void Clear() => Surfaces.Footsteps.Clear();

	public static void Register( MountContext context, CacheFile cache, HashSet<string> registered )
	{
		foreach ( var material in cache.Globals?.Data.Block( 0x464, 0x170 ) ?? [] )
			Surfaces.SetFriction( material.StringId( 0 ), material.F32( 0x18 ) );

		foreach ( var material in MaterialNames( cache ) )
		{
			if ( !string.IsNullOrEmpty( material ) && registered.Add( Surfaces.ResourcePath( material ) ) )
				Surfaces.Add( context, material );
		}

		if ( !Surfaces.Footsteps.IsSet && global::Blam.Halo3.TagData.TagExport.PlayerFootsteps( cache ) is { } footsteps )
		{
			foreach ( var tag in SurfaceFootsteps.UsedTags( footsteps ) )
				Halo3Sounds.RegisterScaleOne( context, tag );

			Surfaces.Footsteps.Set( footsteps, MaterialParents( cache ), Halo3Sounds.ScaleOneEventPath );
		}
	}

	// The surface of a global material, or null (the default surface) for none. Main thread only.
	public static Surface Get( string material ) => Surfaces.Get( material );

	// Adds the surfaces these triangles are made of to a model and returns each triangle's index into them, for AddCollisionMesh. Main thread only.
	public static List<byte> AddSurfaces( ModelBuilder builder, IEnumerable<string> triangleMaterials ) => Surfaces.AddSurfaces( builder, triangleMaterials );
}
