namespace Blam.Halo3.Tags;

public enum MachineType : short
{
	Door = 0,
	Platform = 1,
	Gear = 2,
}

// The device and machine fields of a Halo 3 mach tag: device flags 0xF8 (1 position loops), power rate 0xFC, position transition 0x104 (a rate in positions per second, as Halo 2's: 040_voi's fan_fast 1, fan_slow 0.1, warehouse fan_reallyslow 0.0588), depowered position rate 0x10C, open/close/opened/closed refs 0x118/0x128/0x138/0x148, delay 0x178, automatic activation radius 0x18C, machine type 0x190, machine flags 0x192, door open time 0x194.
public sealed record MachineTag(
	MachineType Type,
	uint DeviceFlags,
	float PositionRate,
	ushort Flags,
	float PowerRate = 0,
	float DepoweredPositionRate = 0,
	float DoorOpenTime = 0,
	float DelayTime = 0,
	float AutomaticActivationRadius = 0,
	float BoundingRadius = 0,
	TagEntry OpenEffect = null,
	TagEntry CloseEffect = null,
	TagEntry OpenedEffect = null,
	TagEntry ClosedEffect = null )
{
	public static readonly TagClass Class = new( "mach" );
	public static readonly TagClass ControlClass = new( "ctrl" );

	public bool PositionLoops => (DeviceFlags & 1) != 0;

	public static MachineTag Read( TagEntry tag )
	{
		if ( tag is not { Address: not 0 } || tag.Class != Class )
			return null;

		var d = tag.Data;
		var at = tag.Cache.Game.Offsets.Object;
		return new MachineTag(
			Type: (MachineType)d.I16( at.Object( 0x190 ) ),
			DeviceFlags: d.U32( at.Object( 0xF8 ) ),
			PositionRate: d.F32( at.Object( 0x104 ) ),
			Flags: d.U16( at.Object( 0x192 ) ),
			PowerRate: d.F32( at.Object( 0xFC ) ),
			DepoweredPositionRate: d.F32( at.Object( 0x10C ) ),
			DoorOpenTime: d.F32( at.Object( 0x194 ) ),
			DelayTime: d.F32( at.Object( 0x178 ) ),
			AutomaticActivationRadius: d.F32( at.Object( 0x18C ) ),
			BoundingRadius: d.F32( tag.Cache.Layouts.ObjectDefinition.Offset( "bounding radius" ) ),
			OpenEffect: d.Reference( at.Object( 0x118 ) ),
			CloseEffect: d.Reference( at.Object( 0x128 ) ),
			OpenedEffect: d.Reference( at.Object( 0x138 ) ),
			ClosedEffect: d.Reference( at.Object( 0x148 ) ) );
	}
}
