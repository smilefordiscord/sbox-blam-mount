using System;
using System.Collections.Generic;
using System.Linq;

using Blam.Halo1.TagData;

namespace Blam.Halo1.Tags;

// Inside the namespace so these win over s&box's global types when this compiles into the mount.
using Vector3 = System.Numerics.Vector3;

/// <summary>
/// A powered mass point: the hover or wheel "engine" one or more mass points share.
/// </summary>
/// <param name="Flags">Ground friction 1, water friction 2, air friction 4, water lift 8, air lift
/// 0x10, thrust 0x20, antigravity 0x40.</param>
public sealed record PoweredMassPoint( string Name, uint Flags, float AntigravStrength, float AntigravOffset, float AntigravHeight, float AntigravDampFraction, float AntigravNormalK1, float AntigravNormalK0 );

/// <summary>
/// A mass point: a sphere of the object's mass, on a model node, that touches the ground and
/// water. Vehicles are simulated as their mass points.
/// </summary>
/// <param name="PoweredMassPoint">Index into <see cref="PhysicsTag.PoweredMassPoints"/>, -1 for none.</param>
/// <param name="Node">The model node the point moves with.</param>
/// <param name="Flags">Metallic 1.</param>
/// <param name="Position">In the object's space at the default pose, world units (the warthog's tire points sit at the
/// tires, though they follow the tire nodes).</param>
/// <param name="FrictionType">Point 0, forward 1, left 2, up 3.</param>
public sealed record MassPoint( string Name, int PoweredMassPoint, int Node, uint Flags, float RelativeMass, float Mass, float RelativeDensity, float Density,
	Vector3 Position, Vector3 Forward, Vector3 Up, int FrictionType, float FrictionParallelScale, float FrictionPerpendicularScale, float Radius );

/// <summary>
/// Reader for <c>phys</c> (physics) tags: the mass points vehicles (and a few other objects)
/// are simulated with.
/// </summary>
/// <remarks>
/// Offsets come from TagLayouts.Physics, except the inertial matrix block at 0x5C (36 bytes: two
/// 3x3 matrices, the inertia tensor and its inverse), which the JSON leaves out.
/// </remarks>
public sealed class PhysicsTag
{
	public TagEntry Tag { get; }
	public float Radius { get; }
	public float MomentScale { get; }
	public float Mass { get; }
	public Vector3 CenterOfMass { get; }
	public float Density { get; }
	public float GravityScale { get; }
	public float GroundFriction { get; }
	public float GroundDepth { get; }
	public float GroundDampFraction { get; }
	public float GroundNormalK1 { get; }
	public float GroundNormalK0 { get; }
	public float WaterFriction { get; }
	public float WaterDepth { get; }
	public float WaterDensity { get; }
	public float AirFriction { get; }
	public Vector3 Moments { get; }

	/// <summary>The inertia tensor and its inverse, row by row (9 floats each), if the tag has them.</summary>
	public IReadOnlyList<float[]> InertialMatrices { get; }
	public IReadOnlyList<PoweredMassPoint> PoweredMassPoints { get; }
	public IReadOnlyList<MassPoint> MassPoints { get; }

	public static readonly TagClass Class = new( "phys" );

	public PhysicsTag( CacheFile cache, TagEntry tag )
	{
		if ( tag.Class != Class )
			throw new ArgumentException( $"{tag} is not a physics tag", nameof( tag ) );

		Tag = tag;
		var data = cache.TagData;
		var a = tag.Address;
		var l = TagLayouts.Physics;

		Radius = data.F32( a + l["radius"] );
		MomentScale = data.F32( a + l["moment scale"] );
		Mass = data.F32( a + l["mass"] );
		CenterOfMass = data.Vec3( a + l["center of mass"] );
		Density = data.F32( a + l["density"] );
		GravityScale = data.F32( a + l["gravity scale"] );
		GroundFriction = data.F32( a + l["ground friction"] );
		GroundDepth = data.F32( a + l["ground depth"] );
		GroundDampFraction = data.F32( a + l["ground damp fraction"] );
		GroundNormalK1 = data.F32( a + l["ground normal k1"] );
		GroundNormalK0 = data.F32( a + l["ground normal k0"] );
		WaterFriction = data.F32( a + l["water friction"] );
		WaterDepth = data.F32( a + l["water depth"] );
		WaterDensity = data.F32( a + l["water density"] );
		AirFriction = data.F32( a + l["air friction"] );
		Moments = data.Vec3( a + l["xx moment"] );

		InertialMatrices = data.Block( a + 0x5C, 0x24 ).Select( m => Enumerable.Range( 0, 9 ).Select( i => data.F32( m + (uint)(i * 4) ) ).ToArray() ).ToList();

		var powered = l.Element( "powered mass points" );
		PoweredMassPoints = data.Block( a + l["powered mass points"], powered.Size ).Select( p => new PoweredMassPoint(
			data.CString( p + powered["name"], 32 ), data.U32( p + powered["flags"] ), data.F32( p + powered["antigrav strength"] ), data.F32( p + powered["antigrav offset"] ), data.F32( p + powered["antigrav height"] ),
			data.F32( p + powered["antigrav damp fraction"] ), data.F32( p + powered["antigrav normal k1"] ), data.F32( p + powered["antigrav normal k0"] ) ) ).ToList();

		var point = l.Element( "mass points" );
		MassPoints = data.Block( a + l["mass points"], point.Size ).Select( p => new MassPoint(
			data.CString( p + point["name"], 32 ), data.I16( p + point["powered mass point"] ), data.I16( p + point["model node"] ), data.U32( p + point["flags"] ),
			data.F32( p + point["relative mass"] ), data.F32( p + point["mass"] ), data.F32( p + point["relative density"] ), data.F32( p + point["density"] ),
			data.Vec3( p + point["position"] ), data.Vec3( p + point["forward"] ), data.Vec3( p + point["up"] ),
			data.I16( p + point["friction type"] ), data.F32( p + point["friction parallel scale"] ), data.F32( p + point["friction perpendicular scale"] ), data.F32( p + point["radius"] ) ) ).ToList();
	}
}
