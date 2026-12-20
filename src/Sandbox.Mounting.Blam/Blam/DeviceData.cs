using System;
using System.Collections.Generic;
using System.Linq;

namespace Blam;

// Inside the namespace so System.Numerics.Vector3 wins over Sandbox.Vector3 when compiled into the mount.
using Vector3 = System.Numerics.Vector3;

public enum DeviceMachineType : ushort
{
	Door = 0,
	Platform = 1,
	Gear = 2,
}

public enum DeviceControlType : ushort
{
	ToggleSwitch = 0,
	OnButton = 1,
	OffButton = 2,
	CallButton = 3,
	Health = 4,
}

public enum DeviceControlTrigger : ushort
{
	TouchedByPlayer = 0,
	Destroyed = 1,
}

[Flags]
public enum DeviceGroupFlags : uint
{
	None = 0,
	CanChangeOnlyOnce = 1 << 0,
}

[Flags]
public enum DevicePlacementFlags : uint
{
	None = 0,
	InitiallyOpen = 1 << 0,
	InitiallyOff = 1 << 1,
	CanChangeOnlyOnce = 1 << 2,
	PositionReversed = 1 << 3,
	NotUsableFromAnySide = 1 << 4,
	ClosesWithoutPower = 1 << 5,
}

[Flags]
public enum DeviceTagFlags : uint
{
	None = 0,
	PositionLoops = 1 << 0,
	PositionNotInterpolated = 1 << 1,
	AllowInterpolation = 1 << 2,
}

[Flags]
public enum MachinePlacementFlags : uint
{
	None = 0,
	DoesNotOperateAutomatically = 1 << 0,
	OneSided = 1 << 1,
	NeverAppearsLocked = 1 << 2,
	OpenedByMeleeAttack = 1 << 3,
	OneSidedForPlayer = 1 << 4,
	DoesNotCloseAutomatically = 1 << 5,
	IgnoresPlayer = 1 << 6,
	IgnoresAi = 1 << 7,
	NeverClosesOnPlayer = 1 << 8,
}

[Flags]
public enum MachineTagFlags : ushort
{
	None = 0,
	PathfindingObstacle = 1 << 0,
	ButNotWhenOpen = 1 << 1,
	Elevator = 1 << 2,
	IsPortalBlocker = 1 << 3,
}

[Flags]
public enum ControlPlacementFlags : uint
{
	None = 0,
	UsableFromBothSides = 1 << 0,
}

public enum ControlDenyReason
{
	None = 0,
	Disabled,
	DestroyedTriggerOnly,
	Unpowered,
	AlreadyUsed,
	Locked,
	AlreadyAtTarget,
	CoolingDown,
}

public enum DeviceEventKind
{
	MachineOpening,
	MachineClosing,
	MachineOpened,
	MachineClosed,
	ControlOn,
	ControlOff,
	ControlDenied,
}

public readonly record struct DeviceEvent( DeviceEventKind Kind, int Index, string SoundPath );

/// <summary>
/// A scenario device group shared by machines and controls (powers or positions them together).
/// </summary>
public sealed record DeviceGroupDef( int Index, string Name, float InitialValue, DeviceGroupFlags Flags )
{
	public bool CanChangeOnlyOnce => (Flags & DeviceGroupFlags.CanChangeOnlyOnce) != 0;
}

/// <summary>
/// A placed machine (<c>mach</c>) from a Halo CE, Halo 2 or Halo 3 scenario.
/// Positions and radii are in Halo world units; rates are in positions per second; times are in seconds.
/// </summary>
public sealed record MachineDef(
	int PlacementIndex,
	string Name,
	string TagPath,
	Vector3 Position,
	Vector3 Forward,
	DeviceMachineType Type,
	int PowerGroup,
	int PositionGroup,
	DevicePlacementFlags DeviceFlags,
	DeviceTagFlags TagFlags,
	MachinePlacementFlags MachineFlags,
	MachineTagFlags MachineTagFlags,
	bool NotAutomatically,
	float PositionTransitionTime,
	float PositionRate,
	float PowerTransitionTime,
	float DepoweredPositionRate,
	float OpenTime,
	float DelayTime,
	float AutomaticActivationRadius,
	float BoundingRadius,
	string OpenSound,
	string CloseSound,
	string OpenedSound,
	string ClosedSound )
{
	public bool InitiallyOpen => (DeviceFlags & DevicePlacementFlags.InitiallyOpen) != 0;
	public bool InitiallyOff => (DeviceFlags & DevicePlacementFlags.InitiallyOff) != 0;
	public bool CanChangeOnlyOnce => (DeviceFlags & DevicePlacementFlags.CanChangeOnlyOnce) != 0;
	public bool PositionReversed => (DeviceFlags & DevicePlacementFlags.PositionReversed) != 0;
	public bool ClosesWithoutPower => (DeviceFlags & DevicePlacementFlags.ClosesWithoutPower) != 0;
	public bool PositionLoops => (TagFlags & DeviceTagFlags.PositionLoops) != 0;

	public bool DoesNotOperateAutomatically => (MachineFlags & MachinePlacementFlags.DoesNotOperateAutomatically) != 0;
	public bool OneSided => (MachineFlags & (MachinePlacementFlags.OneSided | MachinePlacementFlags.OneSidedForPlayer)) != 0;
	public bool NeverAppearsLocked => (MachineFlags & MachinePlacementFlags.NeverAppearsLocked) != 0;
	public bool OpenedByMeleeAttack => (MachineFlags & MachinePlacementFlags.OpenedByMeleeAttack) != 0;
	public bool DoesNotCloseAutomatically => (MachineFlags & MachinePlacementFlags.DoesNotCloseAutomatically) != 0;
	public bool IgnoresPlayer => (MachineFlags & MachinePlacementFlags.IgnoresPlayer) != 0;
	public bool NeverClosesOnPlayer => (MachineFlags & MachinePlacementFlags.NeverClosesOnPlayer) != 0;
	public bool IsElevator => (MachineTagFlags & MachineTagFlags.Elevator) != 0;

	// Scripts reach a device by its object name or through its device groups, so one with neither never changes from how it starts.
	public bool Scriptable => !string.IsNullOrEmpty( Name ) || PowerGroup >= 0 || PositionGroup >= 0;

	/// <summary>
	/// Travel rate in positions per second (0 means instant).
	/// </summary>
	public float EffectivePositionRate => PositionRate > 0f ? PositionRate : PositionTransitionTime > 0f ? 1f / PositionTransitionTime : 0f;

	/// <summary>
	/// Activation sphere radius in Halo world units for automatic doors.
	/// Halo falls back to the object's bounding radius when the tag's automatic activation radius is 0.
	/// </summary>
	public float EffectiveActivationRadius => AutomaticActivationRadius > 1e-4f ? AutomaticActivationRadius : BoundingRadius > 1e-4f ? BoundingRadius : 1.5f;
}

/// <summary>
/// A placed control switch or button (<c>ctrl</c>) from a Halo CE, Halo 2 or Halo 3 scenario.
/// </summary>
public sealed record ControlDef(
	int PlacementIndex,
	string Name,
	string TagPath,
	Vector3 Position,
	Vector3 Forward,
	DeviceControlType Type,
	DeviceControlTrigger TriggersWhen,
	float CallValue,
	int PowerGroup,
	int PositionGroup,
	DevicePlacementFlags DeviceFlags,
	ControlPlacementFlags ControlFlags,
	bool NotAutomatically,
	float PositionRate,
	float DelayTime,
	string ActionString,
	string OnSound,
	string OffSound,
	string DenySound )
{
	public bool InitiallyOpen => (DeviceFlags & DevicePlacementFlags.InitiallyOpen) != 0;
	public bool InitiallyOff => (DeviceFlags & DevicePlacementFlags.InitiallyOff) != 0;
	public bool CanChangeOnlyOnce => (DeviceFlags & DevicePlacementFlags.CanChangeOnlyOnce) != 0;
	public bool PositionReversed => (DeviceFlags & DevicePlacementFlags.PositionReversed) != 0;
	public bool NotUsableFromAnySide => (DeviceFlags & DevicePlacementFlags.NotUsableFromAnySide) != 0;
	public bool UsableFromBothSides => (ControlFlags & ControlPlacementFlags.UsableFromBothSides) != 0;

	// Cooldown seconds and player recharge effect read from tags, kept internal so Blam snapshot hashes stay unchanged.
	internal float CooldownSeconds { get; init; }
	internal string RechargeEffect { get; init; }
	internal bool IsHealthStation => Type == DeviceControlType.Health;
}

/// <summary>
/// All device groups, machines and controls read from a scenario.
/// </summary>
public sealed record DeviceMapData(
	string GameIdent,
	string MapName,
	IReadOnlyList<DeviceGroupDef> DeviceGroups,
	IReadOnlyList<MachineDef> Machines,
	IReadOnlyList<ControlDef> Controls,
	bool Campaign = false )
{
	public bool IsEmpty => Machines.Count == 0 && Controls.Count == 0;

	// The devices the scene places when the level loads: every game's scene leaves out (or disables) placements only scripts create, so the device readers drop them here too.
	public static DeviceMapData FromPlacements( string gameIdent, string mapName, bool campaign, IReadOnlyList<DeviceGroupDef> groups, IEnumerable<MachineDef> machines, IEnumerable<ControlDef> controls ) =>
		new( gameIdent, mapName, groups, machines.Where( m => !m.NotAutomatically ).ToList(), controls.Where( c => !c.NotAutomatically ).ToList(), campaign );
}

/// <summary>
/// Pure-C# simulation of Halo device groups, automatic doors, platforms and control switches.
/// Engine-free so it runs identically in gameplay and in headless Tier 1 tests.
/// </summary>
public sealed class DeviceRuntimeState
{
	/// <summary>
	/// Fallback hold duration (seconds) for an automatic proximity door whose tag leaves DoorOpenTime at 0.
	/// </summary>
	public const float DefaultDoorOpenTime = 2.0f;

	const float Epsilon = 1e-4f;

	public sealed class GroupState
	{
		public DeviceGroupDef Def { get; }
		public float DesiredValue { get; internal set; }
		public bool Changed { get; internal set; }

		internal GroupState( DeviceGroupDef def )
		{
			Def = def;
			DesiredValue = Math.Clamp( def.InitialValue, 0f, 1f );
		}
	}

	public sealed class MachineState
	{
		public MachineDef Def { get; }
		public float ActualPosition { get; internal set; }
		public float LocalDesiredPosition { get; internal set; }
		public float LastDesiredPosition { get; internal set; }
		public float OpenTimer { get; internal set; }
		public float DelayTimer { get; internal set; }
		public bool UsedOnce { get; internal set; }

		// False once the game has nothing to move for it (no scene object, no position animation): it then holds still and makes no sound.
		public bool Enabled { get; internal set; } = true;

		// A door only a mission script opens: named or grouped, not driven by any control, and either not operating automatically or unpowered at the start.
		public bool ScriptOnlyDoor { get; internal set; }

		internal int MoveDirection;
		internal bool ActorNearby;

		public float VisualPosition => Def.PositionReversed ? 1f - ActualPosition : ActualPosition;
		public bool IsGear => Def.Type == DeviceMachineType.Gear;

		internal MachineState( MachineDef def, float initialPosition )
		{
			Def = def;
			ActualPosition = Math.Clamp( initialPosition, 0f, 1f );
			LocalDesiredPosition = ActualPosition;
			LastDesiredPosition = ActualPosition;
		}
	}

	public sealed class ControlState
	{
		public ControlDef Def { get; }
		public float ActualPosition { get; internal set; }
		public float LocalDesiredPosition { get; internal set; }
		public bool UsedOnce { get; internal set; }

		internal float CooldownRemaining { get; set; }
		internal bool IsCoolingDown => CooldownRemaining > Epsilon;
		internal bool IsUnavailable => Def.IsHealthStation && (IsCoolingDown || (Def.CanChangeOnlyOnce && UsedOnce));

		public float VisualPosition => Def.PositionReversed ? 1f - ActualPosition : ActualPosition;

		internal ControlState( ControlDef def, float initialPosition )
		{
			Def = def;
			ActualPosition = Math.Clamp( initialPosition, 0f, 1f );
			LocalDesiredPosition = ActualPosition;
		}
	}

	readonly GroupState[] _groups;
	readonly MachineState[] _machines;
	readonly ControlState[] _controls;

	public DeviceMapData Data { get; }
	public IReadOnlyList<GroupState> Groups => _groups;
	public IReadOnlyList<MachineState> Machines => _machines;
	public IReadOnlyList<ControlState> Controls => _controls;

	public DeviceRuntimeState( DeviceMapData data )
	{
		Data = data ?? throw new ArgumentNullException( nameof( data ) );

		_groups = new GroupState[data.DeviceGroups.Count];
		for ( var i = 0; i < _groups.Length; i++ )
			_groups[i] = new GroupState( data.DeviceGroups[i] );

		_machines = new MachineState[data.Machines.Count];
		for ( var i = 0; i < _machines.Length; i++ )
		{
			var def = data.Machines[i];
			var initial = def.PositionGroup >= 0 && def.PositionGroup < _groups.Length
				? _groups[def.PositionGroup].DesiredValue
				: def.InitiallyOpen ? 1f : 0f;
			_machines[i] = new MachineState( def, initial );
		}

		_controls = new ControlState[data.Controls.Count];
		for ( var i = 0; i < _controls.Length; i++ )
		{
			var def = data.Controls[i];
			var initial = def.PositionGroup >= 0 && def.PositionGroup < _groups.Length
				? _groups[def.PositionGroup].DesiredValue
				: def.InitiallyOpen ? 1f : 0f;
			_controls[i] = new ControlState( def, initial );
		}

		for ( var i = 0; i < _machines.Length; i++ )
		{
			var def = _machines[i].Def;
			// A control drives a machine by setting the group the machine takes its position or its power from.
			var controlled = data.Controls.Any( c => !c.NotUsableFromAnySide && c.PositionGroup >= 0 && (c.PositionGroup == def.PositionGroup || c.PositionGroup == def.PowerGroup) );
			_machines[i].ScriptOnlyDoor = def.Type == DeviceMachineType.Door && def.Scriptable && !controlled
				&& (def.DoesNotOperateAutomatically || GetPower( def.PowerGroup, def.InitiallyOff ) <= Epsilon);
		}
	}

	// Campaign scripts don't run here, so with this on a script-only door works like an automatic one (opens on approach, powered); off in multiplayer.
	public bool CampaignFallback { get; set; }

	// Stops a machine for good: it no longer moves, reacts to anyone or makes sounds.
	public void DisableMachine( int machineIndex )
	{
		if ( machineIndex < 0 || machineIndex >= _machines.Length )
			return;
		var machine = _machines[machineIndex];
		machine.Enabled = false;
		machine.MoveDirection = 0;
		machine.ActorNearby = false;
	}

	public float GetPower( int powerGroup, bool initiallyOff ) =>
		powerGroup >= 0 && powerGroup < _groups.Length
			? _groups[powerGroup].DesiredValue
			: initiallyOff ? 0f : 1f;

	public bool IsMachinePowered( int machineIndex )
	{
		if ( machineIndex < 0 || machineIndex >= _machines.Length )
			return false;
		var machine = _machines[machineIndex];
		if ( CampaignFallback && machine.ScriptOnlyDoor )
			return true;
		var def = machine.Def;
		return GetPower( def.PowerGroup, def.InitiallyOff ) > Epsilon;
	}

	public bool IsControlPowered( int controlIndex )
	{
		if ( controlIndex < 0 || controlIndex >= _controls.Length )
			return false;
		var def = _controls[controlIndex].Def;
		return GetPower( def.PowerGroup, def.InitiallyOff ) > Epsilon;
	}

	public float GetMachineDesiredPosition( int machineIndex )
	{
		var machine = _machines[machineIndex];
		var pg = machine.Def.PositionGroup;
		return pg >= 0 && pg < _groups.Length ? _groups[pg].DesiredValue : machine.LocalDesiredPosition;
	}

	public float GetControlDesiredPosition( int controlIndex )
	{
		var control = _controls[controlIndex];
		var pg = control.Def.PositionGroup;
		return pg >= 0 && pg < _groups.Length ? _groups[pg].DesiredValue : control.LocalDesiredPosition;
	}

	/// <summary>
	/// Attempts to change a device group's desired value, honouring <see cref="DeviceGroupFlags.CanChangeOnlyOnce"/> unless <paramref name="force"/> is true.
	/// Returns true if the group's value changed.
	/// </summary>
	public bool TrySetGroupValue( int groupIndex, float targetValue, bool force = false )
	{
		if ( groupIndex < 0 || groupIndex >= _groups.Length )
			return false;

		var group = _groups[groupIndex];
		targetValue = Math.Clamp( targetValue, 0f, 1f );

		if ( !force && group.Def.CanChangeOnlyOnce && group.Changed )
			return false;

		if ( MathF.Abs( group.DesiredValue - targetValue ) <= Epsilon )
			return false;

		group.DesiredValue = targetValue;
		group.Changed = true;
		return true;
	}

	/// <summary>
	/// Evaluates whether a player can press/activate the given control right now, and computes the target value it would apply.
	/// </summary>
	public bool CanActivateControl( int controlIndex, out ControlDenyReason reason ) =>
		TryComputeControlTarget( controlIndex, destroyedTrigger: false, out _, out reason );

	bool TryComputeControlTarget( int controlIndex, bool destroyedTrigger, out float targetValue, out ControlDenyReason reason )
	{
		targetValue = 0f;
		reason = ControlDenyReason.None;

		if ( controlIndex < 0 || controlIndex >= _controls.Length )
		{
			reason = ControlDenyReason.Disabled;
			return false;
		}

		var control = _controls[controlIndex];
		var def = control.Def;

		if ( def.NotUsableFromAnySide )
		{
			reason = ControlDenyReason.Disabled;
			return false;
		}

		if ( !destroyedTrigger && def.TriggersWhen == DeviceControlTrigger.Destroyed )
		{
			reason = ControlDenyReason.DestroyedTriggerOnly;
			return false;
		}

		if ( !IsControlPowered( controlIndex ) )
		{
			reason = ControlDenyReason.Unpowered;
			return false;
		}

		if ( def.CanChangeOnlyOnce && control.UsedOnce )
		{
			reason = ControlDenyReason.AlreadyUsed;
			return false;
		}

		if ( control.CooldownRemaining > Epsilon )
		{
			reason = ControlDenyReason.CoolingDown;
			return false;
		}

		var hasGroup = def.PositionGroup >= 0 && def.PositionGroup < _groups.Length;
		if ( hasGroup && _groups[def.PositionGroup].Def.CanChangeOnlyOnce && _groups[def.PositionGroup].Changed )
		{
			reason = ControlDenyReason.Locked;
			return false;
		}

		var current = hasGroup ? _groups[def.PositionGroup].DesiredValue : control.LocalDesiredPosition;
		switch ( def.Type )
		{
			case DeviceControlType.ToggleSwitch:
				targetValue = current >= 0.5f ? 0f : 1f;
				return true;

			case DeviceControlType.OnButton:
				targetValue = 1f;
				if ( current >= 1f - Epsilon )
				{
					reason = ControlDenyReason.AlreadyAtTarget;
					return false;
				}
				return true;

			case DeviceControlType.OffButton:
				targetValue = 0f;
				if ( current <= Epsilon )
				{
					reason = ControlDenyReason.AlreadyAtTarget;
					return false;
				}
				return true;

			case DeviceControlType.CallButton:
				targetValue = Math.Clamp( def.CallValue, 0f, 1f );
				if ( MathF.Abs( current - targetValue ) <= Epsilon )
				{
					reason = ControlDenyReason.AlreadyAtTarget;
					return false;
				}
				return true;

			case DeviceControlType.Health:
				targetValue = 1f;
				return true;

			default:
				reason = ControlDenyReason.Disabled;
				return false;
		}
	}

	/// <summary>
	/// Activates a player-pressed control, updating its position group (or local state) and emitting an On/Off or Deny event.
	/// </summary>
	public bool ActivateControl( int controlIndex, List<DeviceEvent> events = null ) =>
		ActivateControlInternal( controlIndex, destroyedTrigger: false, events );

	/// <summary>
	/// Activates a control configured with <see cref="DeviceControlTrigger.Destroyed"/> when destroyed/damaged.
	/// </summary>
	public bool TriggerControlDestroyed( int controlIndex, List<DeviceEvent> events = null )
	{
		if ( controlIndex < 0 || controlIndex >= _controls.Length )
			return false;
		if ( _controls[controlIndex].Def.TriggersWhen != DeviceControlTrigger.Destroyed )
			return false;
		return ActivateControlInternal( controlIndex, destroyedTrigger: true, events );
	}

	bool ActivateControlInternal( int controlIndex, bool destroyedTrigger, List<DeviceEvent> events )
	{
		if ( controlIndex < 0 || controlIndex >= _controls.Length )
			return false;

		var control = _controls[controlIndex];
		var def = control.Def;

		if ( !TryComputeControlTarget( controlIndex, destroyedTrigger, out var target, out _ ) )
		{
			events?.Add( new DeviceEvent( DeviceEventKind.ControlDenied, controlIndex, def.DenySound ) );
			return false;
		}

		if ( def.IsHealthStation )
		{
			if ( def.PositionGroup >= 0 && def.PositionGroup < _groups.Length )
				TrySetGroupValue( def.PositionGroup, target );
			control.LocalDesiredPosition = 1f;
			control.ActualPosition = 1f;
			control.UsedOnce = true;
			if ( !def.CanChangeOnlyOnce && def.CooldownSeconds > 0f )
				control.CooldownRemaining = def.CooldownSeconds;
			events?.Add( new DeviceEvent( DeviceEventKind.ControlOn, controlIndex, def.OnSound ) );
			return true;
		}

		var changed = def.PositionGroup >= 0 && def.PositionGroup < _groups.Length
			? TrySetGroupValue( def.PositionGroup, target )
			: ApplyLocalControlTarget( control, target );

		if ( !changed )
		{
			events?.Add( new DeviceEvent( DeviceEventKind.ControlDenied, controlIndex, def.DenySound ) );
			return false;
		}

		control.UsedOnce = true;
		var isOn = target >= 0.5f;
		events?.Add( new DeviceEvent(
			isOn ? DeviceEventKind.ControlOn : DeviceEventKind.ControlOff,
			controlIndex,
			isOn ? def.OnSound : def.OffSound ) );
		return true;
	}

	static bool ApplyLocalControlTarget( ControlState control, float target )
	{
		if ( MathF.Abs( control.LocalDesiredPosition - target ) <= Epsilon )
			return false;
		control.LocalDesiredPosition = target;
		return true;
	}

	/// <summary>
	/// Attempts to open a machine flagged <see cref="MachinePlacementFlags.OpenedByMeleeAttack"/>.
	/// </summary>
	public bool TryMeleeOpenMachine( int machineIndex )
	{
		if ( machineIndex < 0 || machineIndex >= _machines.Length )
			return false;

		var machine = _machines[machineIndex];
		var def = machine.Def;
		if ( !machine.Enabled || !def.OpenedByMeleeAttack || !IsMachinePowered( machineIndex ) )
			return false;
		if ( def.CanChangeOnlyOnce && machine.UsedOnce )
			return false;

		var changed = def.PositionGroup >= 0 && def.PositionGroup < _groups.Length
			? TrySetGroupValue( def.PositionGroup, 1f )
			: SetLocalMachineTarget( machine, 1f );

		if ( changed )
		{
			machine.UsedOnce = true;
			machine.OpenTimer = 0f;
		}
		return changed;
	}

	static bool SetLocalMachineTarget( MachineState machine, float target )
	{
		target = Math.Clamp( target, 0f, 1f );
		if ( MathF.Abs( machine.LocalDesiredPosition - target ) <= Epsilon )
			return false;
		machine.LocalDesiredPosition = target;
		return true;
	}

	/// <summary>
	/// Evaluates automatic proximity doors and auto-close timers against nearby actors (positions in Halo world units).
	/// Host-side only in multiplayer; returns true if any group or machine target changed.
	/// </summary>
	public bool UpdateProximity( ReadOnlySpan<Vector3> actorPositions, float dt )
	{
		var anyChanged = false;
		for ( var i = 0; i < _machines.Length; i++ )
		{
			var machine = _machines[i];
			var def = machine.Def;
			if ( def.Type != DeviceMachineType.Door || !machine.Enabled )
				continue;

			var fallback = CampaignFallback && machine.ScriptOnlyDoor;
			var automatic = !def.DoesNotOperateAutomatically || fallback;
			var powered = IsMachinePowered( i );
			var nearby = false;
			var activate = false;

			if ( (!def.IgnoresPlayer || fallback) && actorPositions.Length > 0 )
			{
				var radius = def.EffectiveActivationRadius;
				var radiusSq = radius * radius;
				for ( var a = 0; a < actorPositions.Length; a++ )
				{
					var offset = actorPositions[a] - def.Position;
					if ( offset.LengthSquared() > radiusSq )
						continue;

					nearby = true;
					if ( !automatic || !powered )
						continue;

					// Halo one-sided doors reject opening from the front (+Forward) while closed.
					if ( def.OneSided && machine.ActualPosition <= Epsilon && Vector3.Dot( offset, def.Forward ) > 0f )
						continue;

					activate = true;
					break;
				}
			}

			machine.ActorNearby = nearby;

			if ( activate && !(def.CanChangeOnlyOnce && machine.UsedOnce) )
			{
				var changed = def.PositionGroup >= 0 && def.PositionGroup < _groups.Length
					? TrySetGroupValue( def.PositionGroup, 1f )
					: SetLocalMachineTarget( machine, 1f );
				if ( changed )
				{
					machine.UsedOnce = true;
					anyChanged = true;
				}
				machine.OpenTimer = 0f;
			}

			// Auto-close logic once fully open.
			if ( machine.ActualPosition >= 1f - Epsilon )
			{
				var blockedByPlayer = nearby && (def.NeverClosesOnPlayer || automatic);
				if ( blockedByPlayer )
				{
					machine.OpenTimer = 0f;
				}
				else if ( !def.DoesNotCloseAutomatically && (!def.DoesNotOperateAutomatically || def.OpenTime > 0f) )
				{
					var holdTime = def.OpenTime > 0f ? def.OpenTime : DefaultDoorOpenTime;
					machine.OpenTimer += MathF.Max( dt, 0f );
					if ( machine.OpenTimer >= holdTime )
					{
						var changed = def.PositionGroup >= 0 && def.PositionGroup < _groups.Length
							? TrySetGroupValue( def.PositionGroup, 0f )
							: SetLocalMachineTarget( machine, 0f );
						if ( changed )
							anyChanged = true;
						machine.OpenTimer = 0f;
					}
				}
			}
			else
			{
				machine.OpenTimer = 0f;
			}
		}

		return anyChanged;
	}

	/// <summary>
	/// Advances all non-gear machines and controls by <paramref name="dt"/> seconds.
	/// </summary>
	public void Step( float dt, List<DeviceEvent> events = null )
	{
		if ( dt < 0f )
			dt = 0f;

		for ( var i = 0; i < _machines.Length; i++ )
		{
			var machine = _machines[i];
			var def = machine.Def;
			if ( def.Type == DeviceMachineType.Gear || !machine.Enabled )
				continue;

			var powered = IsMachinePowered( i );
			var desired = GetMachineDesiredPosition( i );
			if ( !powered && def.ClosesWithoutPower )
				desired = 0f;

			// Trigger delay timer whenever desired target changes.
			if ( MathF.Abs( desired - machine.LastDesiredPosition ) > Epsilon )
			{
				machine.LastDesiredPosition = desired;
				if ( def.DelayTime > 0f )
					machine.DelayTimer = def.DelayTime;
			}

			if ( machine.DelayTimer > 0f )
			{
				machine.DelayTimer = MathF.Max( 0f, machine.DelayTimer - dt );
				if ( machine.DelayTimer > 0f )
					continue;
			}

			var rate = powered
				? def.EffectivePositionRate
				: def.DepoweredPositionRate > 0f
					? def.DepoweredPositionRate
					: def.ClosesWithoutPower ? def.EffectivePositionRate : -1f;

			// Unpowered machines without a depowered rate hold still.
			if ( !powered && rate < 0f )
			{
				machine.MoveDirection = 0;
				continue;
			}

			var prev = machine.ActualPosition;
			var delta = desired - prev;
			if ( MathF.Abs( delta ) <= Epsilon )
			{
				machine.ActualPosition = desired;
				machine.MoveDirection = 0;
				continue;
			}

			var dir = delta > 0f ? 1 : -1;
			if ( dir > 0 && machine.MoveDirection <= 0 )
				events?.Add( new DeviceEvent( DeviceEventKind.MachineOpening, i, def.OpenSound ) );
			else if ( dir < 0 && machine.MoveDirection >= 0 )
				events?.Add( new DeviceEvent( DeviceEventKind.MachineClosing, i, def.CloseSound ) );
			machine.MoveDirection = dir;

			if ( rate <= 0f )
			{
				machine.ActualPosition = desired;
			}
			else
			{
				var step = rate * dt;
				machine.ActualPosition = MathF.Abs( delta ) <= step ? desired : prev + dir * step;
			}

			if ( prev < 1f - Epsilon && machine.ActualPosition >= 1f - Epsilon )
			{
				machine.ActualPosition = 1f;
				machine.MoveDirection = 0;
				events?.Add( new DeviceEvent( DeviceEventKind.MachineOpened, i, def.OpenedSound ) );
			}
			else if ( prev > Epsilon && machine.ActualPosition <= Epsilon )
			{
				machine.ActualPosition = 0f;
				machine.MoveDirection = 0;
				events?.Add( new DeviceEvent( DeviceEventKind.MachineClosed, i, def.ClosedSound ) );
			}
		}

		for ( var i = 0; i < _controls.Length; i++ )
		{
			var control = _controls[i];
			if ( control.CooldownRemaining > 0f )
			{
				control.CooldownRemaining = MathF.Max( 0f, control.CooldownRemaining - dt );
				if ( control.CooldownRemaining <= Epsilon )
				{
					control.CooldownRemaining = 0f;
					control.LocalDesiredPosition = 0f;
					control.ActualPosition = 0f;
				}
			}

			var desired = GetControlDesiredPosition( i );
			var delta = desired - control.ActualPosition;
			if ( MathF.Abs( delta ) <= Epsilon )
			{
				control.ActualPosition = desired;
				continue;
			}

			var rate = control.Def.PositionRate > 0f ? control.Def.PositionRate : 2f;
			var step = rate * dt;
			control.ActualPosition = MathF.Abs( delta ) <= step
				? desired
				: control.ActualPosition + MathF.Sign( delta ) * step;
		}
	}

	/// <summary>
	/// Convenience tick combining <see cref="UpdateProximity"/> and <see cref="Step(float, List{DeviceEvent})"/>.
	/// </summary>
	public bool Step( float dt, ReadOnlySpan<Vector3> actorPositions, List<DeviceEvent> events = null )
	{
		var changed = UpdateProximity( actorPositions, dt );
		Step( dt, events );
		return changed;
	}

	/// <summary>
	/// Applies host-replicated group state on a client.
	/// </summary>
	public void ApplySyncedGroup( int groupIndex, float desiredValue, bool changed )
	{
		if ( groupIndex < 0 || groupIndex >= _groups.Length )
			return;
		_groups[groupIndex].DesiredValue = Math.Clamp( desiredValue, 0f, 1f );
		_groups[groupIndex].Changed = changed;
	}

	/// <summary>
	/// Applies host-replicated machine state on a client.
	/// </summary>
	public void ApplySyncedMachine( int machineIndex, float actualPosition, float localDesiredPosition, bool usedOnce )
	{
		if ( machineIndex < 0 || machineIndex >= _machines.Length )
			return;
		var m = _machines[machineIndex];
		m.ActualPosition = Math.Clamp( actualPosition, 0f, 1f );
		m.LocalDesiredPosition = Math.Clamp( localDesiredPosition, 0f, 1f );
		m.UsedOnce = usedOnce;
	}

	/// <summary>
	/// Applies host-replicated control usage state on a client.
	/// </summary>
	public void ApplySyncedControl( int controlIndex, float localDesiredPosition, bool usedOnce, float cooldownRemaining = 0f )
	{
		if ( controlIndex < 0 || controlIndex >= _controls.Length )
			return;
		var c = _controls[controlIndex];
		c.LocalDesiredPosition = Math.Clamp( localDesiredPosition, 0f, 1f );
		c.UsedOnce = usedOnce;
		c.CooldownRemaining = MathF.Max( 0f, cooldownRemaining );
		if ( c.Def.IsHealthStation )
			c.ActualPosition = c.IsUnavailable ? 1f : 0f;
	}
}
