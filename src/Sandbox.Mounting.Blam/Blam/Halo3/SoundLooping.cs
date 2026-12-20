using System;
using System.Collections.Generic;
using System.Linq;
using Blam.Halo3.Tags;

namespace Blam.Halo3;

// Inside the namespace so these win over s&box's global vector types when this compiles into the mount.
using Vector3 = System.Numerics.Vector3;

// One track of a looping sound: optional start ("in"), the loop, optional end ("out"), and an alternate loop/end scripts switch to. Flags: bit 0 fade in at start, 1 fade out at stop, 3 master surround track.
public sealed record LoopingSoundTrack( string Name, uint Flags, float GainDecibels, float FadeInDuration, float FadeOutDuration, TagEntry Start, TagEntry Loop, TagEntry End, TagEntry AlternateLoop, TagEntry AlternateEnd )
{
	public TagEntry GetLoop( bool alternate ) => alternate && AlternateLoop is not null ? AlternateLoop : Loop;
}

// A one-shot a looping sound plays at random intervals. Flags: bit 0 don't play with the alternate loop, 1 don't play without it, 2 start immediately; angles in radians, 0 and 0 = any.
public sealed record LoopingSoundDetail( string Name, TagEntry Sound, float PeriodMin, float PeriodMax, float GainDecibels, uint Flags,
	float YawMin, float YawMax, float PitchMin, float PitchMax, float DistanceMin, float DistanceMax )
{
	public bool PlaysWith( bool alternate ) => alternate ? (Flags & 1) == 0 : (Flags & 2) == 0;
}

// Per-game layout of lsnd tracks and detail sounds; defaults are Halo 3's.
public sealed record LoopingSoundOffsets
{
	public int SoundClass { get; init; } = 0x24;
	public int TracksBlock { get; init; } = 0x28;
	public int TrackSize { get; init; } = 0x90;
	public bool TrackFlagsIsU16 { get; init; }
	public int TrackFadeInDuration { get; init; } = 0x0C;
	public int TrackFadeOutDuration { get; init; } = 0x10;
	public int TrackStart { get; init; } = 0x14;
	public int TrackLoop { get; init; } = 0x24;
	public int TrackEnd { get; init; } = 0x34;
	public int TrackAlternateLoop { get; init; } = 0x44;
	public int TrackAlternateEnd { get; init; } = 0x54;
	public int DetailsBlock { get; init; } = 0x34;
	public int DetailSize { get; init; } = 0x3C;
	public int DetailPeriodBounds { get; init; } = 0x14;
	public int DetailGain { get; init; } = 0x1C;
	public int DetailFlags { get; init; } = 0x20;
	public int DetailYawBounds { get; init; } = 0x24;
	public int DetailPitchBounds { get; init; } = 0x2C;
	public int DetailDistanceBounds { get; init; } = 0x34;
}

// A looping sound (lsnd): flags 0x0 (bit 1 not a loop), distance bounds 0xC, sound class, tracks, detail sounds.
public sealed class LoopingSoundTag
{
	public static readonly TagClass Class = new( "lsnd" );

	const uint NotALoopFlag = 1 << 1;

	public TagEntry Tag { get; }
	public uint Flags { get; }
	public float DistanceMin { get; }
	public float DistanceMax { get; }
	public int SoundClass { get; }
	public IReadOnlyList<LoopingSoundTrack> Tracks { get; }
	public IReadOnlyList<LoopingSoundDetail> DetailSounds { get; }

	public bool NotALoop => (Flags & NotALoopFlag) != 0;

	public LoopingSoundTag( TagEntry tag )
	{
		Tag = tag;
		var data = tag.Data;
		var o = tag.Cache.Game.Offsets.LoopingSound;
		Flags = data.U32( 0x0 );
		DistanceMin = data.F32( 0xC );
		DistanceMax = data.F32( 0x10 );
		SoundClass = data.I16( o.SoundClass );

		Tracks = data.Block( o.TracksBlock, o.TrackSize ).Select( t => new LoopingSoundTrack(
			Name: t.StringId( 0x0 ) ?? "",
			Flags: o.TrackFlagsIsU16 ? t.U16( 0x4 ) : t.U32( 0x4 ),
			GainDecibels: t.F32( 0x8 ),
			FadeInDuration: t.F32( o.TrackFadeInDuration ),
			FadeOutDuration: t.F32( o.TrackFadeOutDuration ),
			Start: Sound( t.Reference( o.TrackStart ) ),
			Loop: Sound( t.Reference( o.TrackLoop ) ),
			End: Sound( t.Reference( o.TrackEnd ) ),
			AlternateLoop: Sound( t.Reference( o.TrackAlternateLoop ) ),
			AlternateEnd: Sound( t.Reference( o.TrackAlternateEnd ) ) ) ).ToList();

		DetailSounds = data.Block( o.DetailsBlock, o.DetailSize )
			.Select( d => (d, sound: Sound( d.Reference( 0x4 ) )) )
			.Where( x => x.sound is not null )
			.Select( x => new LoopingSoundDetail(
				Name: x.d.StringId( 0x0 ) ?? "",
				Sound: x.sound,
				PeriodMin: x.d.F32( o.DetailPeriodBounds ),
				PeriodMax: x.d.F32( o.DetailPeriodBounds + 4 ),
				GainDecibels: x.d.F32( o.DetailGain ),
				Flags: x.d.U32( o.DetailFlags ),
				YawMin: x.d.F32( o.DetailYawBounds ),
				YawMax: x.d.F32( o.DetailYawBounds + 4 ),
				PitchMin: x.d.F32( o.DetailPitchBounds ),
				PitchMax: x.d.F32( o.DetailPitchBounds + 4 ),
				DistanceMin: x.d.F32( o.DetailDistanceBounds ),
				DistanceMax: x.d.F32( o.DetailDistanceBounds + 4 ) ) ).ToList();
	}

	static TagEntry Sound( TagEntry tag ) => tag is not null && tag.Class == SoundTag.Class && tag.Address != 0 ? tag : null;
}

// Per-game layout of object sound attachments and cluster acoustics; defaults are Halo 3's.
public sealed record SoundPlacementsOffsets
{
	public int AttachmentsBlock { get; init; } = 0xBC;
	public int AttachmentSize { get; init; } = 0x20;
	public int AttachmentType { get; init; } = 0x0;
	public int AttachmentMarker { get; init; } = 0x10;
	public int AttachmentChangeColor { get; init; } = 0x14;
	public bool AttachmentChangeColorIsByte { get; init; }
	public int AttachmentPrimaryScale { get; init; } = 0x18;
	public int AttachmentSecondaryScale { get; init; } = 0x1C;
	public bool AcousticsInBsp { get; init; }
	public int AcousticsBlock { get; init; } = 0x4C0;
	public int AcousticsSize { get; init; } = 0x54;
	public int AcousticsSoundEnvironment { get; init; } = 0x04;
	public int AcousticsBackgroundSound { get; init; } = 0x1C;
	public int AcousticsInsideSound { get; init; } = 0x2C;
	public int BspClustersBlock { get; init; } = 0xC4;
	public int BspClusterSize { get; init; } = 0x118;
	public int ClusterAcousticsIndex { get; init; } = 0x1C;
}

// A looping sound an object (sound scenery, a machine) attaches.
public sealed record ObjectSoundAttachment( TagEntry LoopingSound, string Marker, string PrimaryScale );

// A placed sound scenery (0x70): palette 0x0, placement flags 0x4, position 0x8, override distance bounds 0x5C.
public sealed record SoundSceneryPlacement( int Index, TagEntry Object, uint Flags, Vector3 Position, float DistanceMin, float DistanceMax, IReadOnlyList<ObjectSoundAttachment> Sounds )
{
	internal ushort BspMask { get; init; }
	internal uint NeverPlacedMask { get; init; } = 0x8;

	// Placement flags bit 0 not automatically, plus the game's never-placed bit (0x8 Halo 3/ODST, 0x40 Reach).
	public bool IsPlaced => (Flags & (1u | NeverPlacedMask)) == 0;

	// Whether this placement belongs to one of the BSPs in mask (0 attaches to every BSP).
	public bool InBsps( uint bspMask ) => BspMask == 0 || (BspMask & bspMask) != 0;
}

// A structure BSP cluster's acoustics: bounds, background sound, inside cluster sound, and sound environment.
public sealed record ClusterSound( int Cluster, Vector3 BoundsMin, Vector3 BoundsMax, TagEntry BackgroundSound, TagEntry InsideSound, TagEntry SoundEnvironment );

public static class SoundPlacements
{
	public static IReadOnlyList<ObjectSoundAttachment> GetAttachedLoopingSounds( TagEntry objectTag )
	{
		if ( objectTag is null || objectTag.Address == 0 )
			return [];

		var o = objectTag.Cache.Game.Offsets.SoundPlacements;
		return objectTag.Data.Block( o.AttachmentsBlock, o.AttachmentSize )
			.Select( a => (Type: a.Reference( o.AttachmentType ), a) )
			.Where( x => x.Type is not null && x.Type.Class == LoopingSoundTag.Class && x.Type.Address != 0 )
			.Select( x => new ObjectSoundAttachment( x.Type, x.a.StringId( o.AttachmentMarker ) ?? "", x.a.StringId( o.AttachmentPrimaryScale ) ?? "" ) )
			.ToList();
	}

	public static IReadOnlyList<SoundSceneryPlacement> ReadSoundScenery( TagEntry scenario )
	{
		if ( scenario is null || scenario.Address == 0 )
			return [];

		var data = scenario.Data;
		var at = scenario.Cache.Game.Offsets.Scenario;
		var soundScenery = at.Placement( PlacementKind.SoundScenery );
		var palette = data.Block( soundScenery.Palette, 0x10 ).Select( p => p.Reference( 0x0 ) ).ToList();
		var attachments = new Dictionary<TagEntry, IReadOnlyList<ObjectSoundAttachment>>();
		var placements = new List<SoundSceneryPlacement>();
		var block = data.Block( soundScenery.Block, soundScenery.Size );
		for ( var i = 0; i < block.Count; i++ )
		{
			var p = block[i];
			var index = p.I16( 0x0 );
			var tag = index >= 0 && index < palette.Count ? palette[index] : null;
			if ( tag is null || tag.Address == 0 )
				continue;

			if ( !attachments.TryGetValue( tag, out var sounds ) )
				attachments[tag] = sounds = GetAttachedLoopingSounds( tag );

			placements.Add( new SoundSceneryPlacement( i, tag, p.U32( 0x4 ), p.Vec3( 0x8 ), p.F32( 0x5C ), p.F32( 0x60 ), sounds )
			{
				BspMask = p.U16( at.PlacementBspMask ),
				NeverPlacedMask = at.PlacementNeverPlacedMask,
			} );
		}

		return placements;
	}

	// The scenario's structure BSPs (sbsp reference at 0x0 of each BSP block element), null where missing.
	public static IReadOnlyList<TagEntry> StructureBsps( TagEntry scenario )
	{
		if ( scenario is null || scenario.Address == 0 )
			return [];

		var at = scenario.Cache.Game.Offsets.Scenario;
		return scenario.Data.Block( at.StructureBsps, at.StructureBspSize ).Select( b => b.Reference( 0x0 ) ).Select( t => t is not null && t.Address != 0 ? t : null ).ToList();
	}

	// Cluster acoustics stored directly on the BSP (Reach: sbsp +0x18C palette and +0x138 clusters).
	public static IReadOnlyList<ClusterSound> ReadClusterSounds( TagEntry bsp )
	{
		if ( bsp is null || bsp.Address == 0 )
			return [];

		var o = bsp.Cache.Game.Offsets.SoundPlacements;
		if ( !o.AcousticsInBsp )
			return [];

		return ReadClusterSounds( bsp.Data.Block( o.AcousticsBlock, o.AcousticsSize ), bsp, o );
	}

	public static IReadOnlyList<ClusterSound> ReadClusterSounds( TagEntry scenario, TagEntry bsp )
	{
		if ( bsp is null || bsp.Address == 0 )
			return [];

		var o = bsp.Cache.Game.Offsets.SoundPlacements;
		if ( o.AcousticsInBsp )
			return ReadClusterSounds( bsp.Data.Block( o.AcousticsBlock, o.AcousticsSize ), bsp, o );

		if ( scenario is null || scenario.Address == 0 )
			return [];

		return ReadClusterSounds( scenario.Data.Block( o.AcousticsBlock, o.AcousticsSize ), bsp, o );
	}

	static IReadOnlyList<ClusterSound> ReadClusterSounds( IReadOnlyList<TagView> acoustics, TagEntry bsp, SoundPlacementsOffsets o )
	{
		var clusters = bsp.Data.Block( o.BspClustersBlock, o.BspClusterSize );
		var sounds = new List<ClusterSound>();
		for ( var c = 0; c < clusters.Count; c++ )
		{
			var cluster = clusters[c];
			var index = cluster.I16( o.ClusterAcousticsIndex );
			if ( index < 0 || index >= acoustics.Count )
				continue;

			var entry = acoustics[index];
			var min = new Vector3( cluster.F32( 0x0 ), cluster.F32( 0x8 ), cluster.F32( 0x10 ) );
			var max = new Vector3( cluster.F32( 0x4 ), cluster.F32( 0xC ), cluster.F32( 0x14 ) );
			sounds.Add( new ClusterSound( c, min, max, Live( entry.Reference( o.AcousticsBackgroundSound ), LoopingSoundTag.Class ),
				Live( entry.Reference( o.AcousticsInsideSound ), LoopingSoundTag.Class ),
				Live( entry.Reference( o.AcousticsSoundEnvironment ), new TagClass( "snde" ) ) ) );
		}

		return sounds;
	}

	static TagEntry Live( TagEntry tag, TagClass tagClass ) => tag is not null && tag.Class == tagClass && tag.Address != 0 ? tag : null;
}
