using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace Blam.Gen3.Tags;

// Inside the namespace so these win over s&box's global Vector types when this compiles into the mount.
using Vector3 = System.Numerics.Vector3;

// A surface of a collision BSP: a convex polygon, its corners counter-clockwise around the way it faces.
// Neighbours[k] is the surface across the edge from corner k to the next (from the edge record, -1 for none).
public sealed record CollisionSurface( int Plane, bool PlaneFlipped, int Flags, int Material, int[] Corners, int[] Neighbours = null )
{
	// Flags: two-sided 1, invisible 2, climbable 4, breakable 8, invalid 0x10, conveyor 0x20, slip 0x40 (Reach: plane flipped 0x80).
	public bool TwoSided => (Flags & 1) != 0;
	public bool Invisible => (Flags & 2) != 0;
	public bool Breakable => (Flags & 8) != 0;
}

// How a game lays out its collision BSPs (geometry.md §4, verification.md §7).
// Reach inserts a supernode block (0x80 each) at block 1 that roots the tree.
// Halo 3 and ODST flip a node or surface plane by the plane index's top bit; Reach's indices use every bit, and a surface flags 0x80 for a flipped plane.
public sealed record CollisionBspFormat( bool Supernodes, bool PlaneIndexFlips )
{
	public static readonly CollisionBspFormat Halo3 = new( false, true );
	public static readonly CollisionBspFormat Reach = new( true, false );

	// The BSP struct: 8 blocks of 12 bytes, 9 with supernodes.
	public int Size => Supernodes ? 0x6C : 0x60;

	// The format of a map's collision BSPs; ODST's are Halo 3's.
	public static CollisionBspFormat Of( CacheFile cache ) => cache.Game == Gen3Game.HaloReach ? Reach : Halo3;
}

// A Gen3 collision BSP: in the structure BSP's tag resources (arrays in page data), in each instanced geometry definition, and per permutation in coll tags (geometry.md §2.4).
// Blocks: 3D nodes, [Reach: supernodes 0x80], planes 16, leaves 8, 2D refs, 2D nodes, surfaces, edges, vertices.
// The small variant has 16-bit indices (nodes 8 with 24-bit children, refs 4, 2D nodes 16, surfaces 12, edges 12, vertices 16); the large one, used by 23 ODST and 8 runtime Reach structure BSPs, has 32-bit ones (12, 8, 20, 16, 24, 20).
public sealed class CollisionBsp
{
	// The element sizes that differ between the variants (the 2D blocks aren't read).
	readonly record struct Elements( int Node, int Surface, int Edge, int Vertex );
	static readonly Elements Small = new( 8, 12, 12, 16 );
	static readonly Elements Large = new( 12, 16, 24, 20 );
	const int SupernodeSize = 0x80;

	readonly (int Plane, int Back, int Front)[] _stored;
	readonly (CollisionPlane Plane, int Back, int Front)[] _nodes;

	// The 3D nodes as stored: plane (signed i16 in the small variant), back and front child (-1 solid, other negatives leaves with bit 23 set in the small variant, bit 31 in the large).
	public IReadOnlyList<(int Plane, int Back, int Front)> Nodes => _stored;

	// The tree decoded, rooted at node 0: a child is a node, -1 for solid, or another negative for a leaf (see Leaf).
	// Reach's supernodes come first, 15 axis-aligned nodes each, then the BSP's own 3D nodes.
	internal IReadOnlyList<(CollisionPlane Plane, int Back, int Front)> Tree => _nodes;

	// How many leaves the tree's leaf block holds.
	public int LeafCount { get; }

	public IReadOnlyList<(Vector3 Normal, float Distance)> Planes { get; }
	public IReadOnlyList<Vector3> Vertices { get; }

	// Each vertex's soft-surface sink (after the first edge, 0..32767 in either variant): Havok's copy of the surface sits 0.2 * sink / 32767 lower, capped by the scenario's maximum for the body's sink class.
	public IReadOnlyList<ushort> Sinks { get; }
	public IReadOnlyList<CollisionSurface> Surfaces { get; }

	// block( header, element size ) gives a block's elements by its header index in the BSP struct.
	internal CollisionBsp( Func<int, int, ReadOnlyMemory<byte>> block, CollisionBspFormat format, bool large )
	{
		var e = large ? Large : Small;
		var width = large ? 4 : 2;
		var flip = !format.PlaneIndexFlips ? 0u : large ? 0x80000000u : 0x8000u;
		var none = large ? uint.MaxValue : 0xFFFFu;
		uint Index( ReadOnlySpan<byte> b, int offset ) => large ? BinaryPrimitives.ReadUInt32LittleEndian( b[offset..] ) : (uint)U16( b, offset );
		ReadOnlyMemory<byte> Block( int k, int size ) => block( format.Supernodes && k > 0 ? k + 1 : k, size );

		var planeData = Block( 1, 16 ).Span;
		var planes = new (Vector3, float)[planeData.Length / 16];
		for ( var i = 0; i < planes.Length; i++ )
			planes[i] = (new Vector3( F32( planeData, i * 16 ), F32( planeData, i * 16 + 4 ), F32( planeData, i * 16 + 8 ) ), F32( planeData, i * 16 + 12 ));
		Planes = planes;

		CollisionPlane PlaneOf( uint index, bool flipped )
		{
			var (normal, distance) = index < (uint)planes.Length ? planes[index] : (Vector3.UnitZ, 0f);
			return flipped ? new( -normal, -distance ) : new( normal, distance );
		}

		// Supernodes become 15 nodes each ahead of the 3D nodes, which shift past them.
		var supernodes = format.Supernodes ? block( 1, SupernodeSize ).Span : default;
		var supernodeCount = supernodes.Length / SupernodeSize;
		var first = supernodeCount * 15;
		var nodeData = Block( 0, e.Node ).Span;
		_stored = new (int, int, int)[nodeData.Length / e.Node];
		_nodes = new (CollisionPlane, int, int)[first + _stored.Length];
		for ( var i = 0; i < _stored.Length; i++ )
		{
			var n = nodeData[(i * e.Node)..];
			_stored[i] = large
				? (BinaryPrimitives.ReadInt32LittleEndian( n ), BinaryPrimitives.ReadInt32LittleEndian( n[4..] ), BinaryPrimitives.ReadInt32LittleEndian( n[8..] ))
				: (BinaryPrimitives.ReadInt16LittleEndian( n ), Child24( n[2..] ), Child24( n[5..] ));
			var (stored, back, front) = _stored[i];
			var plane = large ? (uint)stored : (uint)(ushort)stored;
			if ( !large )
			{
				back = SmallChild( back );
				front = SmallChild( front );
			}
			_nodes[first + i] = (PlaneOf( plane & ~flip, (plane & flip) != 0 ), back >= 0 ? back + first : back, front >= 0 ? front + first : front);
		}

		for ( var s = 0; s < supernodeCount; s++ )
		{
			var node = supernodes.Slice( s * SupernodeSize, SupernodeSize );
			var axes = BinaryPrimitives.ReadUInt32LittleEndian( node[0x7C..] );
			for ( var k = 0; k < 15; k++ )
			{
				var normal = ((axes >> (2 * k)) & 3) switch { 0 => Vector3.UnitX, 1 => Vector3.UnitY, _ => Vector3.UnitZ };
				_nodes[s * 15 + k] = (new CollisionPlane( normal, F32( node, 4 * k ) ), SupernodeChild( node, s, 2 * k + 1, supernodeCount, first, _stored.Length ), SupernodeChild( node, s, 2 * k + 2, supernodeCount, first, _stored.Length ));
			}
		}

		LeafCount = Block( 2, 8 ).Length / 8;

		var vertexData = Block( 7, e.Vertex ).Span;
		var vertices = new Vector3[vertexData.Length / e.Vertex];
		var sinks = new ushort[vertices.Length];
		for ( var i = 0; i < vertices.Length; i++ )
		{
			var v = i * e.Vertex;
			vertices[i] = new Vector3( F32( vertexData, v ), F32( vertexData, v + 4 ), F32( vertexData, v + 8 ) );
			sinks[i] = (ushort)U16( vertexData, v + 12 + width );
		}
		Vertices = vertices;
		Sinks = sinks;

		var edges = Block( 6, e.Edge ).Span;
		var edgeCount = (uint)(edges.Length / e.Edge);
		var surfaceData = Block( 5, e.Surface ).Span;
		var surfaces = new CollisionSurface[surfaceData.Length / e.Surface];
		var surfaceCount = (uint)surfaces.Length;
		var corners = new List<uint>();
		var neighbours = new List<uint>();
		for ( var s = 0; s < surfaces.Length; s++ )
		{
			var surface = surfaceData[(s * e.Surface)..];

			// Winged-edge walk: an edge with the surface on its left goes start to end and continues forward, else end to start and continues reverse.
			corners.Clear();
			neighbours.Clear();
			uint start = Index( surface, width ), edge = start;
			for ( var guard = 0u; guard < edgeCount && edge < edgeCount; guard++ )
			{
				var r = edges[(int)(edge * e.Edge)..];
				if ( Index( r, 4 * width ) == s )
				{
					corners.Add( Index( r, 0 ) );
					neighbours.Add( Index( r, 5 * width ) );
					edge = Index( r, 2 * width );
				}
				else
				{
					corners.Add( Index( r, width ) );
					neighbours.Add( Index( r, 4 * width ) );
					edge = Index( r, 3 * width );
				}

				if ( edge == start )
					break;
			}

			for ( var k = corners.Count - 1; k >= 0; k-- )
			{
				if ( corners[k] >= vertices.Length )
				{
					corners.RemoveAt( k );
					neighbours.RemoveAt( k );
				}
			}

			var plane = Index( surface, 0 );
			int flags = surface[large ? 14 : 10];
			var flipped = format.PlaneIndexFlips ? (plane & flip) != 0 : (flags & 0x80) != 0;
			surfaces[s] = new CollisionSurface( (int)(plane & ~flip), flipped, flags, BinaryPrimitives.ReadInt16LittleEndian( surface[(2 * width)..] ),
				corners.Select( c => (int)c ).ToArray(), neighbours.Select( n => n == none || n >= surfaceCount ? -1 : (int)n ).ToArray() );
		}
		Surfaces = surfaces;
	}

	// A collision BSP in resource control data, its arrays in page data.
	public static CollisionBsp FromResource( ResourceData data, int offset, CollisionBspFormat format, bool large ) => new( ( k, size ) =>
	{
		var count = data.I32( offset + 12 * k );
		if ( count <= 0 )
			return ReadOnlyMemory<byte>.Empty;
		var target = data.Target( offset + 12 * k + 4 );
		return target[..Math.Min( target.Length, count * size )];
	}, format, large );

	// The structure's own collision BSP in its tag resources: the small one at the root, else the large one at +0x0C; null if neither.
	public static CollisionBsp Structure( ResourceData data, CollisionBspFormat format )
	{
		foreach ( var c in data.Block( data.Root, format.Size ) )
			return FromResource( data, c, format, false );
		foreach ( var c in data.Block( data.Root + 0xC, format.Size ) )
			return FromResource( data, c, format, true );
		return null;
	}

	// A collision BSP in tag data (coll tags), as ordinary tag blocks.
	public static CollisionBsp FromTag( TagView view, CollisionBspFormat format ) => new( ( k, size ) =>
	{
		var count = view.I32( 12 * k );
		var pointer = view.U32( 12 * k + 4 );
		if ( count <= 0 || pointer == 0 )
			return ReadOnlyMemory<byte>.Empty;
		return view.Cache.File.Read( view.Cache.PointerOffset( pointer ), count * size );
	}, format, false );

	public int NodeCount => _stored.Length;

	// The leaf index of a decoded tree child below -1.
	public static int Leaf( int child ) => child & 0x7FFFFFFF;

	// The leaf a point is in, -1 in solid, -2 if the tree is empty or broken; on or in front of a plane goes front.
	public int Locate( Vector3 point )
	{
		var child = 0;
		for ( var guard = 0; guard <= _nodes.Length && child >= 0 && child < _nodes.Length; guard++ )
		{
			var (plane, back, front) = _nodes[child];
			child = plane.DistanceTo( point ) >= 0 ? front : back;
		}

		return child == -1 ? -1 : child < -1 ? Leaf( child ) : -2;
	}

	// Whether a point is in solid space.
	public bool Contains( Vector3 point ) => Locate( point ) == -1;

	// Convex pieces that fill the geometry, each as its corner points, as Halo CE's (Blam.Halo1.Tags.CollisionBsp.ConvexPieces).
	public List<Vector3[]> ConvexPieces( int maximumHalfEdges = int.MaxValue )
	{
		var surfaces = Surfaces.Select( s => s.TwoSided ? null : (CollisionPlane?)SurfacePlane( s ) ).ToList();
		return ConvexCell.ConvexPieces( _nodes, Vertices, surfaces, maximumHalfEdges );
	}

	// A surface's outward plane.
	public CollisionPlane SurfacePlane( CollisionSurface surface )
	{
		var (normal, distance) = (uint)surface.Plane < (uint)Planes.Count ? Planes[surface.Plane] : (Vector3.UnitZ, 0f);
		return surface.PlaneFlipped ? new( -normal, -distance ) : new( normal, distance );
	}

	// The surfaces as triangle fans in their own winding, as vertex index triples; surfaces receives each triangle's surface.
	public List<int> Triangles( List<CollisionSurface> surfaces = null )
	{
		var indices = new List<int>();
		foreach ( var surface in Surfaces )
		{
			var corners = surface.Corners;
			for ( var i = 1; i + 1 < corners.Length; i++ )
			{
				indices.Add( corners[0] );
				indices.Add( corners[i] );
				indices.Add( corners[i + 1] );
				surfaces?.Add( surface );
			}
		}

		return indices;
	}

	// Child k of supernode s, a 4-level KD tree in heap order (below the plane goes to 2k + 1, else 2k + 2), as a node of the tree: 15..30 are its 16 children, each -1 for solid, bit 31 a leaf, bit 30 a 3D node, else a supernode.
	static int SupernodeChild( ReadOnlySpan<byte> node, int s, int k, int supernodeCount, int first, int storedCount )
	{
		if ( k < 15 )
			return s * 15 + k;
		var u = BinaryPrimitives.ReadUInt32LittleEndian( node[(0x3C + 4 * (k - 15))..] );
		if ( (u & 0x80000000) != 0 )
			return (int)u;
		if ( (u & 0x40000000) != 0 )
		{
			var index = u & 0x3FFFFFFF;
			return index < (uint)storedCount ? first + (int)index : int.MaxValue;
		}
		// Slots of empty KD cells hold 0, which as supernode 0 would loop back to the root, so they read as solid.
		if ( u == 0 )
			return -1;
		return u < (uint)supernodeCount ? (int)u * 15 : int.MaxValue;
	}

	// A small node's child: leaves move from bit 23 to bit 31.
	static int SmallChild( int child ) => child < -1 ? int.MinValue | (child & 0x7FFFFF) : child;

	static int Child24( ReadOnlySpan<byte> b )
	{
		var value = b[0] | b[1] << 8 | b[2] << 16;
		return (value & 0x800000) != 0 ? value - 0x1000000 : value;
	}

	static int U16( ReadOnlySpan<byte> b, int offset ) => BinaryPrimitives.ReadUInt16LittleEndian( b[offset..] );

	static float F32( ReadOnlySpan<byte> b, int offset ) => BinaryPrimitives.ReadSingleLittleEndian( b[offset..] );
}
