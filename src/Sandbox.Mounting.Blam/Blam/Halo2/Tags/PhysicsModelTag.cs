using System;
using System.Collections.Generic;
using System.Linq;
using Blam.IO;
using Blam.Halo2.TagData;

namespace Blam.Halo2.Tags;

// Inside the namespace so these win over s&box's global vector types when this compiles into the mount.
using Quaternion = System.Numerics.Quaternion;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

public enum PhysicsModelMotion
{
	Sphere,
	StabilizedSphere,
	Box,
	StabilizedBox,
	Keyframed,
	Fixed,
}

public enum PhysicsModelShapeKind
{
	Sphere,
	Pill,
	Box,
	Hull,
	Triangle,
}

// One convex piece of a rigid body or phantom, in its node's space (world units).
// A sphere has Center and Radius, a pill Bottom, Top and Radius, a box Center, Rotation and HalfExtents, a hull or triangle Points.
// ConvexRadius is the shell Havok keeps around a box, hull or triangle.
// Material is the global material name; PhantomType indexes the phantom types (its material's), -1 for a solid shape.
public sealed record PhysicsModelShape( PhysicsModelShapeKind Kind, string Name, string Material, float Friction, float Restitution, int PhantomType,
	Vector3 Center, Quaternion Rotation, Vector3 HalfExtents, float Radius, Vector3 Bottom, Vector3 Top, IReadOnlyList<Vector3> Points, float ConvexRadius );

// A rigid body on a node: its solid shapes and the phantoms in it, mass, centre of mass and inertia tensor rows in the node's space.
// The tensor already has the body's inertia tensor scale in it (hanging_beam's beam: half a solid box's).
// Default: the body is in its region's first permutation (or in no region), the one a new object has.
// Flags are the tag's rigid body flags (TagLayouts.RigidBodyFlags).
public sealed record PhysicsModelBody( int Index, int Node, PhysicsModelMotion Motion, float Mass, Vector3 CenterOfMass, Vector3 InertiaX,
	Vector3 InertiaY, Vector3 InertiaZ, float LinearDamping, float AngularDamping, IReadOnlyList<PhysicsModelShape> Shapes,
	IReadOnlyList<int> Phantoms, bool Default, int Flags );

public enum PhysicsModelConstraintKind
{
	Hinge,
	LimitedHinge,
	Ragdoll,
	StiffSpring,
	BallAndSocket,
	Prismatic,
}

// A constraint's frame in its node's space: Havok's axis is Forward.
public sealed record PhysicsModelConstraintFrame( Vector3 Forward, Vector3 Left, Vector3 Up, Vector3 Position );

// A constraint between two nodes; NodeB -1 holds node A to the object itself.
// Limit is a limited hinge's angle, a ragdoll's twist or a prismatic's travel; Cone and Plane are a ragdoll's.
// Angles are in degrees, as the maps store them. Rigid: its node edge marks it rigid.
// Friction is a limited hinge's or ragdoll's node edge friction where that isn't 0, else its own; a prismatic's is its own.
public sealed record PhysicsModelConstraint( PhysicsModelConstraintKind Kind, string Name, int NodeA, int NodeB, PhysicsModelConstraintFrame A, PhysicsModelConstraintFrame B,
	bool Rigid, Vector2 Limit, Vector2 Cone, Vector2 Plane, float Friction, float SpringLength );

// A phantom: a shape that doesn't collide but acts on what is inside it (gravity lifts), and the rigid body it's in (-1 for none).
public sealed record PhysicsModelPhantom( int Index, int Body, PhysicsModelShape Shape );

// A Halo 2 physics model (phmo): the rigid bodies Halo gives an object, their shapes, phantoms and constraints.
// Polyhedra keep up to 3 four vectors (4 vertices each, as x, y and z rows) in place and more in the four vectors block, one after another.
// Lists keep up to 4 children in place and more in the list shapes block the same way.
// Offsets come from TagLayouts.PhysicsModel.
public sealed class PhysicsModelTag
{
	public static readonly TagClass Class = new( "phmo" );

	static TagStruct L => TagLayouts.PhysicsModel;

	const int PolyhedronInlineFourVectors = 3;
	const int ListInlineChildren = 4;

	enum ShapeType
	{
		Sphere = 0,
		Pill = 1,
		Box = 2,
		Triangle = 3,
		Polyhedron = 4,
		MultiSphere = 5,
		Phantom = 6,
		List = 14,
		Mopp = 15,
	}

	readonly MemoryRegion _data;
	readonly CacheFile _cache;
	readonly uint _address;
	readonly List<(string Name, int PhantomType)> _materials;
	readonly uint[] _fourVectors;
	readonly uint[] _listChildren;
	readonly Dictionary<int, int> _phantomBodies = new();

	public TagEntry Tag { get; }
	public IReadOnlyList<string> Nodes { get; }
	public IReadOnlyList<PhysicsModelBody> RigidBodies { get; }
	public IReadOnlyList<PhysicsModelConstraint> Constraints { get; }
	public IReadOnlyList<PhysicsModelPhantom> Phantoms { get; }
	public IReadOnlyList<PhantomType> PhantomTypes { get; }

	// Shapes Halo has but the reader doesn't (none in the multiplayer maps' crates).
	public int Unsupported { get; private set; }

	// permutationOf names the object's permutation of a region; when given, each physics region keeps the permutation of that name (else its first), as Halo 2 builds an object's bodies.
	public PhysicsModelTag( TagEntry tag, Func<string, string> permutationOf = null )
	{
		Tag = tag;
		_cache = tag.Cache;
		_data = tag.Cache.TagData;
		_address = tag.Address;
		var data = _data;
		var a = _address;

		var node = L.Element( "nodes" );
		var material = L.Element( "materials" );
		Nodes = data.Elements( a + L["nodes"], node.Size ).Select( n => _cache.GetString( data.U32( n + node["name"] ) ) ?? "" ).ToList();
		_materials = data.Elements( a + L["materials"], material.Size )
			.Select( m => (Name: MaterialName( m ), PhantomType: (int)data.I16( m + material["phantom type"] )) )
			.ToList();

		_fourVectors = Spill( "polyhedra", "four vectors size", PolyhedronInlineFourVectors, "polyhedron four vectors" );
		_listChildren = Spill( "lists", "child shapes size", ListInlineChildren, "list shapes" );

		var defaults = DefaultBodies( permutationOf );
		var bodies = new List<PhysicsModelBody>();
		var body = L.Element( "rigid bodies" );
		var index = 0;
		foreach ( var b in data.Elements( a + L["rigid bodies"], body.Size ) )
		{
			var shapes = new List<PhysicsModelShape>();
			var phantoms = new List<int>();
			AddShapes( (ShapeType)data.I16( b + body["shape type"] ), data.I16( b + body["shape"] ), shapes, phantoms, 0 );
			foreach ( var p in phantoms )
				_phantomBodies.TryAdd( p, index );

			bodies.Add( new PhysicsModelBody( index, data.I16( b + body["node"] ), (PhysicsModelMotion)data.I16( b + body["motion type"] ), data.F32( b + body["mass"] ), data.Vec3( b + body["center of mass"] ),
				data.Vec3( b + body["inertia tensor x"] ), data.Vec3( b + body["inertia tensor y"] ), data.Vec3( b + body["inertia tensor z"] ), data.F32( b + body["linear damping"] ), data.F32( b + body["angular damping"] ), shapes, phantoms,
				defaults is null || defaults.Contains( index ), data.U16( b + body["flags"] ) ) );
			index++;
		}
		RigidBodies = bodies;

		var phantom = L.Element( "phantoms" );
		Phantoms = data.Elements( a + L["phantoms"], phantom.Size ).Select( ( p, i ) => new PhysicsModelPhantom( i, _phantomBodies.GetValueOrDefault( i, -1 ),
			Shape( (ShapeType)data.I16( p + phantom["shape type"] ), data.I16( p + phantom["shape"] ) ) ) ).ToList();

		Constraints = ReadConstraints();

		// Ten floats from hooke's law e to orbit max velocity.
		var type = L.Element( "phantom types" );
		PhantomTypes = data.Elements( a + L["phantom types"], type.Size ).Select( t => PhantomType.FromTag( data.U32( t + type["flags"] ), false, _cache.GetString( data.U32( t + type["marker name"] ) ),
			_cache.GetString( data.U32( t + type["alignment marker name"] ) ), Enumerable.Range( 0, 10 ).Select( k => data.F32( t + type["hooke's law e"] + (uint)(k * 4) ) ).ToArray() ) ).ToList();
	}

	public static bool IsPhysicsModel( TagEntry tag ) => tag is { Address: not 0 } && tag.Class == Class;

	// The global material a physics material is made of: its global material name, or its own name where that's empty.
	string MaterialName( uint material )
	{
		var l = L.Element( "materials" );
		var global = _cache.GetString( _data.U32( material + l["global material name"] ) );
		return string.IsNullOrEmpty( global ) ? _cache.GetString( _data.U32( material + l["name"] ) ) ?? "" : global;
	}

	// Where each element's overflow starts in a shared block: elements with more than inline entries take theirs in turn.
	uint[] Spill( string block, string count, int inline, string spillBlock )
	{
		var element = L.Element( block );
		var elements = _data.Elements( _address + L[block], element.Size ).ToList();
		var spillSize = L.Element( spillBlock ).Size;
		var starts = new uint[elements.Count];
		var next = _data.U32( _address + L[spillBlock] + 4 );
		for ( var i = 0; i < elements.Count; i++ )
		{
			var n = _data.I32( elements[i] + element[count] );
			starts[i] = n > inline ? next : 0;
			if ( n > inline )
				next += (uint)(n * spillSize);
		}

		return starts;
	}

	// The rigid bodies of each region's chosen permutation (by name, else the first), or null when the model has no regions (all bodies).
	HashSet<int> DefaultBodies( Func<string, string> permutationOf )
	{
		var region = L.Element( "regions" );
		var permutationLayout = region.Element( "permutations" );
		var regions = _data.Elements( _address + L["regions"], region.Size ).ToList();
		if ( regions.Count == 0 )
			return null;

		var bodies = new HashSet<int>();
		var listed = new HashSet<int>();
		foreach ( var r in regions )
		{
			var permutations = _data.Elements( r + region["permutations"], permutationLayout.Size ).ToList();
			var wanted = permutationOf?.Invoke( _cache.GetString( _data.U32( r + region["name"] ) ) ?? "" );
			var chosen = wanted is null ? -1 : permutations.FindIndex( p => string.Equals( _cache.GetString( _data.U32( p + permutationLayout["name"] ) ), wanted, StringComparison.OrdinalIgnoreCase ) );
			for ( var i = 0; i < permutations.Count; i++ )
			{
				foreach ( var body in _data.Elements( permutations[i] + permutationLayout["rigid bodies"], 0x2 ).Select( e => (int)_data.I16( e ) ) )
				{
					listed.Add( body );
					if ( i == Math.Max( chosen, 0 ) )
						bodies.Add( body );
				}
			}
		}

		// Bodies no permutation lists are always there.
		var count = _data.Count( _address + L["rigid bodies"] );
		for ( var i = 0; i < count; i++ )
		{
			if ( !listed.Contains( i ) )
				bodies.Add( i );
		}

		return bodies;
	}

	// A body's shape and its children, solid shapes into shapes and phantoms by index.
	void AddShapes( ShapeType type, int index, List<PhysicsModelShape> shapes, List<int> phantoms, int depth )
	{
		if ( index < 0 || depth > 8 )
			return;

		switch ( type )
		{
			case ShapeType.List:
				var list = Element( "lists", index );
				if ( list == 0 )
					return;

				var listLayout = L.Element( "lists" );
				var childLayout = L.Element( "list shapes" );
				var count = _data.I32( list + listLayout["child shapes size"] );
				var children = count > ListInlineChildren ? _listChildren[index] : list + listLayout["child shape 0"];
				for ( var i = 0; i < count; i++ )
				{
					var child = children + (uint)(i * childLayout.Size);
					AddShapes( (ShapeType)_data.I16( child + childLayout["shape type"] ), _data.I16( child + childLayout["shape"] ), shapes, phantoms, depth + 1 );
				}
				return;

			case ShapeType.Mopp:
				var mopp = Element( "mopps", index );
				var moppLayout = L.Element( "mopps" );
				if ( mopp != 0 )
					AddShapes( (ShapeType)_data.I16( mopp + moppLayout["shape type"] ), _data.I16( mopp + moppLayout["shape"] ), shapes, phantoms, depth + 1 );
				return;

			case ShapeType.Phantom:
				phantoms.Add( index );
				return;

			case ShapeType.MultiSphere:
				var multi = Element( "multi spheres", index );
				if ( multi == 0 )
					return;

				var multiLayout = L.Element( "multi spheres" );
				var common = Common( multi );
				var spheres = Math.Min( _data.I32( multi + multiLayout["number of spheres"] ), 8 );
				for ( var i = 0; i < spheres; i++ )
				{
					var sphere = multi + multiLayout["sphere 0"] + (uint)(i * 0x10);
					shapes.Add( common with { Kind = PhysicsModelShapeKind.Sphere, Center = _data.Vec3( sphere ), Radius = _data.F32( sphere + 0xC ) } );
				}
				return;

			default:
				if ( Shape( type, index ) is { } shape )
					shapes.Add( shape );
				return;
		}
	}

	// A convex shape by type and index, or null.
	PhysicsModelShape Shape( ShapeType type, int index )
	{
		switch ( type )
		{
			case ShapeType.Sphere when Element( "spheres", index ) is not 0 and var s:
				var sphere = L.Element( "spheres" );
				return Common( s ) with { Kind = PhysicsModelShapeKind.Sphere, Radius = _data.F32( s + sphere["radius"] ), Center = _data.Vec3( s + sphere["translation"] ) };

			case ShapeType.Pill when Element( "pills", index ) is not 0 and var p:
				var pill = L.Element( "pills" );
				return Common( p ) with { Kind = PhysicsModelShapeKind.Pill, Radius = _data.F32( p + pill["radius"] ), Bottom = _data.Vec3( p + pill["bottom"] ), Top = _data.Vec3( p + pill["top"] ) };

			case ShapeType.Box when Element( "boxes", index ) is not 0 and var b:
				var box = L.Element( "boxes" );
				// The rotation's rows are the box's axes, as Havok's transform keeps its columns.
				var i = _data.Vec3( b + box["rotation i"] );
				var j = _data.Vec3( b + box["rotation j"] );
				var k = _data.Vec3( b + box["rotation k"] );
				var basis = new System.Numerics.Matrix4x4( i.X, i.Y, i.Z, 0, j.X, j.Y, j.Z, 0, k.X, k.Y, k.Z, 0, 0, 0, 0, 1 );
				return Common( b ) with
				{
					Kind = PhysicsModelShapeKind.Box,
					ConvexRadius = _data.F32( b + box["radius"] ),
					HalfExtents = _data.Vec3( b + box["half extents"] ),
					Rotation = Quaternion.Normalize( Quaternion.CreateFromRotationMatrix( basis ) ),
					Center = _data.Vec3( b + box["translation"] ),
				};

			case ShapeType.Triangle when Element( "triangles", index ) is not 0 and var t:
				var triangle = L.Element( "triangles" );
				return Common( t ) with
				{
					Kind = PhysicsModelShapeKind.Triangle,
					ConvexRadius = _data.F32( t + triangle["radius"] ),
					Points = [_data.Vec3( t + triangle["point a"] ), _data.Vec3( t + triangle["point b"] ), _data.Vec3( t + triangle["point c"] )],
				};

			case ShapeType.Polyhedron when Element( "polyhedra", index ) is not 0 and var h:
				var hull = L.Element( "polyhedra" );
				var fourVectors = L.Element( "polyhedron four vectors" );
				var groups = _data.I32( h + hull["four vectors size"] );
				var vectors = groups > PolyhedronInlineFourVectors ? _fourVectors[index] : h + hull["four vectors 0 x"];
				var points = new List<Vector3>();
				var vertices = Math.Min( _data.I32( h + hull["number of vertices"] ), groups * 4 );
				for ( var v = 0; v < vertices; v++ )
				{
					var group = vectors + (uint)(v / 4 * fourVectors.Size + v % 4 * 4);
					points.Add( new Vector3( _data.F32( group + fourVectors["four vectors x"] ), _data.F32( group + fourVectors["four vectors y"] ), _data.F32( group + fourVectors["four vectors z"] ) ) );
				}
				return Common( h ) with { Kind = PhysicsModelShapeKind.Hull, ConvexRadius = _data.F32( h + hull["radius"] ), Points = points };
		}

		Unsupported++;
		return null;
	}

	// The fields every shape starts with, which every shape layout shares with the spheres'.
	PhysicsModelShape Common( uint shape )
	{
		var l = L.Element( "spheres" );
		var material = _data.I16( shape + l["material"] );
		var (name, materialPhantom) = material >= 0 && material < _materials.Count ? _materials[material] : ("", -1);
		// The material names the phantom type; the shape's own phantom byte is the index of the phantom it is (Coagulation's powerhaus: its "power_out" phantom 0 is of type 1, direction_out).
		var phantom = (sbyte)_data.U8( shape + l["phantom"] );
		return new PhysicsModelShape( PhysicsModelShapeKind.Sphere, _cache.GetString( _data.U32( shape + l["name"] ) ) ?? "", name, _data.F32( shape + l["friction"] ), _data.F32( shape + l["restitution"] ),
			materialPhantom >= 0 ? materialPhantom : phantom, default, Quaternion.Identity, default, 0, default, default, [], 0 );
	}

	// The address of a block's element, 0 if out of range.
	uint Element( string block, int index ) =>
		index >= 0 && index < _data.Count( _address + L[block] ) ? _data.U32( _address + L[block] + 4 ) + (uint)(index * L.Element( block ).Size) : 0;

	List<PhysicsModelConstraint> ReadConstraints()
	{
		// Constraints a node edge marks rigid, by kind and index, and the friction each edge gives its constraints.
		var rigid = new HashSet<(int, int)>();
		var edgeFriction = new Dictionary<(int, int, int), float>();
		var edgeIndex = 0;
		var edgeLayout = L.Element( "node edges" );
		var edgeConstraint = edgeLayout.Element( "constraints" );
		foreach ( var edge in _data.Elements( _address + L["node edges"], edgeLayout.Size ) )
		{
			foreach ( var c in _data.Elements( edge + edgeLayout["constraints"], edgeConstraint.Size ) )
			{
				var (kind, index) = ((int)_data.I16( c + edgeConstraint["type"] ), (int)_data.I16( c + edgeConstraint["index"] ));
				if ( (_data.U32( c + edgeConstraint["flags"] ) & 1) != 0 )
					rigid.Add( (kind, index) );
				edgeFriction.TryAdd( (edgeIndex, kind, index), _data.F32( c + edgeConstraint["friction"] ) );
			}
			edgeIndex++;
		}

		var constraints = new List<PhysicsModelConstraint>();
		// Every constraint starts like a hinge: name, nodes, the two frames and the edge index.
		var hinge = L.Element( "hinge constraints" );
		void Add( PhysicsModelConstraintKind kind, string block, Func<uint, float, PhysicsModelConstraint, PhysicsModelConstraint> extra = null )
		{
			var i = 0;
			foreach ( var c in _data.Elements( _address + L[block], L.Element( block ).Size ) )
			{
				var constraint = new PhysicsModelConstraint( kind, _cache.GetString( _data.U32( c + hinge["name"] ) ) ?? "", _data.I16( c + hinge["node a"] ), _data.I16( c + hinge["node b"] ),
					Frame( c + hinge["a scale"] ), Frame( c + hinge["b scale"] ), rigid.Contains( ((int)kind, i) ), default, default, default, 0, 0 );
				var friction = edgeFriction.GetValueOrDefault( (_data.I16( c + hinge["edge index"] ), (int)kind, i) );
				constraints.Add( extra is null ? constraint : extra( c, friction, constraint ) );
				i++;
			}
		}

		var limitedHinge = L.Element( "limited hinge constraints" );
		var ragdoll = L.Element( "ragdoll constraints" );
		var spring = L.Element( "stiff spring constraints" );
		var prismatic = L.Element( "prismatic constraints" );
		Add( PhysicsModelConstraintKind.Hinge, "hinge constraints" );
		Add( PhysicsModelConstraintKind.LimitedHinge, "limited hinge constraints",
			( c, edge, x ) => x with { Friction = edge != 0 ? edge : _data.F32( c + limitedHinge["limit friction"] ), Limit = _data.Vec2( c + limitedHinge["limit angle"] ) } );
		Add( PhysicsModelConstraintKind.Ragdoll, "ragdoll constraints", ( c, edge, x ) => x with
		{
			Limit = _data.Vec2( c + ragdoll["twist"] ),
			Cone = _data.Vec2( c + ragdoll["cone"] ),
			Plane = _data.Vec2( c + ragdoll["plane"] ),
			Friction = edge != 0 ? edge : _data.F32( c + ragdoll["max friction torque"] ),
		} );
		Add( PhysicsModelConstraintKind.StiffSpring, "stiff spring constraints", ( c, _, x ) => x with { SpringLength = _data.F32( c + spring["spring length"] ) } );
		Add( PhysicsModelConstraintKind.BallAndSocket, "ball and socket constraints" );
		Add( PhysicsModelConstraintKind.Prismatic, "prismatic constraints", ( c, _, x ) => x with { Limit = _data.Vec2( c + prismatic["limit angle"] ), Friction = _data.F32( c + prismatic["max friction force"] ) } );
		return constraints;
	}

	// A scale, then forward, left, up and position (a hinge's a frame, from its scale).
	PhysicsModelConstraintFrame Frame( uint at )
	{
		var l = L.Element( "hinge constraints" );
		var scale = l["a scale"];
		return new( _data.Vec3( at + l["a forward"] - scale ), _data.Vec3( at + l["a left"] - scale ), _data.Vec3( at + l["a up"] - scale ), _data.Vec3( at + l["a position"] - scale ) );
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

		// The eigenvectors are v's columns; keep them right handed.
		var ex = new Vector3( (float)v[0, 0], (float)v[1, 0], (float)v[2, 0] );
		var ey = new Vector3( (float)v[0, 1], (float)v[1, 1], (float)v[2, 1] );
		var ez = Vector3.Cross( ex, ey );
		var basis = new System.Numerics.Matrix4x4( ex.X, ex.Y, ex.Z, 0, ey.X, ey.Y, ey.Z, 0, ez.X, ez.Y, ez.Z, 0, 0, 0, 0, 1 );
		return (new Vector3( (float)m[0, 0], (float)m[1, 1], (float)m[2, 2] ), Quaternion.Normalize( Quaternion.CreateFromRotationMatrix( basis ) ));
	}
}
