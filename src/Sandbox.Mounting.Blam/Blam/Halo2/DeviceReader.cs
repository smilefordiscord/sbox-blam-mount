using System;
using System.Collections.Generic;
using System.Linq;
using Blam.Halo2.Tags;

namespace Blam.Halo2;

// Inside the namespace so System.Numerics.Vector3 wins over Sandbox.Vector3 when compiled into the mount.
using Vector3 = System.Numerics.Vector3;

/// <summary>
/// Reads Halo 2 scenario device groups, machines (<c>mach</c>) and controls (<c>ctrl</c>) into engine-free <see cref="DeviceMapData"/>.
/// </summary>
public static class DeviceReader
{
	static readonly TagClass SoundClass = new( "snd!" );
	static readonly TagClass LoopingSoundClass = new( "lsnd" );
	static readonly TagClass EffectClass = new( "effe" );

	public static DeviceMapData Read( CacheFile cache )
	{
		if ( cache?.Scenario is not { Address: not 0 } scenarioTag )
			return new DeviceMapData( "halo2", cache?.Name ?? "", [], [], [] );

		var d = cache.TagData;
		var a = scenarioTag.Address;

		var objectNames = d.Elements( a + 0x48, 0x24 ).Select( e => d.CString( e, 32 ) ).ToList();

		var groups = new List<DeviceGroupDef>();
		var groupIndex = 0;
		foreach ( var e in d.Elements( a + 0xA0, 0x28 ) )
		{
			groups.Add( new DeviceGroupDef(
				Index: groupIndex++,
				Name: d.CString( e, 32 ),
				InitialValue: d.F32( e + 0x20 ),
				Flags: (DeviceGroupFlags)d.U32( e + 0x24 ) ) );
		}

		var machinePalette = d.Elements( a + 0xB0, 0x28 ).Select( cache.GetTagReference ).ToList();
		var machines = new List<MachineDef>();
		var machineElements = d.Elements( a + 0xA8, 0x48 ).ToList();
		for ( var i = 0; i < machineElements.Count; i++ )
		{
			var e = machineElements[i];
			var paletteIndex = d.I16( e );
			var placementFlags = d.U32( e + 0x4 );
			if ( paletteIndex < 0 || paletteIndex >= machinePalette.Count || machinePalette[paletteIndex] is not { Address: not 0 } tag || (placementFlags & 0x40) != 0 )
				continue;

			var nameIndex = d.I16( e + 0x2 );
			var name = nameIndex >= 0 && nameIndex < objectNames.Count ? NullIfEmpty( objectNames[nameIndex] ) : null;
			var position = d.Vec3( e + 0x8 );
			var rotation = d.Vec3( e + 0x14 );
			var powerGroup = d.I16( e + 0x34 );
			var positionGroup = d.I16( e + 0x36 );
			var deviceFlags = (DevicePlacementFlags)d.U32( e + 0x38 );
			var machineFlags = (MachinePlacementFlags)d.U32( e + 0x3C );

			var mach = MachineTag.Read( tag );
			var posRate = mach?.PositionRate ?? 0f;
			var powerRate = mach?.PowerRate ?? 0f;

			machines.Add( new MachineDef(
				PlacementIndex: i,
				Name: name,
				TagPath: NormalizePath( tag.Path ),
				Position: position,
				Forward: ForwardFromAngles( rotation ),
				Type: mach is not null ? (DeviceMachineType)(ushort)mach.Type : DeviceMachineType.Door,
				PowerGroup: powerGroup,
				PositionGroup: positionGroup,
				DeviceFlags: deviceFlags,
				TagFlags: mach is not null ? (DeviceTagFlags)mach.DeviceFlags : DeviceTagFlags.None,
				MachineFlags: machineFlags,
				MachineTagFlags: mach is not null ? (MachineTagFlags)(ushort)mach.Flags : MachineTagFlags.None,
				NotAutomatically: (placementFlags & 0x1) != 0,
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

		var controlPalette = d.Elements( a + 0xC0, 0x28 ).Select( cache.GetTagReference ).ToList();
		var controls = new List<ControlDef>();
		var controlElements = d.Elements( a + 0xB8, 0x44 ).ToList();
		for ( var i = 0; i < controlElements.Count; i++ )
		{
			var e = controlElements[i];
			var paletteIndex = d.I16( e );
			var placementFlags = d.U32( e + 0x4 );
			if ( paletteIndex < 0 || paletteIndex >= controlPalette.Count || controlPalette[paletteIndex] is not { Address: not 0 } tag || (placementFlags & 0x40) != 0 )
				continue;

			var nameIndex = d.I16( e + 0x2 );
			var name = nameIndex >= 0 && nameIndex < objectNames.Count ? NullIfEmpty( objectNames[nameIndex] ) : null;
			var position = d.Vec3( e + 0x8 );
			var rotation = d.Vec3( e + 0x14 );
			var powerGroup = d.I16( e + 0x34 );
			var positionGroup = d.I16( e + 0x36 );
			var deviceFlags = (DevicePlacementFlags)d.U32( e + 0x38 );
			var controlFlags = (ControlPlacementFlags)d.U32( e + 0x3C );

			var tc = tag.Cache;
			var td = tc.TagData;
			var ta = tag.Address;
			var isControl = tag.Class == MachineTag.ControlClass;
			var controlType = isControl ? (DeviceControlType)(ushort)td.I16( ta + 0x11C ) : DeviceControlType.ToggleSwitch;
			var triggersWhen = isControl ? (DeviceControlTrigger)(ushort)td.I16( ta + 0x11E ) : DeviceControlTrigger.TouchedByPlayer;
			var callValue = isControl ? td.F32( ta + 0x120 ) : 0f;
			var actionString = isControl ? NullIfEmpty( tc.GetString( td.U32( ta + 0x124 ) ) ) : null;
			var posRate = td.F32( ta + 0xC8 );
			var delayTime = td.F32( ta + 0x10C );

			controls.Add( new ControlDef(
				PlacementIndex: i,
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
				PositionRate: posRate,
				DelayTime: delayTime,
				ActionString: actionString,
				OnSound: isControl ? ResolveSound( tc.GetTagReference( ta + 0x128 ) ) : null,
				OffSound: isControl ? ResolveSound( tc.GetTagReference( ta + 0x130 ) ) : null,
				DenySound: isControl ? ResolveSound( tc.GetTagReference( ta + 0x138 ) ) : null ) );
		}

		return DeviceMapData.FromPlacements( "halo2", cache.Name, cache.Type == CacheType.Campaign, groups, machines, controls );
	}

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
