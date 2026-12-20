using System.Linq;
using Blam.Gen3.TagData;

namespace Blam.Gen3;

// How a Gen3 game bakes static light: Halo 3 and ODST as L1 SH lightmaps, per-vertex SH and L2 probes; Reach as dual-vMF lobes (docs/reach/lighting.md).
public enum Gen3StaticLighting
{
	SphericalHarmonics,
	DualVmf,
}

// How a Gen3 game fogs and grades its frame: Halo 3 and ODST with skya scattering and a tone curve, Reach with fogg height fog and a gamma 2 composite graded by its screen effects (docs/reach/fog-composite.md).
public enum Gen3Look
{
	Halo3,
	Reach,
}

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

	// How the game bakes its static light, which picks the mount's lighting path.
	public Gen3StaticLighting StaticLighting { get; init; } = Gen3StaticLighting.SphericalHarmonics;

	// How the game fogs and grades its frame.
	public Gen3Look Look { get; init; } = Gen3Look.Halo3;

	// How the game lays out its vehicle tags (Reach's units, seats and vehicle physics are a different structure, read by VehicleReader.Reach.cs).
	public Gen3Vehicles Vehicles { get; init; } = Gen3Vehicles.Halo3;

	// Whether players dual wield, and whether a weapon without its own zoom zooms through the player's binoculars; Reach does neither.
	public bool DualWielding { get; init; } = true;
	public bool WeaponBinoculars { get; init; } = true;

	// Horizontal reference FOV the weapon projection and HUD reticles are authored for (70 in Halo 3/ODST, 78 in Reach).
	public float ReferenceFovDegrees { get; init; } = 70f;

	// Combat-class makeup gain in dB (Halo 3/ODST author combat classes at -12..-15 dB so +10 dB restores headroom; Reach authors them at -3..-9 dB so 0 dB uses them as authored).
	public float CombatMakeupDb { get; init; } = 10f;

	// Whether Reach's extra combat sound classes (54..64, 67..69) count as combat classes.
	public bool HasReachCombatSoundClasses { get; init; }

	public bool IsCombatSoundClass( int soundClass ) =>
		soundClass is (>= 0 and <= 15) or (>= 20 and <= 26) or 37 or 50 or 51
		|| (HasReachCombatSoundClasses && soundClass is (>= 54 and <= 64) or (>= 67 and <= 69));

	public float SoundMakeupDecibels( int soundClass ) => IsCombatSoundClass( soundClass ) ? CombatMakeupDb : 0f;

	public static Gen3Game Halo3 { get; } = new()
	{
		Ident = "halo3",
		Title = "Halo 3",
		DllName = "halo3.dll",
		Layouts = new TagLayouts(),
	};

	public static Gen3Game Halo3Odst { get; } = Odst( OdstOffsets() );

	public static Gen3Game HaloReach { get; } = new()
	{
		Ident = "haloreach",
		Title = "Halo: Reach",
		HeaderSize = 0xA000,
		TagPointerBase = 0x50000000,
		TagsMarkerOffset = 0x48,
		DllName = "haloreach.dll",
		Layouts = new ReachTagLayouts(),
		AnimationGraph = Tags.Gen3AnimationGraph.Reach,
		Vehicles = Gen3Vehicles.Reach,
		StaticLighting = Gen3StaticLighting.DualVmf,
		Look = Gen3Look.Reach,
		DualWielding = false,
		WeaponBinoculars = false,
		ReferenceFovDegrees = 78f,
		CombatMakeupDb = 0f,
		HasReachCombatSoundClasses = true,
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
				SustainBeginDistance = 0x4C,
				SustainEndDistance = 0x50,
				MaximumDistance = 0x54,
				SustainDecibels = 0x58,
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
				PlaybackSustainBeginDistance = 0x1C,
				PlaybackSustainEndDistance = 0x20,
				PlaybackMaximumDistance = 0x24,
				PlaybackSustainDecibels = 0x28,
				PlaybackGainBase = 0x2C,
				PlaybackGainVariance = 0x30,
				PlaybackRandomPitchBounds = 0x34,
				PlaybackInnerConeAngle = 0x38,
				PlaybackOuterConeAngle = 0x3C,
				PlaybackOuterConeGain = 0x40,
				PitchRangeDistancesBlock = 0x34,
				PitchRangeParametersBlock = 0x40,
				PitchRangeParameterSize = 0x10,
				PitchRangeParameterDistanceIndex = 0x02,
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
				SoundSceneryDistanceMin = 0x78,
				SoundSceneryDistanceMax = 0x84,
				SoundSceneryDistances = 0x6C,
				SoundSceneryVolumeType = 0x58,
				SoundSceneryHeight = 0x5C,
				SoundSceneryInnerCone = 0x60,
				SoundSceneryOuterCone = 0x64,
				SoundSceneryOuterConeGain = 0x68,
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
				VmfProbe = 0x1E4,
				VmfSun = 0x224,
				VolumeSamples = 0x24C,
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
				ReachFormatEnum = true,
				// Reach's format enum moves up 5 from 0x1F (DXN is 38); its DXN mono alpha (44) is the unsigned lightmap direction.
				SignedFormats = [22, 26, 29, 38],
			},
			// Render methods gain a base tagref and template locks before the options; the postprocess grows to 0xB4 with a packed 0x18 texture element (docs/reach/shader_system.md).
			RenderMethod = Halo3.Offsets.RenderMethod with
			{
				Options = 0x20,
				Postprocess = 0x38,
				PostprocessSize = 0xB4,
				Flags = 0x58,
				SortLayer = 0x5A,
				CustomFog = 0x5C,
				GlobalMaterial = 0x64,
				ParticleRenderMethod = 0x40,
				TextureSize = 0x18,
				TextureExternMode = 0x14,
				TextureTransform = 0x15,
				TextureFilterNibble = true,
				PixelParameterRegister = 0x8F,
				ExtraGroups = ["rmgl", "rmss", "rmfu", "rmfs", "rmmx"],
			},

			// Every device, scenery and crate field sits 0x70 later (obje grew from 0xF8 to 0x168); weapons, units and bipeds are read through ReachTagLayouts, vehicles by VehicleReader.Reach.cs.
			Object = Halo3.Offsets.Object with
			{
				ObjectShifts = [(0xF8, 0x70)],
			},

			// hlmt: an imposter model in place of the LOD model, variants at 0x84 with a 16-byte region index table, larger region, permutation and object elements, smaller permutation states without looping effects; damage info on the model itself.
			Model = Halo3.Offsets.Model with
			{
				LodRenderModel = -1,
				Variants = 0x84,
				VariantSize = 0x38,
				VariantRegions = 0x14,
				VariantObjects = 0x20,
				VariantInstanceGroup = 0x2C,
				RegionSize = 0x18,
				PermutationSize = 0x24,
				PermutationStateSize = 0xC,
				ObjectSize = 0x20,
				PermutationStateLoopingEffect = -1,
				PermutationStateMarker = -1,
				Materials = 0xB4,
				DamageInfo = -1,
				DamageModel = 0xCC,
			},

			// matg: the damage table +0x4, grenades (0x38, effect +0x8) +0x28, player information (0xF4, no binoculars sounds) +0x34, materials (0x1A8, a wet material before the friction) +0x28.
			// Player representations (+0x474, 0x6C): the Spartan is representation 0 on all 42 maps, with its arms at +0x14 and its biped at +0x34.
			Globals = Halo3.Offsets.Globals with
			{
				Shifts = [(0x3EC, 0x4), (0x41C, 0x28), (0x434, 0x34), (0x464, 0x28)],
				PlayerInformationSize = 0xF4,
				PlayerInformationBinoculars = 0x94,
				PlayerInformationSounds = false,
				MaterialSize = 0x1A8,
				MaterialFriction = 0x24,
				GrenadeSize = 0x38,
				GrenadeThrowingEffect = 0x8,
				PlayerRepresentationModelAndClass = false,
				PlayerRepresentationFirstPersonHands = 0x14,
				SoftCeilings = 0x450,
			},

			// jmad: events live in each animation's shared data block (0xD4), which an animation may borrow from another graph.
			AnimationGraph = Halo3.Offsets.AnimationGraph with
			{
				Animations = 0x94,
				AnimationSize = 0x3C,
				SoundReferences = 0x54,
				EffectReferences = 0x60,
				FrameEvents = 0x38,
				SoundEvents = 0x44,
				EffectEvents = 0x50,
				EffectEventSize = 0xC,
				SharedData = 0x30,
				SharedDataSize = 0xD4,
				SharedGraph = 0x1C,
				SharedIndex = 0x2C,
				FrameEventPrimaryKey = 1,
				FrameEventSecondaryKey = 2,
				FrameEventAllowInterruption = 6,
			},


			// chdt: widgets (0xDC) hold bitmap widgets at 0x98 (0x9C) and text widgets at 0xA4 (0x84).
			HudInterface = new HudInterfaceOffsets
			{
				WidgetSize = 0xDC,
				BitmapWidgets = 0x98,
				BitmapWidgetSize = 0x9C,
				Bitmap = 0x80,
				Sprite = 0x90,
				TextWidgets = 0xA4,
				TextWidgetSize = 0x84,
				TextFont = 0x7E,
				TextString = 0x80,
				WeaponHud = true,
				ReachHud = true,
			},

			// drdf: classes shrank to 0x84 bytes and reference a camera_shake (csdt) tag at +0x58.
			DamageResponse = Halo3.Offsets.DamageResponse with
			{
				ClassSize = 0x84,
				CameraShakeReference = 0x58,
			},

			// Reach scnr (0x858): top-level sddt block, RuntimeBspMask zone sets, dense 0x48 PVS, 0x58 placement header with 0x58 Megalo MP struct, 0x7C sector trigger volumes, 0x18 scripts.
			Scenario = Halo3.Offsets.Scenario with
			{
				CampaignId = 0x0C,
				MapId = 0x10,
				SandboxBudget = 0x38,
				StructureBsps = 0x50,
				StructureBspSize = 0xAC,
				StructureBspDesign = -1,
				StructureBspLightingInfo = 0x20,
				StructureBspDefaultSky = 0x52,
				StructureBspCubemaps = 0x58,
				StructureDesigns = 0x5C,
				StructureDesignSize = 0x20,
				LightmapDataReferenceSize = 0x20,
				Skies = 0x88,
				SkySize = 0x30,
				SkyNameIndex = 0x2C,
				SkyBspMask = 0x2E,
				SkyCloudParams = 0x10,
				PotentiallyVisibleSets = 0x94,
				PvsStructureSize = 0x48,
				PvsDenseBsps = true,
				ZoneSets = 0xAC,
				ZoneSetSize = 0x13C,
				ZoneSetPvsIndex = 0x104,
				ZoneSetFlags = 0x108,
				ZoneSetAuthoredBspMask = 0x10C,
				ZoneSetBspMask = 0x114,
				ZoneSetDesignMask = 0x118,
				ZoneSetRequiredDesignerZones = 0x11C,
				ZoneSetForbiddenDesignerZones = 0x120,
				ZoneSetCinematicZones = 0x124,
				ObjectNames = 0xF0,
				ObjectNameSize = 0x08,
				ObjectNameIsStringId = true,
				DeviceGroups = 0x174,
				DeviceGroupSize = 0x2C,
				PlacementNeverPlacedMask = 0x40,
				PlacementBspPolicy = 0x33,
				PlacementManualBsps = 0x34,
				PlacementObjectId = 0x3C,
				PlacementEditorFolder = 0x44,
				PlacementParent = 0x4A,
				PlacementParentMarker = 0x4C,
				PlacementConnectionMarker = 0x50,
				PlacementBspMask = 0x54,
				PlacementVariant = 0x58,
				PlacementActiveChangeColors = 0x5C,
				PlacementActiveChangeColorsIsByte = true,
				PlacementChangeColors = 0x60,
				PlacementDevicePowerGroup = 0x70,
				PlacementDevicePositionGroup = 0x72,
				PlacementDeviceFlags = 0x74,
				PlacementDeviceSpecificFlags = 0x78,
				PlacementMultiplayerIsReach = true,
				Placements =
				[
					new( Tags.PlacementKind.Scenery, "scenery", 0x0FC, 0xDC, 0x108, true, 0x84, Tags.ObjectType.Scenery, "scen" ),
					new( Tags.PlacementKind.Biped, "biped", 0x114, 0x78, 0x120, true, -1, Tags.ObjectType.Biped, "bipd" ),
					new( Tags.PlacementKind.Vehicle, "vehicle", 0x12C, 0xD0, 0x138, true, 0x78, Tags.ObjectType.Vehicle, "vehi" ),
					new( Tags.PlacementKind.Equipment, "equipment", 0x144, 0xB4, 0x150, false, 0x5C, Tags.ObjectType.Equipment, "eqip" ),
					new( Tags.PlacementKind.Weapon, "weapon", 0x15C, 0xD0, 0x168, true, 0x78, Tags.ObjectType.Weapon, "weap" ),
					new( Tags.PlacementKind.Machine, "machine", 0x180, 0xE4, 0x18C, true, 0x8C, Tags.ObjectType.Machine, "mach" ),
					new( Tags.PlacementKind.Terminal, "terminal", 0x198, 0x7C, 0x1A4, true, -1, Tags.ObjectType.Terminal, "term" ),
					new( Tags.PlacementKind.Control, "control", 0x1B0, 0xDC, 0x1BC, true, 0x84, Tags.ObjectType.Control, "ctrl" ),
					new( Tags.PlacementKind.SoundScenery, "sound scenery", 0x1C8, 0x8C, 0x1D4, false, -1, Tags.ObjectType.SoundScenery, "ssce" ),
					new( Tags.PlacementKind.Giant, "giant", 0x1E0, 0x88, 0x1EC, true, -1, Tags.ObjectType.Giant, "gint" ),
					new( Tags.PlacementKind.EffectScenery, "effect scenery", 0x1F8, 0xB0, 0x204, false, 0x58, Tags.ObjectType.EffectScenery, "efsc" ),
					new( Tags.PlacementKind.LightVolume, "light volume", 0x210, 0x90, 0x21C, false, -1, null, "ligh" ),
					new( Tags.PlacementKind.Crate, "crate", 0x600, 0xD8, 0x60C, true, 0x80, Tags.ObjectType.Crate, "bloc" ),
				],
				MapVariantPalettes = [],
				MapVariantPaletteCategories = 0x228,
				PlayerStartingLocations = 0x274,
				PlayerStartingLocationSize = 0x1C,
				PlayerStartingLocationIsInsertionPoint = true,
				TriggerVolumes = 0x280,
				TriggerVolumeSize = 0x7C,
				TriggerVolumeBox = 0x10,
				TriggerVolumeKillIndex = 0x78,
				TriggerVolumeHasType = true,
				TriggerVolumePrismSize = SectorVolume.ReachPrismSize,
				SoftCeilingMetadata = 0x25C,
				AtmosphereDumplings = 0x2A4,
				ZoneSetSwitchVolumes = 0x2C8,
				ZoneSetSwitchVolumeSize = 0x08,
				Decals = 0x35C,
				DecalSize = 0x28,
				DecalBspIsMask = true,
				DecalPalette = 0x368,
				ScriptStrings = 0x41C,
				Scripts = 0x430,
				ScriptSize = 0x18,
				ScriptNameIsStringId = true,
				ScriptHasFreeSlots = true,
				ScriptGlobals = 0x43C,
				CutsceneFlags = 0x46C,
				CutsceneFlagSize = 0x20,
				CutsceneFlagName = 0x04,
				CutsceneFlagPosition = 0x08,
				CutsceneFlagYaw = 0x14,
				CutsceneFlagPitch = 0x18,
				KillTriggers = 0x4C8,
				KillTriggerSize = 0x04,
				SafeZoneTriggers = 0x4D4,
				SafeZoneTriggerSize = 0x04,
				SoftCeilings = 0x40,
				WaterGroups = 0x58,
				WaterInstances = 0x64,
				WaterInstanceSize = 0x54,
				WaterInstancePlanes = 0x24,
				WaterInstanceFogColor = 0x14,
				WaterInstanceFogMurkiness = 0x20,
				DesignRenderGeometry = 0x88,
				DesignInstancedDefinitions = 0x130,
				DesignInstancedInstances = 0x13C,
				DesignInstancedInstanceSize = 0xA0,
				ScriptExpressions = 0x504,
				AtmospherePalette = 0x534,
				AtmospherePaletteSize = 0x18,
				CameraFxPalette = 0x540,
				WeatherPalette = 0x54C,
				ClusterData = 0x558,
				ClusterDataSize = 0x54,
				ClusterDataAtmosphere = 0x30,
				ClusterDataCameraFx = 0x3C,
				EditorFolders = 0x664,
				CameraFx = 0x6A8,
				ScreenEffect = 0x6B8,
				AmbientOcclusion = 0x6C8,
				SkyParameters = 0x6D8,
				SkyParametersSettings = -1,
				AtmosphereGlobals = 0x6E8,
				GlobalLighting = 0x6F8,
				Lightmap = 0x708,
				SoftSurfaces = 0x7AC,
				Cubemaps = 0x7B8,
				CubemapSize = 0x20,
				CubemapPosition = 0x04,
				LightmapBspsInOrder = true,
			},
			// Structure BSP: sbsp, Lbsp and decorator sets (docs/reach/geometry.md, verification.md).
			StructureBsp = Halo3.Offsets.StructureBsp with
			{
				Checksum = 0x30,
				CollisionMaterials = 0x58,
				LeafClusters = 0x64,
				WorldBounds = 0xF0,
				Portals = 0x120,
				PortalSize = 0x50,
				PortalClusters = 0x28,
				PortalVertices = 0x44,
				WeatherPolyhedra = -1,
				Clusters = 0x138,
				ClusterSize = 0x8C,
				ClusterMesh = 0x40,
				ClusterDecoratorGrids = 0x50,
				ClusterCubemaps = 0x80,
				ClusterFog = 0x19,
				CubemapIndex = 0x2,
				CubemapReferencePoints = 0x4,
				Materials = 0x144,
				MaterialSize = 0x2C,
				RuntimeDecals = -1,
				InstanceNames = 0x258,
				CacheFileResources = 0x520,
				DecoratorSets = 0x274,
				DecoratorGridTypeEnds = 0x30,
				TagResources = 0x518,
				InstancedDefinitionSize = 0x144,
				InstancedDefinitionMesh = 0x140,
				InstancedDefinitionCompression = 0x142,
				InstancedDefinitionCollision = 0x08,
				InstancedDefinitionBounds = -1,
				PreplacedDecalSets = 0x328,
				PreplacedDecalRefs = 0x334,
				PreplacedDecalGeometry = 0x340,
			},
			LightmapBsp = Halo3.Offsets.LightmapBsp with
			{
				PerVertexBuffers = 0x48,
				PerVertexBufferSize = 4,
				PerVertexBufferIndex = 0,
				PerVertexBufferIndexIsShort = true,
				PerVertexBufferScale = 2,
				Clusters = 0x54,
				ClusterSize = 8,
				Instances = 0x60,
				InstanceSize = 0xC,
				Probes = -1,
				Scales = [0x18],
				LightprobeArray = 0x2C,
				IntensityArray = 0x1C,
				SceneryProbes = -1,
				ClusterPerVertexOffset = 4,
				InstanceAnalyticLight = 8,
				VmfProbes = 0x6C,
				VmfAirProbes = 0x12C,
				VmfSceneryProbes = 0x138,
				VmfMachineProbes = 0x144,
			},
			ScenarioLightmap = Halo3.Offsets.ScenarioLightmap with
			{
				AirProbes = 0x10,
				AirProbeSize = 0x38,
				SceneryProbes = 0x1C,
				SceneryProbeSize = 0x2C,
				MachineProbes = 0x28,
				MachinePointSize = 0x30,
			},
			DecoratorSet = Halo3.Offsets.DecoratorSet with
			{
				TypeCount = 0x4C,
				Texture = 0x50,
				RenderFlags = 0x60,
				RenderShader = 0x61,
				Contrast = 0x84,
				MaxValidLod = 0xB0,
				FadeStart = 0xB4,
				FadeEnd = 0xB8,
				SkyModelLights = 0x118,
				AlphaCutoff = 0.5f,
				ReachShaders = true,
			},
			Effect = Halo3.Offsets.Effect with
			{
				LoopStartEvent = 0x14,
				LocationSize = 0x8,
				EventSize = 0x40,
				LoopingSoundsIsBlock = true,
				AlwaysPlayDistance = 0x44,
				NeverPlayDistance = 0x48,
				EventFlagsIsU16 = true,
				EventShift = -0x4,
				PartSize = 0x64,
				PartShift = 0x4,
				ParticleSystemSize = 0x70,
				ParticleSystemLocation = 0x16,
				ParticleSystemFlags = 0x24,
				ParticleSystemFlagsIsU32 = true,
				ParticleSystemShifts = [(0x28, 0xC), (0x4C, 0x10)],
				EmitterSize = 0x31C,
				EmitterShifts = [(0x8, 0x30), (0x188, 0x40)],
				EmitterCustomShape = 0xC,
				EmitterAxisScale = 0x34,
				EmitterDirectionIsVector = true,
				EmitterMovementFlagsIsU16 = true,
				EmitterTurbulenceTexture = 0x1B8,
				ParticleShifts = [(0x1C, 0x4), (0x7C, 0x5C)],
				ParticlePalette = 0xC8,
				MovementTurbulenceTexture = 0x20,
				BeamSize = 0x224,
				BeamShifts = [(0x44, 0x24), (0x58, 0x30)],
				ContrailSize = 0x280,
				ContrailShifts = [(0x24, 0x4), (0x170, 0x28)],
				LightVolumeSize = 0x1B4,
				LightVolumeShifts = [(0x44, 0x24), (0x4C, 0x40)],
				LightVolumeLodFlags = 0x70,
			},
			DecalSystem = Halo3.Offsets.DecalSystem with
			{
				FadeBegin = 0x24,
				FadeEnd = 0x28,
				Decals = 0x2C,
				MaximumRadius = 0x38,
				EntrySize = 0x98,
				EntryRadiusMin = 0x70,
				EntryRadiusMax = 0x74,
				EntryClampAngle = 0x88,
				EntryCullAngle = 0x8C,
				EntryRuntimePass = 0x90,
				EntrySpecularMultiplier = -1,
				EntryBitmapAspect = 0x94,
			},
			Light = Halo3.Offsets.Light with
			{
				NearWidth = 0x14,
				HeightScale = 0x18,
				FieldOfView = 0x1C,
				ColorInput = 0x38,
				ColorData = 0x48,
				IntensityInput = 0x5C,
				IntensityData = 0x6C,
				Gel = 0x80,
				DistanceDiffusion = -1,
				AngularSmoothness = -1,
				PercentSpherical = -1,
				DestroyAfter = 0x94,
				LensFlare = 0x9C,
			},
			LensFlare = Halo3.Offsets.LensFlare with
			{
				Shifts = [(0xC, -0x4), (0x14, 0)],
				ReflectionSize = 0x58,
				ReflectionFlagsIsByte = true,
				ReflectionBitmapIndex = 0x2,
				ReflectionBitmapOverride = -1,
				ReflectionRotationOffset = 0x4,
				ReflectionAxisOffset = 0x8,
				ReflectionColor = 0x48,
				ReflectionModulationFactor = 0x44,
				ReflectionTintPower = 0x54,
				ReflectionCurves = true,
				ReflectionRadius = 0x1C,
				ReflectionScaleX = -1,
				ReflectionScaleY = -1,
				ReflectionBrightness = 0x30,
			},
			ScreenEffect = Halo3.Offsets.ScreenEffect with
			{
				Block = 0x4,
				Size = 0xF0,
				FlagsIsU16 = true,
				Shifts = [(0x20, 0x4), (0x4C, 0x20), (0x50, 0x24), (0x6C, 0x2C)],
			},
			CameraFx = Halo3.Offsets.CameraFx with
			{
				Size = 0xDC,
				HasAntiBloom = false,
				Shifts = [(0x30, -0x8)],
				DefaultPath = @"globals\defaults\default",
				// Reach measures log2( 2 x exposed radiance ) with each block at most exposed luminance 1, where Halo 3 measures log2( exposed radiance / 1.4938 ) (docs/reach/exposure-patchy-fog.md).
				MeasureStops = 1 + System.MathF.Log2( 1.4938016f ),
				MeasureClamp = 1 / 1.4938016f,
			},
			// phmo: mass scale at +0x04 shifts every block +0x04, rigid bodies/shapes/phantoms widen, motion type and shape material shrink to 1 byte, and rigid constraint flag moves to bit 1 (docs/reach/physics-models.md).
			PhysicsModel = Halo3.Offsets.PhysicsModel with
			{
				Mass = 0x08,
				PhantomTypes = 0x38,
				PhantomTypeSize = 0x6C,
				PhantomTypeMarker = 0x0C,
				PhantomTypeAlignmentMarker = 0x10,
				PhantomTypeFloats = 0x1C,
				NodeEdges = 0x50,
				NodeEdgeConstraintRigidFlagMask = 2u,
				RigidBodies = 0x5C,
				RigidBodySize = 0xD0,
				RigidBodyMotionType = 0x1C,
				RigidBodyMotionTypeIsByte = true,
				RigidBodyLinearDamping = 0x30,
				RigidBodyAngularDamping = 0x34,
				RigidBodyShapeType = 0xA8,
				RigidBodyShapeIndex = 0xAA,
				RigidBodyMass = 0xB0,
				RigidBodyCenterOfMass = 0x60,
				RigidBodyInertiaX = 0x70,
				RigidBodyInertiaY = 0x80,
				RigidBodyInertiaZ = 0x90,
				Materials = 0x68,
				MaterialSize = 0x10,
				MaterialGlobalName = 0x08,
				MaterialPhantomType = 0x0C,
				ShapeMaterialIndexIsByte = true,
				Spheres = 0x74,
				SphereSize = 0xB0,
				SphereTranslation = 0xA0,
				Pills = 0x8C,
				Boxes = 0x98,
				Polyhedra = 0xB0,
				PolyhedronSize = 0xB0,
				FourVectors = 0xBC,
				Lists = 0xE0,
				ListSize = 0x90,
				ListShapes = 0xEC,
				Mopps = 0xF8,
				MoppSize = 0x80,
				MoppChildShapeType = 0x58,
				MoppChildShapeIndex = 0x5A,
				Hinges = 0x118,
				Ragdolls = 0x124,
				Regions = 0x130,
				Nodes = 0x13C,
				LimitedHinges = 0x160,
				BallAndSocket = 0x16C,
				StiffSprings = 0x178,
				Prismatics = 0x184,
				Phantoms = 0x190,
			},
			RasterizerGlobals = Tags.RasterizerGlobalsOffsets.OdstAndReach,
		},
	};

	// ODST's tags are Halo 3's from one branch earlier plus its own additions: the same fields, shifted at a few places per tag (docs/odst/README.md).
	static Gen3Game Odst( Gen3Offsets offsets ) => Halo3 with
	{
		Ident = "halo3odst",
		Title = "Halo 3: ODST",
		DllName = "halo3odst.dll",
		Layouts = new OdstTagLayouts( Halo3.Layouts, offsets ),
		Offsets = offsets,
	};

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
			ArgDevices = new( Tags.PlacementKind.Terminal, "arg device", 0x184, 0xB8, 0x190, true, -1, Tags.ObjectType.Terminal, "argd" ),
			MapVariantPalettes = [.. h3.Scenario.MapVariantPalettes.Select( p => (p.Name, Scenario( p.Block )) )],
			PlayerStartingLocations = 0x280,
			PlayerStartingLocationSize = 0x1C,
			PlayerStartingLocationIsInsertionPoint = true,
			PlayerStartingLocationHasSurvivalType = true,
			TriggerVolumes = 0x28C,
			TriggerVolumeSize = 0x7C,
			TriggerVolumeBox = 0x10,
			TriggerVolumeKillIndex = 0x78,
			TriggerVolumeHasType = true,
			TriggerVolumePrismSize = SectorVolume.OdstPrismSize,
			SoftCeilingMetadata = 0x268,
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
			AtmospherePalette = 0x530,
			CameraFxPalette = 0x53C,
			ClusterData = 0x548,
			EditorFolders = 0x654,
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
			TagResources = 0x380,
			InstancedDefinitionSize = 0xB8,
			InstancedDefinitionMesh = 0xB0,
			InstancedDefinitionCompression = 0xB2,
		};

		return h3 with
		{
			Scenario = scenario,
			StructureBsp = bsp,
			// The sbsp's render and decorator geometry sit 0xC earlier like the rest of it.
			RenderGeometry = h3.RenderGeometry with { StructureBspOffset = 0x2E4, StructureBspDecoratorOffset = 0x1CC },

			// sncl: entries are 0xC0 with a field inserted at 0x10, so the distances and gains sit 4 bytes later than Halo 3's.
			SoundClasses = h3.SoundClasses with { ClassSize = 0xC0, DontPlayDistance = 0x38, AttackDistance = 0x3C, MinimumDistance = 0x40, MaximumDistance = 0x44, GainMin = 0x48, GainMax = 0x4C },

			// ugh!: a pitch range distances block at 0x34 moves the rest +0xC; pitch range parameters gain a distance index before the bounds.
			SoundGestalt = h3.SoundGestalt with
			{
				PitchRangeParametersBlock = 0x40,
				PitchRangeParameterSize = 0x10,
				PitchRangeParameterBendBounds = 0x04,
				PitchRangeParameterMaxGainBounds = 0x08,
				PitchRangesBlock = 0x4C,
				PermutationsBlock = 0x58,
			},

			// lsnd tracks: fade modes after the fade in and fade out durations.
			LoopingSound = h3.LoopingSound with
			{
				TrackSize = 0xA0,
				TrackFadeOutDuration = 0x14,
				TrackStart = 0x1C,
				TrackLoop = 0x2C,
				TrackEnd = 0x3C,
				TrackAlternateLoop = 0x4C,
				TrackAlternateEnd = 0x5C,
			},

			// Object attachments gain a flags field at the start; the scnr structure acoustics palette and sbsp clusters move with their tags.
			SoundPlacements = h3.SoundPlacements with
			{
				AttachmentSize = 0x24,
				AttachmentType = 0x4,
				AttachmentMarker = 0x14,
				AttachmentChangeColor = 0x18,
				AttachmentChangeColorIsByte = true,
				AttachmentPrimaryScale = 0x1C,
				AttachmentSecondaryScale = 0x20,
				AcousticsBlock = 0x500,
				AcousticsSize = 0x58,
				AcousticsBackgroundSound = 0x20,
				AcousticsInsideSound = 0x30,
			},

			// hlmt: variants gained a dialogue reference and character filter before their regions; a region sort block at 0x70 moves the rest +0xC, unknown targets at 0xAC another +0xC.
			Model = h3.Model with
			{
				VariantSize = 0x48,
				VariantRegions = 0x2C,
				VariantObjects = 0x38,
				VariantInstanceGroup = 0x44,
				Materials = 0x88,
				DamageInfo = 0x94,
			},

			// Objects gained a simulation interpolation reference at 0xF8; units grenade aiming fields before the grenade velocity; bipeds ragdoll, camera height, movement gate and aim offset fields; weapons a ready animation scale before the stow anchor.
			Object = h3.Object with
			{
				ObjectShifts = [(0xF8, 0x10)],
				WeaponShifts = [(0xF8, 0x10), (0x4D8, 0x14)],
				UnitShifts = [(0xF8, 0x10), (0x238, 0x20)],
				BipedShifts = [(0xF8, 0x10), (0x238, 0x20), (0x2C8, 0x28), (0x2EC, 0x2C), (0x2F0, 0x30), (0x324, 0x34), (0x328, 0x38), (0x33C, 0x68)],
			},

			// matg: the AI globals became a reference after a deprecated block (+0x10), and a shield boost block sits before the materials (+0x1C).
			Globals = h3.Globals with
			{
				Shifts = [(0x3EC, 0x10), (0x464, 0x1C)],
				PlayerInformationSize = 0xC4,
				PlayerInformationBinoculars = 0x88,
				MaterialSize = 0x178,
			},

			// Every render method's postprocess texture lost a comparison function and a padding byte.
			RenderMethod = h3.RenderMethod with
			{
				TextureSize = 0x18,
				TextureExternMode = 0x14,
				TextureTransform = 0x15,
			},

			// effe emitters gained a custom emitter points reference at 0x8.
			Effect = h3.Effect with
			{
				EmitterSize = 0x2EC,
				EmitterShifts = [(0x8, 0x10)],
				BeamSize = 0x1F4,
				ContrailSize = 0x258,
				LightVolumeSize = 0x168,
			},

			// sefc: global flags before the screen effects; each gained a delay before its lifetime and an object falloff before its exposure boost.
			ScreenEffect = h3.ScreenEffect with
			{
				Block = 0x4,
				Size = 0xE8,
				Shifts = [(0x1C, 0x4), (0x48, 0x20)],
			},

			CameraFx = h3.CameraFx with { Size = 0xE4 },
			RasterizerGlobals = Tags.RasterizerGlobalsOffsets.OdstAndReach,
			// chdt: state data gained skull, survival and PDA state before the unit masks, render data texture coordinates at the end; chgd has one ODST palette row; the unit HUD is the ODST's.
			Hud = h3.Hud with
			{
				StateSize = 0x3C,
				StateUnitShift = 0x10,
				StatePda = 0x20,
				RenderSize = 0x48,
				GlobalsRowSize = 0x1FC,
				UnitHud = @"ui\chud\odst_recon",
			},
			// jmad: an animation's effect events carry 4 more bytes (checked on all 11 maps).
			AnimationGraph = h3.AnimationGraph with { EffectEventSize = 0xC },
			// lens: no occlusion reflection index; reflections are the older 0x30 element with radius and brightness bounds and no bitmap override, axis offset or scale curves.
			LensFlare = h3.LensFlare with
			{
				Shifts = [(0x8, -0x4)],
				ReflectionSize = 0x30,
				ReflectionBitmapIndex = 0x4,
				ReflectionBitmapOverride = -1,
				ReflectionRotationOffset = 0x8,
				ReflectionAxisOffset = -1,
				ReflectionColor = 0x20,
				ReflectionModulationFactor = 0x1C,
				ReflectionTintPower = 0x2C,
				ReflectionCurves = false,
				ReflectionRadius = 0x10,
				ReflectionScaleX = -1,
				ReflectionScaleY = -1,
				ReflectionBrightness = 0x18,
			},
			// vmdx: ODST vision mode references on rasg and scnr.
			VisionMode = h3.VisionMode with
			{
				RasterizerDefault = 0x88,
				ScenarioEffect = 0x7B4,
				ScenarioVisionMode = 0x7D4,
				ScenarioScavengerHunt = 0x7F0,
			},
		};

	}

	// Halo 3, ODST or Reach by mount ident, or null.
	// Idents typed in the inspector may differ in case.
	public static Gen3Game For( string ident ) => ident?.ToLowerInvariant() switch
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
