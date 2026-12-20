using Blam.Halo3.Tags;

namespace Sandbox.Mounting.Blam.Halo3;

// Gives a Halo 3 model its object's Havok physics in place of collision BSPs: a crate's jointed bodies, or a biped's ragdoll.
// Mirrors Halo2/PhysicsModelBodies: each node's rigid bodies become one body on its bone at its bind pose, jointed by Havok constraints.
// World-anchored joints and fixed bodies on simulated crates are collected via CollectHeldBodies for HeldBodies / ObjectColliders.
static class PhysicsModelBodies
{
	// Precomputed trace mesh geometry from a collision model.
	public sealed record PreparedTraceMesh( List<Vector3> Vertices, List<int> Indices );

	public static void Add( ModelBuilder builder, PhysicsModelPlan plan, ModelTag hlmt, RenderModelTag render, string[] bones, Transform[] pose, float scale )
	{
		var trace = hlmt?.CollisionModel is { } collTag ? PrepareTraceMesh( new CollisionModelTag( collTag ), render, pose, scale ) : null;
		AddPrepared( builder, plan, bones, pose, scale, trace, Gen3Mount.Of( render.Tag.Cache )?.Surfaces );
	}

	// Adds a prepared Halo 3 physics plan and collision trace mesh to a ModelBuilder on the main thread.
	public static void AddPrepared( ModelBuilder builder, PhysicsModelPlan plan, string[] bones, Transform[] pose, float scale, PreparedTraceMesh trace, Halo3Surfaces surfaces )
	{
		var bindPoses = new Transform[plan.Bodies.Count];
		var boned = new bool[plan.Bodies.Count];
		for ( var i = 0; i < plan.Bodies.Count; i++ )
		{
			var body = plan.Bodies[i];
			var nodeInSkeleton = bones is { Length: > 0 } && body.RenderNode >= 0 && body.RenderNode < bones.Length;
			boned[i] = nodeInSkeleton && (body.OnBone || (pose is not null && body.RenderNode < pose.Length));
			var bindPose = body.OnBone
				? new Transform( (Vector3)body.BindPosition * scale, ToRotation( body.BindRotation ) )
				: boned[i] ? pose[body.RenderNode] : Transform.Zero;
			bindPoses[i] = bindPose;

			var surface = ThreadSafe.IsMainThread ? surfaces?.Get( body.Material ) : null;
			var built = builder.AddBody( body.Mass, surface, boned[i] ? bones[body.RenderNode] : null );
			built.SetDamping( body.LinearDamping, body.AngularDamping );
			if ( boned[i] )
				built.SetBindPose( bindPose );

			// Shapes in the body's space, or model space for a body without a bone.
			var toBody = body.OnBone ? Transform.Zero : boned[i] ? bindPose.ToLocal( Transform.Zero ) : bindPose;
			foreach ( var shape in body.Shapes )
				AddShape( built, shape, toBody, scale );
		}

		Transform Frame( int body, System.Numerics.Vector3 position, System.Numerics.Quaternion rotation )
		{
			var frame = new Transform( (Vector3)position * scale, ToRotation( rotation ) );
			return boned[body] ? frame : bindPoses[body].ToWorld( frame );
		}

		foreach ( var joint in plan.Joints )
		{
			if ( joint.BodyB < 0 )
				continue;

			var a = Frame( joint.BodyA, joint.PositionA, joint.RotationA );
			var b = Frame( joint.BodyB, joint.PositionB, joint.RotationB );
			switch ( joint.Kind )
			{
				case PhysicsModelConstraintKind.Hinge or PhysicsModelConstraintKind.LimitedHinge or PhysicsModelConstraintKind.Ragdoll when joint.Rigid:
					builder.AddFixedJoint( joint.BodyA, joint.BodyB, a, b );
					break;

				case PhysicsModelConstraintKind.Hinge:
					builder.AddHingeJoint( joint.BodyA, joint.BodyB, a, b );
					break;

				case PhysicsModelConstraintKind.LimitedHinge:
					builder.AddHingeJoint( joint.BodyA, joint.BodyB, a, b ).WithTwistLimit( joint.Limit.X, joint.Limit.Y );
					break;

				case PhysicsModelConstraintKind.Ragdoll:
					builder.AddBallJoint( joint.BodyA, joint.BodyB, a, b )
						.WithSwingLimit( MathF.Max( MathF.Abs( joint.Cone.X ), MathF.Abs( joint.Cone.Y ) ) )
						.WithTwistLimit( joint.Limit.X, joint.Limit.Y );
					break;

				case PhysicsModelConstraintKind.BallAndSocket:
					builder.AddBallJoint( joint.BodyA, joint.BodyB, a, b );
					break;
			}
		}

		if ( trace is { Indices.Count: > 0 } )
			builder.AddTraceMesh( trace.Vertices, trace.Indices );
	}

	// Extracts fixed bones and world-anchored joints for a placed simulated Halo 3 crate (HeldBodies / ObjectColliders).
	public static void CollectHeldBodies( PhysicsModelPlan plan, Model model, float scale, List<string> fixedBones, List<WorldJoint> worldJoints )
	{
		if ( plan is null || model?.Physics is not { Parts.Count: > 0 } || model.Physics.Parts.Count != plan.Bodies.Count )
			return;

		for ( var i = 0; i < plan.Bodies.Count; i++ )
		{
			if ( plan.Bodies[i].Motion == PhysicsMotion.Fixed && model.Physics.Parts[i].BoneName is { } boneName )
				fixedBones.Add( boneName );
		}

		foreach ( var joint in plan.WorldJoints )
		{
			if ( joint.Body < 0 || joint.Body >= model.Physics.Parts.Count )
				continue;

			var bone = model.Physics.Parts[joint.Body].BoneName;
			if ( joint.Rigid && joint.Kind is PhysicsModelConstraintKind.Hinge or PhysicsModelConstraintKind.LimitedHinge or PhysicsModelConstraintKind.Ragdoll )
			{
				if ( bone is not null )
					fixedBones.Add( bone );
				continue;
			}

			var held = new WorldJoint
			{
				Bone = bone,
				Frame = new Transform( (Vector3)joint.FramePosition * scale, ToRotation( joint.FrameRotation ) ),
				Anchor = new Transform( (Vector3)joint.AnchorPosition * scale, ToRotation( joint.AnchorRotation ) ),
			};

			switch ( joint.Kind )
			{
				case PhysicsModelConstraintKind.Hinge:
					held.Hinge = true;
					break;

				case PhysicsModelConstraintKind.LimitedHinge:
					held.Hinge = true;
					held.TwistLimit = new Vector2( joint.Limit.X, joint.Limit.Y );
					break;

				case PhysicsModelConstraintKind.Ragdoll:
					held.SwingLimit = joint.SwingLimit;
					held.TwistLimit = new Vector2( joint.Limit.X, joint.Limit.Y );
					break;

				case PhysicsModelConstraintKind.BallAndSocket:
					break;

				default:
					continue;
			}

			worldJoints.Add( held );
		}
	}

	static void AddShape( PhysicsBodyBuilder body, PhysicsSolidShape shape, Transform toBody, float scale )
	{
		switch ( shape.Kind )
		{
			case PhysicsPhantomShapeKind.Sphere:
				body.AddSphere( new Sphere( toBody.PointToWorld( (Vector3)shape.Center * scale ), shape.Radius * scale ) );
				break;

			case PhysicsPhantomShapeKind.Pill:
			{
				var bottom = toBody.PointToWorld( (Vector3)shape.Bottom * scale );
				var top = toBody.PointToWorld( (Vector3)shape.Top * scale );
				if ( bottom.Distance( top ) < 0.01f )
					body.AddSphere( new Sphere( (bottom + top) * 0.5f, shape.Radius * scale ) );
				else
					body.AddCapsule( new Capsule( bottom, top, shape.Radius * scale ) );
				break;
			}

			case PhysicsPhantomShapeKind.Box:
				body.AddBox( ((Vector3)shape.HalfExtents + Vector3.One * MathF.Max( shape.Radius, 0 )) * scale,
					toBody.ToWorld( new Transform( (Vector3)shape.Center * scale, ToRotation( shape.Rotation ) ) ) );
				break;

			case PhysicsPhantomShapeKind.Hull:
				if ( shape.Points.Count >= 4 )
					body.AddHull( shape.Points.Select( p => toBody.PointToWorld( (Vector3)p * scale ) ).ToArray() );
				break;
		}
	}

	// Reads every collision region's first permutation BSP into a trace mesh off the main thread.
	public static PreparedTraceMesh PrepareTraceMesh( CollisionModelTag collision, RenderModelTag render, Transform[] pose, float scale )
	{
		var vertices = new List<Vector3>();
		var indices = new List<int>();
		foreach ( var region in collision.Regions )
		{
			var shown = render?.Regions.FirstOrDefault( r => r.Name == region.Name )?.Permutations.FirstOrDefault()?.Name;
			var permutation = region.Permutations.FirstOrDefault( p => p.Name == shown ) ?? region.Permutations.FirstOrDefault();
			if ( permutation is null )
				continue;

			foreach ( var bsp in permutation.Bsps )
			{
				if ( bsp.Bsp.Surfaces.Count == 0 )
					continue;

				var nodePose = bsp.Node >= 0 && pose is not null && bsp.Node < pose.Length ? pose[bsp.Node] : Transform.Zero;
				var first = vertices.Count;
				vertices.AddRange( bsp.Bsp.Vertices.Select( v => nodePose.PointToWorld( (Vector3)v * scale ) ) );
				foreach ( var surface in bsp.Bsp.Surfaces )
				{
					var corners = surface.Corners;
					for ( var i = 1; i + 1 < corners.Length; i++ )
					{
						indices.Add( first + corners[0] );
						indices.Add( first + corners[i] );
						indices.Add( first + corners[i + 1] );
					}
				}
			}
		}

		return new PreparedTraceMesh( vertices, indices );
	}

	static Rotation ToRotation( System.Numerics.Quaternion q ) => new( q.X, q.Y, q.Z, q.W );
}
