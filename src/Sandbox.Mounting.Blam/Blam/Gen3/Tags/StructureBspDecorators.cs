using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace Blam.Gen3.Tags;

// Inside the namespace so these win over s&box's global Vector types when this compiles into the mount.
using Quaternion = System.Numerics.Quaternion;
using Vector3 = System.Numerics.Vector3;

// One placed decorator. Rotation is unnormalised: Halo 3's decorator vertex shader rotates the model vertex by q v q* with the raw quaternion, which also scales by |q|^2 (0.3..1 on Valhalla), after decompressing the vertex with DecoratorSetTag.ModelCompression.
// Wind is byte 6 / 256 (0..1): how far the instance bends in the wind for a wind decorator, how much of the sun reaches it for a Halo 3 sun one (DecoratorSun); Light is the radiance it's lit with (rgb * 2^(63.75 a - 31.75)), before simple lights.
// On Reach, SunVisibility is byte 4 / 255 (0 when <= 1, matching the VS gate) and Color is COLOR1.rgb before the shared exponent (multiplied into Reach's analytical sun term).
public readonly record struct DecoratorInstance( Vector3 Position, Quaternion Rotation, int Type, Vector3 Light, float Wind, float SunVisibility = 0, Vector3 Color = default )
{
	public float Scale => Rotation.LengthSquared();
	public Quaternion Orientation => Rotation.LengthSquared() > 1e-12f ? Quaternion.Normalize( Rotation ) : Quaternion.Identity;
	public Vector3 Transform( Vector3 p ) => Position + Vector3.Transform( p, Orientation ) * Scale;
}

// The sun Halo 3's decorator shaders read (DecoratorsGlobalsVS): the last of the sky render model's lights (mode +0xE8, 0x1C each: direction toward it, colour, intensity), its colour times its intensity times 0.2. Zanzibar's is (0.915, 0.776, 0.601) from (-0.763, 0.067, 0.643).
// On Reach, the analytical sun comes from the sky model's vMF sun (mode +0x224 direction, +0x230 intensity, unscaled) and each shader scales it by 1 / pi or 0.65 / pi.
public readonly record struct DecoratorSun( Vector3 Direction, Vector3 Color )
{
	public static DecoratorSun? FromSkyModel( TagEntry renderModel )
	{
		if ( renderModel is null )
			return null;
		var vmfSun = renderModel.Cache.Game.Offsets.RenderModel.VmfSun;
		if ( vmfSun >= 0 )
		{
			var d = renderModel.Data;
			var sunDir = d.Vec3( vmfSun );
			if ( sunDir.LengthSquared() > 1e-12f )
				return new DecoratorSun( Vector3.Normalize( sunDir ), d.Vec3( vmfSun + 12 ) );
		}
		var lights = renderModel.Data.Block( renderModel.Cache.Game.Offsets.DecoratorSet.SkyModelLights, 0x1C );
		if ( lights is null || lights.Count == 0 )
			return null;
		var last = lights[lights.Count - 1];
		var direction = last.Vec3( 0 );
		var scale = renderModel.Cache.Game.Offsets.DecoratorSet.ReachShaders ? 1f : 0.2f;
		return direction.LengthSquared() > 1e-12f ? new DecoratorSun( Vector3.Normalize( direction ), last.Vec3( 0xC ) * last.F32( 0x18 ) * scale ) : null;
	}

	// A decorator vertex's light as Halo 3's decorator vertex shaders make it from the instance's, by the set's render shader (dctr +0x31): sun (3) adds the sun times the instance's sun amount times N.L; shaded (5) scales by 0.9 + 0.2 saturate(cos) of the vertex's offset from the instance origin to the sun (DecoratorsPS contrast (0.9, 0.2)); wind (0) and static (1) take it as it is.
	public Vector3 Light( int renderShader, DecoratorInstance instance, Vector3 normal, Vector3 offset )
	{
		if ( renderShader == DecoratorSetTag.SunShader && normal.LengthSquared() > 1e-12f )
			return instance.Light + Color * instance.Wind * Math.Max( Vector3.Dot( Vector3.Normalize( normal ), Direction ), 0 );
		if ( renderShader == DecoratorSetTag.ShadedShader && offset.LengthSquared() > 1e-12f )
			return instance.Light * (0.9f + 0.2f * Math.Clamp( Vector3.Dot( Vector3.Normalize( offset ), Direction ), 0, 1 ));
		return instance.Light;
	}

	// A Reach decorator vertex's light across all 7 Reach decorator shaders (decorators-water.md §1.2-1.3): 0/1/4 add flat analytical sun (0.65 / pi), 2/3 add analytical sun times N.L / pi, 5/6 use the radial offset from the instance origin for N.L / pi and then scale by DecoratorsPS.contrast (dctr +0x84).
	public Vector3 LightReach( int renderShader, DecoratorInstance instance, Vector3 normal, Vector3 offset, float contrastOffset, float contrastScale )
	{
		var (ambient, sun) = LightReachSplit( renderShader, instance, normal, offset, contrastOffset, contrastScale );
		return ambient + sun;
	}

	// Splits a Reach decorator vertex's light into ambient and analytical sun terms so cloud shadows modulate only the sun share.
	internal (Vector3 Ambient, Vector3 Sun) LightReachSplit( int renderShader, DecoratorInstance instance, Vector3 normal, Vector3 offset, float contrastOffset, float contrastScale )
	{
		var ambient = instance.Light;
		var sun = Vector3.Zero;
		if ( renderShader is 5 or 6 )
		{
			var ndotl = offset.LengthSquared() > 1e-12f ? Math.Clamp( Vector3.Dot( Vector3.Normalize( offset ), Direction ), 0, 1 ) : 0;
			if ( instance.SunVisibility > 0 )
				sun = Color * instance.Color * instance.SunVisibility * (ndotl / MathF.PI);
			var contrast = Math.Max( 0f, contrastOffset + contrastScale * ndotl );
			return (ambient * contrast, sun * contrast);
		}
		if ( instance.SunVisibility > 0 )
		{
			if ( renderShader is 2 or 3 )
			{
				var ndotl = normal.LengthSquared() > 1e-12f ? Math.Max( Vector3.Dot( Vector3.Normalize( normal ), Direction ), 0 ) : 0;
				sun = Color * instance.Color * instance.SunVisibility * (ndotl / MathF.PI);
			}
			else
				sun = Color * instance.Color * instance.SunVisibility * (0.65f / MathF.PI);
		}
		return (ambient, sun);
	}
}

// A cluster's decorators of one set (cluster +0xE8, 0x3C), sorted by type: the instances in one of the BSP's decorator buffers.
public sealed record DecoratorGroup( int Cluster, int Set, IReadOnlyList<DecoratorInstance> Instances );

// Where a game keeps the decorator set (dctr) fields, and the sky render model's lights the decorator sun comes from (mode); Halo 3's by default.
// Reach's dctr (0x100) has 4 LOD render models from +0x0 and fades by LOD from +0xB4 (start, end, scale, offset each); its render shaders are another list (geometry.md §5.1).
public sealed record DecoratorSetOffsets
{
	public int TypeCount { get; init; } = 0x1C;
	public int Texture { get; init; } = 0x20;
	public int RenderFlags { get; init; } = -1;
	public int RenderShader { get; init; } = 0x31;
	public int Contrast { get; init; } = -1;
	public int MaxValidLod { get; init; } = -1;
	public int FadeStart { get; init; } = 0x64;
	public int FadeEnd { get; init; } = 0x68;
	public int SkyModelLights { get; init; } = 0xE8;
	public float AlphaCutoff { get; init; } = 0.3f;
	public bool ReachShaders { get; init; }
}

// A decorator_set (dctr) tag: a render model whose instance mesh holds one subpart per decorator type, and the bitmap and shader it's drawn with (Assembly Halo3 dctr layout, which MCC keeps).
public sealed class DecoratorSetTag( TagEntry tag )
{
	public TagEntry Tag { get; } = tag;
	public TagEntry RenderModel => Tag.Data.Reference( 0 ) is { Address: not 0 } model && model.Class == new TagClass( "mode" ) ? model : null;
	public int TypeCount => Tag.Data.I32( Tag.Cache.Game.Offsets.DecoratorSet.TypeCount );
	public TagEntry Texture => Tag.Data.Reference( Tag.Cache.Game.Offsets.DecoratorSet.Texture );

	// Halo 3: 0 default, 1 no wind, 2 static, 3 sun, 4 wavy, 5 shaded. Reach: 0 wind billboard, 1 static billboard, 2 mesh, 3 far object, 4 underwater, 5 volume, 6 wind volume.
	public int RenderShader => Tag.Data.U8( Tag.Cache.Game.Offsets.DecoratorSet.RenderShader );
	public const int SunShader = 3;
	public const int ShadedShader = 5;

	// The distances (world units) the set starts fading at and is gone by, as the tag has them (Valhalla's grass 7..12; Reach's first LOD).
	public float FadeStart => Tag.Data.F32( Tag.Cache.Game.Offsets.DecoratorSet.FadeStart );
	public float FadeEnd => Tag.Data.F32( Tag.Cache.Game.Offsets.DecoratorSet.FadeEnd );

	// The distances MCC fades the set over: Halo 3's shader LOD constants give fade = saturate( (end - d) / (end - start) ), start 7.926x the tag's and the fade 11.323x as long (riverworld capture, three sets, all exact), discarding below 0.3; Reach stores world-unit LOD transitions at +0xB4 and culls at maxValidLod (+0xB0), clipping at 0.5.
	public const float FadeCutoff = 0.3f;
	public (float Start, float End) MccFade()
	{
		var at = Tag.Cache.Game.Offsets.DecoratorSet;
		if ( at.MaxValidLod >= 0 )
		{
			var lod = Math.Clamp( Tag.Data.I32( at.MaxValidLod ), 0, 3 );
			var offset = at.FadeStart + lod * 0x10;
			return (Tag.Data.F32( offset ), Tag.Data.F32( offset + 4 ));
		}
		var start = FadeStart * 7.926f;
		return (start, start + (FadeEnd - FadeStart) * 11.323f);
	}

	// Whether the set renders both faces (always on Halo 3; bit 0 of renderFlags on Reach).
	public bool IsTwoSided()
	{
		var flags = Tag.Cache.Game.Offsets.DecoratorSet.RenderFlags;
		return flags < 0 || (Tag.Data.U8( flags ) & 1) != 0;
	}

	// DecoratorsPS.contrast (offset, scale) for shaded/volume decorators: Halo 3's hardcoded (0.9, 0.2), Reach's dctr +0x84.
	public (float Offset, float Scale) Contrast()
	{
		var offset = Tag.Cache.Game.Offsets.DecoratorSet.Contrast;
		return offset < 0 ? (0.9f, 0.2f) : (Tag.Data.F32( offset ), Tag.Data.F32( offset + 4 ));
	}

	public float AlphaCutoff() => Tag.Cache.Game.Offsets.DecoratorSet.AlphaCutoff;

	public bool UsesReachShaders() => Tag.Cache.Game.Offsets.DecoratorSet.ReachShaders;

	// The decorator model's vertex bounds: MCC's Position_Compression constants are exactly twice the model's compression bounds on every set (nine on Valhalla), so the model draws at 2x before the instance's |q|^2 scale.
	public static GeometryCompression ModelCompression( RenderGeometry geometry )
	{
		var c = geometry.Compression.Count > 0 ? geometry.Compression[0] : GeometryCompression.Identity;
		return new GeometryCompression( c.Min * 2, c.Max * 2, c.UvMin, c.UvMax );
	}
}

// The BSP's decorators: its decorator sets and every cluster's decorator groups, decoded from the decorator render geometry's instance buffers (format 20, 16 bytes).
// Instance (MCC's DecoratorsVS reads it as u16 x4, unorm8 x4, unorm8 x4): u16 x3 position (group offset + u16 * group scale), u8 wind amount (/256), u8 type, unorm8 x4 quaternion (x2-1), unorm8 rgb light + exponent (checked against the ground on riverworld).
// Reach's instance (decorators-water.md §1.2): u32 position as 11-11-10 bit fractions of the group's size from its offset, u8 x4 (sun visibility, pad, wind weight, type), snorm8 x4 quaternion stored w z y x, unorm8 rgb light + exponent.
// Its group sorts the instances by type and lists where each type but the last ends (geometry.md §5.2), which byte 7 matches on every group.
public sealed class StructureBspDecorators
{
	public IReadOnlyList<TagEntry> Sets { get; }
	public IReadOnlyList<DecoratorGroup> Groups { get; }

	StructureBspDecorators( IReadOnlyList<TagEntry> sets, IReadOnlyList<DecoratorGroup> groups )
	{
		Sets = sets;
		Groups = groups;
	}

	// Null if the BSP has no decorators or their buffers are stripped.
	public static StructureBspDecorators Load( StructureBspTag bsp )
	{
		var d = bsp.Tag.Data;
		var at = bsp.Tag.Cache.Game.Offsets.StructureBsp;
		var sets = new List<TagEntry>();
		foreach ( var s in d.Block( at.DecoratorSets, 0x10 ) )
			sets.Add( s.Reference( 0 ) is { Address: not 0 } set ? set : null );
		if ( sets.Count == 0 )
			return null;

		var geometry = new RenderGeometry( d, bsp.Tag.Cache.Game.Offsets.RenderGeometry.StructureBspDecoratorOffset );
		if ( !geometry.Load() )
			return null;

		var groups = new List<DecoratorGroup>();
		var clusters = d.Block( at.Clusters, at.ClusterSize );
		for ( var c = 0; c < clusters.Count; c++ )
		{
			foreach ( var g in clusters[c].Block( at.ClusterDecoratorGrids, 0x3C ) )
			{
				int count = g.I16( 0 ), set = g.I8( 2 ), buffer = g.I8( 3 ), offset = g.I32( 4 );
				if ( count <= 0 || geometry.Buffer( buffer ) is not { Format: 20, Stride: 16 } vb || offset < 0 || offset + count * 16 > vb.Data.Length )
					continue;

				var origin = g.Vec3( 0x08 );
				var scale = g.Vec3( 0x18 );
				var data = vb.Data.Span.Slice( offset, count * 16 );
				var instances = new DecoratorInstance[count];
				if ( at.DecoratorGridTypeEnds >= 0 )
				{
					var ends = g.Block( at.DecoratorGridTypeEnds, 2 );
					var type = 0;
					for ( var i = 0; i < count; i++ )
					{
						while ( type < ends.Count && i >= ends[type].I16( 0 ) )
							type++;
						var e = data[(i * 16)..];
						var packed = BinaryPrimitives.ReadUInt32LittleEndian( e );
						var position = origin + new Vector3( (packed & 0x7FF) / 2047f, ((packed >> 11) & 0x7FF) / 2047f, (packed >> 22) / 1023f ) * scale;
						var rotation = new Quaternion( Snorm8( e[11] ), Snorm8( e[10] ), Snorm8( e[9] ), Snorm8( e[8] ) );
						var color = new Vector3( e[12], e[13], e[14] ) / 255f;
						var light = color * MathF.Pow( 2, 63.75f * e[15] / 255f - 31.75f );
						var sunVisibility = e[4] > 1 ? e[4] / 255f : 0f;
						instances[i] = new DecoratorInstance( position, rotation, type, light, e[6] / 256f, sunVisibility, color );
					}
					groups.Add( new DecoratorGroup( c, set, instances ) );
					continue;
				}

				for ( var i = 0; i < count; i++ )
				{
					var e = data[(i * 16)..];
					var position = origin + new Vector3( U16( e, 0 ), U16( e, 2 ), U16( e, 4 ) ) * scale;
					var rotation = new Quaternion( Snorm( e[8] ), Snorm( e[9] ), Snorm( e[10] ), Snorm( e[11] ) );
					var light = new Vector3( e[12], e[13], e[14] ) / 255f * MathF.Pow( 2, 63.75f * e[15] / 255f - 31.75f );
					instances[i] = new DecoratorInstance( position, rotation, e[7], light, e[6] / 256f );
				}
				groups.Add( new DecoratorGroup( c, set, instances ) );
			}
		}

		return new StructureBspDecorators( sets, groups );
	}

	static int U16( ReadOnlySpan<byte> b, int offset ) => BinaryPrimitives.ReadUInt16LittleEndian( b[offset..] );

	static float Snorm( byte b ) => b / 255f * 2 - 1;

	static float Snorm8( byte b ) => Math.Max( (sbyte)b / 127f, -1f );
}
