using Blam.Audio;
using Blam.Halo3.Tags;
using Xunit;

namespace Blam.Tests.Tier1;

// The looping sound engine's choice of recordings, gains and rates over time, against the per-vehicle traces in docs/halo3/vehicles/audio.md section 6 and docs/halo2/vehicles/audio.md section 6.
public sealed class LoopingSoundTests
{
	const float Tick = 1 / 30f;

	static float Decibels( float amplitude ) => 20 * MathF.Log10( amplitude );

	// Halo 3 riverworld new_warthog_left: blend, bend 0.714/s, pitch 0..1400 cents, class -15 dB; ranges in gestalt order hi, idle, low, med.
	static LoopSoundPart WarthogLoop( float classGainMin = -15, float classGainMax = -15, float bend = 0.714f ) => new(
		[
			new LoopPitchRange( 1200, 868, 1400, 1068, 1400, true ),
			new LoopPitchRange( 165, 0, 265, 0, 65, true ),
			new LoopPitchRange( 386, 65, 802, 265, 602, true ),
			new LoopPitchRange( 968, 602, 1068, 802, 868, true ),
		],
		Blend: true, MaximumBendPerSecond: bend, PitchMin: 0, PitchMax: 1400, GainMin: 0, GainMax: 0, ClassGainMin: classGainMin, ClassGainMax: classGainMax,
		RandomPitchMin: 0, RandomPitchMax: 0, SoundClass: 23, Seconds: 0 );

	// Halo 3 ghost_left: switch, bend 0.5/s, pitch 0..2400 cents; ranges hi then lo, both recorded at 999.
	static LoopSoundPart GhostLoop() => new(
		[
			new LoopPitchRange( 999, 400, 1200, 400, 1200, true ),
			new LoopPitchRange( 999, 0, 400, 0, 400, true ),
		],
		Blend: false, MaximumBendPerSecond: 0.5f, PitchMin: 0, PitchMax: 2400, GainMin: 0, GainMax: 0, ClassGainMin: -15, ClassGainMax: -15,
		RandomPitchMin: 0, RandomPitchMax: 0, SoundClass: 23, Seconds: 0 );

	static LoopSoundPart OneShot( float seconds ) => new( [new LoopPitchRange( 0, short.MinValue, short.MaxValue, short.MinValue, short.MaxValue, true )],
		false, 0, 0, 0, 0, 0, 0, 0, 0, 0, 23, seconds );

	static LoopingSoundPlayback Play( LoopTrackDefinition track ) => new( new LoopingSoundDefinition( [track], [] ), () => 0 );

	static LoopTrackDefinition Track( LoopSoundPart loop, float gain = 0 ) => new( gain, 0, 0, false, false, null, loop, null );

	static void Run( LoopingSoundPlayback playback, float seconds, bool active, float scale )
	{
		for ( var t = 0f; t < seconds - 1e-4f; t += Tick )
			playback.Update( Tick, active, scale );
	}

	static LoopVoice Voice( LoopingSoundPlayback playback, int range ) => playback.Voices.SingleOrDefault( v => v.Range == range );

	[Fact]
	public void WarthogAtHalfScaleBlendsLowAndMed()
	{
		var playback = Play( Track( WarthogLoop() ) );
		Run( playback, 2, true, 0.5f );

		Assert.Equal( [2, 3], playback.Voices.Select( v => v.Range ).Order() );
		var classGain = LoopSoundPart.Amplitude( -15 );
		var low = Voice( playback, 2 );
		var med = Voice( playback, 3 );
		Assert.Equal( -2.9f, Decibels( low.Amplitude / classGain ), 1 );
		Assert.Equal( -3.1f, Decibels( med.Amplitude / classGain ), 1 );
		Assert.Equal( 1.20f, low.Rate, 2 );
		Assert.Equal( 0.86f, med.Rate, 2 );
	}

	[Fact]
	public void BlendGainIsEqualPowerFromTheBendEdge()
	{
		var low = WarthogLoop().Ranges[2];
		Assert.Equal( 1, low.BlendAmplitude( 400 ) );
		Assert.Equal( LoopSoundPart.Amplitude( -64 ), low.BlendAmplitude( 802 ), 5 );
		Assert.Equal( LoopSoundPart.Amplitude( -64 ), low.BlendAmplitude( 65 ), 5 );
		var silent = LoopSoundPart.Amplitude( -64 );
		Assert.Equal( silent + (1 - silent) * MathF.Sqrt( 0.25f ), low.BlendAmplitude( 752 ), 5 );
	}

	// Pitch follows the scale at once; the recordings follow the bent scale at 0.714 per second.
	[Fact]
	public void WarthogFloorItRaisesPitchAtOnceAndRecordingsLater()
	{
		var playback = Play( Track( WarthogLoop() ) );
		Run( playback, 0.5f, true, 0 );
		Assert.Equal( [1], playback.Voices.Select( v => v.Range ) );
		Assert.Equal( MathF.Pow( 2, -165 / 1200f ), Voice( playback, 1 ).Rate, 3 );

		Run( playback, 0.1f, true, 1 );
		Assert.Equal( 0.0714f, playback.BentScale( 0 ), 2 );
		Assert.Equal( [1, 2], playback.Voices.Select( v => v.Range ).Order() );
		Assert.Equal( MathF.Pow( 2, (1400 - 165) / 1200f ), Voice( playback, 1 ).Rate, 3 );

		Run( playback, 0.6f, true, 1 );
		Assert.Equal( 0.5f, playback.BentScale( 0 ), 2 );
		Assert.Equal( [2, 3], playback.Voices.Select( v => v.Range ).Order() );

		Run( playback, 0.8f, true, 1 );
		Assert.Equal( 1, playback.BentScale( 0 ) );
		Assert.Equal( [0], playback.Voices.Select( v => v.Range ) );
		Assert.Equal( MathF.Pow( 2, 200 / 1200f ), Voice( playback, 0 ).Rate, 3 );
	}

	// The shift dip halves the scale for a moment: pitch drops 700 cents at once, the recordings hardly move.
	[Fact]
	public void ShiftDipMovesPitchNotRecordings()
	{
		var playback = Play( Track( WarthogLoop() ) );
		Run( playback, 3, true, 1 );
		Run( playback, 0.2f, true, 0.5f );
		Assert.Equal( 0.857f, playback.BentScale( 0 ), 2 );
		var hi = Voice( playback, 0 );
		Assert.NotNull( hi );
		Assert.Equal( MathF.Pow( 2, (700 - 1200) / 1200f ), hi.Rate, 3 );
	}

	[Fact]
	public void GhostSwitchesRangesWithACrossfade()
	{
		var playback = Play( Track( GhostLoop() ) );
		Run( playback, 0.5f, true, 0 );
		Assert.Equal( [1], playback.Voices.Select( v => v.Range ) );

		// lo holds while the bent pitch stays inside its 0..400 cents, a third of a second at 0.5 per second.
		Run( playback, 0.3f, true, 1 );
		Assert.Equal( [1], playback.Voices.Select( v => v.Range ) );
		Assert.Equal( 2.247f, Voice( playback, 1 ).Rate, 2 );

		Run( playback, 0.1f, true, 1 );
		Assert.Equal( [0, 1], playback.Voices.Select( v => v.Range ).Order() );

		Run( playback, 0.3f, true, 1 );
		var classGain = LoopSoundPart.Amplitude( -15 );
		var rising = Voice( playback, 0 ).Amplitude / classGain;
		var falling = Voice( playback, 1 ).Amplitude / classGain;
		Assert.InRange( rising, 0.3f, 0.6f );
		Assert.Equal( 1, rising + falling, 2 );

		Run( playback, 0.6f, true, 1 );
		Assert.Equal( [0], playback.Voices.Select( v => v.Range ) );
		Assert.Equal( classGain, Voice( playback, 0 ).Amplitude, 4 );

		// Past 1200 cents no range has full gain; hi, the nearest by bend bounds, keeps playing.
		Run( playback, 2, true, 1 );
		Assert.Equal( [0], playback.Voices.Select( v => v.Range ) );
	}

	// A start sound without a fade in plays first; the loop waits for it, and stopping plays the end sound and fades the loop out.
	[Fact]
	public void StartWaitsThenStopFadesOut()
	{
		var track = new LoopTrackDefinition( -6, 0, 1, false, true, OneShot( 0.5f ), WarthogLoop(), OneShot( 1 ) );
		var playback = Play( track );
		playback.Update( Tick, true, 0 );
		Assert.Equal( LoopCueKind.Start, Assert.Single( playback.Cues ).Kind );
		Assert.Empty( playback.Voices );

		Run( playback, 0.4f, true, 0 );
		Assert.Empty( playback.Voices );
		Run( playback, 0.1f, true, 0 );
		Assert.Single( playback.Voices );
		Assert.Equal( LoopSoundPart.Amplitude( -21 ), playback.Voices[0].Amplitude, 4 );

		playback.Update( Tick, false, 0 );
		Assert.Equal( LoopCueKind.End, Assert.Single( playback.Cues ).Kind );
		Run( playback, 0.5f, false, 0 );
		Assert.Equal( 0.5f, playback.Voices[0].Amplitude / LoopSoundPart.Amplitude( -21 ), 1 );
		Run( playback, 0.6f, false, 0 );
		Assert.Empty( playback.Voices );
		Assert.True( playback.Finished );
	}

	[Fact]
	public void FadeInRunsWhileTheStartSoundPlays()
	{
		var track = new LoopTrackDefinition( 0, 1, 1, true, true, OneShot( 2.38f ), WarthogLoop(), null );
		var playback = Play( track );
		Run( playback, 0.5f, true, 0 );
		var voice = Assert.Single( playback.Voices );
		Assert.Equal( 0.5f, voice.Amplitude / LoopSoundPart.Amplitude( -15 ), 1 );
		Run( playback, 0.6f, true, 0 );
		Assert.Equal( 1, voice.Amplitude / LoopSoundPart.Amplitude( -15 ), 3 );
	}

	// Halo 2's Warthog class gain goes from -7 dB at idle to -11 dB at full scale, by amplitude.
	[Fact]
	public void ClassGainInterpolatesByAmplitude()
	{
		var loop = WarthogLoop( -7, -11 );
		Assert.Equal( -7, loop.GainAt( 0 ), 3 );
		Assert.Equal( -11, loop.GainAt( 1 ), 3 );
		var mid = (LoopSoundPart.Amplitude( -7 ) + LoopSoundPart.Amplitude( -11 )) / 2;
		Assert.Equal( Decibels( mid ), loop.GainAt( 0.5f ), 3 );
	}

	[Fact]
	public void BendOfZeroSnapsToTheScale()
	{
		var playback = Play( Track( WarthogLoop( bend: 0 ) ) );
		Run( playback, 0.1f, true, 0 );
		playback.Update( Tick, true, 1 );
		Assert.Equal( 1, playback.BentScale( 0 ) );
		Assert.Equal( [0], playback.Voices.Select( v => v.Range ) );
	}

	// Halo 3 warthog sound_engine_power: curve(engine_power), always active, turned off with driver_seat_occupied; Ghost destroyed_audio: invert(alive).
	[Fact]
	public void VehicleFunctionsDecideActive()
	{
		var functions = new ObjectFunctionSet( [
			new ObjectFunctionSet.Function( 0x4, "engine_power", "sound_engine_power", "driver_seat_occupied", 0, Halo3Function.Empty, "" ),
			new ObjectFunctionSet.Function( 0x1, "alive", "destroyed_audio", "", 0, Halo3Function.Empty, "" ),
		] );
		var inputs = new Dictionary<string, float> { ["driver_seat_occupied"] = 0, ["engine_power"] = 0, ["alive"] = 1 };
		float? Input( string name ) => inputs.TryGetValue( name, out var v ) ? v : null;

		Assert.False( functions.Evaluate( "sound_engine_power", Input ).Active );
		inputs["driver_seat_occupied"] = 1;
		Assert.Equal( (0f, true), functions.Evaluate( "sound_engine_power", Input ) );
		inputs["engine_power"] = 0.6f;
		Assert.Equal( (0.6f, true), functions.Evaluate( "sound_engine_power", Input ) );
		Assert.Equal( (0f, false), functions.Evaluate( "destroyed_audio", Input ) );
		inputs["alive"] = 0;
		Assert.Equal( (1f, true), functions.Evaluate( "destroyed_audio", Input ) );
	}
}
