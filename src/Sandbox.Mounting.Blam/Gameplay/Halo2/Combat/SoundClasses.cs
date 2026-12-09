using Halo2.Data;
using System;
using HaloShared;

namespace Halo2.Combat;

// Halo 2's 54 sound classes in the order of the sound tag's class enum, with the limits of MCC's sound_classes tag.
public static class SoundClasses {
	// The class names the mount exports a sound tag's "Class" as, by index.
	public static readonly string[] Names =
	[
		"projectile impact", "projectile detonation", "projectile flyby", "unused", "weapon fire", "weapon ready", "weapon reload",
		"weapon empty", "weapon charge", "weapon overheat", "weapon idle", "weapon melee", "weapon animation", "object impacts",
		"particle impacts", "weapon fire lod", "weapon fire lod far", "lfe", "unit footsteps", "unit dialog", "unit animation", "unused",
		"vehicle collision", "vehicle engine", "vehicle animation", "unused", "device door", "unused", "device machinery",
		"device stationary", "unused", "unused", "music", "ambient nature", "ambient machinery", "unused", "huge ass", "object looping",
		"cinematic music", "reflection", "reflection lod", "reflection lod far", "unused", "unused", "unused", "cortana mission",
		"cortana cinematic", "mission dialog", "cinematic dialog", "scripted cinematic foley", "game event", "ui", "test",
		"multilingual test",
	];

	static readonly SoundClassLimits? Unused = null;

	static readonly SoundClassLimits?[] Table =
	[
		new( 6, 4, 100, false ),    // projectile impact
		new( 4, 1, 200, false ),    // projectile detonation
		new( 6, 4, 100, false ),    // projectile flyby
		Unused,
		new( 8, 2, 0, false ),      // weapon fire
		new( 4, 1, 500, false ),    // weapon ready
		new( 8, 2, 500, false ),    // weapon reload
		new( 4, 1, 60, false ),     // weapon empty
		new( 4, 1, 500, false ),    // weapon charge
		new( 4, 1, 500, false ),    // weapon overheat
		new( 4, 1, 500, false ),    // weapon idle
		new( 4, 1, 500, false ),    // weapon melee
		new( 4, 1, 500, false ),    // weapon animation
		new( 4, 1, 100, false ),    // object impacts
		new( 4, 1, 100, false ),    // particle impacts
		new( 8, 2, 0, false ),      // weapon fire lod
		new( 8, 2, 0, false ),      // weapon fire lod far
		Unused,                     // lfe
		new( 4, 2, 200, false ),    // unit footsteps
		new( 4, 1, 100, true ),     // unit dialog
		new( 8, 2, 500, false ),    // unit animation
		Unused,
		new( 4, 2, 400, false ),    // vehicle collision
		new( 8, 3, 100, false ),    // vehicle engine
		new( 10, 2, 500, false ),   // vehicle animation
		Unused,
		new( 4, 1, 100, false ),    // device door
		Unused,
		new( 4, 4, 100, false ),    // device machinery
		new( 4, 2, 100, false ),    // device stationary
		Unused, Unused,
		new( 4, 4, 100, false ),    // music
		new( 4, 4, 100, false ),    // ambient nature
		new( 4, 1, 100, false ),    // ambient machinery
		Unused,
		new( 4, 1, 100, false ),    // huge ass
		new( 4, 1, 100, false ),    // object looping
		new( 4, 4, 100, false ),    // cinematic music
		new( 8, 2, 0, false ),      // reflection
		new( 8, 2, 0, false ),      // reflection lod
		new( 8, 2, 0, false ),      // reflection lod far
		Unused, Unused, Unused,
		new( 4, 4, 100, true ),     // cortana mission
		new( 4, 4, 100, true ),     // cortana cinematic
		new( 4, 4, 100, true ),     // mission dialog
		new( 4, 4, 100, true ),     // cinematic dialog
		new( 4, 4, 100, false ),    // scripted cinematic foley
		new( 4, 1, 100, false ),    // game event
		new( 4, 1, 100, false ),    // ui
		new( 16, 16, 100, false ),  // test
		new( 16, 16, 100, false ),  // multilingual test
	];

	// A class's index from its exported name, or -1.
	public static int IndexOf( string name ) => string.IsNullOrEmpty( name ) ? -1 : Array.IndexOf( Names, name );

	// A class's limits, or null for an unused or unknown class.
	public static SoundClassLimits? Get( int index ) => index >= 0 && index < Table.Length ? Table[index] : null;
}
