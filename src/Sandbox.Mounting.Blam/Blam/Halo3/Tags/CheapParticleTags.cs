using System;
using System.Collections.Generic;
using System.Linq;

namespace Blam.Halo3.Tags;

// Inside the namespace so these win over s&box's global vector types when this compiles into the mount.
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;
using Vector4 = System.Numerics.Vector4;

// One point of a custom particle emitter shape (pecp points block, 0xA each).
public readonly record struct CustomEmitterPoint( Vector3 Position, Vector3 Normal, float Correlation );

// Custom emitter points (pecp, 0x34): quantized spawn positions and normals for EmissionShape.CustomPoints.
public sealed class ParticleEmitterCustomPointsTag
{
	public static readonly TagClass Class = new( "pecp" );

	public TagEntry Tag { get; }
	public TagEntry ParticleModel { get; }
	public Vector3 CompressionScale { get; }
	public Vector3 CompressionOffset { get; }
	public IReadOnlyList<CustomEmitterPoint> Points { get; }

	public ParticleEmitterCustomPointsTag( TagEntry tag )
	{
		Tag = tag;
		var d = tag.Data;
		ParticleModel = d.Reference( 0x0 );
		CompressionScale = d.Vec3( 0x10 );
		CompressionOffset = d.Vec3( 0x1C );
		var scale = CompressionScale;
		var offset = CompressionOffset;
		Points = d.Block( 0x28, 0xA ).Select( p =>
		{
			var pos = new Vector3( p.I16( 0x0 ) * scale.X + offset.X, p.I16( 0x2 ) * scale.Y + offset.Y, p.I16( 0x4 ) * scale.Z + offset.Z );
			var normal = new Vector3( p.I8( 0x6 ), p.I8( 0x7 ), p.I8( 0x8 ) );
			if ( normal.LengthSquared() > 1e-6f )
				normal = Vector3.Normalize( normal );
			return new CustomEmitterPoint( pos, normal, p.U8( 0x9 ) / 255f );
		} ).ToList();
	}

	public static bool IsCustomPoints( TagEntry tag ) => tag is not null && tag.Address != 0 && tag.Class == Class;
}

// One cheap particle type from a cheap_particle_type_library (cptl types block, 0x50 each).
public sealed record CheapParticleType( string Name, float Drag, float Gravity, float Turbulence, float DepthRange, float Elasticity, float Death,
	int ChangeTypeIndex, int Orientation, float Alpha, Vector3 Color, float Intensity, float FadeStart, Vector2 Size, float MotionBlurStretch, int TextureIndex, float TextureYScale )
{
	// Orientation: 0 velocity aligned, 1 screen facing; Alpha 0 is additive, positive is alpha blended.
	public bool ScreenFacing => Orientation == 1;
	public bool Additive => Alpha <= 0.001f;
}

// Reach cheap_particle_type_library (cptl, 0x68): shared cheap particle definitions and sprite bitmaps.
public sealed class CheapParticleTypeLibraryTag
{
	public static readonly TagClass Class = new( "cptl" );

	public TagEntry Tag { get; }
	public IReadOnlyList<CheapParticleType> Types { get; }
	public IReadOnlyList<TagEntry> Bitmaps { get; }
	public TagEntry RandomTexture { get; }
	public TagEntry TurbulenceTexture { get; }
	public Vector4 TurbulenceFactors { get; }

	public CheapParticleTypeLibraryTag( TagEntry tag )
	{
		Tag = tag;
		var d = tag.Data;
		Types = d.Block( 0x0, 0x50 ).Select( t => new CheapParticleType(
			t.StringId( 0x0 ) ?? "",
			t.F32( 0x4 ), t.F32( 0x8 ), t.F32( 0xC ), t.F32( 0x10 ), t.F32( 0x14 ), t.F32( 0x18 ),
			t.I32( 0x1C ), t.I32( 0x20 ),
			t.F32( 0x24 ), t.Vec3( 0x28 ), t.F32( 0x34 ), t.F32( 0x38 ),
			t.Vec2( 0x3C ), t.F32( 0x44 ), t.I32( 0x48 ), t.F32( 0x4C ) ) ).ToList();
		Bitmaps = d.Block( 0xC, 0x10 ).Select( b => b.Reference( 0x0 ) ).ToList();
		RandomTexture = d.Reference( 0x18 );
		TurbulenceTexture = d.Reference( 0x28 );
		TurbulenceFactors = d.Vec4( 0x38 );
	}

	public static bool IsTypeLibrary( TagEntry tag ) => tag is not null && tag.Address != 0 && tag.Class == Class;

	public int FindTypeIndex( string name )
	{
		if ( string.IsNullOrEmpty( name ) )
			return -1;
		for ( var i = 0; i < Types.Count; i++ )
		{
			if ( Types[i].Name == name )
				return i;
		}
		return -1;
	}
}

// One weighted type slot on a cheap_particle_emitter (cpem +0x2C..+0x4B).
public readonly record struct CheapParticleTypeWeight( string Name, float Weight );

// Reach cheap_particle_emitter (cpem, 0x10C): lightweight spark/debris bursts referencing a cptl library.
public sealed class CheapParticleEmitterTag
{
	public static readonly TagClass Class = new( "cpem" );

	public TagEntry Tag { get; }

	// Flags: 0 correlate position and velocity, 1 position texture local, 2 velocity texture local, 3 normalize velocity before scaling, 4 random rotate about up.
	public int Flags { get; }
	public float SpawnRate { get; }
	public Halo3Function SpawnRateFunction { get; }
	public float DistanceFadeStart { get; }
	public float DistanceFadeEnd { get; }
	public IReadOnlyList<CheapParticleTypeWeight> Types { get; }
	public Vector2 Lifetime { get; }
	public TagEntry PositionTexture { get; }
	public float PositionScale { get; }
	public float PositionFlatten { get; }
	public TagEntry VelocityTexture { get; }
	public Vector2 Directionality { get; }
	public Vector2 SpeedScale { get; }
	public Vector2 SubframeOffset { get; }
	public float RotationRandomness { get; }
	public float ParticleScaleModifier { get; }
	public TagEntry TypeLibrary { get; }

	public bool PositionLocal => (Flags & 0x2) != 0;
	public bool VelocityLocal => (Flags & 0x4) != 0;
	public bool NormalizeVelocity => (Flags & 0x8) != 0;

	public CheapParticleEmitterTag( TagEntry tag )
	{
		Tag = tag;
		var d = tag.Data;
		Flags = d.U16( 0x0 );
		SpawnRate = d.F32( 0x4 );
		SpawnRateFunction = new Halo3Function( d.Data( 0x10 ).ToArray() );
		DistanceFadeStart = d.F32( 0x24 );
		DistanceFadeEnd = d.F32( 0x28 );

		var types = new List<CheapParticleTypeWeight>( 4 );
		for ( var i = 0; i < 4; i++ )
		{
			var name = d.StringId( 0x2C + i * 8 ) ?? "";
			var weight = d.F32( 0x30 + i * 8 );
			if ( !string.IsNullOrEmpty( name ) && weight > 0 )
				types.Add( new CheapParticleTypeWeight( name, weight ) );
		}
		Types = types;

		Lifetime = d.Vec2( 0x4C );
		PositionTexture = d.Reference( 0x54 );
		PositionScale = d.F32( 0x64 );
		PositionFlatten = d.F32( 0x68 );
		VelocityTexture = d.Reference( 0x6C );
		Directionality = d.Vec2( 0x7C );
		SpeedScale = d.Vec2( 0x84 );
		SubframeOffset = d.Vec2( 0x8C );
		RotationRandomness = d.F32( 0x94 );
		ParticleScaleModifier = d.F32( 0x98 );
		TypeLibrary = d.Reference( 0xFC );
	}

	public float RateAt( float input ) => SpawnRateFunction.IsEmpty ? SpawnRate : MathF.Max( SpawnRateFunction.Evaluate( input, 0.5f ), 0f );

	public static bool IsCheapParticleEmitter( TagEntry tag ) => tag is not null && tag.Address != 0 && tag.Class == Class;
}
