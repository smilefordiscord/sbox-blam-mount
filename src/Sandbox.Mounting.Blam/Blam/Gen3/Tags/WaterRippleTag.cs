using System;

namespace Blam.Gen3.Tags;

// A Reach water ripple definition (rwrd, 0x50): expanding height/slope and foam wave placed on water surfaces.
public sealed class WaterRippleTag
{
	public static readonly TagClass Class = new( "rwrd" );

	public static bool IsWaterRipple( TagEntry tag ) => tag is not null && tag.Address != 0 && tag.Class == Class;

	public TagEntry Tag { get; }
	public uint Flags { get; }
	public float Radius { get; }
	public float Amplitude { get; }
	public float SpreadSpeed { get; }
	public float SpeedScale { get; }
	public float PositionJitter { get; }
	public float MinimumDistance { get; }
	public float DurationMax { get; }
	public float DurationMin { get; }
	public float RisePeriod { get; }
	public short RiseFunction { get; }
	public short DescendFunction { get; }
	public float PendulumRevolution { get; }
	public float PendulumRepeat { get; }
	public float PatternStartIndex { get; }
	public float PatternEndIndex { get; }
	public short PatternFunction { get; }
	public float FoamOutRadius { get; }
	public float FoamFadeDistance { get; }
	public float FoamDuration { get; }
	public short FoamFunction { get; }

	public bool DriftWithFlow => (Flags & 0x1) != 0;
	public bool Pendulum => (Flags & 0x2) != 0;
	public bool EmitFoam => (Flags & 0x4) != 0;
	public bool FoamInWorldUnits => (Flags & 0x8) != 0;

	public WaterRippleTag( TagEntry tag )
	{
		Tag = tag;
		var d = tag.Data;
		Flags = d.U32( 0x00 );
		Radius = d.F32( 0x04 );
		Amplitude = d.F32( 0x08 );
		SpreadSpeed = d.F32( 0x0C );
		SpeedScale = d.F32( 0x10 );
		PositionJitter = d.F32( 0x14 );
		MinimumDistance = d.F32( 0x18 );
		DurationMax = d.F32( 0x1C );
		DurationMin = d.F32( 0x20 );
		RisePeriod = d.F32( 0x24 );
		RiseFunction = d.I16( 0x28 );
		DescendFunction = d.I16( 0x2A );
		PendulumRevolution = d.F32( 0x2C );
		PendulumRepeat = d.F32( 0x30 );
		PatternStartIndex = d.F32( 0x34 );
		PatternEndIndex = d.F32( 0x38 );
		PatternFunction = d.I16( 0x3C );
		FoamOutRadius = d.F32( 0x40 );
		FoamFadeDistance = d.F32( 0x44 );
		FoamDuration = d.F32( 0x48 );
		FoamFunction = d.I16( 0x4C );
	}

	// Evaluates Reach's 7 built-in ripple easing curves (0 linear, 1 sqrt, 2 fourth-root, 3 square, 4 fourth-power, 5 cosine, 6 constant one).
	public static float EvaluateCurve( int function, float t )
	{
		t = Math.Clamp( t, 0f, 1f );
		return function switch
		{
			0 => t,
			1 => MathF.Sqrt( t ),
			2 => MathF.Sqrt( MathF.Sqrt( t ) ),
			3 => t * t,
			4 => t * t * t * t,
			5 => MathF.Cos( t * MathF.Tau ),
			6 => 1f,
			_ => 0f,
		};
	}

	// Evaluates the ripple amplitude envelope at normalized age (0..1) and remaining fraction (1 - age).
	public float EvaluateHeight( float age, float scaledAmplitude )
	{
		var remaining = Math.Clamp( 1f - age, 0f, 1f );
		if ( age < RisePeriod )
		{
			var u = age / MathF.Max( RisePeriod, 1e-4f );
			return scaledAmplitude * EvaluateCurve( RiseFunction, u ) * remaining;
		}
		var v = (age - RisePeriod) / MathF.Max( 1f - RisePeriod, 1e-4f );
		return (scaledAmplitude - EvaluateCurve( DescendFunction, v ) * scaledAmplitude) * remaining;
	}

	// Evaluates the normalized ripple pattern slice index at normalized age (0..1).
	public float EvaluatePattern( float age )
	{
		var k = EvaluateCurve( PatternFunction, age );
		return PatternStartIndex + (PatternEndIndex - PatternStartIndex) * k;
	}

	// Evaluates the foam opacity multiplier at foam elapsed age (0..1).
	public float EvaluateFoam( float foamAge )
	{
		if ( !EmitFoam || FoamDuration <= 0f || foamAge >= 1f )
			return 0f;
		return Math.Clamp( 1f - EvaluateCurve( FoamFunction, foamAge ), 0f, 1f );
	}
}
