using System;
using System.Collections.Generic;
using System.Linq;
using Blam.Gen3.Tags;

namespace Blam.Gen3;

// Inside the namespace so System.Numerics.Vector3 wins over Sandbox.Vector3 when compiled into the mount.
using Vector3 = System.Numerics.Vector3;

/// <summary>
/// Reads Halo 3 scenario device groups, machines (<c>mach</c>) and controls (<c>ctrl</c>) into engine-free <see cref="DeviceMapData"/>.
/// </summary>
public static class DeviceReader
{
	static readonly TagClass SoundClass = new( "snd!" );
	static readonly TagClass LoopingSoundClass = new( "lsnd" );
	static readonly TagClass EffectClass = new( "effe" );

	public static DeviceMapData Read( CacheFile cache )
	{
		if ( cache?.Scenario is not { Address: not 0 } scenarioEntry )
			return new DeviceMapData( cache?.Game.Ident ?? Gen3Game.Halo3.Ident, cache?.Name ?? "", [], [], [] );

		var scenario = new ScenarioTag( scenarioEntry );
		var sd = scenarioEntry.Data;

		var groups = new List<DeviceGroupDef>();
		var at = cache.Game.Offsets.Scenario;
		var groupElements = sd.Block( at.DeviceGroups, at.DeviceGroupSize );
		for ( var i = 0; i < groupElements.Count; i++ )
		{
			var e = groupElements[i];
			groups.Add( new DeviceGroupDef(
				Index: i,
				Name: CString( e.Bytes( 0, 32 ) ),
				InitialValue: e.F32( 0x20 ),
				Flags: (DeviceGroupFlags)e.U32( 0x24 ) ) );
		}

		// Resolved placements from ScenarioTag already handle parent-attached transforms and object names.
		var bsps = ScenarioPlan.AllBsps( scenario );
		var resolvedMachines = scenario.PlacementsOf( PlacementKind.Machine ).ToDictionary( p => p.Index );
		var resolvedControls = scenario.PlacementsOf( PlacementKind.Control ).ToDictionary( p => p.Index );

		var machines = new List<MachineDef>();
		var machineBlock = at.Placement( PlacementKind.Machine );
		var machineElements = sd.Block( machineBlock.Block, machineBlock.Size );
		for ( var i = 0; i < machineElements.Count; i++ )
		{
			if ( !resolvedMachines.TryGetValue( i, out var placement ) || placement.Object is not { Address: not 0 } tag || !PlacedInWorld( placement, bsps ) )
				continue;

			var e = machineElements[i];
			var powerGroup = e.I16( at.PlacementDevicePowerGroup );
			var positionGroup = e.I16( at.PlacementDevicePositionGroup );
			var deviceFlags = (DevicePlacementFlags)e.U32( at.PlacementDeviceFlags );
			var machineFlags = (MachinePlacementFlags)e.U32( at.PlacementDeviceSpecificFlags );

			var mach = MachineTag.Read( tag );
			var posRate = mach?.PositionRate ?? 0f;
			var powerRate = mach?.PowerRate ?? 0f;

			machines.Add( new MachineDef(
				PlacementIndex: i,
				Name: NullIfEmpty( placement.Name ),
				TagPath: NormalizePath( tag.Path ),
				Position: placement.Position,
				Forward: placement.Forward,
				Type: mach is not null ? (DeviceMachineType)(ushort)mach.Type : DeviceMachineType.Door,
				PowerGroup: powerGroup,
				PositionGroup: positionGroup,
				DeviceFlags: deviceFlags,
				TagFlags: mach is not null ? (DeviceTagFlags)mach.DeviceFlags : DeviceTagFlags.None,
				MachineFlags: machineFlags,
				MachineTagFlags: mach is not null ? (MachineTagFlags)mach.Flags : MachineTagFlags.None,
				NotAutomatically: placement.NotAutomatically,
				PositionTransitionTime: posRate > 0f ? 1f / posRate : 0f,
				PositionRate: posRate,
				PowerTransitionTime: powerRate > 0f ? 1f / powerRate : 0f,
				DepoweredPositionRate: mach?.DepoweredPositionRate ?? 0f,
				OpenTime: mach?.DoorOpenTime ?? 0f,
				DelayTime: mach?.DelayTime ?? 0f,
				AutomaticActivationRadius: mach?.AutomaticActivationRadius ?? 0f,
				BoundingRadius: mach?.BoundingRadius ?? 0f,
				OpenSound: ResolveSound( mach?.OpenEffect ),
				CloseSound: ResolveSound( mach?.CloseEffect ),
				OpenedSound: ResolveSound( mach?.OpenedEffect ),
				ClosedSound: ResolveSound( mach?.ClosedEffect ) ) );
		}

		var controls = new List<ControlDef>();
		var controlBlock = at.Placement( PlacementKind.Control );
		var controlElements = sd.Block( controlBlock.Block, controlBlock.Size );
		string healthRechargeEffect = null;
		var healthRechargeEffectChecked = false;
		for ( var i = 0; i < controlElements.Count; i++ )
		{
			if ( !resolvedControls.TryGetValue( i, out var placement ) || placement.Object is not { Address: not 0 } tag || !PlacedInWorld( placement, bsps ) )
				continue;

			var e = controlElements[i];
			var powerGroup = e.I16( at.PlacementDevicePowerGroup );
			var positionGroup = e.I16( at.PlacementDevicePositionGroup );
			var deviceFlags = (DevicePlacementFlags)e.U32( at.PlacementDeviceFlags );
			var controlFlags = (ControlPlacementFlags)e.U32( at.PlacementDeviceSpecificFlags );

			var td = tag.Data;
			var objects = tag.Cache.Game.Offsets.Object;
			var isControl = tag.Class == MachineTag.ControlClass;
			var controlType = isControl ? (DeviceControlType)(ushort)td.I16( objects.Object( 0x190 ) ) : DeviceControlType.ToggleSwitch;
			var triggersWhen = isControl ? (DeviceControlTrigger)(ushort)td.I16( objects.Object( 0x192 ) ) : DeviceControlTrigger.TouchedByPlayer;
			var callValue = isControl ? td.F32( objects.Object( 0x194 ) ) : 0f;
			var actionString = isControl ? NullIfEmpty( td.StringId( objects.Object( 0x198 ) ) ) : null;
			var posRate = td.F32( objects.Object( 0x104 ) );
			var delayTime = td.F32( objects.Object( 0x178 ) );
			var cooldownSeconds = 0f;
			string rechargeEffect = null;
			if ( controlType == DeviceControlType.Health )
			{
				var placementSpawn = placement.Multiplayer?.SpawnTime ?? 0;
				var tagSpawn = new ObjectTag( tag ).Multiplayer?.DefaultSpawnTime ?? 0;
				cooldownSeconds = placementSpawn > 0 ? placementSpawn : tagSpawn > 0 ? tagSpawn : delayTime > 0f ? delayTime : 0f;
				if ( !healthRechargeEffectChecked )
				{
					healthRechargeEffectChecked = true;
					healthRechargeEffect = ReadHealthStationRechargeEffect( cache );
				}
				rechargeEffect = healthRechargeEffect;
			}

			controls.Add( new ControlDef(
				PlacementIndex: i,
				Name: NullIfEmpty( placement.Name ),
				TagPath: NormalizePath( tag.Path ),
				Position: placement.Position,
				Forward: placement.Forward,
				Type: controlType,
				TriggersWhen: triggersWhen,
				CallValue: callValue,
				PowerGroup: powerGroup,
				PositionGroup: positionGroup,
				DeviceFlags: deviceFlags,
				ControlFlags: controlFlags,
				NotAutomatically: placement.NotAutomatically,
				PositionRate: posRate,
				DelayTime: delayTime,
				ActionString: actionString,
				OnSound: isControl ? ResolveSound( td.Reference( objects.Object( 0x19C ) ) ) : null,
				OffSound: isControl ? ResolveSound( td.Reference( objects.Object( 0x1AC ) ) ) : null,
				DenySound: isControl ? ResolveSound( td.Reference( objects.Object( 0x1BC ) ) ) : null )
			{
				CooldownSeconds = cooldownSeconds,
				RechargeEffect = rechargeEffect,
			} );
		}

		return DeviceMapData.FromPlacements( cache.Game.Ident, cache.Name, scenario.Type == 0, groups, machines, controls );
	}

	// Reads Reach's player biped health station recharge effect (bipd +0x5A8).
	static string ReadHealthStationRechargeEffect( CacheFile cache )
	{
		if ( cache.Game.Ident != Gen3Game.HaloReach.Ident )
			return null;
		if ( PlayerRepresentation.SpartanUnit( cache ) is not { Address: not 0 } spartan )
			return null;
		var effect = spartan.Data.Reference( 0x5A8 );
		return effect is { Address: not 0 } && !string.IsNullOrEmpty( effect.Path ) ? NormalizePath( effect.Path ) : null;
	}

	// What ScenarioPlan puts with the world: the scene places objects with every BSP (ScenarioObjectsBuilder.ShownBspMask), and a sky's objects go with the sky.
	static bool PlacedInWorld( ScenarioPlacement placement, ushort bsps ) =>
		ScenarioPlan.PlacedAtStart( placement ) && ScenarioPlan.InBsps( placement, bsps ) && placement.Sky < 0 && ObjectTag.IsObject( placement.Object );

	static string ResolveSound( TagEntry tag )
	{
		if ( tag is not { Address: not 0 } || string.IsNullOrEmpty( tag.Path ) )
			return null;

		if ( tag.Class == SoundClass )
			return NormalizePath( tag.Path );

		if ( tag.Class == LoopingSoundClass )
			return NormalizePath( tag.Path ) + "__track0";

		if ( tag.Class == EffectClass )
		{
			try
			{
				var effect = new EffectTag( tag );
				foreach ( var ev in effect.Events )
				{
					foreach ( var part in ev.Parts )
					{
						if ( part.Type is { Address: not 0 } t && t.Class == SoundClass && !string.IsNullOrEmpty( t.Path ) )
							return NormalizePath( t.Path );
					}
				}
				if ( effect.LoopingSound is { Address: not 0 } lsnd && !string.IsNullOrEmpty( lsnd.Path ) )
					return NormalizePath( lsnd.Path ) + "__track0";
			}
			catch ( Exception )
			{
			}
		}

		return null;
	}

	static string CString( ReadOnlySpan<byte> bytes )
	{
		var end = bytes.IndexOf( (byte)0 );
		return System.Text.Encoding.Latin1.GetString( end < 0 ? bytes : bytes[..end] );
	}

	static string NormalizePath( string path ) => string.IsNullOrEmpty( path ) ? "" : path.Replace( '\\', '/' );

	static string NullIfEmpty( string s ) => string.IsNullOrEmpty( s ) ? null : s;
}
