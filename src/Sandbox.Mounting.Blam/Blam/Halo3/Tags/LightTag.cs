using System;

namespace Blam.Halo3.Tags;

// Where a game moved the dynamic light fields from Halo 3's (negative: absent).
public sealed record LightOffsets
{
	public int NearWidth { get; init; } = 0xC;
	public int HeightScale { get; init; } = 0x10;
	public int FieldOfView { get; init; } = 0x14;
	public int ColorInput { get; init; } = 0x18;
	public int ColorData { get; init; } = 0x28;
	public int IntensityInput { get; init; } = 0x3C;
	public int IntensityData { get; init; } = 0x4C;
	public int Gel { get; init; } = 0x60;
	public int DistanceDiffusion { get; init; } = 0x70;
	public int AngularSmoothness { get; init; } = 0x74;
	public int PercentSpherical { get; init; } = 0x78;
	public int DestroyAfter { get; init; } = 0x7C;
	public int LensFlare { get; init; } = 0x84;
}

// A dynamic light (ligh): type +0x4 (0 sphere, 1 projective), max distance +0x8, frustum, colour and intensity functions, gel, duration and lens flare.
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
		var at = tag.Cache.Game.Offsets.Light;
		Projective = d.I16( 0x4 ) == 1;
		MaxDistance = d.F32( 0x8 );
		NearWidth = d.F32( at.NearWidth );
		HeightScale = d.F32( at.HeightScale );
		FieldOfView = d.F32( at.FieldOfView );
		ColorInput = d.StringId( at.ColorInput ) ?? "";
		Color = new Halo3Function( d.Data( at.ColorData ).ToArray() );
		IntensityInput = d.StringId( at.IntensityInput ) ?? "";
		Intensity = new Halo3Function( d.Data( at.IntensityData ).ToArray() );
		Gel = d.Reference( at.Gel );
		DistanceDiffusion = at.DistanceDiffusion < 0 ? 1f : d.F32( at.DistanceDiffusion );
		AngularSmoothness = at.AngularSmoothness < 0 ? 0f : d.F32( at.AngularSmoothness );
		PercentSpherical = at.PercentSpherical < 0 ? 0f : d.F32( at.PercentSpherical );
		DestroyAfter = d.F32( at.DestroyAfter );
		LensFlare = d.Reference( at.LensFlare );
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
