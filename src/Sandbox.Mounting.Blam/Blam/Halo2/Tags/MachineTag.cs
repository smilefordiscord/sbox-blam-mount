namespace Blam.Halo2.Tags;

public enum MachineType : short
{
	Door = 0,
	Platform = 1,
	/// <summary>Runs through its positions continuously (Zanzibar's wheel and flywheels).</summary>
	Gear = 2,
}

/// <summary>
/// The parts of a Halo 2 machine (<c>mach</c>, a device) that drive its position animation.
/// </summary>
/// <remarks>
/// Device fields (after the object's): power transition 0xC0 and acceleration 0xC4, position transition 0xC8 and
/// acceleration 0xCC, depowered position transition 0xD0 / acceleration 0xD4; machine type 0x11C, flags 0x11E. The
/// transition fields hold rates in the maps, positions per second: Zanzibar's wheel has 1/30 and its flywheels 1/5,
/// and MCC turns them once every 30.0 s and 5.0 s (measured live from their node matrices).
/// </remarks>
public sealed record MachineTag(
	MachineType Type,
	int Flags,
	float PositionRate,
	float PowerRate,
	uint DeviceFlags = 0,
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

	/// <summary>
	/// A machine tag's fields, or null for another kind of tag.
	/// </summary>
	public static MachineTag Read( TagEntry tag )
	{
		if ( tag is null || tag.Class != Class || tag.Address == 0 )
			return null;

		var cache = tag.Cache;
		var data = cache.TagData;
		var a = tag.Address;
		return new MachineTag(
			Type: (MachineType)data.I16( a + 0x11C ),
			Flags: data.U16( a + 0x11E ),
			PositionRate: data.F32( a + 0xC8 ),
			PowerRate: data.F32( a + 0xC0 ),
			DeviceFlags: data.U32( a + 0xBC ),
			DepoweredPositionRate: data.F32( a + 0xD0 ),
			DoorOpenTime: data.F32( a + 0x120 ),
			DelayTime: data.F32( a + 0x10C ),
			AutomaticActivationRadius: data.F32( a + 0x118 ),
			BoundingRadius: data.F32( a + 0x04 ),
			OpenEffect: cache.GetTagReference( a + 0xDC ),
			CloseEffect: cache.GetTagReference( a + 0xE4 ),
			OpenedEffect: cache.GetTagReference( a + 0xEC ),
			ClosedEffect: cache.GetTagReference( a + 0xF4 ) );
	}
}
