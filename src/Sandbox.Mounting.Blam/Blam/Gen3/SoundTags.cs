using System;
using System.Collections.Generic;
using System.Linq;

namespace Blam.Gen3;

// Seven distance-envelope fields (world units and sustain dB; dont_obstruct at +0x00 is unused by attenuation).
public readonly record struct SoundDistances( float DontPlay, float Attack, float Minimum, float SustainBegin, float SustainEnd, float Maximum, float SustainDecibels )
{
	public static readonly SoundDistances Zero = default;

	public bool HasSustain => SustainBegin > 0 || SustainEnd > 0;

	public SoundDistances Merge( SoundDistances over ) => new(
		over.DontPlay != 0 ? over.DontPlay : DontPlay,
		over.Attack != 0 ? over.Attack : Attack,
		over.Minimum != 0 ? over.Minimum : Minimum,
		over.SustainBegin != 0 ? over.SustainBegin : SustainBegin,
		over.SustainEnd != 0 ? over.SustainEnd : SustainEnd,
		over.Maximum != 0 ? over.Maximum : Maximum,
		over.SustainDecibels != 0 ? over.SustainDecibels : SustainDecibels );

	public SoundDistances Clamped() => new(
		MathF.Max( DontPlay, 0 ),
		MathF.Max( Attack, 0 ),
		MathF.Max( Minimum, 0.001f ),
		MathF.Max( SustainBegin, 0 ),
		MathF.Max( SustainEnd, 0 ),
		MathF.Max( Maximum, 0 ),
		MathF.Min( SustainDecibels, 0 ) );

	// Whether any field in this override changes the base distance envelope.
	public bool Overrides( SoundDistances baseDistances ) =>
		DontPlay > 0 || Attack > 0 || Minimum > 0 || SustainBegin > 0 || SustainEnd > 0 || Maximum > 0
		|| (SustainDecibels < 0 && baseDistances.HasSustain);

	// Reads Reach's 8-float distance struct (dont_obstruct at +0x00 skipped, dont_play..sustain_db at +0x04..+0x1C).
	public static SoundDistances Read( TagView view, int offset ) => new(
		view.F32( offset + 0x04 ),
		view.F32( offset + 0x08 ),
		view.F32( offset + 0x0C ),
		view.F32( offset + 0x10 ),
		view.F32( offset + 0x14 ),
		view.F32( offset + 0x18 ),
		view.F32( offset + 0x1C ) );

	// Evaluates Halo 3's 4-point distance attenuation curve (dont_play, attack, minimum, maximum).
	public float EvaluateHalo3( float distance )
	{
		if ( Maximum <= 0f )
			return 1f;
		if ( distance >= Maximum )
			return 0f;

		static float Rolloff( float min, float max, float d )
		{
			var span = max - min;
			var linear = MathF.Abs( span ) < 0.0001f ? (d < max ? 1f : 0f) : Math.Clamp( (max - d) / span, 0f, 1f );
			var clampedMin = MathF.Max( min, 0.0001f );
			var inverse = clampedMin / MathF.Max( clampedMin, MathF.Max( d, 0.0001f ) );
			return linear * inverse;
		}

		if ( distance < Attack )
			return Rolloff( Maximum - Attack, Maximum - DontPlay, Maximum - distance );
		return Rolloff( Minimum, Maximum, distance );
	}

	// Evaluates Reach's piecewise distance attenuation curve (linear * inverse between consecutive positive control points).
	public float EvaluateReach( float distance )
	{
		Span<(float Dist, float Amp)> points = stackalloc (float, float)[6];
		var count = FillControlPoints( points );
		if ( count == 0 )
			return 1f;

		for ( var i = 0; i < count; i++ )
		{
			if ( points[i].Dist > distance )
			{
				if ( i == 0 )
					return points[0].Amp;

				var (d0, v0) = points[i - 1];
				var (d1, v1) = points[i];
				var span = d1 - d0;
				if ( MathF.Abs( span ) < 0.0001f )
					return v1;

				var weight = (d1 - distance) * d0 / (span * distance);
				return v1 + (v0 - v1) * weight;
			}
		}

		return points[count - 1].Amp;
	}

	// Samples Reach's piecewise attenuation curve into normalized (time, amplitude) linear keyframes over [0, 1].
	public List<(float Time, float Value)> ReachFalloffFrames()
	{
		if ( Maximum <= 0 )
			return [(0, 1), (1, 0)];

		Span<(float Dist, float Amp)> raw = stackalloc (float, float)[6];
		var rawCount = FillControlPoints( raw );
		if ( rawCount == 0 )
			return [(0, 1), (1, 0)];

		// Normalize by Maximum and drop any point earlier than the previous one.
		Span<(float T, float Amp)> points = stackalloc (float, float)[6];
		var count = 0;
		var prevT = -1f;
		for ( var i = 0; i < rawCount; i++ )
		{
			var t = Math.Clamp( raw[i].Dist / Maximum, 0f, 1f );
			if ( t < prevT )
				continue;
			points[count++] = (t, raw[i].Amp);
			prevT = t;
		}

		var frames = new List<(float Time, float Value)>( 48 ) { (0, points[0].Amp) };
		if ( points[0].T > 0 && points[0].T < 1 )
			frames.Add( (points[0].T, points[0].Amp) );

		for ( var i = 0; i < count - 1; i++ )
		{
			var (t0, v0) = points[i];
			var (t1, v1) = points[i + 1];
			var span = t1 - t0;
			var sameAmp = MathF.Abs( v1 - v0 ) < 1e-6f;
			if ( span < 0.0001f )
			{
				if ( sameAmp )
					continue;

				if ( t1 >= 1f )
				{
					if ( frames[^1].Time < 0.999f )
						frames.Add( (0.999f, v0) );
					if ( frames[^1].Time >= 1f )
						frames[^1] = (1f, v1);
					else
						frames.Add( (1f, v1) );
				}
				else
				{
					frames.Add( (MathF.Min( t0 + 0.001f, 0.999f ), v1) );
				}
				continue;
			}

			if ( sameAmp )
			{
				frames.Add( (t1, v1) );
				continue;
			}

			var steps = v1 > v0 ? 8 : 16;
			for ( var s = 1; s <= steps; s++ )
			{
				var t = t0 + span * s / steps;
				var weight = t > 0 ? (t1 - t) * t0 / (span * t) : 1f;
				frames.Add( (t, Math.Clamp( v1 + (v0 - v1) * weight, 0f, 1f )) );
			}
		}

		if ( frames[^1].Time < 1f )
			frames.Add( (1f, 0f) );
		else if ( frames[^1].Value != 0f )
			frames[^1] = (1f, 0f);

		return frames;
	}

	int FillControlPoints( Span<(float Dist, float Amp)> points )
	{
		var sustainAmp = MathF.Pow( 10f, MathF.Min( SustainDecibels, 0f ) / 20f );
		var n = 0;
		if ( DontPlay > 0 ) points[n++] = (DontPlay, 0f);
		if ( Attack > 0 ) points[n++] = (Attack, 1f);
		if ( Minimum > 0 ) points[n++] = (Minimum, 1f);
		if ( SustainBegin > 0 ) points[n++] = (SustainBegin, sustainAmp);
		if ( SustainEnd > 0 ) points[n++] = (SustainEnd, sustainAmp);
		if ( Maximum > 0 ) points[n++] = (Maximum, 0f);
		return n;
	}
}

// One variation of a sound: its FMOD subsound hash names the bank sample (see SoundBanks).
public sealed record SoundPermutation( string Name, uint Hash, float GainDecibels, float SkipFraction );

// A sound's variations for a range of pitches (cents), recorded at NaturalPitch.
public sealed record SoundPitchRange( string Name, short NaturalPitch, short BendMin, short BendMax, short MaxGainMin, short MaxGainMax, IReadOnlyList<SoundPermutation> Permutations, SoundDistances Distances = default )
{
	public bool HasFullGainAt( float pitch ) => pitch >= MaxGainMin && pitch <= MaxGainMax;

	public float RateAt( float pitch ) => MathF.Pow( 2, (pitch - NaturalPitch) / 1200f );

	public float DistanceTo( float pitch ) => pitch < BendMin ? BendMin - pitch : pitch > BendMax ? pitch - BendMax : 0;
}

// Playback parameters (ugh! playbacks, 0x44): distance override flags (bits 0-3 = use class dont_play/attack/min/max), distances in world units, gains in dB, random pitch in cents, and how fast a looping sound's range choice follows its scale (+0x18, scale per second).
public sealed record SoundPlayback( uint DistanceFlags, float DontPlayDistance, float AttackDistance, float MinimumDistance, float MaximumDistance, float SkipFraction,
	float GainBase, float GainVariance, short RandomPitchMin, short RandomPitchMax, float MaximumBendPerSecond = 0,
	float SustainBeginDistance = 0, float SustainEndDistance = 0, float SustainDecibels = 0 )
{
	public static readonly SoundPlayback None = new( 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 );

	internal SoundCone ConeValue { get; init; } = SoundCone.None;

	// Directional cone parameters read from the gestalt playback entry.
	internal SoundCone Cone() => ConeValue;

	public SoundDistances FullDistances() => new( DontPlayDistance, AttackDistance, MinimumDistance, SustainBeginDistance, SustainEndDistance, MaximumDistance, SustainDecibels );
}

// Scale modifiers at scale 0 and 1 (ugh! scales, 0x14), as in Halo 2.
public sealed record SoundScale( float GainMin, float GainMax, short PitchMin, short PitchMax, float SkipMin, float SkipMax )
{
	public static readonly SoundScale None = new( 0, 0, 0, 0, 1, 1 );

	public float PitchAt( float scale ) => PitchMin + (PitchMax - PitchMin) * scale;
}

// A sound class (sncl entry, 0x98): copy limits, default 4-point distances (dont_play, attack, min, max), gain bounds; multilingual classes are dialog.
public sealed record SoundClass( float DistanceMin, float DistanceMax, float GainMin, float GainMax, bool Multilingual,
	float DontPlayDistance = 0, float AttackDistance = 0, int MaxPerTag = 0, int MaxPerObject = 0, int PreemptionMs = 0 )
{
	internal float SustainBeginDistanceValue { get; init; }
	internal float SustainEndDistanceValue { get; init; }
	internal float SustainDecibelsValue { get; init; }

	// The class's full 7-field distance envelope, including Reach's sustain plateau.
	public SoundDistances FullDistances() => new( DontPlayDistance, AttackDistance, DistanceMin, SustainBeginDistanceValue, SustainEndDistanceValue, DistanceMax, SustainDecibelsValue );
}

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
	public int SustainBeginDistance { get; init; } = -1;
	public int SustainEndDistance { get; init; } = -1;
	public int MaximumDistance { get; init; } = 0x40;
	public int SustainDecibels { get; init; } = -1;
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
				e.F32( o.DontPlayDistance ), e.F32( o.AttackDistance ), e.I16( 0x0 ), e.I16( 0x2 ), e.I32( o.PreemptionTime ) )
			{
				SustainBeginDistanceValue = o.SustainBeginDistance >= 0 ? e.F32( o.SustainBeginDistance ) : 0,
				SustainEndDistanceValue = o.SustainEndDistance >= 0 ? e.F32( o.SustainEndDistance ) : 0,
				SustainDecibelsValue = o.SustainDecibels >= 0 ? e.F32( o.SustainDecibels ) : 0,
			} )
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
	public int PlaybackSustainBeginDistance { get; init; } = -1;
	public int PlaybackSustainEndDistance { get; init; } = -1;
	public int PlaybackMaximumDistance { get; init; } = 0x10;
	public int PlaybackSustainDecibels { get; init; } = -1;
	public int PlaybackSkipFraction { get; init; } = 0x14;
	public int PlaybackMaximumBendPerSecond { get; init; } = 0x18;
	public int PlaybackGainBase { get; init; } = 0x1C;
	public int PlaybackGainVariance { get; init; } = 0x20;
	public int PlaybackRandomPitchBounds { get; init; } = 0x24;
	internal int PlaybackInnerConeAngle { get; init; } = 0x28;
	internal int PlaybackOuterConeAngle { get; init; } = 0x2C;
	internal int PlaybackOuterConeGain { get; init; } = 0x30;
	public int PitchRangeDistancesBlock { get; init; } = -1;
	public int PitchRangeDistanceSize { get; init; } = 0x20;
	public int PitchRangeParametersBlock { get; init; } = 0x34;
	public int PitchRangeParameterSize { get; init; } = 0x0E;
	public int PitchRangeParameterDistanceIndex { get; init; } = -1;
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
			p.F32( o.PlaybackSkipFraction ), p.F32( o.PlaybackGainBase ), p.F32( o.PlaybackGainVariance ), p.I16( o.PlaybackRandomPitchBounds ), p.I16( o.PlaybackRandomPitchBounds + 2 ), p.F32( o.PlaybackMaximumBendPerSecond ),
			o.PlaybackSustainBeginDistance >= 0 ? p.F32( o.PlaybackSustainBeginDistance ) : 0,
			o.PlaybackSustainEndDistance >= 0 ? p.F32( o.PlaybackSustainEndDistance ) : 0,
			o.PlaybackSustainDecibels >= 0 ? p.F32( o.PlaybackSustainDecibels ) : 0 )
		{
			ConeValue = new SoundCone( p.F32( o.PlaybackInnerConeAngle ), p.F32( o.PlaybackOuterConeAngle ), p.F32( o.PlaybackOuterConeGain ) ),
		};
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
			var distances = SoundDistances.Zero;
			var parameters = _data.Element( o.PitchRangeParametersBlock, o.PitchRangeParameterSize, range.I16( 2 ) );
			if ( !parameters.IsNull )
			{
				natural = parameters.I16( 0 );
				bendMin = parameters.I16( o.PitchRangeParameterBendBounds );
				bendMax = parameters.I16( o.PitchRangeParameterBendBounds + 2 );
				maxGainMin = parameters.I16( o.PitchRangeParameterMaxGainBounds );
				maxGainMax = parameters.I16( o.PitchRangeParameterMaxGainBounds + 2 );
				if ( o.PitchRangeDistancesBlock >= 0 && o.PitchRangeParameterDistanceIndex >= 0 )
				{
					var prd = _data.Element( o.PitchRangeDistancesBlock, o.PitchRangeDistanceSize, parameters.I16( o.PitchRangeParameterDistanceIndex ) );
					if ( !prd.IsNull )
						distances = SoundDistances.Read( prd, 0 );
				}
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

			ranges.Add( new SoundPitchRange( ImportName( range.I16( 0 ) ), natural, bendMin, bendMax, maxGainMin, maxGainMax, permutations, distances ) );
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

	// Resolves a sound's full 7-field distance envelope from class, playback and optional pitch-range override.
	public static SoundDistances ResolveRangeDistances( SoundPlayback playback, SoundClass soundClass, bool zeroInherits, SoundDistances pitchRange = default )
	{
		if ( zeroInherits )
		{
			var baseDistances = soundClass?.FullDistances() ?? SoundDistances.Zero;
			return baseDistances.Merge( playback.FullDistances() ).Merge( pitchRange ).Clamped();
		}

		var flags = playback.DistanceFlags;
		var dontPlay = (flags & 1) != 0 ? soundClass?.DontPlayDistance ?? 0 : playback.DontPlayDistance;
		var attack = (flags & 2) != 0 ? soundClass?.AttackDistance ?? 0 : playback.AttackDistance;
		var minimum = (flags & 4) != 0 ? soundClass?.DistanceMin ?? 0 : playback.MinimumDistance;
		var maximum = (flags & 8) != 0 ? soundClass?.DistanceMax ?? 0 : playback.MaximumDistance;
		if ( maximum <= 0 ) maximum = soundClass?.DistanceMax ?? 0;
		if ( minimum <= 0 ) minimum = soundClass?.DistanceMin ?? 0;
		return new SoundDistances( dontPlay, attack, minimum, 0, 0, maximum, 0 ).Clamped();
	}

	// Resolves a sound's 4-point distance envelope from playback and sound class, using DistanceFlags bits 0..3 for Halo 3/ODST or zero-means-inherit for Reach.
	public static (float DontPlay, float Attack, float Minimum, float Maximum) ResolveDistances( SoundPlayback playback, SoundClass soundClass, bool zeroInherits )
	{
		var d = ResolveRangeDistances( playback, soundClass, zeroInherits );
		return (d.DontPlay, d.Attack, d.Minimum, d.Maximum);
	}

	// The distance envelope for one pitch range, merging class, playback and pitch-range overrides by this game's rule.
	public SoundDistances GetRangeDistances( SoundClass soundClass, int rangeIndex )
	{
		var prd = rangeIndex >= 0 && rangeIndex < PitchRanges.Count ? PitchRanges[rangeIndex].Distances : SoundDistances.Zero;
		return ResolveRangeDistances( Playback, soundClass, Tag.Cache.Game.Offsets.SoundTag.ZeroInheritsClassDistances, prd );
	}

	// The sound's 4-point distance envelope, inheriting from the sound class by this game's rule.
	public (float DontPlay, float Attack, float Minimum, float Maximum) GetFullDistances( SoundClass soundClass )
	{
		var d = GetRangeDistances( soundClass, 0 );
		return (d.DontPlay, d.Attack, d.Minimum, d.Maximum);
	}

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
