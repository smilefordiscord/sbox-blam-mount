using System.Collections.Generic;

using Blam.Halo1.TagData;

namespace Blam.Halo1.Tags;

// Inside the namespace so these win over s&box's global Vector2/Vector3 when this compiles into the mount.
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;
using Vector4 = System.Numerics.Vector4;

/// <summary>
/// Particles an effect event creates.
/// </summary>
/// <param name="CreateIn">0 any environment, 1 air only, 2 water only, 3 space only.</param>
/// <param name="ViolenceMode">0 either, 1 violent mode only (blood), 2 nonviolent mode only.</param>
/// <param name="CameraMode">0 any, 1 first person only, 2 third person only, 3 first person if possible.</param>
/// <param name="Location">Index into the effect's locations (marker names).</param>
/// <param name="Direction">Initial velocity direction in the location's space (x forward).</param>
/// <param name="Offset">Initial position offset in the location's space, world units.</param>
/// <param name="Flags">0x1 stay attached to the marker, 0x2 random initial angle, 0x4 tint from the object's color.</param>
/// <param name="Distribution">How creations spread over the event: 0 all at the start, 1 all at the end, 2 evenly, 3 building up, 4 falling off, 5 both.</param>
/// <param name="Count">How many, as a range.</param>
/// <param name="DistributionRadius">Distance from the location they're created at, range.</param>
/// <param name="Velocity">Speed range, world units per second.</param>
/// <param name="ConeAngle">Velocities are spread inside this cone (radians, the largest angle from the direction).</param>
/// <param name="AngularVelocity">Spin range, radians per second.</param>
/// <param name="Radius">Particle radius range, world units.</param>
/// <param name="TintLower">RGBA.</param>
/// <param name="TintUpper">RGBA.</param>
/// <param name="ScaleA">Values the effect's A scale multiplies (0x1 velocity, 0x20 count, 0x200 radius, 0x800 tint...).</param>
/// <param name="ScaleB">Values the effect's B scale multiplies.</param>
public sealed record EffectParticle(
	TagEntry Particle,
	int CreateIn,
	int ViolenceMode,
	int CameraMode,
	int Location,
	Vector3 Direction,
	Vector3 Offset,
	uint Flags,
	int Distribution,
	Vector2 Count,
	Vector2 DistributionRadius,
	Vector2 Velocity,
	float ConeAngle,
	Vector2 AngularVelocity,
	Vector2 Radius,
	Vector4 TintLower,
	Vector4 TintUpper,
	uint ScaleA,
	uint ScaleB );

/// <summary>
/// Something other than particles that an effect event creates as its duration starts: a sound,
/// light, decal, particle system, object (debris, garbage) or area damage.
/// </summary>
/// <param name="CreateIn">0 any environment, 1 air only, 2 water only, 3 space only.</param>
/// <param name="ViolenceMode">0 either, 1 violent mode only, 2 nonviolent mode only.</param>
/// <param name="Location">Index into the effect's locations (marker names).</param>
/// <param name="Flags">0x1 face down whatever the location (decals).</param>
/// <param name="Velocity">Initial speed range along the location's forward (objects, particle systems), world units per second.</param>
/// <param name="ConeAngle">Velocities are spread inside this cone (radians).</param>
/// <param name="AngularVelocity">Spin range for objects, radians per second.</param>
/// <param name="RadiusModifier">Decal size multiplier range.</param>
/// <param name="ScaleA">Values the effect's A scale multiplies (0x1 velocity, 0x20 the type's own scale: sound gain, light and decal size...).</param>
/// <param name="ScaleB">Values the effect's B scale multiplies.</param>
public sealed record EffectPart(
	TagEntry Type,
	int CreateIn,
	int ViolenceMode,
	int Location,
	uint Flags,
	Vector2 Velocity,
	float ConeAngle,
	Vector2 AngularVelocity,
	Vector2 RadiusModifier,
	uint ScaleA,
	uint ScaleB );

/// <summary>
/// A step of an effect: after a delay its parts are created, then its particles over its duration,
/// then the next event's delay starts.
/// </summary>
/// <param name="SkipFraction">Chance the event doesn't happen (never applied to the first event).</param>
public sealed record EffectEvent( float SkipFraction, Vector2 Delay, Vector2 Duration, IReadOnlyList<EffectPart> Parts, IReadOnlyList<EffectParticle> Particles );

/// <summary>
/// Reader for <c>effe</c> (effect) tags: sequences of events that create particles, lights,
/// sounds, decals, objects and damage.
/// </summary>
/// <remarks>
/// Offsets come from TagLayouts.Effect, except a particle's relative direction vector
/// (<see cref="ParticleDirectionVectorOffset"/>), which the cache stores beside the layout's yaw
/// and pitch. Flags: 0x1 deleted when the attachment deactivates, 0x4 must be deterministic.
///
/// A part's type is a deca, jpt!, ligh, obje, snd! or pctl tag.
///
/// A particle's "create" is its camera mode, and its count two int16s; tint bounds are ARGB.
/// </remarks>
public sealed class EffectTag
{
	public uint Flags { get; }
	public int LoopStart { get; }
	public int LoopStop { get; }

	/// <summary>
	/// Marker names that parts and particles are created at. Projectile impacts offer "normal",
	/// "incident", "negative incident", "reflection" and "gravity", detonations "" and "gravity",
	/// and effects on objects their model's markers ("primary trigger" and so on).
	/// </summary>
	public IReadOnlyList<string> Locations { get; }

	public IReadOnlyList<EffectEvent> Events { get; }

	// The unit vector the cache computes from a particle's relative direction, which the layout leaves out.
	public const uint ParticleDirectionVectorOffset = 0x20;

	public EffectTag( CacheFile cache, TagEntry tag )
	{
		var data = cache.TagData;
		var a = tag.Address;
		var l = TagLayouts.Effect;
		var location = l.Element( "locations" );
		var effectEvent = l.Element( "events" );
		var part = effectEvent.Element( "parts" );
		var particleLayout = effectEvent.Element( "particles" );
		Flags = data.U32( a + l["flags"] );
		LoopStart = data.I16( a + l["loop start event"] );
		LoopStop = data.I16( a + l["loop stop event"] );

		var locations = new List<string>();
		foreach ( var m in data.Block( a + l["locations"], location.Size ) )
			locations.Add( data.CString( m + location["marker name"], 32 ) );
		Locations = locations;

		var events = new List<EffectEvent>();
		foreach ( var e in data.Block( a + l["events"], effectEvent.Size ) )
		{
			var parts = new List<EffectPart>();
			foreach ( var p in data.Block( e + effectEvent["parts"], part.Size ) )
			{
				var type = cache.GetTagReference( data, p + part["type"] );
				if ( type is null )
					continue;

				parts.Add( new EffectPart(
					Type: type,
					CreateIn: data.U16( p + part["create in"] ),
					ViolenceMode: data.U16( p + part["violence mode"] ),
					Location: data.I16( p + part["location"] ),
					Flags: data.U16( p + part["flags"] ),
					Velocity: data.Vec2( p + part["velocity bounds"] ),
					ConeAngle: data.F32( p + part["velocity cone angle"] ),
					AngularVelocity: data.Vec2( p + part["angular velocity bounds"] ),
					RadiusModifier: data.Vec2( p + part["radius modifier bounds"] ),
					ScaleA: data.U32( p + part["a scales values"] ),
					ScaleB: data.U32( p + part["b scales values"] ) ) );
			}

			var particles = new List<EffectParticle>();
			foreach ( var p in data.Block( e + effectEvent["particles"], particleLayout.Size ) )
			{
				var particle = cache.GetTagReference( data, p + particleLayout["particle type"] );
				if ( particle is null )
					continue;

				particles.Add( new EffectParticle(
					Particle: particle,
					CreateIn: data.U16( p + particleLayout["create in"] ),
					ViolenceMode: data.U16( p + particleLayout["violence mode"] ),
					CameraMode: data.U16( p + particleLayout["create"] ),
					Location: data.I16( p + particleLayout["location"] ),
					Direction: data.Vec3( p + ParticleDirectionVectorOffset ),
					Offset: data.Vec3( p + particleLayout["relative offset"] ),
					Flags: data.U32( p + particleLayout["flags"] ),
					Distribution: data.U16( p + particleLayout["distribution function"] ),
					Count: new Vector2( data.I16( p + particleLayout["count"] ), data.I16( p + particleLayout["count"] + 2 ) ),
					DistributionRadius: data.Vec2( p + particleLayout["distribution radius"] ),
					Velocity: data.Vec2( p + particleLayout["velocity"] ),
					ConeAngle: data.F32( p + particleLayout["velocity cone angle"] ),
					AngularVelocity: data.Vec2( p + particleLayout["angular velocity"] ),
					Radius: data.Vec2( p + particleLayout["radius"] ),
					TintLower: WeatherParticleSystemTag.ReadArgb( data, p + particleLayout["tint lower bound"] ),
					TintUpper: WeatherParticleSystemTag.ReadArgb( data, p + particleLayout["tint upper bound"] ),
					ScaleA: data.U32( p + particleLayout["a scales values"] ),
					ScaleB: data.U32( p + particleLayout["b scales values"] ) ) );
			}

			events.Add( new EffectEvent( data.F32( e + effectEvent["skip fraction"] ), data.Vec2( e + effectEvent["delay bounds"] ), data.Vec2( e + effectEvent["duration bounds"] ), parts, particles ) );
		}
		Events = events;
	}

	/// <summary>
	/// The marker name of a location, or "" if the index is out of range.
	/// </summary>
	public string LocationName( int index ) => HasLocation( index ) ? Locations[index] : "";

	/// <summary>
	/// Whether a part's or particle block's location index names one of the locations. Halo creates
	/// nothing for one that doesn't (none, or past the last): the warthog's gun has a second muzzle
	/// flash and the scorpion's machine gun stray casings and bubbles that never appear.
	/// </summary>
	public bool HasLocation( int index ) => index >= 0 && index < Locations.Count;
}
