namespace Sandbox.Mounting.Blam;

// A game's maps as MCC's menus show them, by map file name: the display name and the large picture's name in MCC's level texture pack (long names are cut short there with a ~).
sealed class MccMaps
{
	public static readonly MccMaps Halo1 = new( new()
	{
		["a10"] = ("The Pillar of Autumn", "H1_C01_PILLARAUTUMN_LARGE"),
		["a30"] = ("Halo", "H1_C02_HALO_LARGE"),
		["a50"] = ("The Truth and Reconciliation", "H1_C03_THETRUTHANDRE~ILIATION_LARGE"),
		["b30"] = ("The Silent Cartographer", "H1_C04_THESILENTCARTOGRAPHER_LARGE"),
		["b40"] = ("Assault on the Control Room", "H1_C05_ASSAULTONTHEC~TROLROOM_LARGE"),
		["c10"] = ("343 Guilty Spark", "H1_C06_GUILTYSPARK_LARGE"),
		["c20"] = ("The Library", "H1_C07_LIBRARY_LARGE"),
		["c40"] = ("Two Betrayals", "H1_C08_TWOBETRAYALS_LARGE"),
		["d20"] = ("Keyes", "H1_C09_KEYES_LARGE"),
		["d40"] = ("The Maw", "H1_C10_THEMAW_LARGE"),
		["beavercreek"] = ("Battle Creek", "H1MP_BATTLECREEK_LARGE"),
		["bloodgulch"] = ("Blood Gulch", "H1MP_BLOODGULCH_LARGE"),
		["boardingaction"] = ("Boarding Action", "H1MP_BOARDINGACTION_LARGE"),
		["carousel"] = ("Derelict", "H1MP_DERELICT_LARGE"),
		["chillout"] = ("Chill Out", "H1MP_CHILLOUT_LARGE"),
		["damnation"] = ("Damnation", "H1MP_DAMNATION_LARGE"),
		["dangercanyon"] = ("Danger Canyon", "H1MP_DANGERCANYON_LARGE"),
		["deathisland"] = ("Death Island", "H1MP_DEATHISLAND_LARGE"),
		["gephyrophobia"] = ("Gephyrophobia", "H1MP_GEPHYROPHOBIA_LARGE"),
		["hangemhigh"] = ("Hang 'Em High", "H1MP_HANGEMHIGH_LARGE"),
		["icefields"] = ("Ice Fields", "H1MP_ICEFIELDS_LARGE"),
		["infinity"] = ("Infinity", "H1MP_INFINITY_LARGE"),
		["longest"] = ("Longest", "H1MP_LONGEST_LARGE"),
		["prisoner"] = ("Prisoner", "H1MP_PRISONER_LARGE"),
		["putput"] = ("Chiron TL-34", "H1MP_CHIRONTL34_LARGE"),
		["ratrace"] = ("Rat Race", "H1MP_RATRACE_LARGE"),
		["sidewinder"] = ("Sidewinder", "H1MP_SIDEWINDER_LARGE"),
		["timberland"] = ("Timberland", "H1MP_TIMBERLAND_LARGE"),
		["wizard"] = ("Wizard", "H1MP_WIZARD_LARGE"),
	} );

	public static readonly MccMaps Halo2 = new( new()
	{
		["00a_introduction"] = ("The Heretic", "H2_C01_HERETIC_LARGE"),
		["01a_tutorial"] = ("The Armory", "H2_C02_THEARMORY_LARGE"),
		["01b_spacestation"] = ("Cairo Station", "H2_C03_CAIROSTATION_LARGE"),
		["03a_oldmombasa"] = ("Outskirts", "H2_C04_OUTSKIRTS_LARGE"),
		["03b_newmombasa"] = ("Metropolis", "H2_C05_METROPOLIS_LARGE"),
		["04a_gasgiant"] = ("The Arbiter", "H2_C06_THEARBITER_LARGE"),
		["04b_floodlab"] = ("The Oracle", "H2_C07_THEORACLE_LARGE"),
		["05a_deltaapproach"] = ("Delta Halo", "H2_C08_DELTAHALO_LARGE"),
		["05b_deltatowers"] = ("Regret", "H2_C09_REGRET_LARGE"),
		["06a_sentinelwalls"] = ("Sacred Icon", "H2_C10_SACREDICON_LARGE"),
		["06b_floodzone"] = ("Quarantine Zone", "H2_C11_QUARANTINEZONE_LARGE"),
		["07a_highcharity"] = ("Gravemind", "H2_C12_GRAVEMIND_LARGE"),
		["08a_deltacliffs"] = ("Uprising", "H2_C13_UPRISING_LARGE"),
		["07b_forerunnership"] = ("High Charity", "H2_C14_HIGHCHARITY_LARGE"),
		["08b_deltacontrol"] = ("The Great Journey", "H2_C15_THEGREATJOURNEY_LARGE"),
		["ascension"] = ("Ascension", "H2MP_ASCENSION_LARGE"),
		["backwash"] = ("Backwash", "H2MP_BACKWASH_LARGE"),
		["beavercreek"] = ("Beaver Creek", "H2MP_BEAVERCREEK_LARGE"),
		["burial_mounds"] = ("Burial Mounds", "H2MP_BURIALMOUNDS_LARGE"),
		["coagulation"] = ("Coagulation", "H2MP_COAGULATION_LARGE"),
		["colossus"] = ("Colossus", "H2MP_COLOSSUS_LARGE"),
		["containment"] = ("Containment", "H2MP_CONTAINMENT_LARGE"),
		["cyclotron"] = ("Ivory Tower", "H2MP_IVORYTOWER_LARGE"),
		["deltatap"] = ("Sanctuary", "H2MP_SANCTUARY_LARGE"),
		["derelict"] = ("Desolation", "H2MP_DESOLATION_LARGE"),
		["dune"] = ("Relic", "H2MP_RELIC_LARGE"),
		["elongation"] = ("Elongation", "H2MP_ELONGATION_LARGE"),
		["foundation"] = ("Foundation", "H2MP_FOUNDATIONS_LARGE"),
		["gemini"] = ("Gemini", "H2MP_GEMINI_LARGE"),
		["headlong"] = ("Headlong", "H2MP_HEADLONG_LARGE"),
		["highplains"] = ("Tombstone", "H2MP_TOMBSTONE_LARGE"),
		["lockout"] = ("Lockout", "H2MP_LOCKOUT_LARGE"),
		["midship"] = ("Midship", "H2MP_MIDSHIP_LARGE"),
		["needle"] = ("Uplift", "H2MP_UPLIFT_LARGE"),
		["street_sweeper"] = ("District", "H2MP_DISTRICT_LARGE"),
		["triplicate"] = ("Terminal", "H2MP_TERMINAL_LARGE"),
		["turf"] = ("Turf", "H2MP_TURF_LARGE"),
		["warlock"] = ("Warlock", "H2MP_WARLOCK_LARGE"),
		["waterworks"] = ("Waterworks", "H2MP_WATERWORKS_LARGE"),
		["zanzibar"] = ("Zanzibar", "H2MP_ZANZIBAR_LARGE"),
	} );

	public static readonly MccMaps Halo3 = new( new()
	{
		["005_intro"] = ("Arrival", "H3_C01_ARRIVAL_LARGE"),
		["010_jungle"] = ("Sierra 117", "H3_C02_SIERRA117_LARGE"),
		["020_base"] = ("Crow's Nest", "H3_C03_CROW'SNEST_LARGE"),
		["030_outskirts"] = ("Tsavo Highway", "H3_C04_TSAVOHIGHWAY_LARGE"),
		["040_voi"] = ("The Storm", "H3_C05_THESTORM_LARGE"),
		["050_floodvoi"] = ("Floodgate", "H3_C06_FLOODGATE_LARGE"),
		["070_waste"] = ("The Ark", "H3_C07_THEARK_LARGE"),
		["100_citadel"] = ("The Covenant", "H3_C08_THECOVENANT_LARGE"),
		["110_hc"] = ("Cortana", "H3_C09_CORTANA_LARGE"),
		["120_halo"] = ("Halo", "H3_C10_HALO3_LARGE"),
		["130_epilogue"] = ("Epilogue", "H3_C11_EPILOGUE_LARGE"),
		["armory"] = ("Rat's Nest", "H3MP_RATSNEST_LARGE"),
		["bunkerworld"] = ("Standoff", "H3MP_STANDOFF_LARGE"),
		["chill"] = ("Narrows", "H3MP_NARROWS_LARGE"),
		["chillout"] = ("Cold Storage", "H3MP_COLDSTORAGE_LARGE"),
		["construct"] = ("Construct", "H3MP_CONSTRUCT_LARGE"),
		["cyberdyne"] = ("The Pit", "H3MP_THEPIT_LARGE"),
		["deadlock"] = ("High Ground", "H3MP_HIGHGROUND_LARGE"),
		["descent"] = ("Assembly", "H3MP_ASSEMBLY_LARGE"),
		["docks"] = ("Longshore", "H3MP_LONGSHORE_LARGE"),
		["fortress"] = ("Citadel", "H3MP_CITADEL_LARGE"),
		["ghosttown"] = ("Ghost Town", "H3MP_GHOSTTOWN_LARGE"),
		["guardian"] = ("Guardian", "H3MP_GUARDIAN_LARGE"),
		["isolation"] = ("Isolation", "H3MP_ISOLATION_LARGE"),
		["lockout"] = ("Blackout", "H3MP_BLACKOUT_LARGE"),
		["midship"] = ("Heretic", "H3MP_HERETIC_LARGE"),
		["riverworld"] = ("Valhalla", "H3MP_VALHALLA_LARGE"),
		["s3d_edge"] = ("Edge", "H3MP_S3D_EDGE_LARGE"),
		["s3d_turf"] = ("Icebox", "H3MP_S3D_ICEBOX_LARGE"),
		["s3d_waterfall"] = ("Waterfall", "H3MP_S3D_WATERFALL_LARGE"),
		["salvation"] = ("Epitaph", "H3MP_EPITAPH_LARGE"),
		["sandbox"] = ("Sandbox", "H3MP_SANDBOX_LARGE"),
		["shrine"] = ("Sandtrap", "H3MP_SANDTRAP_LARGE"),
		["sidewinder"] = ("Avalanche", "H3MP_AVALANCHE_LARGE"),
		["snowbound"] = ("Snowbound", "H3MP_SNOWBOUND_LARGE"),
		["spacecamp"] = ("Orbital", "H3MP_ORBITAL_LARGE"),
		["warehouse"] = ("Foundry", "H3MP_FOUNDRY_LARGE"),
		["zanzibar"] = ("Last Resort", "H3MP_LASTRESORT_LARGE"),
	} );

	// ODST's hub, scene and cinematic maps are all campaign maps; firefight is zone sets inside them.
	public static readonly MccMaps Halo3Odst = new( new()
	{
		["c100"] = ("Prepare to Drop", "H3ODST_C01_PREPARETODROP_LARGE"),
		["h100"] = ("Mombasa Streets", "H3ODST_C02_MOMBASASTREETS_LARGE"),
		["sc100"] = ("Tayari Plaza", "H3ODST_C03_TAYARIPLAZA_LARGE"),
		["sc110"] = ("Uplift Reserve", "H3ODST_C04_UPLIFTRESERVE_LARGE"),
		["sc120"] = ("Kizingo Boulevard", "H3ODST_C05_KIZINGOBOULEVARD_LARGE"),
		["sc130"] = ("ONI Alpha Site", "H3ODST_C06_ONIALPHASITE_LARGE"),
		["sc140"] = ("NMPD HQ", "H3ODST_C07_NMPDHQ_LARGE"),
		["sc150"] = ("Kikowani Station", "H3ODST_C08_KIKOWANISTATION_LARGE"),
		["l200"] = ("Data Hive", "H3ODST_C09_DATAHIVE_LARGE"),
		["l300"] = ("Coastal Highway", "H3ODST_C10_COASTALHIGHWAY_LARGE"),
		["c200"] = ("Epilogue", "H3ODST_C11_EPILOGUE_LARGE"),
		// Firefight arenas (set_survival* zone sets inside the campaign maps above).
		["ff_crater"] = ("Crater", "ODSTFIREFIGHT_CRATERDAY_LARGE"),
		["ff_crater_night"] = ("Crater (Night)", "ODSTFIREFIGHT_CRATERNIGHT_LARGE"),
		["ff_lost_platoon"] = ("Lost Platoon", "ODSTFIREFIGHT_LOSTPLATOON_LARGE"),
		["ff_rally_point"] = ("Rally Point", "ODSTFIREFIGHT_RALLYPOINTDAY_LARGE"),
		["ff_rally_point_night"] = ("Rally Point (Night)", "ODSTFIREFIGHT_RALLYPOINTNIGHT_LARGE"),
		["ff_security_zone"] = ("Security Zone", "ODSTFIREFIGHT_SECURITYZONE_LARGE"),
		["ff_alpha_site"] = ("Alpha Site", "ODSTFIREFIGHT_ALPHASITE_LARGE"),
		["ff_windward"] = ("Windward", "ODSTFIREFIGHT_WINDWARD_LARGE"),
		["ff_chasm_ten"] = ("Chasm Ten", "ODSTFIREFIGHT_CHASMTEN_LARGE"),
		["ff_last_exit"] = ("Last Exit", "ODSTFIREFIGHT_LASTEXIT_LARGE"),
	} );

	// Reach's multiplayer maps (the Noble, Defiant and Anniversary packs too), then firefight, then the campaign in mission order.
	public static readonly MccMaps HaloReach = new( new()
	{
		["20_sword_slayer"] = ("Sword Base", "HREACHMP_SWORDBASELARGE"),
		["30_settlement"] = ("Powerhouse", "HREACHMP_POWERHOUSELARGE"),
		["35_island"] = ("Spire", "HREACHMP_SPIRELARGE"),
		["45_aftship"] = ("Zealot", "HREACHMP_ZEALOTLARGE"),
		["45_launch_station"] = ("Countdown", "HREACHMP_COUNTDOWNLARGE"),
		["50_panopticon"] = ("Boardwalk", "HREACHMP_BOARDWALKLARGE"),
		["52_ivory_tower"] = ("Reflection", "HREACHMP_REFLECTIONLARGE"),
		["70_boneyard"] = ("Boneyard", "HREACHMP_BONEYARDLARGE"),
		["forge_halo"] = ("Forge World", "HREACHMP_FORGEWORLDLARGE"),
		["trainingpreserve"] = ("Highlands", "HREACHMP_HIGHLANDSLARGE"),
		["dlc_slayer"] = ("Anchor 9", "HREACHMP_ANCHOR9LARGE"),
		["dlc_invasion"] = ("Breakpoint", "HREACHMP_BREAKPOINTLARGE"),
		["dlc_medium"] = ("Tempest", "HREACHMP_TEMPESTLARGE"),
		["condemned"] = ("Condemned", "HREACHMP_CONDEMNEDLARGE"),
		["cex_beaver_creek"] = ("Battle Canyon", "HREACHMP_BATTLECANYONLARGE"),
		["cex_damnation"] = ("Penance", "HREACHMP_PENANCELARGE"),
		["cex_hangemhigh"] = ("High Noon", "HREACHMP_HIGHNOONLARGE"),
		["cex_headlong"] = ("Breakneck", "HREACHMP_BREAKNECKLARGE"),
		["cex_prisoner"] = ("Solitary", "HREACHMP_SOLITARYLARGE"),
		["cex_timberland"] = ("Ridgeline", "HREACHMP_RIDGELINELARGE"),
		["ff50_park"] = ("Beachhead", "REACHFIREFIGHT_BEACHHEADLARGE"),
		["ff45_corvette"] = ("Corvette", "REACHFIREFIGHT_CORVETTELARGE"),
		["ff20_courtyard"] = ("Courtyard", "REACHFIREFIGHT_COURTYARDLARGE"),
		["ff60_icecave"] = ("Glacier", "REACHFIREFIGHT_GLACIERLARGE"),
		["ff70_holdout"] = ("Holdout", "REACHFIREFIGHT_HOLDOUTLARGE"),
		["ff60_airview"] = ("Outpost", "REACHFIREFIGHT_OUTPOSTLARGE"),
		["ff10_prototype"] = ("Overlook", "REACHFIREFIGHT_OVERLOOKLARGE"),
		["ff30_waterfront"] = ("Waterfront", "REACHFIREFIGHT_WATERFRONTLARGE"),
		["ff_unearthed"] = ("Unearthed", "REACHFIREFIGHT_UNEARTHEDLARGE"),
		["cex_ff_halo"] = ("Installation 04", "REACHFIREFIGHT_INSTALLATION04LARGE"),
		["m05"] = ("Noble Actual", "HREACH_C01_NOBLEACTUAL_LARGE"),
		["m10"] = ("Winter Contingency", "HREACH_C02_WINTERCONTINGENCY_LARGE"),
		["m20"] = ("ONI: Sword Base", "HREACH_C03_ONISWORDBASE_LARGE"),
		["m30"] = ("Nightfall", "HREACH_C04_NIGHTFALL_LARGE"),
		["m35"] = ("Tip of the Spear", "HREACH_C05_TIPOFTHESPEAR_LARGE"),
		["m45"] = ("Long Night of Solace", "HREACH_C06_LONGNIGHTOFSOLACE_LARGE"),
		["m50"] = ("Exodus", "HREACH_C07_EXODUS_LARGE"),
		["m52"] = ("New Alexandria", "HREACH_C08_NEWALEXANDRIA_LARGE"),
		["m60"] = ("The Package", "HREACH_C09_THEPACKAGE_LARGE"),
		["m70"] = ("The Pillar of Autumn", "HREACH_C10_THEPILLAROFAUTUMN_LARGE"),
		["m70_a"] = ("Epilogue", "HREACH_C10A_EPILOGUE_LARGE"),
		["m70_bonus"] = ("Lone Wolf", "HREACH_C11_LONEWOLF_LARGE"),
	} );

	readonly Dictionary<string, (string Title, string Image)> _maps;

	MccMaps( Dictionary<string, (string Title, string Image)> maps ) => _maps = new( maps, StringComparer.OrdinalIgnoreCase );

	public string Title( string mapPath ) => TitleForKey( System.IO.Path.GetFileNameWithoutExtension( mapPath ) );

	public string TitleForKey( string key ) => _maps.TryGetValue( key, out var map ) ? map.Title : null;

	// The map's picture, the large one MCC's map and mission menus show (668x292); null when MCC has none.
	public Texture Picture( string mapPath ) => PictureForKey( mapPath, System.IO.Path.GetFileNameWithoutExtension( mapPath ) );

	public Texture PictureForKey( string mapPath, string key )
	{
		if ( !_maps.TryGetValue( key, out var map ) )
			return null;

		try
		{
			// Map files sit two folders into the MCC install (halo1/maps, halo2/h2_maps_win64_dx11, halo3/maps, halo3odst/maps, haloreach/maps).
			var mccDirectory = System.IO.Path.GetDirectoryName( System.IO.Path.GetDirectoryName( System.IO.Path.GetDirectoryName( mapPath ) ) );
			return LevelPictures.Read( mccDirectory, map.Image );
		}
		catch ( Exception e )
		{
			Log.Warning( e, $"Couldn't read MCC's picture for {key} ({mapPath}): {e.Message}" );
			return null;
		}
	}
}

// MCC's level texture pack (Data/ui/texturepacks/levelstexturepack): a .perm.bin of fixed-size entries naming each picture, whose pixels are in the .temp.bin.
static class LevelPictures
{
	const int EntrySize = 0x1E0;
	const int Bc1Format = 3;

	record Entry( int Format, int Width, int Height, long Size, long Offset );

	static readonly Dictionary<string, Dictionary<string, Entry>> _indexes = new( StringComparer.OrdinalIgnoreCase );

	public static Texture Read( string mccDirectory, string name )
	{
		var pack = System.IO.Path.Combine( mccDirectory, "Data", "ui", "texturepacks", "levelstexturepack" );
		if ( !Index( pack ).TryGetValue( name, out var entry ) || entry.Format != Bc1Format )
			return null;

		var pixels = new byte[entry.Size];
		using ( var file = System.IO.File.OpenRead( $"{pack}.temp.bin" ) )
		{
			file.Position = entry.Offset;
			file.ReadExactly( pixels );
		}

		return Texture.Create( entry.Width, entry.Height, ImageFormat.DXT1 ).WithData( pixels ).Finish();
	}

	static Dictionary<string, Entry> Index( string pack )
	{
		lock ( _indexes )
		{
			if ( _indexes.TryGetValue( pack, out var index ) )
				return index;

			index = new( StringComparer.OrdinalIgnoreCase );
			var path = $"{pack}.perm.bin";
			if ( System.IO.File.Exists( path ) )
			{
				var data = System.IO.File.ReadAllBytes( path );
				for ( var at = 0; at + EntrySize <= data.Length; at += EntrySize )
				{
					var entry = data.AsSpan( at, EntrySize );
					var name = entry.Slice( 0x44, 0x24 );
					var end = name.IndexOf( (byte)0 );
					index[System.Text.Encoding.ASCII.GetString( end < 0 ? name : name[..end] )] = new Entry(
						BitConverter.ToInt32( entry[0x68..] ),
						BitConverter.ToUInt16( entry[0x74..] ),
						BitConverter.ToUInt16( entry[0x76..] ),
						BitConverter.ToInt64( entry[0x88..] ),
						BitConverter.ToInt64( entry[0x90..] ) );
				}
			}

			_indexes[pack] = index;
			return index;
		}
	}
}
