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
	static readonly MaterialSurfaces<Halo2Mount>.Kind[] Kinds =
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
	];

	static readonly MaterialSurfaces<Halo2Mount> Surfaces = new( "Halo 2", "halo2", Kinds );

	/// <summary>
	/// The surface's resource name: <c>halo2_</c> and the global material's name.
	/// </summary>
	public static string ResourceName( string material ) => Surfaces.ResourceName( material );

	/// <summary>
	/// The resource name of a global material's surface or its climbable twin (<c>halo2_&lt;material&gt;_climbable</c>,
	/// or <c>halo2_none_climbable</c> for a climbable surface without a material).
	/// </summary>
	public static string ResourceName( string material, bool climbable ) =>
		climbable
			? global::Blam.ClimbableSurfaces.ClimbableResourceName( "halo2", material )
			: string.IsNullOrEmpty( material ) ? null : Surfaces.ResourceName( material );

	public static void Register( MountContext context, CacheFile shared, Halo2Sounds sounds )
	{
		if ( shared.Globals is null )
			return;

		var materials = new GlobalsTag( shared.Globals ).Materials;
		var registeredClimbable = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		foreach ( var material in materials )
		{
			if ( string.IsNullOrEmpty( material.Name ) )
				continue;

			Surfaces.Add( context, material.Name );
			var climbablePath = $"surfaces/{ResourceName( material.Name, true )}.surface";
			if ( registeredClimbable.Add( climbablePath ) )
				context.Add( ResourceType.GameResource, climbablePath, new ClimbableSurfaceLoader( material.Name ) );
		}

		context.Add( ResourceType.GameResource, $"surfaces/{ResourceName( null, true )}.surface", new ClimbableSurfaceLoader( null ) );

		var parents = materials.Where( m => !string.IsNullOrEmpty( m.Name ) ).GroupBy( m => m.Name ).ToDictionary( g => g.Key, g => g.First().Parent );
		if ( global::Blam.Halo2.TagData.TagExport.PlayerFootsteps( shared ) is { } footsteps )
		{
			if ( sounds is not null )
			{
				foreach ( var tag in SurfaceFootsteps.UsedTags( footsteps ) )
					sounds.RegisterScaleOne( context, tag );
			}

			Surfaces.Footsteps.Set( footsteps, parents, Halo2Sounds.ScaleOneEventPath );
		}
		else
			Surfaces.Footsteps.Clear();
	}

	/// <summary>
	/// The surface of a global material, or null (the default surface) for none. Main thread only: the first use
	/// loads it.
	/// </summary>
	public static Surface Get( string material ) => Surfaces.Get( material );

	/// <summary>
	/// The surface of a global material or its climbable twin, or null (the default surface) for a plain surface
	/// without a material. Main thread only: the first use loads it.
	/// </summary>
	public static Surface Get( string material, bool climbable )
	{
		if ( !climbable )
			return Surfaces.Get( material );

		return ResourceName( material, true ) is { } name && Halo2Mount.Current is { } host
			? Surface.FindByName( $"mount://{host.Ident}/surfaces/{name}.surface" )
			: null;
	}

	/// <summary>
	/// Adds the surfaces these triangles are made of to a model, and returns each triangle's index into them, for
	/// <see cref="ModelBuilder.AddCollisionMesh(List{Vector3}, List{int}, List{byte})"/>. Main thread only.
	/// </summary>
	/// <param name="triangleMaterials">Each triangle's global material name, null for the default surface.</param>
	public static List<byte> AddSurfaces( ModelBuilder builder, IEnumerable<string> triangleMaterials ) => Surfaces.AddSurfaces( builder, triangleMaterials );

	/// <summary>
	/// Adds the surfaces (and climbable ladder twins where <paramref name="climbable"/> is true) these triangles are
	/// made of to a model, and returns each triangle's index into them, for
	/// <see cref="ModelBuilder.AddCollisionMesh(List{Vector3}, List{int}, List{byte})"/>. Main thread only.
	/// </summary>
	/// <param name="triangleMaterials">Each triangle's global material name, null for the default surface.</param>
	/// <param name="climbable">Whether each triangle is on a climbable surface (a ladder), or null for none.</param>
	public static List<byte> AddSurfaces( ModelBuilder builder, IEnumerable<string> triangleMaterials, IReadOnlyList<bool> climbable )
	{
		if ( climbable is null )
			return Surfaces.AddSurfaces( builder, triangleMaterials );

		var slots = new Dictionary<(string Material, bool Climbable), byte>();
		var triangles = new List<byte>();
		var index = 0;
		foreach ( var material in triangleMaterials )
		{
			var climb = index < climbable.Count && climbable[index];
			var key = (material ?? "", climb);
			if ( !slots.TryGetValue( key, out var slot ) )
			{
				slot = (byte)Math.Min( slots.Count, 255 );
				slots[key] = slot;
				builder.AddSurface( Get( material, climb ) );
			}

			triangles.Add( slot );
			index++;
		}

		return triangles;
	}

	static MaterialSurfaces<Halo2Mount>.Kind KindOf( string material )
	{
		if ( !string.IsNullOrEmpty( material ) )
		{
			foreach ( var kind in Kinds )
			{
				if ( material.StartsWith( kind.Prefix, StringComparison.Ordinal ) )
					return kind;
			}
		}

		return new MaterialSurfaces<Halo2Mount>.Kind( null, 0.6f, 0.2f, 1000f, AudioSurface.Generic, "generic" );
	}

	sealed class ClimbableSurfaceLoader( string material ) : MccLoader<Halo2Mount>
	{
		protected override object Load()
		{
			var kind = KindOf( material );
			var surface = new Surface
			{
				Description = material is not null ? $"Halo 2 material \"{material}\", climbable" : "Halo 2 surface without a material, climbable",
				Friction = kind.Friction,
				Elasticity = kind.Elasticity,
				Density = kind.Density,
				AudioSurface = kind.Audio,
				Tags = $"halo2 {kind.Name} climbable",
			};

			if ( material is not null )
				Surfaces.Footsteps.Fill( surface, material );
			return surface;
		}
	}
}
