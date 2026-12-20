using System.Collections.Generic;

namespace Blam.Halo3.TagData;

// Layouts of the Halo 3 (MCC) tags exported as JSON, by tag class, with Halo 2's field names where a field is the same.
// Offsets were taken from the mount's Halo 3 readers and Assembly's Halo 3 plugins and checked against MCC's maps (every reference, string id, enum and block of them).
// Each Gen3 game has its own instance (Gen3Game.Layouts), so a game can lay a tag out differently from Halo 3's.
// Every layout and option list is a property built on first use, so layouts can use each other whatever file or order they're in.
public partial class TagLayouts
{
	public virtual IReadOnlyDictionary<TagClass, TagStruct> ByClass => field ??= new Dictionary<TagClass, TagStruct>
	{
		[new( "weap" )] = Weapon,
		[new( "proj" )] = Projectile,
		[new( "eqip" )] = Equipment,
		[new( "bipd" )] = Biped,
		[new( "vehi" )] = Vehicle,
		[new( "trak" )] = CameraTrack,
		[new( "jpt!" )] = DamageEffect,
		[new( "chdt" )] = ChudDefinition,
	};

	// The layout for a tag, or null if its class isn't exported.
	public TagStruct For( TagEntry tag ) => ByClass.GetValueOrDefault( tag.Class );

	// Option names used by several tags, in the order the game numbers them.
	public static class Options
	{
		public static string[] ObjectType => field ??=
		[
			"biped", "vehicle", "weapon", "equipment", "terminal", "projectile", "scenery", "machine", "control", "sound scenery",
			"crate", "creature", "giant", "effect scenery",
		];

		public static string[] Noise => SharedLayouts.Noise;

		public static string[] GrenadeType => field ??= ["human fragmentation", "covenant plasma", "brute spike", "firebomb"];

		// What a kill is credited to, for the kill feed and statistics.
		public static string[] DamageReportingType => field ??=
		[
			"guardians", "falling damage", "generic collision damage", "generic melee damage", "generic explosion", "magnum", "plasma pistol",
			"needler", "mauler", "smg", "plasma rifle", "battle rifle", "carbine", "shotgun", "sniper rifle", "beam rifle", "assault rifle",
			"spiker", "fuel rod cannon", "missile pod", "rocket launcher", "spartan laser", "brute shot", "flamethrower", "sentinel gun",
			"energy sword", "gravity hammer", "frag grenade", "plasma grenade", "spike grenade", "firebomb grenade", "flag melee damage",
			"bomb melee damage", "bomb explosion damage", "ball melee damage", "machinegun turret", "plasma cannon", "plasma mortar",
			"plasma turret", "banshee", "ghost", "mongoose", "scorpion", "scorpion gunner", "spectre", "spectre gunner", "warthog",
			"warthog gunner", "warthog gauss turret", "wraith", "wraith gunner", "tank", "chopper", "hornet", "mantis", "prowler",
			"sentinel beam", "sentinel rpg", "teleporter", "tripmine", "silenced smg", "automag", "brute plasma rifle",
		];

		public static string[] FunctionType => field ??= ["linear", "early", "very early", "late", "very late", "cosine", "one", "zero"];

		public static string[] TransitionFunction => field ??= ["linear", "late", "very late", "early", "very early", "cosine", "zero", "one"];

		public static string[] WaveFunction => field ??=
		[
			"one", "zero", "cosine", "cosine (variable period)", "diagonal wave", "diagonal wave (variable period)", "slide",
			"slide (variable period)", "noise", "jitter", "wander", "spark",
		];

		public static string[] ProjectileResponse => field ??= ["impact (detonate)", "fizzle", "overpenetrate", "attach", "bounce", "bounce (dud)", "fizzle (ricochet)", "turn physical"];

		public static string[] Team => field ??=
		[
			"default", "player", "human", "covenant", "flood", "sentinel", "heretic", "prophet", "guilty", "unused9", "unused10",
			"unused11", "unused12", "unused13", "unused14", "unused15",
		];

		public static string[] GameEngines => field ??= ["capture the flag", "slayer", "oddball", "king of the hill", "juggernaut", "territories", "assault", "vip", "infection", "target training"];
	}
}
