using System.Buffers.Binary;
using System.Numerics;
using Blam.Halo3;
using Blam.Halo3.Tags;
using Xunit;

namespace Blam.Tests.Tier1;

// Synthetic Halo 3 phmo constraint decoding, frame/limit normalization, node-body planning and world-joint extraction.
public sealed class Halo3PhysicsConstraintTests
{
	[Fact]
	public void DecodesAllConstraintTypesAndNodeEdgeFlagsFromSyntheticPhmo()
	{
		var strings = new Dictionary<uint, string>
		{
			[1] = "b_hinge",
			[2] = "b_elbow",
			[3] = "b_shoulder",
			[4] = "b_spring",
			[5] = "b_ball",
			[6] = "b_slider",
		};

		var buf = new SyntheticPhmoBuffer( 0x200 );

		// Node edge 0: marks LimitedHinge[0] rigid (flag bit 0) with friction 2.5.
		// Node edge 1: gives Ragdoll[0] friction 4.0 (overriding ragdoll's own 1.25).
		var edge0Constraints = buf.Alloc( PhysicsModelPlan.NodeEdgeConstraintSize );
		buf.WriteI16( edge0Constraints + 0x00, (short)PhysicsModelConstraintKind.LimitedHinge );
		buf.WriteI16( edge0Constraints + 0x02, 0 );
		buf.WriteU32( edge0Constraints + 0x04, 1 ); // rigid
		buf.WriteF32( edge0Constraints + 0x08, 2.5f );

		var edge1Constraints = buf.Alloc( PhysicsModelPlan.NodeEdgeConstraintSize );
		buf.WriteI16( edge1Constraints + 0x00, (short)PhysicsModelConstraintKind.Ragdoll );
		buf.WriteI16( edge1Constraints + 0x02, 0 );
		buf.WriteU32( edge1Constraints + 0x04, 0 );
		buf.WriteF32( edge1Constraints + 0x08, 4.0f );

		var edges = buf.Alloc( 2 * PhysicsModelPlan.NodeEdgeSize );
		buf.WriteI16( edges + 0x04, 0 );
		buf.WriteI16( edges + 0x06, 1 );
		buf.WriteBlock( edges + PhysicsModelPlan.NodeEdgeConstraintsOffset, 1, edge0Constraints );

		var edge1 = edges + PhysicsModelPlan.NodeEdgeSize;
		buf.WriteI16( edge1 + 0x04, 0 );
		buf.WriteI16( edge1 + 0x06, 2 );
		buf.WriteBlock( edge1 + PhysicsModelPlan.NodeEdgeConstraintsOffset, 1, edge1Constraints );
		buf.WriteBlock( PhysicsModelPlan.NodeEdgesBlockOffset, 2, edges );

		// Hinge (0x114, 0x78)
		var hinge = buf.Alloc( PhysicsModelPlan.HingeConstraintSize );
		WriteConstraintBase( buf, hinge, nameId: 1, nodeA: 0, nodeB: 1, posA: new( 1, 2, 3 ), posB: new( 4, 5, 6 ), edgeIndex: -1 );
		buf.WriteBlock( PhysicsModelPlan.HingeConstraintsBlockOffset, 1, hinge );

		// Limited Hinge (0x15C, 0x84)
		var limHinge = buf.Alloc( PhysicsModelPlan.LimitedHingeConstraintSize );
		WriteConstraintBase( buf, limHinge, nameId: 2, nodeA: 0, nodeB: 1, posA: new( 0, 0, 1 ), posB: Vector3.Zero, edgeIndex: 0 );
		buf.WriteF32( limHinge + 0x78, 0.5f ); // overridden by edge 0 friction (2.5)
		buf.WriteVec2( limHinge + 0x7C, new( -70f, 15f ) );
		buf.WriteBlock( PhysicsModelPlan.LimitedHingeConstraintsBlockOffset, 1, limHinge );

		// Ragdoll (0x120, 0x94)
		var ragdoll = buf.Alloc( PhysicsModelPlan.RagdollConstraintSize );
		WriteConstraintBase( buf, ragdoll, nameId: 3, nodeA: 0, nodeB: 2, posA: new( 0.1f, 0.2f, 0.3f ), posB: new( -0.1f, 0, 0 ), edgeIndex: 1 );
		buf.WriteVec2( ragdoll + 0x78, new( -15f, 20f ) );
		buf.WriteVec2( ragdoll + 0x80, new( -45f, 45f ) );
		buf.WriteVec2( ragdoll + 0x88, new( -60f, 10f ) );
		buf.WriteF32( ragdoll + 0x90, 1.25f ); // overridden by edge 1 friction (4.0)
		buf.WriteBlock( PhysicsModelPlan.RagdollConstraintsBlockOffset, 1, ragdoll );

		// Stiff Spring (0x174, 0x7C)
		var spring = buf.Alloc( PhysicsModelPlan.StiffSpringConstraintSize );
		WriteConstraintBase( buf, spring, nameId: 4, nodeA: 1, nodeB: 2, posA: Vector3.Zero, posB: Vector3.UnitZ, edgeIndex: -1 );
		buf.WriteF32( spring + 0x78, 0.75f );
		buf.WriteBlock( PhysicsModelPlan.StiffSpringConstraintsBlockOffset, 1, spring );

		// Ball and Socket (0x168, 0x78)
		var ball = buf.Alloc( PhysicsModelPlan.BallAndSocketConstraintSize );
		WriteConstraintBase( buf, ball, nameId: 5, nodeA: 2, nodeB: -1, posA: new( 0, 0, 2 ), posB: new( 0, 0, 2 ), edgeIndex: -1 );
		buf.WriteBlock( PhysicsModelPlan.BallAndSocketConstraintsBlockOffset, 1, ball );

		// Prismatic (0x180, 0x84)
		var prismatic = buf.Alloc( PhysicsModelPlan.PrismaticConstraintSize );
		WriteConstraintBase( buf, prismatic, nameId: 6, nodeA: 0, nodeB: 3, posA: Vector3.Zero, posB: Vector3.Zero, edgeIndex: -1 );
		buf.WriteVec2( prismatic + 0x78, new( -0.5f, 1.5f ) );
		buf.WriteF32( prismatic + 0x80, 9.0f );
		buf.WriteBlock( PhysicsModelPlan.PrismaticConstraintsBlockOffset, 1, prismatic );

		var reader = PhysicsTagReader.FromBytes( buf.ToArray(), 0, p => (int)p, id => strings.GetValueOrDefault( id, "" ) );
		var constraints = PhysicsModelPlan.ReadConstraints( reader );

		Assert.Equal( 6, constraints.Count );

		var cHinge = Assert.Single( constraints, c => c.Kind == PhysicsModelConstraintKind.Hinge );
		Assert.Equal( "b_hinge", cHinge.Name );
		Assert.Equal( new Vector3( 1, 2, 3 ), cHinge.A.Position );
		Assert.Equal( new Vector3( 4, 5, 6 ), cHinge.B.Position );
		Assert.False( cHinge.Rigid );

		var cLim = Assert.Single( constraints, c => c.Kind == PhysicsModelConstraintKind.LimitedHinge );
		Assert.Equal( "b_elbow", cLim.Name );
		Assert.True( cLim.Rigid );
		Assert.Equal( 2.5f, cLim.Friction );
		Assert.Equal( new Vector2( -70f, 15f ), cLim.Limit );

		var cRag = Assert.Single( constraints, c => c.Kind == PhysicsModelConstraintKind.Ragdoll );
		Assert.Equal( "b_shoulder", cRag.Name );
		Assert.False( cRag.Rigid );
		Assert.Equal( 4.0f, cRag.Friction );
		Assert.Equal( new Vector2( -15f, 20f ), cRag.Limit );
		Assert.Equal( new Vector2( -45f, 45f ), cRag.Cone );
		Assert.Equal( new Vector2( -60f, 10f ), cRag.Plane );

		var cSpring = Assert.Single( constraints, c => c.Kind == PhysicsModelConstraintKind.StiffSpring );
		Assert.Equal( "b_spring", cSpring.Name );
		Assert.Equal( 0.75f, cSpring.SpringLength );

		var cBall = Assert.Single( constraints, c => c.Kind == PhysicsModelConstraintKind.BallAndSocket );
		Assert.Equal( "b_ball", cBall.Name );
		Assert.Equal( 2, cBall.NodeA );
		Assert.Equal( -1, cBall.NodeB );

		var cPris = Assert.Single( constraints, c => c.Kind == PhysicsModelConstraintKind.Prismatic );
		Assert.Equal( "b_slider", cPris.Name );
		Assert.Equal( new Vector2( -0.5f, 1.5f ), cPris.Limit );
		Assert.Equal( 9.0f, cPris.Friction );
	}

	[Fact]
	public void ReadDefaultBodiesPicksFirstPermutationPerRegionAndUnlistedBodies()
	{
		var buf = new SyntheticPhmoBuffer( 0x200 );

		// Rigid bodies block count = 4 (body 3 is unlisted by any permutation).
		var dummyBodies = buf.Alloc( 4 * PhysicsModelPlan.RigidBodySize );
		buf.WriteBlock( PhysicsModelPlan.RigidBodiesBlockOffset, 4, dummyBodies );

		var p0Bodies = buf.Alloc( 2 * 2 );
		buf.WriteI16( p0Bodies + 0, 0 );
		buf.WriteI16( p0Bodies + 2, 1 );

		var p1Bodies = buf.Alloc( 2 );
		buf.WriteI16( p1Bodies + 0, 2 );

		var perms = buf.Alloc( 2 * PhysicsModelPlan.PermutationSize );
		buf.WriteBlock( perms + 0x04, 2, p0Bodies );
		buf.WriteBlock( perms + PhysicsModelPlan.PermutationSize + 0x04, 1, p1Bodies );

		var regions = buf.Alloc( PhysicsModelPlan.RegionSize );
		buf.WriteBlock( regions + 0x04, 2, perms );
		buf.WriteBlock( PhysicsModelPlan.RegionsBlockOffset, 1, regions );

		var reader = PhysicsTagReader.FromBytes( buf.ToArray(), 0, p => (int)p );
		var defaults = PhysicsModelPlan.ReadDefaultBodies( reader );

		Assert.NotNull( defaults );
		Assert.Contains( 0, defaults );
		Assert.Contains( 1, defaults );
		Assert.DoesNotContain( 2, defaults );
		Assert.Contains( 3, defaults );
	}

	[Fact]
	public void ReachOffsetsShiftConstraintsUseBit1ForRigidAndDecodeMultiConstraintEdges()
	{
		var o = Gen3Game.HaloReach.Offsets.PhysicsModel;
		var strings = new Dictionary<uint, string>
		{
			[1] = "physical_child_hinge",
			[2] = "rigid_hinge",
			[3] = "ragdoll_joint",
		};

		var buf = new SyntheticPhmoBuffer( 0x200 );

		// One edge with two 0x24-byte constraints: bit 0 is Is Physical Child (not rigid in Reach), bit 1 is Is Rigid.
		var edgeConstraints = buf.Alloc( 2 * o.NodeEdgeConstraintSize );
		buf.WriteI16( edgeConstraints + 0x00, (short)PhysicsModelConstraintKind.LimitedHinge );
		buf.WriteI16( edgeConstraints + 0x02, 0 );
		buf.WriteU32( edgeConstraints + 0x04, 1 ); // bit 0: Is Physical Child
		buf.WriteF32( edgeConstraints + 0x08, 1.5f );

		var c1 = edgeConstraints + o.NodeEdgeConstraintSize;
		buf.WriteI16( c1 + 0x00, (short)PhysicsModelConstraintKind.LimitedHinge );
		buf.WriteI16( c1 + 0x02, 1 );
		buf.WriteU32( c1 + 0x04, 2 ); // bit 1: Is Rigid
		buf.WriteF32( c1 + 0x08, 3.5f );

		var edges = buf.Alloc( PhysicsModelPlan.NodeEdgeSize );
		buf.WriteI16( edges + 0x04, 0 );
		buf.WriteI16( edges + 0x06, 1 );
		buf.WriteBlock( edges + PhysicsModelPlan.NodeEdgeConstraintsOffset, 2, edgeConstraints );
		buf.WriteBlock( o.NodeEdges, 1, edges );

		var limHinges = buf.Alloc( 2 * PhysicsModelPlan.LimitedHingeConstraintSize );
		WriteConstraintBase( buf, limHinges, nameId: 1, nodeA: 0, nodeB: -1, posA: Vector3.Zero, posB: Vector3.Zero, edgeIndex: 0 );
		buf.WriteVec2( limHinges + 0x7C, new( -30f, 30f ) );
		var lim1 = limHinges + PhysicsModelPlan.LimitedHingeConstraintSize;
		WriteConstraintBase( buf, lim1, nameId: 2, nodeA: 0, nodeB: 1, posA: Vector3.Zero, posB: Vector3.Zero, edgeIndex: 0 );
		buf.WriteVec2( lim1 + 0x7C, new( -10f, 10f ) );
		buf.WriteBlock( o.LimitedHinges, 2, limHinges );

		var ragdoll = buf.Alloc( PhysicsModelPlan.RagdollConstraintSize );
		WriteConstraintBase( buf, ragdoll, nameId: 3, nodeA: 1, nodeB: 2, posA: Vector3.UnitX, posB: Vector3.UnitY, edgeIndex: -1 );
		buf.WriteVec2( ragdoll + 0x78, new( -15f, 15f ) );
		buf.WriteF32( ragdoll + 0x90, 2.0f );
		buf.WriteBlock( o.Ragdolls, 1, ragdoll );

		// Regions (+0x130) and RigidBodies (+0x5C, 0xD0) for Reach default-body lookup.
		var dummyBodies = buf.Alloc( 3 * o.RigidBodySize );
		buf.WriteBlock( o.RigidBodies, 3, dummyBodies );
		var p0Bodies = buf.Alloc( 2 );
		buf.WriteI16( p0Bodies, 0 );
		var p1Bodies = buf.Alloc( 2 );
		buf.WriteI16( p1Bodies, 1 );
		var perms = buf.Alloc( 2 * PhysicsModelPlan.PermutationSize );
		buf.WriteBlock( perms + 0x04, 1, p0Bodies );
		buf.WriteBlock( perms + PhysicsModelPlan.PermutationSize + 0x04, 1, p1Bodies );
		var regions = buf.Alloc( PhysicsModelPlan.RegionSize );
		buf.WriteBlock( regions + 0x04, 2, perms );
		buf.WriteBlock( o.Regions, 1, regions );

		var reader = PhysicsTagReader.FromBytes( buf.ToArray(), 0, p => (int)p, id => strings.GetValueOrDefault( id, "" ), o );
		var constraints = PhysicsModelPlan.ReadConstraints( reader );

		Assert.Equal( 3, constraints.Count );
		var child = Assert.Single( constraints, c => c.Name == "physical_child_hinge" );
		Assert.False( child.Rigid );
		Assert.Equal( 1.5f, child.Friction );

		var rigid = Assert.Single( constraints, c => c.Name == "rigid_hinge" );
		Assert.True( rigid.Rigid );
		Assert.Equal( 3.5f, rigid.Friction );

		var rag = Assert.Single( constraints, c => c.Name == "ragdoll_joint" );
		Assert.False( rag.Rigid );
		Assert.Equal( 2.0f, rag.Friction );

		var defaults = PhysicsModelPlan.ReadDefaultBodies( reader );
		Assert.NotNull( defaults );
		Assert.Contains( 0, defaults );
		Assert.DoesNotContain( 1, defaults );
		Assert.Contains( 2, defaults );
	}

	[Fact]
	public void RagdollJointNegatesTwistOrdersBoundsAndPlansIntermediateNodes()
	{
		string[] nodes = ["pelvis", "spine", "head"];
		int[] parents = [-1, 0, 1];
		(Vector3, Quaternion)[] pose =
		[
			(new Vector3( 0, 0, 1 ), Quaternion.Identity),
			(new Vector3( 0, 0, 1.3f ), Quaternion.Identity),
			(new Vector3( 0, 0, 1.7f ), Quaternion.Identity),
		];

		var bodies = new[]
		{
			MakeBody( index: 0, node: 0, PhysicsMotion.Box, mass: 20 ),
			MakeBody( index: 1, node: 2, PhysicsMotion.Box, mass: 8 ),
		};

		var frame = IdentityFrame( Vector3.Zero );
		var constraints = new[]
		{
			new PhysicsModelConstraint( PhysicsModelConstraintKind.Ragdoll, "b_head", NodeA: 0, NodeB: 2, frame, frame,
				Rigid: false, Limit: new Vector2( -10f, 25f ), Cone: new Vector2( -45f, 50f ), Plane: new Vector2( 40f, -30f ), Friction: 1f, SpringLength: 0 ),
		};

		var plan = PhysicsModelPlan.Build( nodes, bodies, constraints, nodes, parents, pose );

		Assert.Equal( 2, plan.Bodies.Count );
		Assert.True( plan.Simulated );
		Assert.True( plan.HasJoints );
		Assert.Empty( plan.WorldJoints );

		var joint = Assert.Single( plan.Joints );
		Assert.Equal( 0, joint.BodyA );
		Assert.Equal( 1, joint.BodyB );
		Assert.Equal( new Vector2( -25f, 10f ), joint.Limit );
		Assert.Equal( new Vector2( -30f, 40f ), joint.Plane );

		Assert.Equal( 3, plan.Nodes.Count );
		Assert.Equal( PhysicsNodePose.Body, plan.Nodes[0].Pose );
		Assert.Equal( 0, plan.Nodes[0].Body );
		Assert.Equal( PhysicsNodePose.Default, plan.Nodes[1].Pose );
		Assert.Equal( 0, plan.Nodes[1].Body );
		Assert.True( Vector3.Distance( new Vector3( 0, 0, 0.3f ), plan.Nodes[1].Position ) < 1e-4f );
		Assert.Equal( PhysicsNodePose.Body, plan.Nodes[2].Pose );
		Assert.Equal( 1, plan.Nodes[2].Body );
	}

	[Fact]
	public void ExtractsWorldJointsForBodilessAnchorsFlippedWorldJointsAndRigidConstraints()
	{
		string[] nodes = ["beam", "lamp", "root_anchor", "arm"];
		int[] parents = [-1, -1, -1, -1];
		(Vector3, Quaternion)[] pose =
		[
			(new Vector3( 0, 0, 2 ), Quaternion.Identity),
			(new Vector3( 1, 0, 1.5f ), Quaternion.Identity),
			(new Vector3( 1, 0, 2.2f ), Quaternion.Identity),
			(new Vector3( 2, 0, 1 ), Quaternion.Identity),
		];

		var bodies = new[]
		{
			MakeBody( index: 0, node: 0, PhysicsMotion.Box, mass: 12 ),
			MakeBody( index: 1, node: 1, PhysicsMotion.Box, mass: 3 ),
			MakeBody( index: 2, node: 3, PhysicsMotion.Box, mass: 5 ),
		};

		var constraints = new[]
		{
			// Normal world joint: NodeB = -1.
			new PhysicsModelConstraint( PhysicsModelConstraintKind.LimitedHinge, "hang_beam", NodeA: 0, NodeB: -1,
				IdentityFrame( new Vector3( 0, 0, 0.5f ) ), IdentityFrame( Vector3.Zero ),
				Rigid: false, Limit: new Vector2( 35f, -35f ), default, default, 0, 0 ),

			// Reversed world joint: NodeA is bodiless root_anchor (2), NodeB is lamp (1).
			new PhysicsModelConstraint( PhysicsModelConstraintKind.Ragdoll, "hang_lamp", NodeA: 2, NodeB: 1,
				IdentityFrame( Vector3.Zero ), IdentityFrame( new Vector3( 0, 0, 0.25f ) ),
				Rigid: false, Limit: new Vector2( -15f, 20f ), Cone: new Vector2( -30f, 45f ), Plane: new Vector2( -20f, 20f ), 0, 0 ),

			// Rigid world joint: holds arm fixed.
			new PhysicsModelConstraint( PhysicsModelConstraintKind.LimitedHinge, "fixed_arm", NodeA: 3, NodeB: -1,
				IdentityFrame( Vector3.Zero ), IdentityFrame( Vector3.Zero ),
				Rigid: true, Limit: new Vector2( -10f, 10f ), default, default, 0, 0 ),
		};

		var plan = PhysicsModelPlan.Build( nodes, bodies, constraints, nodes, parents, pose );

		Assert.Equal( 3, plan.Joints.Count );
		Assert.All( plan.Joints, j => Assert.Equal( -1, j.BodyB ) );
		Assert.Equal( 3, plan.WorldJoints.Count );

		var wBeam = plan.WorldJoints[0];
		Assert.Equal( 0, wBeam.Body );
		Assert.Equal( "beam", wBeam.Node );
		Assert.False( wBeam.Rigid );
		Assert.True( Vector3.Distance( new Vector3( 0, 0, 2.5f ), wBeam.FramePosition ) < 1e-4f );
		Assert.True( Vector3.Distance( new Vector3( 0, 0, 2.5f ), wBeam.AnchorPosition ) < 1e-4f );
		Assert.Equal( new Vector2( -35f, 35f ), wBeam.Limit );

		var wLamp = plan.WorldJoints[1];
		Assert.Equal( 1, wLamp.Body );
		Assert.Equal( "lamp", wLamp.Node );
		Assert.Equal( PhysicsModelConstraintKind.Ragdoll, wLamp.Kind );
		Assert.Equal( 45f, wLamp.SwingLimit );
		Assert.True( Vector3.Distance( new Vector3( 1, 0, 1.75f ), wLamp.FramePosition ) < 1e-4f );

		var wArm = plan.WorldJoints[2];
		Assert.Equal( 2, wArm.Body );
		Assert.True( wArm.Rigid );
	}

	[Fact]
	public void ReversedHingeAxisTurnsBodyBFrameToAlignWithBodyA()
	{
		string[] nodes = ["mount", "door"];
		int[] parents = [-1, 0];
		(Vector3, Quaternion)[] pose =
		[
			(Vector3.Zero, Quaternion.Identity),
			(new Vector3( 1, 0, 0 ), Quaternion.Identity),
		];

		var bodies = new[]
		{
			MakeBody( 0, 0, PhysicsMotion.Fixed, 10 ),
			MakeBody( 1, 1, PhysicsMotion.Box, 10 ),
		};

		var frameA = new PhysicsModelConstraintFrame( Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, Vector3.Zero );
		// Reversed up axis (-Z) while remaining right-handed (Forward=X, Left=-Y, Up=-Z).
		var frameB = new PhysicsModelConstraintFrame( Vector3.UnitX, -Vector3.UnitY, -Vector3.UnitZ, Vector3.Zero );
		var constraints = new[]
		{
			new PhysicsModelConstraint( PhysicsModelConstraintKind.Hinge, "hinge_door", 0, 1, frameA, frameB, false, default, default, default, 0, 0 ),
		};

		var plan = PhysicsModelPlan.Build( nodes, bodies, constraints, nodes, parents, pose );
		var joint = Assert.Single( plan.Joints );

		var zA = Vector3.Transform( Vector3.UnitZ, joint.RotationA );
		var zB = Vector3.Transform( Vector3.UnitZ, joint.RotationB );
		Assert.True( Vector3.Dot( zA, zB ) > 0.999f );
	}

	[Fact]
	public void CombinesMultipleRigidBodiesOnSameNodeAndPreservesFixedMotion()
	{
		string[] nodes = ["base", "flap"];
		int[] parents = [-1, 0];
		(Vector3, Quaternion)[] pose =
		[
			(Vector3.Zero, Quaternion.Identity),
			(new Vector3( 0, 0, 1 ), Quaternion.Identity),
		];

		var b0 = MakeBody( 0, 0, PhysicsMotion.Fixed, mass: 2, com: new Vector3( 0, 0, 0 ) );
		var b1 = MakeBody( 1, 0, PhysicsMotion.Box, mass: 3, com: new Vector3( 0, 0, 5 ) );
		var b2 = MakeBody( 2, 1, PhysicsMotion.Box, mass: 4, com: Vector3.Zero );

		var plan = PhysicsModelPlan.Build( nodes, [b0, b1, b2], [], nodes, parents, pose );

		Assert.Equal( 2, plan.Bodies.Count );
		Assert.Equal( PhysicsMotion.Fixed, plan.Bodies[0].Motion );
		Assert.Equal( 5f, plan.Bodies[0].Mass );
		Assert.Equal( 2, plan.Bodies[0].Shapes.Count );
		Assert.True( Vector3.Distance( new Vector3( 0, 0, 3 ), plan.Bodies[0].CenterOfMass ) < 1e-4f );
		Assert.Equal( PhysicsMotion.Box, plan.Bodies[1].Motion );
		Assert.True( plan.Simulated );
	}

	static PhysicsModelConstraintFrame IdentityFrame( Vector3 position ) =>
		new( Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, position );

	static PhysicsModelBodyData MakeBody( int index, int node, PhysicsMotion motion, float mass, Vector3 com = default )
	{
		var shape = new PhysicsSolidShape( PhysicsPhantomShapeKind.Box, "hard_metal_thin", Vector3.Zero, Quaternion.Identity, new Vector3( 0.25f, 0.25f, 0.25f ), 0.01f, default, default, [] );
		return new PhysicsModelBodyData( index, node, motion, mass, com, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, 0.1f, 0.2f, [shape], Default: true, Flags: 0 );
	}

	static void WriteConstraintBase( SyntheticPhmoBuffer buf, int at, uint nameId, short nodeA, short nodeB, Vector3 posA, Vector3 posB, short edgeIndex )
	{
		buf.WriteU32( at + 0x00, nameId );
		buf.WriteI16( at + 0x04, nodeA );
		buf.WriteI16( at + 0x06, nodeB );
		WriteFrame( buf, at + 0x08, posA );
		WriteFrame( buf, at + 0x3C, posB );
		buf.WriteI16( at + 0x70, edgeIndex );
	}

	static void WriteFrame( SyntheticPhmoBuffer buf, int at, Vector3 pos )
	{
		buf.WriteF32( at + 0x00, 1f );
		buf.WriteVec3( at + 0x04, Vector3.UnitX );
		buf.WriteVec3( at + 0x10, Vector3.UnitY );
		buf.WriteVec3( at + 0x1C, Vector3.UnitZ );
		buf.WriteVec3( at + 0x28, pos );
	}

	sealed class SyntheticPhmoBuffer( int rootSize )
	{
		readonly List<byte> _data = new( new byte[rootSize] );

		public int Alloc( int size )
		{
			var offset = _data.Count;
			_data.AddRange( new byte[size] );
			return offset;
		}

		public void WriteBlock( int fieldOffset, int count, int elementOffset )
		{
			WriteI32( fieldOffset + 0, count );
			WriteU32( fieldOffset + 4, (uint)elementOffset );
			WriteU32( fieldOffset + 8, 0 );
		}

		public void WriteI16( int at, short value )
		{
			Span<byte> b = stackalloc byte[2];
			BinaryPrimitives.WriteInt16LittleEndian( b, value );
			Copy( at, b );
		}

		public void WriteI32( int at, int value )
		{
			Span<byte> b = stackalloc byte[4];
			BinaryPrimitives.WriteInt32LittleEndian( b, value );
			Copy( at, b );
		}

		public void WriteU32( int at, uint value )
		{
			Span<byte> b = stackalloc byte[4];
			BinaryPrimitives.WriteUInt32LittleEndian( b, value );
			Copy( at, b );
		}

		public void WriteF32( int at, float value )
		{
			Span<byte> b = stackalloc byte[4];
			BinaryPrimitives.WriteSingleLittleEndian( b, value );
			Copy( at, b );
		}

		public void WriteVec2( int at, Vector2 v )
		{
			WriteF32( at, v.X );
			WriteF32( at + 4, v.Y );
		}

		public void WriteVec3( int at, Vector3 v )
		{
			WriteF32( at, v.X );
			WriteF32( at + 4, v.Y );
			WriteF32( at + 8, v.Z );
		}

		void Copy( int at, ReadOnlySpan<byte> bytes )
		{
			for ( var i = 0; i < bytes.Length; i++ )
				_data[at + i] = bytes[i];
		}

		public byte[] ToArray() => _data.ToArray();
	}
}
