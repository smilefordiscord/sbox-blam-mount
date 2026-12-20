using Blam.Halo2;
using Blam.Halo2.Tags;

namespace Sandbox.Mounting.Blam.Halo2;

// A Halo 2 level's planar fogs: one volume per fog plane of each structure BSP (the fog below the plane, Lockout's abyss), packed into a texture on the scene's render attributes for halo2_opaque.shader and halo2_decorator.shader (halo/halo2_planar_fog.slangh).
// MCC (docs/halo2: planar_fog.md) fogs geometry in clusters inside the view's fog (cluster +0x70), by the plane the camera's cluster sees (+0x71).
// Here each piece of level geometry carries its own cluster's plane (StructureBspTag.ClusterFogPlanes, InstanceFogPlanes; decorators by their group's cluster) in its vertices (VertexValue), and is fogged by that plane's fog.
// Headlong's plane runs at street level with only one cluster under it, and Quarantine Zone has several fogs at different heights: fogging more than the member clusters, or by one map-wide plane, hazed or flooded geometry MCC leaves clear.
// Objects get none (their cluster isn't tracked). The sky never does (its layers have no fog pass), nor do transparent surfaces (MCC only fades their added light by it).
sealed class PlanarFog
{
	// Fog planes per BSP: a vertex's value is 1 + BSP index * PlanesPerBsp + plane, as halo2_planar_fog.slangh decodes it (cluster +0x70 holds 7 bits of plane).
	public const int PlanesPerBsp = 128;

	// Texels per volume: the plane (n, d), colour and maximum density, depths (opaque distance, opaque depth, world scale, 1 if it only draws with the camera below the plane).
	const int TexelsPerVolume = 3;

	readonly Texture _volumes;
	readonly Vector4 _table;
	readonly Texture _gradient;

	PlanarFog( Texture volumes, Vector4 table, Texture gradient )
	{
		_volumes = volumes;
		_table = table;
		_gradient = gradient;
	}

	// The value a level vertex carries for a fog plane of a BSP (its scenario index): 0 for none.
	public static float VertexValue( int bspIndex, int plane ) =>
		bspIndex < 0 || plane < 0 || plane >= PlanesPerBsp ? 0 : 1 + bspIndex * PlanesPerBsp + plane;

	// The planar fogs of a map, or null if none draws.
	public static PlanarFog Build( CacheFile cache )
	{
		var scenario = new ScenarioTag( cache.Scenario );
		var bsps = scenario.StructureBsps.Where( r => r.Bsp is not null && r.Index >= 0 )
			.Select( r => (r.Index, Planes: new StructureBspTag( r.Bsp ).FogPlanes) ).ToList();
		if ( bsps.Count == 0 )
			return null;

		var rows = bsps.Max( b => b.Index ) + 1;
		var planes = Math.Min( bsps.Max( b => b.Planes.Count ), PlanesPerBsp );
		if ( planes == 0 )
			return null;

		var width = planes * TexelsPerVolume;
		var data = new float[rows * width * 4];
		var fogs = new Dictionary<int, FogTag>();
		var any = false;
		foreach ( var (index, bspPlanes) in bsps )
		{
			for ( var k = 0; k < bspPlanes.Count && k < planes; k++ )
			{
				var (palette, _, normal, distance) = bspPlanes[k];
				if ( Fog( scenario, palette, fogs ) is not { } fog )
					continue;

				any = true;
				var texels = new[]
				{
					new Vector4( normal.X, normal.Y, normal.Z, distance ),
					new Vector4( Math.Clamp( fog.Color.X, 0, 1 ), Math.Clamp( fog.Color.Y, 0, 1 ), Math.Clamp( fog.Color.Z, 0, 1 ), Math.Clamp( fog.MaximumDensity, 0, 1 ) ),
					new Vector4( MathF.Max( fog.OpaqueDistance, 1e-4f ), MathF.Max( fog.OpaqueDepth, 1e-4f ), Halo2Mount.WorldScale, (fog.Flags & 0x20) != 0 ? 1 : 0 ),
				};
				for ( var t = 0; t < TexelsPerVolume; t++ )
				{
					var i = (index * width + k * TexelsPerVolume + t) * 4;
					data[i] = texels[t].x;
					data[i + 1] = texels[t].y;
					data[i + 2] = texels[t].z;
					data[i + 3] = texels[t].w;
				}
			}
		}

		if ( !any )
			return null;

		var volumes = Texture.Create( width, rows, ImageFormat.RGBA32323232F )
			.WithData( new ReadOnlySpan<float>( data ) )
			.WithStaticUsage()
			.Finish();

		// rasterizer\gradients image 1: rgb the smoothstep along view depth, alpha the planar fog by view depth (u) and depth below the plane (v).
		var gradient = Texture.Load( $"mount://halo2/{Halo2Mount.TextureName( @"rasterizer\gradients", 1 )}.vtex" );
		return new PlanarFog( volumes, new Vector4( planes, rows, 0, 0 ), gradient );
	}

	// The fog of a planar fog palette entry if it draws (not flagged Do Not Render, some density), else null.
	static FogTag Fog( ScenarioTag scenario, int palette, Dictionary<int, FogTag> fogs )
	{
		if ( fogs.TryGetValue( palette, out var cached ) )
			return cached;

		FogTag fog = null;
		if ( palette >= 0 && palette < scenario.PlanarFogPalette.Count && scenario.PlanarFogPalette[palette] is { } tag
			&& tag.Is( FogTag.Class ) && tag.Address != 0 )
		{
			fog = new FogTag( tag );
			if ( (fog.Flags & 0x10) != 0 || fog.MaximumDensity <= 0 )
				fog = null;
		}

		return fogs[palette] = fog;
	}

	// The map's first fog plane whose planar fog draws: the fog and its plane (n·p = d, n up out of the fog). Patchy fog takes its planar fog's patchy block from it.
	public static (FogTag Fog, Vector3 Normal, float Distance)? Find( CacheFile cache )
	{
		var scenario = new ScenarioTag( cache.Scenario );
		var fogs = new Dictionary<int, FogTag>();
		foreach ( var reference in scenario.StructureBsps )
		{
			if ( reference.Bsp is null )
				continue;

			foreach ( var (palette, _, normal, distance) in new StructureBspTag( reference.Bsp ).FogPlanes )
			{
				if ( Fog( scenario, palette, fogs ) is { } fog )
					return (fog, (Vector3)normal, distance);
			}
		}

		return null;
	}

	// Set once on the scene's render attributes, which every camera of the scene (game, editor viewport, RenderToTexture faces) and its command lists' draws read.
	public void Apply( RenderAttributes a )
	{
		a.Set( "HaloPlanarFogVolumes", _volumes );
		a.Set( "HaloPlanarFogTable", _table );
		if ( _gradient is not null )
			a.Set( "HaloPlanarFogGradient", _gradient );
	}

	// The gradient is read through the scene's attributes, which ask texture streaming for none of its mips: call once a frame.
	public void MarkUsed() => _gradient?.MarkUsed( 65535 );

	// No planar fog: an empty table turns it off in halo2_opaque and halo2_decorator; set rather than removed, as a camera may keep values merged from the scene earlier.
	public static void Clear( RenderAttributes a ) => a.Set( "HaloPlanarFogTable", Vector4.Zero );
}
