using System.Collections.Generic;
using System.Linq;

namespace Blam.Halo3.Tags;

// Inside the namespace so these win over s&box's global vector types when this compiles into the mount.
using Quaternion = System.Numerics.Quaternion;
using Vector3 = System.Numerics.Vector3;

// How Havok moves a rigid body (phmo rigid body +0x1A): the first four simulate, keyframed bodies follow animation, fixed ones never move.
public enum PhysicsMotion
{
	Sphere = 0,
	StabilizedSphere = 1,
	Box = 2,
	StabilizedBox = 3,
	Keyframed = 4,
	Fixed = 5,
}

// A physics model (phmo) rigid body: its node, motion, mass and damping (0 to 10).
public sealed record PhysicsRigidBody( int Node, int Region, int Permutation, PhysicsMotion Motion, float Mass, float LinearDamping, float AngularDamping )
{
	public bool Simulated => Motion is not (PhysicsMotion.Keyframed or PhysicsMotion.Fixed);
}

public enum PhysicsPhantomShapeKind
{
	Sphere,
	Pill,
	Box,
	Hull,
}

// A phantom's shape in its node's space (world units) and the phantom type it applies: a sphere has Center and Radius, a pill Bottom, Top and Radius,
// a box Center, Rotation and HalfExtents, a hull Points; Radius is the shell Havok keeps around a box or hull.
public sealed record PhysicsPhantom( int Index, int Node, PhysicsPhantomShapeKind Kind, int PhantomType, Vector3 Center, Quaternion Rotation, Vector3 HalfExtents,
	float Radius, Vector3 Bottom, Vector3 Top, IReadOnlyList<Vector3> Points );

// A solid Havok shape of a rigid body in its node's space (world units), with its global material name (empty for none).
// Sphere: Center and Radius; Pill: Bottom, Top and Radius; Box: Center, Rotation, HalfExtents and Radius (Havok convex shell); Hull: Points and Radius.
// Friction and Restitution are the shape header's (+0xC, +0x10).
public sealed record PhysicsSolidShape( PhysicsPhantomShapeKind Kind, string Material, Vector3 Center, Quaternion Rotation, Vector3 HalfExtents,
	float Radius, Vector3 Bottom, Vector3 Top, IReadOnlyList<Vector3> Points, float Friction = 1f, float Restitution = 0f );

// One rigid body of a physics model with all solid shapes it carries (phantoms omitted).
public sealed record PhysicsBodyShapes( PhysicsRigidBody Body, IReadOnlyList<PhysicsSolidShape> Shapes );

// A physics model (phmo): the object's mass (+0x4), its rigid bodies (+0x58, 0xC0 each), and its phantoms (+0x18C, 0x58 each) with their types (+0x34).
// A phantom holds one sphere, pill, box or polyhedron, whose material names its phantom type.
// Polyhedra keep their vertices four at a time (x, y and z rows) in the four vectors block, one polyhedron after another; lists keep their children in the list shapes block the same way.
public sealed class PhysicsModelTag
{
	public static readonly TagClass Class = new( "phmo" );

	enum ShapeType
	{
		Sphere = 0,
		Pill = 1,
		Box = 2,
		Polyhedron = 4,
		Phantom = 6,
		List = 14,
		Mopp = 15,
	}

	public TagEntry Tag { get; }
	public float Mass { get; }
	public IReadOnlyList<PhysicsRigidBody> RigidBodies { get; }
	public IReadOnlyList<PhantomType> PhantomTypes { get; }
	public IReadOnlyList<PhysicsPhantom> Phantoms { get; }

	// The physics model's node names (+0x138), which name render model nodes.
	public IReadOnlyList<string> Nodes { get; }

	// True when Halo simulates any of its bodies: a crate that falls and can be pushed around.
	public bool Simulated => RigidBodies.Any( b => b.Simulated );

	public PhysicsModelTag( TagEntry tag )
	{
		Tag = tag;
		var data = tag.Data;
		Mass = data.F32( 4 );
		RigidBodies = data.Block( 0x58, 0xC0 ).Select( b => new PhysicsRigidBody(
			b.I16( 0 ), b.I16( 2 ), b.I16( 4 ), (PhysicsMotion)b.U16( 0x1A ), b.F32( 0x60 ), b.F32( 0x24 ), b.F32( 0x28 ) ) ).ToList();

		PhantomTypes = data.Block( 0x34, PhantomType.Size ).Select( t => PhantomType.FromTag( t.U32( 0 ), true, t.StringId( 0x8 ), t.StringId( 0xC ),
			Enumerable.Range( 0, 10 ).Select( k => t.F32( 0x18 + k * 4 ) ).ToArray() ) ).ToList();
		Phantoms = PhantomTypes.Count == 0 ? [] : ReadPhantoms( data );
		Nodes = data.Block( 0x138, 0xC ).Select( n => n.StringId( 0 ) ?? "" ).ToList();
	}

	List<PhysicsPhantom> ReadPhantoms( TagView data )
	{
		// The node of the rigid body whose shapes hold each phantom.
		var listStarts = Starts( data.Block( 0xDC, 0x60 ), 0x38 );
		var listShapes = data.Block( 0xE8, 0x20 );
		var nodeOf = new Dictionary<int, int>();
		void Walk( ShapeType type, int index, int node, int depth )
		{
			if ( index < 0 || depth > 8 )
				return;
			switch ( type )
			{
				case ShapeType.Phantom:
					nodeOf.TryAdd( index, node );
					return;
				case ShapeType.List when data.Element( 0xDC, 0x60, index ) is { IsNull: false } list:
					for ( var i = 0; i < list.I32( 0x38 ) && listStarts[index] + i < listShapes.Count; i++ )
						Walk( (ShapeType)listShapes[listStarts[index] + i].I16( 0 ), listShapes[listStarts[index] + i].I16( 2 ), node, depth + 1 );
					return;
				case ShapeType.Mopp when data.Element( 0xF4, 0x40, index ) is { IsNull: false } mopp:
					Walk( (ShapeType)mopp.I16( 0x28 ), mopp.I16( 0x2A ), node, depth + 1 );
					return;
			}
		}
		foreach ( var body in data.Block( 0x58, 0xC0 ) )
			Walk( (ShapeType)body.I16( 0x58 ), body.I16( 0x5A ), System.Math.Max( (int)body.I16( 0 ), 0 ), 0 );

		// The shape's material (+0x4) names its phantom type (+0x8 in the material); the shape's byte at 0x1E is the index of the phantom it is (Guardian's lift: phantom 0, the top, is of type 1, "out").
		var materials = data.Block( 0x64, 0xC );
		int PhantomTypeOf( TagView shape ) => shape.I16( 0x4 ) is var m && m >= 0 && m < materials.Count && materials[m].I16( 0x8 ) is var t && t >= 0 ? t : shape.I8( 0x1E );

		var fourStarts = Starts( data.Block( 0xAC, 0xA0 ), 0x78 );
		var fourVectors = data.Block( 0xB8, 0x30 );
		var phantoms = new List<PhysicsPhantom>();
		var p = 0;
		foreach ( var phantom in data.Block( 0x18C, 0x58 ) )
		{
			var index = p++;
			var shapeIndex = phantom.I16( 0x22 );
			var node = nodeOf.GetValueOrDefault( index );
			PhysicsPhantom Common( TagView shape, PhysicsPhantomShapeKind kind ) => new( index, node, kind, PhantomTypeOf( shape ), default, Quaternion.Identity, default,
				shape.F32( 0x40 ), default, default, [] );

			switch ( (ShapeType)phantom.I16( 0x20 ) )
			{
				case ShapeType.Sphere when data.Element( 0x70, 0xA0, shapeIndex ) is { IsNull: false } s:
					phantoms.Add( Common( s, PhysicsPhantomShapeKind.Sphere ) with { Center = s.Vec3( 0x90 ) } );
					break;
				case ShapeType.Pill when data.Element( 0x88, 0x70, shapeIndex ) is { IsNull: false } s:
					phantoms.Add( Common( s, PhysicsPhantomShapeKind.Pill ) with { Bottom = s.Vec3( 0x50 ), Top = s.Vec3( 0x60 ) } );
					break;
				case ShapeType.Box when data.Element( 0x94, 0xE0, shapeIndex ) is { IsNull: false } s:
					// The rotation's rows are the box's axes, as Havok's transform keeps its columns.
					var (i, j, k) = (s.Vec3( 0xA0 ), s.Vec3( 0xB0 ), s.Vec3( 0xC0 ));
					var basis = new System.Numerics.Matrix4x4( i.X, i.Y, i.Z, 0, j.X, j.Y, j.Z, 0, k.X, k.Y, k.Z, 0, 0, 0, 0, 1 );
					phantoms.Add( Common( s, PhysicsPhantomShapeKind.Box ) with
					{
						HalfExtents = s.Vec3( 0x50 ),
						Rotation = Quaternion.Normalize( Quaternion.CreateFromRotationMatrix( basis ) ),
						Center = s.Vec3( 0xD0 ),
					} );
					break;
				case ShapeType.Polyhedron when data.Element( 0xAC, 0xA0, shapeIndex ) is { IsNull: false } s:
					var points = new List<Vector3>();
					var vertices = System.Math.Min( s.I32( 0x80 ), s.I32( 0x78 ) * 4 );
					for ( var v = 0; v < vertices && fourStarts[shapeIndex] + v / 4 < fourVectors.Count; v++ )
					{
						var group = fourVectors[fourStarts[shapeIndex] + v / 4];
						points.Add( new Vector3( group.F32( v % 4 * 4 ), group.F32( 0x10 + v % 4 * 4 ), group.F32( 0x20 + v % 4 * 4 ) ) );
					}
					phantoms.Add( Common( s, PhysicsPhantomShapeKind.Hull ) with { Points = points } );
					break;
			}
		}
		return phantoms;
	}

	// Decodes the solid shapes (spheres, pills, boxes, polyhedra) of every rigid body, skipping phantoms.
	public IReadOnlyList<PhysicsBodyShapes> ReadBodyShapes()
	{
		var data = Tag.Data;
		var rawBodies = data.Block( 0x58, 0xC0 );
		if ( rawBodies.Count == 0 )
			return [];

		var materials = data.Block( 0x64, 0xC );
		string MaterialOf( TagView shape )
		{
			var m = shape.I16( 0x4 );
			if ( m < 0 || m >= materials.Count )
				return "";
			var global = materials[m].StringId( 0x4 );
			return !string.IsNullOrEmpty( global ) ? global : materials[m].StringId( 0x0 ) ?? "";
		}

		// Only a valid phantom type counts: the Warthog and Ghost hull materials say 0 in tags with no phantom types.
		bool IsPhantomMaterial( TagView shape )
		{
			var m = shape.I16( 0x4 );
			return m >= 0 && m < materials.Count && materials[m].I16( 0x8 ) is var t && t >= 0 && t < PhantomTypes.Count;
		}

		static PhysicsSolidShape Surface( PhysicsSolidShape shape, TagView header ) =>
			shape with { Friction = header.F32( 0xC ), Restitution = header.F32( 0x10 ) };

		var lists = data.Block( 0xDC, 0x60 );
		var listStarts = Starts( lists, 0x38 );
		var listShapes = data.Block( 0xE8, 0x20 );
		var mopps = data.Block( 0xF4, 0x40 );
		var polys = data.Block( 0xAC, 0xA0 );
		var fourStarts = Starts( polys, 0x78 );
		var fourVectors = data.Block( 0xB8, 0x30 );

		void Walk( ShapeType type, int index, List<PhysicsSolidShape> shapes, int depth )
		{
			if ( index < 0 || depth > 8 )
				return;

			switch ( type )
			{
				case ShapeType.Phantom:
					return;

				case ShapeType.List when index < lists.Count:
					var count = lists[index].I32( 0x38 );
					for ( var i = 0; i < count && listStarts[index] + i < listShapes.Count; i++ )
						Walk( (ShapeType)listShapes[listStarts[index] + i].I16( 0 ), listShapes[listStarts[index] + i].I16( 2 ), shapes, depth + 1 );
					return;

				case ShapeType.Mopp when index < mopps.Count:
					Walk( (ShapeType)mopps[index].I16( 0x28 ), mopps[index].I16( 0x2A ), shapes, depth + 1 );
					return;

				case ShapeType.Sphere when data.Element( 0x70, 0xA0, index ) is { IsNull: false } s && !IsPhantomMaterial( s ):
				{
					var r = s.F32( 0x40 );
					if ( r > 0 )
						shapes.Add( Surface( new PhysicsSolidShape( PhysicsPhantomShapeKind.Sphere, MaterialOf( s ), s.Vec3( 0x90 ), Quaternion.Identity, default, r, default, default, [] ), s ) );
					return;
				}

				case ShapeType.Pill when data.Element( 0x88, 0x70, index ) is { IsNull: false } s && !IsPhantomMaterial( s ):
				{
					var r = s.F32( 0x40 );
					if ( r > 0 )
						shapes.Add( Surface( new PhysicsSolidShape( PhysicsPhantomShapeKind.Pill, MaterialOf( s ), default, Quaternion.Identity, default, r, s.Vec3( 0x50 ), s.Vec3( 0x60 ), [] ), s ) );
					return;
				}

				case ShapeType.Box when data.Element( 0x94, 0xE0, index ) is { IsNull: false } s && !IsPhantomMaterial( s ):
				{
					var half = s.Vec3( 0x50 );
					var shell = System.Math.Max( s.F32( 0x40 ), 0 );
					if ( half.X + shell > 0 && half.Y + shell > 0 && half.Z + shell > 0 )
					{
						var (i, j, k) = (s.Vec3( 0xA0 ), s.Vec3( 0xB0 ), s.Vec3( 0xC0 ));
						var basis = new System.Numerics.Matrix4x4( i.X, i.Y, i.Z, 0, j.X, j.Y, j.Z, 0, k.X, k.Y, k.Z, 0, 0, 0, 0, 1 );
						shapes.Add( Surface( new PhysicsSolidShape( PhysicsPhantomShapeKind.Box, MaterialOf( s ), s.Vec3( 0xD0 ),
							Quaternion.Normalize( Quaternion.CreateFromRotationMatrix( basis ) ), half, shell, default, default, [] ), s ) );
					}
					return;
				}

				case ShapeType.Polyhedron when index < polys.Count && !IsPhantomMaterial( polys[index] ):
				{
					var s = polys[index];
					var points = new List<Vector3>();
					var vertices = System.Math.Min( s.I32( 0x80 ), s.I32( 0x78 ) * 4 );
					for ( var v = 0; v < vertices && fourStarts[index] + v / 4 < fourVectors.Count; v++ )
					{
						var group = fourVectors[fourStarts[index] + v / 4];
						points.Add( new Vector3( group.F32( v % 4 * 4 ), group.F32( 0x10 + v % 4 * 4 ), group.F32( 0x20 + v % 4 * 4 ) ) );
					}
					if ( points.Count >= 4 )
						shapes.Add( Surface( new PhysicsSolidShape( PhysicsPhantomShapeKind.Hull, MaterialOf( s ), default, Quaternion.Identity, default, System.Math.Max( s.F32( 0x40 ), 0 ), default, default, points ), s ) );
					return;
				}
			}
		}

		var result = new List<PhysicsBodyShapes>( rawBodies.Count );
		for ( var i = 0; i < rawBodies.Count && i < RigidBodies.Count; i++ )
		{
			var raw = rawBodies[i];
			var shapes = new List<PhysicsSolidShape>();
			Walk( (ShapeType)raw.I16( 0x58 ), raw.I16( 0x5A ), shapes, 0 );
			if ( shapes.Count > 0 )
				result.Add( new PhysicsBodyShapes( RigidBodies[i], shapes ) );
		}
		return result;
	}

	// Where each element's run starts in a shared block, given the field holding its length.
	static int[] Starts( IReadOnlyList<TagView> elements, int countField )
	{
		var starts = new int[elements.Count];
		var next = 0;
		for ( var i = 0; i < elements.Count; i++ )
		{
			starts[i] = next;
			next += System.Math.Max( elements[i].I32( countField ), 0 );
		}
		return starts;
	}

	// Whether the physics model has phantom types and phantoms (+0x34, +0x18C), from two counts.
	public static bool HasPhantoms( TagEntry tag ) => tag.Data.Count( 0x34 ) != 0 && tag.Data.Count( 0x18C ) != 0;

	public static PhysicsModelTag For( TagEntry tag ) => tag is { Address: not 0 } && tag.Is( Class ) ? new PhysicsModelTag( tag ) : null;
}
