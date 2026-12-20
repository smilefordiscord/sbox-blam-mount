using System;
using System.Collections.Generic;
using System.Linq;
using Blam.Gen3.Tags;

namespace Blam.Gen3;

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
	public int ClusterAcousticsIndex { get; init; } = 0x1C;
	public int SoundSceneryDistanceMin { get; init; } = 0x5C;
	public int SoundSceneryDistanceMax { get; init; } = 0x60;
	public int SoundSceneryDistances { get; init; } = -1;
	internal int SoundSceneryVolumeType { get; init; } = 0x54;
	internal int SoundSceneryHeight { get; init; } = 0x58;
	internal int SoundSceneryInnerCone { get; init; } = 0x64;
	internal int SoundSceneryOuterCone { get; init; } = 0x68;
	internal int SoundSceneryOuterConeGain { get; init; } = 0x6C;
}

// A looping sound an object (sound scenery, a machine) attaches.
public sealed record ObjectSoundAttachment( TagEntry LoopingSound, string Marker, string PrimaryScale );

// A placed sound scenery: palette 0x0, placement flags 0x4, position 0x8, BSP attach mask and override distance envelope.
public sealed record SoundSceneryPlacement( int Index, TagEntry Object, uint Flags, Vector3 Position, float DistanceMin, float DistanceMax, IReadOnlyList<ObjectSoundAttachment> Sounds,
	ushort BspMask = 0, uint NeverPlacedMask = 0x8, SoundDistances OverrideDistances = default )
{
	// Placement flags bit 0 not automatically, or the game's never-placed bit (0x8 Halo 3/ODST, 0x40 Reach).
	public bool IsPlaced => (Flags & (1u | NeverPlacedMask)) == 0;

	internal SoundVolumeShape VolumeValue { get; init; }

	// The placement's volume shape and cone attenuation override.
	internal SoundVolumeShape Volume() => VolumeValue;

	// Whether it's placed with a BSP; placements without an attach mask go with every BSP.
	public bool InBsp( int bsp ) => BspMask == 0 || (bsp >= 0 && bsp < 16 && (BspMask & (1u << bsp)) != 0);

	// Whether it's placed with any BSP in the set.
	public bool InAnyBsp( IReadOnlyCollection<int> bspIndices ) => BspMask == 0 || bspIndices is null || bspIndices.Any( InBsp );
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

	// Returns an object's attached looping sounds that play at rest (empty PrimaryScale or an object function active when alive at rest).
	internal static IReadOnlyList<(ObjectSoundAttachment Attachment, float Scale)> GetActiveObjectLoopingSounds( TagEntry objectTag )
	{
		var all = GetAttachedLoopingSounds( objectTag );
		if ( all.Count == 0 )
			return [];

		ObjectFunctionSet functions = null;
		var active = new List<(ObjectSoundAttachment, float)>();
		foreach ( var attachment in all )
		{
			if ( string.IsNullOrEmpty( attachment.PrimaryScale ) )
			{
				active.Add( (attachment, 1f) );
				continue;
			}

			functions ??= new ObjectFunctionSet( objectTag );
			var (value, isActive) = functions.Evaluate( attachment.PrimaryScale, RestFunctionInput );
			if ( isActive )
				active.Add( (attachment, value) );
		}

		return active;
	}

	static float? RestFunctionInput( string name ) => name.ToLowerInvariant() switch
	{
		"alive" or "body_vitality" or "shield_vitality" or "one" => 1f,
		_ => null,
	};

	public static IReadOnlyList<SoundSceneryPlacement> ReadSoundScenery( TagEntry scenario )
	{
		if ( scenario is null || scenario.Address == 0 )
			return [];

		var data = scenario.Data;
		var scenarioOffsets = scenario.Cache.Game.Offsets.Scenario;
		var o = scenario.Cache.Game.Offsets.SoundPlacements;
		var soundScenery = scenarioOffsets.Placement( PlacementKind.SoundScenery );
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

			var overrideDistances = o.SoundSceneryDistances >= 0
				? SoundDistances.Read( p, o.SoundSceneryDistances )
				: new SoundDistances( 0, 0, p.F32( o.SoundSceneryDistanceMin ), 0, 0, p.F32( o.SoundSceneryDistanceMax ), 0 );
			var pos = p.Vec3( 0x8 );
			var (forward, up) = ScenarioPlacement.BasisFromAngles( p.Vec3( 0x14 ) );
			var rawVolume = p.U32( o.SoundSceneryVolumeType );
			var volumeType = rawVolume <= (uint)SoundVolumeType.Pill ? (SoundVolumeType)rawVolume : SoundVolumeType.Sphere;
			var height = MathF.Max( 0f, p.F32( o.SoundSceneryHeight ) );
			var cone = new SoundCone( p.F32( o.SoundSceneryInnerCone ), p.F32( o.SoundSceneryOuterCone ), p.F32( o.SoundSceneryOuterConeGain ) );
			placements.Add( new SoundSceneryPlacement( i, tag, p.U32( 0x4 ), pos, overrideDistances.Minimum, overrideDistances.Maximum, sounds,
				p.U16( scenarioOffsets.PlacementBspMask ), scenarioOffsets.PlacementNeverPlacedMask, overrideDistances )
			{
				VolumeValue = new SoundVolumeShape( volumeType, pos, forward, up, height, 0f, cone ),
			} );
		}

		return placements;
	}

	// The scenario's structure BSPs via ScenarioStructureBsps, null where missing.
	public static IReadOnlyList<TagEntry> StructureBsps( TagEntry scenario )
	{
		if ( scenario is null || scenario.Address == 0 )
			return [];

		return new ScenarioStructureBsps( scenario.Cache ).Bsps.Select( b => b.Bsp ).ToList();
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
		var bspAt = bsp.Cache.Game.Offsets.StructureBsp;
		var clusters = bsp.Data.Block( bspAt.Clusters, bspAt.ClusterSize );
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
