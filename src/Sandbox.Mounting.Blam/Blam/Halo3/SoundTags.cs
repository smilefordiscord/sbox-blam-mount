using System;
using System.Collections.Generic;
using System.Linq;

namespace Blam.Halo3;

// One variation of a sound: its FMOD subsound hash names the bank sample (see SoundBanks).
public sealed record SoundPermutation( string Name, uint Hash, float GainDecibels, float SkipFraction );

// A sound's variations for a range of pitches (cents), recorded at NaturalPitch.
public sealed record SoundPitchRange( string Name, short NaturalPitch, short BendMin, short BendMax, short MaxGainMin, short MaxGainMax, IReadOnlyList<SoundPermutation> Permutations )
{
	public bool HasFullGainAt( float pitch ) => pitch >= MaxGainMin && pitch <= MaxGainMax;

	public float RateAt( float pitch ) => MathF.Pow( 2, (pitch - NaturalPitch) / 1200f );

	public float DistanceTo( float pitch ) => pitch < BendMin ? BendMin - pitch : pitch > BendMax ? pitch - BendMax : 0;
}

// Playback parameters (ugh! playbacks, 0x44): distance override flags (bits 0-3 = use class dont_play/attack/min/max), distances in world units, gains in dB, random pitch in cents, and how fast a looping sound's range choice follows its scale (+0x18, scale per second).
public sealed record SoundPlayback( uint DistanceFlags, float DontPlayDistance, float AttackDistance, float MinimumDistance, float MaximumDistance, float SkipFraction,
	float GainBase, float GainVariance, short RandomPitchMin, short RandomPitchMax, float MaximumBendPerSecond = 0 )
{
	public static readonly SoundPlayback None = new( 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 );
}

// Scale modifiers at scale 0 and 1 (ugh! scales, 0x14), as in Halo 2.
public sealed record SoundScale( float GainMin, float GainMax, short PitchMin, short PitchMax, float SkipMin, float SkipMax )
{
	public static readonly SoundScale None = new( 0, 0, 0, 0, 1, 1 );

	public float PitchAt( float scale ) => PitchMin + (PitchMax - PitchMin) * scale;
}

// A sound class (sncl entry, 0x98): copy limits, default 4-point distances (dont_play, attack, min, max), gain bounds; multilingual classes are dialog.
public sealed record SoundClass( float DistanceMin, float DistanceMax, float GainMin, float GainMax, bool Multilingual,
	float DontPlayDistance = 0, float AttackDistance = 0, int MaxPerTag = 0, int MaxPerObject = 0, int PreemptionMs = 0 );

// Per-game layout of matg sound globals and sncl entries; defaults are Halo 3's.
public sealed record SoundClassesOffsets
{
	public int GlobalsBlock { get; init; } = 0x3D4;
	public int GlobalsSize { get; init; } = 0x50;
	public int ClassSize { get; init; } = 0x98;
	public int PreemptionTime { get; init; } = 0x04;
	public int InternalFlags { get; init; } = 0x08;
	public int DontPlayDistance { get; init; } = 0x34;
	public int AttackDistance { get; init; } = 0x38;
	public int MinimumDistance { get; init; } = 0x3C;
	public int MaximumDistance { get; init; } = 0x40;
	public int GainMin { get; init; } = 0x44;
	public int GainMax { get; init; } = 0x48;
}

// The sound classes the globals reference (matg sound globals, first entry's sncl ref at +0x0).
public sealed class SoundClasses
{
	const ushort MultilingualFlag = 1 << 7;

	public IReadOnlyList<SoundClass> Classes { get; }

	SoundClasses( TagEntry tag )
	{
		var o = tag.Cache.Game.Offsets.SoundClasses;
		Classes = tag.Data.Block( 0x0, o.ClassSize )
			.Select( e => new SoundClass( e.F32( o.MinimumDistance ), e.F32( o.MaximumDistance ), e.F32( o.GainMin ), e.F32( o.GainMax ),
				(e.U16( o.InternalFlags ) & MultilingualFlag) != 0,
				e.F32( o.DontPlayDistance ), e.F32( o.AttackDistance ), e.I16( 0x0 ), e.I16( 0x2 ), e.I32( o.PreemptionTime ) ) )
			.ToList();
	}

	public static SoundClasses ForCache( CacheFile cache )
	{
		var globals = cache.Globals?.Data ?? default;
		if ( globals.IsNull )
			return null;

		var o = cache.Game.Offsets.SoundClasses;
		var soundGlobals = globals.Element( o.GlobalsBlock, o.GlobalsSize, 0 );
		var tag = soundGlobals.IsNull ? null : soundGlobals.Reference( 0x0 );
		return tag is not null && tag.Class == new TagClass( "sncl" ) && tag.Address != 0 ? new SoundClasses( tag ) : null;
	}

	public SoundClass Get( int index ) => index >= 0 && index < Classes.Count ? Classes[index] : null;
}

// Per-game layout of ugh! blocks and elements; defaults are Halo 3's.
public sealed record SoundGestaltOffsets
{
	public int PlaybackSize { get; init; } = 0x44;
	public int PlaybackDontPlayDistance { get; init; } = 0x04;
	public int PlaybackAttackDistance { get; init; } = 0x08;
	public int PlaybackMinimumDistance { get; init; } = 0x0C;
	public int PlaybackMaximumDistance { get; init; } = 0x10;
	public int PlaybackSkipFraction { get; init; } = 0x14;
	public int PlaybackMaximumBendPerSecond { get; init; } = 0x18;
	public int PlaybackGainBase { get; init; } = 0x1C;
	public int PlaybackGainVariance { get; init; } = 0x20;
	public int PlaybackRandomPitchBounds { get; init; } = 0x24;
	public int PitchRangeParametersBlock { get; init; } = 0x34;
	public int PitchRangeParameterSize { get; init; } = 0x0E;
	public int PitchRangeParameterBendBounds { get; init; } = 0x02;
	public int PitchRangeParameterMaxGainBounds { get; init; } = 0x06;
	public int PitchRangesBlock { get; init; } = 0x40;
	public int PermutationsBlock { get; init; } = 0x4C;
	public int PermutationSize { get; init; } = 0x14;
	public int PermutationHash { get; init; } = 0x10;
}

// The map's sound gestalt (ugh!): every snd! only indexes into it. Each tag-bearing map has its own complete one.
public sealed class SoundGestalt
{
	readonly TagView _data;
	readonly SoundGestaltOffsets _offsets;
	readonly string[] _importNames;

	public TagEntry Tag { get; }

	public SoundGestalt( TagEntry tag )
	{
		Tag = tag;
		_data = tag.Data;
		_offsets = tag.Cache.Game.Offsets.SoundGestalt;
		_importNames = _data.Block( 0x28, 4 ).Select( e => e.StringId( 0 ) ?? "" ).ToArray();
	}

	public static SoundGestalt ForCache( CacheFile cache )
	{
		var tag = cache.TagsOf( "ugh!" ).FirstOrDefault( t => t.Address != 0 );
		return tag is null ? null : new SoundGestalt( tag );
	}

	public string ImportName( int index ) => index >= 0 && index < _importNames.Length ? _importNames[index] : "";

	// Codec: rate index (3 = 48000), encoding (0 mono, 1 stereo, 2 quad, 3 5.1), compression (7 = FMOD).
	public (int SampleRate, int Channels, int Compression) GetCodec( int index )
	{
		var codec = _data.Element( 0x4, 3, index );
		if ( codec.IsNull )
			return (48000, 1, 0);

		var rate = codec.U8( 0 ) switch { 0 => 22050, 1 => 44100, 2 => 32000, _ => 48000 };
		var channels = codec.U8( 1 ) switch { 0 => 1, 1 => 2, 2 => 4, 3 => 6, _ => 2 };
		return (rate, channels, codec.U8( 2 ));
	}

	public SoundPlayback GetPlayback( int index )
	{
		var o = _offsets;
		var p = _data.Element( 0x10, o.PlaybackSize, index );
		if ( p.IsNull )
			return SoundPlayback.None;

		return new SoundPlayback( p.U32( 0x0 ), p.F32( o.PlaybackDontPlayDistance ), p.F32( o.PlaybackAttackDistance ), p.F32( o.PlaybackMinimumDistance ), p.F32( o.PlaybackMaximumDistance ),
			p.F32( o.PlaybackSkipFraction ), p.F32( o.PlaybackGainBase ), p.F32( o.PlaybackGainVariance ), p.I16( o.PlaybackRandomPitchBounds ), p.I16( o.PlaybackRandomPitchBounds + 2 ), p.F32( o.PlaybackMaximumBendPerSecond ) );
	}

	public SoundScale GetScale( int index )
	{
		var s = _data.Element( 0x1C, 0x14, index );
		if ( s.IsNull )
			return SoundScale.None;

		return new SoundScale( s.F32( 0 ), s.F32( 4 ), s.I16( 8 ), s.I16( 0xA ), s.F32( 0xC ), s.F32( 0x10 ) );
	}

	public IReadOnlyList<SoundPitchRange> GetPitchRanges( int first, int count )
	{
		var o = _offsets;
		var ranges = new List<SoundPitchRange>();
		for ( var r = first; first >= 0 && r < first + count; r++ )
		{
			var range = _data.Element( o.PitchRangesBlock, 0xC, r );
			if ( range.IsNull )
				break;

			short natural = 0, bendMin = short.MinValue, bendMax = short.MaxValue, maxGainMin = short.MinValue, maxGainMax = short.MaxValue;
			var parameters = _data.Element( o.PitchRangeParametersBlock, o.PitchRangeParameterSize, range.I16( 2 ) );
			if ( !parameters.IsNull )
			{
				natural = parameters.I16( 0 );
				bendMin = parameters.I16( o.PitchRangeParameterBendBounds );
				bendMax = parameters.I16( o.PitchRangeParameterBendBounds + 2 );
				maxGainMin = parameters.I16( o.PitchRangeParameterMaxGainBounds );
				maxGainMax = parameters.I16( o.PitchRangeParameterMaxGainBounds + 2 );
			}

			// Low 16 bits: first permutation; bits 20-25: permutation count.
			var encoded = range.U32( 8 );
			var firstPermutation = (int)(encoded & 0xFFFF);
			var permutationCount = (int)(encoded >> 20) & 63;

			var permutations = new List<SoundPermutation>( permutationCount );
			for ( var p = firstPermutation; p < firstPermutation + permutationCount; p++ )
			{
				var permutation = _data.Element( o.PermutationsBlock, o.PermutationSize, p );
				if ( permutation.IsNull )
					break;

				permutations.Add( new SoundPermutation( ImportName( permutation.I16( 0 ) ), permutation.U32( o.PermutationHash ), permutation.I8( 0xE ), permutation.U16( 2 ) / 65535f ) );
			}

			ranges.Add( new SoundPitchRange( ImportName( range.I16( 0 ) ), natural, bendMin, bendMax, maxGainMin, maxGainMax, permutations ) );
		}

		return ranges;
	}
}

// Per-game layout of snd! fields and distance inheritance; defaults are Halo 3's.
public sealed record SoundTagOffsets
{
	public int PlaybackIndex { get; init; } = 0x0C;
	public int ScaleIndex { get; init; } = 0x0E;
	public int ResourceHandle { get; init; } = 0x18;
	public bool ZeroInheritsClassDistances { get; init; }
}

// A Gen3 sound tag (snd!): flags, class, then indices into the map's gestalt.
public sealed class SoundTag
{
	public static readonly TagClass Class = new( "snd!" );

	public TagEntry Tag { get; }
	public ushort Flags { get; }
	public int SoundClass { get; }
	public int SampleRate { get; }
	public int Channels { get; }
	public int Compression { get; }
	public SoundPlayback Playback { get; }
	public SoundScale Scale { get; }
	public IReadOnlyList<SoundPitchRange> PitchRanges { get; }

	public SoundTag( TagEntry tag, SoundGestalt gestalt )
	{
		Tag = tag;
		var data = tag.Data;
		var o = tag.Cache.Game.Offsets.SoundTag;
		Flags = data.U16( 0x0 );
		SoundClass = data.U8( 0x2 );
		(SampleRate, Channels, Compression) = gestalt.GetCodec( data.I16( 0x4 ) );
		Playback = gestalt.GetPlayback( data.I16( o.PlaybackIndex ) );
		Scale = gestalt.GetScale( data.I16( o.ScaleIndex ) );
		PitchRanges = gestalt.GetPitchRanges( data.I16( 0x6 ), data.U8( 0x3 ) );
	}

	// Bit 1 of snd! flags forces 3D spatialization even for the local player's first-person sounds.
	public bool AlwaysSpatialize => (Flags & 2) != 0;

	// Bit 11: a looping sound plays every pitch range whose bend bounds hold its pitch, blended, instead of switching between them (Assembly calls it "fake spatialization with distance").
	public bool BlendsPitchRanges => (Flags & 0x800) != 0;

	public IEnumerable<SoundPermutation> Permutations => PitchRanges.SelectMany( r => r.Permutations );

	// Resolves a sound's 4-point distance envelope from playback and sound class, using DistanceFlags bits 0..3 for Halo 3/ODST or zero-means-inherit for Reach.
	public static (float DontPlay, float Attack, float Minimum, float Maximum) ResolveDistances( SoundPlayback playback, SoundClass soundClass, bool zeroInherits )
	{
		float dontPlay, attack, minimum, maximum;
		if ( zeroInherits )
		{
			dontPlay = playback.DontPlayDistance > 0 ? playback.DontPlayDistance : soundClass?.DontPlayDistance ?? 0;
			attack = playback.AttackDistance > 0 ? playback.AttackDistance : soundClass?.AttackDistance ?? 0;
			minimum = playback.MinimumDistance > 0 ? playback.MinimumDistance : soundClass?.DistanceMin ?? 0;
			maximum = playback.MaximumDistance > 0 ? playback.MaximumDistance : soundClass?.DistanceMax ?? 0;
		}
		else
		{
			var flags = playback.DistanceFlags;
			dontPlay = (flags & 1) != 0 ? soundClass?.DontPlayDistance ?? 0 : playback.DontPlayDistance;
			attack = (flags & 2) != 0 ? soundClass?.AttackDistance ?? 0 : playback.AttackDistance;
			minimum = (flags & 4) != 0 ? soundClass?.DistanceMin ?? 0 : playback.MinimumDistance;
			maximum = (flags & 8) != 0 ? soundClass?.DistanceMax ?? 0 : playback.MaximumDistance;
			if ( maximum <= 0 ) maximum = soundClass?.DistanceMax ?? 0;
			if ( minimum <= 0 ) minimum = soundClass?.DistanceMin ?? 0;
		}
		return (MathF.Max( dontPlay, 0 ), MathF.Max( attack, 0 ), MathF.Max( minimum, 0.001f ), MathF.Max( maximum, 0 ));
	}

	// The sound's 4-point distance envelope, inheriting from the sound class by this game's rule.
	public (float DontPlay, float Attack, float Minimum, float Maximum) GetFullDistances( SoundClass soundClass ) =>
		ResolveDistances( Playback, soundClass, Tag.Cache.Game.Offsets.SoundTag.ZeroInheritsClassDistances );

	// The playback's distances where set, else the sound class's; the minimum is at least 0.001.
	public (float Minimum, float Maximum) GetDistances( SoundClass soundClass )
	{
		var (_, _, minimum, maximum) = GetFullDistances( soundClass );
		return (minimum, maximum);
	}

	// The gain (dB) the sound class and the sound's scale add at a scale, as Halo 2 does it (amplitude interpolation between the bounds).
	public float ClassGainAt( SoundClass soundClass, float scale )
	{
		var at0 = (soundClass?.GainMin ?? 0) + Scale.GainMin;
		var at1 = (soundClass?.GainMax ?? 0) + Scale.GainMax;
		var amplitude = Amplitude( at0 ) + (Amplitude( at1 ) - Amplitude( at0 )) * Math.Clamp( scale, 0, 1 );
		return amplitude > 0 ? Math.Clamp( 20 * MathF.Log10( amplitude ), -64, 0 ) : -64;
	}

	// The first pitch range whose maximum gain bounds hold the pitch, else the one whose bend bounds come nearest; -1 if none is usable.
	public int ChoosePitchRange( float pitch, Func<int, bool> usable = null )
	{
		for ( var r = 0; r < PitchRanges.Count; r++ )
		{
			if ( (usable is null || usable( r )) && PitchRanges[r].HasFullGainAt( pitch ) )
				return r;
		}

		var best = -1;
		for ( var r = 0; r < PitchRanges.Count; r++ )
		{
			if ( (usable is null || usable( r )) && (best < 0 || PitchRanges[r].DistanceTo( pitch ) < PitchRanges[best].DistanceTo( pitch )) )
				best = r;
		}

		return best;
	}

	static float Amplitude( float decibels ) => MathF.Pow( 10, Math.Clamp( decibels, -64, 0 ) / 20 );
}
