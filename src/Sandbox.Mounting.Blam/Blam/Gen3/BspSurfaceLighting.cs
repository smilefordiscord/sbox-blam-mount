using System;
using System.Collections.Generic;
using System.Linq;
using Blam.Gen3.Tags;

namespace Blam.Gen3;

// Inside the namespace so these win over s&box's global vector types when this compiles into the mount.
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

// What Reach's BSP light needs besides its Lbsp: the per-vertex direction table, the sky's lighting (whose sun is the default analytic light), and the scenario's stli analytic lights.
public sealed record VmfBake( IReadOnlyList<Vector3> Directions, LightProbe Sky, ReachAnalyticLights Lights = null );

// How a BSP's clusters and instances are lit from its Lbsp (lighting.md §1.3, Reach lighting-vmf.md §1), for the level and the decals on it alike.
public static class BspSurfaceLighting
{
	// A cluster: its lightmap texcoords; in Reach, where its Lbsp cluster has no lightmap, its per-vertex light (entry = vertex - the cluster's offset); else unlit.
	public static (DecalSurfaceLighting, Vector2[], VertexLighting[]) Cluster( RenderGeometry geometry, GeometryMesh mesh, LightmapBspTag lightmapBsp, int cluster, VmfBake vmf )
	{
		var uv = geometry.Buffer( mesh.VertexBuffers[GeometryMesh.SlotLightmapTexCoord] ) is { Format: 4 } b ? RenderGeometry.DecodeLightmapTexCoords( b ) : null;
		if ( vmf is null )
			return (uv is null ? DecalSurfaceLighting.Unlit : DecalSurfaceLighting.PerPixel, uv, null);

		var lit = cluster >= 0 && cluster < lightmapBsp.Clusters.Count ? lightmapBsp.Clusters[cluster] : new LightmapInstance( -1, -1, -1 );
		if ( lit.LightprobeTexture >= 0 && uv is not null )
			return (DecalSurfaceLighting.PerPixel, uv, null);
		if ( PerVertex( geometry, lightmapBsp, lit.PerVertex ) is { } sh )
		{
			var all = ReachVmf.PerVertex( RenderGeometry.DecodeReachVertexLighting( sh ), lightmapBsp.PerVertexScale( lit.PerVertex ), vmf.Directions );
			var offset = lightmapBsp.ClusterPerVertexOffset( cluster );
			var light = offset == 0 ? all : Enumerable.Range( 0, Math.Max( 0, all.Length + offset ) ).Select( i => i - offset is var k && k >= 0 && k < all.Length ? all[k] : default ).ToArray();
			return (DecalSurfaceLighting.PerVertex, null, light);
		}
		return (DecalSurfaceLighting.Unlit, null, null);
	}

	// Resolves a Reach instance's non-sky stli analytic light (null when sky sun, none, or non-Reach).
	public static AnalyticLight? InstanceAnalyticLight( LightmapBspTag lightmapBsp, StructureInstance instance, VmfBake vmf )
	{
		if ( vmf?.Lights is null || instance.Index >= lightmapBsp.Instances.Count )
			return null;
		var id = lightmapBsp.InstanceAnalyticLight( instance.Index );
		return id != 0 && !ReachVmf.IsSkySun( id ) ? vmf.Lights.Resolve( id, instance.BoundingCenter ) : null;
	}

	// An instance: its lightmap texcoords when it's in the lightmap atlas, else its per-vertex light, else its probe as constant per-vertex light, else unlit.
	// Reach: resolves sky sun or stli scenario analytic lights; instances with no resolved analytic light drop sun visibility (ReachVmf.NoAnalyticLight).
	public static (DecalSurfaceLighting, Vector2[], VertexLighting[]) Instance( RenderGeometry geometry, LightmapBspTag lightmapBsp, StructureInstance instance, VmfBake vmf )
	{
		if ( instance.Index >= lightmapBsp.Instances.Count )
			return (DecalSurfaceLighting.Unlit, null, null);

		var lit = lightmapBsp.Instances[instance.Index];
		var lightId = vmf is null ? 0u : lightmapBsp.InstanceAnalyticLight( instance.Index );
		var analytic = vmf is null || ReachVmf.IsSkySun( lightId ) || (lightId != 0 && vmf.Lights?.Resolve( lightId, instance.BoundingCenter ) is not null);
		if ( lit.LightprobeTexture >= 0 && instance.LightmapTexCoords >= 0 && instance.LightmapTexCoords < geometry.PerInstanceLightmapTexCoords.Count
			&& geometry.Buffer( geometry.PerInstanceLightmapTexCoords[instance.LightmapTexCoords] ) is { Format: 4 } uv )
			return (DecalSurfaceLighting.PerPixel, RenderGeometry.DecodeLightmapTexCoords( uv ), analytic ? null : [ReachVmf.NoAnalyticLight]);

		if ( PerVertex( geometry, lightmapBsp, lit.PerVertex ) is { } sh )
			return (DecalSurfaceLighting.PerVertex, null, vmf is null
				? RenderGeometry.DecodeVertexLighting( sh )
				: ReachVmf.PerVertex( RenderGeometry.DecodeReachVertexLighting( sh ), lightmapBsp.PerVertexScale( lit.PerVertex ), vmf.Directions, analytic ));

		if ( lit.Probe >= 0 )
		{
			if ( vmf is null && lightmapBsp.Probe( lit.Probe ) is { } probe )
				return (DecalSurfaceLighting.PerVertex, null, [probe]);
			if ( vmf is not null && lightmapBsp.VmfProbe( lit.Probe, vmf.Sky, vmf.Lights, instance.BoundingCenter ) is { } vmfProbe )
				return (DecalSurfaceLighting.PerVertex, null, [ReachVmf.Vertex( vmfProbe )]);
		}

		return (DecalSurfaceLighting.Unlit, null, null);
	}

	// A per-vertex lighting block's format 6 buffer, or null.
	static VertexBuffer PerVertex( RenderGeometry geometry, LightmapBspTag lightmapBsp, int block ) =>
		block >= 0 && block < lightmapBsp.PerVertexBuffers.Count && geometry.Buffer( lightmapBsp.PerVertexBuffers[block] ) is { Format: 6 } sh ? sh : null;
}
