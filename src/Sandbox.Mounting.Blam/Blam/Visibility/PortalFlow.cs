using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Blam.Visibility;

// Inside the namespace so it wins over s&box's global Vector3 when this compiles into the mount.
using Vector3 = System.Numerics.Vector3;

// An opening between two clusters: a convex polygon whose plane faces the front cluster (dot( Normal, p ) > Distance in front).
public sealed record ClusterPortal( int Back, int Front, Vector3 Normal, float Distance, Vector3[] Points );

// Works out which clusters can see which through their portals, as Quake's vis does: a flood of the portals each portal faces (the conservative "might see"), then a flow through the portals clipped by the planes separating the source portal from the portals it passes through.
// Halo 2 and 3 store no potentially visible set (Halo works it out per frame from the portals), so this makes one for Source 2's visibility.
public static class PortalFlow
{
	// Units are s&box's; Quake's epsilon in its own inches.
	const float Epsilon = 0.1f;

	sealed class Directed
	{
		public int Index;
		public int Rank;
		public int From;
		public int To;
		public Vector3 Normal;
		public float Distance;
		public float NormalLength;
		public Vector3 Center;
		public float Radius;
		public Vector3[] Points;
		public ulong[] Flood;
		public ulong[] Visible;
		public bool[] Clusters;
		public bool Done;
	}

	sealed class FlowLevel
	{
		public readonly ulong[] Might;
		public Vector3[] Source = new Vector3[64];
		public Vector3[] PassA = new Vector3[64];
		public Vector3[] PassB = new Vector3[64];

		public FlowLevel( int words ) => Might = new ulong[words];
	}

	sealed class FlowScratch
	{
		readonly int _words;
		FlowLevel[] _levels = new FlowLevel[32];

		public FlowScratch( int words ) => _words = words;

		public FlowLevel GetLevel( int depth )
		{
			if ( depth >= _levels.Length )
				Array.Resize( ref _levels, Math.Max( depth + 1, _levels.Length * 2 ) );
			return _levels[depth] ??= new FlowLevel( _words );
		}
	}

	// Each cluster's row: the clusters it may see (itself always). budget is the most portal steps one portal's flow may take before it settles for its flood.
	public static bool[][] Solve( int clusterCount, IReadOnlyList<ClusterPortal> portals, out string stats, int budget = 200_000 )
	{
		var directed = new List<Directed>( portals.Count * 2 );
		for ( var pi = 0; pi < portals.Count; pi++ )
		{
			var p = portals[pi];
			if ( p.Points.Length < 3 || p.Back < 0 || p.Front < 0 || p.Back >= clusterCount || p.Front >= clusterCount || p.Back == p.Front )
				continue;

			ComputeBounds( p.Points, out var center, out var radius );
			var normalLength = p.Normal.Length();
			var reversed = new Vector3[p.Points.Length];
			for ( var i = 0; i < reversed.Length; i++ )
				reversed[i] = p.Points[reversed.Length - 1 - i];

			// Leaving the back cluster the portal faces the front one; leaving the front it faces back.
			directed.Add( new Directed
			{
				From = p.Back,
				To = p.Front,
				Normal = p.Normal,
				Distance = p.Distance,
				NormalLength = normalLength,
				Center = center,
				Radius = radius,
				Points = p.Points,
			} );
			directed.Add( new Directed
			{
				From = p.Front,
				To = p.Back,
				Normal = -p.Normal,
				Distance = -p.Distance,
				NormalLength = normalLength,
				Center = center,
				Radius = radius,
				Points = reversed,
			} );
		}
		for ( var i = 0; i < directed.Count; i++ )
			directed[i].Index = i;

		var words = (directed.Count + 63) / 64;
		var leavingLists = new List<Directed>[clusterCount];
		for ( var c = 0; c < clusterCount; c++ )
			leavingLists[c] = new();
		for ( var i = 0; i < directed.Count; i++ )
			leavingLists[directed[i].From].Add( directed[i] );
		var leaving = new Directed[clusterCount][];
		for ( var c = 0; c < clusterCount; c++ )
			leaving[c] = leavingLists[c].ToArray();

		// The portals each portal faces and is faced by, flooded through the clusters.
		var front = new bool[directed.Count];
		var seen = new bool[clusterCount];
		var queue = new Queue<int>( clusterCount );
		for ( var pi = 0; pi < directed.Count; pi++ )
		{
			var p = directed[pi];
			Array.Clear( front );
			var pNormal = p.Normal;
			var pDistance = p.Distance;
			var pNormalLength = p.NormalLength;
			var pPoints = p.Points;

			for ( var qi = 0; qi < directed.Count; qi++ )
			{
				if ( qi == pi )
					continue;
				var q = directed[qi];

				var qCenterDist = Vector3.Dot( pNormal, q.Center ) - pDistance;
				var qSlack = q.Radius * pNormalLength * 1.001f + MathF.Abs( qCenterDist ) * 1e-5f + 1e-2f;
				if ( qCenterDist + qSlack < Epsilon )
					continue;
				if ( qCenterDist - qSlack < Epsilon )
				{
					var anyFront = false;
					var qPoints = q.Points;
					for ( var vi = 0; vi < qPoints.Length; vi++ )
					{
						if ( Vector3.Dot( pNormal, qPoints[vi] ) - pDistance >= Epsilon )
						{
							anyFront = true;
							break;
						}
					}
					if ( !anyFront )
						continue;
				}

				var qNormal = q.Normal;
				var qDistance = q.Distance;
				var pCenterDist = Vector3.Dot( qNormal, p.Center ) - qDistance;
				var pSlack = p.Radius * q.NormalLength * 1.001f + MathF.Abs( pCenterDist ) * 1e-5f + 1e-2f;
				if ( pCenterDist - pSlack > -Epsilon )
					continue;
				if ( pCenterDist + pSlack > -Epsilon )
				{
					var anyBehind = false;
					for ( var vi = 0; vi < pPoints.Length; vi++ )
					{
						if ( Vector3.Dot( qNormal, pPoints[vi] ) - qDistance <= -Epsilon )
						{
							anyBehind = true;
							break;
						}
					}
					if ( !anyBehind )
						continue;
				}

				front[qi] = true;
			}

			var flood = new ulong[words];
			p.Flood = flood;
			Array.Clear( seen );
			queue.Clear();
			queue.Enqueue( p.To );
			seen[p.To] = true;
			while ( queue.Count > 0 )
			{
				var clusterLeaving = leaving[queue.Dequeue()];
				for ( var i = 0; i < clusterLeaving.Length; i++ )
				{
					var q = clusterLeaving[i];
					if ( !front[q.Index] || Has( flood, q.Index ) )
						continue;
					Set( flood, q.Index );
					if ( !seen[q.To] )
					{
						seen[q.To] = true;
						queue.Enqueue( q.To );
					}
				}
			}
		}

		// The flow, smallest floods first so later portals can stop at what finished ones see.
		var sorted = directed.OrderBy( d => Count( d.Flood ) ).ToArray();
		for ( var i = 0; i < sorted.Length; i++ )
			sorted[i].Rank = i;

		var exhausted = 0;
		if ( sorted.Length > 0 )
		{
			var workerCount = sorted.Length < 16 ? 1 : Math.Min( Environment.ProcessorCount, sorted.Length );
			if ( workerCount <= 1 )
			{
				var scratch = new FlowScratch( words );
				for ( var i = 0; i < sorted.Length; i++ )
				{
					var p = sorted[i];
					p.Visible = new ulong[words];
					p.Clusters = new bool[clusterCount];
					var steps = 0;
					var unused = false;
					if ( !Flow( p, p.To, 0, p.Flood, p.Points, default, p.Normal, p.Distance, p.NormalLength, leaving, words, ref steps, budget, scratch, ref unused ) )
					{
						exhausted++;
						SetFloodFallback( p, directed, words );
					}
					p.Done = true;
				}
			}
			else
			{
				var next = -1;
				var retries = new List<Directed>();
				Parallel.For( 0, workerCount, _ =>
				{
					var scratch = new FlowScratch( words );
					while ( true )
					{
						var idx = Interlocked.Increment( ref next );
						if ( idx >= sorted.Length )
							break;

						var p = sorted[idx];
						p.Visible = new ulong[words];
						p.Clusters = new bool[clusterCount];
						var steps = 0;
						var usedUnfinishedEarlier = false;
						if ( Flow( p, p.To, 0, p.Flood, p.Points, default, p.Normal, p.Distance, p.NormalLength, leaving, words, ref steps, budget, scratch, ref usedUnfinishedEarlier ) )
						{
							Volatile.Write( ref p.Done, true );
						}
						else if ( !usedUnfinishedEarlier )
						{
							Interlocked.Increment( ref exhausted );
							SetFloodFallback( p, directed, words );
							Volatile.Write( ref p.Done, true );
						}
						else
						{
							lock ( retries )
								retries.Add( p );
						}
					}
				} );

				if ( retries.Count > 0 )
				{
					retries.Sort( static ( a, b ) => a.Rank.CompareTo( b.Rank ) );
					var scratch = new FlowScratch( words );
					for ( var i = 0; i < retries.Count; i++ )
					{
						var p = retries[i];
						Array.Clear( p.Visible );
						Array.Clear( p.Clusters );
						var steps = 0;
						var unused = false;
						if ( !Flow( p, p.To, 0, p.Flood, p.Points, default, p.Normal, p.Distance, p.NormalLength, leaving, words, ref steps, budget, scratch, ref unused ) )
						{
							exhausted++;
							SetFloodFallback( p, directed, words );
						}
						p.Done = true;
					}
				}
			}
		}

		var rows = new bool[clusterCount][];
		for ( var c = 0; c < clusterCount; c++ )
		{
			var row = new bool[clusterCount];
			row[c] = true;
			var clusterLeaving = leaving[c];
			for ( var i = 0; i < clusterLeaving.Length; i++ )
			{
				var clusters = clusterLeaving[i].Clusters;
				for ( var o = 0; o < clusterCount; o++ )
					row[o] |= clusters[o];
			}
			rows[c] = row;
		}

		// Seeing is mutual.
		for ( var a = 0; a < clusterCount; a++ )
		{
			var rowA = rows[a];
			for ( var b = a + 1; b < clusterCount; b++ )
			{
				if ( rowA[b] || rows[b][a] )
					rowA[b] = rows[b][a] = true;
			}
		}

		var pairs = 0;
		for ( var a = 0; a < clusterCount; a++ )
		{
			var row = rows[a];
			for ( var b = 0; b < clusterCount; b++ )
			{
				if ( row[b] )
					pairs++;
			}
		}

		stats = $"{portals.Count} portals, {pairs * 100 / Math.Max( 1, clusterCount * clusterCount )}% of cluster pairs visible, {exhausted} portals over budget";
		return rows;
	}

	static void ComputeBounds( Vector3[] points, out Vector3 center, out float radius )
	{
		var sum = Vector3.Zero;
		for ( var i = 0; i < points.Length; i++ )
			sum += points[i];
		center = sum / points.Length;

		var maxDistSq = 0f;
		for ( var i = 0; i < points.Length; i++ )
		{
			var distSq = Vector3.DistanceSquared( center, points[i] );
			if ( distSq > maxDistSq )
				maxDistSq = distSq;
		}
		radius = MathF.Sqrt( maxDistSq );
	}

	static void SetFloodFallback( Directed p, List<Directed> directed, int words )
	{
		// Too much to follow: everything the flood reaches.
		Array.Copy( p.Flood, p.Visible, words );
		Array.Clear( p.Clusters );
		p.Clusters[p.To] = true;
		for ( var w = 0; w < words; w++ )
		{
			var bits = p.Flood[w];
			while ( bits != 0 )
			{
				var bit = System.Numerics.BitOperations.TrailingZeroCount( bits );
				bits &= bits - 1;
				p.Clusters[directed[(w << 6) + bit].To] = true;
			}
		}
	}

	// Marks what the base portal sees from a cluster on, through each portal still possibly seen; false once over budget.
	static bool Flow(
		Directed baseline,
		int cluster,
		int depth,
		ulong[] prevMight,
		ReadOnlySpan<Vector3> prevSource,
		ReadOnlySpan<Vector3> prevPass,
		Vector3 prevNormal,
		float prevDistance,
		float prevNormalLength,
		Directed[][] leaving,
		int words,
		ref int steps,
		int budget,
		FlowScratch scratch,
		ref bool usedUnfinishedEarlier )
	{
		baseline.Clusters[cluster] = true;
		if ( ++steps > budget )
			return false;

		var clusterLeaving = leaving[cluster];
		if ( clusterLeaving.Length == 0 )
			return true;

		var level = scratch.GetLevel( depth );
		var might = level.Might;
		var baselineVisible = baseline.Visible;
		var baseNormal = baseline.Normal;
		var baseDistance = baseline.Distance;
		var baseNormalLength = baseline.NormalLength;
		var baseCenter = baseline.Center;
		var baseRadius = baseline.Radius;
		var hasPrevPass = !prevPass.IsEmpty;

		for ( var i = 0; i < clusterLeaving.Length; i++ )
		{
			var p = clusterLeaving[i];
			if ( !Has( prevMight, p.Index ) )
				continue;

			// What's left to see through it: what this path might see and that portal might (or does, once done).
			bool done;
			if ( p.Rank < baseline.Rank )
			{
				// An earlier portal still flowing on another thread is waited for, so the result never depends on timing (earlier ranks are always claimed first, so this can't deadlock).
				if ( !Volatile.Read( ref p.Done ) )
				{
					var spin = new SpinWait();
					while ( !Volatile.Read( ref p.Done ) )
						spin.SpinOnce();
				}
				done = true;
			}
			else
			{
				done = false;
			}

			var test = done ? p.Visible : p.Flood;
			var more = false;
			for ( var w = 0; w < words; w++ )
			{
				var m = prevMight[w] & test[w];
				might[w] = m;
				more |= (m & ~baselineVisible[w]) != 0;
			}
			if ( !more && Has( baselineVisible, p.Index ) )
				continue;

			ReadOnlySpan<Vector3> pass;
			var passInA = false;
			{
				var cd = Vector3.Dot( baseNormal, p.Center ) - baseDistance;
				var slack = p.Radius * baseNormalLength * 1.001f + MathF.Abs( cd ) * 1e-5f + 1e-2f;
				if ( cd + slack < -Epsilon )
					continue;
				if ( cd - slack >= -Epsilon )
				{
					pass = p.Points;
				}
				else
				{
					var count = Clip( p.Points, baseNormal, baseDistance, ref level.PassA );
					if ( count < 0 )
						continue;
					if ( count == 0 )
					{
						pass = p.Points;
					}
					else
					{
						pass = level.PassA.AsSpan( 0, count );
						passInA = true;
					}
				}
			}

			ReadOnlySpan<Vector3> source;
			{
				var negNormal = -p.Normal;
				var negDistance = -p.Distance;
				var cd = Vector3.Dot( negNormal, baseCenter ) - negDistance;
				var slack = baseRadius * p.NormalLength * 1.001f + MathF.Abs( cd ) * 1e-5f + 1e-2f;
				if ( cd + slack < -Epsilon )
					continue;
				if ( cd - slack >= -Epsilon )
				{
					source = prevSource;
				}
				else
				{
					var count = Clip( prevSource, negNormal, negDistance, ref level.Source );
					if ( count < 0 )
						continue;
					source = count == 0 ? prevSource : level.Source.AsSpan( 0, count );
				}
			}

			Set( baselineVisible, p.Index );

			if ( hasPrevPass )
			{
				var cd = Vector3.Dot( prevNormal, p.Center ) - prevDistance;
				var slack = p.Radius * prevNormalLength * 1.001f + MathF.Abs( cd ) * 1e-5f + 1e-2f;
				if ( cd + slack < -Epsilon )
					continue;
				if ( cd - slack < -Epsilon )
				{
					ref var dst = ref (passInA ? ref level.PassB : ref level.PassA);
					var count = Clip( pass, prevNormal, prevDistance, ref dst );
					if ( count < 0 )
						continue;
					if ( count > 0 )
					{
						pass = dst.AsSpan( 0, count );
						passInA = !passInA;
					}
				}

				if ( !ClipToSeparators( source, prevPass, ref pass, ref passInA, level, false ) )
					continue;
				if ( !ClipToSeparators( prevPass, source, ref pass, ref passInA, level, true ) )
					continue;
			}

			if ( !Flow( baseline, p.To, depth + 1, might, source, pass, p.Normal, p.Distance, p.NormalLength, leaving, words, ref steps, budget, scratch, ref usedUnfinishedEarlier ) )
				return false;
		}
		return true;
	}

	// Clips the target to the side of each plane through an edge of the source and a corner of the pass that has the pass on one side and the source on the other.
	static bool ClipToSeparators(
		ReadOnlySpan<Vector3> source,
		ReadOnlySpan<Vector3> pass,
		ref ReadOnlySpan<Vector3> target,
		ref bool targetInA,
		FlowLevel level,
		bool flipClip )
	{
		var sourceLen = source.Length;
		var passLen = pass.Length;
		for ( var i = 0; i < sourceLen; i++ )
		{
			var l = i + 1 == sourceLen ? 0 : i + 1;
			var si = source[i];
			var v1 = source[l] - si;
			for ( var j = 0; j < passLen; j++ )
			{
				var pj = pass[j];
				var v2 = pj - si;
				var normal = Vector3.Cross( v1, v2 );
				var length = normal.Length();
				if ( length < Epsilon )
					continue;
				normal /= length;
				var distance = Vector3.Dot( pj, normal );

				// Which side the source is on.
				var flip = false;
				var k = 0;
				for ( ; k < sourceLen; k++ )
				{
					if ( k == i || k == l )
						continue;
					var d = Vector3.Dot( source[k], normal ) - distance;
					if ( d < -Epsilon )
					{
						flip = false;
						break;
					}
					if ( d > Epsilon )
					{
						flip = true;
						break;
					}
				}
				if ( k == sourceLen )
					continue;
				if ( flip )
				{
					normal = -normal;
					distance = -distance;
				}

				// A separating plane has the whole pass on its front.
				var front = 0;
				k = 0;
				for ( ; k < passLen; k++ )
				{
					if ( k == j )
						continue;
					var d = Vector3.Dot( pass[k], normal ) - distance;
					if ( d < -Epsilon )
						break;
					if ( d > Epsilon )
						front++;
				}
				if ( k != passLen || front == 0 )
					continue;

				if ( flipClip )
				{
					normal = -normal;
					distance = -distance;
				}

				ref var dst = ref (targetInA ? ref level.PassB : ref level.PassA);
				var count = Clip( target, normal, distance, ref dst );
				if ( count < 0 )
					return false;
				if ( count > 0 )
				{
					target = dst.AsSpan( 0, count );
					targetInA = !targetInA;
				}
			}
		}
		return true;
	}

	// The part of a convex polygon in front of a plane (on it counts as in front when the whole polygon is):
	// returns -1 for none, 0 for unchanged, or >= 3 written into dst.
	static int Clip( ReadOnlySpan<Vector3> points, Vector3 normal, float distance, ref Vector3[] dst )
	{
		var n = points.Length;
		Span<float> d = n <= 64 ? stackalloc float[n] : new float[n];
		int front = 0, back = 0;
		for ( var i = 0; i < n; i++ )
		{
			var dist = Vector3.Dot( points[i], normal ) - distance;
			d[i] = dist;
			if ( dist > Epsilon )
				front++;
			else if ( dist < -Epsilon )
				back++;
		}
		if ( back == 0 )
			return 0;
		if ( front == 0 )
			return -1;

		var maxOut = n * 2;
		if ( dst.Length < maxOut )
			dst = new Vector3[Math.Max( dst.Length * 2, maxOut )];

		var outCount = 0;
		for ( var i = 0; i < n; i++ )
		{
			var next = i + 1 == n ? 0 : i + 1;
			var a = points[i];
			var b = points[next];
			var da = d[i];
			var db = d[next];
			if ( da >= -Epsilon )
				dst[outCount++] = a;
			if ( (da > Epsilon && db < -Epsilon) || (da < -Epsilon && db > Epsilon) )
				dst[outCount++] = a + (b - a) * (da / (da - db));
		}
		return outCount >= 3 ? outCount : -1;
	}

	static bool Has( ulong[] bits, int i ) => (bits[i >> 6] & (1UL << (i & 63))) != 0;
	static void Set( ulong[] bits, int i ) => bits[i >> 6] |= 1UL << (i & 63);

	static int Count( ulong[] bits )
	{
		var total = 0;
		for ( var i = 0; i < bits.Length; i++ )
			total += System.Numerics.BitOperations.PopCount( bits[i] );
		return total;
	}
}
