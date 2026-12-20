using System;

namespace Blam.Gen3.Tags;

// Inside the namespace so these win over s&box's global vector types when this compiles into the mount.
using Matrix4x4 = System.Numerics.Matrix4x4;
using Vector3 = System.Numerics.Vector3;
using Vector4 = System.Numerics.Vector4;

// Reach's final composite grading from its area screen effects (docs/reach/fog-composite.md §1.3, §4): exposure, hue, saturation, contrast, gamma, noise and tints.
public readonly record struct ReachGrading( float ExposureBoost, float ExposureDarken, float HueDecrease, float HueIncrease, float SaturationIncrease, float SaturationDecrease, float Contrast, float GammaIncrease, float GammaDecrease, float DarknessNoise, float AdditiveNoise, Vector3 TintMultiply, Vector3 TintSubtract )
{
	// What the composite does with no screen effect: nothing but its gamma 2 curve.
	public static readonly ReachGrading Neutral = new( 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, Vector3.One, Vector3.Zero );

	// Stops added to the exposure.
	public float ExposureStops => ExposureBoost - ExposureDarken;

	// The composite's gamma: it shows the exposed colour to the power of half this.
	public float Gamma => Math.Clamp( 1 + GammaIncrease - GammaDecrease, 0.01f, 10 );

	// One screen effect folded in at a weight: the maximum of each weighted value, the minimum of the weighted tint multiply.
	public ReachGrading Add( ReachGrading e, float w ) => new(
		MathF.Max( ExposureBoost, w * e.ExposureBoost ), MathF.Max( ExposureDarken, w * e.ExposureDarken ),
		MathF.Max( HueDecrease, w * e.HueDecrease ), MathF.Max( HueIncrease, w * e.HueIncrease ),
		MathF.Max( SaturationIncrease, w * e.SaturationIncrease ), MathF.Max( SaturationDecrease, w * e.SaturationDecrease ),
		MathF.Max( Contrast, w * e.Contrast ), MathF.Max( GammaIncrease, w * e.GammaIncrease ), MathF.Max( GammaDecrease, w * e.GammaDecrease ),
		MathF.Max( DarknessNoise, w * e.DarknessNoise ), MathF.Max( AdditiveNoise, w * e.AdditiveNoise ),
		Vector3.Min( TintMultiply, new Vector3( 1 - w ) + w * e.TintMultiply ), Vector3.Max( TintSubtract, w * e.TintSubtract ) );

	// Evaluates one Reach area screen effect element at distance/angle (world units/radians) and age (seconds) and folds it in.
	public ReachGrading AddElement( ScreenEffect e, float distance, float angle, float age, bool attached, bool firstPerson = false )
	{
		if ( e is null || !e.IsReachEnabled() )
			return this;

		var delay = e.GetDelay();
		if ( e.Lifetime > 0 && ((delay > 0 && age <= delay) || age > delay + e.Lifetime) )
			return this;

		var f = e.Flags;
		// Reach camera/attachment filter bits (0x04 unattached, 0x08 first person, 0x10 third person, 0x40 attached player only).
		if ( (f & 0x1C) != 0 )
		{
			if ( !attached )
			{
				if ( (f & 0x04) == 0 )
					return this;
			}
			else if ( firstPerson )
			{
				if ( (f & 0x08) == 0 )
					return this;
			}
			else if ( (f & 0x10) == 0 && ((f & 0x04) == 0 || (f & 0x40) != 0) )
				return this;
		}

		// Bit 5 (0x20) skips the radius check and distance/angle falloffs; bit 1 (0x02) allows outside radius.
		var ignoreDistAngle = (f & 0x20) != 0;
		if ( !ignoreDistAngle && (f & 0x02) == 0 && distance > e.MaximumDistance )
			return this;

		var fd = ignoreDistAngle ? 1f : e.DistanceFalloff.Evaluate( e.MaximumDistance > 0 ? Math.Clamp( distance / e.MaximumDistance, 0, 1 ) : 0, 0.5f );
		var t = e.Lifetime > 0.0001f ? Math.Clamp( (age - delay) / e.Lifetime, 0, 1 ) : age;
		var ft = e.TimeFalloff.Evaluate( t, 0.5f );
		var fa = ignoreDistAngle ? 1f : e.AngleFalloff.Evaluate( Math.Clamp( angle / MathF.PI, 0, 1 ), 0.5f );
		var w = Math.Clamp( fd * ft * fa, 0, 1 );
		return w > 0 ? Add( e.ToReachGrading(), w ) : this;
	}

	// The 3x4 colour matrix the composite applies to the gamma-encoded colour (rows: out = dot( row, (c, 1) )): Rec.709 saturation, tint and contrast, then Haeberli's luminance-preserving hue rotation.
	public Vector4[] ColorMatrix()
	{
		const float lr = 0.212656f, lg = 0.715158f, lb = 0.0721856f;
		var hue = (HueIncrease - HueDecrease) % 360f;
		if ( hue < 0 )
			hue += 360;
		var sat = Math.Clamp( 1 + SaturationIncrease - SaturationDecrease, -10, 10 );
		var c2 = Contrast * Contrast;
		var scale = 4 * c2 + 1;
		var k = new Vector3( MathF.Sqrt( MathF.Max( TintMultiply.X, 0 ) ), MathF.Sqrt( MathF.Max( TintMultiply.Y, 0 ) ), MathF.Sqrt( MathF.Max( TintMultiply.Z, 0 ) ) ) * scale;

		var om = 1 - sat;
		var mSat = new Matrix4x4(
			om * lr + sat, om * lr, om * lr, 0,
			om * lg, om * lg + sat, om * lg, 0,
			om * lb, om * lb, om * lb + sat, 0,
			0, 0, 0, 1 );
		var mTint = new Matrix4x4(
			k.X, 0, 0, 0,
			0, k.Y, 0, 0,
			0, 0, k.Z, 0,
			-TintSubtract.X - c2, -TintSubtract.Y - c2, -TintSubtract.Z - c2, 1 );

		var s = 1 / MathF.Sqrt( 2 );
		var ys = -1 / MathF.Sqrt( 3 );
		var yc = MathF.Sqrt( 2f / 3f );
		var rx = new Matrix4x4( 1, 0, 0, 0, 0, s, s, 0, 0, -s, s, 0, 0, 0, 0, 1 );
		var ry = new Matrix4x4( yc, 0, -ys, 0, 0, 1, 0, 0, ys, 0, yc, 0, 0, 0, 0, 1 );
		var m0 = rx * ry;
		var l = Vector4.Transform( new Vector4( lr, lg, lb, 0 ), m0 );
		var sx = l.X / l.Z;
		var sy = l.Y / l.Z;
		var shear = new Matrix4x4( 1, 0, sx, 0, 0, 1, sy, 0, 0, 0, 1, 0, 0, 0, 0, 1 );
		var unshear = new Matrix4x4( 1, 0, -sx, 0, 0, 1, -sy, 0, 0, 0, 1, 0, 0, 0, 0, 1 );
		var rad = hue * MathF.PI / 180;
		var zs = MathF.Sin( rad );
		var zc = MathF.Cos( rad );
		var rz = new Matrix4x4( zc, zs, 0, 0, -zs, zc, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 );
		var ryi = new Matrix4x4( yc, 0, ys, 0, 0, 1, 0, 0, -ys, 0, yc, 0, 0, 0, 0, 1 );
		var rxi = new Matrix4x4( 1, 0, 0, 0, 0, s, -s, 0, 0, s, s, 0, 0, 0, 0, 1 );
		var mHue = m0 * shear * rz * unshear * ryi * rxi;

		var m = mSat * mTint * mHue;
		return
		[
			new Vector4( m.M11, m.M21, m.M31, m.M41 ),
			new Vector4( m.M12, m.M22, m.M32, m.M42 ),
			new Vector4( m.M13, m.M23, m.M33, m.M43 ),
		];
	}
}

// A Reach area_screen_effect (sefc): a header flag (+0x02 bit 1) and a block (+0x04) of 0xF0 effects, each gated by its own flag (+0x06 bit 1), with the composite's values from +0x6C.
public sealed class ReachScreenEffectTag
{
	public TagEntry Tag { get; }

	public ReachScreenEffectTag( TagEntry tag ) => Tag = tag;

	// The tag at full weight on every effect, as Reach folds the scenario's global screen effect in each frame.
	public ReachGrading Grading()
	{
		var d = Tag.Data;
		var grading = ReachGrading.Neutral;
		if ( (d.U8( 0x02 ) >> 1 & 1) == 0 )
			return grading;
		foreach ( var e in d.Block( 0x04, 0xF0 ) )
		{
			if ( (e.U8( 0x06 ) >> 1 & 1) == 0 )
				continue;
			grading = grading.Add( new ReachGrading( e.F32( 0x6C ), e.F32( 0x70 ), e.F32( 0x74 ), e.F32( 0x78 ), e.F32( 0x7C ), e.F32( 0x80 ), e.F32( 0x84 ), e.F32( 0x88 ), e.F32( 0x8C ), e.F32( 0x90 ), e.F32( 0x94 ), e.Vec3( 0x98 ), e.Vec3( 0xA4 ) ), 1 );
		}
		return grading;
	}

	// The scenario's global screen effect, or null without one.
	public static ReachScreenEffectTag ForScenario( CacheFile cache )
	{
		var scenario = cache?.Scenario?.Data ?? default;
		if ( scenario.IsNull )
			return null;
		var tag = scenario.Reference( cache.Game.Offsets.Scenario.ScreenEffect );
		return ScreenEffectTag.IsScreenEffect( tag ) ? new ReachScreenEffectTag( tag ) : null;
	}
}
