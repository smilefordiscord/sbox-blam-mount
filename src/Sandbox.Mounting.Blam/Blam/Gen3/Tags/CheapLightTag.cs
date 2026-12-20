using System;

namespace Blam.Gen3.Tags;

// A Reach cheap light (gldf, 0x74): spherical dynamic light driven by color (+0x10), intensity (+0x34) and size/radius (+0x58) functions.
public sealed class CheapLightTag
{
	public static readonly TagClass Class = new( "gldf" );

	public static bool IsCheapLight( TagEntry tag ) => tag is not null && tag.Address != 0 && tag.Class == Class;

	public TagEntry Tag { get; }
	public string ColorInput { get; }
	public Gen3Function Color { get; }
	public string IntensityInput { get; }
	public Gen3Function Intensity { get; }
	public string SizeInput { get; }
	public Gen3Function Size { get; }
	public float FalloffBeginRatio { get; }
	public float CloseupFadingDistance { get; }

	public CheapLightTag( TagEntry tag )
	{
		Tag = tag;
		var d = tag.Data;
		ColorInput = d.StringId( 0x00 ) ?? "";
		Color = new Gen3Function( d.Data( 0x10 ).ToArray() );
		IntensityInput = d.StringId( 0x24 ) ?? "";
		Intensity = new Gen3Function( d.Data( 0x34 ).ToArray() );
		SizeInput = d.StringId( 0x48 ) ?? "";
		Size = new Gen3Function( d.Data( 0x58 ).ToArray() );
		FalloffBeginRatio = d.F32( 0x6C );
		CloseupFadingDistance = d.F32( 0x70 );
	}

	// Evaluates color (linear 0-1), intensity and spherical radius (world units) at normalized input x.
	public (System.Numerics.Vector3 Color, float Intensity, float Radius) At( float x )
	{
		var color = System.Numerics.Vector3.One;
		if ( !Color.IsEmpty )
			color = Color.IsColor ? Gen3Function.ToVector( Color.ColorAt( Color.Evaluate( x, 0.5f ) ) ) : new System.Numerics.Vector3( Color.Evaluate( x, 0.5f ) );
		var intensity = Intensity.IsEmpty ? 1f : Intensity.Evaluate( x, 0.5f );
		var radius = Size.IsEmpty ? 1f : Size.Evaluate( x, 0.5f );
		return (color, MathF.Max( intensity, 0f ), MathF.Max( radius, 0.05f ));
	}
}
