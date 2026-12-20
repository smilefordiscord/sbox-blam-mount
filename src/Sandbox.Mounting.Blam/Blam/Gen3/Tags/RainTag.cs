using System;
using System.Collections.Generic;

namespace Blam.Gen3.Tags;

// Inside the namespace so these win over s&box's global vector types when this compiles into the mount.
using Vector3 = System.Numerics.Vector3;

// One entry of Reach's scenario weather palette (scnr +0x54C, 0x14 each: stringId name, rain tag reference).
public readonly record struct RainPaletteEntry( string Name, TagEntry Rain );

// A Halo: Reach rain_definition (rain, 0x140 bytes) tag (docs/reach/rain.md).
public sealed class RainTag
{
	public TagEntry Tag { get; }
	public float RainAmount { get; }
	public TagEntry Effect { get; }
	public TagEntry ScreenEffect { get; }
	public TagEntry CameraFx { get; }
	public uint Flags { get; }
	public TagEntry DropTexture { get; }
	public TagEntry SplashTexture { get; }
	public float CubeSize { get; }
	public Vector3 Direction { get; }
	public float Speed { get; }
	public float DropSize { get; }
	public float MotionDamping { get; }
	public float MaxStreakAspect { get; }
	public float MinBrightnessAspect { get; }
	public Vector3 DropTint { get; }
	public float DropIntensity { get; }
	public float DropAlpha { get; }
	public float DropFadeDistance { get; }
	public float SplashSize { get; }
	public Vector3 SplashTint { get; }
	public float SplashIntensity { get; }
	public float SplashAlpha { get; }
	public TagEntry SheetTexture { get; }
	public float SheetSpeed { get; }
	public float SheetDepthFade { get; }
	public float SheetStartDistance { get; }
	public float SheetIntensity { get; }
	public float WetnessFadeIn { get; }
	public float WetnessFadeOut { get; }
	public Vector3 WetnessDarkening { get; }
	internal float RippleStrength { get; }

	// Bit 0: standard premultiplied alpha blend (1) versus distortion/refraction mode (0).
	public bool AlphaBlend => (Flags & 1) != 0;

	// Wrapping drop cube side length in world units after scaling by rain amount.
	public float EffectiveCubeSize => RainAmount > 1e-4f ? CubeSize / RainAmount : float.PositiveInfinity;

	// False for dry placeholder tags like m70_no_rain whose cube size is 12800 wu.
	public bool HasDrops => DropTexture is { Data.IsNull: false } && RainAmount > 1e-4f && EffectiveCubeSize is > 0f and < 1000f && DropSize > 0f && Speed > 0f && DropAlpha > 0f;

	public RainTag( TagEntry tag )
	{
		Tag = tag;
		var d = tag.Data;
		RainAmount = d.F32( 0x04 );
		Effect = d.Reference( 0x08 );
		ScreenEffect = d.Reference( 0x18 );
		CameraFx = d.Reference( 0x28 );
		Flags = d.U32( 0x38 );
		DropTexture = d.Reference( 0x3C );
		SplashTexture = d.Reference( 0x4C );
		CubeSize = d.F32( 0x5C );
		var dir = d.Vec3( 0x60 );
		var len = dir.Length();
		Direction = len > 1e-5f ? dir / len : new Vector3( 0, 0, -1 );
		Speed = d.F32( 0x6C );
		DropSize = d.F32( 0x70 );
		MotionDamping = d.F32( 0x74 );
		MaxStreakAspect = d.F32( 0x78 );
		MinBrightnessAspect = d.F32( 0x7C );
		DropTint = d.Vec3( 0x80 );
		DropIntensity = d.F32( 0x8C );
		DropAlpha = d.F32( 0x90 );
		DropFadeDistance = d.F32( 0x94 );
		SplashSize = d.F32( 0x9C );
		SplashTint = d.Vec3( 0xAC );
		SplashIntensity = d.F32( 0xB8 );
		SplashAlpha = d.F32( 0xBC );
		SheetTexture = d.Reference( 0xD0 );
		SheetSpeed = d.F32( 0xE0 );
		SheetDepthFade = d.F32( 0xE4 );
		SheetStartDistance = d.F32( 0xE8 );
		SheetIntensity = d.F32( 0xEC );
		WetnessFadeIn = d.F32( 0x12C );
		WetnessFadeOut = d.F32( 0x130 );
		WetnessDarkening = d.Vec3( 0x134 );
		RippleStrength = d.F32( 0xCC );
	}

	// The scenario's weather palette entries, empty where the game has none.
	public static RainPaletteEntry[] Palette( CacheFile cache )
	{
		var scenario = cache?.Scenario?.Data ?? default;
		var at = cache?.Game.Offsets.Scenario;
		if ( scenario.IsNull || at is null || at.WeatherPalette < 0 )
			return [];
		var block = scenario.Block( at.WeatherPalette, 0x14 );
		var result = new RainPaletteEntry[block.Count];
		for ( var i = 0; i < block.Count; i++ )
			result[i] = new RainPaletteEntry( block[i].StringId( 0 ) ?? "", block[i].Reference( 4 ) );
		return result;
	}

	// Picks the active rain tag for a Reach scenario from its weather palette and script-driven weather_animate* calls.
	public static TagEntry SelectDefault( IReadOnlyList<RainPaletteEntry> palette, IReadOnlySet<string> scriptStates, Func<TagEntry, bool> hasDrops )
	{
		if ( palette is null || palette.Count == 0 )
			return null;
		if ( scriptStates is { Count: > 0 } )
		{
			foreach ( var entry in palette )
			{
				if ( entry.Rain is not null && !string.IsNullOrEmpty( entry.Name ) && scriptStates.Contains( entry.Name ) && hasDrops( entry.Rain ) )
					return entry.Rain;
			}
			return null;
		}
		var fallback = palette[0].Rain;
		return fallback is not null && hasDrops( fallback ) ? fallback : null;
	}

	// The scenario's active Reach rain tag, or null on dry maps.
	public static TagEntry DefaultFor( CacheFile cache )
	{
		var palette = Palette( cache );
		if ( palette.Length == 0 )
			return null;
		HashSet<string> states = null;
		try
		{
			states = ScenarioScripts.Read( cache.Scenario ).WeatherStates();
		}
		catch ( Exception )
		{
		}
		return SelectDefault( palette, states, static t => !t.Data.IsNull && new RainTag( t ).HasDrops );
	}
}
