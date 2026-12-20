using System.Collections.Generic;
using System.Numerics;

namespace Blam.Halo3.Tags;

// The scenario's potentially visible sets (scnr +0x40 in Halo 3, +0x94 in Reach, 0x2C each, one per BSP combination a zone set loads): the BSPs it covers (+0x0) and per BSP (+0x14, 0x54 in Halo 3, 0x48 in Reach) per cluster (+0x0, 0xC each) a bit vector over each BSP's clusters (+0x0, 0xC each, bits +0x0 as 32-bit words).
public sealed class ZoneSetVisibility
{
	public uint BspMask { get; }

	// Sees[bspSlot][cluster][otherBspSlot] = bits over otherBsp's clusters (null where absent).
	public IReadOnlyList<IReadOnlyList<IReadOnlyList<uint[]>>> Sees { get; }

	readonly bool _denseBsps;

	internal ZoneSetVisibility( uint bspMask, IReadOnlyList<IReadOnlyList<IReadOnlyList<uint[]>>> sees, bool denseBsps )
	{
		BspMask = bspMask;
		Sees = sees;
		_denseBsps = denseBsps;
	}

	ZoneSetVisibility( TagView pvs, int structureSize, bool denseBsps )
	{
		BspMask = pvs.U32( 0 );
		_denseBsps = denseBsps;
		var bsps = new List<IReadOnlyList<IReadOnlyList<uint[]>>>();
		foreach ( var bsp in pvs.Block( 0x14, structureSize ) )
		{
			var clusters = new List<IReadOnlyList<uint[]>>();
			foreach ( var cluster in bsp.Block( 0x0, 0xC ) )
			{
				var perBsp = new List<uint[]>();
				foreach ( var other in cluster.Block( 0x0, 0xC ) )
				{
					var words = other.Block( 0x0, 0x4 );
					var bits = new uint[words.Count];
					for ( var i = 0; i < bits.Length; i++ )
						bits[i] = words[i].U32( 0 );
					perBsp.Add( bits );
				}
				clusters.Add( perBsp );
			}
			bsps.Add( clusters );
		}
		Sees = bsps;
	}

	public static List<ZoneSetVisibility> Read( CacheFile cache )
	{
		var at = cache.Game.Offsets.Scenario;
		var sets = new List<ZoneSetVisibility>();
		foreach ( var pvs in cache.Scenario.Data.Block( at.PotentiallyVisibleSets, 0x2C ) )
			sets.Add( new ZoneSetVisibility( pvs, at.PvsStructureSize, at.PvsDenseBsps ) );
		return sets;
	}

	// Reads only the PVS entry belonging to a specific zone set when its PVS index is valid, else all of them.
	public static List<ZoneSetVisibility> ReadFor( CacheFile cache, ScenarioZoneSet zoneSet )
	{
		var sets = Read( cache );
		if ( zoneSet is not null && zoneSet.PvsIndex() is var index && index >= 0 && index < sets.Count )
			return [sets[index]];
		return sets;
	}

	// Maps a raw scenario BSP index to its packed slot in Sees when PVS packs slots by IncludedBsps bits.
	public int SlotOf( int bsp )
	{
		if ( !_denseBsps )
			return bsp;
		if ( bsp < 0 || bsp >= 32 || (BspMask & (1u << bsp)) == 0 )
			return -1;
		return BitOperations.PopCount( BspMask & ((1u << bsp) - 1u) );
	}

	// Whether a cluster of one BSP sees a cluster of another (or the same).
	public bool Visible( int bsp, int cluster, int otherBsp, int otherCluster )
	{
		var bspSlot = SlotOf( bsp );
		if ( bspSlot < 0 || bspSlot >= Sees.Count || cluster < 0 || cluster >= Sees[bspSlot].Count )
			return false;
		var perBsp = Sees[bspSlot][cluster];
		var otherSlot = SlotOf( otherBsp );
		if ( otherSlot < 0 || otherSlot >= perBsp.Count || otherCluster < 0 )
			return false;
		var bits = perBsp[otherSlot];
		var word = otherCluster >> 5;
		return word < bits.Length && (bits[word] & (1u << (otherCluster & 31))) != 0;
	}
}
