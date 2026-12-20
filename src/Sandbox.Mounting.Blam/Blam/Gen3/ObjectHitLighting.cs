using System;
using Blam.Gen3.Tags;

namespace Blam.Gen3;

// Inside the namespace so these win over s&box's global vector types when this compiles into the mount.
using Vector3 = System.Numerics.Vector3;

// An object whose lighting ray hits another object first takes that object's lighting (halo3/lighting.md §4.3, reach/lighting-vmf.md §9.2).
public static class ObjectHitLighting
{
	// 2 sqrt(pi): the first transfer term over the constant SH basis function.
	const float TransferScale = 3.545f;

	// Samples at 1 wu or more don't count.
	static readonly float NearestWeight = MathF.Exp( -5 );

	// Occlusion at a model-space point: first transfer terms of samples within 1 wu weighted by exp(-5 d), times 2 sqrt(pi), clamped to 0.1..1 (null when none is that near).
	public static float? Occlusion( ReadOnlySpan<(Vector3 Position, float Transfer)> samples, Vector3 local )
	{
		float sum = 0, weights = 0;
		foreach ( var (position, transfer) in samples )
		{
			var w = MathF.Exp( -5 * Vector3.Distance( local, position ) );
			if ( w <= NearestWeight )
				continue;
			sum += w * transfer;
			weights += w;
		}
		if ( MathF.Abs( weights ) < 1e-4f )
			return null;
		return Math.Clamp( sum / weights * TransferScale, 0.1f, 1 );
	}

	// The hit object's probe, scaled by the occlusion if there is one (Halo 3: all L2, dominant refitted; Reach: lobe, ambient, visibility, no bounce, sky 0's sun).
	public static LightProbe Probe( LightProbe hit, float? occlusion, bool vmf, LightProbe skySun )
	{
		var c = (Vector3[])hit.Coefficients.Clone();
		if ( !vmf )
		{
			if ( occlusion is not { } f )
				return hit;
			for ( var k = 0; k < c.Length; k++ )
				c[k] *= f;
			return LightProbe.FromCoefficients( c );
		}

		if ( occlusion is { } s && c.Length >= 6 )
		{
			c[1] *= s;
			c[2] *= s;
			c[3] = new Vector3( c[3].X * s, c[3].Y, c[3].Z );
			c[4] = c[5] = Vector3.Zero;
		}
		return new LightProbe( skySun?.DominantDirection ?? Vector3.Zero, skySun?.DominantIntensity ?? Vector3.Zero, c );
	}
}
