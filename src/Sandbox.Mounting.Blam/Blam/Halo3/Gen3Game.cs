using System.Linq;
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

	// Where the shared readers find fields that moved in this game.
	public Gen3Offsets Offsets { get; init; } = new();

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
		Offsets = OdstOffsets(),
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
	};

	// ODST's tags are Halo 3's from one branch earlier plus its own additions: the same fields, shifted at a few places per tag (docs/odst/README.md).
	static Gen3Offsets OdstOffsets()
	{
		var h3 = Halo3.Offsets;

		// scnr: +0x1C after the PDA reference at 0x24, +0x34 after the alternate reality devices (H3 controls on), +0x40 after the AI block before mission scenes.
		static int Scenario( int h3Offset ) => h3Offset < 0x24 ? h3Offset : h3Offset < 0x168 ? h3Offset + 0x1C : h3Offset < 0x39C ? h3Offset + 0x34 : h3Offset + 0x40;
		var scenario = h3.Scenario with
		{
			Skies = 0x50,
			PotentiallyVisibleSets = 0x5C,
			ZoneSets = 0x74,
			ObjectNames = 0xC4,
			DeviceGroups = 0x148,
			DeviceGroupSize = 0x2C,
			Placements = [.. h3.Scenario.Placements.Select( b => b with { Block = Scenario( b.Block ), Palette = Scenario( b.Palette ) } )],
			MapVariantPalettes = [.. h3.Scenario.MapVariantPalettes.Select( p => (p.Name, Scenario( p.Block )) )],
			PlayerStartingLocations = 0x280,
			PlayerStartingLocationSize = 0x1C,
			TriggerVolumes = 0x28C,
			TriggerVolumeSize = 0x7C,
			TriggerVolumeBox = 0x10,
			TriggerVolumeKillIndex = 0x78,
			ZoneSetSwitchVolumes = 0x2A4,
			ZoneSetSwitchVolumeSize = 0xC,
			Decals = 0x37C,
			DecalPalette = 0x388,
			ScriptStrings = 0x418,
			Scripts = 0x42C,
			ScriptGlobals = 0x438,
			CutsceneFlags = 0x468,
			KillTriggers = 0x4C4,
			SafeZoneTriggers = 0x4D0,
			ScriptExpressions = 0x4DC,
			AcousticsPalette = 0x500,
			AcousticsPaletteSize = 0x58,
			AcousticsBackgroundSound = 0x20,
			AcousticsInsideClusterSound = 0x30,
			AtmospherePalette = 0x530,
			CameraFxPalette = 0x53C,
			ClusterData = 0x548,
			CameraFx = 0x6A0,
			ScreenEffect = 0x6B0,
			SkyParameters = 0x6C0,
			GlobalLighting = 0x6D0,
			Lightmap = 0x6EC,
			SoftSurfaces = 0x778,
			Cubemaps = 0x784,
		};

		// sbsp: Halo 3 MCC added a block at 0x64 (large structure surfaces), so everything from 0x70 sits 0xC earlier in ODST.
		var bsp = h3.StructureBsp with
		{
			Portals = 0x70,
			WeatherPolyhedra = 0xA0,
			Clusters = 0xB8,
			Materials = 0xC4,
			RuntimeDecals = 0x168,
			Instances = 0x1B4,
			DecoratorSets = 0x1C0,
			DecoratorGeometry = 0x1CC,
			Geometry = 0x2E4,
			TagResources = 0x380,
		};

		return h3 with
		{
			Scenario = scenario,
			StructureBsp = bsp,
		};
	}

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
