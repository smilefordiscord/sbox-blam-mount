using System;

namespace Blam.Gen3;

using Vector3 = System.Numerics.Vector3;

// Sound scenery volume shapes authored on scenario sound scenery placements.
public enum SoundVolumeType
{
	Sphere = 0,
	Cylinder = 1,
	Pill = 2,
}

// Directional cone attenuation parameters in radians and decibels (zero angles or non-negative gain inherit from playback).
public readonly record struct SoundCone( float InnerAngle, float OuterAngle, float OuterGainDecibels )
{
	public static readonly SoundCone None = new( MathF.PI, MathF.PI, 0f );

	public bool HasOverride => InnerAngle > 0f || OuterAngle > 0f || OuterGainDecibels < 0f;

	// Applies non-zero angle overrides and negative dB gain overrides on top of a base cone.
	public SoundCone Merge( SoundCone over ) => new(
		over.InnerAngle > 0f ? over.InnerAngle : InnerAngle,
		over.OuterAngle > 0f ? over.OuterAngle : OuterAngle,
		over.OuterGainDecibels < 0f ? over.OuterGainDecibels : OuterGainDecibels );

	// Evaluates Halo's linear-amplitude cone attenuation between InnerAngle and OuterAngle around forward.
	public float GainAt( Vector3 forward, Vector3 closestPoint, Vector3 listener )
	{
		if ( OuterGainDecibels >= 0f )
			return 1f;

		var toListener = listener - closestPoint;
		if ( toListener.LengthSquared() < 1e-8f )
			return 1f;

		var dir = Vector3.Normalize( toListener );
		var fwd = forward.LengthSquared() > 1e-8f ? Vector3.Normalize( forward ) : Vector3.UnitX;
		var angle = MathF.Acos( Math.Clamp( Vector3.Dot( fwd, dir ), -1f, 1f ) );
		var span = OuterAngle - InnerAngle;
		var t = MathF.Abs( span ) >= 1e-4f
			? Math.Clamp( (angle - InnerAngle) / span, 0f, 1f )
			: (angle < InnerAngle ? 0f : 1f);
		var outerAmp = MathF.Pow( 10f, Math.Clamp( OuterGainDecibels, -64f, 0f ) / 20f );
		return 1f + (outerAmp - 1f) * t;
	}
}

// Closest-point and cone geometry for a Gen3 sound scenery placement in Halo world units.
public readonly record struct SoundVolumeShape( SoundVolumeType Type, Vector3 Position, Vector3 Forward, Vector3 Up, float Height, float Radius = 0f, SoundCone Cone = default )
{
	public bool HasVolumeOrCone => Type != SoundVolumeType.Sphere || Radius > 0f || Cone.HasOverride;

	// Finds the closest point on the sphere, oriented cylinder or capsule/pill to the listener, and whether it lies inside a cylinder's axial slabs.
	public (Vector3 ClosestPoint, float Distance, bool Audible) ClosestPointTo( Vector3 listener )
	{
		var radius = MathF.Max( 0f, Radius );
		if ( Type == SoundVolumeType.Sphere )
		{
			var delta = listener - Position;
			var len = delta.Length();
			if ( radius > 0f )
			{
				var dist = MathF.Max( 0f, len - radius );
				var closest = len > radius ? Position + delta * (radius / len) : listener;
				return (closest, dist, true);
			}
			return (Position, len, true);
		}

		var axis = Up.LengthSquared() > 1e-8f ? Vector3.Normalize( Up ) : Vector3.UnitZ;
		var height = MathF.Max( 0f, Height );

		if ( Type == SoundVolumeType.Cylinder )
		{
			if ( height < 1e-4f )
				return (Position, float.PositiveInfinity, false);

			var t = Vector3.Dot( listener - Position, axis ) / height;
			var clamped = Math.Clamp( t, 0f, 1f );
			var axisPoint = Position + axis * (height * clamped);
			if ( t < 0f || t > 1f )
				return (axisPoint, float.PositiveInfinity, false);

			var radial = listener - axisPoint;
			var radialLen = radial.Length();
			if ( radius > 0f )
			{
				var dist = MathF.Max( 0f, radialLen - radius );
				var closest = radialLen > radius ? axisPoint + radial * (radius / radialLen) : listener;
				return (closest, dist, true);
			}
			return (axisPoint, radialLen, true);
		}

		// Pill (capsule): segment from Position to Position + axis * height.
		var u = height >= 1e-4f ? Math.Clamp( Vector3.Dot( listener - Position, axis ) / height, 0f, 1f ) : 0f;
		var segPoint = Position + axis * (height * u);
		var diff = listener - segPoint;
		var diffLen = diff.Length();
		if ( radius > 0f )
		{
			var dist = MathF.Max( 0f, diffLen - radius );
			var closest = diffLen > radius ? segPoint + diff * (radius / diffLen) : listener;
			return (closest, dist, true);
		}
		return (segPoint, diffLen, true);
	}

	// Evaluates the directional cone multiplier at the given closest point.
	public float ConeGainAt( Vector3 closestPoint, Vector3 listener, SoundCone playbackCone = default )
	{
		var baseCone = playbackCone == default ? SoundCone.None : playbackCone;
		return baseCone.Merge( Cone ).GainAt( Forward, closestPoint, listener );
	}

	// Evaluates the combined distance and directional cone gain at the listener position.
	public float GainAt( Vector3 listener, SoundDistances distances, bool reachFalloff, SoundCone playbackCone = default )
	{
		var (closest, distance, audible) = ClosestPointTo( listener );
		if ( !audible )
			return 0f;

		var distGain = reachFalloff || distances.HasSustain
			? distances.EvaluateReach( distance )
			: distances.EvaluateHalo3( distance );
		return distGain * ConeGainAt( closest, listener, playbackCone );
	}
}
