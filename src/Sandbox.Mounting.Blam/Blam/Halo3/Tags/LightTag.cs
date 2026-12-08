using System;

namespace Blam.Halo3.Tags;

// A dynamic light (ligh, Assembly's Halo3MCC ligh.xml): type +0x4 (0 sphere, 1 projective), max distance +0x8, frustum near width +0xC, height scale +0x10, field of view +0x14 (radians), colour function (input +0x18, data +0x28), intensity function (input +0x3C, data +0x4C), gel +0x60, distance diffusion +0x70, angular smoothness +0x74, percent spherical +0x78, destroy after +0x7C, lens flare +0x84.
public sealed class LightTag
{
	public static readonly TagClass Class = new( "ligh" );

	public static bool IsLight( TagEntry tag ) => tag is not null && tag.Address != 0 && tag.Class == Class;

	public TagEntry Tag { get; }
	public bool Projective { get; }
	public float MaxDistance { get; }
	public float NearWidth { get; }
	public float HeightScale { get; }
	public float FieldOfView { get; }
	public string ColorInput { get; }
	public Halo3Function Color { get; }
	public string IntensityInput { get; }
	public Halo3Function Intensity { get; }
	public TagEntry Gel { get; }
	public float DistanceDiffusion { get; }
	public float AngularSmoothness { get; }
	public float PercentSpherical { get; }
	public float DestroyAfter { get; }
	public TagEntry LensFlare { get; }

	public LightTag( TagEntry tag )
	{
		Tag = tag;
		var d = tag.Data;
		Projective = d.I16( 0x4 ) == 1;
		MaxDistance = d.F32( 0x8 );
		NearWidth = d.F32( 0xC );
		HeightScale = d.F32( 0x10 );
		FieldOfView = d.F32( 0x14 );
		ColorInput = d.StringId( 0x18 ) ?? "";
		Color = new Halo3Function( d.Data( 0x28 ).ToArray() );
		IntensityInput = d.StringId( 0x3C ) ?? "";
		Intensity = new Halo3Function( d.Data( 0x4C ).ToArray() );
		Gel = d.Reference( 0x60 );
		DistanceDiffusion = d.F32( 0x70 );
		AngularSmoothness = d.F32( 0x74 );
		PercentSpherical = d.F32( 0x78 );
		DestroyAfter = d.F32( 0x7C );
		LensFlare = d.Reference( 0x84 );
	}

	// The light's colour (linear 0-1) and intensity at function input x, a range function halfway between its curves as Halo's are with no range input.
	public (System.Numerics.Vector3 Color, float Intensity) At( float x )
	{
		var color = System.Numerics.Vector3.One;
		if ( !Color.IsEmpty )
			color = Color.IsColor ? Halo3Function.ToVector( Color.ColorAt( Color.Evaluate( x, 0.5f ) ) ) : new System.Numerics.Vector3( Color.Evaluate( x, 0.5f ) );
		var intensity = Intensity.IsEmpty ? 1 : Intensity.Evaluate( x, 0.5f );
		return (color, MathF.Max( intensity, 0 ));
	}
}
