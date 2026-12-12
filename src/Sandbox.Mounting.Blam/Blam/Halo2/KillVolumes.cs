using System;
using System.Collections.Generic;
using Blam.Halo2.Tags;

namespace Blam.Halo2;

// Inside the namespace so it wins over s&box's global Vector3 when this compiles into the mount.
using Vector3 = System.Numerics.Vector3;

/// <summary>
/// Engine-free reader for Halo 2 scenario kill trigger volumes (<c>scnr +0x230</c> indexing <c>scnr +0x108</c>)
/// and fallback BSP cluster minimum-Z abyss threshold.
/// </summary>
public sealed class KillVolumes
{
	public const float AbyssMarginWu = 15f;
	const uint TriggerVolumesBlock = 0x108;
	const int TriggerVolumeSize = 0x44;
	const uint KillTriggersBlock = 0x230;
	const int KillTriggerSize = 0x2;
	const uint ClustersBlock = 0x9C;
	const int ClusterSize = 0xB0;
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

		var scenarioTag = cache.Scenario;
		var owner = scenarioTag.Cache;
		var data = owner.TagData;
		var a = scenarioTag.Address;

		var allVolumes = new List<(KillVolumeBox Box, int KillIndex)>();
		foreach ( var e in data.Elements( a + TriggerVolumesBlock, TriggerVolumeSize ) )
		{
			var name = owner.GetString( data.U32( e ) ) ?? "";
			var box = KillVolumeBox.Create(
				name,
				data.Vec3( e + 0x0C ),
				data.Vec3( e + 0x18 ),
				data.Vec3( e + 0x24 ),
				data.Vec3( e + 0x30 ) );
			var killIndex = data.I16( e + 0x40 );
			allVolumes.Add( (box, killIndex) );
		}

		var added = new HashSet<int>();
		var volumes = new List<KillVolumeBox>();

		foreach ( var e in data.Elements( a + KillTriggersBlock, KillTriggerSize ) )
		{
			var index = (int)data.I16( e );
			if ( index >= 0 && index < allVolumes.Count && added.Add( index ) && allVolumes[index].Box.IsValid )
				volumes.Add( allVolumes[index].Box );
		}

		for ( var i = 0; i < allVolumes.Count; i++ )
		{
			if ( allVolumes[i].KillIndex >= 0 && added.Add( i ) && allVolumes[i].Box.IsValid )
				volumes.Add( allVolumes[i].Box );
		}

		// Compute fallback abyss threshold from the lowest finite BSP cluster Z.
		var minZ = float.PositiveInfinity;
		var scenario = new ScenarioTag( scenarioTag );
		foreach ( var bspRef in scenario.StructureBsps )
		{
			if ( bspRef.Bsp is null || bspRef.Bsp.Address == 0 )
				continue;

			var bspData = bspRef.Bsp.Cache.TagData;
			foreach ( var cluster in bspData.Elements( bspRef.Bsp.Address + ClustersBlock, ClusterSize ) )
			{
				var zMin = bspData.F32( cluster + 0x64 );
				var zMax = bspData.F32( cluster + 0x68 );
				if ( float.IsFinite( zMin ) && float.IsFinite( zMax ) && MathF.Abs( zMin ) < MaxFiniteCoord && zMin <= zMax )
					minZ = MathF.Min( minZ, zMin );
			}
		}

		float? abyssZ = float.IsFinite( minZ ) ? minZ - AbyssMarginWu : null;
		return new KillVolumes( volumes, abyssZ );
	}
}
