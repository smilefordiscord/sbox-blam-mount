using System.Collections.Generic;
using System.Numerics;
using Xunit;

namespace Blam.Tests.Tier1;

public sealed class DeviceTests
{
	[Fact]
	public void ToggleSwitchTogglesGroupAndDrivesPlatformTransition()
	{
		var data = new DeviceMapData(
			"halo2",
			"zanzibar",
			[new DeviceGroupDef( 0, "bridge_group", 0f, DeviceGroupFlags.None )],
			[MakeMachine(
				type: DeviceMachineType.Platform,
				positionGroup: 0,
				machineFlags: MachinePlacementFlags.DoesNotOperateAutomatically,
				positionRate: 0.5f,
				openSound: "sound/bridge_open",
				closeSound: "sound/bridge_close",
				openedSound: "sound/bridge_opened",
				closedSound: "sound/bridge_closed" )],
			[MakeControl(
				type: DeviceControlType.ToggleSwitch,
				positionGroup: 0,
				onSound: "sound/switch_on",
				offSound: "sound/switch_off",
				denySound: "sound/switch_deny" )] );

		var state = new DeviceRuntimeState( data );
		var events = new List<DeviceEvent>();

		Assert.True( state.CanActivateControl( 0, out var reason ) );
		Assert.Equal( ControlDenyReason.None, reason );

		// Press 1: toggle 0 -> 1.
		Assert.True( state.ActivateControl( 0, events ) );
		Assert.Equal( 1f, state.Groups[0].DesiredValue );
		Assert.Contains( events, e => e.Kind == DeviceEventKind.ControlOn && e.SoundPath == "sound/switch_on" );

		// Step 1.0s at 0.5 pos/s -> halfway open (0.5).
		events.Clear();
		state.Step( 1.0f, events );
		Assert.Equal( 0.5f, state.Machines[0].ActualPosition, 4 );
		Assert.Contains( events, e => e.Kind == DeviceEventKind.MachineOpening && e.SoundPath == "sound/bridge_open" );

		// Step 1.0s more -> fully open (1.0).
		events.Clear();
		state.Step( 1.0f, events );
		Assert.Equal( 1.0f, state.Machines[0].ActualPosition, 4 );
		Assert.Contains( events, e => e.Kind == DeviceEventKind.MachineOpened && e.SoundPath == "sound/bridge_opened" );

		// Press 2: toggle 1 -> 0.
		events.Clear();
		Assert.True( state.ActivateControl( 0, events ) );
		Assert.Equal( 0f, state.Groups[0].DesiredValue );
		Assert.Contains( events, e => e.Kind == DeviceEventKind.ControlOff && e.SoundPath == "sound/switch_off" );

		// Step 1.0s -> halfway closed (0.5), then 1.0s -> closed (0.0).
		events.Clear();
		state.Step( 1.0f, events );
		Assert.Equal( 0.5f, state.Machines[0].ActualPosition, 4 );
		Assert.Contains( events, e => e.Kind == DeviceEventKind.MachineClosing && e.SoundPath == "sound/bridge_close" );

		events.Clear();
		state.Step( 1.0f, events );
		Assert.Equal( 0.0f, state.Machines[0].ActualPosition, 4 );
		Assert.Contains( events, e => e.Kind == DeviceEventKind.MachineClosed && e.SoundPath == "sound/bridge_closed" );
	}

	[Fact]
	public void OnButtonAndOffButtonRespectCurrentState()
	{
		var data = new DeviceMapData(
			"halo3",
			"deadlock",
			[new DeviceGroupDef( 0, "gate", 0f, DeviceGroupFlags.None )],
			[],
			[
				MakeControl( type: DeviceControlType.OnButton, positionGroup: 0, onSound: "s/on", denySound: "s/deny" ),
				MakeControl( type: DeviceControlType.OffButton, positionGroup: 0, offSound: "s/off", denySound: "s/deny" ),
			] );

		var state = new DeviceRuntimeState( data );
		var events = new List<DeviceEvent>();

		// Off button cannot activate while already at 0.
		Assert.False( state.CanActivateControl( 1, out var offReason ) );
		Assert.Equal( ControlDenyReason.AlreadyAtTarget, offReason );
		Assert.False( state.ActivateControl( 1, events ) );
		Assert.Contains( events, e => e.Kind == DeviceEventKind.ControlDenied && e.SoundPath == "s/deny" );

		// On button activates 0 -> 1, then denies a repeat press.
		events.Clear();
		Assert.True( state.ActivateControl( 0, events ) );
		Assert.Equal( 1f, state.Groups[0].DesiredValue );
		Assert.Contains( events, e => e.Kind == DeviceEventKind.ControlOn && e.SoundPath == "s/on" );

		events.Clear();
		Assert.False( state.CanActivateControl( 0, out var onReason ) );
		Assert.Equal( ControlDenyReason.AlreadyAtTarget, onReason );
		Assert.False( state.ActivateControl( 0, events ) );
		Assert.Contains( events, e => e.Kind == DeviceEventKind.ControlDenied && e.SoundPath == "s/deny" );

		// Off button now succeeds 1 -> 0.
		events.Clear();
		Assert.True( state.ActivateControl( 1, events ) );
		Assert.Equal( 0f, state.Groups[0].DesiredValue );
		Assert.Contains( events, e => e.Kind == DeviceEventKind.ControlOff && e.SoundPath == "s/off" );
	}

	[Fact]
	public void CallButtonMovesGroupToCallValue()
	{
		var data = new DeviceMapData(
			"haloce",
			"b40",
			[new DeviceGroupDef( 0, "lift", 0f, DeviceGroupFlags.None )],
			[MakeMachine( type: DeviceMachineType.Platform, positionGroup: 0, positionRate: 1f )],
			[MakeControl( type: DeviceControlType.CallButton, callValue: 0.6f, positionGroup: 0, onSound: "s/call", denySound: "s/deny" )] );

		var state = new DeviceRuntimeState( data );
		Assert.True( state.ActivateControl( 0 ) );
		Assert.Equal( 0.6f, state.Groups[0].DesiredValue, 4 );

		state.Step( 1.0f );
		Assert.Equal( 0.6f, state.Machines[0].ActualPosition, 4 );

		Assert.False( state.CanActivateControl( 0, out var reason ) );
		Assert.Equal( ControlDenyReason.AlreadyAtTarget, reason );
	}

	[Fact]
	public void CanChangeOnlyOnceLocksGroupAfterFirstActivation()
	{
		var data = new DeviceMapData(
			"halo3",
			"zanzibar",
			[new DeviceGroupDef( 0, "sea_gate", 0f, DeviceGroupFlags.CanChangeOnlyOnce )],
			[MakeMachine( type: DeviceMachineType.Platform, positionGroup: 0, machineFlags: MachinePlacementFlags.DoesNotOperateAutomatically, positionRate: 0.25f )],
			[MakeControl( type: DeviceControlType.ToggleSwitch, positionGroup: 0, onSound: "s/open", denySound: "s/locked" )] );

		var state = new DeviceRuntimeState( data );
		var events = new List<DeviceEvent>();

		Assert.True( state.ActivateControl( 0, events ) );
		Assert.True( state.Groups[0].Changed );
		Assert.Equal( 1f, state.Groups[0].DesiredValue );

		// Second press is locked even though control is a ToggleSwitch.
		events.Clear();
		Assert.False( state.CanActivateControl( 0, out var reason ) );
		Assert.Equal( ControlDenyReason.Locked, reason );
		Assert.False( state.ActivateControl( 0, events ) );
		Assert.Contains( events, e => e.Kind == DeviceEventKind.ControlDenied && e.SoundPath == "s/locked" );
		Assert.Equal( 1f, state.Groups[0].DesiredValue );

		// Gate still completes its full 4.0s opening transition.
		state.Step( 4.0f );
		Assert.Equal( 1f, state.Machines[0].ActualPosition, 4 );
	}

	[Fact]
	public void PowerGatingBlocksControlAndMachineUntilPowerGroupEnabled()
	{
		var data = new DeviceMapData(
			"haloce",
			"a10",
			[
				new DeviceGroupDef( 0, "power", 0f, DeviceGroupFlags.None ),
				new DeviceGroupDef( 1, "door_pos", 0f, DeviceGroupFlags.None ),
			],
			[MakeMachine( type: DeviceMachineType.Door, powerGroup: 0, positionGroup: 1, machineFlags: MachinePlacementFlags.DoesNotOperateAutomatically, positionRate: 1f )],
			[
				MakeControl( type: DeviceControlType.OnButton, powerGroup: -1, positionGroup: 0, onSound: "s/power_on" ),
				MakeControl( type: DeviceControlType.ToggleSwitch, powerGroup: 0, positionGroup: 1, onSound: "s/door_on", denySound: "s/no_power" ),
			] );

		var state = new DeviceRuntimeState( data );
		var events = new List<DeviceEvent>();

		// Door switch is unpowered.
		Assert.False( state.IsControlPowered( 1 ) );
		Assert.False( state.IsMachinePowered( 0 ) );
		Assert.False( state.CanActivateControl( 1, out var reason ) );
		Assert.Equal( ControlDenyReason.Unpowered, reason );
		Assert.False( state.ActivateControl( 1, events ) );
		Assert.Contains( events, e => e.Kind == DeviceEventKind.ControlDenied && e.SoundPath == "s/no_power" );

		// Even if position group is commanded to 1 while unpowered, machine does not move.
		state.TrySetGroupValue( 1, 1f );
		state.Step( 2.0f );
		Assert.Equal( 0f, state.Machines[0].ActualPosition, 4 );

		// Flip power switch -> power group becomes 1, machine now opens and switch becomes usable.
		Assert.True( state.ActivateControl( 0 ) );
		Assert.True( state.IsControlPowered( 1 ) );
		Assert.True( state.IsMachinePowered( 0 ) );

		state.Step( 1.0f );
		Assert.Equal( 1f, state.Machines[0].ActualPosition, 4 );
		Assert.True( state.CanActivateControl( 1, out _ ) );
	}

	[Fact]
	public void AutomaticProximityDoorOpensHoldsAndAutoCloses()
	{
		var data = new DeviceMapData(
			"haloce",
			"a10",
			[],
			[MakeMachine(
				type: DeviceMachineType.Door,
				position: new Vector3( 10f, 0f, 0f ),
				positionTransitionTime: 1.0f,
				positionRate: 1.0f,
				openTime: 2.0f,
				autoRadius: 3.0f,
				openSound: "s/open",
				closeSound: "s/close",
				openedSound: "s/opened",
				closedSound: "s/closed" )],
			[] );

		var state = new DeviceRuntimeState( data );
		var events = new List<DeviceEvent>();

		// Far actor does not trigger door.
		Vector3[] farActor = [new Vector3( 20f, 0f, 0f )];
		state.Step( 0.5f, farActor, events );
		Assert.Equal( 0f, state.Machines[0].ActualPosition, 4 );
		Assert.Empty( events );

		// Actor enters radius -> door opens over 1.0s.
		Vector3[] nearActor = [new Vector3( 12f, 0f, 0f )];
		state.Step( 0.5f, nearActor, events );
		Assert.Equal( 0.5f, state.Machines[0].ActualPosition, 4 );
		Assert.Contains( events, e => e.Kind == DeviceEventKind.MachineOpening && e.SoundPath == "s/open" );

		events.Clear();
		state.Step( 0.5f, nearActor, events );
		Assert.Equal( 1.0f, state.Machines[0].ActualPosition, 4 );
		Assert.Contains( events, e => e.Kind == DeviceEventKind.MachineOpened && e.SoundPath == "s/opened" );

		// While actor remains nearby for 5s, door stays held open.
		for ( var i = 0; i < 10; i++ )
			state.Step( 0.5f, nearActor );
		Assert.Equal( 1.0f, state.Machines[0].ActualPosition, 4 );

		// Actor leaves: door holds open for OpenTime (2.0s) before closing.
		events.Clear();
		state.Step( 1.5f, farActor, events );
		Assert.Equal( 1.0f, state.Machines[0].ActualPosition, 4 );
		Assert.Empty( events );

		// Crossing 2.0s triggers close and begins moving down.
		state.Step( 0.6f, farActor, events );
		Assert.True( state.Machines[0].ActualPosition < 1.0f );
		Assert.Contains( events, e => e.Kind == DeviceEventKind.MachineClosing && e.SoundPath == "s/close" );

		// Finishes closing.
		events.Clear();
		state.Step( 1.0f, farActor, events );
		Assert.Equal( 0.0f, state.Machines[0].ActualPosition, 4 );
		Assert.Contains( events, e => e.Kind == DeviceEventKind.MachineClosed && e.SoundPath == "s/closed" );
	}

	[Fact]
	public void OneSidedDoorRejectsFrontApproachAndOpensFromBack()
	{
		var data = new DeviceMapData(
			"halo2",
			"01b_spacestation",
			[],
			[MakeMachine(
				type: DeviceMachineType.Door,
				position: Vector3.Zero,
				forward: Vector3.UnitX,
				machineFlags: MachinePlacementFlags.OneSided,
				positionRate: 2.0f,
				autoRadius: 3.0f )],
			[] );

		var state = new DeviceRuntimeState( data );

		// Front (+X) approach is ignored while closed.
		Vector3[] front = [new Vector3( 1.5f, 0f, 0f )];
		state.Step( 0.5f, front );
		Assert.Equal( 0f, state.Machines[0].ActualPosition, 4 );

		// Back (-X) approach opens the door.
		Vector3[] back = [new Vector3( -1.5f, 0f, 0f )];
		state.Step( 0.5f, back );
		Assert.Equal( 1f, state.Machines[0].ActualPosition, 4 );
	}

	[Fact]
	public void PositionReversedMeleeDestroyedTriggerAndGearBehavior()
	{
		var data = new DeviceMapData(
			"halo3",
			"construct",
			[new DeviceGroupDef( 0, "shoot_lock", 0f, DeviceGroupFlags.None )],
			[
				MakeMachine(
					type: DeviceMachineType.Door,
					deviceFlags: DevicePlacementFlags.PositionReversed,
					machineFlags: MachinePlacementFlags.DoesNotOperateAutomatically | MachinePlacementFlags.OpenedByMeleeAttack,
					positionRate: 2.0f ),
				MakeMachine(
					type: DeviceMachineType.Gear,
					positionGroup: 0,
					positionRate: 1.0f ),
			],
			[MakeControl(
				type: DeviceControlType.OnButton,
				triggersWhen: DeviceControlTrigger.Destroyed,
				positionGroup: 0,
				onSound: "s/break" )] );

		var state = new DeviceRuntimeState( data );

		// PositionReversed starts at logical 0 -> visual 1.
		Assert.Equal( 0f, state.Machines[0].ActualPosition, 4 );
		Assert.Equal( 1f, state.Machines[0].VisualPosition, 4 );

		// Melee opens it -> logical 1, visual 0.
		Assert.True( state.TryMeleeOpenMachine( 0 ) );
		state.Step( 0.5f );
		Assert.Equal( 1f, state.Machines[0].ActualPosition, 4 );
		Assert.Equal( 0f, state.Machines[0].VisualPosition, 4 );

		// Destroyed-trigger control rejects normal press, succeeds on TriggerControlDestroyed.
		Assert.False( state.CanActivateControl( 0, out var reason ) );
		Assert.Equal( ControlDenyReason.DestroyedTriggerOnly, reason );
		Assert.False( state.ActivateControl( 0 ) );

		var events = new List<DeviceEvent>();
		Assert.True( state.TriggerControlDestroyed( 0, events ) );
		Assert.Equal( 1f, state.Groups[0].DesiredValue );
		Assert.Contains( events, e => e.Kind == DeviceEventKind.ControlOn && e.SoundPath == "s/break" );

		// Gear machine is left untouched by DeviceRuntimeState.Step so MovingGeometry owns it.
		state.Step( 1.0f );
		Assert.Equal( 0f, state.Machines[1].ActualPosition, 4 );
	}

	[Fact]
	public void FromPlacementsLeavesOutDevicesOnlyScriptsCreate()
	{
		var data = DeviceMapData.FromPlacements( "halo3", "120_halo", true, [],
			[MakeMachine( name: "placed" ), MakeMachine( name: "scripted", notAutomatically: true )],
			[MakeControl(), MakeControl( notAutomatically: true )] );

		Assert.True( data.Campaign );
		Assert.Equal( "placed", Assert.Single( data.Machines ).Name );
		Assert.Single( data.Controls );
	}

	[Fact]
	public void DisabledMachineHoldsStillAndMakesNoSound()
	{
		var data = new DeviceMapData( "halo3", "120_halo", [], [MakeMachine( openSound: "s/open", openedSound: "s/opened" )], [] );
		var state = new DeviceRuntimeState( data );
		state.DisableMachine( 0 );

		var events = new List<DeviceEvent>();
		Vector3[] near = [new Vector3( 1f, 0f, 0f )];
		state.Step( 2f, near, events );

		Assert.Empty( events );
		Assert.Equal( 0f, state.Machines[0].ActualPosition, 4 );
		Assert.Equal( 0f, state.Machines[0].LocalDesiredPosition, 4 );
	}

	[Fact]
	public void CampaignFallbackOpensOnlyScriptOnlyDoors()
	{
		var data = new DeviceMapData(
			"halo2",
			"06b_floodzone",
			[new DeviceGroupDef( 0, "switched", 0f, DeviceGroupFlags.None )],
			[
				MakeMachine( name: "script_door", machineFlags: MachinePlacementFlags.DoesNotOperateAutomatically | MachinePlacementFlags.DoesNotCloseAutomatically ),
				MakeMachine( machineFlags: MachinePlacementFlags.DoesNotOperateAutomatically ),
				MakeMachine( name: "unpowered_door", deviceFlags: DevicePlacementFlags.InitiallyOff ),
				MakeMachine( name: "switched_door", positionGroup: 0, machineFlags: MachinePlacementFlags.DoesNotOperateAutomatically ),
				MakeMachine( name: "automatic_door" ),
			],
			[MakeControl( positionGroup: 0 )],
			Campaign: true );

		var state = new DeviceRuntimeState( data );
		Assert.Equal( [true, false, true, false, false], state.Machines.Select( m => m.ScriptOnlyDoor ) );

		Vector3[] near = [new Vector3( 1f, 0f, 0f )];
		state.Step( 2f, near );
		Assert.Equal( [0f, 0f, 0f, 0f, 1f], state.Machines.Select( m => m.ActualPosition ) );

		state.CampaignFallback = true;
		state.Step( 2f, near );
		Assert.Equal( [1f, 0f, 1f, 0f, 1f], state.Machines.Select( m => m.ActualPosition ) );

		// A script door that doesn't close by itself stays open once the player has left.
		Vector3[] far = [new Vector3( 50f, 0f, 0f )];
		for ( var i = 0; i < 10; i++ )
			state.Step( 1f, far );
		Assert.Equal( 1f, state.Machines[0].ActualPosition, 4 );
		Assert.Equal( 0f, state.Machines[4].ActualPosition, 4 );
	}

	[Fact]
	public void HealthStationActivatesCoolsDownAndRecharges()
	{
		var data = new DeviceMapData(
			"haloreach",
			"20_sword_slayer",
			[],
			[],
			[MakeControl(
				type: DeviceControlType.Health,
				actionString: "device_health",
				onSound: "sound/game_sfx/multiplayer/pickup_health",
				cooldownSeconds: 15f,
				rechargeEffect: "fx/fx_library/health_pickup/health_pickup" )] );

		var state = new DeviceRuntimeState( data );
		var events = new List<DeviceEvent>();

		Assert.True( state.Controls[0].Def.IsHealthStation );
		Assert.False( state.Controls[0].IsUnavailable );
		Assert.True( state.CanActivateControl( 0, out var reason ) );
		Assert.Equal( ControlDenyReason.None, reason );

		Assert.True( state.ActivateControl( 0, events ) );
		Assert.Contains( events, e => e.Kind == DeviceEventKind.ControlOn && e.SoundPath == "sound/game_sfx/multiplayer/pickup_health" );
		Assert.True( state.Controls[0].IsCoolingDown );
		Assert.True( state.Controls[0].IsUnavailable );
		Assert.Equal( 15f, state.Controls[0].CooldownRemaining, 3 );
		Assert.Equal( 1f, state.Controls[0].VisualPosition, 4 );

		// Second use during cooldown is denied without resetting the timer.
		events.Clear();
		state.Step( 10f );
		Assert.Equal( 5f, state.Controls[0].CooldownRemaining, 3 );
		Assert.False( state.CanActivateControl( 0, out reason ) );
		Assert.Equal( ControlDenyReason.CoolingDown, reason );
		Assert.False( state.ActivateControl( 0, events ) );
		Assert.Contains( events, e => e.Kind == DeviceEventKind.ControlDenied );
		Assert.Equal( 5f, state.Controls[0].CooldownRemaining, 3 );

		// Just before cooldown ends it is still unavailable.
		state.Step( 4.9f );
		Assert.True( state.Controls[0].IsUnavailable );
		Assert.False( state.CanActivateControl( 0, out _ ) );

		// Once cooldown finishes it becomes usable again and can be reactivated.
		state.Step( 0.2f );
		Assert.False( state.Controls[0].IsCoolingDown );
		Assert.False( state.Controls[0].IsUnavailable );
		Assert.Equal( 0f, state.Controls[0].VisualPosition, 4 );
		Assert.True( state.CanActivateControl( 0, out reason ) );
		Assert.Equal( ControlDenyReason.None, reason );

		events.Clear();
		Assert.True( state.ActivateControl( 0, events ) );
		Assert.Equal( 15f, state.Controls[0].CooldownRemaining, 3 );
		Assert.Contains( events, e => e.Kind == DeviceEventKind.ControlOn );
	}

	[Fact]
	public void HealthStationCanChangeOnlyOnceLocksPermanently()
	{
		var data = new DeviceMapData(
			"haloreach",
			"m60",
			[],
			[],
			[MakeControl(
				type: DeviceControlType.Health,
				deviceFlags: DevicePlacementFlags.CanChangeOnlyOnce,
				cooldownSeconds: 15f,
				onSound: "sound/game_sfx/multiplayer/pickup_health" )],
			Campaign: true );

		var state = new DeviceRuntimeState( data );
		Assert.True( state.ActivateControl( 0 ) );
		Assert.True( state.Controls[0].IsUnavailable );
		Assert.False( state.Controls[0].IsCoolingDown );

		state.Step( 60f );
		Assert.True( state.Controls[0].IsUnavailable );
		Assert.False( state.CanActivateControl( 0, out var reason ) );
		Assert.Equal( ControlDenyReason.AlreadyUsed, reason );
	}

	[Fact]
	public void HealthStationRespectsPowerGatingAndClientSync()
	{
		var data = new DeviceMapData(
			"haloreach",
			"70_boneyard",
			[new DeviceGroupDef( 0, "power", 0f, DeviceGroupFlags.None )],
			[],
			[MakeControl(
				type: DeviceControlType.Health,
				powerGroup: 0,
				cooldownSeconds: 15f )] );

		var host = new DeviceRuntimeState( data );
		Assert.False( host.CanActivateControl( 0, out var reason ) );
		Assert.Equal( ControlDenyReason.Unpowered, reason );

		host.TrySetGroupValue( 0, 1f );
		Assert.True( host.ActivateControl( 0 ) );

		// Synced client mirrors cooldown and restores availability once elapsed.
		var client = new DeviceRuntimeState( data );
		client.ApplySyncedGroup( 0, 1f, true );
		client.ApplySyncedControl( 0, host.Controls[0].LocalDesiredPosition, host.Controls[0].UsedOnce, host.Controls[0].CooldownRemaining );
		Assert.True( client.Controls[0].IsUnavailable );
		Assert.Equal( 15f, client.Controls[0].CooldownRemaining, 3 );

		client.Step( 15.1f );
		Assert.False( client.Controls[0].IsUnavailable );
		Assert.True( client.CanActivateControl( 0, out _ ) );
	}

	static MachineDef MakeMachine(
		DeviceMachineType type = DeviceMachineType.Door,
		string name = null,
		bool notAutomatically = false,
		Vector3 position = default,
		Vector3? forward = null,
		int powerGroup = -1,
		int positionGroup = -1,
		DevicePlacementFlags deviceFlags = DevicePlacementFlags.None,
		MachinePlacementFlags machineFlags = MachinePlacementFlags.None,
		float positionTransitionTime = 0f,
		float positionRate = 1f,
		float openTime = 2f,
		float delayTime = 0f,
		float autoRadius = 3f,
		string openSound = null,
		string closeSound = null,
		string openedSound = null,
		string closedSound = null ) => new(
			PlacementIndex: 0,
			Name: name,
			TagPath: "devices/test_machine",
			Position: position,
			Forward: forward ?? Vector3.UnitX,
			Type: type,
			PowerGroup: powerGroup,
			PositionGroup: positionGroup,
			DeviceFlags: deviceFlags,
			TagFlags: DeviceTagFlags.None,
			MachineFlags: machineFlags,
			MachineTagFlags: MachineTagFlags.None,
			NotAutomatically: notAutomatically,
			PositionTransitionTime: positionTransitionTime,
			PositionRate: positionRate,
			PowerTransitionTime: 0f,
			DepoweredPositionRate: 0f,
			OpenTime: openTime,
			DelayTime: delayTime,
			AutomaticActivationRadius: autoRadius,
			BoundingRadius: 1f,
			OpenSound: openSound,
			CloseSound: closeSound,
			OpenedSound: openedSound,
			ClosedSound: closedSound );

	static ControlDef MakeControl(
		DeviceControlType type = DeviceControlType.ToggleSwitch,
		DeviceControlTrigger triggersWhen = DeviceControlTrigger.TouchedByPlayer,
		float callValue = 0f,
		int powerGroup = -1,
		int positionGroup = -1,
		DevicePlacementFlags deviceFlags = DevicePlacementFlags.None,
		ControlPlacementFlags controlFlags = ControlPlacementFlags.None,
		string actionString = null,
		string onSound = null,
		string offSound = null,
		string denySound = null,
		bool notAutomatically = false,
		float cooldownSeconds = 0f,
		string rechargeEffect = null ) => new(
			PlacementIndex: 0,
			Name: null,
			TagPath: "devices/test_control",
			Position: Vector3.Zero,
			Forward: Vector3.UnitX,
			Type: type,
			TriggersWhen: triggersWhen,
			CallValue: callValue,
			PowerGroup: powerGroup,
			PositionGroup: positionGroup,
			DeviceFlags: deviceFlags,
			ControlFlags: controlFlags,
			NotAutomatically: notAutomatically,
			PositionRate: 2f,
			DelayTime: 0f,
			ActionString: actionString,
			OnSound: onSound,
			OffSound: offSound,
			DenySound: denySound )
		{
			CooldownSeconds = cooldownSeconds,
			RechargeEffect = rechargeEffect,
		};
}
