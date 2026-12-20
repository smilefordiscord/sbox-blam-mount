using System.Collections.Generic;
using System.Linq;

namespace Blam.Halo3.Tags;

// What a light volume's function reads (ltvl input variable enum).
public enum LightVolumeInput : byte
{
	ProfilePosition = 0,
	GameTime = 1,
	Age = 2,
	Random = 3,
	Correlation1 = 4,
	Correlation2 = 5,
	Lod = 6,
	EffectAScale = 7,
	EffectBScale = 8,
}

// One light volume of a light volume system tag (ltvl block 0x0, 0x17C in Halo 3): a row of profiles (sprites) along its forward, as MCC's light_volume_update compute shader lays them out: count from length x density, each at offset + i x spacing, sized, coloured and faded by functions of its profile position (0-1 along the row).
// Its render method (shaders\light_volume: albedo, blend_mode, fog) starts at +0x4 with the layout of ShaderTag's.
public sealed class LightVolume
{
	public const int Size = 0x17C;

	public string Name { get; }
	public ShaderTag RenderMethod { get; }
	public RenderMethodDefinition Definition { get; }
	public IReadOnlyList<int> Options { get; }
	public TagEntry BaseMap { get; }
	public int BaseMapIndex { get; }
	public int AppearanceFlags { get; }
	public float BrightnessRatio { get; }
	public ParticleProperty Length { get; }
	public ParticleProperty Offset { get; }
	public ParticleProperty ProfileDensity { get; }
	public ParticleProperty ProfileLength { get; }
	public ParticleProperty ProfileThickness { get; }
	public ParticleProperty ProfileColor { get; }
	public ParticleProperty ProfileAlpha { get; }
	public ParticleProperty ProfileIntensity { get; }

	readonly bool _lodEnabled;
	readonly float _lodIn, _lodFeatherIn, _lodOut, _lodFeatherOut;

	public LightVolume( TagEntry tag, TagView e )
	{
		var fx = tag.Cache.Game.Offsets.Effect;
		var rmAt = tag.Cache.Game.Offsets.RenderMethod;
		Name = e.StringId( 0x0 ) ?? "";
		var rm = e.At( 0x4 );
		RenderMethod = ShaderTag.Get( tag, rm );
		Definition = RenderMethodDefinition.Get( rm.Reference( 0 ) );
		Options = rm.Block( rmAt.Options, 2 ).Select( o => (int)o.I16( 0 ) ).ToList();

		// The postprocess's base_map: its texture slot named in the template's texture names (rmt2 +0x6C).
		var postprocess = rm.Block( rmAt.Postprocess, rmAt.PostprocessSize );
		if ( postprocess.Count > 0 )
		{
			var pp = postprocess[0];
			var template = pp.Reference( 0 );
			var names = template is null || template.Data.IsNull ? [] : template.Data.Block( 0x6C, 4 ).Select( s => s.StringId( 0 ) ).ToList();
			var textures = pp.Block( 0x10, rmAt.TextureSize );
			var slot = names.IndexOf( "base_map" );
			if ( slot < 0 && textures.Count > 0 )
				slot = 0;
			if ( slot >= 0 && slot < textures.Count )
			{
				BaseMap = textures[slot].Reference( 0 );
				BaseMapIndex = textures[slot].I16( 0x10 );
			}
		}

		AppearanceFlags = e.U16( fx.LightVolume( 0x44 ) );
		BrightnessRatio = e.F32( fx.LightVolume( 0x48 ) );
		if ( fx.LightVolumeLodFlags >= 0 )
		{
			_lodEnabled = (e.U32( fx.LightVolumeLodFlags ) & 1) != 0;
			_lodIn = e.F32( fx.LightVolumeLodFlags + 0x4 );
			_lodFeatherIn = e.F32( fx.LightVolumeLodFlags + 0x8 );
			_lodOut = e.F32( fx.LightVolumeLodFlags + 0x10 );
			_lodFeatherOut = e.F32( fx.LightVolumeLodFlags + 0x14 );
		}
		Length = ParticleProperty.Read( e, fx.LightVolume( 0x4C ) );
		Offset = ParticleProperty.Read( e, fx.LightVolume( 0x6C ) );
		ProfileDensity = ParticleProperty.Read( e, fx.LightVolume( 0x8C ) );
		ProfileLength = ParticleProperty.Read( e, fx.LightVolume( 0xAC ) );
		ProfileThickness = ParticleProperty.Read( e, fx.LightVolume( 0xCC ) );
		ProfileColor = ParticleProperty.Read( e, fx.LightVolume( 0xEC ) );
		ProfileAlpha = ParticleProperty.Read( e, fx.LightVolume( 0x10C ) );
		ProfileIntensity = ParticleProperty.Read( e, fx.LightVolume( 0x12C ) );
	}

	// Reach light volumes carry their own LOD distances (flags bit 0); Halo 3 and ODST always return 1.
	public float LodAt( float distance )
	{
		if ( !_lodEnabled || _lodOut <= 0 )
			return 1;
		if ( distance <= _lodIn || distance >= _lodOut )
			return 0;
		if ( _lodFeatherIn > 0 && distance < _lodIn + _lodFeatherIn )
			return (distance - _lodIn) / _lodFeatherIn;
		if ( _lodFeatherOut > 0 && distance > _lodOut - _lodFeatherOut )
			return (_lodOut - distance) / _lodFeatherOut;
		return 1;
	}

	// The chosen option of a category (null if the definition has no such category).
	public string Option( string category )
	{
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

// A light volume system tag (ltvl).
public sealed class LightVolumeTag
{
	public static readonly TagClass Class = new( "ltvl" );

	public TagEntry Tag { get; }
	public IReadOnlyList<LightVolume> Volumes { get; }

	public LightVolumeTag( TagEntry tag )
	{
		Tag = tag;
		Volumes = tag.Data.Block( 0x0, tag.Cache.Game.Offsets.Effect.LightVolumeSize ).Select( e => new LightVolume( tag, e ) ).ToList();
	}

	public static bool IsLightVolume( TagEntry tag ) => tag is not null && tag.Address != 0 && tag.Class == Class;
}
