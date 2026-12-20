using System;
using System.Collections.Generic;

namespace Blam.Gen3;

using Vector3 = System.Numerics.Vector3;

// Per-ceiling ignore flags from the scenario's soft ceilings block (scnr metadata +0x00).
[Flags]
internal enum SoftCeilingFlags : ushort
{
	None = 0,
	IgnoreBipeds = 1 << 0,
	IgnoreVehicles = 1 << 1,
	IgnoreCamera = 1 << 2,
	IgnoreHugeVehicles = 1 << 3,
}

// Soft ceiling types stored in structure design tags (sddt +0x10 in H3/ODST, +0x40 in Reach).
internal enum SoftCeilingType : short
{
	Acceleration = 0,
	SoftKill = 1,
	SlipSurface = 2,
}

// Physics push-back and damping parameters for acceleration soft ceilings, read from Reach globals or defaulted for Halo 3 and ODST.
internal readonly record struct SoftCeilingParameters(
	float BipedAcceleration,
	float BipedNormalDamping,
	float BipedTangentDamping,
	float BipedMinTangentVelocity,
	float VehicleAcceleration,
	float VehicleNormalDamping,
	float VehicleTangentDamping )
{
	public static SoftCeilingParameters Halo3Defaults { get; } = new( 30f, 8f, 2f, 0f, 20f, 4f, 1f );

	public static SoftCeilingParameters Read( CacheFile cache )
	{
		if ( cache?.Globals is not { Address: not 0 } globals || globals.Data.IsNull )
			return Halo3Defaults;
		var offset = cache.Game.Offsets.Globals.SoftCeilings;
		if ( offset < 0 )
			return Halo3Defaults;
		var e = globals.Data.Element( offset, 0x1C, 0 );
		if ( e.IsNull )
			return Halo3Defaults;
		var bipedAccel = e.F32( 0x00 );
		var vehicleAccel = e.F32( 0x10 );
		if ( !float.IsFinite( bipedAccel ) || !float.IsFinite( vehicleAccel ) || (bipedAccel <= 0f && vehicleAccel <= 0f) )
			return Halo3Defaults;
		return new SoftCeilingParameters(
			bipedAccel,
			e.F32( 0x04 ),
			e.F32( 0x08 ),
			e.F32( 0x0C ),
			vehicleAccel,
			e.F32( 0x14 ),
			e.F32( 0x18 ) );
	}
}

// One structure design soft-ceiling triangle with its plane, bounding sphere, vertices and scenario ignore flags.
internal readonly record struct SoftCeilingTriangle(
	string Name,
	SoftCeilingFlags Flags,
	Vector3 Normal,
	float Distance,
	Vector3 Center,
	float Radius,
	Vector3 V0,
	Vector3 V1,
	Vector3 V2 )
{
	public bool Ignores( bool isBiped ) =>
		((isBiped ? SoftCeilingFlags.IgnoreBipeds : SoftCeilingFlags.IgnoreVehicles) & Flags) != 0;
}

// Engine-free reader and physics evaluator for Gen3 structure design acceleration barriers (type 0) and slip surfaces (type 2).
internal sealed class SoftCeilings
{
	public const float SlipRadiusWu = 0.2f;
	public const float BipedMinSearchWu = 1f;
	public const float BipedMaxSearchWu = 6f;
	public const float VehicleMinSearchWu = 3f;
	public const float VehicleMaxSearchWu = 10f;
	const float CreaseToleranceWu = 0.1f;
	const float PenetrationEpsilonWu = 0.001f;
	const int SoftCeilingSize = 0x14;
	const int SoftCeilingTrianglesBlock = 0x8;
	const int SoftCeilingTriangleSize = 0x44;
	const int ScenarioSoftCeilingSize = 0x0C;
	const float GridCellSize = 8f;
	const int MaxCellsPerTriangle = 64;

	readonly SpatialGrid _accelGrid;
	readonly SpatialGrid _slipGrid;

	public SoftCeilingParameters Parameters { get; }
	public IReadOnlyList<SoftCeilingTriangle> AccelerationTriangles { get; }
	public IReadOnlyList<SoftCeilingTriangle> SlipTriangles { get; }
	public bool HasAcceleration => AccelerationTriangles.Count > 0;
	public bool HasSlip => SlipTriangles.Count > 0;
	public bool HasAny => HasAcceleration || HasSlip;
	public Vector3 AccelMin => _accelGrid.Min;
	public Vector3 AccelMax => _accelGrid.Max;
	public Vector3 SlipMin => _slipGrid.Min;
	public Vector3 SlipMax => _slipGrid.Max;

	public SoftCeilings(
		SoftCeilingParameters parameters,
		IReadOnlyList<SoftCeilingTriangle> accelerationTriangles,
		IReadOnlyList<SoftCeilingTriangle> slipTriangles )
	{
		Parameters = parameters;
		AccelerationTriangles = accelerationTriangles ?? [];
		SlipTriangles = slipTriangles ?? [];
		_accelGrid = new SpatialGrid( AccelerationTriangles );
		_slipGrid = new SpatialGrid( SlipTriangles );
	}

	public static SoftCeilings Read( CacheFile cache )
	{
		var scenario = cache?.Scenario?.Data ?? default;
		if ( scenario.IsNull )
			return new SoftCeilings( SoftCeilingParameters.Halo3Defaults, [], [] );

		var at = cache.Game.Offsets.Scenario;
		var parameters = SoftCeilingParameters.Read( cache );
		var metadata = new Dictionary<string, SoftCeilingFlags>( StringComparer.OrdinalIgnoreCase );
		if ( at.SoftCeilingMetadata >= 0 )
		{
			foreach ( var e in scenario.Block( at.SoftCeilingMetadata, ScenarioSoftCeilingSize ) )
			{
				var name = e.StringId( 0x04 ) ?? "";
				var flags = (SoftCeilingFlags)e.U16( 0x00 );
				if ( metadata.TryGetValue( name, out var existing ) )
					metadata[name] = existing & flags;
				else
					metadata[name] = flags;
			}
		}

		var accel = new List<SoftCeilingTriangle>();
		var slip = new List<SoftCeilingTriangle>();

		void ReadDesign( TagEntry design )
		{
			if ( design is null || design.Data.IsNull )
				return;
			foreach ( var sc in design.Data.Block( at.SoftCeilings, SoftCeilingSize ) )
			{
				var type = (SoftCeilingType)sc.I16( 0x04 );
				if ( type is not (SoftCeilingType.Acceleration or SoftCeilingType.SlipSurface) )
					continue;

				var name = sc.StringId( 0x00 ) ?? "";
				var flags = metadata.TryGetValue( name, out var f ) ? f : SoftCeilingFlags.None;
				if ( type == SoftCeilingType.Acceleration && (flags & (SoftCeilingFlags.IgnoreBipeds | SoftCeilingFlags.IgnoreVehicles)) == (SoftCeilingFlags.IgnoreBipeds | SoftCeilingFlags.IgnoreVehicles) )
					continue;

				var target = type == SoftCeilingType.Acceleration ? accel : slip;
				foreach ( var tri in sc.Block( SoftCeilingTrianglesBlock, SoftCeilingTriangleSize ) )
				{
					var normal = tri.Vec3( 0x00 );
					if ( normal.LengthSquared() < 1e-8f )
						continue;
					normal = Vector3.Normalize( normal );
					target.Add( new SoftCeilingTriangle(
						name,
						flags,
						normal,
						tri.F32( 0x0C ),
						tri.Vec3( 0x10 ),
						tri.F32( 0x1C ),
						tri.Vec3( 0x20 ),
						tri.Vec3( 0x2C ),
						tri.Vec3( 0x38 ) ) );
				}
			}
		}

		if ( at.StructureDesigns >= 0 )
		{
			foreach ( var designEntry in scenario.Block( at.StructureDesigns, at.StructureDesignSize ) )
				ReadDesign( designEntry.Reference( 0 ) );
		}
		else if ( at.StructureBspDesign >= 0 )
		{
			foreach ( var bspEntry in scenario.Block( at.StructureBsps, at.StructureBspSize ) )
				ReadDesign( bspEntry.Reference( at.StructureBspDesign ) );
		}

		return new SoftCeilings( parameters, accel, slip );
	}

	// Evaluates acceleration soft ceilings for one mover in Halo world units and writes the updated velocity when pushed back.
	public bool EvaluateAcceleration(
		Vector3 posWu,
		Vector3 prevPosWu,
		Vector3 velWu,
		float dt,
		bool isBiped,
		bool wasInside,
		out Vector3 newVelWu,
		out Vector3 pushNormal )
	{
		newVelWu = velWu;
		pushNormal = Vector3.Zero;
		if ( !HasAcceleration || dt <= 0f )
			return false;

		var maxSearch = isBiped ? BipedMaxSearchWu : VehicleMaxSearchWu;
		if ( !_accelGrid.Overlaps( posWu, maxSearch ) )
			return false;

		var minSearch = wasInside ? maxSearch : (isBiped ? BipedMinSearchWu : VehicleMinSearchWu);
		var stepDist = Vector3.Distance( posWu, prevPosWu );
		var speedDist = velWu.Length() * dt;
		var radius = Math.Clamp( MathF.Max( 2f * stepDist, 2f * speedDist ), minSearch, maxSearch );

		var scratch = Scratch.Get();
		scratch.Candidates.Clear();
		scratch.BeginStamp();
		_accelGrid.Collect( posWu, radius, scratch );
		if ( scratch.Candidates.Count == 0 )
			return false;

		var minDist = float.PositiveInfinity;
		var minPenDist = float.PositiveInfinity;
		var minOppDist = float.PositiveInfinity;
		var bestPenIndex = -1;
		var bestPenClosest = Vector3.Zero;
		var hits = scratch.Hits;
		hits.Clear();

		for ( var i = 0; i < scratch.Candidates.Count; i++ )
		{
			var idx = scratch.Candidates[i];
			var tri = AccelerationTriangles[idx];
			if ( tri.Ignores( isBiped ) )
				continue;

			var signedDist = Vector3.Dot( posWu, tri.Normal ) - tri.Distance;
			if ( MathF.Abs( signedDist ) >= radius )
				continue;

			var sphereDist = Vector3.Distance( posWu, tri.Center ) - tri.Radius;
			if ( sphereDist >= radius )
				continue;

			var closest = ClosestPointOnTriangle( posWu, tri.V0, tri.V1, tri.V2 );
			var dist = Vector3.Distance( posWu, closest );
			if ( dist >= radius )
				continue;

			hits.Add( new TriangleHit( idx, signedDist, dist, closest ) );
			if ( dist < minDist )
			{
				minDist = dist;
				radius = MathF.Min( radius, minDist + CreaseToleranceWu );
			}
			if ( signedDist < 0f && dist < minPenDist )
			{
				minPenDist = dist;
				bestPenIndex = idx;
				bestPenClosest = closest;
			}
			else if ( signedDist > 0f && dist < minOppDist )
			{
				minOppDist = dist;
			}
		}

		if ( bestPenIndex < 0 )
			return false;

		// Ignore when a closer opposing face shows the mover sits on the playable side of a folded barrier.
		if ( minOppDist < minPenDist - PenetrationEpsilonWu )
			return false;

		var normalSum = AccelerationTriangles[bestPenIndex].Normal;
		var firstNormal = normalSum;
		var secondNormal = Vector3.Zero;
		var normalCount = 1;
		var cutoff = minPenDist + CreaseToleranceWu;

		for ( var i = 0; i < hits.Count && normalCount < 3; i++ )
		{
			var h = hits[i];
			if ( h.SignedDist >= 0f || h.Dist > cutoff || h.Index == bestPenIndex )
				continue;
			var n = AccelerationTriangles[h.Index].Normal;
			if ( Vector3.Dot( n, firstNormal ) > 0.999f )
				continue;
			if ( normalCount == 2 && Vector3.Dot( n, secondNormal ) > 0.999f )
				continue;
			if ( normalCount == 1 )
				secondNormal = n;
			normalSum += n;
			normalCount++;
		}

		Vector3 normal;
		if ( normalSum.LengthSquared() > 1e-6f )
			normal = Vector3.Normalize( normalSum );
		else
		{
			var toward = bestPenClosest - posWu;
			if ( toward.LengthSquared() < 1e-8f )
				return false;
			normal = Vector3.Normalize( toward );
		}

		if ( Vector3.Dot( posWu - bestPenClosest, normal ) >= -PenetrationEpsilonWu )
			return false;

		pushNormal = normal;
		newVelWu = StepVelocity( velWu, normal, minPenDist, dt, isBiped, Parameters );
		return true;
	}

	// Integrates Halo's penetration-scaled push acceleration and normal/tangential velocity damping.
	public static Vector3 StepVelocity( Vector3 velWu, Vector3 normal, float penetrationDistWu, float dt, bool isBiped, SoftCeilingParameters p )
	{
		var accel = isBiped ? p.BipedAcceleration : p.VehicleAcceleration;
		var normDamp = isBiped ? p.BipedNormalDamping : p.VehicleNormalDamping;
		var tanDamp = isBiped ? p.BipedTangentDamping : p.VehicleTangentDamping;

		var pushed = velWu + normal * (dt * accel * penetrationDistWu);
		var vNorm = normal * Vector3.Dot( pushed, normal );
		var vTan = pushed - vNorm;
		if ( isBiped && vTan.LengthSquared() < p.BipedMinTangentVelocity * p.BipedMinTangentVelocity )
			tanDamp = 0f;

		var normFactor = Math.Clamp( 1f - dt * normDamp, 0f, 1f );
		var tanFactor = Math.Clamp( 1f - dt * tanDamp, 0f, 1f );
		return vNorm * normFactor + vTan * tanFactor;
	}

	// Checks whether a biped foot position (Halo world units) touches a type-2 slip surface within Halo's 0.2 wu threshold.
	public bool TryEvaluateSlip( Vector3 feetWu, out Vector3 slipNormal, float radiusWu = SlipRadiusWu )
	{
		slipNormal = Vector3.UnitZ;
		if ( !HasSlip || !_slipGrid.Overlaps( feetWu, radiusWu ) )
			return false;

		var scratch = Scratch.Get();
		scratch.Candidates.Clear();
		scratch.BeginStamp();
		_slipGrid.Collect( feetWu, radiusWu, scratch );

		var bestDist = radiusWu;
		var hit = false;
		for ( var i = 0; i < scratch.Candidates.Count; i++ )
		{
			var tri = SlipTriangles[scratch.Candidates[i]];
			var sphereDist = Vector3.Distance( feetWu, tri.Center ) - tri.Radius;
			if ( sphereDist >= bestDist )
				continue;
			var closest = ClosestPointOnTriangle( feetWu, tri.V0, tri.V1, tri.V2 );
			var dist = Vector3.Distance( feetWu, closest );
			if ( dist < bestDist )
			{
				bestDist = dist;
				slipNormal = tri.Normal.Z < 0f ? -tri.Normal : tri.Normal;
				hit = true;
			}
		}
		return hit;
	}

	// Removes uphill velocity and slides a player downhill along an unwalkable slip surface.
	public static Vector3 ComputeSlipVelocity( Vector3 velocity, Vector3 slopeNormal, Vector3 gravity, float dt )
	{
		if ( dt <= 0f )
			return velocity;

		var n = slopeNormal.LengthSquared() > 1e-6f ? Vector3.Normalize( slopeNormal ) : Vector3.UnitZ;
		if ( n.Z < 0f )
			n = -n;

		var downhill = gravity - n * Vector3.Dot( gravity, n );
		var downhillLenSq = downhill.LengthSquared();
		var gravMag = gravity.Length();
		if ( downhillLenSq > 1e-4f )
		{
			var downhillDir = downhill / MathF.Sqrt( downhillLenSq );
			var along = Vector3.Dot( velocity, downhillDir );
			if ( along < 0f )
				velocity -= downhillDir * along;
			// Add a gentle downhill nudge when slow so shallow slip ledges overcome capsule contact friction without overspeeding on steep slopes.
			if ( along < gravMag * 0.35f )
				velocity += downhill * (0.5f * dt);
		}
		else
		{
			// Nearly flat slip ledge: nudge horizontally so the player slides off instead of standing still.
			var horiz = new Vector3( velocity.X, velocity.Y, 0f );
			var dir = horiz.LengthSquared() > 1e-4f ? Vector3.Normalize( horiz ) : Vector3.UnitX;
			if ( horiz.Length() < gravMag * 0.25f )
				velocity += dir * (gravMag * 0.25f * dt);
		}
		return velocity;
	}

	// Exact Voronoi-region closest point on triangle (a, b, c) to point p.
	public static Vector3 ClosestPointOnTriangle( Vector3 p, Vector3 a, Vector3 b, Vector3 c )
	{
		var ab = b - a;
		var ac = c - a;
		var ap = p - a;
		var d1 = Vector3.Dot( ab, ap );
		var d2 = Vector3.Dot( ac, ap );
		if ( d1 <= 0f && d2 <= 0f )
			return a;

		var bp = p - b;
		var d3 = Vector3.Dot( ab, bp );
		var d4 = Vector3.Dot( ac, bp );
		if ( d3 >= 0f && d4 <= d3 )
			return b;

		var vc = d1 * d4 - d3 * d2;
		if ( vc <= 0f && d1 >= 0f && d3 <= 0f )
			return a + ab * (d1 / (d1 - d3));

		var cp = p - c;
		var d5 = Vector3.Dot( ab, cp );
		var d6 = Vector3.Dot( ac, cp );
		if ( d6 >= 0f && d5 <= d6 )
			return c;

		var vb = d5 * d2 - d1 * d6;
		if ( vb <= 0f && d2 >= 0f && d6 <= 0f )
			return a + ac * (d2 / (d2 - d6));

		var va = d3 * d6 - d5 * d4;
		if ( va <= 0f && (d4 - d3) >= 0f && (d5 - d6) >= 0f )
		{
			var w = (d4 - d3) / ((d4 - d3) + (d5 - d6));
			return b + (c - b) * w;
		}

		var denom = 1f / (va + vb + vc);
		var v = vb * denom;
		var w2 = vc * denom;
		return a + ab * v + ac * w2;
	}

	readonly record struct TriangleHit( int Index, float SignedDist, float Dist, Vector3 Closest );

	sealed class Scratch
	{
		[ThreadStatic] static Scratch _instance;
		public readonly List<int> Candidates = new( 64 );
		public readonly List<TriangleHit> Hits = new( 32 );
		int[] _stamps = [];
		int _stamp;

		public static Scratch Get() => _instance ??= new Scratch();

		public void BeginStamp()
		{
			if ( ++_stamp == int.MaxValue )
			{
				Array.Clear( _stamps );
				_stamp = 1;
			}
		}

		public bool TryMark( int index, int capacity )
		{
			if ( _stamps.Length < capacity )
				_stamps = new int[Math.Max( capacity, _stamps.Length * 2 )];
			if ( _stamps[index] == _stamp )
				return false;
			_stamps[index] = _stamp;
			return true;
		}
	}

	sealed class SpatialGrid
	{
		readonly Dictionary<(int X, int Y, int Z), List<int>> _cells = new();
		readonly List<int> _overflow = new();
		readonly int _count;

		public Vector3 Min { get; }
		public Vector3 Max { get; }

		public SpatialGrid( IReadOnlyList<SoftCeilingTriangle> tris )
		{
			_count = tris.Count;
			if ( _count == 0 )
			{
				Min = new Vector3( float.PositiveInfinity );
				Max = new Vector3( float.NegativeInfinity );
				return;
			}

			var min = new Vector3( float.PositiveInfinity );
			var max = new Vector3( float.NegativeInfinity );
			for ( var i = 0; i < _count; i++ )
			{
				var t = tris[i];
				var tMin = Vector3.Min( t.V0, Vector3.Min( t.V1, t.V2 ) );
				var tMax = Vector3.Max( t.V0, Vector3.Max( t.V1, t.V2 ) );
				min = Vector3.Min( min, tMin );
				max = Vector3.Max( max, tMax );

				var c0 = Cell( tMin );
				var c1 = Cell( tMax );
				var span = (long)(c1.X - c0.X + 1) * (c1.Y - c0.Y + 1) * (c1.Z - c0.Z + 1);
				if ( span > MaxCellsPerTriangle )
				{
					_overflow.Add( i );
					continue;
				}

				for ( var x = c0.X; x <= c1.X; x++ )
				for ( var y = c0.Y; y <= c1.Y; y++ )
				for ( var z = c0.Z; z <= c1.Z; z++ )
				{
					var key = (x, y, z);
					if ( !_cells.TryGetValue( key, out var bucket ) )
						_cells[key] = bucket = new List<int>( 4 );
					bucket.Add( i );
				}
			}

			Min = min;
			Max = max;
		}

		public bool Overlaps( Vector3 p, float radius ) =>
			_count > 0
			&& p.X >= Min.X - radius && p.X <= Max.X + radius
			&& p.Y >= Min.Y - radius && p.Y <= Max.Y + radius
			&& p.Z >= Min.Z - radius && p.Z <= Max.Z + radius;

		public void Collect( Vector3 p, float radius, Scratch scratch )
		{
			for ( var i = 0; i < _overflow.Count; i++ )
			{
				var idx = _overflow[i];
				if ( scratch.TryMark( idx, _count ) )
					scratch.Candidates.Add( idx );
			}

			var c0 = Cell( p - new Vector3( radius ) );
			var c1 = Cell( p + new Vector3( radius ) );
			for ( var x = c0.X; x <= c1.X; x++ )
			for ( var y = c0.Y; y <= c1.Y; y++ )
			for ( var z = c0.Z; z <= c1.Z; z++ )
			{
				if ( !_cells.TryGetValue( (x, y, z), out var bucket ) )
					continue;
				for ( var i = 0; i < bucket.Count; i++ )
				{
					var idx = bucket[i];
					if ( scratch.TryMark( idx, _count ) )
						scratch.Candidates.Add( idx );
				}
			}
		}

		static (int X, int Y, int Z) Cell( Vector3 p ) => (
			(int)MathF.Floor( p.X / GridCellSize ),
			(int)MathF.Floor( p.Y / GridCellSize ),
			(int)MathF.Floor( p.Z / GridCellSize ) );
	}
}
