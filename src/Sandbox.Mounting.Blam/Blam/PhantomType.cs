namespace Blam;

// Inside the namespace so this wins over s&box's global Vector3 when this compiles into the mount.
using Vector3 = System.Numerics.Vector3;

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
	DisableLinearDamping = 1 << 9,
	LatchingDisabled = 1 << 10,
	MirroredAxis = 1 << 11,
}

// A physics model's phantom type (phmo phantom types, 0x68 bytes in Halo 2 and Halo 3): how a phantom moves what's inside it, in world units per second (squared).
// Center pulls toward the marker's position, Axis toward the line along its forward, Direction along its forward and Orbit around that line; a negative acceleration pushes the other way.
// Each clamps speed to its maximum velocity (braking if faster), damps transverse speed on Center/Axis, and uses stopping-distance braking unless DisableLinearDamping is set.
// An empty marker is the object's origin with its forward as the object's up.
public sealed record PhantomType( PhantomFlags Flags, string Marker, string AlignmentMarker, float HookesLawE, float DeadRadius, float CenterAcceleration,
	float CenterMaxVelocity, float AxisAcceleration, float AxisMaxVelocity, float DirectionAcceleration, float DirectionMaxVelocity, float OrbitAcceleration,
	float OrbitMaxVelocity )
{
	public const int Size = 0x68;

	// Halo 2's and Halo 3's gravity, world units per second squared (halo2.dll and halo3.dll both hold the constant; the globals' player gravity scale is 0, the default of 1, in every Halo 3 map).
	public const float Gravity = 4.1712594f;

	// Whether it moves anything: Halo also has phantom types only for effects or alignment (a sword holder, a hinged door) or zero-accel entry pads that only latch a mover into LatchingDisabled volumes.
	public bool Moves => (Flags & PhantomFlags.NegatesGravity) != 0
		|| (CenterAcceleration != 0 && CenterMaxVelocity != 0)
		|| (AxisAcceleration != 0 && AxisMaxVelocity != 0)
		|| (DirectionAcceleration != 0 && DirectionMaxVelocity != 0)
		|| (OrbitAcceleration != 0 && OrbitMaxVelocity != 0);

	// One from the tag: its flags as stored (bit 15 or 16 is crates, bit 25 disable linear damping, Halo 3 bits 30/31 latching disabled / mirrored axis), marker names, and the floats at 0x18 (Hooke's law e) to 0x3C (orbit maximum velocity).
	public static PhantomType FromTag( uint flags, bool halo3, string marker, string alignmentMarker, ReadOnlySpan<float> f )
	{
		var known = (PhantomFlags)(flags & 0xFF);
		if ( (flags & (1u << (halo3 ? 15 : 16))) != 0 )
			known |= PhantomFlags.IgnoresCrates;
		if ( (flags & (1u << 25)) != 0 )
			known |= PhantomFlags.DisableLinearDamping;
		if ( halo3 )
		{
			if ( (flags & (1u << 30)) != 0 )
				known |= PhantomFlags.LatchingDisabled;
			if ( (flags & (1u << 31)) != 0 )
				known |= PhantomFlags.MirroredAxis;
		}
		return new PhantomType( known, marker ?? "", alignmentMarker ?? "", f[0], f[1], f[2], f[3], f[4], f[5], f[6], f[7], f[8], f[9] );
	}

	// Halo 3's calculate_acceleration_magnitude (havok_utilities.cpp): returns delta-v (world units/s) for one tick of length dt.
	public static float CalculateAccelerationMagnitude( float target, float acceleration, float velocity, float maxVelocity, float deadRadius, float hookesLawE,
		bool useAccelerationAsForce, float mass, bool disableLinearDamping, float dt )
	{
		var targetMag = MathF.Abs( target );
		var accelScaled = hookesLawE > 0.001f ? acceleration * MathF.Pow( targetMag, hookesLawE ) : acceleration;
		var accelTick = useAccelerationAsForce && mass > 0.001f ? (accelScaled / mass) * dt : accelScaled * dt;
		var accelMag = MathF.Abs( accelTick );
		var velTick = velocity * dt;
		var result = velocity;
		target -= Sign( target ) * deadRadius;

		if ( accelTick > 0.001f )
		{
			var ticks = MathF.Abs( velocity ) / accelMag + 1f;
			var stoppingDistance = MathF.Abs( 0.5f * ticks * velTick );
			if ( disableLinearDamping )
				result += accelTick;
			else if ( stoppingDistance < targetMag )
				result += MathF.Min( accelMag, targetMag ) * Sign( target );
			else
				result = MathF.Sqrt( 2f * targetMag * accelMag ) * Sign( velocity );

			result = MathF.Min( result, maxVelocity );
		}
		else
		{
			result = MathF.Max( result + accelTick, -maxVelocity );
		}

		return Math.Clamp( result - velocity, -accelMag, accelMag );
	}

	// One physics step's delta-v (world units/s) from Halo 3's c_havok_component::update_phantom, plus Halo 2's orbit term.
	// origin, forward, position and velocity are all in world units (and world units/s); mass is the rigid body mass (1 for characters/unknown).
	public Vector3 Accelerate( Vector3 origin, Vector3 forward, Vector3 position, Vector3 velocity, float dt, float mass = 1f )
	{
		var change = Vector3.Zero;
		var useForce = (Flags & PhantomFlags.UseAccelerationAsForce) != 0;
		var disableDamping = (Flags & PhantomFlags.DisableLinearDamping) != 0;
		var negatesGravity = (Flags & PhantomFlags.NegatesGravity) != 0;
		var mirroredAxis = (Flags & PhantomFlags.MirroredAxis) != 0;
		var diff = origin - position;

		if ( CenterAcceleration != 0 && CenterMaxVelocity != 0 )
		{
			var distance = diff.Length();
			var dir = distance > 0 ? diff / distance : Vector3.UnitZ;
			var speed = Vector3.Dot( dir, velocity );
			var mag = CalculateAccelerationMagnitude( distance, CenterAcceleration, speed, CenterMaxVelocity, DeadRadius, HookesLawE, useForce, mass, disableDamping, dt );
			var delta = dir * mag;
			var limit = CenterAcceleration * dt;
			if ( !negatesGravity && mag < limit )
			{
				var gravStep = Gravity * dt;
				delta.Z += MathF.Min( gravStep, limit - mag );
			}
			if ( distance - DeadRadius >= 0 )
			{
				var transverse = velocity - dir * speed;
				var transverseSpeed = transverse.Length();
				if ( transverseSpeed > 0.001f )
				{
					var absLimit = MathF.Abs( limit );
					delta -= transverseSpeed > absLimit ? transverse * (absLimit / transverseSpeed) : transverse;
				}
			}
			change += delta;
		}

		if ( AxisAcceleration != 0 && AxisMaxVelocity != 0 )
		{
			var radial = diff - forward * Vector3.Dot( forward, diff );
			var distance = radial.Length();
			if ( distance > 0 )
			{
				var dir = radial / distance;
				var speed = Vector3.Dot( dir, velocity );
				var mag = CalculateAccelerationMagnitude( distance, AxisAcceleration, speed, AxisMaxVelocity, DeadRadius, HookesLawE, useForce, mass, disableDamping, dt );
				var delta = dir * mag;
				if ( distance - DeadRadius >= 0 )
				{
					var planar = velocity - forward * Vector3.Dot( forward, velocity );
					var transverse = planar - dir * speed;
					var transverseSpeed = transverse.Length();
					if ( transverseSpeed > 0.001f )
					{
						var absLimit = MathF.Abs( AxisAcceleration * dt );
						delta -= transverseSpeed > absLimit ? transverse * (absLimit / transverseSpeed) : transverse;
					}
				}
				change += delta;
			}
		}

		if ( DirectionAcceleration != 0 && DirectionMaxVelocity != 0 )
		{
			var accel = DirectionAcceleration;
			if ( mirroredAxis && Vector3.Dot( diff, forward ) > 0 )
				accel = -accel;
			var speed = Vector3.Dot( forward, velocity );
			var mag = CalculateAccelerationMagnitude( 10000f, accel, speed, DirectionMaxVelocity, DeadRadius, HookesLawE, useForce, mass, disableDamping, dt );
			change += forward * mag;
		}

		if ( OrbitAcceleration != 0 && OrbitMaxVelocity != 0 )
		{
			var radial = position - origin;
			radial -= forward * Vector3.Dot( radial, forward );
			var axisDistance = radial.Length();
			if ( axisDistance > 0.01f )
			{
				var dir = Vector3.Cross( forward, radial / axisDistance );
				var speed = Vector3.Dot( dir, velocity + change );
				var mag = CalculateAccelerationMagnitude( 10000f, OrbitAcceleration, speed, OrbitMaxVelocity, DeadRadius, HookesLawE, useForce, mass, disableDamping, dt );
				change += dir * mag;
			}
		}

		return change;
	}

	static float Sign( float x ) => x != 0 ? (x < 0 ? -1f : 1f) : 0f;
}
