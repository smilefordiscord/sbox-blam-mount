using System;
using System.Collections.Generic;
using Blam.Halo1.Tags;
using Blam.IO;

namespace Blam
{
	// Inside the namespace so it wins over s&box's global Vector3 when this compiles into the mount.
	using Vector3 = System.Numerics.Vector3;

	/// <summary>
	/// An oriented Halo scenario trigger volume box in world units: corner at <see cref="Position"/>,
	/// extending along orthonormal <see cref="Forward"/>, <see cref="Left"/> and <see cref="Up"/> by <see cref="Extents"/>.
	/// </summary>
	public sealed record KillVolumeBox( string Name, Vector3 Forward, Vector3 Left, Vector3 Up, Vector3 Position, Vector3 Extents )
	{
		internal const int BoundaryShapeSphere = 1;
		internal const int BoundaryShapeCylinder = 2;
		internal const int BoundaryShapeBox = 3;

		public SectorVolume Sector { get; init; }
		public bool IsSector => Sector is not null;
		public bool IsSoftKill { get; init; }

		internal int BoundaryShapeKind { get; init; }
		internal Vector3 BoundaryCenter { get; init; }
		internal float BoundaryRadius { get; init; }
		internal float BoundaryNegativeHeight { get; init; }
		internal float BoundaryPositiveHeight { get; init; }

		public bool IsValid =>
			Sector is not null
				? Sector.IsValid
				: float.IsFinite( Position.X ) && float.IsFinite( Position.Y ) && float.IsFinite( Position.Z )
					&& float.IsFinite( Extents.X ) && float.IsFinite( Extents.Y ) && float.IsFinite( Extents.Z )
					&& MathF.Abs( Extents.X ) > 1e-4f && MathF.Abs( Extents.Y ) > 1e-4f && MathF.Abs( Extents.Z ) > 1e-4f;

		public static KillVolumeBox FromSector( SectorVolume sector ) =>
			new( sector.Name, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, sector.Min, sector.Max - sector.Min ) { Sector = sector };

		// Builds a kill or safe volume from a multiplayer boundary shape (1 sphere, 2 cylinder, 3 box) in world units.
		internal static KillVolumeBox FromBoundary(
			string name,
			int shape,
			Vector3 position,
			Vector3 forward,
			Vector3 up,
			System.Numerics.Vector4 boundary,
			float scale = 1f,
			bool fixedOrientation = false,
			bool softKill = false )
		{
			if ( !float.IsFinite( position.X ) || !float.IsFinite( position.Y ) || !float.IsFinite( position.Z ) )
				return null;

			var s = scale > 0f && float.IsFinite( scale ) ? scale : 1f;
			var (f, l, u) = fixedOrientation ? (Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ) : OrthonormalBasis( forward, up );

			switch ( shape )
			{
				case BoundaryShapeSphere:
				{
					var radius = boundary.X * s;
					if ( !float.IsFinite( radius ) || radius <= 1e-4f )
						return null;
					var half = new Vector3( radius );
					return new KillVolumeBox( name ?? "", Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, position - half, half * 2f )
					{
						IsSoftKill = softKill,
						BoundaryShapeKind = BoundaryShapeSphere,
						BoundaryCenter = position,
						BoundaryRadius = radius,
					};
				}
				case BoundaryShapeCylinder:
				{
					var radius = boundary.X * s;
					var posH = boundary.Z * s;
					var negH = MathF.Abs( boundary.W ) * s;
					var height = posH + negH;
					if ( !float.IsFinite( radius ) || !float.IsFinite( posH ) || !float.IsFinite( negH ) || radius <= 1e-4f || height <= 1e-4f )
						return null;
					var corner = position - f * radius - l * radius - u * negH;
					return new KillVolumeBox( name ?? "", f, l, u, corner, new Vector3( radius * 2f, radius * 2f, height ) )
					{
						IsSoftKill = softKill,
						BoundaryShapeKind = BoundaryShapeCylinder,
						BoundaryCenter = position,
						BoundaryRadius = radius,
						BoundaryNegativeHeight = negH,
						BoundaryPositiveHeight = posH,
					};
				}
				case BoundaryShapeBox:
				{
					var width = boundary.X * s;
					var length = boundary.Y * s;
					var posH = boundary.Z * s;
					var negH = MathF.Abs( boundary.W ) * s;
					var height = posH + negH;
					if ( !float.IsFinite( width ) || !float.IsFinite( length ) || !float.IsFinite( posH ) || !float.IsFinite( negH )
						|| width <= 1e-4f || length <= 1e-4f || height <= 1e-4f )
						return null;
					var corner = position - f * (width * 0.5f) - l * (length * 0.5f) - u * negH;
					return new KillVolumeBox( name ?? "", f, l, u, corner, new Vector3( width, length, height ) )
					{
						IsSoftKill = softKill,
					};
				}
				default:
					return null;
			}
		}

		static (Vector3 Forward, Vector3 Left, Vector3 Up) OrthonormalBasis( Vector3 forward, Vector3 up )
		{
			var f = forward.LengthSquared() > 1e-6f ? Vector3.Normalize( forward ) : Vector3.UnitX;
			var u = up.LengthSquared() > 1e-6f ? Vector3.Normalize( up ) : Vector3.UnitZ;
			var l = Vector3.Cross( u, f );
			if ( l.LengthSquared() < 1e-6f )
			{
				u = MathF.Abs( f.Z ) < 0.9f ? Vector3.UnitZ : Vector3.UnitY;
				l = Vector3.Normalize( Vector3.Cross( u, f ) );
				u = Vector3.Normalize( Vector3.Cross( f, l ) );
			}
			else
			{
				l = Vector3.Normalize( l );
				u = Vector3.Normalize( Vector3.Cross( f, l ) );
			}
			return (f, l, u);
		}

		public static KillVolumeBox Create( string name, Vector3 forward, Vector3 up, Vector3 position, Vector3 extents )
		{
			var (f, l, u) = OrthonormalBasis( forward, up );
			return new KillVolumeBox( name ?? "", f, l, u, position, extents );
		}

		// Returns true if point (world units) lies inside the trigger or boundary volume.
		public bool Contains( Vector3 point )
		{
			if ( Sector is not null )
				return Sector.Contains( point );
			if ( !IsValid )
				return false;

			if ( BoundaryShapeKind == BoundaryShapeSphere )
				return Vector3.DistanceSquared( point, BoundaryCenter ) <= BoundaryRadius * BoundaryRadius;

			if ( BoundaryShapeKind == BoundaryShapeCylinder )
			{
				var rel = point - BoundaryCenter;
				var z = Vector3.Dot( rel, Up );
				if ( z < -BoundaryNegativeHeight || z > BoundaryPositiveHeight )
					return false;
				var x = Vector3.Dot( rel, Forward );
				var y = Vector3.Dot( rel, Left );
				return x * x + y * y <= BoundaryRadius * BoundaryRadius;
			}

			var offset = point - Position;
			var f = Vector3.Dot( offset, Forward );
			var l = Vector3.Dot( offset, Left );
			var u = Vector3.Dot( offset, Up );

			var minX = MathF.Min( 0f, Extents.X );
			var maxX = MathF.Max( 0f, Extents.X );
			var minY = MathF.Min( 0f, Extents.Y );
			var maxY = MathF.Max( 0f, Extents.Y );
			var minZ = MathF.Min( 0f, Extents.Z );
			var maxZ = MathF.Max( 0f, Extents.Z );

			return f >= minX && f <= maxX && l >= minY && l <= maxY && u >= minZ && u <= maxZ;
		}
	}

	/// <summary>
	/// Engine-free helpers for Halo climbable surface naming and tag matching.
	/// </summary>
	public static class ClimbableSurfaces
	{
		public const string Tag = "climbable";

		public static string ClimbableResourceName( string prefix, string material ) =>
			string.IsNullOrEmpty( material ) ? $"{prefix}_none_climbable" : $"{prefix}_{material}_climbable";

		public static bool IsClimbableSurface( string resourceName, string tags )
		{
			if ( !string.IsNullOrEmpty( tags ) )
			{
				var span = tags.AsSpan();
				var start = 0;
				while ( start < span.Length )
				{
					while ( start < span.Length && span[start] == ' ' )
						start++;
					var end = start;
					while ( end < span.Length && span[end] != ' ' )
						end++;
					if ( end > start && span[start..end].Equals( Tag.AsSpan(), StringComparison.OrdinalIgnoreCase ) )
						return true;
					start = end;
				}
			}

			return !string.IsNullOrEmpty( resourceName )
				&& resourceName.EndsWith( "_climbable", StringComparison.OrdinalIgnoreCase );
		}
	}
}

namespace Blam.Halo1
{
	using Vector3 = System.Numerics.Vector3;

	/// <summary>
	/// Engine-free reader for Halo CE scenario kill trigger volumes and fallback BSP fall-death Z threshold.
	/// </summary>
	public sealed class KillVolumes
	{
		public const float AbyssMarginWu = 15f;
		const uint SbspSignature = 0x73627370;
		const float MaxFiniteCoord = 1_000_000f;

		public IReadOnlyList<KillVolumeBox> Volumes { get; }
		public float? AbyssZ { get; }

		public KillVolumes( IReadOnlyList<KillVolumeBox> volumes, float? abyssZ )
		{
			Volumes = volumes ?? [];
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
			if ( cache?.Scenario is null )
				return new KillVolumes( [], null );

			var d = cache.TagData;
			var a = cache.Scenario.Address;
			var volumes = new List<KillVolumeBox>();

			// Halo CE has no dedicated kill_trigger_volumes block; kill zones are named trigger volumes (scnr +0x360, 0x60 each).
			foreach ( var e in d.Block( a + 0x360, 0x60 ) )
			{
				var name = d.CString( e + 0x4, 32 );
				if ( !IsKillVolumeName( name ) )
					continue;

				var box = KillVolumeBox.Create(
					name,
					d.Vec3( e + 0x30 ),
					d.Vec3( e + 0x3C ),
					d.Vec3( e + 0x48 ),
					d.Vec3( e + 0x54 ) );
				if ( box.IsValid )
					volumes.Add( box );
			}

			// Compute fallback fall-death threshold from the lowest finite BSP world-bounds Z.
			var minZ = float.PositiveInfinity;
			var scenario = new ScenarioTag( cache, cache.Scenario );
			foreach ( var bspRef in scenario.StructureBsps )
			{
				try
				{
					var region = new MemoryRegion( cache.Read( bspRef.FileOffset, bspRef.Size ), bspRef.Address );
					if ( region.U32( bspRef.Address + 0x14 ) != SbspSignature )
						continue;

					var tag = region.U32( bspRef.Address );
					var zMin = region.F32( tag + 0xD8 );
					var zMax = region.F32( tag + 0xDC );
					if ( float.IsFinite( zMin ) && float.IsFinite( zMax ) && MathF.Abs( zMin ) < MaxFiniteCoord && zMin <= zMax )
						minZ = MathF.Min( minZ, zMin );
				}
				catch
				{
					// Skip unreadable BSP header.
				}
			}

			float? abyssZ = float.IsFinite( minZ ) ? minZ - AbyssMarginWu : null;
			return new KillVolumes( volumes, abyssZ );
		}

		public static bool IsKillVolumeName( string name )
		{
			if ( string.IsNullOrWhiteSpace( name ) )
				return false;

			return name.StartsWith( "kill", StringComparison.OrdinalIgnoreCase )
				|| name.Contains( "kill_volume", StringComparison.OrdinalIgnoreCase )
				|| name.Contains( "kill_zone", StringComparison.OrdinalIgnoreCase )
				|| name.Contains( "kill_trigger", StringComparison.OrdinalIgnoreCase )
				|| name.Contains( "death_zone", StringComparison.OrdinalIgnoreCase )
				|| name.Contains( "death_pit", StringComparison.OrdinalIgnoreCase )
				|| name.Contains( "bottomless", StringComparison.OrdinalIgnoreCase );
		}
	}
}
