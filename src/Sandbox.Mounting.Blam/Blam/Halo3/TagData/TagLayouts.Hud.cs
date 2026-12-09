using System.Linq;

namespace Blam.Halo3.TagData;

// The weapon and unit HUD (chdt): collections of bitmap and text widgets, each shown in some HUD states, anchored somewhere on screen and drawn by a chud shader.
public static partial class TagLayouts
{
	static string[] ChudScriptingClass => field ??= ["use parent", "weapon stats", "crosshair", "shield", "grenades", "messages", "motion sensor", "spike grenade", "fire grenade"];

	static string[] ChudExternalInput => field ??=
	[
		"zero", "one", "debug slide 1", "debug slide 100", "body vitality", "health recent damage", "shield amount", "shield recent damage",
		"weapon ammo loaded", "weapon ammo reserve", "weapon heat", "weapon battery", "impulse value", "autoaim", "grenade selected",
		"grenade count", "weapon charge", "scoreboard friendly score", "scoreboard enemy score", "scoreboard max score", "arming meter fraction",
		"locking amount", "shield amount 2", "shield recent damage 2", "shield amount 3", "shield recent damage 3", "shield amount 4",
		"shield recent damage 4", "camera yaw", "camera pitch", "flava target distance", "flava target elevation", "budget fraction", "budget left",
		"saved film total time", "saved film marker time", "saved film chapter width", "saved film buffered theta", "saved film current position theta",
		"saved film record start theta", "saved film pie fraction", "metagame time", "metagame transient score", "metagame p1 score",
		"metagame p2 score", "metagame p3 score", "metagame p4 score", "metagame time multiplier", "metagame skull difficulty multiplier",
		"motion sensor range", "network latency", "network latency quality", "network host quality", "network local quality",
		"metagame negative transient score",
	];

	// The colours a widget's shader gets: its own, animated ones, and the HUD globals' palette from 14 on.
	static string[] ChudColorOutput => field ??=
	[
		"custom color a", "custom color b", "custom color c", "custom color d", "color animation a", "color animation b", "scoreboard friendly",
		"scoreboard enemy", "arming meter", "metagame p1", "metagame p2", "metagame p3", "metagame p4", "unused 13", "primary background",
		"secondary background", "highlight", "flash", "crosshair normal", "crosshair enemy", "crosshair friendly", "blip base", "blip self",
		"blip enemy", "blip neutral", "blip friend", "blip ping", "blip custom onscreen", "blip custom offscreen", "navpoint normal",
		"navpoint neutral", "navpoint enemy", "navpoint dead", "message flash self", "message flash friend", "message flash enemy",
		"message flash neutral", "invincible shield", "player navpoint standing by", "player navpoint firing", "player navpoint taking damage",
		"player navpoint speaking",
	];

	static string[] ChudScalarOutput => field ??= ["external input a", "external input b", "custom scalar a", "custom scalar b", "custom scalar c", "custom scalar d", "flash animation", "scalar animation b"];

	// When a widget shows: each group of flags must match the player's current state.
	static TagStruct ChudStateData => field ??= new TagStruct( "chud state data", 0x2C )
		.Flags32( 0x0, "game state", ["campaign solo", "campaign coop", "multiplayer free for all", "multiplayer team", "ctf", "slayer", "oddball", "king of the hill", "juggernaut", "territories", "assault", "vip", "infection", "sandbox", "film playback", "campaign survival", "gun game"] )
		.Flags16( 0x4, "skin state", ["spartan", "elite", "monitor"] )
		.Flags16( 0x6, "sandbox state", ["default crosshair", "active crosshair", "manipulation crosshair", "not-allowed crosshair", "budget available"] )
		.Flags16( 0x8, "game team", ["offense", "defense", "doesn't apply", "player is special", "player special and defense", "voice no", "voice banned", "voice radio", "voice radio broadcast", "voice open", "voice open broadcast"] )
		.Flags16( 0xA, "window state", ["720p fullscreen", "720p halfscreen", "480p fullscreen", "480i fullscreen", "720p quarterscreen", "480 halfscreen", "480p quarterscreen", "480i quarterscreen"] )
		.Flags16( 0xC, "game engine state", ["friendly score available", "enemy score available", "variant name available", "talking player available", "arming meter available", "time left available", "friendly possession", "enemy possession", "variant custom a", "variant custom b", "variant custom c", "round start period", "test enabled"] )
		.Flags16( 0xE, "misc state", ["texture cam available", "sniper flava available", "saved film recording mode", "saved film normal mode", "player training available", "campaign objective available"] )
		.Flags32( 0x10, "hindsight state", ["sensor range 10m", "sensor range 25m", "sensor range 75m", "sensor range 150m", "bit 4", "metagame p1 talking", "metagame p2 enabled", "metagame p2 talking", "metagame p3 enabled", "metagame p3 talking", "metagame p4 enabled", "metagame p4 talking", "metagame transient score", "metagame multikill", "metagame negative score"] )
		.Flags16( 0x14, "unit impulse state", ["grenade human pickup", "grenade plasma pickup", "grenade brute pickup", "grenade fire pickup", "grenade empty", "zoom 0 to 1", "zoom 1 to 2", "zoom 1 to 0", "zoom 2 to 0"] )
		.Flags16( 0x16, "unit zoom state", ["unzoomed", "zoom level 1", "zoom level 2"] )
		.Flags16( 0x18, "unit armed state", ["unarmed", "single wielding", "dual wielding", "support weapon"] )
		.Flags16( 0x1A, "unit misc state", ["motion sensor enabled", "motion sensor disabled", "human grenade selected", "plasma grenade selected", "spike grenade selected", "fire grenade selected", "binoculars enabled", "binoculars disabled", "first person", "third person", "player is talking", "player is broadcasting", "overshield 2", "overshield 3", "overshield 4", "shield available"] )
		.Flags16( 0x1C, "weapon impulse state", ["ammo used", "ammo pickup", "ammo threshold"] )
		.Flags16( 0x1E, "weapon armed state", ["right hand", "left hand", "backpack", "hidden"] )
		.Flags16( 0x20, "weapon crosshair state", ["normal", "friendly", "enemy", "enemy headshot", "enemy weakpoint", "invincible", "lock available", "plasma track", "lock unavailable"] )
		.Flags16( 0x22, "weapon misc state", ["locking on available", "locked on available", "locked on unavailable"] )
		.Flags16( 0x24, "non weapon flash", ["shield low", "shield empty", "health minor", "health major", "health critical", "shield minor", "shield major", "shield critical", "frag empty", "plasma empty", "spike empty", "firebomb empty"] )
		.Flags16( 0x26, "weapon flash", ["ammo loaded low", "ammo loaded empty", "ammo reserve low", "ammo reserve empty", "battery low", "battery empty", "overheating"] )
		.Flags16( 0x28, "hidden state", ["zoomed", "grenades unusable", "backpack weapon unavailable"] );

	// Where a widget sits: a screen anchor, the widget's origin and offset from it, and its scale.
	static TagStruct ChudPlacementData => field ??= new TagStruct( "chud placement data", 0x1C )
		.Enum( 0x0, "anchor", ["top left", "top right", "bottom right", "bottom left", "crosshair", "top center", "grenade human", "grenade plasma", "grenade spike", "grenade fire", "scoreboard friendly", "scoreboard enemy", "parent", "center", "backpack weapon", "equipment", "directional damage", "territory 1", "territory 2", "territory 3", "territory 4", "territory 5", "messaging", "bottom center", "weapon target", "state message right", "state message left", "message bottom state", "message bottom primary", "scoreboard friendly score offset", "scoreboard enemy score offset", "metagame bar", "metagame p1", "metagame p2", "metagame p3", "metagame p4", "top center saved film", "center 2"] )
		.Flags16( 0x2, "anchor flags", [] )
		.Point2( 0x4, "origin" )
		.Point2( 0xC, "offset" )
		.Point2( 0x14, "scale" );

	// Six animation slots (0x14 bytes each), played when the widget's state changes.
	static TagStruct ChudAnimationData => field ??= new TagStruct( "chud animation data", 0x78 )
		.Apply( s => Enumerable.Range( 0, 6 ).Aggregate( s, ( t, i ) => t
			.Flags16( i * 0x14, $"animation {i} flags", ["play reverse"] )
			.Enum( i * 0x14 + 0x2, $"animation {i} input", ["time", "extern 1", "extern 2"] )
			.Reference( i * 0x14 + 0x4, $"animation {i}" ) ) );

	// The chud shader a widget draws with, the inputs it reads and the colours and scalars it outputs.
	static TagStruct ChudRenderData => field ??= new TagStruct( "chud render data", 0x40 )
		.Enum( 0x0, "shader type", ["simple", "meter", "text simple", "meter shield", "meter gradient", "crosshair", "directional damage", "solid", "sensor", "meter single color", "navpoints", "medal", "texture cam", "cortana screen", "cortana camera", "cortana offscreen", "cortana screen final", "meter chapter", "meter double gradient", "meter radial gradient", "distortion and blur", "emblem", "cortana composite", "directional damage apply", "really simple"] )
		.Enum( 0x4, "external input a", ChudExternalInput )
		.Enum( 0x6, "external input b", ChudExternalInput )
		.ColorArgbInt( 0x8, "custom color a" )
		.ColorArgbInt( 0xC, "custom color b" )
		.ColorArgbInt( 0x10, "custom color c" )
		.ColorArgbInt( 0x14, "custom color d" )
		.Float( 0x18, "custom scalar a" )
		.Float( 0x1C, "custom scalar b" )
		.Float( 0x20, "custom scalar c" )
		.Float( 0x24, "custom scalar d" )
		.Apply( s => Enumerable.Range( 0, 6 ).Aggregate( s, ( t, i ) => t.Enum( 0x28 + i * 2, $"color output {(char)('a' + i)}", ChudColorOutput ) ) )
		.Apply( s => Enumerable.Range( 0, 6 ).Aggregate( s, ( t, i ) => t.Enum( 0x34 + i * 2, $"scalar output {(char)('a' + i)}", ChudScalarOutput ) ) );

	// What every widget and widget collection starts with.
	static TagStruct ChudWidgetBase( string name, int size ) => new TagStruct( name, size )
		.StringId( 0x0, "name" )
		.Enum( 0x4, "scripting class", ChudScriptingClass )
		.Flags8( 0x6, "base flags", ["die on active", "skip input update when unreadying", "reset timer on input change", "weapon swap hack", "equipment hack"] )
		.Enum8( 0x7, "sort layer", ["background", "flashes", "parent", "middle", "child", "foreground", "inherited", "saved film"] )
		.Block( 0x8, "state data", ChudStateData )
		.Block( 0x14, "placement data", ChudPlacementData )
		.Block( 0x20, "animation data", ChudAnimationData )
		.Block( 0x2C, "render data", ChudRenderData );

	static TagStruct ChudBitmapWidget => field ??= ChudWidgetBase( "chud bitmap widget", 0x54 )
		.Flags16( 0x3C, "flags", ["mirror horizontal", "mirror vertical", "extend border", "use texture cam", "use wrap sampling", "auto permute", "emblem p1", "emblem p2", "emblem p3", "emblem p4", "scale alpha by color output a", "stretch"] )
		.Reference( 0x40, "bitmap" )
		.UInt8( 0x50, "sequence index" );

	static TagStruct ChudTextWidget => field ??= ChudWidgetBase( "chud text widget", 0x48 )
		.Flags32( 0x3C, "flags", ["string is a number", "force 2-digit number", "force 3-digit number", "kudos", "postfix m for meters", "decimal 1 digit", "decimal 2 digits", "decimal 3 digits", "decimal 5 digits", "superhuge number", "postfix x", "wrap with brackets", "format as time", "format as hh-mm-ss time", "format as budget number", "kudos negative", "center horizontally", "only axes global", "only axes local"] )
		.Int16( 0x40, "font" )
		.StringId( 0x44, "input string" );

	static TagStruct ChudWidgetCollection => field ??= ChudWidgetBase( "chud widget collection", 0x50 )
		.Block( 0x38, "bitmap widgets", ChudBitmapWidget )
		.Block( 0x44, "text widgets", ChudTextWidget );

	public static TagStruct ChudDefinition => field ??= new TagStruct( "chud definition", 0x18 )
		.Block( 0x0, "widget collections", ChudWidgetCollection )
		.Int32( 0xC, "low ammo loaded threshold" )
		.Int32( 0x10, "low ammo reserve threshold" )
		.Int32( 0x14, "low battery threshold" );
}
