using Sandbox.Mounting.Blam.Halo1;

namespace Sandbox.Mounting.Blam;

// Collision BSPs as physics shapes, as the Halo CE mount makes them (ModelCollision): their convex pieces as hulls, so a body made of them can move and land on a level.
// A BSP that splits into more than ModelCollision.MaximumHulls pieces (a big rock) becomes a triangle mesh instead, which only collides on a static or keyframed body.
static class CollisionHulls
{
	public const int MaximumHalfEdges = ModelCollision.MaximumHullHalfEdges;

	// Adds a BSP's pieces (its ConvexPieces( MaximumHalfEdges )) to a body, each point through toBody; mesh gives its triangles for the fallback as positions in the body's space, indices and each triangle's surface slot.
	public static void Add( PhysicsBodyBuilder body, List<System.Numerics.Vector3[]> pieces, Func<System.Numerics.Vector3, Vector3> toBody,
		Func<(Vector3[] Vertices, uint[] Indices, byte[] Surfaces)> mesh )
	{
		if ( pieces.Count > 0 && pieces.Count <= ModelCollision.MaximumHulls )
		{
			foreach ( var piece in pieces.Where( p => p.Length >= 4 ) )
				body.AddHull( piece.Select( toBody ).ToArray() );
			return;
		}

		var (vertices, indices, surfaces) = mesh();
		if ( vertices.Length >= 3 && indices.Length >= 3 )
			body.AddMesh( vertices, indices, surfaces );
	}

	// Holds a model's per-node bodies (node -> body index) together so ModelPhysics moves it as one rigid object (a prop spawned on its own): each body is fixed to its nearest ancestor's with one, else to the first body, as in the default pose.
	public static void JoinBodies( ModelBuilder builder, Func<int, int> parentOf, int nodeCount, Dictionary<int, int> bodies, Transform[] pose )
	{
		int? root = null;
		foreach ( var (node, body) in bodies.OrderBy( b => b.Value ) )
		{
			var parent = parentOf( node );
			for ( var guard = 0; parent >= 0 && parent < nodeCount && !bodies.ContainsKey( parent ) && guard < nodeCount; guard++ )
				parent = parentOf( parent );

			if ( !bodies.ContainsKey( parent ) )
			{
				if ( root is null )
				{
					root = node;
					continue;
				}
				parent = root.Value;
			}

			var frame = pose[parent].ToLocal( pose[node] );
			builder.AddFixedJoint( bodies[parent], body, new Transform( frame.Position, frame.Rotation.Normal ), Transform.Zero );
		}
	}
}
