namespace Blam;

// What a phantom type acts on, the same bits in Halo 2's and Halo 3's tags up to "ignores weapons"; crates move from bit 16 (Halo 2) to bit 15 (Halo 3).
[Flags]
public enum PhantomFlags
{
	None = 0,
	GeneratesEffects = 1 << 0,
	UseAccelerationAsForce = 1 << 1,
	NegatesGravity = 1 << 2,
	IgnoresPlayers = 1 << 3,
	IgnoresNonPlayers = 1 << 4,
	IgnoresBipeds = 1 << 5,
	IgnoresVehicles = 1 << 6,
	IgnoresWeapons = 1 << 7,
	IgnoresCrates = 1 << 8,
}

// A physics model's phantom type (phmo phantom types, 0x68 bytes in Halo 2 and Halo 3): how a phantom moves what's inside it, in world units per second (squared).
// Center pulls toward the marker's position, Axis toward the line along its forward, Direction along its forward and Orbit around that line; a negative acceleration pushes the other way.
// Each only accelerates while the speed it gives is under its maximum velocity. Hooke's law e makes Center and Axis springs (their speed falls off near the marker), and nothing within the dead radius of the marker is pulled.
// An empty marker is the object's origin with its forward as the object's up.
public sealed record PhantomType( PhantomFlags Flags, string Marker, string AlignmentMarker, float HookesLawE, float DeadRadius, float CenterAcceleration,
	float CenterMaxVelocity, float AxisAcceleration, float AxisMaxVelocity, float DirectionAcceleration, float DirectionMaxVelocity, float OrbitAcceleration,
	float OrbitMaxVelocity )
{
	public const int Size = 0x68;

	// Halo 2's and Halo 3's gravity, world units per second squared (halo2.dll and halo3.dll both hold the constant; the globals' player gravity scale is 0, the default of 1, in every Halo 3 map).
	public const float Gravity = 4.1712594f;

	// Whether it moves anything: Halo also has phantom types only for effects or alignment (a sword holder, a hinged door).
	public bool Moves => (Flags & PhantomFlags.NegatesGravity) != 0 || CenterAcceleration != 0 || AxisAcceleration != 0 || DirectionAcceleration != 0 || OrbitAcceleration != 0;

	// One from the tag: its flags as stored (bit 15 or 16 is crates), marker names, and the floats at 0x18 (Hooke's law e) to 0x3C (orbit maximum velocity).
	public static PhantomType FromTag( uint flags, bool halo3, string marker, string alignmentMarker, ReadOnlySpan<float> f )
	{
		var known = (PhantomFlags)(flags & 0xFF);
		if ( (flags & (1u << (halo3 ? 15 : 16))) != 0 )
			known |= PhantomFlags.IgnoresCrates;
		return new PhantomType( known, marker ?? "", alignmentMarker ?? "", f[0], f[1], f[2], f[3], f[4], f[5], f[6], f[7], f[8], f[9] );
	}
}
