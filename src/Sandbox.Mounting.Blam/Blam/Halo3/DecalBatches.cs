using System;
using System.Collections.Generic;
using System.Linq;

namespace Blam.Halo3;

// Inside the namespace so these win over s&box's global vector types when this compiles into the mount.
using Vector3 = System.Numerics.Vector3;

// Blended decals merged into few objects of few meshes per grid cell, keeping placement order wherever they overlap (an object draws its meshes and triangles in order; separate objects sort by distance).
public static class DecalBatches
{
	// One decal's triangles of one material (world units) with their bounds per level triangle, as pieces overlap only on a shared level triangle.
	public sealed record Piece( int Decal, int Material, Vector3 Min, Vector3 Max, IReadOnlyDictionary<int, (Vector3 Min, Vector3 Max)> Triangles );

	// One mesh: a material and its pieces (indices into the input) in drawing order.
	public sealed record Batch( int Material, List<int> Pieces );

	const float Pad = 0.001f;

	// Pieces come in placement order; a chain of overlapping decals wider than maxChain cells is split by cell, leaving those pairs to the distance sort.
	public static List<List<Batch>> Group( IReadOnlyList<Piece> pieces, float cell, float maxChain = 2 )
	{
		var decals = pieces.Select( p => p.Decal ).Distinct().ToList();
		var slot = decals.Select( ( d, i ) => (d, i) ).ToDictionary( x => x.d, x => x.i );
		var own = decals.Select( _ => new List<Piece>() ).ToArray();
		foreach ( var p in pieces )
			own[slot[p.Decal]].Add( p );
		var bounds = own.Select( ps => (Min: ps.Select( p => p.Min ).Aggregate( Vector3.Min ), Max: ps.Select( p => p.Max ).Aggregate( Vector3.Max )) ).ToArray();

		// Decals chained by overlapping pieces share a cell.
		var parent = Enumerable.Range( 0, decals.Count ).ToArray();
		int Find( int x ) { while ( parent[x] != x ) x = parent[x] = parent[parent[x]]; return x; }
		var byX = Enumerable.Range( 0, decals.Count ).OrderBy( i => bounds[i].Min.X ).ToList();
		for ( var a = 0; a < byX.Count; a++ )
		{
			var i = byX[a];
			for ( var b = a + 1; b < byX.Count && bounds[byX[b]].Min.X <= bounds[i].Max.X + Pad; b++ )
			{
				var j = byX[b];
				if ( Find( i ) != Find( j ) && Boxes( bounds[i].Min, bounds[i].Max, bounds[j].Min, bounds[j].Max ) && own[i].Any( p => own[j].Any( q => Overlaps( p, q ) ) ) )
					parent[Find( i )] = Find( j );
			}
		}
		var chains = new Dictionary<int, (Vector3 Min, Vector3 Max)>();
		for ( var i = 0; i < decals.Count; i++ )
		{
			var r = Find( i );
			chains[r] = chains.TryGetValue( r, out var c ) ? (Vector3.Min( c.Min, bounds[i].Min ), Vector3.Max( c.Max, bounds[i].Max )) : bounds[i];
		}
		var cellOf = new (int, int, int)[decals.Count];
		for ( var i = 0; i < decals.Count; i++ )
		{
			var chain = chains[Find( i )];
			var size = chain.Max - chain.Min;
			var (min, max) = MathF.Max( size.X, MathF.Max( size.Y, size.Z ) ) <= maxChain * cell ? chain : bounds[i];
			var c = (min + max) / 2 / cell;
			cellOf[i] = ((int)MathF.Floor( c.X ), (int)MathF.Floor( c.Y ), (int)MathF.Floor( c.Z ));
		}

		// A piece joins its material's last mesh in the cell unless a later mesh holds a piece it overlaps.
		var groups = new Dictionary<(int, int, int), List<Batch>>();
		var order = new List<(int, int, int)>();
		for ( var k = 0; k < pieces.Count; k++ )
		{
			var piece = pieces[k];
			var key = cellOf[slot[piece.Decal]];
			if ( !groups.TryGetValue( key, out var batches ) )
			{
				groups[key] = batches = new List<Batch>();
				order.Add( key );
			}

			var last = batches.FindLastIndex( b => b.Material == piece.Material );
			for ( var b = last + 1; last >= 0 && b < batches.Count; b++ )
			{
				if ( batches[b].Pieces.Any( o => Overlaps( pieces[o], piece ) ) )
					last = -1;
			}
			if ( last < 0 )
				batches.Add( new Batch( piece.Material, new List<int> { k } ) );
			else
				batches[last].Pieces.Add( k );
		}
		return order.Select( k => groups[k] ).ToList();
	}

	public static bool Overlaps( Piece a, Piece b )
	{
		if ( !Boxes( a.Min, a.Max, b.Min, b.Max ) )
			return false;
		if ( a.Triangles is null || b.Triangles is null )
			return true;
		var (small, large) = a.Triangles.Count <= b.Triangles.Count ? (a.Triangles, b.Triangles) : (b.Triangles, a.Triangles);
		foreach ( var (triangle, box) in small )
		{
			if ( large.TryGetValue( triangle, out var other ) && Boxes( box.Min, box.Max, other.Min, other.Max ) )
				return true;
		}
		return false;
	}

	static bool Boxes( Vector3 aMin, Vector3 aMax, Vector3 bMin, Vector3 bMax ) =>
		aMin.X <= bMax.X + Pad && bMin.X <= aMax.X + Pad && aMin.Y <= bMax.Y + Pad && bMin.Y <= aMax.Y + Pad && aMin.Z <= bMax.Z + Pad && bMin.Z <= aMax.Z + Pad;
}
