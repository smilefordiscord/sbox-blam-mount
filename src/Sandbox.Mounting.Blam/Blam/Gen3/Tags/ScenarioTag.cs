using System;
using System.Collections.Generic;
using System.Linq;

namespace Blam.Gen3.Tags;

// Inside the namespace so these win over s&box's global vector types when this compiles into the mount.
using Quaternion = System.Numerics.Quaternion;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;
using Vector4 = System.Numerics.Vector4;

// The scenario's placement blocks, in scnr order.
public enum PlacementKind
{
	Scenery,
	Biped,
	Vehicle,
	Equipment,
	Weapon,
	Machine,
	Terminal,
	Control,
	SoundScenery,
	Giant,
	EffectScenery,
	LightVolume,
	Crate,
}

// Where a placement block and its palette are in the scnr: element size, whether elements carry a variant (+0x54), the offset of their multiplayer properties (-1 none), the object type (null for light volumes, whose palette is light tags).
public sealed record PlacementBlock( PlacementKind Kind, string Name, int Block, int Size, int Palette, bool HasVariant, int Multiplayer, ObjectType? Type, string Group );

// A placement's multiplayer properties (0x34 in Halo 3, 0x58 in Reach). Boundary is width or radius, box length, positive height, negative height.
public sealed record PlacementMultiplayer( int Symmetry, GameEngines GameEngines, int Team, int SpawnOrder, int QuotaMin, int QuotaMax, int SpawnFlags, short SpawnTime, short AbandonTime,
	int BoundaryShape, int TeleporterChannel, Vector4 Boundary, float RespawnWeight )
{
	public const int NeutralTeam = 8;

	internal string MegaloLabelValue { get; init; }
	internal string LocationNameValue { get; init; }
	internal bool HasReachFlags { get; init; }

	// Reach Megalo label (32-byte ASCII string at +0x00), or null on Halo 3 and ODST.
	public string MegaloLabel() => MegaloLabelValue;

	// Reach HUD callout location string id (+0x44), or null.
	public string LocationName() => LocationNameValue;

	// Reach SpawnFlags bit 2 (0x04): hidden unless the active Megalo game variant requires this label.
	public bool HideUnlessMegaloRequired() => HasReachFlags && (SpawnFlags & 0x04) != 0;
}

// An object placed in the scenario. ChangeColors are the placement's four colours (RGB 0..1, used where ActiveChangeColors has their bit), null for blocks without them; DevicePosition is where a device starts (0 closed, 1 open, as its position animation shows it: reversed devices already turned round), -1 for other objects.
// Angles are yaw, pitch, roll in radians; ObjectId is the u32 unique id, i16 origin BSP, u8 object type, u8 source (little endian); BspMask is the BSPs it's placed with.
// Parent is the object name index of what it's attached to (-1 none), at the parent's ParentMarker with its own ConnectionMarker there; AttachedRotation is its world rotation once attached (its Position then too), and Sky the scenario sky its chain of parents ends on (-1 none).
public sealed record ScenarioPlacement( PlacementKind Kind, int Index, TagEntry Object, string Name, uint Flags, Vector3 Position, Vector3 Angles, float Scale, ulong ObjectId,
	int BspPolicy, ushort ManualBsps, ushort BspMask, string Variant, uint ActiveChangeColors, PlacementMultiplayer Multiplayer,
	Vector3[] ChangeColors = null, float DevicePosition = -1 )
{
	public int NameIndex { get; init; } = -1;
	public int Parent { get; init; } = -1;
	public string ParentMarker { get; init; }
	public string ConnectionMarker { get; init; }
	public Quaternion? AttachedRotation { get; init; }
	public int Sky { get; init; } = -1;

	public bool IsAttached => AttachedRotation is not null;

	// Attached to a parent the scenario doesn't place (Standoff's lights of a deleted dish_02): Halo has nothing to hang it on.
	public bool Orphaned => Parent >= 0 && AttachedRotation is null;

	// Whether it's a device (machine, control, terminal), whose DevicePosition is set.
	public bool IsDevice => DevicePosition >= 0;

	public uint UniqueId => (uint)ObjectId;
	public int OriginBsp => (short)(ObjectId >> 32);
	public int IdType => (byte)(ObjectId >> 48);

	// 0 structure, 1 editor, 2 dynamic, 3 legacy, 4 sky, 5 parent.
	public int Source => (byte)(ObjectId >> 56);

	internal uint NeverPlacedMask { get; init; } = 8;
	internal int EditorFolderIndex { get; init; } = -1;
	internal int DevicePositionGroupIndex { get; init; } = -1;
	internal bool DeviceReversedFlag { get; init; }

	// Editor folder index (-1 for none), stored as a method so tag snapshots stay unchanged.
	public int EditorFolder() => EditorFolderIndex;
	public int DevicePositionGroup() => DevicePositionGroupIndex;
	public bool DeviceReversed() => DeviceReversedFlag;

	// Only scripts create it.
	public bool NotAutomatically => (Flags & 1) != 0;
	public bool NeverPlaced => (Flags & NeverPlacedMask) != 0;

	// Whether it's placed with a BSP; objects without an attach mask go with every BSP.
	public bool InBsp( int bsp ) => BspMask == 0 || (BspMask >> bsp & 1) != 0;

	// Computes Halo's orthonormal forward and up basis vectors from yaw, pitch and roll radians.
	internal static (Vector3 Forward, Vector3 Up) BasisFromAngles( Vector3 angles )
	{
		var (sy, cy) = MathF.SinCos( angles.X );
		var (sp, cp) = MathF.SinCos( angles.Y );
		var (sr, cr) = MathF.SinCos( angles.Z );
		return (new Vector3( cy * cp, sy * cr - cy * sp * sr, cy * sp * cr + sy * sr ), new Vector3( -sp, -cp * sr, cp * cr ));
	}

	// About the world's Z by the yaw, then its Y by the pitch (positive raises the nose), then its X by the roll: Halo 2's rule (assumed for Halo 3, see scenario.md §10).
	public Vector3 Forward => AttachedRotation is { } attached ? Vector3.Transform( Vector3.UnitX, attached ) : BasisFromAngles( Angles ).Forward;

	public Vector3 Up => AttachedRotation is { } attached ? Vector3.Transform( Vector3.UnitZ, attached ) : BasisFromAngles( Angles ).Up;

	public Vector3 Left => Vector3.Cross( Up, Forward );

	public Quaternion Orientation
	{
		get
		{
			if ( AttachedRotation is { } attached )
				return attached;
			var f = Forward;
			var l = Left;
			var u = Up;
			var basis = new System.Numerics.Matrix4x4( f.X, f.Y, f.Z, 0, l.X, l.Y, l.Z, 0, u.X, u.Y, u.Z, 0, 0, 0, 0, 1 );
			return Quaternion.Normalize( Quaternion.CreateFromRotationMatrix( basis ) );
		}
	}

	// A point in object space (world units) placed in the world.
	public Vector3 Transform( Vector3 local ) => Position + Scale * (local.X * Forward + local.Y * Left + local.Z * Up);

	// The same number in [0, 1) every time for this placement, for the permutations Halo picks at random.
	public float Random( int salt ) => StableRandom.At( Position, 0x4833 + salt );

	public override string ToString() => $"{Kind} {Index} {Object}";
}

// Reach sky scrolling cloud shadow parameters (scnr sky +0x10..0x2B).
public readonly record struct SkyClouds( float Scale, float Speed, float Direction, TagEntry Texture )
{
	// Projects Halo world coordinates along the sun direction onto z = 0 and scrolls UV by direction and speed.
	internal (Vector4 Row0, Vector4 Row1) Projection( Vector3 sunDirection, float timeSeconds )
	{
		var scale = MathF.Max( 1f, Scale );
		var invScale = 1f / scale;
		var invSunZ = MathF.Abs( sunDirection.Z ) > 1e-4f
			? 1f / sunDirection.Z
			: (sunDirection.Z == 0f ? 0f : MathF.CopySign( 10000f, sunDirection.Z ));
		var radians = Direction * (MathF.PI / 180f);
		var (sin, cos) = MathF.SinCos( radians );
		var travel = timeSeconds * Speed * invScale;
		return (
			new Vector4( invScale, 0f, -invScale * sunDirection.X * invSunZ, cos * travel ),
			new Vector4( 0f, invScale, -invScale * sunDirection.Y * invSunZ, sin * travel )
		);
	}
}

// A sky: a scenery object around the level, shown with the BSPs in its mask.
public sealed record ScenarioSky( TagEntry Object, int NameIndex, ushort BspMask )
{
	internal SkyClouds? CloudsData { get; init; }

	public bool InBsp( int bsp ) => BspMask == 0 || (BspMask >> bsp & 1) != 0;
	public SkyClouds? Clouds() => CloudsData;
}

// BSPs loaded together. Multiplayer maps have one, holding their one BSP (or active non-hidden BSPs in Reach).
public sealed record ZoneSet( string Name, int PvsIndex, uint Flags, uint BspMask, uint RequiredDesignerZones, uint ForbiddenDesignerZones, uint CinematicZones )
{
	internal uint DesignMaskValue { get; init; }
	internal uint AuthoredBspMaskValue { get; init; }

	// Reach runtime structure design bitmask (scnr zone set +0x118), or 0 on Halo 3 and ODST.
	public uint DesignMask() => DesignMaskValue;

	// Authored BSP mask before runtime clamping (+0x10C in Reach; equals BspMask on Halo 3 and ODST).
	public uint AuthoredBspMask() => AuthoredBspMaskValue != 0 ? AuthoredBspMaskValue : BspMask;
}

public sealed record PlayerStartingLocation( Vector3 Position, float Facing, float Pitch, int Bsp, int CampaignPlayerType );

// An entry of a Forge (map variant) palette: what may be placed, how many and at what price.
public sealed record MapVariantPaletteEntry( TagEntry Object, string DisplayName, int MaximumAllowed, float Price );

// Rotation is a unit quaternion (x, y, z, w); dead entries (zero quaternion, scale 0) are left out.
public sealed record ScenarioDecal( TagEntry Decal, int Bsp, Quaternion Rotation, Vector3 Position, float Scale )
{
	internal float? ScaleYValue { get; init; }

	// Anisotropic 2D scale (Reach stores point2 at +0x20; Halo 3 and ODST repeat uniform Scale).
	public Vector2 Scale2D() => new( Scale, ScaleYValue ?? Scale );
}

// Where a game keeps the scenario (scnr) blocks the readers use; Halo 3's by default.
public sealed record ScenarioOffsets
{
	public int CampaignId { get; init; } = 0x8;
	public int MapId { get; init; } = 0xC;
	public int SandboxBudget { get; init; } = 0x14;
	public int StructureBsps { get; init; } = 0x18;
	public int StructureBspSize { get; init; } = 0x6C;
	public int StructureBspDesign { get; init; } = 0x10;
	public int StructureBspLightingInfo { get; init; } = -1;
	public int StructureBspDefaultSky { get; init; } = 0x42;
	public int StructureBspCubemaps { get; init; } = 0x48;
	public int StructureDesigns { get; init; } = -1;
	public int StructureDesignSize { get; init; } = 0x20;
	public int LightmapDataReferenceSize { get; init; } = 0x10;

	public int Skies { get; init; } = 0x34;
	public int SkySize { get; init; } = 0x14;
	public int SkyNameIndex { get; init; } = 0x10;
	public int SkyBspMask { get; init; } = 0x12;
	public int SkyCloudParams { get; init; } = -1;

	public int PotentiallyVisibleSets { get; init; } = 0x40;
	public int PvsStructureSize { get; init; } = 0x54;
	public bool PvsDenseBsps { get; init; }

	public int ZoneSets { get; init; } = 0x58;
	public int ZoneSetSize { get; init; } = 0x28;
	public int ZoneSetPvsIndex { get; init; } = 0x4;
	public int ZoneSetFlags { get; init; } = 0x8;
	public int ZoneSetAuthoredBspMask { get; init; } = 0xC;
	public int ZoneSetBspMask { get; init; } = 0xC;
	public int ZoneSetDesignMask { get; init; } = -1;
	public int ZoneSetRequiredDesignerZones { get; init; } = 0x10;
	public int ZoneSetForbiddenDesignerZones { get; init; } = 0x14;
	public int ZoneSetCinematicZones { get; init; } = 0x18;

	public int ObjectNames { get; init; } = 0xA8;
	public int ObjectNameSize { get; init; } = 0x24;
	public bool ObjectNameIsStringId { get; init; }

	public int DeviceGroups { get; init; } = 0x12C;
	public int DeviceGroupSize { get; init; } = 0x28;

	// Placement common header and per-block offsets.
	public uint PlacementNeverPlacedMask { get; init; } = 0x8;
	public int PlacementBspPolicy { get; init; } = 0x40;
	public int PlacementManualBsps { get; init; } = 0x32;
	public int PlacementObjectId { get; init; } = 0x38;
	public int PlacementEditorFolder { get; init; } = 0x42;
	public int PlacementParent { get; init; } = 0x46;
	public int PlacementParentMarker { get; init; } = 0x48;
	public int PlacementConnectionMarker { get; init; } = 0x4C;
	public int PlacementBspMask { get; init; } = 0x50;
	public int PlacementVariant { get; init; } = 0x54;
	public int PlacementActiveChangeColors { get; init; } = 0x58;
	public bool PlacementActiveChangeColorsIsByte { get; init; }
	public int PlacementChangeColors { get; init; } = 0x5C;
	public int PlacementDevicePowerGroup { get; init; } = 0x6C;
	public int PlacementDevicePositionGroup { get; init; } = 0x6E;
	public int PlacementDeviceFlags { get; init; } = 0x70;
	public int PlacementDeviceSpecificFlags { get; init; } = 0x74;
	public bool PlacementMultiplayerIsReach { get; init; }

	public IReadOnlyList<PlacementBlock> Placements { get; init; } =
	[
		new( PlacementKind.Scenery, "scenery", 0x0B4, 0xB4, 0x0C0, true, 0x80, ObjectType.Scenery, "scen" ),
		new( PlacementKind.Biped, "biped", 0x0CC, 0x74, 0x0D8, true, -1, ObjectType.Biped, "bipd" ),
		new( PlacementKind.Vehicle, "vehicle", 0x0E4, 0xA8, 0x0F0, true, 0x74, ObjectType.Vehicle, "vehi" ),
		new( PlacementKind.Equipment, "equipment", 0x0FC, 0x8C, 0x108, false, 0x58, ObjectType.Equipment, "eqip" ),
		new( PlacementKind.Weapon, "weapon", 0x114, 0xA8, 0x120, true, 0x74, ObjectType.Weapon, "weap" ),
		new( PlacementKind.Machine, "machine", 0x138, 0x88, 0x144, true, -1, ObjectType.Machine, "mach" ),
		new( PlacementKind.Terminal, "terminal", 0x150, 0x78, 0x15C, true, -1, ObjectType.Terminal, "term" ),
		new( PlacementKind.Control, "control", 0x168, 0x78, 0x174, true, -1, ObjectType.Control, "ctrl" ),
		new( PlacementKind.SoundScenery, "sound scenery", 0x180, 0x70, 0x18C, false, -1, ObjectType.SoundScenery, "ssce" ),
		new( PlacementKind.Giant, "giant", 0x198, 0x84, 0x1A4, true, -1, ObjectType.Giant, "gint" ),
		new( PlacementKind.EffectScenery, "effect scenery", 0x1B0, 0x54, 0x1BC, false, -1, ObjectType.EffectScenery, "efsc" ),
		new( PlacementKind.LightVolume, "light volume", 0x1C8, 0x8C, 0x1D4, false, -1, null, "ligh" ),
		new( PlacementKind.Crate, "crate", 0x5BC, 0xB0, 0x5C8, true, 0x7C, ObjectType.Crate, "bloc" ),
	];

	// ODST alternate-reality devices (argd: Mombasa Streets audio-log kiosks and payphones); null on Halo 3 and Reach.
	public PlacementBlock ArgDevices { get; init; }

	public IReadOnlyList<(string Name, int Block)> MapVariantPalettes { get; init; } =
		[("vehicle", 0x1E0), ("weapon", 0x1EC), ("equipment", 0x1F8), ("scenery", 0x204), ("teleporter", 0x210), ("goal", 0x21C), ("spawner", 0x228)];
	public int MapVariantPaletteCategories { get; init; } = -1;

	public int PlayerStartingLocations { get; init; } = 0x24C;
	public int PlayerStartingLocationSize { get; init; } = 0x18;
	public bool PlayerStartingLocationIsInsertionPoint { get; init; }
	// ODST stores 0 for campaign and 1 for Firefight at +0x16.
	public bool PlayerStartingLocationHasSurvivalType { get; init; }

	// Trigger volumes: the element, where its forward, up, position and extents start, its kill trigger index, and sector prism element size (0x50 ODST, 0x70 Reach).
	public int TriggerVolumes { get; init; } = 0x258;
	public int TriggerVolumeSize { get; init; } = 0x44;
	public int TriggerVolumeBox { get; init; } = 0xC;
	public int TriggerVolumeKillIndex { get; init; } = 0x40;
	public bool TriggerVolumeHasType { get; init; }
	public int TriggerVolumePrismSize { get; init; } = SectorVolume.ReachPrismSize;

	internal int SoftCeilingMetadata { get; init; } = 0x234;
	internal int AtmosphereDumplings { get; init; } = -1;

	public int ZoneSetSwitchVolumes { get; init; } = 0x270;
	public int ZoneSetSwitchVolumeSize { get; init; } = 0x8;
	public int Decals { get; init; } = 0x348;
	public int DecalSize { get; init; } = 0x24;
	public bool DecalBspIsMask { get; init; }
	public int DecalPalette { get; init; } = 0x354;
	public int ScriptStrings { get; init; } = 0x3D8;
	public int Scripts { get; init; } = 0x3EC;
	public int ScriptSize { get; init; } = 0x34;
	public bool ScriptNameIsStringId { get; init; }
	public bool ScriptHasFreeSlots { get; init; }
	public int ScriptGlobals { get; init; } = 0x3F8;
	public int CutsceneFlags { get; init; } = 0x428;
	public int CutsceneFlagSize { get; init; } = 0x1C;
	public int CutsceneFlagName { get; init; } = 0x0;
	public int CutsceneFlagPosition { get; init; } = 0x4;
	public int CutsceneFlagYaw { get; init; } = 0x10;
	public int CutsceneFlagPitch { get; init; } = 0x14;
	public int KillTriggers { get; init; } = 0x484;
	public int KillTriggerSize { get; init; } = 0x2;
	public int SafeZoneTriggers { get; init; } = 0x490;
	public int SafeZoneTriggerSize { get; init; } = 0x2;
	public int SoftCeilings { get; init; } = 0x10;
	public int WaterGroups { get; init; } = 0x28;
	public int WaterInstances { get; init; } = 0x34;
	public int WaterInstanceSize { get; init; } = 0x2C;
	public int WaterInstancePlanes { get; init; } = 0x14;
	public int WaterInstanceFogColor { get; init; } = -1;
	public int WaterInstanceFogMurkiness { get; init; } = -1;
	// Structure design (sddt) instanced rain-blocker geometry and instances (Reach), -1 where absent.
	public int DesignRenderGeometry { get; init; } = -1;
	public int DesignInstancedDefinitions { get; init; } = -1;
	public int DesignInstancedInstances { get; init; } = -1;
	public int DesignInstancedInstanceSize { get; init; } = 0xA0;
	public int ScriptExpressions { get; init; } = 0x49C;
	public int AtmospherePalette { get; init; } = 0x4F0;
	public int AtmospherePaletteSize { get; init; } = 0x8;
	public int CameraFxPalette { get; init; } = 0x4FC;
	public int WeatherPalette { get; init; } = -1;
	public int ClusterData { get; init; } = 0x508;
	public int ClusterDataSize { get; init; } = 0x68;
	public int ClusterDataAtmosphere { get; init; } = 0x50;
	public int ClusterDataCameraFx { get; init; } = 0x5C;
	public int EditorFolders { get; init; } = 0x614;
	public int CameraFx { get; init; } = 0x660;
	public int ScreenEffect { get; init; } = 0x670;
	public int AmbientOcclusion { get; init; } = -1;
	public int SkyParameters { get; init; } = 0x680;
	// Halo 3 and ODST skya atmosphere settings block (0xA4 each), or -1 where the game split fog and rain out of skya (Reach).
	public int SkyParametersSettings { get; init; } = 0x34;
	public int AtmosphereGlobals { get; init; } = -1;
	public int GlobalLighting { get; init; } = 0x690;
	public int Lightmap { get; init; } = 0x6AC;
	public int SoftSurfaces { get; init; } = 0x738;
	public int Cubemaps { get; init; } = 0x744;
	public int CubemapSize { get; init; } = 0x10;
	public int CubemapPosition { get; init; } = 0x0;

	// Reach's sLdT lists one Lbsp per BSP in BSP order, placeholders included.
	public bool LightmapBspsInOrder { get; init; }

	public PlacementBlock Placement( PlacementKind kind ) => Placements.First( b => b.Kind == kind );
}

// The parts of a Halo 3 scenario (scnr) that place things: placements and their palettes, skies, zone sets, player starts, multiplayer palettes.
public sealed class ScenarioTag
{
	// The scenario's maximum sink depth (world units) for a soft-surface sink class (soft surfaces: one element of six floats), or 0 without one.
	public static float SoftSurfaceMaximumSink( CacheFile cache, int sinkClass )
	{
		if ( cache is null || (uint)sinkClass >= 6 )
			return 0f;
		var block = cache.Scenario?.Data.Block( cache.Game.Offsets.Scenario.SoftSurfaces, 0x18 );
		return block is { Count: > 0 } ? Math.Max( 0f, block[0].F32( sinkClass * 4 ) ) : 0f;
	}

	public TagEntry Tag { get; }

	// 0 solo, 1 multiplayer.
	public int Type { get; }
	public int CampaignId { get; }
	public int MapId { get; }
	public float SandboxBudget { get; }

	public int StructureBspCount { get; }

	// Per structure BSP (scnr BSP element +0x42), -1 for none: then the skies' BSP masks decide.
	public IReadOnlyList<int> StructureBspDefaultSkies { get; }
	public IReadOnlyList<ScenarioSky> Skies { get; }
	public IReadOnlyList<ZoneSet> ZoneSets { get; }
	public IReadOnlyList<string> ObjectNames { get; }

	// Device groups' initial values (name, then the f32 initial value at +0x20).
	public IReadOnlyList<float> DeviceGroupValues { get; }

	// Per kind, the palette's tags (null for empty entries).
	public IReadOnlyDictionary<PlacementKind, IReadOnlyList<TagEntry>> Palettes { get; }

	// Every element of every placement block, in block order, empty ones (palette index -1) included.
	public IReadOnlyList<ScenarioPlacement> Placements { get; }

	public IReadOnlyList<PlayerStartingLocation> PlayerStartingLocations { get; }
	public IReadOnlyDictionary<string, IReadOnlyList<MapVariantPaletteEntry>> MapVariantPalettes { get; }
	public IReadOnlyList<ScenarioDecal> Decals { get; }

	public TagEntry SkyParameters { get; }
	public TagEntry GlobalLighting { get; }
	public TagEntry Lightmaps { get; }

	public bool IsMultiplayer => Type == 1;

	readonly ushort _flags;
	readonly IReadOnlyList<TagEntry> _structureDesigns;
	readonly IReadOnlyList<string> _deviceGroupNames;
	readonly IReadOnlyList<string> _editorFolders;
	readonly int[] _editorFolderParents;
	readonly TagEntry _atmosphereGlobals;
	readonly TagEntry _ambientOcclusion;
	readonly TagEntry _cameraFx;
	readonly TagEntry _screenEffect;
	readonly IReadOnlyList<(string Name, TagEntry Fog)> _fogPalette;
	readonly IReadOnlyList<(string Name, TagEntry Weather)> _weatherPalette;
	readonly IReadOnlyList<ScenarioPlacement> _argDevices;

	// Scenario header flags (+0x2); bit 13 (0x2000) marks Reach Firefight (Survival).
	public ushort ScenarioFlags() => _flags;
	public bool IsSurvival() => (_flags & 0x2000) != 0;

	// Structure design (sddt) tags: scnr +0x5C on Reach, or each BSP element's +0x10 reference on Halo 3 and ODST.
	public IReadOnlyList<TagEntry> StructureDesigns() => _structureDesigns;

	// Device group names and editor folder names (methods so Tier 2 tag snapshots stay unchanged).
	public IReadOnlyList<string> DeviceGroupNames() => _deviceGroupNames;
	public IReadOnlyList<string> EditorFolders() => _editorFolders;

	// The editor folder name of a placement, or null when unassigned.
	public string FolderOf( ScenarioPlacement placement )
	{
		var index = placement?.EditorFolder() ?? -1;
		return index >= 0 && index < _editorFolders.Count ? _editorFolders[index] : null;
	}

	// Whether a placement sits in the named editor folder or one of its descendants.
	public bool InFolder( ScenarioPlacement placement, string folderName )
	{
		if ( string.IsNullOrEmpty( folderName ) || placement is null )
			return false;
		var index = placement.EditorFolder();
		for ( var depth = 0; depth < 32 && index >= 0 && index < _editorFolders.Count; depth++ )
		{
			if ( string.Equals( _editorFolders[index], folderName, StringComparison.OrdinalIgnoreCase ) )
				return true;
			index = _editorFolderParents[index];
		}
		return false;
	}

	// Atmosphere and weather tag references (readers for atgf/fogg/rain come later).
	public TagEntry AtmosphereGlobals() => _atmosphereGlobals;
	public TagEntry AmbientOcclusion() => _ambientOcclusion;
	public TagEntry DefaultCameraFx() => _cameraFx;
	public TagEntry DefaultScreenEffect() => _screenEffect;
	public IReadOnlyList<(string Name, TagEntry Fog)> FogPalette() => _fogPalette;
	public IReadOnlyList<(string Name, TagEntry Weather)> WeatherPalette() => _weatherPalette;

	// ODST audio-log kiosk/payphone placements (argd), exposed as a method so Tier 2 tag snapshots stay unchanged.
	public IReadOnlyList<ScenarioPlacement> ArgDevices() => _argDevices;

	public ScenarioTag( TagEntry tag )
	{
		Tag = tag;
		var data = tag.Data;
		var at = tag.Cache.Game.Offsets.Scenario;

		// ODST keeps a sub type in the second byte.
		Type = data.U8( 0 );
		_flags = data.U16( 2 );
		CampaignId = data.I32( at.CampaignId );
		MapId = data.I32( at.MapId );
		SandboxBudget = data.F32( at.SandboxBudget );

		var bspBlock = data.Block( at.StructureBsps, at.StructureBspSize );
		StructureBspCount = bspBlock.Count;
		StructureBspDefaultSkies = bspBlock.Select( e => (int)e.I16( at.StructureBspDefaultSky ) ).ToList();

		_structureDesigns = at.StructureDesigns >= 0
			? data.Block( at.StructureDesigns, at.StructureDesignSize ).Select( e => e.Reference( 0 ) ).ToList()
			: at.StructureBspDesign >= 0
				? bspBlock.Select( e => e.Reference( at.StructureBspDesign ) ).ToList()
				: [];

		Skies = data.Block( at.Skies, at.SkySize ).Select( e =>
		{
			SkyClouds? clouds = null;
			if ( at.SkyCloudParams >= 0 )
			{
				var scale = e.F32( at.SkyCloudParams );
				var speed = e.F32( at.SkyCloudParams + 4 );
				var direction = e.F32( at.SkyCloudParams + 8 );
				var texture = e.Reference( at.SkyCloudParams + 0xC );
				if ( scale != 0 || speed != 0 || direction != 0 || texture is { Address: not 0 } )
					clouds = new SkyClouds( scale, speed, direction, texture );
			}
			return new ScenarioSky( e.Reference( 0 ), e.I16( at.SkyNameIndex ), e.U16( at.SkyBspMask ) ) { CloudsData = clouds };
		} ).ToList();

		ZoneSets = data.Block( at.ZoneSets, at.ZoneSetSize ).Select( e => new ZoneSet(
			e.StringId( 0 ),
			e.I32( at.ZoneSetPvsIndex ),
			e.U32( at.ZoneSetFlags ),
			e.U32( at.ZoneSetBspMask ),
			e.U32( at.ZoneSetRequiredDesignerZones ),
			e.U32( at.ZoneSetForbiddenDesignerZones ),
			e.U32( at.ZoneSetCinematicZones ) )
		{
			DesignMaskValue = at.ZoneSetDesignMask >= 0 ? e.U32( at.ZoneSetDesignMask ) : 0,
			AuthoredBspMaskValue = e.U32( at.ZoneSetAuthoredBspMask ),
		} ).ToList();

		ObjectNames = at.ObjectNameIsStringId
			? data.Block( at.ObjectNames, at.ObjectNameSize ).Select( e => e.StringId( 0 ) ?? "" ).ToList()
			: data.Block( at.ObjectNames, at.ObjectNameSize ).Select( e => CString( e.Bytes( 0, 32 ) ) ).ToList();

		var deviceGroups = data.Block( at.DeviceGroups, at.DeviceGroupSize );
		_deviceGroupNames = deviceGroups.Select( e => CString( e.Bytes( 0, 32 ) ) ).ToList();
		DeviceGroupValues = deviceGroups.Select( e => e.F32( 0x20 ) ).ToList();

		if ( at.EditorFolders >= 0 )
		{
			var folderBlock = data.Block( at.EditorFolders, 0x104 );
			var folderNames = new List<string>( folderBlock.Count );
			_editorFolderParents = new int[folderBlock.Count];
			for ( var i = 0; i < folderBlock.Count; i++ )
			{
				_editorFolderParents[i] = folderBlock[i].I32( 0 );
				folderNames.Add( CString( folderBlock[i].Bytes( 4, 256 ) ) );
			}
			_editorFolders = folderNames;
		}
		else
		{
			_editorFolders = [];
			_editorFolderParents = [];
		}

		var palettes = new Dictionary<PlacementKind, IReadOnlyList<TagEntry>>();
		var placements = new List<ScenarioPlacement>();
		foreach ( var block in at.Placements )
		{
			var palette = data.Block( block.Palette, 0x10 ).Select( e => e.Reference( 0 ) ).ToList();
			palettes[block.Kind] = palette;

			var elements = data.Block( block.Block, block.Size );
			for ( var i = 0; i < elements.Count; i++ )
				placements.Add( ReadPlacement( block, i, elements[i], palette, at ) );
		}

		Palettes = palettes;
		Placements = Attach( placements, at );

		if ( at.ArgDevices is { } argBlock )
		{
			var argPalette = data.Block( argBlock.Palette, 0x10 ).Select( e => e.Reference( 0 ) ).ToList();
			var argElements = data.Block( argBlock.Block, argBlock.Size );
			var argList = new List<ScenarioPlacement>( argElements.Count );
			for ( var i = 0; i < argElements.Count; i++ )
				argList.Add( ReadPlacement( argBlock, i, argElements[i], argPalette, at ) );
			_argDevices = Attach( argList, at );
		}
		else
		{
			_argDevices = [];
		}

		PlayerStartingLocations = data.Block( at.PlayerStartingLocations, at.PlayerStartingLocationSize )
			.Select( e => new PlayerStartingLocation( e.Vec3( 0 ), e.F32( 0xC ), e.F32( 0x10 ), e.I16( 0x14 ), e.U16( 0x16 ) ) )
			.ToList();

		if ( at.MapVariantPaletteCategories >= 0 )
		{
			var mapPalettes = new Dictionary<string, IReadOnlyList<MapVariantPaletteEntry>>();
			var categories = data.Block( at.MapVariantPaletteCategories, 0x14 );
			for ( var ci = 0; ci < categories.Count; ci++ )
			{
				var cat = categories[ci];
				var catName = cat.StringId( 0 );
				if ( string.IsNullOrEmpty( catName ) )
					catName = $"category_{ci}";
				var entries = mapPalettes.TryGetValue( catName, out var existing ) ? (List<MapVariantPaletteEntry>)existing : new List<MapVariantPaletteEntry>();
				foreach ( var entry in cat.Block( 0x8, 0x1C ) )
				{
					var entryName = entry.StringId( 0 );
					var maxAllowed = entry.I32( 0x10 );
					var price = (float)entry.I32( 0x14 );
					foreach ( var variant in entry.Block( 0x4, 0x18 ) )
					{
						var displayName = variant.StringId( 0 );
						entries.Add( new MapVariantPaletteEntry( variant.Reference( 4 ), string.IsNullOrEmpty( displayName ) ? entryName : displayName, maxAllowed, price ) );
					}
				}
				mapPalettes[catName] = entries;
			}
			MapVariantPalettes = mapPalettes;
		}
		else
		{
			MapVariantPalettes = at.MapVariantPalettes.ToDictionary( b => b.Name, b => (IReadOnlyList<MapVariantPaletteEntry>)data.Block( b.Block, 0x1C )
				.Select( e => new MapVariantPaletteEntry( e.Reference( 0 ), e.StringId( 0x10 ), e.I32( 0x14 ), e.F32( 0x18 ) ) ).ToList() );
		}

		var decalPalette = data.Block( at.DecalPalette, 0x10 ).Select( e => e.Reference( 0 ) ).ToList();
		Decals = at.DecalBspIsMask
			? data.Block( at.Decals, at.DecalSize )
				.Where( e => e.F32( 0x20 ) != 0 || e.F32( 0x24 ) != 0 || e.Vec4( 4 ) != Vector4.Zero )
				.Select( e => new ScenarioDecal( At( decalPalette, e.I16( 0 ) ), e.U16( 2 ), new Quaternion( e.F32( 4 ), e.F32( 8 ), e.F32( 0xC ), e.F32( 0x10 ) ), e.Vec3( 0x14 ), e.F32( 0x20 ) ) { ScaleYValue = e.F32( 0x24 ) } )
				.ToList()
			: data.Block( at.Decals, at.DecalSize )
				.Where( e => e.F32( 0x20 ) != 0 || e.Vec4( 4 ) != Vector4.Zero )
				.Select( e => new ScenarioDecal( At( decalPalette, e.I16( 0 ) ), e.I8( 2 ), new Quaternion( e.F32( 4 ), e.F32( 8 ), e.F32( 0xC ), e.F32( 0x10 ) ), e.Vec3( 0x14 ), e.F32( 0x20 ) ) )
				.ToList();

		SkyParameters = data.Reference( at.SkyParameters );
		GlobalLighting = data.Reference( at.GlobalLighting );
		Lightmaps = data.Reference( at.Lightmap );
		_atmosphereGlobals = at.AtmosphereGlobals >= 0 ? data.Reference( at.AtmosphereGlobals ) : null;
		_ambientOcclusion = at.AmbientOcclusion >= 0 ? data.Reference( at.AmbientOcclusion ) : null;
		_cameraFx = data.Reference( at.CameraFx );
		_screenEffect = data.Reference( at.ScreenEffect );
		_fogPalette = at.AtmospherePaletteSize >= 0x18
			? data.Block( at.AtmospherePalette, at.AtmospherePaletteSize ).Select( e => (e.StringId( 0 ) ?? "", e.Reference( 8 )) ).ToList()
			: [];
		_weatherPalette = at.WeatherPalette >= 0
			? data.Block( at.WeatherPalette, 0x14 ).Select( e => (e.StringId( 0 ) ?? "", e.Reference( 4 )) ).ToList()
			: [];
	}

	ScenarioPlacement ReadPlacement( PlacementBlock block, int index, TagView e, IReadOnlyList<TagEntry> palette, ScenarioOffsets at )
	{
		var nameIndex = e.I16( 2 );
		var scale = e.F32( 0x20 );
		PlacementMultiplayer multiplayer = null;
		if ( block.Multiplayer >= 0 )
		{
			var m = e.At( block.Multiplayer );
			multiplayer = at.PlacementMultiplayerIsReach
				? new PlacementMultiplayer( (int)m.U32( 0x20 ), (GameEngines)m.U8( 0x24 ), m.U8( 0x25 ), m.I8( 0x28 ), m.I8( 0x29 ), m.I8( 0x2A ), m.U8( 0x2B ), m.I16( 0x2C ), m.I16( 0x2E ),
					m.U8( 0x40 ), m.U8( 0x42 ), m.Vec4( 0x30 ), m.F32( 0x54 ) )
				{
					MegaloLabelValue = NullIfEmpty( CString( m.Bytes( 0, 32 ) ) ),
					LocationNameValue = NullIfEmpty( m.StringId( 0x44 ) ),
					HasReachFlags = true,
				}
				: new PlacementMultiplayer( (int)m.U32( 0 ), (GameEngines)m.U16( 4 ), m.U16( 6 ), m.I8( 8 ), m.I8( 9 ), m.I8( 0xA ), m.U8( 0xB ), m.I16( 0xC ), m.I16( 0xE ),
					m.U8( 0x11 ), m.I8( 0x12 ), m.Vec4( 0x20 ), m.F32( 0x30 ) );
		}

		var variant = block.HasVariant ? e.StringId( at.PlacementVariant ) : null;

		// Colours: color32 x4 at +0x5C in Halo 3 (+0x60 in Reach) (b, g, r, a bytes).
		Vector3[] colors = null;
		if ( block.HasVariant )
		{
			colors = new Vector3[4];
			for ( var k = 0; k < 4; k++ )
				colors[k] = new Vector3( e.U8( at.PlacementChangeColors + 4 * k + 2 ), e.U8( at.PlacementChangeColors + 4 * k + 1 ), e.U8( at.PlacementChangeColors + 4 * k ) ) / 255f;
		}

		// Device data (+0x6C in Halo 3, +0x70 in Reach): i16 power group, i16 position group, u32 flags (1 initially open, 2 initially off, 8 position reversed); a position group's initial value wins over the flag.
		var devicePosition = -1f;
		var devicePositionGroup = -1;
		var deviceReversed = false;
		if ( block.Kind is PlacementKind.Machine or PlacementKind.Control or PlacementKind.Terminal )
		{
			var flags = e.U32( at.PlacementDeviceFlags );
			var group = e.I16( at.PlacementDevicePositionGroup );
			devicePositionGroup = group;
			deviceReversed = (flags & 8) != 0;
			devicePosition = group >= 0 && group < DeviceGroupValues.Count ? DeviceGroupValues[group] : (flags & 1) != 0 ? 1 : 0;
			devicePosition = Math.Clamp( devicePosition, 0, 1 );
			if ( deviceReversed )
				devicePosition = 1 - devicePosition;
		}
		var activeChangeColors = !block.HasVariant ? 0u : at.PlacementActiveChangeColorsIsByte ? e.U8( at.PlacementActiveChangeColors ) : e.U32( at.PlacementActiveChangeColors );
		return new ScenarioPlacement(
			block.Kind, index, At( palette, e.I16( 0 ) ),
			nameIndex >= 0 && nameIndex < ObjectNames.Count ? ObjectNames[nameIndex] : null,
			e.U32( 4 ), e.Vec3( 8 ), e.Vec3( 0x14 ), scale > 0 ? scale : 1,
			(ulong)e.U32( at.PlacementObjectId ) | (ulong)e.U32( at.PlacementObjectId + 4 ) << 32,
			e.U8( at.PlacementBspPolicy ), e.U16( at.PlacementManualBsps ), e.U16( at.PlacementBspMask ),
			string.IsNullOrEmpty( variant ) ? null : variant,
			activeChangeColors,
			multiplayer, colors, devicePosition )
		{
			NameIndex = nameIndex,
			Parent = e.I16( at.PlacementParent ),
			ParentMarker = NullIfEmpty( e.StringId( at.PlacementParentMarker ) ),
			ConnectionMarker = NullIfEmpty( e.StringId( at.PlacementConnectionMarker ) ),
			NeverPlacedMask = at.PlacementNeverPlacedMask,
			EditorFolderIndex = at.PlacementEditorFolder >= 0 ? e.I16( at.PlacementEditorFolder ) : -1,
			DevicePositionGroupIndex = devicePositionGroup,
			DeviceReversedFlag = deviceReversed,
		};
	}

	static string NullIfEmpty( string s ) => string.IsNullOrEmpty( s ) ? null : s;

	// Objects attached to a parent (object datum +0x46 parent name, +0x48 its marker, +0x4C the child's connection marker) go where Halo attaches them: the child's connection marker (else its origin) on the parent's marker (else its origin), both models in their default pose.
	// The position the placement stores is stale (Standoff's dishes, hung on the sky's markers hundreds of world units out, all store one spot in the middle of the map). Skies are at the origin.
	List<ScenarioPlacement> Attach( List<ScenarioPlacement> placements, ScenarioOffsets at )
	{
		if ( !placements.Any( p => p.Parent >= 0 ) )
			return placements;

		var byName = new Dictionary<int, int>();
		for ( var i = 0; i < placements.Count; i++ )
		{
			if ( placements[i].NameIndex >= 0 && placements[i].Object is not null )
				byName.TryAdd( placements[i].NameIndex, i );
		}

		var result = placements.ToArray();
		var state = new byte[result.Length]; // 0 unresolved, 1 resolving, 2 done

		ObjectFrame FrameOf( int i )
		{
			if ( state[i] == 0 )
			{
				state[i] = 1;
				result[i] = Resolve( result[i] );
				state[i] = 2;
			}
			var p = result[i];
			return new ObjectFrame( p.Position, p.Orientation, p.Scale );
		}

		ScenarioPlacement Resolve( ScenarioPlacement p )
		{
			if ( p.Parent < 0 || p.Object is null )
				return p;

			ObjectFrame parentFrame;
			TagEntry parentObject;
			int sky;
			var skyIndex = -1;
			for ( var k = 0; k < Skies.Count; k++ )
			{
				if ( Skies[k].NameIndex == p.Parent && Skies[k].Object is not null )
				{
					skyIndex = k;
					break;
				}
			}

			if ( skyIndex >= 0 )
			{
				parentFrame = new ObjectFrame( Vector3.Zero, Quaternion.Identity, 1 );
				parentObject = Skies[skyIndex].Object;
				sky = skyIndex;
			}
			else if ( byName.TryGetValue( p.Parent, out var parentIndex ) && state[parentIndex] != 1 )
			{
				parentFrame = FrameOf( parentIndex );
				parentObject = result[parentIndex].Object;
				sky = result[parentIndex].Sky;
			}
			else
				return p;

			var frame = parentFrame;
			if ( AttachedObjects.FindMarker( AttachedObjects.RenderModelOf( parentObject ), p.ParentMarker ) is { } marker )
				frame = frame.Then( marker.Rotation, marker.Translation );
			frame = new ObjectFrame( frame.Position, frame.Rotation, p.Scale );
			if ( AttachedObjects.FindMarker( AttachedObjects.RenderModelOf( p.Object ), p.ConnectionMarker ) is { } connection )
			{
				var inverse = Quaternion.Conjugate( connection.Rotation );
				frame = frame.Then( inverse, -Vector3.Transform( connection.Translation, inverse ) );
			}

			return p with { Position = frame.Position, AttachedRotation = frame.Rotation, Sky = sky };
		}

		for ( var i = 0; i < result.Length; i++ )
			FrameOf( i );
		return result.ToList();
	}

	static TagEntry At( IReadOnlyList<TagEntry> palette, int index ) => index >= 0 && index < palette.Count ? palette[index] : null;

	static string CString( ReadOnlySpan<byte> bytes )
	{
		var end = bytes.IndexOf( (byte)0 );
		return System.Text.Encoding.Latin1.GetString( end < 0 ? bytes : bytes[..end] );
	}

	// The placements of a kind.
	public IEnumerable<ScenarioPlacement> PlacementsOf( PlacementKind kind ) => Placements.Where( p => p.Kind == kind );

	public override string ToString() => Tag.ToString();
}
