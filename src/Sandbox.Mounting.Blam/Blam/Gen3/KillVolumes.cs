using System;
using System.Collections.Generic;
using System.Linq;

namespace Blam.Gen3;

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

// Classification of a world point against scenario kill triggers, safe zones and the abyss floor.
public enum KillHazard
{
	None = 0,
	SoftKill = 1,
	InstantKill = 2,
}

// Per-player Reach soft-kill countdown timer: 10 s out-of-bounds countdown, 5 s safe-area pause before 1x recharge back to 10 s.
public struct SoftKillTimer
{
	public const float CountdownSeconds = 10f;
	public const float GraceSeconds = 5f;

	public float Remaining { get; private set; }
	public float GraceRemaining { get; private set; }
	public bool IsOutOfBounds { get; private set; }
	public bool Expired => Remaining <= 0f;
	public bool IsFull => !IsOutOfBounds && GraceRemaining <= 0f && Remaining >= CountdownSeconds;
	public int DisplaySeconds => DisplaySecondsFor( Remaining );
	public float EffectStrength => IsOutOfBounds ? Math.Clamp( 1f - Remaining / CountdownSeconds, 0f, 1f ) : 0f;

	public static SoftKillTimer Create() => new() { Remaining = CountdownSeconds };

	// Matches Reach's ceiling-to-integer-seconds CHUD readout (10 down to 1, then 0 on expiry).
	public static int DisplaySecondsFor( float remaining ) =>
		remaining <= 0f ? 0 : Math.Clamp( (int)MathF.Ceiling( remaining ), 0, (int)CountdownSeconds );

	// Advances the timer by dt seconds and returns true when the countdown expires.
	public bool Step( bool outOfBounds, float dt )
	{
		if ( dt <= 0f )
		{
			IsOutOfBounds = outOfBounds;
			return outOfBounds && Expired;
		}

		if ( outOfBounds )
		{
			IsOutOfBounds = true;
			GraceRemaining = GraceSeconds;
			Remaining = MathF.Max( 0f, Remaining - dt );
			return Remaining <= 0f;
		}

		IsOutOfBounds = false;
		if ( GraceRemaining > 0f )
		{
			var pause = MathF.Min( GraceRemaining, dt );
			GraceRemaining -= pause;
			dt -= pause;
		}
		if ( dt > 0f && Remaining < CountdownSeconds )
			Remaining = MathF.Min( CountdownSeconds, Remaining + dt );
		return false;
	}

	public void Reset()
	{
		Remaining = CountdownSeconds;
		GraceRemaining = 0f;
		IsOutOfBounds = false;
	}
}

/// <summary>
/// Engine-free reader for Gen3 scenario kill trigger volumes (scenario kill triggers indexing its trigger volumes),
/// safe zone triggers, <c>sddt</c> soft-kill ceilings (<c>sddt +0x10, Type == 1</c>),
/// and fallback BSP cluster minimum-Z abyss threshold.
/// </summary>
// Campaign Volumes leave out the kill volumes a script turns off (ScriptDisabled), since the mount runs no campaign scripts.
public sealed class KillVolumes
{
	public const float AbyssMarginWu = 15f;
	const int SoftCeilingSize = 0x14;
	const int SoftCeilingTrianglesBlock = 0x8;
	const int SoftCeilingTriangleSize = 0x44;
	const int SoftKillType = 1;
	const float MaxFiniteCoord = 1_000_000f;

	public IReadOnlyList<KillVolumeBox> Volumes { get; }
	public IReadOnlyList<KillVolumeBox> ScriptDisabled { get; }
	public IReadOnlyList<KillVolumeBox> SafeZones { get; }
	public IReadOnlyList<SoftKillTriangle> SoftKillTriangles { get; }
	public float? AbyssZ { get; }

	public KillVolumes(
		IReadOnlyList<KillVolumeBox> volumes,
		IReadOnlyList<KillVolumeBox> safeZones,
		IReadOnlyList<SoftKillTriangle> softKillTriangles,
		float? abyssZ,
		IReadOnlyList<KillVolumeBox> scriptDisabled = null )
	{
		Volumes = volumes ?? [];
		ScriptDisabled = scriptDisabled ?? [];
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

	// Evaluates hard kill, soft kill and safe-zone rules for one point (world units).
	public KillHazard Evaluate( Vector3 pointWu, bool checkSafeZones = true ) =>
		Evaluate( pointWu, pointWu, checkSafeZones );

	// Evaluates hard kill, soft kill and safe-zone rules across two sample points (e.g. feet and chest).
	public KillHazard Evaluate( Vector3 pointWuA, Vector3 pointWuB, bool checkSafeZones = true )
	{
		if ( AbyssZ is { } z && (pointWuA.Z < z || pointWuB.Z < z) )
			return KillHazard.InstantKill;

		var inSoftKill = false;
		for ( var i = 0; i < Volumes.Count; i++ )
		{
			var v = Volumes[i];
			if ( !v.Contains( pointWuA ) && !v.Contains( pointWuB ) )
				continue;
			if ( !v.IsSoftKill )
				return KillHazard.InstantKill;
			inSoftKill = true;
		}

		if ( checkSafeZones && SafeZones.Count > 0 )
		{
			var inAnySafe = false;
			var hasHardSafe = false;
			var hasSoftSafe = false;
			for ( var i = 0; i < SafeZones.Count; i++ )
			{
				var s = SafeZones[i];
				if ( s.IsSoftKill )
					hasSoftSafe = true;
				else
					hasHardSafe = true;
				if ( !inAnySafe && (s.Contains( pointWuA ) || s.Contains( pointWuB )) )
					inAnySafe = true;
			}

			if ( !inAnySafe )
			{
				if ( hasHardSafe )
					return KillHazard.InstantKill;
				if ( hasSoftSafe )
					inSoftKill = true;
			}
		}

		return inSoftKill ? KillHazard.SoftKill : KillHazard.None;
	}

	// Returns true when any kill trigger or enforced safe zone can trigger a soft-kill countdown.
	public bool HasSoftKillRules( bool checkSafeZones = true )
	{
		for ( var i = 0; i < Volumes.Count; i++ )
		{
			if ( Volumes[i].IsSoftKill )
				return true;
		}
		if ( checkSafeZones )
		{
			for ( var i = 0; i < SafeZones.Count; i++ )
			{
				if ( SafeZones[i].IsSoftKill )
					return true;
			}
		}
		return false;
	}

	public static KillVolumes Read( CacheFile cache )
	{
		var scenario = cache?.Scenario?.Data ?? default;
		if ( scenario.IsNull )
			return new KillVolumes( [], [], [], null );

		var at = cache.Game.Offsets.Scenario;
		var allVolumes = new List<(KillVolumeBox Box, int KillIndex)>();
		foreach ( var e in scenario.Block( at.TriggerVolumes, at.TriggerVolumeSize ) )
		{
			var name = e.StringId( 0x00 ) ?? "";
			KillVolumeBox box;
			if ( at.TriggerVolumeHasType && e.U16( 0x0C ) == 1 )
				box = KillVolumeBox.FromSector( SectorVolume.Read( e, name, at.TriggerVolumePrismSize ) );
			else
				box = KillVolumeBox.Create(
					name,
					e.Vec3( at.TriggerVolumeBox ),
					e.Vec3( at.TriggerVolumeBox + 0xC ),
					e.Vec3( at.TriggerVolumeBox + 0x18 ),
					e.Vec3( at.TriggerVolumeBox + 0x24 ) );
			var killIndex = e.I16( at.TriggerVolumeKillIndex );
			allVolumes.Add( (box, killIndex) );
		}

		// 120_halo's scripts turn its Warthog run volumes off at the start and back on behind the player during the run.
		var scriptDisabled = cache.Type == CacheType.Campaign ? ScriptDisabledVolumes( cache, allVolumes.Select( v => v.Box.Name ).ToList() ) : null;
		var addedKill = new HashSet<int>();
		var volumes = new List<KillVolumeBox>();
		var disabled = new List<KillVolumeBox>();
		void AddKill( int index, bool softKill = false )
		{
			if ( !addedKill.Add( index ) || !allVolumes[index].Box.IsValid )
				return;
			var box = softKill ? allVolumes[index].Box with { IsSoftKill = true } : allVolumes[index].Box;
			(scriptDisabled?.Contains( index ) == true ? disabled : volumes).Add( box );
		}
		foreach ( var e in scenario.Block( at.KillTriggers, at.KillTriggerSize ) )
		{
			var index = (int)e.I16( 0 );
			if ( index >= 0 && index < allVolumes.Count )
				AddKill( index, at.KillTriggerSize >= 4 && (e.U8( 2 ) & 1) != 0 );
		}
		for ( var i = 0; i < allVolumes.Count; i++ )
		{
			if ( allVolumes[i].KillIndex >= 0 )
				AddKill( i );
		}

		var addedSafe = new HashSet<int>();
		var safeZones = new List<KillVolumeBox>();
		foreach ( var e in scenario.Block( at.SafeZoneTriggers, at.SafeZoneTriggerSize ) )
		{
			var index = (int)e.I16( 0 );
			if ( index >= 0 && index < allVolumes.Count && addedSafe.Add( index ) && allVolumes[index].Box.IsValid )
			{
				var box = allVolumes[index].Box;
				if ( at.SafeZoneTriggerSize >= 4 && (e.U8( 2 ) & 1) != 0 )
					box = box with { IsSoftKill = true };
				safeZones.Add( box );
			}
		}

		var softKills = new List<SoftKillTriangle>();
		var minClusterZ = float.PositiveInfinity;
		var minWorldZ = float.PositiveInfinity;
		var bspAt = cache.Game.Offsets.StructureBsp;

		void ReadSoftCeilings( TagEntry design )
		{
			if ( design is null || design.Data.IsNull )
				return;
			foreach ( var sc in design.Data.Block( at.SoftCeilings, SoftCeilingSize ) )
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

		foreach ( var bspEntry in scenario.Block( at.StructureBsps, at.StructureBspSize ) )
		{
			var sbsp = bspEntry.Reference( 0x00 );
			if ( sbsp is not null && !sbsp.Data.IsNull )
			{
				var d = sbsp.Data;
				var wzMin = d.F32( bspAt.WorldBounds + 0x10 );
				var wzMax = d.F32( bspAt.WorldBounds + 0x14 );
				if ( float.IsFinite( wzMin ) && float.IsFinite( wzMax ) && MathF.Abs( wzMin ) < MaxFiniteCoord && wzMin <= wzMax )
					minWorldZ = MathF.Min( minWorldZ, wzMin );

				foreach ( var cluster in d.Block( bspAt.Clusters, bspAt.ClusterSize ) )
				{
					var zMin = cluster.F32( 0x10 );
					var zMax = cluster.F32( 0x14 );
					if ( float.IsFinite( zMin ) && float.IsFinite( zMax ) && MathF.Abs( zMin ) < MaxFiniteCoord && zMin <= zMax )
						minClusterZ = MathF.Min( minClusterZ, zMin );
				}
			}

			if ( at.StructureDesigns < 0 && at.StructureBspDesign >= 0 )
				ReadSoftCeilings( bspEntry.Reference( at.StructureBspDesign ) );
		}

		if ( at.StructureDesigns >= 0 )
		{
			foreach ( var designEntry in scenario.Block( at.StructureDesigns, at.StructureDesignSize ) )
				ReadSoftCeilings( designEntry.Reference( 0 ) );
		}

		var baseZ = float.IsFinite( minClusterZ ) ? minClusterZ : minWorldZ;
		float? abyssZ = float.IsFinite( baseZ ) ? baseZ - AbyssMarginWu : null;
		ReadBoundaryObjects( cache, volumes, safeZones );
		return new KillVolumes( volumes, safeZones, softKills, abyssZ, disabled );
	}

	// Adds default-placed Forge kill, soft-kill and safe boundary objects (Reach objects/multi/boundaries/*).
	static void ReadBoundaryObjects( CacheFile cache, List<KillVolumeBox> volumes, List<KillVolumeBox> safeZones )
	{
		if ( cache?.Scenario is null )
			return;

		var scenarioTag = new Tags.ScenarioTag( cache.Scenario );
		var bspMask = (ushort)new Tags.ScenarioStructureBsps( cache ).SceneBspMask;
		if ( bspMask == 0 )
			bspMask = Tags.ScenarioPlan.AllBsps( scenarioTag );

		var objects = new Dictionary<TagEntry, Tags.ObjectTag>();
		foreach ( var placement in scenarioTag.Placements )
		{
			if ( !Tags.ScenarioPlan.PlacedAtStart( placement ) || !Tags.ScenarioPlan.InBsps( placement, bspMask ) )
				continue;
			if ( placement.Multiplayer is { } plMp && plMp.HideUnlessMegaloRequired() )
				continue;
			if ( !Tags.ObjectTag.IsObject( placement.Object ) )
				continue;

			if ( !objects.TryGetValue( placement.Object, out var obj ) )
				objects[placement.Object] = obj = new Tags.ObjectTag( placement.Object );
			if ( obj.Multiplayer is not { Type: Tags.MultiplayerObjectType.KillVolume or Tags.MultiplayerObjectType.SafeVolume } objMp )
				continue;

			var hasPlacementShape = placement.Multiplayer is { BoundaryShape: > 0 };
			var shape = hasPlacementShape ? placement.Multiplayer.BoundaryShape : objMp.BoundaryShape;
			var dim = hasPlacementShape ? placement.Multiplayer.Boundary : objMp.Boundary;
			var name = !string.IsNullOrEmpty( placement.Name ) ? placement.Name : placement.Object.Path ?? "";
			var box = KillVolumeBox.FromBoundary(
				name,
				shape,
				placement.Position,
				placement.Forward,
				placement.Up,
				dim,
				placement.Scale,
				objMp.FixedBoundaryOrientation(),
				objMp.BoundaryDoesNotKillImmediately() );
			if ( box is null || !box.IsValid )
				continue;

			if ( objMp.Type == Tags.MultiplayerObjectType.SafeVolume )
				safeZones.Add( box );
			else
				volumes.Add( box );
		}
	}

	// The trigger volumes the scenario's scripts pass to kill_volume_disable; none if the scripts don't decode.
	static HashSet<int> ScriptDisabledVolumes( CacheFile cache, IReadOnlyList<string> volumeNames )
	{
		try
		{
			return Tags.ScenarioScripts.Read( cache.Scenario ).TriggerVolumeArguments( "kill_volume_disable", volumeNames );
		}
		catch ( Exception )
		{
			return null;
		}
	}
}
