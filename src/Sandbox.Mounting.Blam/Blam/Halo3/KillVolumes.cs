using System;
using System.Collections.Generic;

namespace Blam.Halo3;

// Inside the namespace so these win over s&box's global vector types when this compiles into the mount.
using Vector3 = System.Numerics.Vector3;
using Vector4 = System.Numerics.Vector4;

/// <summary>
/// A triangle from a Halo 3 structure design (<c>sddt</c>) soft-kill ceiling (<c>Type == 1</c>).
/// </summary>
public sealed record SoftKillTriangle( string Name, Vector3 Normal, float Distance, Vector3 Center, float Radius, Vector3 V0, Vector3 V1, Vector3 V2 );

/// <summary>
/// Engine-free solver that extracts the convex polyhedron vertices and axis-aligned bounding box
/// enclosed by a set of half-space planes <c>n · p &lt;= d</c> (used for Halo 3 <c>sddt</c> water volumes).
/// </summary>
public static class ConvexPlaneBounds
{
	const float DetEpsilon = 1e-5f;
	const float MaxCoord = 1_000_000f;

	/// <summary>
	/// Intersects all non-degenerate plane triples and returns the points that lie inside every half-space
	/// (<c>plane.X * p.X + plane.Y * p.Y + plane.Z * p.Z - plane.W &lt;= epsilon</c>).
	/// </summary>
	public static List<Vector3> ComputeVertices( IReadOnlyList<Vector4> planes, float epsilon = 1e-3f )
	{
		var vertices = new List<Vector3>();
		if ( planes is null || planes.Count < 4 )
			return vertices;

		var n = planes.Count;
		for ( var i = 0; i < n - 2; i++ )
		{
			var n0 = new Vector3( planes[i].X, planes[i].Y, planes[i].Z );
			var d0 = planes[i].W;
			for ( var j = i + 1; j < n - 1; j++ )
			{
				var n1 = new Vector3( planes[j].X, planes[j].Y, planes[j].Z );
				var d1 = planes[j].W;
				var c01 = Vector3.Cross( n0, n1 );
				if ( c01.LengthSquared() < DetEpsilon * DetEpsilon )
					continue;

				for ( var k = j + 1; k < n; k++ )
				{
					var n2 = new Vector3( planes[k].X, planes[k].Y, planes[k].Z );
					var det = Vector3.Dot( n2, c01 );
					if ( MathF.Abs( det ) < DetEpsilon )
						continue;

					var d2 = planes[k].W;
					var c12 = Vector3.Cross( n1, n2 );
					var c20 = Vector3.Cross( n2, n0 );
					var p = (d0 * c12 + d1 * c20 + d2 * c01) / det;

					if ( !float.IsFinite( p.X ) || !float.IsFinite( p.Y ) || !float.IsFinite( p.Z )
						|| MathF.Abs( p.X ) > MaxCoord || MathF.Abs( p.Y ) > MaxCoord || MathF.Abs( p.Z ) > MaxCoord )
						continue;

					var inside = true;
					for ( var m = 0; m < n; m++ )
					{
						var pm = planes[m];
						if ( pm.X * p.X + pm.Y * p.Y + pm.Z * p.Z - pm.W > epsilon )
						{
							inside = false;
							break;
						}
					}

					if ( inside )
						vertices.Add( p );
				}
			}
		}

		return vertices;
	}

	/// <summary>
	/// Computes the tight axis-aligned bounding box of a convex half-space volume, in world units.
	/// </summary>
	public static bool TryComputeBounds( IReadOnlyList<Vector4> planes, out Vector3 min, out Vector3 max, float epsilon = 1e-3f )
	{
		min = new Vector3( float.PositiveInfinity );
		max = new Vector3( float.NegativeInfinity );

		var vertices = ComputeVertices( planes, epsilon );
		if ( vertices.Count < 4 )
			return false;

		for ( var i = 0; i < vertices.Count; i++ )
		{
			min = Vector3.Min( min, vertices[i] );
			max = Vector3.Max( max, vertices[i] );
		}

		var size = max - min;
		return size.X > 0.01f && size.Y > 0.01f && size.Z > 0.01f;
	}
}

/// <summary>
/// Engine-free reader for Halo 3 scenario kill trigger volumes (<c>scnr +0x484</c> indexing <c>scnr +0x258</c>),
/// safe zone triggers (<c>scnr +0x490</c>), <c>sddt</c> soft-kill ceilings (<c>sddt +0x10, Type == 1</c>),
/// and fallback BSP cluster minimum-Z abyss threshold.
/// </summary>
public sealed class KillVolumes
{
	public const float AbyssMarginWu = 15f;
	const int TriggerVolumesBlock = 0x258;
	const int TriggerVolumeSize = 0x44;
	const int KillTriggersBlock = 0x484;
	const int SafeZoneTriggersBlock = 0x490;
	const int StructureBspsBlock = 0x18;
	const int StructureBspSize = 0x6C;
	const int SoftCeilingsBlock = 0x10;
	const int SoftCeilingSize = 0x14;
	const int SoftCeilingTrianglesBlock = 0x8;
	const int SoftCeilingTriangleSize = 0x44;
	const int SoftKillType = 1;
	const int ClustersBlock = 0xC4;
	const int ClusterSize = 0x118;
	const float MaxFiniteCoord = 1_000_000f;

	public IReadOnlyList<KillVolumeBox> Volumes { get; }
	public IReadOnlyList<KillVolumeBox> SafeZones { get; }
	public IReadOnlyList<SoftKillTriangle> SoftKillTriangles { get; }
	public float? AbyssZ { get; }

	public KillVolumes(
		IReadOnlyList<KillVolumeBox> volumes,
		IReadOnlyList<KillVolumeBox> safeZones,
		IReadOnlyList<SoftKillTriangle> softKillTriangles,
		float? abyssZ )
	{
		Volumes = volumes ?? [];
		SafeZones = safeZones ?? [];
		SoftKillTriangles = softKillTriangles ?? [];
		AbyssZ = abyssZ;
	}

	public bool ContainsVolume( Vector3 pointWu )
	{
		for ( var i = 0; i < Volumes.Count; i++ )
		{
			if ( Volumes[i].Contains( pointWu ) )
				return true;
		}
		return false;
	}

	public bool IsFatal( Vector3 pointWu ) =>
		ContainsVolume( pointWu ) || (AbyssZ is { } z && pointWu.Z < z);

	public static KillVolumes Read( CacheFile cache )
	{
		var scenario = cache?.Scenario?.Data ?? default;
		if ( scenario.IsNull )
			return new KillVolumes( [], [], [], null );

		var allVolumes = new List<(KillVolumeBox Box, int KillIndex)>();
		foreach ( var e in scenario.Block( TriggerVolumesBlock, TriggerVolumeSize ) )
		{
			var name = e.StringId( 0x00 ) ?? "";
			var box = KillVolumeBox.Create(
				name,
				e.Vec3( 0x0C ),
				e.Vec3( 0x18 ),
				e.Vec3( 0x24 ),
				e.Vec3( 0x30 ) );
			var killIndex = e.I16( 0x40 );
			allVolumes.Add( (box, killIndex) );
		}

		var addedKill = new HashSet<int>();
		var volumes = new List<KillVolumeBox>();
		foreach ( var e in scenario.Block( KillTriggersBlock, 2 ) )
		{
			var index = (int)e.I16( 0 );
			if ( index >= 0 && index < allVolumes.Count && addedKill.Add( index ) && allVolumes[index].Box.IsValid )
				volumes.Add( allVolumes[index].Box );
		}
		for ( var i = 0; i < allVolumes.Count; i++ )
		{
			if ( allVolumes[i].KillIndex >= 0 && addedKill.Add( i ) && allVolumes[i].Box.IsValid )
				volumes.Add( allVolumes[i].Box );
		}

		var addedSafe = new HashSet<int>();
		var safeZones = new List<KillVolumeBox>();
		foreach ( var e in scenario.Block( SafeZoneTriggersBlock, 2 ) )
		{
			var index = (int)e.I16( 0 );
			if ( index >= 0 && index < allVolumes.Count && addedSafe.Add( index ) && allVolumes[index].Box.IsValid )
				safeZones.Add( allVolumes[index].Box );
		}

		var softKills = new List<SoftKillTriangle>();
		var minClusterZ = float.PositiveInfinity;
		var minWorldZ = float.PositiveInfinity;

		foreach ( var bspEntry in scenario.Block( StructureBspsBlock, StructureBspSize ) )
		{
			var sbsp = bspEntry.Reference( 0x00 );
			if ( sbsp is not null && !sbsp.Data.IsNull )
			{
				var d = sbsp.Data;
				var wzMin = d.F32( 0x50 );
				var wzMax = d.F32( 0x54 );
				if ( float.IsFinite( wzMin ) && float.IsFinite( wzMax ) && MathF.Abs( wzMin ) < MaxFiniteCoord && wzMin <= wzMax )
					minWorldZ = MathF.Min( minWorldZ, wzMin );

				foreach ( var cluster in d.Block( ClustersBlock, ClusterSize ) )
				{
					var zMin = cluster.F32( 0x10 );
					var zMax = cluster.F32( 0x14 );
					if ( float.IsFinite( zMin ) && float.IsFinite( zMax ) && MathF.Abs( zMin ) < MaxFiniteCoord && zMin <= zMax )
						minClusterZ = MathF.Min( minClusterZ, zMin );
				}
			}

			var design = bspEntry.Reference( 0x10 );
			if ( design is null || design.Data.IsNull )
				continue;

			foreach ( var sc in design.Data.Block( SoftCeilingsBlock, SoftCeilingSize ) )
			{
				if ( sc.I16( 0x04 ) != SoftKillType )
					continue;

				var name = sc.StringId( 0x00 ) ?? "";
				foreach ( var tri in sc.Block( SoftCeilingTrianglesBlock, SoftCeilingTriangleSize ) )
				{
					softKills.Add( new SoftKillTriangle(
						name,
						tri.Vec3( 0x00 ),
						tri.F32( 0x0C ),
						tri.Vec3( 0x10 ),
						tri.F32( 0x1C ),
						tri.Vec3( 0x20 ),
						tri.Vec3( 0x2C ),
						tri.Vec3( 0x38 ) ) );
				}
			}
		}

		var baseZ = float.IsFinite( minClusterZ ) ? minClusterZ : minWorldZ;
		float? abyssZ = float.IsFinite( baseZ ) ? baseZ - AbyssMarginWu : null;
		return new KillVolumes( volumes, safeZones, softKills, abyssZ );
	}
}
