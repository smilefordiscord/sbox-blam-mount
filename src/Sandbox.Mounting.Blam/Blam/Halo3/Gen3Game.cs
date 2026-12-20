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

	public Gen3Offsets Offsets { get; init; } = new();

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
		Offsets = Halo3.Offsets with
		{
			SoundClasses = Halo3.Offsets.SoundClasses with
			{
				GlobalsSize = 0x6C,
				ClassSize = 0xD4,
				PreemptionTime = 0x08,
				InternalFlags = 0x0C,
				DontPlayDistance = 0x40,
				AttackDistance = 0x44,
				MinimumDistance = 0x48,
				MaximumDistance = 0x54,
				GainMin = 0x5C,
				GainMax = 0x60,
			},
			SoundGestalt = Halo3.Offsets.SoundGestalt with
			{
				PlaybackSize = 0x54,
				PlaybackSkipFraction = 0x04,
				PlaybackMaximumBendPerSecond = 0x08,
				PlaybackDontPlayDistance = 0x10,
				PlaybackAttackDistance = 0x14,
				PlaybackMinimumDistance = 0x18,
				PlaybackMaximumDistance = 0x24,
				PlaybackGainBase = 0x2C,
				PlaybackGainVariance = 0x30,
				PlaybackRandomPitchBounds = 0x34,
				PitchRangeParametersBlock = 0x40,
				PitchRangeParameterSize = 0x10,
				PitchRangeParameterBendBounds = 0x04,
				PitchRangeParameterMaxGainBounds = 0x08,
				PitchRangesBlock = 0x4C,
				PermutationsBlock = 0x58,
				PermutationSize = 0x18,
				PermutationHash = 0x14,
			},
			SoundTag = Halo3.Offsets.SoundTag with
			{
				PlaybackIndex = 0x0E,
				ScaleIndex = 0x10,
				ResourceHandle = 0x1C,
				ZeroInheritsClassDistances = true,
			},
			LoopingSound = Halo3.Offsets.LoopingSound with
			{
				SoundClass = 0x18,
				TracksBlock = 0x20,
				TrackSize = 0xB0,
				TrackFlagsIsU16 = true,
				TrackStart = 0x0C,
				TrackLoop = 0x1C,
				TrackEnd = 0x2C,
				TrackAlternateLoop = 0x3C,
				TrackAlternateEnd = 0x4C,
				TrackFadeInDuration = 0x7C,
				TrackFadeOutDuration = 0x84,
				DetailsBlock = 0x2C,
				DetailSize = 0x48,
				DetailPeriodBounds = 0x18,
				DetailGain = 0x20,
				DetailFlags = 0x2C,
				DetailYawBounds = 0x30,
				DetailPitchBounds = 0x38,
				DetailDistanceBounds = 0x40,
			},
			SoundPlacements = Halo3.Offsets.SoundPlacements with
			{
				AttachmentsBlock = 0x104,
				AcousticsInBsp = true,
				AcousticsBlock = 0x18C,
				AcousticsSize = 0x78,
				AcousticsBackgroundSound = 0x20,
				AcousticsInsideSound = 0x30,
				BspClustersBlock = 0x138,
				BspClusterSize = 0x8C,
			},
			RenderGeometry = Halo3.Offsets.RenderGeometry with
			{
				StructureBspOffset = 0x44C,
				StructureBspDecoratorOffset = 0x280,
				LightmapBspOffset = 0x78,
				MeshSize = 0x5C,
				PartSize = 0x18,
				SubpartSize = 0x10,
				CompressionSize = 0x34,
				WidePartIndices = true,
				PartType = 0x10,
				PartSpecializedRender = 0x11,
				PartFlags = 0x12,
				WidePartFlags = true,
				PartWaterFlagMask = 1,
				WideMeshFlags = true,
				MeshRigidNode = 0x2E,
				MeshVertexType = 0x2F,
				MeshPrtType = 0x30,
				MeshIndexBufferType = 0x32,
				PerInstanceLightmapTexCoords = 0x7C,
				PerInstanceLightmapTexCoordSize = 2,
				PerInstanceLightmapTexCoordBuffer = 0,
				ResourceHandle = 0x94,
				IndexBufferFormat = 0x04,
				IndexBufferSize = 0x08,
				IndexBufferData = 0x14,
				ReachVertexFormats = true,
			},
			RenderModel = Halo3.Offsets.RenderModel with
			{
				MarkerSize = 0x30,
				MaterialSize = 0x2C,
				LightingRed = 0x124,
				LightingGreen = 0x164,
				LightingBlue = 0x1A4,
			},
			Bitmap = Halo3.Offsets.Bitmap with
			{
				Sequences = 0x70,
				Images = 0x7C,
				HardwareTextures = 0xA8,
				ImageEntryShift = -4,
				ImageTypeIsByte = true,
				InteropSize = 72,
				InteropDxgiFormat = 0x34,
				InteropCurve = 0x39,
			},
			// matg +0x474 (0x6C): the Spartan is representation 0 on all 42 maps, with its arms at +0x14 and its biped at +0x34.
			PlayerRepresentation = Halo3.Offsets.PlayerRepresentation with
			{
				ModelAndClass = false,
				FirstPersonHands = 0x14,
			},
		},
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

	// Every Gen3 game, Halo 3 first.
	public static IReadOnlyList<Gen3Game> All { get; } = [Halo3, Halo3Odst, HaloReach];

	public override string ToString() => Ident;
}
