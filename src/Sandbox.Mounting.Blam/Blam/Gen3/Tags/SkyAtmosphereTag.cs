using System.Collections.Generic;
using System.Linq;

namespace Blam.Gen3.Tags;

// Inside the namespace so these win over s&box's global vector types when this compiles into the mount.
using Vector3 = System.Numerics.Vector3;

// One atmosphere setting of a sky atmosphere (skya +0x34, 0xA4 each), as stored: the sun, Rayleigh (beta m) and Mie (beta p) scattering, and patchy fog sheets.
public sealed record AtmosphereSetting(
	uint Flags, string Name, float Pitch, float Heading, Vector3 Color, float Intensity, float SeaLevel, float RayleighHeightScale, float MieHeightScale,
	float SunPhaseFunction, float DistanceBias, float MaxFogThickness, Vector3 BetaM, Vector3 BetaP, Vector3 BetaMThetaPrefix, Vector3 BetaPThetaPrefix,
	float SheetDensity, float FullIntensityHeight, float HalfIntensityHeight, Vector3 WindDirection )
{
	public static AtmosphereSetting Read( TagView s ) => new(
		s.U32( 0x00 ), s.StringId( 0x04 ), s.F32( 0x08 ), s.F32( 0x0C ), s.Vec3( 0x10 ), s.F32( 0x1C ), s.F32( 0x20 ), s.F32( 0x24 ), s.F32( 0x28 ),
		s.F32( 0x34 ), s.F32( 0x3C ), s.F32( 0x40 ), s.Vec3( 0x44 ), s.Vec3( 0x50 ), s.Vec3( 0x5C ), s.Vec3( 0x68 ),
		s.F32( 0x74 ), s.F32( 0x78 ), s.F32( 0x7C ), s.Vec3( 0x80 ) );
}

// The screen-aligned patchy fog sheets of a sky atmosphere (skya +0x4 fog bitmap, +0x14 repeat, +0x18 sheet spacing, +0x1C depth fade, +0x2C sort distance).
public sealed record PatchyFogSheets( TagEntry Bitmap, float TextureRepeatRate, float DistanceBetweenSheets, float DepthFadeFactor, float TransparentSortDistance );

// The scenario's sky atmosphere (scnr +0x680 skya): its atmosphere settings and patchy fog.
public static class SkyAtmosphereTag
{
	// The scenario's skya, or null.
	public static TagEntry Of( CacheFile cache )
	{
		if ( cache?.Game.Offsets.Scenario.SkyParametersSettings is not >= 0 )
			return null;
		return cache.Scenario?.Data.Reference( cache.Game.Offsets.Scenario.SkyParameters ) is { Data.IsNull: false } skya ? skya : null;
	}

	// A setting of the scenario's sky atmosphere, or null.
	public static AtmosphereSetting Setting( CacheFile cache, int index ) => Of( cache ) is { } skya && index >= 0 ? Setting( skya, cache.Game.Offsets.Scenario.SkyParametersSettings, index ) : null;

	static AtmosphereSetting Setting( TagEntry skya, int offset, int index )
	{
		var setting = skya.Data.Element( offset, 0xA4, index );
		return setting.IsNull ? null : AtmosphereSetting.Read( setting );
	}

	// The setting most of the scenario's clusters use, through the scenario's atmosphere palette (sid, i16 setting) and cluster data (+0x50: a 4-byte element per cluster, i16 palette index first); the first setting when no cluster names one.
	public static AtmosphereSetting Dominant( CacheFile cache )
	{
		var scenario = cache.Scenario?.Data ?? default;
		if ( scenario.IsNull )
			return null;
		var at = cache.Game.Offsets.Scenario;
		if ( at.SkyParametersSettings < 0 || at.AtmospherePaletteSize != 8 )
			return null;
		var skya = scenario.Reference( at.SkyParameters );
		var palette = scenario.Block( at.AtmospherePalette, 8 );
		if ( skya is null || skya.Data.IsNull )
			return null;
		if ( palette.Count == 0 )
			return Setting( skya, at.SkyParametersSettings, 0 );

		var uses = new Dictionary<int, int>();
		foreach ( var bsp in scenario.Block( at.ClusterData, at.ClusterDataSize ) )
		{
			foreach ( var cluster in bsp.Block( at.ClusterDataAtmosphere, 4 ) )
			{
				var index = cluster.I16( 0 );
				if ( index >= 0 && index < palette.Count )
					uses[index] = uses.GetValueOrDefault( index ) + 1;
			}
		}
		if ( uses.Count == 0 )
			return Setting( skya, at.SkyParametersSettings, 0 );

		var chosen = uses.OrderByDescending( u => u.Value ).ThenBy( u => u.Key ).First().Key;
		return Setting( skya, at.SkyParametersSettings, palette[chosen].I16( 4 ) );
	}

	// The scenario's patchy fog sheets, or null when its sky atmosphere has none.
	public static PatchyFogSheets PatchyFog( CacheFile cache )
	{
		if ( Of( cache ) is not { } skya )
			return null;
		var d = skya.Data;
		return new PatchyFogSheets( d.Reference( 0x04 ), d.F32( 0x14 ), d.F32( 0x18 ), d.F32( 0x1C ), d.F32( 0x2C ) );
	}
}
