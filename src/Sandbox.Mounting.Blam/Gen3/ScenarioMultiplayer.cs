using Blam;
using Blam.Gen3;
using Blam.Gen3.Tags;

namespace Sandbox.Mounting.Blam.Gen3;

// Halo 3's multiplayer objects are ordinary placements whose object tag says what they are (scenario.md §5): spawn points, items with respawn times, hills, flags and teleporters, tagged for the game to use.
static class ScenarioMultiplayer
{
	static readonly string[] Shapes = ["none", "sphere", "cylinder", "box"];
	// Reads per-teleporter recharge time in seconds from the map's multiplayer globals, or 0 when absent.
	public static float TeleporterRechargeTime( CacheFile cache ) => MultiplayerGlobalsTag.TeleporterRechargeTime( cache );

	// Tags halo3_mp, halo3_mp_<role> (halo3_mp_koth_hill_area, halo3_mp_teleporter_2way...), game_<engine> per game type it's in, and from the placement team_<n> (8 neutral), order_<n>, channel_<n>, respawn_<seconds>, shape_<boundary>, plus teleporter passability and boundary dimensions.
	public static void TagObject( GameObject go, ScenarioPlacement placement, MultiplayerObject role, float teleporterRechargeTime = 0 )
	{
		go.Tags.Add( "halo3_mp" );
		go.Tags.Add( RoleTag( role.Type ) );
		foreach ( var engine in Enum.GetValues<GameEngines>() )
		{
			if ( engine != GameEngines.None && role.GameEngines.HasFlag( engine ) )
				go.Tags.Add( $"game_{engine.ToString().ToLowerInvariant()}" );
		}

		var mp = placement.Multiplayer;
		if ( mp is not null )
		{
			go.Tags.Add( $"team_{mp.Team}" );
			if ( mp.SpawnOrder >= 0 && role.Type is MultiplayerObjectType.KothHillArea or MultiplayerObjectType.TerritoryArea or MultiplayerObjectType.OddballSpawnLocation )
				go.Tags.Add( $"order_{mp.SpawnOrder}" );

			var respawn = mp.SpawnTime > 0 ? mp.SpawnTime : role.DefaultSpawnTime;
			if ( role.Type is >= MultiplayerObjectType.Weapon and <= MultiplayerObjectType.FlyingVehicle && respawn > 0 )
				go.Tags.Add( $"respawn_{respawn}" );

			if ( mp.MegaloLabel() is { Length: > 0 } label )
			{
				var megaloTag = $"megalo_{label.ToLowerInvariant()}";
				if ( megaloTag.IsValidTag() )
					go.Tags.Add( megaloTag );
			}
		}

		var shape = mp is { BoundaryShape: > 0 } ? mp.BoundaryShape : role.BoundaryShape;
		if ( shape > 0 && shape < Shapes.Length )
			go.Tags.Add( $"shape_{Shapes[shape]}" );

		if ( !role.IsTeleporter )
			return;

		go.Tags.Add( $"channel_{mp?.TeleporterChannel ?? 0}" );
		go.Tags.Add( $"tp_pass_{role.TeleporterPassability}" );

		// Placement boundary dimensions override object defaults per component when greater than 0.001 wu.
		var objDim = role.Boundary;
		var plDim = mp?.Boundary ?? default;
		var width = MathF.Abs( plDim.X ) > 0.001f ? plDim.X : objDim.X;
		var length = MathF.Abs( plDim.Y ) > 0.001f ? plDim.Y : objDim.Y;
		var posHeight = MathF.Abs( plDim.Z ) > 0.001f ? plDim.Z : objDim.Z;
		var negHeight = MathF.Abs( plDim.W ) > 0.001f ? plDim.W : objDim.W;

		AddMilliTag( go, "tp_w_", width );
		AddMilliTag( go, "tp_l_", length );
		AddMilliTag( go, "tp_h_", posHeight );
		AddMilliTag( go, "tp_n_", negHeight );

		if ( teleporterRechargeTime > 0 && role.Type is MultiplayerObjectType.Teleporter2Way or MultiplayerObjectType.TeleporterSender )
			go.Tags.Add( $"tp_cd_{(int)MathF.Round( teleporterRechargeTime * 1000 )}" );
	}

	static void AddMilliTag( GameObject go, string prefix, float worldUnits )
	{
		var milli = (int)MathF.Round( MathF.Abs( worldUnits ) * 1000 );
		if ( milli > 0 )
			go.Tags.Add( $"{prefix}{milli}" );
	}

	// s&box tags are at most 32 characters: halo3_mp_juggernaut_destination_zone becomes halo3_mp_juggernaut_dest_zone.
	static string RoleTag( MultiplayerObjectType type ) => ScenarioObjectsBuilder.Halo3Tag( type.ToString() ).Replace( "halo3_", "halo3_mp_" ).Replace( "_destination_", "_dest_" );

	// A spawn point at each of the plan's spawns (initial multiplayer spawns tagged initial_spawn), and a map preview point looking out from the first at eye height (as in the other mounts).
	public static void BuildSpawns( ScenarioPlan plan ) => BuildSpawns( plan.Spawns );

	// Places scenario player starting locations without reading object tags (used while a game's Objects reader is still pending).
	public static void BuildPlayerStarts( Gen3Mount mount, CacheFile cache, ushort shownBsps, ZoneSetScene zoneSet = null )
	{
		try
		{
			var scenario = new ScenarioTag( cache.Scenario );
			BuildSpawns( ScenarioPlan.PlayerStarts( scenario, shownBsps, zoneSet ) );
		}
		catch ( Exception e )
		{
			mount.Logger.Warning( e, $"{cache.Name}: couldn't read player starts: {e.Message}" );
		}
	}

	static void BuildSpawns( IReadOnlyList<PlannedSpawn> spawns )
	{
		if ( spawns.Count == 0 )
			return;

		var root = new GameObject( true, "spawns" );
		foreach ( var spawn in spawns )
		{
			var name = spawn.Placement is null ? "player start" : spawn.Initial ? $"initial spawn ({System.IO.Path.GetFileName( spawn.Placement.Object.Path )})" : "respawn point";
			var go = new GameObject( root, true, name );
			go.WorldPosition = (Vector3)spawn.Position * Halo3Mount.WorldScale;
			go.WorldRotation = Rotation.FromYaw( spawn.Yaw.RadianToDegree() );
			go.AddComponent<SpawnPoint>();
			if ( spawn.Placement is null )
				continue;

			TagObject( go, spawn.Placement, spawn.Object.Multiplayer );
			if ( spawn.Initial )
				go.Tags.Add( "initial_spawn" );
		}

		LevelStarts.AddMapPreview( spawns[0].Position, spawns[0].Yaw );
	}
}
