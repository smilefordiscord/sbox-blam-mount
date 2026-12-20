using System;
using System.Collections.Generic;
using Blam.Halo3.Tags;

namespace Blam.Halo3;

// A fixed zone-set scene inside a campaign cache file (ODST's Firefight arenas), registered as its own map entry alongside the campaign map.
public sealed record ZoneSetScene( string MapName, string SceneKey, string ZoneSetName, int InsertionPoint, bool SurvivalOnly = true )
{
	// Matches the cache file this scene slices, ignoring filename case (ODST's L200.map has internal name l200).
	public bool Matches( string mapName ) => string.Equals( MapName, mapName, StringComparison.OrdinalIgnoreCase );

	// Resolves this scene's zone set in a scenario, or null when absent.
	public ScenarioZoneSet Resolve( ScenarioStructureBsps scenario ) => scenario?.FindZoneSet( ZoneSetName );

	// ODST's 10 shipping Firefight arenas (excludes sc150's cut set_survival and l200's disabled DATA CORE slot).
	public static IReadOnlyList<ZoneSetScene> Halo3OdstFirefight { get; } =
	[
		new( "sc100", "ff_crater", "set_survival", 4 ),
		new( "h100", "ff_crater_night", "set_survival_a", 7 ),
		new( "sc110", "ff_lost_platoon", "set_survival", 4 ),
		new( "sc120", "ff_rally_point", "set_survival", 5 ),
		new( "h100", "ff_rally_point_night", "set_survival_b", 8 ),
		new( "sc130", "ff_security_zone", "set_survival_a", 4 ),
		new( "sc130", "ff_alpha_site", "set_survival_b", 5 ),
		new( "sc140", "ff_windward", "set_survival", 5 ),
		new( "l200", "ff_chasm_ten", "set_survival", 6 ),
		new( "l300", "ff_last_exit", "set_survival", 7 ),
	];
}
