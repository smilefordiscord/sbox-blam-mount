using Blam.Halo3.TagData;

namespace Blam.Halo3;

// One game that stores its maps as MCC Gen3 caches: what its container header and tag layouts look like, and the names it goes by.
// All three games say cache version 13, so the game comes from the mount folder, never from the file.
public sealed record Gen3Game
{
	// The mount ident, also the first path part of everything the mount serves (mount://<ident>/...).
	public required string Ident { get; init; }

	// The game's name in messages.
	public required string Title { get; init; }

	// Bytes before the first section; 'toof' sits in the last four.
	public int HeaderSize { get; init; } = 0x4000;

	// Added to a shifted packed tag pointer to get its virtual address.
	public ulong TagPointerBase { get; init; }

	// Where the 'tags' marker sits in the tag index header.
	public int TagsMarkerOffset { get; init; } = 0x44;

	// The game's DLL beside its maps folder, which holds the FMOD Vorbis setups the banks need.
	public required string DllName { get; init; }

	public required TagLayouts Layouts { get; init; }

	// How the game lays out its jmad tags and their resource members (Reach's are a different structure, read by AnimationGraphTag.Reach.cs).
	public Tags.Gen3AnimationGraph AnimationGraph { get; init; } = Tags.Gen3AnimationGraph.Halo3;

	public static Gen3Game Halo3 { get; } = new()
	{
		Ident = "halo3",
		Title = "Halo 3",
		DllName = "halo3.dll",
		Layouts = new TagLayouts(),
	};

	public static Gen3Game Halo3Odst { get; } = Halo3 with
	{
		Ident = "halo3odst",
		Title = "Halo 3: ODST",
		DllName = "halo3odst.dll",
		Layouts = new TagLayouts(),
	};

	public static Gen3Game HaloReach { get; } = new()
	{
		Ident = "haloreach",
		Title = "Halo: Reach",
		HeaderSize = 0xA000,
		TagPointerBase = 0x50000000,
		TagsMarkerOffset = 0x48,
		DllName = "haloreach.dll",
		Layouts = new TagLayouts(),
		AnimationGraph = Tags.Gen3AnimationGraph.Reach,
	};

	// Halo 3, ODST or Reach by mount ident, or null.
	public static Gen3Game For( string ident ) => ident switch
	{
		"halo3" => Halo3,
		"halo3odst" => Halo3Odst,
		"haloreach" => HaloReach,
		_ => null,
	};

	public static bool IsGen3( string ident ) => For( ident ) is not null;

	public override string ToString() => Ident;
}
