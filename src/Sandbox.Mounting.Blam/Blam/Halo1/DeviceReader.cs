using System;
using System.Collections.Generic;
using Blam.Halo1.TagData;
using Blam.Halo1.Tags;

namespace Blam.Halo1;

// Inside the namespace so System.Numerics.Vector3 wins over Sandbox.Vector3 when compiled into the mount.
using Vector3 = System.Numerics.Vector3;

/// <summary>
/// Reads Halo CE scenario device groups, machines (<c>mach</c>) and controls (<c>ctrl</c>) into engine-free <see cref="DeviceMapData"/>.
/// </summary>
public static class DeviceReader
{
	static readonly TagClass SoundClass = new( "snd!" );
	static readonly TagClass LoopingSoundClass = new( "lsnd" );
	static readonly TagClass EffectClass = new( "effe" );

	public static DeviceMapData Read( CacheFile cache )
	{
		if ( cache?.Scenario is not { Address: not 0 } scenarioTag )
			return new DeviceMapData( "haloce", cache?.Name ?? "", [], [], [] );

		var d = cache.TagData;
		var a = scenarioTag.Address;

		var objectNames = new List<string>();
		foreach ( var e in d.Block( a + 0x204, 0x24 ) )
			objectNames.Add( d.CString( e, 32 ) );

		var groups = new List<DeviceGroupDef>();
		var groupIndex = 0;
		foreach ( var e in d.Block( a + 0x288, 0x34 ) )
		{
			groups.Add( new DeviceGroupDef(
				Index: groupIndex++,
				Name: d.CString( e, 32 ),
				InitialValue: d.F32( e + 0x20 ),
				Flags: (DeviceGroupFlags)d.U32( e + 0x24 ) ) );
		}

		var machinePalette = new List<TagEntry>();
		foreach ( var e in d.Block( a + 0x2A0, 0x30 ) )
			machinePalette.Add( cache.GetTagReference( d, e ) );

		var machines = new List<MachineDef>();
		var placementIndex = -1;
		foreach ( var e in d.Block( a + 0x294, 0x40 ) )
		{
			placementIndex++;
			var paletteIndex = d.I16( e );
			if ( paletteIndex < 0 || paletteIndex >= machinePalette.Count || machinePalette[paletteIndex] is not { Address: not 0 } tag )
				continue;

			var nameIndex = d.I16( e + 0x2 );
			var name = nameIndex >= 0 && nameIndex < objectNames.Count ? NullIfEmpty( objectNames[nameIndex] ) : null;
			var placementFlags = d.U16( e + 0x4 );
			var position = d.Vec3( e + 0x8 );
			var rotation = d.Vec3( e + 0x14 );
			var powerGroup = d.I16( e + 0x28 );
			var positionGroup = d.I16( e + 0x2A );
			var deviceFlags = (DevicePlacementFlags)d.U32( e + 0x2C );
			var machineFlags = (MachinePlacementFlags)d.U32( e + 0x30 );

			var ta = tag.Address;
			var ml = TagLayouts.Machine;
			var machineType = tag.Class == MachineTag.Class
				? (DeviceMachineType)d.U16( ta + ml["machine type"] )
				: DeviceMachineType.Door;
			var machineTagFlags = tag.Class == MachineTag.Class
				? (MachineTagFlags)d.U16( ta + ml["machine flags"] )
				: MachineTagFlags.None;
			var tagFlags = (DeviceTagFlags)d.U32( ta + ml["device flags"] );
			var posTime = d.F32( ta + ml["position transition time"] );
			var powerTime = d.F32( ta + ml["power transition time"] );
			var depoweredTime = d.F32( ta + ml["depowered position transition time"] );
			var openTime = tag.Class == MachineTag.Class ? d.F32( ta + ml["door open time"] ) : 0f;
			var delayTime = d.F32( ta + ml["delay time"] );
			var autoRadius = d.F32( ta + ml["automatic activation radius"] );
			var boundingRadius = d.F32( ta + TagLayouts.ObjectDefinition["bounding radius"] );

			machines.Add( new MachineDef(
				PlacementIndex: placementIndex,
				Name: name,
				TagPath: NormalizePath( tag.Path ),
				Position: position,
				Forward: ForwardFromAngles( rotation ),
				Type: machineType,
				PowerGroup: powerGroup,
				PositionGroup: positionGroup,
				DeviceFlags: deviceFlags,
				TagFlags: tagFlags,
				MachineFlags: machineFlags,
				MachineTagFlags: machineTagFlags,
				NotAutomatically: (placementFlags & 0x1) != 0,
				PositionTransitionTime: posTime,
				PositionRate: posTime > 0f ? 1f / posTime : 0f,
				PowerTransitionTime: powerTime,
				DepoweredPositionRate: depoweredTime > 0f ? 1f / depoweredTime : 0f,
				OpenTime: openTime,
				DelayTime: delayTime,
				AutomaticActivationRadius: autoRadius,
				BoundingRadius: boundingRadius,
				OpenSound: ResolveSound( cache, cache.GetTagReference( d, ta + ml["open"] ) ),
				CloseSound: ResolveSound( cache, cache.GetTagReference( d, ta + ml["close"] ) ),
				OpenedSound: ResolveSound( cache, cache.GetTagReference( d, ta + ml["opened"] ) ),
				ClosedSound: ResolveSound( cache, cache.GetTagReference( d, ta + ml["closed"] ) ) ) );
		}

		var controlPalette = new List<TagEntry>();
		foreach ( var e in d.Block( a + 0x2B8, 0x30 ) )
			controlPalette.Add( cache.GetTagReference( d, e ) );

		var controls = new List<ControlDef>();
		placementIndex = -1;
		foreach ( var e in d.Block( a + 0x2AC, 0x40 ) )
		{
			placementIndex++;
			var paletteIndex = d.I16( e );
			if ( paletteIndex < 0 || paletteIndex >= controlPalette.Count || controlPalette[paletteIndex] is not { Address: not 0 } tag )
				continue;

			var nameIndex = d.I16( e + 0x2 );
			var name = nameIndex >= 0 && nameIndex < objectNames.Count ? NullIfEmpty( objectNames[nameIndex] ) : null;
			var placementFlags = d.U16( e + 0x4 );
			var position = d.Vec3( e + 0x8 );
			var rotation = d.Vec3( e + 0x14 );
			var powerGroup = d.I16( e + 0x28 );
			var positionGroup = d.I16( e + 0x2A );
			var deviceFlags = (DevicePlacementFlags)d.U32( e + 0x2C );
			var controlFlags = (ControlPlacementFlags)d.U32( e + 0x30 );

			var ta = tag.Address;
			var cl = TagLayouts.Control;
			var isControl = tag.Class == MachineTag.ControlClass;
			var controlType = isControl ? (DeviceControlType)d.U16( ta + cl["type"] ) : DeviceControlType.ToggleSwitch;
			var triggersWhen = isControl ? (DeviceControlTrigger)d.U16( ta + cl["triggers when"] ) : DeviceControlTrigger.TouchedByPlayer;
			var callValue = isControl ? d.F32( ta + cl["call value"] ) : 0f;
			var posTime = d.F32( ta + cl["position transition time"] );
			var delayTime = d.F32( ta + cl["delay time"] );

			controls.Add( new ControlDef(
				PlacementIndex: placementIndex,
				Name: name,
				TagPath: NormalizePath( tag.Path ),
				Position: position,
				Forward: ForwardFromAngles( rotation ),
				Type: controlType,
				TriggersWhen: triggersWhen,
				CallValue: callValue,
				PowerGroup: powerGroup,
				PositionGroup: positionGroup,
				DeviceFlags: deviceFlags,
				ControlFlags: controlFlags,
				NotAutomatically: (placementFlags & 0x1) != 0,
				PositionRate: posTime > 0f ? 1f / posTime : 0f,
				DelayTime: delayTime,
				ActionString: null,
				OnSound: isControl ? ResolveSound( cache, cache.GetTagReference( d, ta + cl["on"] ) ) : null,
				OffSound: isControl ? ResolveSound( cache, cache.GetTagReference( d, ta + cl["off"] ) ) : null,
				DenySound: isControl ? ResolveSound( cache, cache.GetTagReference( d, ta + cl["deny"] ) ) : null ) );
		}

		return DeviceMapData.FromPlacements( "haloce", cache.Name, cache.ScenarioType == ScenarioType.Singleplayer, groups, machines, controls );
	}

	static string ResolveSound( CacheFile cache, TagEntry tag )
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
				var effect = new EffectTag( cache, tag );
				foreach ( var ev in effect.Events )
				{
					foreach ( var part in ev.Parts )
					{
						if ( part.Type?.Class == SoundClass && !string.IsNullOrEmpty( part.Type.Path ) )
							return NormalizePath( part.Type.Path );
					}
				}
			}
			catch ( Exception )
			{
			}
		}

		return null;
	}

	static Vector3 ForwardFromAngles( Vector3 rotation )
	{
		var (sy, cy) = MathF.SinCos( rotation.X );
		var (sp, cp) = MathF.SinCos( rotation.Y );
		var (sr, cr) = MathF.SinCos( rotation.Z );
		return new Vector3( cy * cp, sy * cr - cy * sp * sr, cy * sp * cr + sy * sr );
	}

	static string NormalizePath( string path ) => string.IsNullOrEmpty( path ) ? "" : path.Replace( '\\', '/' );

	static string NullIfEmpty( string s ) => string.IsNullOrEmpty( s ) ? null : s;
}
