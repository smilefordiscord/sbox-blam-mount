using Blam.Halo3;
using HaloWeapons;

namespace Sandbox.Mounting.Blam.Halo3;

// Parts of the Gen3 pipeline that need per-game readers.
[Flags]
enum Gen3Parts
{
	None = 0,

	// The scenario: placements, zone sets, decals, volumes, sounds and scripts.
	Scenario = 1 << 0,

	// Structure BSPs: level geometry, instances, collision, visibility and probes.
	StructureBsp = 1 << 1,

	// Object tags (obje, weap, vehi, bipd, eqip, proj), hlmt variants, physics models, matg and the tag JSON: sandbox weapons, vehicles, player models and equipment.
	Objects = 1 << 2,

	// Effects and particles.
	Effects = 1 << 3,

	// Render methods; without them surfaces get a flat placeholder material.
	Shaders = 1 << 4,
}

// What sets one Gen3 game's mount apart: its identity, its maps and what it adds to the sandbox.
sealed record Gen3Profile
{
	public required Gen3Game Game { get; init; }

	public string Ident => Game.Ident;
	public string Title => Game.Title;

	// The game's folder inside the MCC install.
	public required string GameFolder { get; init; }

	// The game's map list, for map pictures and names.
	public required MccMaps Maps { get; init; }

	// Which *.map files in the maps folder the mount reads, by file path.
	public Func<string, bool> MapFile { get; init; } = _ => true;

	// The maps sandbox weapons, first-person views, combat data and game.json/hud.json come from.
	public required Func<CacheFile, bool> SandboxSource { get; init; }

	public required SandboxWeapons.Entry[] Weapons { get; init; }
	public required SandboxVehicles.HavokEntry[] Vehicles { get; init; }

	// Vehicles indexed for gameplay but left out of the spawn menu.
	public required IReadOnlySet<string> UnlistedVehicles { get; init; }

	// Registers the game's grenades, powerups and equipment.
	public required Action<MountContext, string> RegisterEquipment { get; init; }

	// Readable names for well-known bipeds; the rest are titled after their render model tag.
	public required IReadOnlyDictionary<string, string> PlayerModelTitles { get; init; }

	// The game's scope bitmaps that have high-res originals in Halo 2's files.
	public required IReadOnlyList<global::Blam.Halo3.HighResScopes.Mapping> HighResScopes { get; init; }

	// Whether placed terminals become interactive (Halo 3's Forerunner terminals).
	public bool Terminals { get; init; }

	// Parts of the pipeline whose readers don't cover this game yet; the mount skips them per map and logs it.
	public Gen3Parts Pending { get; init; }

	// Snow variants, the DLC hornet and detachable turrets: indexed for gameplay, not listed.
	static readonly string[] UnlistedVehicleNames =
	[
		"warthog_snow", "warthog_gauss_snow", "mongoose_snow", "ghost_snow", "scorpion_snow",
		"hornet_lite", "machinegun_turret", "plasma_cannon", "missile_pod",
	];

	// Readable names for Halo 3's well-known bipeds.
	static readonly Dictionary<string, string> Halo3PlayerModels = new( StringComparer.OrdinalIgnoreCase )
	{
		["masterchief"] = "Master Chief",
		["mp_masterchief"] = "Spartan",
		["dervish"] = "Arbiter",
		["elite"] = "Elite",
		["mp_elite"] = "Elite (Multiplayer)",
		["marine"] = "Marine",
		["marine_female"] = "Marine (Female)",
		["odst"] = "ODST",
		["johnson"] = "Sergeant Johnson",
		["miranda"] = "Miranda Keyes",
		["lord_hood"] = "Lord Hood",
		["cortana"] = "Cortana",
		["cortana_near_death"] = "Cortana (Damaged)",
		["brute"] = "Brute",
		["jackal"] = "Jackal",
		["crewman"] = "Crewman",
		["civilian_fem"] = "Civilian (Female)",
		["worker"] = "Worker",
		["truth"] = "Prophet of Truth",
		["truth_hologram"] = "Prophet of Truth (Hologram)",
		["floodcombat_human"] = "Flood Combat Form",
		["floodcombat_brute"] = "Flood Combat Brute",
		["floodcombat_elite"] = "Flood Combat Elite",
	};

	public static Gen3Profile Halo3 { get; } = new()
	{
		Game = Gen3Game.Halo3,
		GameFolder = "halo3",
		Maps = MccMaps.Halo3,
		SandboxSource = cache => cache.Type == CacheType.Multiplayer,
		Weapons = SandboxWeapons.Halo3,
		Vehicles = SandboxVehicles.Halo3,
		UnlistedVehicles = new HashSet<string>( UnlistedVehicleNames, StringComparer.OrdinalIgnoreCase ),
		RegisterEquipment = SandboxEquipment.RegisterGen3,
		PlayerModelTitles = Halo3PlayerModels,
		HighResScopes = global::Blam.Halo3.HighResScopes.Halo3,
		Terminals = true,
	};

	public static Gen3Profile Halo3Odst { get; } = new()
	{
		Game = Gen3Game.Halo3Odst,
		GameFolder = "halo3odst",
		Maps = MccMaps.Halo3Odst,
		// ODST has no multiplayer maps; the Mombasa Streets hub holds every sandbox weapon and the multiplayer ODST's first-person arms.
		SandboxSource = cache => string.Equals( cache.Name, "h100", StringComparison.OrdinalIgnoreCase ),
		Weapons = SandboxWeapons.Halo3Odst,
		Vehicles = SandboxVehicles.Halo3Odst,
		UnlistedVehicles = new HashSet<string>( UnlistedVehicleNames, StringComparer.OrdinalIgnoreCase ),
		RegisterEquipment = SandboxEquipment.RegisterOdst,
		PlayerModelTitles = new Dictionary<string, string>( Halo3PlayerModels, StringComparer.OrdinalIgnoreCase )
		{
			["odst_cine"] = "ODST (Cinematic)",
			["odst_oni_op"] = "ONI Operative",
			["civilian_police"] = "NMPD Officer",
			["bugger"] = "Drone",
			["floodcombat_odst"] = "Flood Combat ODST",
			["floodcombat_civilian"] = "Flood Combat Civilian",
		},
		// ODST ships Halo 3's scope bitmaps unchanged.
		HighResScopes = global::Blam.Halo3.HighResScopes.Halo3,
	};

	// Readable names for Reach's bipeds, by render model name.
	static readonly Dictionary<string, string> ReachPlayerModels = new( StringComparer.OrdinalIgnoreCase )
	{
		["spartans"] = "Spartan",
		["spartans_ai"] = "Spartan (AI)",
		["spartans_female_ai"] = "Spartan (Female AI)",
		["spartan_jorge"] = "Jorge",
		["elite"] = "Elite",
		["elite_ai"] = "Elite (AI)",
		["marine"] = "Trooper",
		["marine_female"] = "Trooper (Female)",
		["civilian_male"] = "Civilian",
		["civilian_female"] = "Civilian (Female)",
		["halsey"] = "Dr. Halsey",
		["keyes"] = "Captain Keyes",
		["cortana"] = "Cortana",
		["sara"] = "Sara",
		["brute"] = "Brute",
		["brute_chieftain"] = "Brute Chieftain",
		["grunt"] = "Grunt",
		["jackal"] = "Jackal",
		["hunter"] = "Hunter",
		["bugger"] = "Drone",
		["engineer"] = "Engineer",
	};

	public static Gen3Profile HaloReach { get; } = new()
	{
		Game = Gen3Game.HaloReach,
		GameFolder = "haloreach",
		Maps = MccMaps.HaloReach,
		// forge_halo - *.map are the user's own Forge World backups, never Reach's maps.
		MapFile = path => !System.IO.Path.GetFileName( path ).StartsWith( "forge_halo - ", StringComparison.OrdinalIgnoreCase ),
		// Forge World holds every multiplayer weapon (the target designator too), vehicle, grenade and armor ability, and matg's Spartan with its first-person arms.
		SandboxSource = cache => string.Equals( cache.Name, "forge_halo", StringComparison.OrdinalIgnoreCase ),
		Weapons = SandboxWeapons.HaloReach,
		Vehicles = SandboxVehicles.HaloReach,
		// Warthog and Falcon turrets, the Sabre, Seraph and the flyable Pelican and Phantom: indexed for gameplay, not listed.
		UnlistedVehicles = new HashSet<string>( StringComparer.OrdinalIgnoreCase )
		{
			"warthog_chaingun", "warthog_gauss", "warthog_rocket", "warthog_troop", "sabre", "seraph", "pelican", "phantom_mp",
			"machinegun", "plasma_turret_mounted", "shade_plasma_cannon", "shade_flak_cannon", "shade_anti_air_cannon",
		},
		RegisterEquipment = SandboxEquipment.RegisterReach,
		PlayerModelTitles = ReachPlayerModels,
		// Reach's scope bitmaps have no Halo 2 originals.
		HighResScopes = [],
		// TODO: drop each part from Pending as its Reach reader lands (the structure BSP's has; its baked decal strips, PreplacedDecals, still need a builder). Objects needs Reach TagLayouts too, with matg's player representations at +0x474 (0x6C, third person unit +0x34) for PlayerRepresentation.
		Pending = Gen3Parts.Scenario | Gen3Parts.Objects | Gen3Parts.Effects | Gen3Parts.Shaders,
	};
}
