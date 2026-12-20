using System;
using System.Collections.Generic;
using System.Linq;

namespace Blam.Gen3.Tags;

using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

// Spatial blend parameters from a Halo 3 or ODST sky atmosphere tag header (skya +0x20..+0x28).
internal readonly record struct SkyAtmosphereBlend( float MaxDistance, float MinDistance, float Falloff )
{
	public static SkyAtmosphereBlend Read( CacheFile cache )
	{
		if ( SkyAtmosphereTag.Of( cache ) is not { } skya )
			return default;
		var d = skya.Data;
		var maxDist = d.F32( 0x20 );
		var minDist = d.F32( 0x24 );
		var falloff = d.F32( 0x28 );
		return new SkyAtmosphereBlend(
			float.IsFinite( maxDist ) ? maxDist : 0f,
			float.IsFinite( minDist ) ? minDist : 0f,
			float.IsFinite( falloff ) && falloff > 0f ? falloff : 1f );
	}

	// Computes Halo 3 and ODST's portal-distance weight for a cluster at distance d world units.
	public float WeightForDistance( float distance )
	{
		if ( MinDistance >= MaxDistance )
			return 1f;
		var t = (MaxDistance - distance) / (MaxDistance - MinDistance);
		if ( t <= 0f )
			return 0f;
		if ( t >= 1f )
			return 1f;
		return MathF.Pow( t, Falloff );
	}
}

// One Reach atmosphere dumpling (scnr +0x2A4, 0x3C bytes): inner/outer 2D polygons, Z height/sink, bounding sphere and fogg palette index.
internal sealed class AtmosphereDumpling
{
	public Vector2[] Inner { get; }
	public Vector2[] Outer { get; }
	public float MinZ { get; }
	public float MaxZ { get; }
	public Vector3 SphereCenter { get; }
	public float SphereRadiusSquared { get; }
	public int FogIndex { get; }

	public AtmosphereDumpling(
		Vector2[] inner,
		Vector2[] outer,
		float minZ,
		float maxZ,
		Vector3 sphereCenter,
		float sphereRadiusSquared,
		int fogIndex )
	{
		Inner = inner ?? [];
		Outer = outer ?? [];
		MinZ = minZ;
		MaxZ = maxZ;
		SphereCenter = sphereCenter;
		SphereRadiusSquared = sphereRadiusSquared;
		FogIndex = fogIndex;
	}

	public static AtmosphereDumpling[] ReadAll( CacheFile cache )
	{
		var scenario = cache?.Scenario?.Data ?? default;
		if ( scenario.IsNull )
			return [];
		var offset = cache.Game.Offsets.Scenario.AtmosphereDumplings;
		if ( offset < 0 )
			return [];

		var result = new List<AtmosphereDumpling>();
		foreach ( var e in scenario.Block( offset, 0x3C ) )
		{
			var innerBlock = e.Block( 0x00, 0x14 );
			var outerBlock = e.Block( 0x0C, 0x14 );
			if ( outerBlock.Count < 3 )
				continue;

			var inner = new Vector2[innerBlock.Count];
			var outer = new Vector2[outerBlock.Count];
			var minZ = float.PositiveInfinity;
			var maxZ = float.NegativeInfinity;
			for ( var i = 0; i < innerBlock.Count; i++ )
			{
				var p = innerBlock[i].Vec3( 0x00 );
				inner[i] = new Vector2( p.X, p.Y );
				minZ = MathF.Min( minZ, p.Z );
				maxZ = MathF.Max( maxZ, p.Z );
			}
			for ( var i = 0; i < outerBlock.Count; i++ )
			{
				var p = outerBlock[i].Vec3( 0x00 );
				outer[i] = new Vector2( p.X, p.Y );
				minZ = MathF.Min( minZ, p.Z );
				maxZ = MathF.Max( maxZ, p.Z );
			}

			var height = e.F32( 0x18 );
			var sink = e.F32( 0x1C );
			var center = e.Vec3( 0x28 );
			var radiusSq = e.F32( 0x34 );
			var fogIndex = e.I16( 0x38 );
			result.Add( new AtmosphereDumpling( inner, outer, minZ - sink, maxZ + height, center, radiusSq, fogIndex ) );
		}
		return result.ToArray();
	}

	// Returns Reach's spatial blend weight in [0, 1] at world position p: 1 inside inner, 0 outside outer, d_outer/(d_outer+d_inner) between them.
	public float Evaluate( Vector3 p )
	{
		if ( Outer.Length < 3 )
			return 0f;
		if ( SphereRadiusSquared > 0f && Vector3.DistanceSquared( p, SphereCenter ) > SphereRadiusSquared )
			return 0f;
		if ( p.Z < MinZ || p.Z > MaxZ )
			return 0f;

		var xy = new Vector2( p.X, p.Y );
		if ( !PointInPolygon( xy, Outer ) )
			return 0f;
		if ( Inner.Length >= 3 && PointInPolygon( xy, Inner ) )
			return 1f;

		var dOuter = DistanceToPolygonEdges( xy, Outer );
		if ( Inner.Length < 3 )
			return dOuter > 0f ? 1f : 0f;
		var dInner = DistanceToPolygonEdges( xy, Inner );
		var denom = dOuter + dInner;
		return denom > 1e-6f ? Math.Clamp( dOuter / denom, 0f, 1f ) : 1f;
	}

	static bool PointInPolygon( Vector2 p, Vector2[] poly )
	{
		var inside = false;
		for ( int i = 0, j = poly.Length - 1; i < poly.Length; j = i++ )
		{
			var a = poly[i];
			var b = poly[j];
			if ( ((a.Y > p.Y) != (b.Y > p.Y)) && (p.X < (b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y) + a.X) )
				inside = !inside;
		}
		return inside;
	}

	static float DistanceToPolygonEdges( Vector2 p, Vector2[] poly )
	{
		var bestSq = float.PositiveInfinity;
		for ( int i = 0, j = poly.Length - 1; i < poly.Length; j = i++ )
		{
			var a = poly[j];
			var b = poly[i];
			var ab = b - a;
			var lenSq = ab.LengthSquared();
			var t = lenSq > 1e-8f ? Math.Clamp( Vector2.Dot( p - a, ab ) / lenSq, 0f, 1f ) : 0f;
			var closest = a + ab * t;
			bestSq = MathF.Min( bestSq, Vector2.DistanceSquared( p, closest ) );
		}
		return float.IsFinite( bestSq ) ? MathF.Sqrt( bestSq ) : 0f;
	}
}

// Per-BSP portal adjacency graph used to compute Halo 3 and ODST shortest portal distances from the camera to nearby clusters.
internal sealed class ClusterPortalGraph
{
	readonly record struct PortalEdge( int Neighbor, Vector3 Center, Vector3[] Points );

	readonly Dictionary<(int Bsp, int Cluster), List<PortalEdge>> _edges = new();
	readonly Dictionary<(int Bsp, int Cluster), AtmosphereCluster> _byKey = new();

	public ClusterPortalGraph( CacheFile cache, ClusterAtmospherics atmospherics )
	{
		if ( cache is null || atmospherics is null )
			return;

		foreach ( var c in atmospherics.Clusters )
			_byKey[(c.Bsp, c.Cluster)] = c;

		foreach ( var bsp in new ScenarioStructureBsps( cache ).SceneBsps )
		{
			if ( bsp.Bsp is null || bsp.Bsp.Data.IsNull )
				continue;
			var sbsp = new StructureBspTag( bsp.Bsp );
			foreach ( var p in sbsp.Portals )
			{
				if ( p.Back < 0 || p.Front < 0 || p.Back == p.Front || p.Points.Length == 0 )
					continue;
				var center = Vector3.Zero;
				for ( var i = 0; i < p.Points.Length; i++ )
					center += p.Points[i];
				center /= p.Points.Length;

				AddEdge( (bsp.Index, p.Back), new PortalEdge( p.Front, center, p.Points ) );
				AddEdge( (bsp.Index, p.Front), new PortalEdge( p.Back, center, p.Points ) );
			}
		}
	}

	// Constructor for synthetic unit tests.
	internal ClusterPortalGraph( IEnumerable<AtmosphereCluster> clusters, IEnumerable<(int Bsp, int Back, int Front, Vector3[] Points)> portals )
	{
		foreach ( var c in clusters )
			_byKey[(c.Bsp, c.Cluster)] = c;
		foreach ( var (bsp, back, front, points) in portals )
		{
			if ( back < 0 || front < 0 || back == front || points.Length == 0 )
				continue;
			var center = Vector3.Zero;
			for ( var i = 0; i < points.Length; i++ )
				center += points[i];
			center /= points.Length;
			AddEdge( (bsp, back), new PortalEdge( front, center, points ) );
			AddEdge( (bsp, front), new PortalEdge( back, center, points ) );
		}
	}

	void AddEdge( (int Bsp, int Cluster) key, PortalEdge edge )
	{
		if ( !_edges.TryGetValue( key, out var list ) )
			_edges[key] = list = new List<PortalEdge>( 4 );
		list.Add( edge );
	}

	// Accumulates normalized per-setting weights across clusters reachable from current within Halo 3 and ODST's portal blend distance.
	public bool ComputeWeights( AtmosphereCluster current, Vector3 eyeWu, SkyAtmosphereBlend blend, Func<AtmosphereCluster, int> settingIndexOf, float[] weights )
	{
		Array.Clear( weights );
		if ( current is null || weights.Length == 0 )
			return false;

		var maxSearch = MathF.Max( 20f, 3f * blend.MaxDistance );
		var bestDist = new Dictionary<int, (float Dist, Vector3 Point)> { [current.Cluster] = (0f, eyeWu) };
		var queue = new PriorityQueue<int, float>();
		queue.Enqueue( current.Cluster, 0f );
		var visited = new HashSet<int>();

		while ( queue.Count > 0 && visited.Count < 64 )
		{
			var cid = queue.Dequeue();
			if ( !visited.Add( cid ) )
				continue;

			var (dist, fromPt) = bestDist[cid];
			if ( dist > maxSearch )
				continue;

			if ( !_edges.TryGetValue( (current.Bsp, cid), out var neighbors ) )
				continue;

			for ( var i = 0; i < neighbors.Count; i++ )
			{
				var edge = neighbors[i];
				var portalPt = ClosestPointOnPortal( fromPt, edge );
				var nextDist = dist + Vector3.Distance( fromPt, portalPt );
				if ( nextDist > maxSearch )
					continue;
				if ( !bestDist.TryGetValue( edge.Neighbor, out var prev ) || nextDist < prev.Dist )
				{
					bestDist[edge.Neighbor] = (nextDist, portalPt);
					queue.Enqueue( edge.Neighbor, nextDist );
				}
			}
		}

		var totalWeight = 0f;
		foreach ( var (cid, (dist, _)) in bestDist )
		{
			if ( !_byKey.TryGetValue( (current.Bsp, cid), out var cluster ) )
				continue;
			var setting = settingIndexOf( cluster );
			if ( setting < 0 || setting >= weights.Length )
				continue;
			var w = blend.WeightForDistance( dist );
			if ( w <= 0f )
				continue;
			weights[setting] += w;
			totalWeight += w;
		}

		if ( totalWeight <= 1e-6f )
			return false;

		var inv = 1f / totalWeight;
		for ( var i = 0; i < weights.Length; i++ )
			weights[i] *= inv;
		return true;
	}

	static Vector3 ClosestPointOnPortal( Vector3 p, in PortalEdge edge )
	{
		var pts = edge.Points;
		if ( pts.Length == 1 )
			return pts[0];
		if ( pts.Length == 2 )
			return ClosestOnSegment( p, pts[0], pts[1] );

		// Project onto fan triangles rooted at vertex 0 (BSP portals are convex polygons).
		var best = edge.Center;
		var bestSq = Vector3.DistanceSquared( p, best );
		for ( var i = 1; i + 1 < pts.Length; i++ )
		{
			var q = SoftCeilings.ClosestPointOnTriangle( p, pts[0], pts[i], pts[i + 1] );
			var dSq = Vector3.DistanceSquared( p, q );
			if ( dSq < bestSq )
			{
				bestSq = dSq;
				best = q;
			}
		}
		return best;
	}

	static Vector3 ClosestOnSegment( Vector3 p, Vector3 a, Vector3 b )
	{
		var ab = b - a;
		var lenSq = ab.LengthSquared();
		return lenSq <= 1e-8f ? a : a + ab * Math.Clamp( Vector3.Dot( p - a, ab ) / lenSq, 0f, 1f );
	}
}

// Smoothly interpolates palette weights over time when cluster fog changes without snapping.
internal sealed class FogWeightSmoother
{
	float[] _current;
	bool _initialized;

	// Derives a smooth time constant (seconds) from a scenario's cfxs exposure adaptation rate, falling back to 0.85 s.
	public static float TimeConstantFromCameraFx( CameraFxTag cameraFx, float fallbackSeconds = 0.85f )
	{
		if ( cameraFx is null || !float.IsFinite( cameraFx.ExposureRate ) || cameraFx.ExposureRate <= 1e-4f )
			return fallbackSeconds;
		return Math.Clamp( 1f / (30f * cameraFx.ExposureRate), 0.25f, 2.0f );
	}

	public void Reset()
	{
		_initialized = false;
		if ( _current is not null )
			Array.Clear( _current );
	}

	public ReadOnlySpan<float> Step( ReadOnlySpan<float> target, float dt, float timeConstantSeconds )
	{
		if ( _current is null || _current.Length != target.Length )
		{
			_current = new float[target.Length];
			_initialized = false;
		}

		if ( !_initialized || dt <= 0f || timeConstantSeconds <= 1e-4f )
		{
			target.CopyTo( _current );
			_initialized = true;
			return _current;
		}

		var alpha = 1f - MathF.Exp( -dt / timeConstantSeconds );
		var maxDiff = 0f;
		var sum = 0f;
		for ( var i = 0; i < _current.Length; i++ )
		{
			var diff = MathF.Abs( target[i] - _current[i] );
			if ( diff > maxDiff )
				maxDiff = diff;
			_current[i] += (target[i] - _current[i]) * alpha;
			if ( _current[i] < 1e-5f )
				_current[i] = 0f;
			sum += _current[i];
		}

		if ( maxDiff < 1e-4f )
		{
			target.CopyTo( _current );
			return _current;
		}

		if ( sum > 1e-6f )
		{
			var inv = 1f / sum;
			for ( var i = 0; i < _current.Length; i++ )
				_current[i] *= inv;
		}
		else
		{
			target.CopyTo( _current );
		}
		return _current;
	}
}

// Engine-free weighted blenders matching Reach fogg accumulation (thickness/intensity weighted) and Halo 3 / ODST skya setting accumulation.
internal static class FogBlending
{
	// Blends Reach AtmosphereFogTag palette entries using Reach's exact thickness and intensity weighting (fog-composite.md §2.2).
	public static AtmosphereFogTag BlendReachFog( AtmosphereFogTag[] palette, ReadOnlySpan<float> weights )
	{
		if ( palette is null || palette.Length == 0 )
			return null;

		var singleIndex = -1;
		var activeCount = 0;
		for ( var i = 0; i < Math.Min( palette.Length, weights.Length ); i++ )
		{
			if ( weights[i] > 1e-5f && palette[i] is not null )
			{
				singleIndex = i;
				activeCount++;
			}
		}
		if ( activeCount == 0 )
			return palette.FirstOrDefault( f => f is not null );
		if ( activeCount == 1 )
			return palette[singleIndex];

		float wTotal = 0f, wSky = 0f, wGnd = 0f, wLight = 0f;
		float distBias = 0f, depthFade = 0f;
		float skyBase = 0f, skyHeight = 0f, skyEnd = 0f;
		var skyColor = Vector3.Zero;
		float gndBase = 0f, gndHeight = 0f, gndEnd = 0f;
		var gndColor = Vector3.Zero;
		var lightDir = Vector3.Zero;
		var lightColor = Vector3.Zero;
		float lightAng = 0f, lightDepth = 0f, lightBias = 0f;

		var count = Math.Min( palette.Length, weights.Length );
		for ( var i = 0; i < count; i++ )
		{
			var w = weights[i];
			var f = palette[i];
			if ( w <= 0f || f is null )
				continue;

			wTotal += w;
			distBias += w * f.DistanceBias;
			depthFade += w * f.DepthFadeFactor;

			var ws = w * f.Sky.Thickness;
			wSky += ws;
			skyBase += ws * f.Sky.BaseHeight;
			skyHeight += ws * f.Sky.Height;
			skyEnd += ws * f.Sky.FalloffEnd;
			skyColor += ws * f.Sky.Color;

			var wg = w * f.Ground.Thickness;
			wGnd += wg;
			gndBase += wg * f.Ground.BaseHeight;
			gndHeight += wg * f.Ground.Height;
			gndEnd += wg * f.Ground.FalloffEnd;
			gndColor += wg * f.Ground.Color;

			var wl = w * f.LightIntensity;
			wLight += wl;
			lightDir += wl * f.LightDirection;
			lightColor += wl * f.LightColor;
			lightAng += wl * f.LightAngularFalloff;
			lightDepth += wl * f.LightDepthFalloff;
			lightBias += wl * f.LightDepthBias;
		}

		var invW = 1f / MathF.Max( wTotal, 1e-4f );
		var invSky = 1f / MathF.Max( wSky, 1e-4f );
		var invGnd = 1f / MathF.Max( wGnd, 1e-4f );
		var invLight = 1f / MathF.Max( wLight, 1e-4f );

		return new AtmosphereFogTag(
			distBias * invW,
			depthFade * invW,
			new FogLayer( skyBase * invSky, skyHeight * invSky, wSky * invW, skyEnd * invSky, skyColor * invSky ),
			new FogLayer( gndBase * invGnd, gndHeight * invGnd, wGnd * invW, gndEnd * invGnd, gndColor * invGnd ),
			lightDir * invLight,
			lightColor * invLight,
			wLight * invW,
			lightAng * invLight,
			lightDepth * invLight,
			lightBias * invLight );
	}

	// Blends Reach patchy fog palette entries using Reach's exact density weighting.
	public static ReachPatchyFog BlendReachPatchy( ReachPatchyFog[] palette, ReadOnlySpan<float> weights )
	{
		if ( palette is null || palette.Length == 0 )
			return null;

		var singleIndex = -1;
		var activeCount = 0;
		for ( var i = 0; i < Math.Min( palette.Length, weights.Length ); i++ )
		{
			if ( weights[i] > 1e-5f && palette[i] is not null )
			{
				singleIndex = i;
				activeCount++;
			}
		}
		if ( activeCount == 0 )
			return palette.FirstOrDefault( f => f is not null );
		if ( activeCount == 1 )
			return palette[singleIndex];

		float wTotal = 0f, wPatchy = 0f;
		var tint = Vector3.Zero;
		var innerTint = Vector3.Zero;
		float fullHeight = 0f, halfHeight = 0f;
		var wind = Vector3.Zero;

		var count = Math.Min( palette.Length, weights.Length );
		for ( var i = 0; i < count; i++ )
		{
			var w = weights[i];
			var p = palette[i];
			if ( w <= 0f || p is null )
				continue;

			wTotal += w;
			var wp = w * p.Density;
			wPatchy += wp;
			tint += wp * p.Tint;
			innerTint += wp * p.InnerTint;
			fullHeight += wp * p.FullHeight;
			halfHeight += wp * p.HalfHeight;
			wind += wp * p.Wind;
		}

		var invW = 1f / MathF.Max( wTotal, 1e-4f );
		var invP = 1f / MathF.Max( wPatchy, 1e-4f );
		return new ReachPatchyFog( wPatchy * invW, tint * invP, innerTint * invP, fullHeight * invP, halfHeight * invP, wind * invP );
	}

	// Evaluates Reach's combined spatial dumpling weights and smoothed cluster weights into final palette weights.
	public static void CombineReachWeights(
		AtmosphereDumpling[] dumplings,
		Vector3 eyeWu,
		ReadOnlySpan<float> clusterWeights,
		int fallbackIndex,
		Span<float> output )
	{
		output.Clear();
		var dumplingTotal = 0f;
		if ( dumplings is not null )
		{
			for ( var i = 0; i < dumplings.Length; i++ )
			{
				var d = dumplings[i];
				if ( d.FogIndex < 0 || d.FogIndex >= output.Length )
					continue;
				var w = d.Evaluate( eyeWu );
				if ( w <= 0f )
					continue;
				output[d.FogIndex] += w;
				dumplingTotal += w;
			}
		}

		var remaining = 1f - dumplingTotal;
		if ( remaining > 0f )
		{
			var clusterScale = remaining + 1e-4f;
			var clusterAdded = 0f;
			for ( var i = 0; i < Math.Min( output.Length, clusterWeights.Length ); i++ )
			{
				if ( clusterWeights[i] <= 0f )
					continue;
				var contrib = clusterWeights[i] * clusterScale;
				output[i] += contrib;
				clusterAdded += contrib;
			}
			var stillRemaining = 1f - (dumplingTotal + clusterAdded);
			if ( stillRemaining > 0f && fallbackIndex >= 0 && fallbackIndex < output.Length )
				output[fallbackIndex] += stillRemaining + 1e-4f;
		}
	}

	// Blends Halo 3 or ODST skya atmosphere settings by normalized weights.
	public static AtmosphereSetting BlendHalo3Atmosphere( IReadOnlyList<AtmosphereSetting> settings, ReadOnlySpan<float> weights )
	{
		if ( settings is null || settings.Count == 0 )
			return null;

		var singleIndex = -1;
		var activeCount = 0;
		for ( var i = 0; i < Math.Min( settings.Count, weights.Length ); i++ )
		{
			if ( weights[i] > 1e-5f && settings[i] is not null )
			{
				singleIndex = i;
				activeCount++;
			}
		}
		if ( activeCount == 0 )
			return settings.FirstOrDefault( s => s is not null );
		if ( activeCount == 1 )
			return settings[singleIndex];

		uint flags = 0;
		var sunDir = Vector3.Zero;
		var sunColor = Vector3.Zero;
		float seaLevel = 0f, rayH = 0f, mieH = 0f, sunPhase = 0f, distBias = 0f, maxThick = 0f;
		var betaM = Vector3.Zero;
		var betaP = Vector3.Zero;
		var betaMTheta = Vector3.Zero;
		var betaPTheta = Vector3.Zero;
		float sheetDensity = 0f, fullH = 0f, halfH = 0f;
		var wind = Vector3.Zero;
		float totalW = 0f, patchyW = 0f;

		var count = Math.Min( settings.Count, weights.Length );
		for ( var i = 0; i < count; i++ )
		{
			var w = weights[i];
			var s = settings[i];
			if ( w <= 0f || s is null || (s.Flags & 1) == 0 )
				continue;

			totalW += w;
			flags |= s.Flags;

			var pitchRad = s.Pitch * MathF.PI / 180f;
			var headRad = s.Heading * MathF.PI / 180f;
			var dir = new Vector3( MathF.Cos( headRad ) * MathF.Sin( pitchRad ), MathF.Sin( headRad ) * MathF.Sin( pitchRad ), MathF.Cos( pitchRad ) );
			sunDir += w * dir;

			var lum = 0.212656f * s.Color.X + 0.715158f * s.Color.Y + 0.0721856f * s.Color.Z;
			var normalizedColor = lum > 1e-6f ? s.Color * (s.Intensity / lum) : Vector3.Zero;
			sunColor += w * normalizedColor;

			seaLevel += w * s.SeaLevel;
			rayH += w * s.RayleighHeightScale;
			mieH += w * s.MieHeightScale;
			sunPhase += w * s.SunPhaseFunction;
			distBias += w * s.DistanceBias;
			maxThick += w * s.MaxFogThickness;
			betaM += w * s.BetaM;
			betaP += w * s.BetaP;
			betaMTheta += w * s.BetaMThetaPrefix;
			betaPTheta += w * s.BetaPThetaPrefix;

			var wp = (s.Flags & 4) != 0 ? w * s.SheetDensity : 0f;
			patchyW += wp;
			fullH += wp * s.FullIntensityHeight;
			halfH += wp * s.HalfIntensityHeight;
			wind += wp * s.WindDirection;
		}

		if ( totalW <= 1e-6f )
			return settings[singleIndex];

		var inv = 1f / totalW;
		sunDir = sunDir.LengthSquared() > 1e-6f ? Vector3.Normalize( sunDir ) : Vector3.UnitZ;
		var outPitch = MathF.Acos( Math.Clamp( sunDir.Z, -1f, 1f ) ) * 180f / MathF.PI;
		var outHeading = MathF.Atan2( sunDir.Y, sunDir.X ) * 180f / MathF.PI;

		var finalSunColor = sunColor * inv;
		var finalIntensity = 0.212656f * finalSunColor.X + 0.715158f * finalSunColor.Y + 0.0721856f * finalSunColor.Z;
		var finalTint = finalIntensity > 1e-6f ? finalSunColor / finalIntensity : Vector3.One;

		sheetDensity = patchyW * inv;
		var invP = patchyW > 1e-4f ? 1f / patchyW : 0f;

		return new AtmosphereSetting(
			flags,
			"blended",
			outPitch,
			outHeading,
			finalTint,
			finalIntensity,
			seaLevel * inv,
			rayH * inv,
			mieH * inv,
			sunPhase * inv,
			distBias * inv,
			maxThick * inv,
			betaM * inv,
			betaP * inv,
			betaMTheta * inv,
			betaPTheta * inv,
			sheetDensity,
			fullH * invP,
			halfH * invP,
			wind * invP );
	}
}
