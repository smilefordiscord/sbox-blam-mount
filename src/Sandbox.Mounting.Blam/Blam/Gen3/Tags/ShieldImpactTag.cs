using System;

namespace Blam.Gen3.Tags;

using Vector3 = System.Numerics.Vector3;
using Vector4 = System.Numerics.Vector4;

// One animated parameter curve inside a Reach shield impact tag (0x1C bytes: input stringid, range stringid, function blob).
public readonly record struct ShieldImpactFunction( string InputVariable, string RangeVariable, Gen3Function Function )
{
	public static ShieldImpactFunction Read( TagView data, int offset ) => new(
		data.StringId( offset ) ?? "",
		data.StringId( offset + 4 ) ?? "",
		new Gen3Function( data.Data( offset + 8 ).ToArray() ) );

	public float EvaluateScalar( float input, float range = 0.5f, float fallback = 0f ) =>
		Function.IsEmpty ? fallback : Function.Evaluate( Math.Clamp( input, 0f, 1f ), Math.Clamp( range, 0f, 1f ) );

	public Vector3 EvaluateColor( float input, float range = 0.5f )
	{
		if ( Function.IsEmpty )
			return Vector3.Zero;
		var x = Math.Clamp( input, 0f, 1f );
		var r = Math.Clamp( range, 0f, 1f );
		return Function.IsColor
			? Gen3Function.ToVector( Function.ColorAt( Function.Evaluate( x, r ) ) )
			: new Vector3( Function.Evaluate( x, r ) );
	}
}

// A Reach shield impact definition (shit, 0x1E0): extruded plasma and Fresnel edge shell rendered on an object when hit or transitioning shield state.
public sealed class ShieldImpactTag
{
	public static readonly TagClass Class = new( "shit" );

	public static bool IsShieldImpact( TagEntry tag ) => tag is not null && tag.Address != 0 && tag.Class == Class;

	public TagEntry Tag { get; }
	public ushort Flags { get; }
	public short Version { get; }
	public float RecentDamageIntensity { get; }
	public float CurrentDamageIntensity { get; }
	public float DepthFadeRange { get; }
	public float OuterFadeRadius { get; }
	public float CenterRadius { get; }
	public float InnerFadeRadius { get; }
	public ShieldImpactFunction EdgeGlowColor { get; }
	public ShieldImpactFunction EdgeGlowIntensity { get; }
	public float PlasmaDepthFadeRange { get; }
	public TagEntry PlasmaNoiseTexture0 { get; }
	public TagEntry PlasmaNoiseTexture1 { get; }
	public float TilingScale { get; }
	public float ScrollSpeed { get; }
	public float EdgeSharpness { get; }
	public float CenterSharpness { get; }
	public float PlasmaOuterFadeRadius { get; }
	public float PlasmaCenterRadius { get; }
	public float PlasmaInnerFadeRadius { get; }
	public ShieldImpactFunction PlasmaCenterColor { get; }
	public ShieldImpactFunction PlasmaCenterIntensity { get; }
	public ShieldImpactFunction PlasmaEdgeColor { get; }
	public ShieldImpactFunction PlasmaEdgeIntensity { get; }
	public TagEntry OscillationTexture0 { get; }
	public TagEntry OscillationTexture1 { get; }
	public float OscillationTilingScale { get; }
	public float OscillationScrollSpeed { get; }
	public ShieldImpactFunction ExtrusionAmount { get; }
	public ShieldImpactFunction OscillationAmplitude { get; }
	public float HitTime { get; }
	public ShieldImpactFunction HitColor { get; }
	public ShieldImpactFunction HitRadius { get; }
	public Vector4 EdgeScales { get; }
	public Vector4 EdgeOffsets { get; }
	public Vector4 PlasmaScales { get; }
	public Vector4 DepthFadeParams { get; }

	public bool RenderAlways => (Flags & 0x1) != 0;
	public bool RenderFirstPerson => (Flags & 0x2) != 0;
	public bool DontRenderThirdPerson => (Flags & 0x4) != 0;

	public ShieldImpactTag( TagEntry tag )
	{
		Tag = tag;
		var d = tag.Data;
		Flags = d.U16( 0x00 );
		Version = d.I16( 0x02 );
		RecentDamageIntensity = d.F32( 0x04 );
		CurrentDamageIntensity = d.F32( 0x08 );
		DepthFadeRange = d.F32( 0x0C );
		OuterFadeRadius = d.F32( 0x10 );
		CenterRadius = d.F32( 0x14 );
		InnerFadeRadius = d.F32( 0x18 );
		EdgeGlowColor = ShieldImpactFunction.Read( d, 0x1C );
		EdgeGlowIntensity = ShieldImpactFunction.Read( d, 0x38 );
		PlasmaDepthFadeRange = d.F32( 0x54 );
		PlasmaNoiseTexture0 = d.Reference( 0x58 );
		PlasmaNoiseTexture1 = d.Reference( 0x68 );
		TilingScale = d.F32( 0x78 );
		ScrollSpeed = d.F32( 0x7C );
		EdgeSharpness = d.F32( 0x80 );
		CenterSharpness = d.F32( 0x84 );
		PlasmaOuterFadeRadius = d.F32( 0x88 );
		PlasmaCenterRadius = d.F32( 0x8C );
		PlasmaInnerFadeRadius = d.F32( 0x90 );
		PlasmaCenterColor = ShieldImpactFunction.Read( d, 0x94 );
		PlasmaCenterIntensity = ShieldImpactFunction.Read( d, 0xB0 );
		PlasmaEdgeColor = ShieldImpactFunction.Read( d, 0xCC );
		PlasmaEdgeIntensity = ShieldImpactFunction.Read( d, 0xE8 );
		OscillationTexture0 = d.Reference( 0x104 );
		OscillationTexture1 = d.Reference( 0x114 );
		OscillationTilingScale = d.F32( 0x124 );
		OscillationScrollSpeed = d.F32( 0x128 );
		ExtrusionAmount = ShieldImpactFunction.Read( d, 0x12C );
		OscillationAmplitude = ShieldImpactFunction.Read( d, 0x148 );
		HitTime = d.F32( 0x164 );
		HitColor = ShieldImpactFunction.Read( d, 0x168 );
		HitRadius = ShieldImpactFunction.Read( d, 0x184 );
		EdgeScales = d.Vec4( 0x1A0 );
		EdgeOffsets = d.Vec4( 0x1B0 );
		PlasmaScales = d.Vec4( 0x1C0 );
		DepthFadeParams = d.Vec4( 0x1D0 );
	}
}
