using System;
using System.Collections.Generic;
using System.Linq;

namespace Blam.Gen3.Tags;

// Inside the namespace so these win over s&box's global vector types when this compiles into the mount.
using Vector3 = System.Numerics.Vector3;

// A placement to put in the scene: its model (null when it has none), its multiplayer role (null for ordinary objects or on campaign maps), and whether it's only a marker (Halo shows it in its editor or in some game types only).
public sealed record PlannedObject( ScenarioPlacement Placement, ObjectTag Object, ObjectModel Model, MultiplayerObject Role, bool Marker );

// A player spawn: a multiplayer spawn placement (Placement set) or a player starting location. Yaw in radians.
public sealed record PlannedSpawn( Vector3 Position, float Yaw, ScenarioPlacement Placement, ObjectTag Object, bool Initial );

// What of a scenario goes into a scene with the BSPs in a mask (engine independent, so BlamInspect checks the same choices the mount makes).
public sealed class ScenarioPlan
{
	// Sound scenery, effect scenery and light volumes have no model. Bipeds and giants play their idle (h3-animation: Blam/Gen3/ObjectAnimationChoice.cs).
	public static readonly IReadOnlySet<PlacementKind> PlacedKinds = new HashSet<PlacementKind>
	{
		PlacementKind.Scenery, PlacementKind.Vehicle, PlacementKind.Equipment, PlacementKind.Weapon, PlacementKind.Machine,
		PlacementKind.Terminal, PlacementKind.Control, PlacementKind.Crate, PlacementKind.Biped, PlacementKind.Giant,
	};

	// Weapons and equipment lying around shouldn't trip you up.
	public static readonly IReadOnlySet<PlacementKind> SolidKinds = new HashSet<PlacementKind>
	{
		PlacementKind.Scenery, PlacementKind.Vehicle, PlacementKind.Machine, PlacementKind.Terminal, PlacementKind.Control, PlacementKind.Crate, PlacementKind.Giant,
	};

	readonly Dictionary<TagEntry, ObjectTag> _objects = new();
	readonly Dictionary<TagEntry, ObjectModel> _models = new();
	readonly SurvivalDressing _dressing;
	readonly HashSet<int> _destroyedParents;
	readonly Dictionary<int, ScenarioPlacement> _byName;

	public ScenarioTag Scenario { get; }
	public ushort ShownBsps { get; }
	public IReadOnlyList<PlannedObject> Objects { get; }
	public IReadOnlyList<PlannedSpawn> Spawns { get; }

	// The one sky shown, or null.
	public ScenarioSky Sky { get; }

	// Every BSP of the scenario.
	public static ushort AllBsps( ScenarioTag scenario ) =>
		scenario.StructureBspCount >= 16 ? ushort.MaxValue : (ushort)((1 << scenario.StructureBspCount) - 1);

	public ScenarioPlan( ScenarioTag scenario, ushort shownBsps, ZoneSetScene zoneSet = null )
	{
		Scenario = scenario;
		ShownBsps = shownBsps;
		_dressing = SurvivalDressing.Read( scenario, zoneSet );
		if ( _dressing is not null )
		{
			_byName = new Dictionary<int, ScenarioPlacement>();
			_destroyedParents = new HashSet<int>();
			foreach ( var placement in scenario.Placements.Concat( scenario.ArgDevices() ) )
			{
				if ( placement.NameIndex < 0 || placement.Object is null )
					continue;
				_byName.TryAdd( placement.NameIndex, placement );
				if ( !_dressing.IsPlaced( scenario, placement ) )
					_destroyedParents.Add( placement.NameIndex );
			}
		}

		Sky = SkyFor( scenario, shownBsps );
		_shownSky = Sky is null ? -1 : IndexOf( scenario.Skies, Sky );
		var skyObjects = scenario.Skies.Select( s => s.Object ).Where( o => o is not null ).ToHashSet();
		var objects = new List<PlannedObject>();
		var spawns = new List<PlannedSpawn>();
		foreach ( var placement in scenario.Placements.Concat( scenario.ArgDevices() ) )
		{
			if ( !PlacedKinds.Contains( placement.Kind ) || !IsPlaced( placement ) || !Shown( placement ) )
				continue;

			// Skies are placed on their own (050_floodvoi also places its sky as scenery).
			if ( !ObjectTag.IsObject( placement.Object ) || skyObjects.Contains( placement.Object ) )
				continue;

			var effective = _dressing is not null ? _dressing.ApplyDevicePosition( scenario, placement ) : placement;
			var objectTag = Object( effective.Object );
			var role = scenario.IsMultiplayer && objectTag.Multiplayer is { Type: not MultiplayerObjectType.Ordinary } mp ? mp : null;
			if ( role is { IsPlayerSpawn: true } )
			{
				spawns.Add( new PlannedSpawn( effective.Position, effective.Angles.X, effective, objectTag, role.ValidInitialSpawn ) );
				continue;
			}

			// Reach placements hidden unless Megalo requires them (Invasion gates, CTF stands, KOTH hills, etc.) are skipped in Sandbox scenes.
			if ( effective.Multiplayer is { } placementMp && placementMp.HideUnlessMegaloRequired() )
				continue;

			// Goals of particular game types (hills, flags, territories...) only appear in those games, and a scene has none.
			var marker = role is { EditorOnly: true } || role is { GameEngines: not GameEngines.None };
			objects.Add( new PlannedObject( effective, objectTag, Model( objectTag.Model ), role, marker ) );
		}

		// Initial spawns first, so the map preview looks out from one.
		spawns = spawns.OrderBy( s => s.Initial ? 0 : 1 ).ToList();
		if ( spawns.Count == 0 )
			spawns.AddRange( PlayerStarts( scenario, shownBsps, zoneSet ) );

		Objects = objects;
		Spawns = spawns;
	}

	// Player starting locations filtered for a scene (Halo 3 BSP index, ODST insertion point + survival flag, Reach Firefight Spartan/Elite flags).
	public static List<PlannedSpawn> PlayerStarts( ScenarioTag scenario, ushort shownBsps, ZoneSetScene zoneSet = null )
	{
		var at = scenario.Tag.Cache.Game.Offsets.Scenario;
		return FilterPlayerStarts( scenario.PlayerStartingLocations, shownBsps, zoneSet, at.PlayerStartingLocationIsInsertionPoint, at.PlayerStartingLocationHasSurvivalType, scenario.IsSurvival() );
	}

	// Engine-free start selection helper, also callable directly from synthetic tests.
	public static List<PlannedSpawn> FilterPlayerStarts( IReadOnlyList<PlayerStartingLocation> starts, ushort shownBsps, ZoneSetScene zoneSet,
		bool isInsertionPoint, bool hasSurvivalType, bool isSurvivalScenario )
	{
		var spawns = new List<PlannedSpawn>();
		if ( zoneSet is not null && isInsertionPoint )
		{
			foreach ( var start in starts )
			{
				if ( start.Bsp == zoneSet.InsertionPoint && (!zoneSet.SurvivalOnly || !hasSurvivalType || start.CampaignPlayerType == 1) )
					spawns.Add( new PlannedSpawn( start.Position, start.Facing, null, null, true ) );
			}
			return spawns;
		}

		if ( hasSurvivalType )
		{
			foreach ( var start in starts )
			{
				if ( start.CampaignPlayerType == 0 )
					spawns.Add( new PlannedSpawn( start.Position, start.Facing, null, null, true ) );
			}
			if ( spawns.Count > 0 )
				return spawns;
		}

		if ( isSurvivalScenario && isInsertionPoint )
		{
			// Reach Firefight stores Spartan (bit 0) and Elite (bit 1) flags at +0x16; skip dummy flags==0 starts (ff_unearthed[0]) and put Spartans first.
			var survivalStarts = starts.Where( s => (s.CampaignPlayerType & 3) != 0 )
				.OrderBy( s => (s.CampaignPlayerType & 1) != 0 ? 0 : 1 )
				.ToList();
			if ( survivalStarts.Count > 0 )
			{
				foreach ( var start in survivalStarts )
					spawns.Add( new PlannedSpawn( start.Position, start.Facing, null, null, (start.CampaignPlayerType & 1) != 0 ) );
				return spawns;
			}
		}

		foreach ( var start in starts )
		{
			if ( isInsertionPoint || start.Bsp < 0 || start.Bsp >= 16 || (shownBsps >> start.Bsp & 1) != 0 )
				spawns.Add( new PlannedSpawn( start.Position, start.Facing, null, null, true ) );
		}
		return spawns;
	}

	static int IndexOf( IReadOnlyList<ScenarioSky> skies, ScenarioSky sky )
	{
		for ( var i = 0; i < skies.Count; i++ )
		{
			if ( ReferenceEquals( skies[i], sky ) )
				return i;
		}
		return -1;
	}

	readonly int _shownSky;

	// Placed when the level loads, not only by a script and not flagged never placed (DeviceReader runs the same devices the scene places).
	public static bool PlacedAtStart( ScenarioPlacement placement ) => !placement.NotAutomatically && !placement.NeverPlaced;

	// Whether a placement is spawned in this scene, applying survival script dressing when active and dropping children of destroyed parents.
	public bool IsPlaced( ScenarioPlacement placement ) =>
		(_dressing is not null ? _dressing.IsPlaced( Scenario, placement ) : PlacedAtStart( placement )) && !ParentDestroyed( placement );

	bool ParentDestroyed( ScenarioPlacement placement )
	{
		if ( _destroyedParents is null || placement.Parent < 0 || placement.Sky >= 0 )
			return false;
		var current = placement.Parent;
		for ( var depth = 0; depth < 8 && current >= 0; depth++ )
		{
			if ( _destroyedParents.Contains( current ) )
				return true;
			if ( !_byName.TryGetValue( current, out var parent ) )
				break;
			current = parent.Parent;
		}
		return false;
	}

	// With one of the BSPs in a mask and not hung on nothing.
	public static bool InBsps( ScenarioPlacement placement, ushort bsps ) => (placement.BspMask == 0 || (placement.BspMask & bsps) != 0) && !placement.Orphaned;

	// With the shown BSPs, and not hung on a sky that isn't shown (050_floodvoi's ark over its other skies) or on nothing.
	public bool Shown( ScenarioPlacement placement ) => InBsps( placement, ShownBsps ) && (placement.Sky < 0 || placement.Sky == _shownSky);

	public ObjectTag Object( TagEntry tag ) => _objects.TryGetValue( tag, out var o ) ? o : _objects[tag] = new ObjectTag( tag );

	public ObjectModel Model( TagEntry hlmt ) =>
		hlmt is null || hlmt.Address == 0 ? null : _models.TryGetValue( hlmt, out var m ) ? m : _models[hlmt] = new ObjectModel( hlmt );

	// The first shown BSP's sky: its default sky, else the first sky active on it, else one active on any shown BSP.
	static ScenarioSky SkyFor( ScenarioTag scenario, ushort shown )
	{
		var skies = scenario.Skies.Where( s => ObjectTag.IsObject( s.Object ) ).ToList();
		if ( skies.Count == 0 )
			return null;

		var first = shown == 0 ? 0 : System.Numerics.BitOperations.TrailingZeroCount( (uint)shown );
		var defaultSky = first < scenario.StructureBspDefaultSkies.Count ? scenario.StructureBspDefaultSkies[first] : -1;
		if ( defaultSky >= 0 && defaultSky < scenario.Skies.Count && ObjectTag.IsObject( scenario.Skies[defaultSky].Object ) )
			return scenario.Skies[defaultSky];

		return skies.FirstOrDefault( s => s.BspMask != 0 && s.InBsp( first ) )
			?? skies.FirstOrDefault( s => (s.BspMask & shown) != 0 )
			?? skies[0];
	}
}
