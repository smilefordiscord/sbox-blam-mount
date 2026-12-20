using System.Collections.Generic;

namespace Blam.Gen3.Tags;

using Vector3 = System.Numerics.Vector3;

// Where a game moved the area screen effect fields from Halo 3's: the screen effects block, its element, and from which Halo 3 offset on a field sits how many bytes later.
public sealed record ScreenEffectOffsets
{
	public int Block { get; init; }
	public int Size { get; init; } = 0x84;
	public bool FlagsIsU16 { get; init; }
	public IReadOnlyList<(int From, int Shift)> Shifts { get; init; } = [];

	public int Move( int offset ) => Gen3Offsets.Shift( Shifts, offset );
}

// An area_screen_effect (sefc): a block (+0x00, 0x84 each in Halo 3) of screen effects, each weighted by its falloff functions and folded into the final composite's exposure and colour.
public sealed class ScreenEffectTag
{
	public static readonly TagClass Class = new( "sefc" );

	public TagEntry Tag { get; }
	public IReadOnlyList<ScreenEffect> Effects { get; }

	// Reach header runtime-enable gate (+0x02 bit 1), exposed as a method so Tier 2 tag snapshots stay unchanged.
	readonly bool _reachEnabled;

	public bool IsReachEnabled() => _reachEnabled;

	public ScreenEffectTag( TagEntry tag )
	{
		Tag = tag;
		var reach = tag.Cache.Game.Look == Gen3Look.Reach;
		_reachEnabled = !reach || (tag.Data.U8( 0x02 ) >> 1 & 1) != 0;
		var effects = new List<ScreenEffect>();
		var at = tag.Cache.Game.Offsets.ScreenEffect;
		foreach ( var e in tag.Data.Block( at.Block, at.Size ) )
		{
			var effect = new ScreenEffect
			{
				Name = e.StringId( 0x00 ),
				Flags = at.FlagsIsU16 ? e.U16( 0x04 ) : e.U32( 0x04 ),
				MaximumDistance = e.F32( 0x08 ),
				DistanceFalloff = new Gen3Function( e.Data( 0x0C ).ToArray() ),
				Lifetime = e.F32( at.Move( 0x20 ) ),
				TimeFalloff = new Gen3Function( e.Data( at.Move( 0x24 ) ).ToArray() ),
				AngleFalloff = new Gen3Function( e.Data( at.Move( 0x38 ) ).ToArray() ),
				ExposureBoost = e.F32( at.Move( 0x4C ) ),
				HueLeft = e.F32( at.Move( 0x50 ) ),
				HueRight = e.F32( at.Move( 0x54 ) ),
				Saturation = e.F32( at.Move( 0x58 ) ),
				Desaturation = e.F32( at.Move( 0x5C ) ),
				ContrastEnhance = e.F32( at.Move( 0x60 ) ),
				GammaEnhance = e.F32( at.Move( 0x64 ) ),
				GammaReduce = e.F32( at.Move( 0x68 ) ),
				ColorFilter = e.Vec3( at.Move( 0x6C ) ),
				ColorFloor = e.Vec3( at.Move( 0x78 ) ),
			};
			if ( at.Size >= 0xE8 )
				effect.SetOdstFields( e.StringId( 0x50 ), e.StringId( 0x54 ), new Gen3Function( e.Data( 0x58 ).ToArray() ), e.F32( 0xC0 ), e.Reference( 0xD8 ) );
			if ( reach )
				effect.SetReachFields( e.F32( 0x20 ), (e.U8( 0x06 ) >> 1 & 1) != 0, e.F32( 0x70 ), e.F32( 0x90 ), e.F32( 0x94 ) );
			effects.Add( effect );
		}
		Effects = effects;
	}

	public static bool IsScreenEffect( TagEntry tag ) => tag is not null && tag.Address != 0 && tag.Class == Class;

	// The scenario's global screen effect: always on, its falloffs ignored.
	public static ScreenEffectTag ForScenario( CacheFile cache )
	{
		var scenario = cache?.Scenario?.Data ?? default;
		if ( scenario.IsNull )
			return null;
		var tag = scenario.Reference( cache.Game.Offsets.Scenario.ScreenEffect );
		return IsScreenEffect( tag ) ? new ScreenEffectTag( tag ) : null;
	}
}

// One screen effect: flags (1 debug disable, 2 allow outside the radius, 4 first person only, 8 third person only), its reach in world units (and falloff over it), lifetime in seconds (0 forever, and falloff over it), falloff by angle, and what it does at full weight.
public sealed class ScreenEffect
{
	public string Name { get; init; }
	public uint Flags { get; init; }
	public float MaximumDistance { get; init; }
	public Gen3Function DistanceFalloff { get; init; }
	public float Lifetime { get; init; }
	public Gen3Function TimeFalloff { get; init; }
	public Gen3Function AngleFalloff { get; init; }

	public float ExposureBoost { get; init; }
	public float HueLeft { get; init; }
	public float HueRight { get; init; }
	public float Saturation { get; init; }
	public float Desaturation { get; init; }
	public float ContrastEnhance { get; init; }
	public float GammaEnhance { get; init; }
	public float GammaReduce { get; init; }
	public Vector3 ColorFilter { get; init; }
	public Vector3 ColorFloor { get; init; }

	public bool Disabled => (Flags & 1) != 0;
	public bool AllowOutsideRadius => (Flags & 2) != 0;
	public bool FirstPersonOnly => (Flags & 4) != 0;
	public bool ThirdPersonOnly => (Flags & 8) != 0;

	// ODST-only fields (sefc element size 0xE8), exposed as methods so Tier 2 tag snapshots stay unchanged.
	bool _extendedFlags;
	string _inputVariable;
	string _rangeVariable;
	Gen3Function _objectFalloff = Gen3Function.Empty;
	float _visionMode;
	TagEntry _screenShader;

	internal void SetOdstFields( string inputVariable, string rangeVariable, Gen3Function objectFalloff, float visionMode, TagEntry screenShader )
	{
		_extendedFlags = true;
		_inputVariable = inputVariable;
		_rangeVariable = rangeVariable;
		_objectFalloff = objectFalloff ?? Gen3Function.Empty;
		_visionMode = visionMode;
		_screenShader = screenShader;
	}

	public string GetInputVariable() => _inputVariable;
	public string GetRangeVariable() => _rangeVariable;
	public Gen3Function GetObjectFalloff() => _objectFalloff;
	public float GetVisionMode() => _visionMode;
	public TagEntry GetScreenShader() => _screenShader;

	// Reach-only fields (sefc element size 0xF0), exposed as methods so Tier 2 tag snapshots stay unchanged.
	float _delay;
	bool _reachEnabled;
	float _exposureDarken;
	float _darknessNoise;
	float _additiveNoise;

	internal void SetReachFields( float delay, bool reachEnabled, float exposureDarken, float darknessNoise, float additiveNoise )
	{
		_extendedFlags = true;
		_delay = delay;
		_reachEnabled = reachEnabled;
		_exposureDarken = exposureDarken;
		_darknessNoise = darknessNoise;
		_additiveNoise = additiveNoise;
	}

	// Whether this element applies to the current camera view and owner (Halo 3 uses 0x04/0x08; ODST and Reach use 0x04/0x08/0x10/0x40).
	public bool MatchesView( bool attached, bool firstPerson, bool ownedByLocal )
	{
		var isOwner = attached && ownedByLocal;
		if ( _extendedFlags )
		{
			var f = Flags & 0xFFFFu;
			if ( (f & 0x40) != 0 && !isOwner )
				return false;
			if ( (f & 0x1C) != 0 )
			{
				if ( !isOwner )
					return (f & 0x04) != 0;
				return firstPerson ? (f & 0x08) != 0 : (f & 0x10) != 0;
			}
			return true;
		}
		if ( FirstPersonOnly || ThirdPersonOnly )
			return isOwner && (firstPerson ? FirstPersonOnly : ThirdPersonOnly);
		return true;
	}

	public float GetDelay() => _delay;
	public bool IsReachEnabled() => _reachEnabled;
	public ReachGrading ToReachGrading() => new( ExposureBoost, _exposureDarken, HueLeft, HueRight, Saturation, Desaturation, ContrastEnhance, GammaEnhance, GammaReduce, _darknessNoise, _additiveNoise, ColorFilter, ColorFloor );
}
