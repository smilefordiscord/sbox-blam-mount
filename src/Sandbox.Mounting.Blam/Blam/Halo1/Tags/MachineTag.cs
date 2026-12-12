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
	public static readonly TagClass ControlClass = new( "ctrl" );

	/// <summary>
	/// The machine's type, or null if the tag isn't a machine.
	/// </summary>
	public static MachineType? GetType( CacheFile cache, TagEntry tag ) =>
		tag?.Class == Class ? (MachineType)cache.TagData.U16( tag.Address + TagLayouts.Machine["machine type"] ) : null;

	/// <summary>
	/// Machine tag flags (bit 0 pathfinding obstacle, bit 1 but not when open, bit 2 elevator).
	/// </summary>
	public static ushort GetMachineFlags( CacheFile cache, TagEntry tag ) =>
		tag?.Class == Class ? cache.TagData.U16( tag.Address + TagLayouts.Machine["machine flags"] ) : (ushort)0;

	/// <summary>
	/// Whether the machine is an elevator (bit 2 of the machine flags).
	/// </summary>
	public static bool IsElevator( CacheFile cache, TagEntry tag ) =>
		(GetMachineFlags( cache, tag ) & 0x4) != 0;

	/// <summary>
	/// Device flags (bit 0 position loops, bit 1 position not interpolated).
	/// </summary>
	public static uint GetDeviceFlags( CacheFile cache, TagEntry device ) =>
		cache.TagData.U32( device.Address + TagLayouts.Machine["device flags"] );

	/// <summary>
	/// Whether the device's position loops (bit 0 of the device flags): its position
	/// animation is read at position x frame count, the last frame blending back into the first,
	/// rather than position x (frame count - 1).
	/// </summary>
	public static bool PositionLoops( CacheFile cache, TagEntry device ) =>
		(GetDeviceFlags( cache, device ) & 0x1) != 0;

	/// <summary>
	/// Seconds a device (machine or control) takes to move from position 0 to 1.
	/// </summary>
	public static float GetPositionTransitionTime( CacheFile cache, TagEntry device ) =>
		cache.TagData.F32( device.Address + TagLayouts.Machine["position transition time"] );

	/// <summary>
	/// Seconds a device takes to transition power from 0 to 1.
	/// </summary>
	public static float GetPowerTransitionTime( CacheFile cache, TagEntry device ) =>
		cache.TagData.F32( device.Address + TagLayouts.Machine["power transition time"] );

	/// <summary>
	/// Seconds a depowered device takes to move from position 0 to 1.
	/// </summary>
	public static float GetDepoweredPositionTransitionTime( CacheFile cache, TagEntry device ) =>
		cache.TagData.F32( device.Address + TagLayouts.Machine["depowered position transition time"] );

	/// <summary>
	/// Seconds a door waits before closing automatically.
	/// </summary>
	public static float GetDoorOpenTime( CacheFile cache, TagEntry machine ) =>
		machine?.Class == Class ? cache.TagData.F32( machine.Address + TagLayouts.Machine["door open time"] ) : 0f;

	/// <summary>
	/// Delay in seconds before a device begins moving.
	/// </summary>
	public static float GetDelayTime( CacheFile cache, TagEntry device ) =>
		cache.TagData.F32( device.Address + TagLayouts.Machine["delay time"] );

	/// <summary>
	/// Automatic activation sphere radius in Halo world units (0 falls back to the object's bounding radius).
	/// </summary>
	public static float GetAutomaticActivationRadius( CacheFile cache, TagEntry device ) =>
		cache.TagData.F32( device.Address + TagLayouts.Machine["automatic activation radius"] );

	/// <summary>
	/// Object bounding sphere radius in Halo world units.
	/// </summary>
	public static float GetBoundingRadius( CacheFile cache, TagEntry device ) =>
		cache.TagData.F32( device.Address + TagLayouts.ObjectDefinition["bounding radius"] );
}
