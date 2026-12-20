using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace Blam.Halo3.Tags;

// Inside the namespace so these win over s&box's global vector types when this compiles into the mount.
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

// What a beam system's property functions read (beam input variable enum).
public enum BeamInput : byte
{
	ProfilePosition = 0,
	ProfileUncappedPosition = 1,
	GameTime = 2,
	BeamAge = 3,
	BeamRandom = 4,
	BeamCorrelation1 = 5,
	BeamCorrelation2 = 6,
	BeamLength = 7,
	BeamLod = 8,
	EffectAScale = 9,
	EffectBScale = 10,
	Invalid = 11,
}

// What a contrail system's property functions read (cntl input variable enum).
public enum ContrailInput : byte
{
	ProfileAge = 0,
	ProfileRandom = 1,
	ProfileCorrelation1 = 2,
	ProfileCorrelation2 = 3,
	ProfileCorrelation3 = 4,
	ProfileCorrelation4 = 5,
	GameTime = 6,
	ContrailAge = 7,
	ContrailRandom = 8,
	ContrailCorrelation1 = 9,
	ContrailCorrelation2 = 10,
	ContrailSpeed = 11,
	ContrailLod = 12,
	EffectAScale = 13,
	EffectBScale = 14,
	Invalid = 15,
}

// Cross-section shape shared by Halo 3 beams (beam +0x46) and contrails (cntl +0x12E).
public enum BeamProfileShape : byte
{
	AlignedRibbon = 0,
	Cross = 1,
	NGon = 2,
}

// One beam of a beam system tag (beam block 0x0, element size 0x208 in Halo 3; Halo3MCC beam.xml).
// Its embedded render method (shaders\beam) starts at +0x4 with ShaderTag's layout.
public sealed class BeamSystem
{
	public const int Size = 0x208;

	readonly IReadOnlyDictionary<string, string> _syntheticOptions;

	public string Name { get; }
	public ShaderTag RenderMethod { get; }
	public RenderMethodDefinition Definition { get; }
	public IReadOnlyList<int> Options { get; }
	public TagEntry BaseMap { get; }
	public int BaseMapIndex { get; }
	public TagEntry Palette { get; }
	public int PaletteIndex { get; }
	public TagEntry AlphaMap { get; }
	public int AlphaMapIndex { get; }

	public int AppearanceFlags { get; }
	public bool DoubleSided => (AppearanceFlags & 0x1) != 0;
	public BeamProfileShape ProfileShape { get; }
	public int NGonSides { get; }
	public Vector2 UvTiling { get; }
	public Vector2 UvScrolling { get; }
	public float OriginFadeRange { get; }
	public float OriginFadeCutoff { get; }
	public float EdgeFadeRange { get; }
	public float EdgeFadeCutoff { get; }

	public ParticleProperty Length { get; }
	public ParticleProperty Offset { get; }
	public ParticleProperty ProfileDensity { get; }
	public ParticleProperty ProfileOffset { get; }
	public Vector2 ProfileOffsetStart { get; }
	public Vector2 ProfileOffsetEnd { get; }
	public ParticleProperty ProfileRotation { get; }
	public ParticleProperty ProfileThickness { get; }
	public ParticleProperty ProfileColor { get; }
	public ParticleProperty ProfileAlpha { get; }
	public ParticleProperty ProfileBlackPoint { get; }
	public ParticleProperty ProfilePalette { get; }
	public ParticleProperty ProfileIntensity { get; }
	public int MaxProfileCount { get; }

	public BeamSystem( TagEntry tag, TagView e )
	{
		var fx = tag.Cache.Game.Offsets.Effect;
		var rmAt = tag.Cache.Game.Offsets.RenderMethod;
		Name = e.StringId( 0x0 ) ?? "";
		var rm = e.At( 0x4 );
		RenderMethod = ShaderTag.Get( tag, rm );
		Definition = RenderMethodDefinition.Get( rm.Reference( 0 ) );
		Options = rm.Block( rmAt.Options, 2 ).Select( o => (int)o.I16( 0 ) ).ToList();
		(BaseMap, BaseMapIndex, Palette, PaletteIndex, AlphaMap, AlphaMapIndex) = EmbeddedRenderMethodTextures.Read( rm, rmAt );

		AppearanceFlags = e.U16( fx.Beam( 0x44 ) );
		ProfileShape = (BeamProfileShape)e.U8( fx.Beam( 0x46 ) );
		NGonSides = e.I8( fx.Beam( 0x47 ) );
		UvTiling = e.Vec2( fx.Beam( 0x48 ) );
		UvScrolling = e.Vec2( fx.Beam( 0x50 ) );
		OriginFadeRange = e.F32( fx.Beam( 0x58 ) );
		OriginFadeCutoff = e.F32( fx.Beam( 0x5C ) );
		EdgeFadeRange = e.F32( fx.Beam( 0x60 ) );
		EdgeFadeCutoff = e.F32( fx.Beam( 0x64 ) );

		Length = ParticleProperty.Read( e, fx.Beam( 0x68 ) );
		Offset = ParticleProperty.Read( e, fx.Beam( 0x88 ) );
		ProfileDensity = ParticleProperty.Read( e, fx.Beam( 0xA8 ) );
		ProfileOffset = ParticleProperty.Read( e, fx.Beam( 0xC8 ) );
		ProfileOffsetStart = e.Vec2( fx.Beam( 0xE8 ) );
		ProfileOffsetEnd = e.Vec2( fx.Beam( 0xF0 ) );
		ProfileRotation = ParticleProperty.Read( e, fx.Beam( 0xF8 ) );
		ProfileThickness = ParticleProperty.Read( e, fx.Beam( 0x118 ) );
		ProfileColor = ParticleProperty.Read( e, fx.Beam( 0x138 ) );
		ProfileAlpha = ParticleProperty.Read( e, fx.Beam( 0x158 ) );
		ProfileBlackPoint = ParticleProperty.Read( e, fx.Beam( 0x178 ) );
		ProfilePalette = ParticleProperty.Read( e, fx.Beam( 0x198 ) );
		ProfileIntensity = ParticleProperty.Read( e, fx.Beam( 0x1B8 ) );
		MaxProfileCount = e.I32( fx.Beam( 0x1E0 ) );
	}

	BeamSystem( ReadOnlySpan<byte> data, Func<int, byte[]> resolveDataRef, string name, IReadOnlyDictionary<string, string> options )
	{
		Name = name ?? "";
		Options = Array.Empty<int>();
		_syntheticOptions = options;

		AppearanceFlags = BinaryRead.U16( data, 0x44 );
		ProfileShape = (BeamProfileShape)BinaryRead.U8( data, 0x46 );
		NGonSides = (sbyte)BinaryRead.U8( data, 0x47 );
		UvTiling = BinaryRead.Vec2( data, 0x48 );
		UvScrolling = BinaryRead.Vec2( data, 0x50 );
		OriginFadeRange = BinaryRead.F32( data, 0x58 );
		OriginFadeCutoff = BinaryRead.F32( data, 0x5C );
		EdgeFadeRange = BinaryRead.F32( data, 0x60 );
		EdgeFadeCutoff = BinaryRead.F32( data, 0x64 );

		Length = BinaryRead.Property( data, 0x68, resolveDataRef );
		Offset = BinaryRead.Property( data, 0x88, resolveDataRef );
		ProfileDensity = BinaryRead.Property( data, 0xA8, resolveDataRef );
		ProfileOffset = BinaryRead.Property( data, 0xC8, resolveDataRef );
		ProfileOffsetStart = BinaryRead.Vec2( data, 0xE8 );
		ProfileOffsetEnd = BinaryRead.Vec2( data, 0xF0 );
		ProfileRotation = BinaryRead.Property( data, 0xF8, resolveDataRef );
		ProfileThickness = BinaryRead.Property( data, 0x118, resolveDataRef );
		ProfileColor = BinaryRead.Property( data, 0x138, resolveDataRef );
		ProfileAlpha = BinaryRead.Property( data, 0x158, resolveDataRef );
		ProfileBlackPoint = BinaryRead.Property( data, 0x178, resolveDataRef );
		ProfilePalette = BinaryRead.Property( data, 0x198, resolveDataRef );
		ProfileIntensity = BinaryRead.Property( data, 0x1B8, resolveDataRef );
		MaxProfileCount = BinaryRead.I32( data, 0x1E0 );
	}

	// Parses a synthetic 0x208-byte BeamSystem struct directly from raw bytes (for headless testing).
	public static BeamSystem FromBytes( ReadOnlySpan<byte> data, Func<int, byte[]> resolveDataRef = null, string name = "", IReadOnlyDictionary<string, string> options = null )
	{
		if ( data.Length < Size )
			throw new ArgumentException( $"BeamSystem requires at least {Size} bytes (got {data.Length}).", nameof( data ) );
		return new BeamSystem( data, resolveDataRef, name, options );
	}

	public string Option( string category )
	{
		if ( _syntheticOptions is not null && _syntheticOptions.TryGetValue( category, out var synthetic ) )
			return synthetic;
		if ( Definition is null )
			return null;
		var i = Definition.CategoryIndex( category );
		if ( i < 0 )
			return null;
		var option = i < Options.Count ? Options[i] : 0;
		var names = Definition.Categories[i].Options;
		return option >= 0 && option < names.Count ? names[option] : null;
	}
}

// A beam system tag (beam).
public sealed class BeamTag
{
	public static readonly TagClass Class = new( "beam" );

	public TagEntry Tag { get; }
	public IReadOnlyList<BeamSystem> Beams { get; }

	public BeamTag( TagEntry tag )
	{
		Tag = tag;
		Beams = tag.Data.Block( 0x0, tag.Cache.Game.Offsets.Effect.BeamSize ).Select( e => new BeamSystem( tag, e ) ).ToList();
	}

	public static bool IsBeam( TagEntry tag ) => tag is not null && tag.Address != 0 && tag.Class == Class;
}

// One contrail of a contrail system tag (cntl block 0x0, element size 0x26C in Halo 3; Halo3MCC cntl.xml).
// Its embedded render method (shaders\contrail) starts at +0x130 with ShaderTag's layout.
public sealed class ContrailSystem
{
	public const int Size = 0x26C;

	readonly IReadOnlyDictionary<string, string> _syntheticOptions;

	public string Name { get; }
	public float OriginFadeRange { get; }
	public float OriginFadeCutoff { get; }
	public float EdgeFadeRange { get; }
	public float EdgeFadeCutoff { get; }
	public float LodInDistance { get; }
	public float LodFeatherInDistance { get; }
	public float LodOutDistance { get; }
	public float LodFeatherOutDistance { get; }

	public ParticleProperty EmissionRate { get; }
	public ParticleProperty ProfileLifespan { get; }
	public ParticleProperty ProfileSelfAcceleration { get; }
	public Vector3 SelfAccelerationStart { get; }
	public Vector3 SelfAccelerationEnd { get; }
	public ParticleProperty ProfileSize { get; }
	public ParticleProperty ProfileOffset { get; }
	public Vector2 ProfileOffsetStart { get; }
	public Vector2 ProfileOffsetEnd { get; }
	public ParticleProperty ProfileRotation { get; }
	public ParticleProperty ProfileRotationRate { get; }

	public int AppearanceFlags { get; }
	public bool TintFromLightmap => (AppearanceFlags & 0x1) != 0;
	public bool DoubleSided => (AppearanceFlags & 0x2) != 0;
	public bool OpacityFromScaleA => (AppearanceFlags & 0x4) != 0;
	public bool RandomUOffset => (AppearanceFlags & 0x8) != 0;
	public bool RandomVOffset => (AppearanceFlags & 0x10) != 0;
	public bool OriginFade => (AppearanceFlags & 0x20) != 0;
	public bool EdgeFade => (AppearanceFlags & 0x40) != 0;

	public BeamProfileShape ProfileShape { get; }
	public int NGonSides { get; }

	public ShaderTag RenderMethod { get; }
	public RenderMethodDefinition Definition { get; }
	public IReadOnlyList<int> Options { get; }
	public TagEntry BaseMap { get; }
	public int BaseMapIndex { get; }
	public TagEntry Palette { get; }
	public int PaletteIndex { get; }
	public TagEntry AlphaMap { get; }
	public int AlphaMapIndex { get; }

	public Vector2 UvTiling { get; }
	public Vector2 UvScrolling { get; }
	public ParticleProperty ProfileColor { get; }
	public ParticleProperty ProfileAlpha { get; }
	public ParticleProperty ProfileSecondaryAlpha { get; }
	public ParticleProperty ProfileBlackPoint { get; }
	public ParticleProperty ProfilePalette { get; }
	public ParticleProperty ProfileIntensity { get; }

	public ContrailSystem( TagEntry tag, TagView e )
	{
		var fx = tag.Cache.Game.Offsets.Effect;
		var rmAt = tag.Cache.Game.Offsets.RenderMethod;
		Name = e.StringId( 0x0 ) ?? "";
		OriginFadeRange = e.F32( 0x4 );
		OriginFadeCutoff = e.F32( 0x8 );
		EdgeFadeRange = e.F32( 0xC );
		EdgeFadeCutoff = e.F32( 0x10 );
		LodInDistance = e.F32( 0x14 );
		LodFeatherInDistance = e.F32( 0x18 );
		LodOutDistance = e.F32( 0x1C );
		LodFeatherOutDistance = e.F32( 0x20 );

		EmissionRate = ParticleProperty.Read( e, fx.Contrail( 0x24 ) );
		ProfileLifespan = ParticleProperty.Read( e, fx.Contrail( 0x44 ) );
		ProfileSelfAcceleration = ParticleProperty.Read( e, fx.Contrail( 0x64 ) );
		SelfAccelerationStart = e.Vec3( fx.Contrail( 0x84 ) );
		SelfAccelerationEnd = e.Vec3( fx.Contrail( 0x90 ) );
		ProfileSize = ParticleProperty.Read( e, fx.Contrail( 0x9C ) );
		ProfileOffset = ParticleProperty.Read( e, fx.Contrail( 0xBC ) );
		ProfileOffsetStart = e.Vec2( fx.Contrail( 0xDC ) );
		ProfileOffsetEnd = e.Vec2( fx.Contrail( 0xE4 ) );
		ProfileRotation = ParticleProperty.Read( e, fx.Contrail( 0xEC ) );
		ProfileRotationRate = ParticleProperty.Read( e, fx.Contrail( 0x10C ) );

		AppearanceFlags = e.U16( fx.Contrail( 0x12C ) );
		ProfileShape = (BeamProfileShape)e.U8( fx.Contrail( 0x12E ) );
		NGonSides = e.I8( fx.Contrail( 0x12F ) );

		var rm = e.At( fx.Contrail( 0x130 ) );
		RenderMethod = ShaderTag.Get( tag, rm );
		Definition = RenderMethodDefinition.Get( rm.Reference( 0 ) );
		Options = rm.Block( rmAt.Options, 2 ).Select( o => (int)o.I16( 0 ) ).ToList();
		(BaseMap, BaseMapIndex, Palette, PaletteIndex, AlphaMap, AlphaMapIndex) = EmbeddedRenderMethodTextures.Read( rm, rmAt );

		UvTiling = e.Vec2( fx.Contrail( 0x170 ) );
		UvScrolling = e.Vec2( fx.Contrail( 0x178 ) );
		ProfileColor = ParticleProperty.Read( e, fx.Contrail( 0x180 ) );
		ProfileAlpha = ParticleProperty.Read( e, fx.Contrail( 0x1A0 ) );
		ProfileSecondaryAlpha = ParticleProperty.Read( e, fx.Contrail( 0x1C0 ) );
		ProfileBlackPoint = ParticleProperty.Read( e, fx.Contrail( 0x1E0 ) );
		ProfilePalette = ParticleProperty.Read( e, fx.Contrail( 0x200 ) );
		ProfileIntensity = ParticleProperty.Read( e, fx.Contrail( 0x220 ) );
	}

	ContrailSystem( ReadOnlySpan<byte> data, Func<int, byte[]> resolveDataRef, string name, IReadOnlyDictionary<string, string> options )
	{
		Name = name ?? "";
		Options = Array.Empty<int>();
		_syntheticOptions = options;

		OriginFadeRange = BinaryRead.F32( data, 0x4 );
		OriginFadeCutoff = BinaryRead.F32( data, 0x8 );
		EdgeFadeRange = BinaryRead.F32( data, 0xC );
		EdgeFadeCutoff = BinaryRead.F32( data, 0x10 );
		LodInDistance = BinaryRead.F32( data, 0x14 );
		LodFeatherInDistance = BinaryRead.F32( data, 0x18 );
		LodOutDistance = BinaryRead.F32( data, 0x1C );
		LodFeatherOutDistance = BinaryRead.F32( data, 0x20 );

		EmissionRate = BinaryRead.Property( data, 0x24, resolveDataRef );
		ProfileLifespan = BinaryRead.Property( data, 0x44, resolveDataRef );
		ProfileSelfAcceleration = BinaryRead.Property( data, 0x64, resolveDataRef );
		SelfAccelerationStart = BinaryRead.Vec3( data, 0x84 );
		SelfAccelerationEnd = BinaryRead.Vec3( data, 0x90 );
		ProfileSize = BinaryRead.Property( data, 0x9C, resolveDataRef );
		ProfileOffset = BinaryRead.Property( data, 0xBC, resolveDataRef );
		ProfileOffsetStart = BinaryRead.Vec2( data, 0xDC );
		ProfileOffsetEnd = BinaryRead.Vec2( data, 0xE4 );
		ProfileRotation = BinaryRead.Property( data, 0xEC, resolveDataRef );
		ProfileRotationRate = BinaryRead.Property( data, 0x10C, resolveDataRef );

		AppearanceFlags = BinaryRead.U16( data, 0x12C );
		ProfileShape = (BeamProfileShape)BinaryRead.U8( data, 0x12E );
		NGonSides = (sbyte)BinaryRead.U8( data, 0x12F );

		UvTiling = BinaryRead.Vec2( data, 0x170 );
		UvScrolling = BinaryRead.Vec2( data, 0x178 );
		ProfileColor = BinaryRead.Property( data, 0x180, resolveDataRef );
		ProfileAlpha = BinaryRead.Property( data, 0x1A0, resolveDataRef );
		ProfileSecondaryAlpha = BinaryRead.Property( data, 0x1C0, resolveDataRef );
		ProfileBlackPoint = BinaryRead.Property( data, 0x1E0, resolveDataRef );
		ProfilePalette = BinaryRead.Property( data, 0x200, resolveDataRef );
		ProfileIntensity = BinaryRead.Property( data, 0x220, resolveDataRef );
	}

	// Parses a synthetic 0x26C-byte ContrailSystem struct directly from raw bytes (for headless testing).
	public static ContrailSystem FromBytes( ReadOnlySpan<byte> data, Func<int, byte[]> resolveDataRef = null, string name = "", IReadOnlyDictionary<string, string> options = null )
	{
		if ( data.Length < Size )
			throw new ArgumentException( $"ContrailSystem requires at least {Size} bytes (got {data.Length}).", nameof( data ) );
		return new ContrailSystem( data, resolveDataRef, name, options );
	}

	public string Option( string category )
	{
		if ( _syntheticOptions is not null && _syntheticOptions.TryGetValue( category, out var synthetic ) )
			return synthetic;
		if ( Definition is null )
			return null;
		var i = Definition.CategoryIndex( category );
		if ( i < 0 )
			return null;
		var option = i < Options.Count ? Options[i] : 0;
		var names = Definition.Categories[i].Options;
		return option >= 0 && option < names.Count ? names[option] : null;
	}

	public float LodAt( float distance )
	{
		if ( LodOutDistance <= 0 )
			return 1;
		if ( distance <= LodInDistance || distance >= LodOutDistance )
			return 0;
		if ( LodFeatherInDistance > 0 && distance < LodInDistance + LodFeatherInDistance )
			return (distance - LodInDistance) / LodFeatherInDistance;
		if ( LodFeatherOutDistance > 0 && distance > LodOutDistance - LodFeatherOutDistance )
			return (LodOutDistance - distance) / LodFeatherOutDistance;
		return 1;
	}
}

// A contrail system tag (cntl).
public sealed class ContrailTag
{
	public static readonly TagClass Class = new( "cntl" );

	public TagEntry Tag { get; }
	public IReadOnlyList<ContrailSystem> Contrails { get; }

	public ContrailTag( TagEntry tag )
	{
		Tag = tag;
		Contrails = tag.Data.Block( 0x0, tag.Cache.Game.Offsets.Effect.ContrailSize ).Select( e => new ContrailSystem( tag, e ) ).ToList();
	}

	public static bool IsContrail( TagEntry tag ) => tag is not null && tag.Address != 0 && tag.Class == Class;
}

// Extracts base_map, palette and alpha_map from an embedded render method's postprocess block (same layout as LightVolumeTag).
static class EmbeddedRenderMethodTextures
{
	public static (TagEntry BaseMap, int BaseMapIndex, TagEntry Palette, int PaletteIndex, TagEntry AlphaMap, int AlphaMapIndex) Read( TagView rm, RenderMethodOffsets at )
	{
		TagEntry baseMap = null, palette = null, alphaMap = null;
		int baseIndex = 0, paletteIndex = 0, alphaIndex = 0;

		var postprocess = rm.Block( at.Postprocess, at.PostprocessSize );
		if ( postprocess.Count == 0 )
			return (baseMap, baseIndex, palette, paletteIndex, alphaMap, alphaIndex);

		var pp = postprocess[0];
		var template = pp.Reference( 0 );
		var names = template is null || template.Data.IsNull ? new List<string>() : template.Data.Block( 0x6C, 4 ).Select( s => s.StringId( 0 ) ).ToList();
		var textures = pp.Block( 0x10, at.TextureSize );

		void Find( string name, bool fallbackFirst, out TagEntry bitmap, out int index )
		{
			bitmap = null;
			index = 0;
			var slot = names.IndexOf( name );
			if ( slot < 0 && fallbackFirst && textures.Count > 0 )
				slot = 0;
			if ( slot >= 0 && slot < textures.Count )
			{
				bitmap = textures[slot].Reference( 0 );
				index = textures[slot].I16( 0x10 );
			}
		}

		Find( "base_map", fallbackFirst: true, out baseMap, out baseIndex );
		Find( "palette", fallbackFirst: false, out palette, out paletteIndex );
		Find( "alpha_map", fallbackFirst: false, out alphaMap, out alphaIndex );
		return (baseMap, baseIndex, palette, paletteIndex, alphaMap, alphaIndex);
	}
}

// Little-endian binary readers for synthetic tag parsing in headless tests.
static class BinaryRead
{
	public static byte U8( ReadOnlySpan<byte> s, int o ) => s[o];
	public static ushort U16( ReadOnlySpan<byte> s, int o ) => BinaryPrimitives.ReadUInt16LittleEndian( s.Slice( o, 2 ) );
	public static short I16( ReadOnlySpan<byte> s, int o ) => BinaryPrimitives.ReadInt16LittleEndian( s.Slice( o, 2 ) );
	public static int I32( ReadOnlySpan<byte> s, int o ) => BinaryPrimitives.ReadInt32LittleEndian( s.Slice( o, 4 ) );
	public static float F32( ReadOnlySpan<byte> s, int o ) => BinaryPrimitives.ReadSingleLittleEndian( s.Slice( o, 4 ) );
	public static Vector2 Vec2( ReadOnlySpan<byte> s, int o ) => new( F32( s, o ), F32( s, o + 4 ) );
	public static Vector3 Vec3( ReadOnlySpan<byte> s, int o ) => new( F32( s, o ), F32( s, o + 4 ), F32( s, o + 8 ) );

	public static ParticleProperty Property( ReadOnlySpan<byte> s, int o, Func<int, byte[]> resolveDataRef )
	{
		var input = (ParticleInput)U8( s, o );
		var range = (ParticleInput)U8( s, o + 1 );
		var modifier = U8( s, o + 2 );
		var modifierInput = (ParticleInput)U8( s, o + 3 );
		var blob = resolveDataRef?.Invoke( o ) ?? Array.Empty<byte>();
		return new ParticleProperty( input, range, modifier, modifierInput, new Halo3Function( blob ) );
	}
}

// A scenario trigger volume: oriented box from Position along Forward, Left (= Up x Forward) and Up by Extents (world units), or a Reach Sector polygon volume.
// Size and FromBytes are Halo 3's element (0x44); Read takes the game's layout.
public sealed record ScenarioTriggerVolume( string Name, int ObjectNameIndex, int NodeIndex, string NodeName, Vector3 Forward, Vector3 Up, Vector3 Position, Vector3 Extents )
{
	public const int Size = 0x44;

	public SectorVolume Sector { get; init; }
	public bool IsSector => Sector is not null;

	public bool Contains( Vector3 point )
	{
		if ( Sector is not null )
			return Sector.Contains( point );

		var forward = Forward.LengthSquared() > 1e-6f ? Vector3.Normalize( Forward ) : Vector3.UnitX;
		var up = Up.LengthSquared() > 1e-6f ? Vector3.Normalize( Up ) : Vector3.UnitZ;
		var left = Vector3.Cross( up, forward );
		if ( left.LengthSquared() > 1e-6f )
			left = Vector3.Normalize( left );
		else
			left = Vector3.UnitY;

		var offset = point - Position;
		var f = Vector3.Dot( offset, forward );
		var l = Vector3.Dot( offset, left );
		var u = Vector3.Dot( offset, up );
		return f >= 0 && f <= Extents.X && l >= 0 && l <= Extents.Y && u >= 0 && u <= Extents.Z;
	}

	public static IReadOnlyList<ScenarioTriggerVolume> Read( TagEntry scenarioTag )
	{
		if ( scenarioTag is null || scenarioTag.Data.IsNull )
			return Array.Empty<ScenarioTriggerVolume>();
		var at = scenarioTag.Cache.Game.Offsets.Scenario;
		var box = at.TriggerVolumeBox;
		return scenarioTag.Data.Block( at.TriggerVolumes, at.TriggerVolumeSize )
			.Select( e =>
			{
				var name = e.StringId( 0x0 ) ?? "";
				var sector = at.TriggerVolumeHasType && e.U16( 0xC ) == 1 ? SectorVolume.Read( e, name, at.TriggerVolumePrismSize ) : null;
				return new ScenarioTriggerVolume( name, e.I16( 0x4 ), e.I16( 0x6 ), e.StringId( 0x8 ) ?? "",
					e.Vec3( box ), e.Vec3( box + 0xC ), e.Vec3( box + 0x18 ), e.Vec3( box + 0x24 ) )
				{
					Sector = sector,
				};
			} )
			.ToList();
	}

	public static ScenarioTriggerVolume FromBytes( ReadOnlySpan<byte> data, string name = "", string nodeName = "" )
	{
		if ( data.Length < Size )
			throw new ArgumentException( $"ScenarioTriggerVolume requires at least {Size} bytes (got {data.Length}).", nameof( data ) );
		return new ScenarioTriggerVolume( name ?? "", BinaryRead.I16( data, 0x4 ), BinaryRead.I16( data, 0x6 ), nodeName ?? "",
			BinaryRead.Vec3( data, 0xC ), BinaryRead.Vec3( data, 0x18 ), BinaryRead.Vec3( data, 0x24 ), BinaryRead.Vec3( data, 0x30 ) );
	}
}

// A scenario cutscene flag (0x1C in Halo 3/ODST, 0x20 in Reach): name, world position, yaw and pitch in radians.
public sealed record ScenarioCutsceneFlag( string Name, Vector3 Position, float Yaw, float Pitch )
{
	public const int Size = 0x1C;

	public Vector3 Forward
	{
		get
		{
			var (sy, cy) = MathF.SinCos( Yaw );
			var (sp, cp) = MathF.SinCos( Pitch );
			return new Vector3( cy * cp, sy * cp, sp );
		}
	}

	public Vector3 Up
	{
		get
		{
			var (sy, cy) = MathF.SinCos( Yaw );
			var (sp, cp) = MathF.SinCos( Pitch );
			return new Vector3( -cy * sp, -sy * sp, cp );
		}
	}

	public static IReadOnlyList<ScenarioCutsceneFlag> Read( TagEntry scenarioTag )
	{
		if ( scenarioTag is null || scenarioTag.Data.IsNull )
			return Array.Empty<ScenarioCutsceneFlag>();
		var at = scenarioTag.Cache.Game.Offsets.Scenario;
		return scenarioTag.Data.Block( at.CutsceneFlags, at.CutsceneFlagSize )
			.Select( e => new ScenarioCutsceneFlag( e.StringId( at.CutsceneFlagName ) ?? "", e.Vec3( at.CutsceneFlagPosition ), e.F32( at.CutsceneFlagYaw ), e.F32( at.CutsceneFlagPitch ) ) )
			.ToList();
	}

	public static ScenarioCutsceneFlag FromBytes( ReadOnlySpan<byte> data, string name = "" )
	{
		if ( data.Length < Size )
			throw new ArgumentException( $"ScenarioCutsceneFlag requires at least {Size} bytes (got {data.Length}).", nameof( data ) );
		return new ScenarioCutsceneFlag( name ?? "", BinaryRead.Vec3( data, 0x4 ), BinaryRead.F32( data, 0x10 ), BinaryRead.F32( data, 0x14 ) );
	}
}

// A zone-set switch trigger volume: links a trigger volume to a begin (preload) and/or commit zone set index.
// Size and FromBytes are Halo 3's element (0x8); Read takes the game's element size.
public sealed record ZoneSetSwitchVolume( ushort Flags, int BeginZoneSet, int TriggerVolumeIndex, int CommitZoneSet, ScenarioTriggerVolume Volume )
{
	public const int Size = 0x8;

	public static IReadOnlyList<ZoneSetSwitchVolume> Read( TagEntry scenarioTag, IReadOnlyList<ScenarioTriggerVolume> volumes = null )
	{
		if ( scenarioTag is null || scenarioTag.Data.IsNull )
			return Array.Empty<ZoneSetSwitchVolume>();
		volumes ??= ScenarioTriggerVolume.Read( scenarioTag );
		var result = new List<ZoneSetSwitchVolume>();
		var at = scenarioTag.Cache.Game.Offsets.Scenario;
		foreach ( var e in scenarioTag.Data.Block( at.ZoneSetSwitchVolumes, at.ZoneSetSwitchVolumeSize ) )
		{
			var volumeIndex = e.I16( 0x4 );
			var volume = volumeIndex >= 0 && volumeIndex < volumes.Count ? volumes[volumeIndex] : null;
			if ( volume is not null )
				result.Add( new ZoneSetSwitchVolume( e.U16( 0x0 ), e.I16( 0x2 ), volumeIndex, e.I16( 0x6 ), volume ) );
		}
		return result;
	}

	public static ZoneSetSwitchVolume FromBytes( ReadOnlySpan<byte> data, IReadOnlyList<ScenarioTriggerVolume> volumes )
	{
		if ( data.Length < Size )
			throw new ArgumentException( $"ZoneSetSwitchVolume requires at least {Size} bytes (got {data.Length}).", nameof( data ) );
		var volumeIndex = BinaryRead.I16( data, 0x4 );
		var volume = volumes is not null && volumeIndex >= 0 && volumeIndex < volumes.Count ? volumes[volumeIndex] : null;
		return new ZoneSetSwitchVolume( BinaryRead.U16( data, 0x0 ), BinaryRead.I16( data, 0x2 ), volumeIndex, BinaryRead.I16( data, 0x6 ), volume );
	}
}

// Engine-free evaluator for Halo 3 campaign zone-set BSP visibility switching (and single-BSP masks).
// Returns the active BSP bitmask (0 = show all BSPs, e.g. single-BSP MP map or camera outside every BSP).
public sealed class ZoneSetSwitchEvaluator
{
	readonly IReadOnlyList<ScenarioZoneSet> _zoneSets;
	readonly IReadOnlyList<ZoneSetSwitchVolume> _switches;
	readonly Func<Vector3, uint> _containingBspsMask;
	int _lastSwitchVolume = -1;

	public int ActiveZoneSetIndex { get; private set; } = -1;
	public uint ActiveBspMask { get; private set; }

	public ZoneSetSwitchEvaluator( IReadOnlyList<ScenarioZoneSet> zoneSets, IReadOnlyList<ZoneSetSwitchVolume> switches, Func<Vector3, uint> containingBspsMask )
	{
		_zoneSets = zoneSets ?? Array.Empty<ScenarioZoneSet>();
		_switches = switches ?? Array.Empty<ZoneSetSwitchVolume>();
		_containingBspsMask = containingBspsMask;
	}

	// Returns whether a BSP index is visible under the given active mask (mask 0 shows every BSP).
	public static bool IsBspShown( uint activeMask, int bspIndex ) =>
		activeMask == 0 || (bspIndex >= 0 && bspIndex < 32 && (activeMask & (1u << bspIndex)) != 0);

	// Evaluates the camera position (Halo world units) against switch volumes and BSP cluster bounds.
	// availableBspsMask is the bitmask of BSPs currently enabled in the scene; when fewer than two BSPs are enabled, returns 0 (no-op).
	public uint Evaluate( Vector3 haloPoint, uint availableBspsMask )
	{
		// Single-BSP or fewer: leave everything shown.
		if ( _zoneSets.Count < 2 || availableBspsMask == 0 || (availableBspsMask & (availableBspsMask - 1)) == 0 )
		{
			ActiveZoneSetIndex = -1;
			ActiveBspMask = 0;
			_lastSwitchVolume = -1;
			return 0;
		}

		// Clear debounce once the camera leaves the volume that triggered the last switch.
		if ( _lastSwitchVolume >= 0 )
		{
			var stillIn = false;
			for ( var i = 0; i < _switches.Count; i++ )
			{
				if ( _switches[i].TriggerVolumeIndex == _lastSwitchVolume && _switches[i].Volume is not null && _switches[i].Volume.Contains( haloPoint ) )
				{
					stillIn = true;
					break;
				}
			}
			if ( !stillIn )
				_lastSwitchVolume = -1;
		}

		// Check zone-set switch trigger volumes (commit wins over begin when both are present).
		var switched = false;
		if ( _lastSwitchVolume < 0 )
		{
			for ( var i = 0; i < _switches.Count; i++ )
			{
				var sw = _switches[i];
				if ( sw.Volume is null || !sw.Volume.Contains( haloPoint ) )
					continue;

				if ( sw.CommitZoneSet >= 0 && sw.CommitZoneSet < _zoneSets.Count )
				{
					var mask = _zoneSets[sw.CommitZoneSet].BspMask & availableBspsMask;
					if ( mask != 0 )
					{
						ActiveZoneSetIndex = sw.CommitZoneSet;
						ActiveBspMask = mask;
						_lastSwitchVolume = sw.TriggerVolumeIndex;
						switched = true;
						break;
					}
				}
				else if ( sw.BeginZoneSet >= 0 && sw.BeginZoneSet < _zoneSets.Count )
				{
					var beginMask = _zoneSets[sw.BeginZoneSet].BspMask & availableBspsMask;
					if ( beginMask != 0 )
					{
						// Preload union while transitioning so neither the current corridor nor the next pops out.
						ActiveBspMask = ActiveBspMask != 0 ? (ActiveBspMask | beginMask) : beginMask;
						if ( ActiveZoneSetIndex < 0 )
							ActiveZoneSetIndex = sw.BeginZoneSet;
						_lastSwitchVolume = sw.TriggerVolumeIndex;
						switched = true;
						break;
					}
				}
			}
		}

		if ( switched )
			return ActiveBspMask;

		var containing = (_containingBspsMask?.Invoke( haloPoint ) ?? 0) & availableBspsMask;
		if ( ActiveBspMask != 0 && (containing & ActiveBspMask) != 0 )
			return ActiveBspMask;

		if ( containing == 0 )
			return 0;

		// Camera moved outside the active zone set (spawn, teleport, noclip): pick the best matching zone set.
		var bestIndex = -1;
		var bestOverlap = 0;
		var bestExtra = int.MaxValue;
		for ( var i = 0; i < _zoneSets.Count; i++ )
		{
			var mask = _zoneSets[i].BspMask & availableBspsMask;
			var overlap = BitCount( mask & containing );
			if ( overlap == 0 )
				continue;
			var extra = BitCount( mask & ~containing );
			if ( overlap > bestOverlap || (overlap == bestOverlap && extra < bestExtra) )
			{
				bestOverlap = overlap;
				bestExtra = extra;
				bestIndex = i;
			}
		}

		if ( bestIndex >= 0 )
		{
			ActiveZoneSetIndex = bestIndex;
			ActiveBspMask = _zoneSets[bestIndex].BspMask & availableBspsMask;
			return ActiveBspMask;
		}

		ActiveZoneSetIndex = -1;
		ActiveBspMask = containing;
		return ActiveBspMask;
	}

	public void Reset()
	{
		ActiveZoneSetIndex = -1;
		ActiveBspMask = 0;
		_lastSwitchVolume = -1;
	}

	static int BitCount( uint value )
	{
		var count = 0;
		while ( value != 0 )
		{
			value &= value - 1;
			count++;
		}
		return count;
	}
}
