using Sandbox.Mounting.Blam.Halo1;

namespace Sandbox.Mounting.Blam;

// Collision BSPs as physics shapes, as the Halo CE mount makes them (ModelCollision): their convex pieces as hulls, so a body made of them can move and land on a level.
// A BSP that splits into more than ModelCollision.MaximumHulls pieces (a big rock) becomes a triangle mesh instead, which only collides on a static or keyframed body.
static class CollisionHulls
{
	public const int MaximumHalfEdges = ModelCollision.MaximumHullHalfEdges;

	// A collision BSP or physics model shape prepared off the main thread as convex hulls, primitive shapes (sphere/capsule/box), or a fallback triangle mesh with surface slots.
	public readonly record struct PreparedBox( Vector3 HalfExtents, Transform Transform );
	public sealed record PreparedShape( List<Vector3[]> Hulls, Vector3[] Vertices, uint[] Indices, byte[] Surfaces,
		List<Sphere> Spheres = null, List<Capsule> Capsules = null, List<PreparedBox> Boxes = null );

	// Optional rigid body mass and damping carried from a Halo physics model.
	public readonly record struct BodyMass( float Mass, float LinearDamping, float AngularDamping );

	// A per-node or model-space physics body prepared off the main thread.
	public sealed record PreparedBody( string BoneName, Transform? BindPose, string MainMaterial, List<PreparedShape> Shapes, BodyMass? Physics = null );

	// A fixed joint between two prepared bodies in their default pose.
	public readonly record struct FixedJoint( int ParentBody, int ChildBody, Transform Frame );

	// Prepared collision bodies, fallback mesh surface materials and fixed joints ready to commit on the main thread.
	public sealed record Prepared( List<PreparedBody> Bodies, List<string> SurfaceMaterials, List<FixedJoint> Joints );

	// Maps material names to surface slot indices off the main thread while recording each distinct material in registration order.
	public sealed class SurfaceSlots( StringComparer comparer )
	{
		readonly Dictionary<string, byte> _slots = new( comparer );
		public List<string> Materials { get; } = new();

		public byte Add( string material )
		{
			var key = material ?? "";
			if ( !_slots.TryGetValue( key, out var slot ) )
			{
				_slots[key] = slot = (byte)Math.Min( _slots.Count, 255 );
				Materials.Add( material );
			}
			return slot;
		}
	}

	// Prepares a BSP's convex pieces (its ConvexPieces( MaximumHalfEdges )) off the main thread, or falls back to its triangle mesh (only when allowMeshFallback is true: ModelPhysics ignores mesh shapes, so animated/keyframed bodies keep their convex hulls).
	public static PreparedShape PrepareShape( List<System.Numerics.Vector3[]> pieces, Func<System.Numerics.Vector3, Vector3> toBody,
		Func<(Vector3[] Vertices, uint[] Indices, byte[] Surfaces)> mesh, bool allowMeshFallback = true )
	{
		if ( pieces.Count > 0 && (!allowMeshFallback || pieces.Count <= ModelCollision.MaximumHulls) )
			return new PreparedShape( pieces.Where( p => p.Length >= 4 ).Select( p => p.Select( toBody ).ToArray() ).ToList(), null, null, null );

		var (vertices, indices, surfaces) = mesh();
		return new PreparedShape( null, vertices, indices, surfaces );
	}

	// Adds a prepared shape (convex hulls, primitives, or fallback mesh) to a physics body on the main thread.
	public static void Add( PhysicsBodyBuilder body, PreparedShape shape )
	{
		if ( shape.Spheres is not null )
		{
			foreach ( var sphere in shape.Spheres )
				body.AddSphere( sphere );
		}

		if ( shape.Capsules is not null )
		{
			foreach ( var capsule in shape.Capsules )
				body.AddCapsule( capsule );
		}

		if ( shape.Boxes is not null )
		{
			foreach ( var box in shape.Boxes )
				body.AddBox( box.HalfExtents, box.Transform );
		}

		if ( shape.Hulls is not null )
		{
			foreach ( var hull in shape.Hulls )
				body.AddHull( hull );
			return;
		}

		if ( shape.Vertices is { Length: >= 3 } && shape.Indices is { Length: >= 3 } )
			body.AddMesh( shape.Vertices, shape.Indices, shape.Surfaces );
	}

	// Adds a BSP's pieces (its ConvexPieces( MaximumHalfEdges )) to a body, each point through toBody; mesh gives its triangles for the fallback as positions in the body's space, indices and each triangle's surface slot.
	public static void Add( PhysicsBodyBuilder body, List<System.Numerics.Vector3[]> pieces, Func<System.Numerics.Vector3, Vector3> toBody,
		Func<(Vector3[] Vertices, uint[] Indices, byte[] Surfaces)> mesh ) =>
		Add( body, PrepareShape( pieces, toBody, mesh ) );

	// Computes fixed joints that hold a model's per-node bodies (node -> body index) together in the default pose.
	public static List<FixedJoint> PlanJoints( Func<int, int> parentOf, int nodeCount, Dictionary<int, int> bodies, Transform[] pose )
	{
		var joints = new List<FixedJoint>();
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
			joints.Add( new FixedJoint( bodies[parent], body, new Transform( frame.Position, frame.Rotation.Normal ) ) );
		}
		return joints;
	}

	// Adds precomputed fixed joints to a model builder on the main thread.
	public static void AddJoints( ModelBuilder builder, IReadOnlyList<FixedJoint> joints )
	{
		foreach ( var joint in joints )
			builder.AddFixedJoint( joint.ParentBody, joint.ChildBody, joint.Frame, Transform.Zero );
	}

	// Holds a model's per-node bodies (node -> body index) together so ModelPhysics moves it as one rigid object (a prop spawned on its own): each body is fixed to its nearest ancestor's with one, else to the first body, as in the default pose.
	public static void JoinBodies( ModelBuilder builder, Func<int, int> parentOf, int nodeCount, Dictionary<int, int> bodies, Transform[] pose ) =>
		AddJoints( builder, PlanJoints( parentOf, nodeCount, bodies, pose ) );

	// Commits prepared collision bodies, surfaces, shapes and fixed joints to a model builder on the main thread.
	public static void Apply( ModelBuilder builder, Prepared prepared, Func<string, Surface> surfaceOf )
	{
		foreach ( var material in prepared.SurfaceMaterials )
			builder.AddSurface( surfaceOf( material ) );

		foreach ( var entry in prepared.Bodies )
		{
			var body = builder.AddBody( surface: entry.MainMaterial is not null ? surfaceOf( entry.MainMaterial ) : null, boneName: entry.BoneName );
			if ( entry.BindPose is { } bindPose )
				body.SetBindPose( bindPose );
			if ( entry.Physics is { } rigid )
			{
				body.Mass = rigid.Mass;
				body.LinearDamping = rigid.LinearDamping;
				body.AngularDamping = rigid.AngularDamping;
			}

			foreach ( var shape in entry.Shapes )
				Add( body, shape );
		}

		AddJoints( builder, prepared.Joints );
	}
}
