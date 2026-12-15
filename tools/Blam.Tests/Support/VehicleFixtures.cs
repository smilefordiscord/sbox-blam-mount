using System.Text.Json;
using System.Text.Json.Nodes;
using Blam.Vehicles;

namespace Blam.Tests.Support;

// Vehicle definitions as JSON, so trace replays need no map: committed under Fixtures/vehicles, exported from Sandbox by VehicleFixtureExport.
public static class VehicleFixtures
{
	public static readonly JsonSerializerOptions Options = new() { IncludeFields = true };

	// The eight Halo 3 multiplayer vehicles the telemetry recorded, by the names vehtel uses.
	public static readonly IReadOnlyDictionary<string, string> Halo3Tags = new Dictionary<string, string>
	{
		["warthog"] = @"objects\vehicles\warthog\warthog",
		["ghost"] = @"objects\vehicles\ghost\ghost",
		["mongoose"] = @"objects\vehicles\mongoose\mongoose",
		["banshee"] = @"objects\vehicles\banshee\banshee",
		["scorpion"] = @"objects\vehicles\scorpion\scorpion",
		["wraith"] = @"objects\vehicles\wraith\wraith",
		["chopper"] = @"objects\vehicles\brute_chopper\brute_chopper",
		["hornet"] = @"objects\vehicles\hornet\hornet",
	};

	// The six Halo 2 vehicles the telemetry recorded, all in shared.map.
	public static readonly IReadOnlyDictionary<string, string> Halo2Tags = new Dictionary<string, string>
	{
		["warthog"] = @"objects\vehicles\warthog\warthog",
		["ghost"] = @"objects\vehicles\ghost\ghost",
		["scorpion"] = @"objects\vehicles\scorpion\scorpion",
		["wraith"] = @"objects\vehicles\wraith\wraith",
		["spectre"] = @"objects\vehicles\spectre\spectre",
		["banshee"] = @"objects\vehicles\banshee\banshee",
	};

	public static string Directory => Path.Combine( Golden.SourceDirectory, "Fixtures", "vehicles" );

	// What the vehicle simulation reads, plus the hull shapes the replay's ground contact uses; seats, sounds and turrets belong to the host and stay out of the fixture.
	static readonly string[] HostOnly = ["Seats", "Attachments", "ChildTurrets", "DefaultCameraTrack", "WeaponPaths", "DamageInfo", "RegionNames"];

	public static string Serialize( HavokVehicleDefinition definition )
	{
		var node = JsonSerializer.SerializeToNode( definition, Options )!.AsObject();
		foreach ( var name in HostOnly ) node.Remove( name );
		string[] used = [definition.Chopper?.RotationMarker, definition.Vtol?.LeftLiftMarker, definition.Vtol?.RightLiftMarker, definition.Vtol?.ThrustMarker];
		var markers = definition.Markers.Where( m => used.Contains( m.Name, StringComparer.OrdinalIgnoreCase ) ).ToList();
		node["Markers"] = JsonSerializer.SerializeToNode( markers, Options );
		return node.ToJsonString( Options );
	}

	public static HavokVehicleDefinition Deserialize( string json ) => JsonSerializer.Deserialize<HavokVehicleDefinition>( json, Options );

	static readonly Dictionary<string, HavokVehicleDefinition> Cache = new();

	public static HavokVehicleDefinition Halo3( string vehicle ) => Load( "halo3", vehicle );

	public static HavokVehicleDefinition Halo2( string vehicle ) => Load( "halo2", vehicle );

	public static HavokVehicleDefinition Load( string game, string vehicle )
	{
		lock ( Cache )
		{
			var key = $"{game}_{vehicle}";
			if ( Cache.TryGetValue( key, out var cached ) ) return cached;
			var definition = Deserialize( File.ReadAllText( Path.Combine( Directory, $"{key}.json" ) ) );
			Cache[key] = definition;
			return definition;
		}
	}
}
