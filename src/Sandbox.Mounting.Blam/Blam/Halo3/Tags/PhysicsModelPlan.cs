using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace Blam.Halo3.Tags;

// Inside the namespace so these win over s&box's global vector types when this compiles into the mount.
using Matrix4x4 = System.Numerics.Matrix4x4;
using Quaternion = System.Numerics.Quaternion;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

// Havok constraint types in a Halo 3 physics model (phmo), matching node edge constraint type values 0..5.
public enum PhysicsModelConstraintKind
{
	Hinge = 0,
	LimitedHinge = 1,
	Ragdoll = 2,
	StiffSpring = 3,
	BallAndSocket = 4,
	Prismatic = 5,
}

// A constraint's frame in its node's space: Havok's axis is Forward.
public sealed record PhysicsModelConstraintFrame( Vector3 Forward, Vector3 Left, Vector3 Up, Vector3 Position );

// A raw Havok constraint decoded from a Halo 3 phmo tag; NodeB -1 holds NodeA to the object itself.
// Limit is a limited hinge's angle, a ragdoll's twist or a prismatic's travel; Cone and Plane are a ragdoll's (degrees).
// Rigid: its node edge marks it rigid (flag bit 0). Friction prefers the node edge's friction when non-zero.
public sealed record PhysicsModelConstraint( PhysicsModelConstraintKind Kind, string Name, int NodeA, int NodeB, PhysicsModelConstraintFrame A, PhysicsModelConstraintFrame B,
	bool Rigid, Vector2 Limit, Vector2 Cone, Vector2 Plane, float Friction, float SpringLength );

// One rigid body combined with its solid shapes and inertia/flags decoded from the Halo 3 phmo tag (0x58, 0xC0 each).
public sealed record PhysicsModelBodyData( int Index, int Node, PhysicsMotion Motion, float Mass, Vector3 CenterOfMass, Vector3 InertiaX,
	Vector3 InertiaY, Vector3 InertiaZ, float LinearDamping, float AngularDamping, IReadOnlyList<PhysicsSolidShape> Shapes, bool Default, int Flags );

// A body to build: a node's rigid bodies as one, in the node's space (or model space when OnBone is false).
public sealed record PhysicsPlanBody( string Node, int RenderNode, bool OnBone, Vector3 BindPosition, Quaternion BindRotation, PhysicsMotion Motion, float Mass,
	Vector3 CenterOfMass, Vector3 Inertia, Quaternion InertiaRotation, float LinearDamping, float AngularDamping, IReadOnlyList<PhysicsSolidShape> Shapes,
	IReadOnlyList<int> RigidBodies, int Flags )
{
	public string Material => Shapes.Count > 0 ? Shapes[0].Material : "";
	public bool Simulated => Motion is not (PhysicsMotion.Keyframed or PhysicsMotion.Fixed);
}

// A joint between two planned bodies, its frames in each body's space; BodyB -1 holds BodyA to the object (frame B in object space).
// Frame z is the hinge axis or a ragdoll's twist axis, and a ragdoll's x is its plane axis. Angles are degrees.
public sealed record PhysicsPlanJoint( PhysicsModelConstraintKind Kind, string Name, int BodyA, int BodyB, Vector3 PositionA, Quaternion RotationA,
	Vector3 PositionB, Quaternion RotationB, bool Rigid, Vector2 Limit, Vector2 Cone, Vector2 Plane, float Friction, float SpringLength );

// A joint anchoring a planned body to the world where the object is placed (BodyB < 0 in PhysicsModelPlan.Joints).
// FramePosition/FrameRotation are in model space (world units), AnchorPosition/AnchorRotation in object space (world units).
public sealed record PhysicsPlanWorldJoint( int Body, string Node, PhysicsModelConstraintKind Kind, bool Rigid, Vector3 FramePosition, Quaternion FrameRotation,
	Vector3 AnchorPosition, Quaternion AnchorRotation, Vector2 Limit, float SwingLimit );

// A phantom's shape in the model's space, and the phantom type it applies.
public sealed record PhysicsPlanPhantom( int Index, string Node, PhysicsPhantom Phantom );

public enum PhysicsNodePose
{
	// The node's body moves it.
	Body,

	// Its parent's pose times its default pose, so it stays at Position and Rotation in Body's space.
	Default,

	// Its parent's pose times its pose in the animation, which Halo stops sampling while the object's physics moves it.
	Animation,
}

// How Halo poses a render model node while the physics model moves the object (a ragdoll); Body moves it, -1 for none.
public sealed record PhysicsPlanNode( string Node, string Parent, PhysicsNodePose Pose, int Body, Vector3 Position, Quaternion Rotation );

// Lightweight read view over a Halo 3 phmo struct, backed either by a CacheFile TagView or a synthetic byte buffer for unit tests.
public readonly struct PhysicsTagReader
{
	readonly TagView _tag;
	readonly byte[] _bytes;
	readonly int _offset;
	readonly Func<uint, int> _resolvePointer;
	readonly Func<uint, string> _resolveString;

	public bool IsNull => _tag.IsNull && _bytes is null;

	PhysicsTagReader( TagView tag )
	{
		_tag = tag;
		_bytes = null;
		_offset = 0;
		_resolvePointer = null;
		_resolveString = null;
	}

	PhysicsTagReader( byte[] bytes, int offset, Func<uint, int> resolvePointer, Func<uint, string> resolveString )
	{
		_tag = default;
		_bytes = bytes;
		_offset = offset;
		_resolvePointer = resolvePointer;
		_resolveString = resolveString;
	}

	public static PhysicsTagReader FromTag( TagView tag ) => new( tag );

	public static PhysicsTagReader FromBytes( byte[] bytes, int offset = 0, Func<uint, int> resolvePointer = null, Func<uint, string> resolveString = null ) =>
		new( bytes, offset, resolvePointer ?? (p => (int)p), resolveString ?? (_ => "") );

	public short I16( int field ) => _bytes is null ? _tag.I16( field ) : BinaryPrimitives.ReadInt16LittleEndian( _bytes.AsSpan( _offset + field, 2 ) );
	public ushort U16( int field ) => _bytes is null ? _tag.U16( field ) : BinaryPrimitives.ReadUInt16LittleEndian( _bytes.AsSpan( _offset + field, 2 ) );
	public int I32( int field ) => _bytes is null ? _tag.I32( field ) : BinaryPrimitives.ReadInt32LittleEndian( _bytes.AsSpan( _offset + field, 4 ) );
	public uint U32( int field ) => _bytes is null ? _tag.U32( field ) : BinaryPrimitives.ReadUInt32LittleEndian( _bytes.AsSpan( _offset + field, 4 ) );
	public float F32( int field ) => _bytes is null ? _tag.F32( field ) : BinaryPrimitives.ReadSingleLittleEndian( _bytes.AsSpan( _offset + field, 4 ) );
	public Vector2 Vec2( int field ) => new( F32( field ), F32( field + 4 ) );
	public Vector3 Vec3( int field ) => new( F32( field ), F32( field + 4 ), F32( field + 8 ) );
	public string StringId( int field ) => _bytes is null ? _tag.StringId( field ) ?? "" : _resolveString( U32( field ) ) ?? "";

	public int Count( int field ) => Math.Max( 0, I32( field ) );

	// The phmo layout of the game the tag comes from; Halo 3's for a byte buffer.
	public PhysicsModelOffsets Offsets => _bytes is null && !_tag.IsNull ? _tag.Cache.Game.Offsets.PhysicsModel : Halo3Offsets;

	static readonly PhysicsModelOffsets Halo3Offsets = new();

	public IReadOnlyList<PhysicsTagReader> Block( int field, int elementSize )
	{
		if ( _bytes is null )
		{
			var views = _tag.Block( field, elementSize );
			if ( views.Count == 0 )
				return Array.Empty<PhysicsTagReader>();
			var list = new PhysicsTagReader[views.Count];
			for ( var i = 0; i < views.Count; i++ )
				list[i] = new PhysicsTagReader( views[i] );
			return list;
		}

		var count = I32( field );
		var pointer = U32( field + 4 );
		if ( count <= 0 || pointer == 0 )
			return Array.Empty<PhysicsTagReader>();

		var first = _resolvePointer( pointer );
		if ( first < 0 || first + (long)count * elementSize > _bytes.Length )
			return Array.Empty<PhysicsTagReader>();

		var elements = new PhysicsTagReader[count];
		for ( var i = 0; i < count; i++ )
			elements[i] = new PhysicsTagReader( _bytes, first + i * elementSize, _resolvePointer, _resolveString );
		return elements;
	}
}

// How a Halo 3 model's physics model (phmo) becomes articulated rigid bodies, joints and world anchors, in world units.
// Mirrors Halo 2's PhysicsModelPlan: rigid bodies on the same node combine into one body at the render model node's default pose.
public sealed class PhysicsModelPlan
{
	// Verified Halo 3 phmo tag block offsets and element sizes (12-byte tag blocks: count, packed pointer, 0).
	public const int NodeEdgesBlockOffset = 0x4C;
	public const int NodeEdgeSize = 0x1C;
	public const int NodeEdgeConstraintsOffset = 0x08;
	public const int NodeEdgeConstraintSize = 0x0C;

	public const int RigidBodiesBlockOffset = 0x58;
	public const int RigidBodySize = 0xC0;

	public const int HingeConstraintsBlockOffset = 0x114;
	public const int HingeConstraintSize = 0x78;

	public const int RagdollConstraintsBlockOffset = 0x120;
	public const int RagdollConstraintSize = 0x94;

	public const int RegionsBlockOffset = 0x12C;
	public const int RegionSize = 0x10;
	public const int PermutationSize = 0x10;

	public const int NodesBlockOffset = 0x138;
	public const int NodeSize = 0x0C;

	public const int LimitedHingeConstraintsBlockOffset = 0x15C;
	public const int LimitedHingeConstraintSize = 0x84;

	public const int BallAndSocketConstraintsBlockOffset = 0x168;
	public const int BallAndSocketConstraintSize = 0x78;

	public const int StiffSpringConstraintsBlockOffset = 0x174;
	public const int StiffSpringConstraintSize = 0x7C;

	public const int PrismaticConstraintsBlockOffset = 0x180;
	public const int PrismaticConstraintSize = 0x84;

	public PhysicsModelTag PhysicsModel { get; }
	public IReadOnlyList<PhysicsPlanBody> Bodies { get; }
	public IReadOnlyList<PhysicsPlanJoint> Joints { get; }
	public IReadOnlyList<PhysicsPlanWorldJoint> WorldJoints { get; }
	public IReadOnlyList<PhysicsPlanPhantom> Phantoms { get; }

	// Every render model node of a model with bones; none for a model of one node.
	public IReadOnlyList<PhysicsPlanNode> Nodes { get; }

	public bool Simulated => Bodies.Any( b => b.Simulated );
	public bool HasJoints => Joints.Count > 0;

	PhysicsModelPlan( PhysicsModelTag physics, IReadOnlyList<string> physicsNodes, IReadOnlyList<PhysicsModelBodyData> rigidBodies,
		IReadOnlyList<PhysicsModelConstraint> constraints, IReadOnlyList<PhysicsPhantom> phantoms, RenderModelTag render,
		IReadOnlyList<string> renderNodeNames = null, IReadOnlyList<int> renderNodeParents = null,
		IReadOnlyList<(Vector3 Translation, Quaternion Rotation)> renderPose = null )
	{
		PhysicsModel = physics;
		var pose = renderPose ?? render?.DefaultPose() ?? [];
		var rNames = renderNodeNames ?? render?.Nodes.Select( n => n.Name ).ToArray() ?? [];
		var rParents = renderNodeParents ?? render?.Nodes.Select( n => n.Parent ).ToArray() ?? [];

		int RenderNode( int node )
		{
			if ( rNames.Count == 0 )
				return -1;

			var name = node >= 0 && node < physicsNodes.Count ? physicsNodes[node] : null;
			if ( !string.IsNullOrEmpty( name ) )
			{
				for ( var i = 0; i < rNames.Count; i++ )
				{
					if ( string.Equals( rNames[i], name, StringComparison.OrdinalIgnoreCase ) )
						return i;
				}
				return -1;
			}

			return node >= 0 && node < rNames.Count ? node : -1;
		}

		Matrix4x4 NodePose( int node )
		{
			var r = RenderNode( node );
			return r >= 0 && r < pose.Count
				? Matrix4x4.CreateFromQuaternion( pose[r].Rotation ) * Matrix4x4.CreateTranslation( pose[r].Translation )
				: Matrix4x4.Identity;
		}

		static int NodeOf( PhysicsModelBodyData body ) => Math.Max( body.Node, 0 );

		bool OnBone( int node ) => rNames.Count > 1 && RenderNode( node ) >= 0;

		Matrix4x4 ToBody( int node ) => OnBone( node ) ? Matrix4x4.Identity : NodePose( node );
		Quaternion ToBodyRotation( int node ) => Quaternion.Normalize( Quaternion.CreateFromRotationMatrix( ToBody( node ) ) );

		var bodies = new List<PhysicsPlanBody>();
		var bodyOfNode = new Dictionary<int, int>();
		foreach ( var group in rigidBodies.Where( b => b.Default && b.Shapes.Count > 0 ).GroupBy( NodeOf ) )
		{
			var node = group.Key;
			Matrix4x4.Decompose( OnBone( node ) ? NodePose( node ) : Matrix4x4.Identity, out _, out var rotation, out var translation );
			rotation = Quaternion.Normalize( rotation );
			var (mass, center, moments, axes) = Combine( group.ToList() );
			var toBody = ToBody( node );
			var motion = group.Any( b => b.Motion == PhysicsMotion.Fixed ) ? PhysicsMotion.Fixed
				: group.Any( b => b.Motion == PhysicsMotion.Keyframed ) ? PhysicsMotion.Keyframed
				: group.First().Motion;
			var nodeName = node >= 0 && node < physicsNodes.Count ? physicsNodes[node] : "";
			bodyOfNode[node] = bodies.Count;
			bodies.Add( new PhysicsPlanBody( nodeName, RenderNode( node ), OnBone( node ), translation, rotation, motion, mass,
				Vector3.Transform( center, toBody ), moments, Quaternion.Normalize( Quaternion.Concatenate( axes, ToBodyRotation( node ) ) ),
				group.First().LinearDamping, group.First().AngularDamping,
				group.SelectMany( b => b.Shapes ).Select( shape => Transform( shape, toBody ) ).ToList(),
				group.Select( b => b.Index ).ToList(), group.First().Flags ) );
		}
		Bodies = bodies;

		var joints = new List<PhysicsPlanJoint>();
		var worldJoints = new List<PhysicsPlanWorldJoint>();
		foreach ( var raw in constraints )
		{
			var c = raw;
			if ( !bodyOfNode.TryGetValue( c.NodeA, out var a ) )
			{
				// If NodeA has no body (e.g. a bodiless world/root node) while NodeB does, flip so BodyA is the dynamic body and BodyB is -1 (world).
				if ( !bodyOfNode.TryGetValue( c.NodeB, out a ) )
					continue;

				var flippedLimit = c.Kind is PhysicsModelConstraintKind.LimitedHinge or PhysicsModelConstraintKind.Ragdoll
					? new Vector2( -c.Limit.Y, -c.Limit.X )
					: c.Limit;
				c = c with { NodeA = c.NodeB, NodeB = c.NodeA, A = c.B, B = c.A, Limit = flippedLimit };
			}

			var b = bodyOfNode.GetValueOrDefault( c.NodeB, -1 );
			var ragdoll = c.Kind == PhysicsModelConstraintKind.Ragdoll;
			var rotationA = FrameRotation( c.A, ragdoll );
			var rotationB = FrameRotation( c.B, ragdoll );

			// Where B isn't a body, its frame goes to the object's space: a node's at its default pose, or the object's own where it has none.
			var poseA = NodePose( c.NodeA );
			var poseB = c.NodeB >= 0 ? NodePose( c.NodeB ) : Matrix4x4.Identity;
			var positionB = c.B.Position;
			if ( b < 0 )
			{
				rotationB = Quaternion.Normalize( Quaternion.Concatenate( rotationB, Quaternion.CreateFromRotationMatrix( poseB ) ) );
				positionB = Vector3.Transform( c.A.Position, poseA );
			}

			// A rigid joint holds its bodies as the default pose has them.
			var worldA = Quaternion.Normalize( Quaternion.Concatenate( rotationA, Quaternion.CreateFromRotationMatrix( poseA ) ) );
			if ( c.Rigid )
			{
				Matrix4x4.Invert( poseB, out var fromB );
				positionB = b >= 0 ? Vector3.Transform( Vector3.Transform( c.A.Position, poseA ), fromB ) : positionB;
				rotationB = b >= 0 ? Quaternion.Normalize( Quaternion.Concatenate( worldA, Quaternion.Conjugate( Quaternion.CreateFromRotationMatrix( poseB ) ) ) ) : worldA;
			}

			// Havok's hinge holds the axes on one line either way round; one that starts reversed turns B's frame over.
			var worldB = b >= 0 ? Quaternion.Normalize( Quaternion.Concatenate( rotationB, Quaternion.CreateFromRotationMatrix( poseB ) ) ) : rotationB;
			if ( !ragdoll && Vector3.Dot( Vector3.Transform( Vector3.UnitZ, worldA ), Vector3.Transform( Vector3.UnitZ, worldB ) ) < 0 )
				rotationB = Quaternion.Normalize( Quaternion.Concatenate( Quaternion.CreateFromAxisAngle( Vector3.UnitX, MathF.PI ), rotationB ) );

			if ( b >= 0 )
			{
				positionB = Vector3.Transform( positionB, ToBody( c.NodeB ) );
				rotationB = Quaternion.Normalize( Quaternion.Concatenate( rotationB, ToBodyRotation( c.NodeB ) ) );
			}

			// Order limited hinge and ragdoll bounds; a ragdoll's twist is A's plane axis from B's, so B's angle from A's is its negation.
			var limit = c.Kind is PhysicsModelConstraintKind.LimitedHinge || ragdoll
				? new Vector2( MathF.Min( c.Limit.X, c.Limit.Y ), MathF.Max( c.Limit.X, c.Limit.Y ) )
				: c.Limit;
			if ( ragdoll )
				limit = new Vector2( -limit.Y, -limit.X );
			var plane = new Vector2( MathF.Min( c.Plane.X, c.Plane.Y ), MathF.Max( c.Plane.X, c.Plane.Y ) );

			var plannedPosA = Vector3.Transform( c.A.Position, ToBody( c.NodeA ) );
			var plannedRotA = Quaternion.Normalize( Quaternion.Concatenate( rotationA, ToBodyRotation( c.NodeA ) ) );
			var joint = new PhysicsPlanJoint( c.Kind, c.Name, a, b, plannedPosA, plannedRotA, positionB, rotationB, c.Rigid, limit, c.Cone, plane, c.Friction, c.SpringLength );
			joints.Add( joint );

			if ( b < 0 )
			{
				var body = bodies[a];
				var framePos = body.BindPosition + Vector3.Transform( plannedPosA, body.BindRotation );
				var frameRot = Quaternion.Normalize( Quaternion.Concatenate( plannedRotA, body.BindRotation ) );
				var swing = ragdoll ? MathF.Max( MathF.Abs( c.Cone.X ), MathF.Abs( c.Cone.Y ) ) : 0f;
				worldJoints.Add( new PhysicsPlanWorldJoint( a, body.Node, c.Kind, c.Rigid, framePos, frameRot, positionB, rotationB, limit, swing ) );
			}
		}
		Joints = joints;
		WorldJoints = worldJoints;

		Phantoms = (phantoms ?? []).Select( p =>
		{
			var node = Math.Max( p.Node, 0 );
			var name = node < physicsNodes.Count ? physicsNodes[node] : "";
			return new PhysicsPlanPhantom( p.Index, name, TransformPhantom( p, NodePose( node ) ) );
		} ).ToList();

		Nodes = rNames.Count > 1 ? PlanNodes( rNames, rParents, pose, bodies ) : [];
	}

	// The plan for a Halo 3 model tag's physics model, or null if it has none.
	public static PhysicsModelPlan For( ModelTag model )
	{
		if ( model?.PhysicsModel is not { } phmoTag || PhysicsModelTag.For( phmoTag ) is not { } phmo )
			return null;

		var render = model.RenderModel is { } renderTag ? new RenderModelTag( renderTag ) : null;
		return For( phmo, render );
	}

	// The plan for a Halo 3 PhysicsModelTag and optional RenderModelTag.
	public static PhysicsModelPlan For( PhysicsModelTag physics, RenderModelTag render = null, IReadOnlyDictionary<string, string> permutations = null )
	{
		if ( physics is null )
			return null;

		var reader = PhysicsTagReader.FromTag( physics.Tag.Data );
		var bodies = ReadRigidBodies( physics, reader, permutations );
		var constraints = ReadConstraints( reader );
		return new PhysicsModelPlan( physics, physics.Nodes, bodies, constraints, physics.Phantoms, render );
	}

	// Builds a plan directly from synthetic / pre-decoded data (used by Tier 1 tests without a cache file).
	public static PhysicsModelPlan Build( IReadOnlyList<string> physicsNodes, IReadOnlyList<PhysicsModelBodyData> rigidBodies,
		IReadOnlyList<PhysicsModelConstraint> constraints, IReadOnlyList<string> renderNodeNames = null,
		IReadOnlyList<int> renderNodeParents = null, IReadOnlyList<(Vector3 Translation, Quaternion Rotation)> renderPose = null ) =>
		new( null, physicsNodes, rigidBodies, constraints, [], null, renderNodeNames, renderNodeParents, renderPose );

	// Decodes the rigid bodies from a Halo 3 phmo tag together with their shapes, inertia tensors, flags and default-permutation membership.
	static List<PhysicsModelBodyData> ReadRigidBodies( PhysicsModelTag physics, PhysicsTagReader data, IReadOnlyDictionary<string, string> permutations )
	{
		var at = data.Offsets;
		var rawBodies = data.Block( at.Move( RigidBodiesBlockOffset ), at.RigidBodySize );
		var defaults = ReadDefaultBodies( data, physics.RigidBodies, permutations );

		// Map PhysicsModelTag.ReadBodyShapes() back to rigid body indices in order.
		var shapesByBody = new IReadOnlyList<PhysicsSolidShape>[physics.RigidBodies.Count];
		var cursor = 0;
		foreach ( var entry in physics.ReadBodyShapes() )
		{
			while ( cursor < physics.RigidBodies.Count && !ReferenceEquals( physics.RigidBodies[cursor], entry.Body ) )
				cursor++;
			if ( cursor < physics.RigidBodies.Count )
				shapesByBody[cursor++] = entry.Shapes;
		}

		var result = new List<PhysicsModelBodyData>( physics.RigidBodies.Count );
		for ( var i = 0; i < physics.RigidBodies.Count; i++ )
		{
			var b = physics.RigidBodies[i];
			var hasRaw = i < rawBodies.Count;
			var raw = hasRaw ? rawBodies[i] : default;
			var flags = hasRaw ? raw.U16( 0x18 ) : 0;
			var com = hasRaw ? raw.Vec3( at.RigidBodyCenterOfMass ) : Vector3.Zero;
			var ix = hasRaw ? raw.Vec3( at.RigidBodyInertia ) : Vector3.UnitX;
			var iy = hasRaw ? raw.Vec3( at.RigidBodyInertia + 0x10 ) : Vector3.UnitY;
			var iz = hasRaw ? raw.Vec3( at.RigidBodyInertia + 0x20 ) : Vector3.UnitZ;
			var shapes = shapesByBody[i] ?? Array.Empty<PhysicsSolidShape>();
			var isDefault = defaults is null || defaults.Contains( i );

			result.Add( new PhysicsModelBodyData( i, b.Node, b.Motion, b.Mass, com, ix, iy, iz, b.LinearDamping, b.AngularDamping, shapes, isDefault, flags ) );
		}

		return result;
	}

	// Rigid body indices in each region's chosen permutation (the one permutations names for the region, else its first), plus any body no permutation lists; null for all bodies.
	public static HashSet<int> ReadDefaultBodies( PhysicsTagReader data, IReadOnlyList<PhysicsRigidBody> rigidBodies = null, IReadOnlyDictionary<string, string> permutations = null )
	{
		var at = data.Offsets;
		var regions = data.Block( at.Move( RegionsBlockOffset ), RegionSize );
		if ( regions.Count == 0 )
			return null;

		var bodies = new HashSet<int>();
		var listed = new HashSet<int>();
		foreach ( var region in regions )
		{
			var choices = region.Block( 0x04, PermutationSize );
			var wanted = permutations is not null && permutations.TryGetValue( region.StringId( 0 ), out var name ) ? name : null;
			var chosen = 0;
			for ( var i = 0; wanted is not null && i < choices.Count; i++ )
				if ( string.Equals( choices[i].StringId( 0 ), wanted, StringComparison.OrdinalIgnoreCase ) ) chosen = i;
			for ( var i = 0; i < choices.Count; i++ )
			{
				foreach ( var entry in choices[i].Block( 0x04, 0x02 ) )
				{
					int index = entry.I16( 0 );
					listed.Add( index );
					if ( i == chosen )
						bodies.Add( index );
				}
			}
		}

		var total = rigidBodies?.Count ?? data.Count( at.Move( RigidBodiesBlockOffset ) );
		for ( var i = 0; i < total; i++ )
		{
			if ( !listed.Contains( i ) )
				bodies.Add( i );
		}

		return bodies;
	}

	// Decodes every Havok constraint block (hinge, limited hinge, ragdoll, stiff spring, ball-and-socket, prismatic) and node edge flags/friction from a Halo 3 phmo.
	public static List<PhysicsModelConstraint> ReadConstraints( PhysicsTagReader data )
	{
		var rigid = new HashSet<(int Kind, int Index)>();
		var edgeFriction = new Dictionary<(int Edge, int Kind, int Index), float>();
		var at = data.Offsets;
		var edges = data.Block( at.Move( NodeEdgesBlockOffset ), NodeEdgeSize );
		for ( var edgeIndex = 0; edgeIndex < edges.Count; edgeIndex++ )
		{
			foreach ( var c in edges[edgeIndex].Block( NodeEdgeConstraintsOffset, NodeEdgeConstraintSize ) )
			{
				int kind = c.I16( 0x00 );
				int index = c.I16( 0x02 );
				if ( (c.U32( 0x04 ) & 1) != 0 )
					rigid.Add( (kind, index) );
				edgeFriction.TryAdd( (edgeIndex, kind, index), c.F32( 0x08 ) );
			}
		}

		var constraints = new List<PhysicsModelConstraint>();
		void Add( PhysicsModelConstraintKind kind, int blockOffset, int elementSize, Func<PhysicsTagReader, float, PhysicsModelConstraint, PhysicsModelConstraint> extra = null )
		{
			var block = data.Block( at.Move( blockOffset ), elementSize );
			for ( var i = 0; i < block.Count; i++ )
			{
				var c = block[i];
				var edgeIndex = c.I16( 0x70 );
				var baseConstraint = new PhysicsModelConstraint(
					kind,
					c.StringId( 0x00 ),
					c.I16( 0x04 ),
					c.I16( 0x06 ),
					ReadFrame( c, 0x08 ),
					ReadFrame( c, 0x3C ),
					rigid.Contains( ((int)kind, i) ),
					default, default, default, 0, 0 );
				var friction = edgeFriction.GetValueOrDefault( (edgeIndex, (int)kind, i) );
				constraints.Add( extra is null ? baseConstraint : extra( c, friction, baseConstraint ) );
			}
		}

		Add( PhysicsModelConstraintKind.Hinge, HingeConstraintsBlockOffset, HingeConstraintSize );
		Add( PhysicsModelConstraintKind.LimitedHinge, LimitedHingeConstraintsBlockOffset, LimitedHingeConstraintSize,
			( c, edge, x ) => x with { Friction = edge != 0 ? edge : c.F32( 0x78 ), Limit = c.Vec2( 0x7C ) } );
		Add( PhysicsModelConstraintKind.Ragdoll, RagdollConstraintsBlockOffset, RagdollConstraintSize,
			( c, edge, x ) => x with
			{
				Limit = c.Vec2( 0x78 ),
				Cone = c.Vec2( 0x80 ),
				Plane = c.Vec2( 0x88 ),
				Friction = edge != 0 ? edge : c.F32( 0x90 ),
			} );
		Add( PhysicsModelConstraintKind.StiffSpring, StiffSpringConstraintsBlockOffset, StiffSpringConstraintSize,
			( c, _, x ) => x with { SpringLength = c.F32( 0x78 ) } );
		Add( PhysicsModelConstraintKind.BallAndSocket, BallAndSocketConstraintsBlockOffset, BallAndSocketConstraintSize );
		Add( PhysicsModelConstraintKind.Prismatic, PrismaticConstraintsBlockOffset, PrismaticConstraintSize,
			( c, _, x ) => x with { Limit = c.Vec2( 0x78 ), Friction = c.F32( 0x80 ) } );

		return constraints;
	}

	// Constraint frame starting at its scale float: +0x00 scale, +0x04 forward, +0x10 left, +0x1C up, +0x28 position.
	static PhysicsModelConstraintFrame ReadFrame( PhysicsTagReader c, int scaleOffset ) =>
		new( c.Vec3( scaleOffset + 0x04 ), c.Vec3( scaleOffset + 0x10 ), c.Vec3( scaleOffset + 0x1C ), c.Vec3( scaleOffset + 0x28 ) );

	// A bodiless node with a body below it is held to the nearest body above it as the default pose has them.
	static List<PhysicsPlanNode> PlanNodes( IReadOnlyList<string> names, IReadOnlyList<int> parents,
		IReadOnlyList<(Vector3 Translation, Quaternion Rotation)> pose, List<PhysicsPlanBody> bodies )
	{
		var bodyOn = new int[names.Count];
		Array.Fill( bodyOn, -1 );
		for ( var i = 0; i < bodies.Count; i++ )
		{
			if ( bodies[i].OnBone && bodies[i].RenderNode >= 0 && bodies[i].RenderNode < bodyOn.Length )
				bodyOn[bodies[i].RenderNode] = i;
		}

		var aboveBody = new bool[names.Count];
		for ( var n = 0; n < names.Count; n++ )
		{
			if ( bodyOn[n] < 0 )
				continue;

			for ( var p = parents[n]; p >= 0 && p < names.Count && !aboveBody[p]; p = parents[p] )
				aboveBody[p] = true;
		}

		var planned = new List<PhysicsPlanNode>( names.Count );
		for ( var n = 0; n < names.Count; n++ )
		{
			var parentIndex = parents[n];
			var parent = parentIndex >= 0 && parentIndex < names.Count ? names[parentIndex] : null;
			if ( bodyOn[n] >= 0 )
			{
				planned.Add( new PhysicsPlanNode( names[n], parent, PhysicsNodePose.Body, bodyOn[n], Vector3.Zero, Quaternion.Identity ) );
				continue;
			}

			var followed = parentIndex;
			while ( followed >= 0 && followed < names.Count && bodyOn[followed] < 0 )
				followed = parents[followed];
			if ( !aboveBody[n] || parent is null || followed < 0 || n >= pose.Count || followed >= pose.Count )
			{
				planned.Add( new PhysicsPlanNode( names[n], parent, PhysicsNodePose.Animation, -1, Vector3.Zero, Quaternion.Identity ) );
				continue;
			}

			var inverse = Quaternion.Conjugate( pose[followed].Rotation );
			planned.Add( new PhysicsPlanNode( names[n], parent, PhysicsNodePose.Default, bodyOn[followed],
				Vector3.Transform( pose[n].Translation - pose[followed].Translation, inverse ),
				Quaternion.Normalize( inverse * pose[n].Rotation ) ) );
		}

		return planned;
	}

	// A frame's rotation with forward, left, up as x, y, z (hinge turns about up/z).
	// A ragdoll twists about left (z) and limits its plane against up (x).
	static Quaternion FrameRotation( PhysicsModelConstraintFrame frame, bool ragdoll )
	{
		var (x, y, z) = ragdoll ? (frame.Up, frame.Forward, frame.Left) : (frame.Forward, frame.Left, frame.Up);
		if ( x.LengthSquared() < 1e-8f || y.LengthSquared() < 1e-8f || z.LengthSquared() < 1e-8f )
			return Quaternion.Identity;
		var basis = new Matrix4x4( x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1 );
		return Quaternion.Normalize( Quaternion.CreateFromRotationMatrix( basis ) );
	}

	// Rigid bodies on one node as one: total mass, centre of mass, and inertia about it (parallel axes) as principal moments.
	static (float Mass, Vector3 Center, Vector3 Moments, Quaternion Axes) Combine( List<PhysicsModelBodyData> bodies )
	{
		var mass = bodies.Sum( b => b.Mass );
		var center = mass > 0 ? bodies.Aggregate( Vector3.Zero, ( s, b ) => s + b.CenterOfMass * b.Mass ) / mass : bodies[0].CenterOfMass;
		var x = Vector3.Zero;
		var y = Vector3.Zero;
		var z = Vector3.Zero;
		foreach ( var b in bodies )
		{
			var d = b.CenterOfMass - center;
			var dd = d.LengthSquared();
			x += b.InertiaX + b.Mass * new Vector3( dd - d.X * d.X, -d.X * d.Y, -d.X * d.Z );
			y += b.InertiaY + b.Mass * new Vector3( -d.Y * d.X, dd - d.Y * d.Y, -d.Y * d.Z );
			z += b.InertiaZ + b.Mass * new Vector3( -d.Z * d.X, -d.Z * d.Y, dd - d.Z * d.Z );
		}

		var (moments, axes) = PrincipalInertia( x, y, z );
		return (mass, center, moments, axes);
	}

	// An inertia tensor's rows as principal moments and the rotation from their axes to the node's (Jacobi's method).
	public static (Vector3 Moments, Quaternion Rotation) PrincipalInertia( Vector3 x, Vector3 y, Vector3 z )
	{
		var m = new double[3, 3];
		Vector3[] rows = [x, y, z];
		for ( var r = 0; r < 3; r++ )
		{
			m[r, 0] = rows[r].X;
			m[r, 1] = rows[r].Y;
			m[r, 2] = rows[r].Z;
		}

		var v = new double[3, 3] { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } };
		for ( var sweep = 0; sweep < 32; sweep++ )
		{
			var off = Math.Abs( m[0, 1] ) + Math.Abs( m[0, 2] ) + Math.Abs( m[1, 2] );
			if ( off < 1e-12 * (Math.Abs( m[0, 0] ) + Math.Abs( m[1, 1] ) + Math.Abs( m[2, 2] ) + 1e-30) )
				break;

			foreach ( var (p, q) in new[] { (0, 1), (0, 2), (1, 2) } )
			{
				if ( m[p, q] == 0 )
					continue;

				var theta = (m[q, q] - m[p, p]) / (2 * m[p, q]);
				var t = Math.Sign( theta == 0 ? 1 : theta ) / (Math.Abs( theta ) + Math.Sqrt( theta * theta + 1 ));
				var c = 1 / Math.Sqrt( t * t + 1 );
				var s = t * c;
				for ( var k = 0; k < 3; k++ )
				{
					var mkp = m[k, p];
					var mkq = m[k, q];
					m[k, p] = c * mkp - s * mkq;
					m[k, q] = s * mkp + c * mkq;
				}
				for ( var k = 0; k < 3; k++ )
				{
					var mpk = m[p, k];
					var mqk = m[q, k];
					m[p, k] = c * mpk - s * mqk;
					m[q, k] = s * mpk + c * mqk;
				}
				for ( var k = 0; k < 3; k++ )
				{
					var vkp = v[k, p];
					var vkq = v[k, q];
					v[k, p] = c * vkp - s * vkq;
					v[k, q] = s * vkp + c * vkq;
				}
			}
		}

		var ex = new Vector3( (float)v[0, 0], (float)v[1, 0], (float)v[2, 0] );
		var ey = new Vector3( (float)v[0, 1], (float)v[1, 1], (float)v[2, 1] );
		var ez = Vector3.Cross( ex, ey );
		var basis = new Matrix4x4( ex.X, ex.Y, ex.Z, 0, ey.X, ey.Y, ey.Z, 0, ez.X, ez.Y, ez.Z, 0, 0, 0, 0, 1 );
		return (new Vector3( (float)m[0, 0], (float)m[1, 1], (float)m[2, 2] ), Quaternion.Normalize( Quaternion.CreateFromRotationMatrix( basis ) ));
	}

	// A solid shape moved from its node's space by the node's pose.
	public static PhysicsSolidShape Transform( PhysicsSolidShape shape, Matrix4x4 pose )
	{
		Matrix4x4.Decompose( pose, out _, out var rotation, out _ );
		return shape with
		{
			Center = Vector3.Transform( shape.Center, pose ),
			Bottom = Vector3.Transform( shape.Bottom, pose ),
			Top = Vector3.Transform( shape.Top, pose ),
			Rotation = Quaternion.Normalize( Quaternion.Concatenate( shape.Rotation, rotation ) ),
			Points = shape.Points.Select( p => Vector3.Transform( p, pose ) ).ToList(),
		};
	}

	static PhysicsPhantom TransformPhantom( PhysicsPhantom phantom, Matrix4x4 pose )
	{
		Matrix4x4.Decompose( pose, out _, out var rotation, out _ );
		return phantom with
		{
			Center = Vector3.Transform( phantom.Center, pose ),
			Bottom = Vector3.Transform( phantom.Bottom, pose ),
			Top = Vector3.Transform( phantom.Top, pose ),
			Rotation = Quaternion.Normalize( Quaternion.Concatenate( phantom.Rotation, rotation ) ),
			Points = phantom.Points.Select( p => Vector3.Transform( p, pose ) ).ToList(),
		};
	}
}
