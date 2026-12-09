using Blam.Halo1.TagData;

namespace Blam.Halo1.Tags;

public enum MachineType : ushort
{
	Door = 0,
	Platform = 1,
	/// <summary>Runs through its positions over and over while powered.</summary>
	Gear = 2,
}

/// <summary>
/// Reader for the parts of <c>mach</c> (machine) tags the mount uses.
/// </summary>
/// <remarks>
/// Machines are devices, which are objects: the machine fields follow the object and device
/// definitions (offsets from TagLayouts.Machine; a control has the same device fields). The device's
/// position transition time is in seconds to go from position 0 to 1; the cache also stores its
/// inverse in ticks.
/// </remarks>
public static class MachineTag
{
	public static readonly TagClass Class = new( "mach" );

	/// <summary>
	/// The machine's type, or null if the tag isn't a machine.
	/// </summary>
	public static MachineType? GetType( CacheFile cache, TagEntry tag ) =>
		tag?.Class == Class ? (MachineType)cache.TagData.U16( tag.Address + TagLayouts.Machine["machine type"] ) : null;

	/// <summary>
	/// Whether the machine is an elevator (bit 2 of the machine flags).
	/// </summary>
	public static bool IsElevator( CacheFile cache, TagEntry tag ) =>
		tag?.Class == Class && (cache.TagData.U16( tag.Address + TagLayouts.Machine["machine flags"] ) & 0x4) != 0;

	/// <summary>
	/// Whether the device's position loops (bit 0 of the device flags): its position
	/// animation is read at position x frame count, the last frame blending back into the first,
	/// rather than position x (frame count - 1).
	/// </summary>
	public static bool PositionLoops( CacheFile cache, TagEntry device ) =>
		(cache.TagData.U32( device.Address + TagLayouts.Machine["device flags"] ) & 0x1) != 0;

	/// <summary>
	/// Seconds a device (machine or control) takes to move from position 0 to 1.
	/// </summary>
	public static float GetPositionTransitionTime( CacheFile cache, TagEntry device ) =>
		cache.TagData.F32( device.Address + TagLayouts.Machine["position transition time"] );
}
