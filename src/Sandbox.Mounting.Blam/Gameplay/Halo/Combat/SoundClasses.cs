using System;
using HaloShared;

namespace Halo.Combat;

// Halo's sound classes, in the order of the tag's class enum, with MCC's limits.
// MCC lowers projectile impact to 3/2 and the three impact classes to 2/1 from the Xbox's 6/4 and 4/1.
public static class SoundClasses {
	// The class names the mount exports a sound tag's "Class" as, by index.
	public static readonly string[] Names =
	[
		"projectile impact", "projectile detonation", "unused", "unused1",
		"weapon fire", "weapon ready", "weapon reload", "weapon empty",
		"weapon charge", "weapon overheat", "weapon idle", "unused2", "unused3",
		"object impacts", "particle impacts", "slow particle impacts", "unused4", "unused5",
		"unit footsteps", "unit dialog", "unused6", "unused7", "vehicle collision",
		"vehicle engine", "unused8", "unused9", "device door", "device force field",
		"device machinery", "device nature", "device computers", "unused10", "music",
		"ambient nature", "ambient machinery", "ambient computers", "unused11", "unused12", "unused13",
		"first person damage", "unused14", "unused15", "unused16", "unused17", "scripted dialog player",
		"scripted effect", "scripted dialog other",
		"scripted dialog force unspatialized", "unused18", "unused19", "game event",
	];

	static readonly SoundClassLimits? Unused = null;

	static readonly SoundClassLimits?[] Table =
	[
		new( 3, 2, 100, false ),    // projectile impact
		new( 4, 1, 200, false ),    // projectile detonation
		Unused, Unused,
		new( 4, 1, 0, false ),      // weapon fire
		new( 4, 1, 500, false ),    // weapon ready
		new( 4, 1, 500, false ),    // weapon reload
		new( 4, 1, 60, false ),     // weapon empty
		new( 4, 1, 500, false ),    // weapon charge
		new( 4, 1, 500, false ),    // weapon overheat
		new( 4, 1, 500, false ),    // weapon idle
		Unused, Unused,
		new( 2, 1, 100, false ),    // object impacts
		new( 2, 1, 100, false ),    // particle impacts
		new( 2, 1, 1000, false ),   // slow particle impacts
		Unused, Unused,
		new( 4, 1, 200, false ),    // unit footsteps
		new( 4, 1, 100, true ),     // unit dialog
		Unused, Unused,
		new( 4, 2, 400, false ),    // vehicle collision
		new( 4, 2, 100, false ),    // vehicle engine
		Unused, Unused,
		new( 4, 1, 100, false ),    // device door
		new( 4, 1, 100, false ),    // device force field
		new( 4, 1, 100, false ),    // device machinery
		new( 4, 1, 100, false ),    // device nature
		new( 4, 1, 100, false ),    // device computers
		Unused,
		new( 4, 4, 100, false ),    // music
		new( 4, 1, 100, false ),    // ambient nature
		new( 4, 1, 100, false ),    // ambient machinery
		new( 4, 1, 100, false ),    // ambient computers
		Unused, Unused, Unused,
		new( 4, 1, 100, false ),    // first person damage
		Unused, Unused, Unused, Unused,
		new( 4, 4, 100, true ),     // scripted dialog player
		new( 4, 4, 100, false ),    // scripted effect
		new( 4, 4, 100, true ),     // scripted dialog other
		new( 4, 4, 100, true ),     // scripted dialog force unspatialized
		Unused, Unused,
		new( 4, 1, 100, false ),    // game event
	];

	// A class's index from its exported name, or -1.
	public static int IndexOf( string name ) => string.IsNullOrEmpty( name ) ? -1 : Array.IndexOf( Names, name );

	// A class's limits, or null for an unused or unknown class.
	public static SoundClassLimits? Get( int index ) => index >= 0 && index < Table.Length ? Table[index] : null;

	// Scripted dialog to the player, to others, or forced unspatialized.
	public static bool IsScriptedDialog( int index ) => index is 44 or 46 or 47;
}
