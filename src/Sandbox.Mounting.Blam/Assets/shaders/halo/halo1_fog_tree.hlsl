// Which of a BSP's fogs a point is in, from the collision tree PlanarFog.cs writes. The including shader declares g_tPlanarFogTree first.
#ifndef HALO1_FOG_TREE_HLSL
#define HALO1_FOG_TREE_HLSL

// The collision tree's nodes per row of its texture; PlanarFog.cs uses the same.
static const int TreeNodesPerRow = 1024;

// Deeper than any BSP's collision tree (icefields' is 81 nodes deep).
static const int MaximumTreeDepth = 128;

// The fog of the cluster a point is in: which of the BSP's fogs its plane has, or -1 for none (or outside the level).
// A node is (plane normal, distance), (back child, front child); a child is a node index, or for a leaf -(fog + 2), or -1.
int CameraFog( float3 position )
{
	int node = 0;
	[loop] for ( int depth = 0; depth < MaximumTreeDepth; depth++ )
	{
		int2 texel = int2( ( node % TreeNodesPerRow ) * 2, node / TreeNodesPerRow );
		float4 plane = g_tPlanarFogTree.Load( int3( texel, 0 ) );
		float2 children = g_tPlanarFogTree.Load( int3( texel + int2( 1, 0 ), 0 ) ).xy;
		float child = dot( plane.xyz, position ) >= plane.w ? children.y : children.x;
		if ( child < 0 )
			return (int)( -child ) - 2;
		node = (int)child;
	}

	return -1;
}

#endif
