using Blam.Halo2;
using Blam.Halo2.Tags;

namespace Sandbox.Mounting.Blam.Halo2;

/// <summary>
/// Halo 2's global materials as s&amp;box physics surfaces, <c>mount://halo2/surfaces/halo2_&lt;material&gt;.surface</c>
/// (<c>halo2_hard_metal_thick_for</c>, <c>halo2_tough_terrain_sand</c>...), so a trace against a level says what it
/// hit in <see cref="SceneTraceResult.Surface"/> (footsteps, impacts), like the Halo CE mount's <c>halo_&lt;type&gt;</c>.
/// </summary>
/// <remarks>
/// Halo 2 names its materials by kind, then what they are, then whose: <c>hard_metal_thin_hum_warthog</c>, each
/// name's parent being the name without its last part. Every MCC map has the same 183 (shared.map's globals hold
/// them for multiplayer), so the surfaces are registered from shared.map once. A surface's tags are <c>halo2</c> and
/// a broad kind (<c>metal</c>, <c>ground</c>, <c>glass</c>, <c>water</c>...): its name says the rest.
///
/// Friction, bounce and density come from the name's kind (the nearest ancestor below), as sensible values for the
/// material: the globals' material physics are Havok's and have no per-material friction for players either.
/// Collision surfaces without a material (the sky's walls) get the default surface.
/// </remarks>
static class Halo2Surfaces
{
	/// <summary>
	/// Physical properties and kind by material name prefix, the first match on the name or one of its ancestors.
	/// </summary>
	static readonly MaterialSurfaces<Halo2Mount> Surfaces = new( "Halo 2", "halo2",
	[
		new( "liquid", 0.1f, 0.00f, 1000, AudioSurface.Water, "water" ),
		new( "soft_organic_flesh", 0.6f, 0.05f, 1000, AudioSurface.Leather, "flesh" ),
		new( "tough_organic_flesh", 0.6f, 0.05f, 1000, AudioSurface.Leather, "flesh" ),
		new( "tough_organic_bone", 0.6f, 0.10f, 1900, AudioSurface.Leather, "flesh" ),
		new( "tough_floodflesh", 0.6f, 0.05f, 1000, AudioSurface.Leather, "flesh" ),
		new( "hard_floodflesh", 0.6f, 0.05f, 1000, AudioSurface.Leather, "flesh" ),
		new( "soft_organic_cloth", 0.7f, 0.05f, 300, AudioSurface.Generic, "cloth" ),
		new( "soft_organic_plant", 0.7f, 0.05f, 300, AudioSurface.Generic, "foliage" ),
		new( "soft_inorganic", 0.9f, 0.50f, 1100, AudioSurface.Generic, "rubber" ),
		new( "soft_terrain_snow", 0.35f, 0.05f, 400, AudioSurface.Snow, "ground" ),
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
		// Ice is as slippery as Halo makes it for vehicles in the Halo CE mount.
		new( "hard_terrain_ice", 0.8f * 0.12f, 0.10f, 917, AudioSurface.Glass, "ground" ),
		new( "hard_terrain", 0.8f, 0.20f, 2600, AudioSurface.Rock, "ground" ),
		new( "brittle_glass", 0.3f, 0.20f, 2500, AudioSurface.Glass, "glass" ),
		new( "brittle", 0.5f, 0.30f, 2700, AudioSurface.Metal, "metal" ),
		new( "energy", 0.2f, 0.30f, 1000, AudioSurface.Generic, "shield" ),
		new( "bounds", 0.6f, 0.20f, 1000, AudioSurface.Generic, "bounds" ),
	] );

	/// <summary>
	/// The surface's resource name: <c>halo2_</c> and the global material's name.
	/// </summary>
	public static string ResourceName( string material ) => Surfaces.ResourceName( material );

	public static void Register( MountContext context, CacheFile shared )
	{
		if ( shared.Globals is null )
			return;

		var materials = new GlobalsTag( shared.Globals ).Materials;
		foreach ( var material in materials )
		{
			if ( !string.IsNullOrEmpty( material.Name ) )
				Surfaces.Add( context, material.Name );
		}

		var parents = materials.Where( m => !string.IsNullOrEmpty( m.Name ) ).GroupBy( m => m.Name ).ToDictionary( g => g.Key, g => g.First().Parent );
		if ( global::Blam.Halo2.TagData.TagExport.PlayerFootsteps( shared ) is { } footsteps )
			Surfaces.Footsteps.Set( footsteps, parents, Halo2Sounds.EventPath );
		else
			Surfaces.Footsteps.Clear();
	}

	/// <summary>
	/// The surface of a global material, or null (the default surface) for none. Main thread only: the first use
	/// loads it.
	/// </summary>
	public static Surface Get( string material ) => Surfaces.Get( material );

	/// <summary>
	/// Adds the surfaces these triangles are made of to a model, and returns each triangle's index into them, for
	/// <see cref="ModelBuilder.AddCollisionMesh(List{Vector3}, List{int}, List{byte})"/>. Main thread only.
	/// </summary>
	/// <param name="triangleMaterials">Each triangle's global material name, null for the default surface.</param>
	public static List<byte> AddSurfaces( ModelBuilder builder, IEnumerable<string> triangleMaterials ) => Surfaces.AddSurfaces( builder, triangleMaterials );
}
