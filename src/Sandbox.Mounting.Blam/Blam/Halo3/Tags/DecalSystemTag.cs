using System;
using System.Collections.Generic;
using System.Linq;

namespace Blam.Halo3.Tags;

// Where a game moved the decal system fields from Halo 3's.
public sealed record DecalSystemOffsets
{
	public int FadeBegin { get; init; } = 0xC;
	public int FadeEnd { get; init; } = 0x10;
	public int Decals { get; init; } = 0x14;
	public int MaximumRadius { get; init; } = 0x20;
	public int EntrySize { get; init; } = 0x74;
	public int EntryRadiusMin { get; init; } = 0x48;
	public int EntryRadiusMax { get; init; } = 0x4C;
	public int EntryClampAngle { get; init; } = 0x60;
	public int EntryCullAngle { get; init; } = 0x64;
	public int EntryRuntimePass { get; init; } = 0x68;
	public int EntrySpecularMultiplier { get; init; } = 0x6C;
	public int EntryBitmapAspect { get; init; } = 0x70;
}

// One decal of a decal system: its render method (shaders\decal), radius range (world units), how steep a surface it clamps to and culls at, and whether it draws before or after lighting.
public sealed record DecalSystemEntry( string Name, uint Flags, ShaderTag RenderMethod, float RadiusMin, float RadiusMax, float ClampAngle, float CullAngle, int RuntimePass, float SpecularMultiplier, float BitmapAspect )
{
	public bool PostLighting => RuntimePass == 1;
}

// A decal system (decs): the decals it picks from and how they're laid onto surfaces.
public sealed class DecalSystemTag
{
	public static readonly TagClass Class = new( "decs" );

	public TagEntry Tag { get; }

	// 1 random rotation, 2/4 random u/v mirror, 8 force quad, 0x10 force planar, 0x20 restrict to a single material, 0x40 primary collision only, 0x80 not on structure, 0x100 not on instances.
	public uint Flags { get; }
	public float FadeBegin { get; }
	public float FadeEnd { get; }
	public IReadOnlyList<DecalSystemEntry> Decals { get; }
	public float MaximumRadius { get; }

	public bool RandomRotation => (Flags & 1) != 0;
	public bool ForcePlanar => (Flags & 0x10) != 0;
	public bool AvoidStructure => (Flags & 0x80) != 0;
	public bool AvoidInstances => (Flags & 0x100) != 0;

	public DecalSystemTag( TagEntry tag )
	{
		Tag = tag;
		var data = tag.Data;
		var at = tag.Cache.Game.Offsets.DecalSystem;
		Flags = data.U32( 0 );
		FadeBegin = data.F32( at.FadeBegin );
		FadeEnd = data.F32( at.FadeEnd );
		MaximumRadius = data.F32( at.MaximumRadius );
		Decals = data.Block( at.Decals, at.EntrySize )
			.Select( e => new DecalSystemEntry( e.StringId( 0 ), e.U32( 4 ), ShaderTag.Get( tag, e.At( 8 ) ),
				e.F32( at.EntryRadiusMin ), e.F32( at.EntryRadiusMax ), e.F32( at.EntryClampAngle ), e.F32( at.EntryCullAngle ),
				e.I32( at.EntryRuntimePass ), at.EntrySpecularMultiplier < 0 ? 0f : e.F32( at.EntrySpecularMultiplier ), e.F32( at.EntryBitmapAspect ) ) )
			.ToList();
	}
}
