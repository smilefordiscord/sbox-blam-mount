using System.Buffers.Binary;
using System.Text;
using Blam.Audio;
using Blam.Audio.Celt;
using Blam.Tests.Support;
using Xunit;
using Blam.Halo2;
using Blam.Halo2.Tags;
using PackageEncoder = Concentus.Structs.OpusEncoder;
using PackageApplication = Concentus.Enums.OpusApplication;
using PackageMode = Concentus.Enums.OpusMode;
using PackageBandwidth = Concentus.Enums.OpusBandwidth;

namespace Blam.Tests.Tier1;

// The audio decoders on synthetic data: round trips through an encoder written here (IMA ADPCM) or the Concentus package (Halo 2's Opus chunk framing; the mount decodes Opus with s&box's libopus), FSB5 banks built in memory, and pinned hashes where no encoder exists (CELT 0.11).
public sealed class AudioTests
{
	static short[] Sine( int frames, int channels, int rate, float frequency, float amplitude = 12000 )
	{
		var pcm = new short[frames * channels];
		for ( var i = 0; i < frames; i++ )
		{
			for ( var c = 0; c < channels; c++ )
				pcm[i * channels + c] = (short)(amplitude * MathF.Sin( 2 * MathF.PI * frequency * (c + 1) * i / rate ));
		}
		return pcm;
	}

	static double SignalToNoise( short[] reference, short[] decoded, int offset = 0 )
	{
		double signal = 0, noise = 0;
		for ( var i = 0; i + offset < decoded.Length && i < reference.Length; i++ )
		{
			signal += (double)reference[i] * reference[i];
			var error = reference[i] - decoded[i + offset];
			noise += (double)error * error;
		}
		return 10 * Math.Log10( signal / Math.Max( noise, 1 ) );
	}

	// IMA ADPCM in Xbox blocks: per channel a 4 byte header (predictor, step index), then 8 groups of 4 bytes per channel, low nibble first.
	static byte[] EncodeXboxAdpcm( short[] pcm, int channels )
	{
		int[] indexTable = [-1, -1, -1, -1, 2, 4, 6, 8, -1, -1, -1, -1, 2, 4, 6, 8];
		int[] stepTable = [7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31, 34, 37, 41, 45, 50, 55, 60, 66, 73, 80, 88, 97, 107, 118, 130, 143, 157, 173, 190, 209, 230, 253, 279, 307, 337, 371, 408, 449, 494, 544, 598, 658, 724, 796, 876, 963, 1060, 1166, 1282, 1411, 1552, 1707, 1878, 2066, 2272, 2499, 2749, 3024, 3327, 3660, 4026, 4428, 4871, 5358, 5894, 6484, 7132, 7845, 8630, 9493, 10442, 11487, 12635, 13899, 15289, 16818, 18500, 20350, 22385, 24623, 27086, 29794, 32767];
		var frames = pcm.Length / channels;
		var blocks = (frames + 63) / 64;
		var output = new byte[blocks * 36 * channels];
		var predictor = new int[channels];
		var index = new int[channels];
		for ( var block = 0; block < blocks; block++ )
		{
			var b = output.AsSpan( block * 36 * channels, 36 * channels );
			for ( var c = 0; c < channels; c++ )
			{
				BinaryPrimitives.WriteInt16LittleEndian( b[(c * 4)..], (short)predictor[c] );
				b[c * 4 + 2] = (byte)index[c];
			}
			for ( var group = 0; group < 8; group++ )
			{
				for ( var c = 0; c < channels; c++ )
				{
					var groupData = b.Slice( 4 * channels + (group * channels + c) * 4, 4 );
					for ( var i = 0; i < 8; i++ )
					{
						var frame = block * 64 + group * 8 + i;
						var target = frame < frames ? pcm[frame * channels + c] : 0;
						var step = stepTable[index[c]];
						var delta = target - predictor[c];
						var nibble = 0;
						if ( delta < 0 )
						{
							nibble = 8;
							delta = -delta;
						}
						var diff = step >> 3;
						if ( delta >= step ) { nibble |= 4; delta -= step; diff += step; }
						if ( delta >= step >> 1 ) { nibble |= 2; delta -= step >> 1; diff += step >> 1; }
						if ( delta >= step >> 2 ) { nibble |= 1; diff += step >> 2; }
						predictor[c] = Math.Clamp( predictor[c] + ((nibble & 8) != 0 ? -diff : diff), -32768, 32767 );
						index[c] = Math.Clamp( index[c] + indexTable[nibble], 0, 88 );
						groupData[i >> 1] |= (byte)(nibble << ((i & 1) * 4));
					}
				}
			}
		}
		return output;
	}

	[Theory]
	[InlineData( 1 )]
	[InlineData( 2 )]
	public void XboxAdpcmRoundTripsASine( int channels )
	{
		var pcm = Sine( 2000, channels, 22050, 440 );
		var encoded = EncodeXboxAdpcm( pcm, channels );
		var decoded = XboxAdpcm.Decode( encoded, channels, 2000 );
		Assert.Equal( pcm.Length, decoded.Length );
		Assert.True( SignalToNoise( pcm, decoded ) > 25, $"SNR {SignalToNoise( pcm, decoded ):0.0} dB" );
	}

	[Fact]
	public void XboxAdpcmStopsAtWholeBlocksAndTheSampleCount()
	{
		Assert.Equal( 128, XboxAdpcm.SampleCount( 36 * 2 * 2 + 10, 2 ) );
		var data = new byte[36 * 3];
		Assert.Equal( 192, XboxAdpcm.Decode( data, 1, 1000 ).Length );
		Assert.Equal( 100, XboxAdpcm.Decode( data, 1, 100 ).Length );
	}

	[Fact]
	public void XboxAdpcmStartsEachBlockFromItsHeader()
	{
		// Nibble 0 at step index 0 adds 7 >> 3 = 0, so the header predictor holds.
		var data = new byte[36 * 2];
		BinaryPrimitives.WriteInt16LittleEndian( data, 1234 );
		BinaryPrimitives.WriteInt16LittleEndian( data.AsSpan( 36 ), -500 );
		var decoded = XboxAdpcm.Decode( data, 1, 128 );
		Assert.All( decoded[..64], s => Assert.Equal( 1234, s ) );
		Assert.All( decoded[64..], s => Assert.Equal( -500, s ) );
	}

	[Fact]
	public void XboxAdpcmDecodesPseudoRandomDataAsPinned()
	{
		var data = Pseudo.Bytes( 1, 36 * 2 * 40 );
		Assert.Equal( 5221578125537488771UL, StableHasher.HashShorts( XboxAdpcm.Decode( data, 2, 40 * 64 ) ) );
	}

	// Halo 2's Opus chunks (packets after 16 bit lengths, the last length negated, zero padding to 0x80) through SoundSamples: one stream across chunks, the same samples as the packets decoded in a row.
	[Theory]
	[InlineData( 1 )]
	[InlineData( 2 )]
	public void HaloTwoOpusChunksDecodeAsOneStream( int channels )
	{
		const int frame = 240;
#pragma warning disable CS0618
		var encoder = new PackageEncoder( 48000, channels, PackageApplication.OPUS_APPLICATION_AUDIO );
#pragma warning restore CS0618
		encoder.ForceMode = PackageMode.MODE_CELT_ONLY;
		encoder.Bitrate = 64000;
		encoder.Bandwidth = PackageBandwidth.OPUS_BANDWIDTH_FULLBAND;
		var pcm = Sine( frame * 60, channels, 48000, 1000 );
		var packets = new List<byte[]>();
		var buffer = new byte[1500];
		for ( var f = 0; f < 60; f++ )
		{
			var length = encoder.Encode( pcm.AsSpan( f * frame * channels, frame * channels ), frame, buffer, buffer.Length );
			Assert.Equal( 29 << 3 | (channels - 1) << 2, buffer[0] );
			packets.Add( buffer[..length] );
		}

		var directory = Directory.CreateTempSubdirectory( "blam-opus-" );
		try
		{
			var file = new List<byte>();
			var chunks = new List<SoundChunk>();
			foreach ( var range in new[] { 0..25, 25..60 } )
			{
				var chunk = packets.Take( range ).ToList();
				var offset = file.Count;
				for ( var i = 0; i < chunk.Count; i++ )
				{
					var length = (short)(i == chunk.Count - 1 ? -chunk[i].Length : chunk[i].Length);
					file.AddRange( BitConverter.GetBytes( length ) );
					file.AddRange( chunk[i] );
				}
				var size = file.Count - offset;
				while ( file.Count % 0x80 != 0 )
					file.Add( 0 );
				chunks.Add( new SoundChunk( offset, size, chunk.Count * frame * channels * 2 ) );
			}
			File.WriteAllBytes( Path.Combine( directory.FullName, "sounds_neutral.dat" ), file.ToArray() );

			using var samples = new SoundSamples( directory.FullName, PackageOpusStream.Open );
			Assert.True( samples.CanDecode( SoundCompression.Opus, channels ) );
			var decoded = samples.Decode( "neutral", SoundCompression.Opus, channels, chunks );

			using var reference = PackageOpusStream.Open( channels );
			var expected = new short[pcm.Length];
			for ( var f = 0; f < packets.Count; f++ )
				Assert.Equal( frame, reference.Decode( packets[f], expected.AsSpan( f * frame * channels, frame * channels ) ) );
			Assert.Equal( expected, decoded );
		}
		finally
		{
			directory.Delete( true );
		}

		using var silent = new SoundSamples( directory.FullName, null );
		Assert.False( silent.CanDecode( SoundCompression.Opus, channels ) );
	}

	[Theory]
	[InlineData( 1, 12218418038637925822UL )]
	[InlineData( 2, 16861331149981516176UL )]
	public void CeltDecodesPseudoRandomFramesAsPinned( int channels, ulong expected )
	{
		var decoder = new CeltDecoder( channels );
		var frame = new float[512 * channels];
		var hasher = new StableHasher();
		for ( var i = 0; i < 40; i++ )
		{
			var data = Pseudo.Bytes( 100 + i, 60 + i * 3 );
			hasher.AddRaw( decoder.Decode( data, 0, data.Length, frame ) ? 1UL : 0 );
			Assert.All( frame, s => Assert.True( float.IsFinite( s ) ) );
			hasher.Add( frame );
		}
		Assert.Equal( expected, hasher.Digest );
	}

	// An FSB5 bank as Fsb5Bank reads it: header, 64 bit sample headers with chunks, name table, data at 32 byte offsets.
	sealed class BankBuilder( FsbCodec codec )
	{
		readonly List<(string Name, int RateIndex, int Channels, int Samples, byte[] Data, List<(int Type, byte[] Body)> Chunks)> _samples = [];

		public BankBuilder Add( string name, int rateIndex, int channels, int samples, byte[] data, params (int Type, byte[] Body)[] chunks )
		{
			_samples.Add( (name, rateIndex, channels, samples, data, chunks.ToList()) );
			return this;
		}

		public string Write()
		{
			var headers = new MemoryStream();
			var data = new MemoryStream();
			foreach ( var s in _samples )
			{
				while ( data.Length % 32 != 0 )
					data.WriteByte( 0 );
				var channelIndex = s.Channels switch { 1 => 0, 2 => 1, 6 => 2, _ => 3 };
				var mode = (s.Chunks.Count > 0 ? 1UL : 0) | (ulong)s.RateIndex << 1 | (ulong)channelIndex << 5 | (ulong)(data.Length / 32) << 7 | (ulong)s.Samples << 34;
				headers.Write( BitConverter.GetBytes( mode ) );
				for ( var i = 0; i < s.Chunks.Count; i++ )
				{
					var (type, body) = s.Chunks[i];
					var word = (i + 1 < s.Chunks.Count ? 1u : 0) | (uint)body.Length << 1 | (uint)type << 25;
					headers.Write( BitConverter.GetBytes( word ) );
					headers.Write( body );
				}
				data.Write( s.Data );
			}

			var names = new MemoryStream();
			var strings = new MemoryStream();
			foreach ( var s in _samples )
			{
				names.Write( BitConverter.GetBytes( (uint)(_samples.Count * 4 + strings.Length) ) );
				strings.Write( Encoding.ASCII.GetBytes( s.Name + "\0" ) );
			}
			names.Write( strings.ToArray() );

			var file = new MemoryStream();
			file.Write( "FSB5"u8 );
			foreach ( var value in new uint[] { 1, (uint)_samples.Count, (uint)headers.Length, (uint)names.Length, (uint)data.Length, (uint)codec } )
				file.Write( BitConverter.GetBytes( value ) );
			file.Write( new byte[0x3C - file.Length] );
			file.Write( headers.ToArray() );
			file.Write( names.ToArray() );
			file.Write( data.ToArray() );

			var path = Path.Combine( Path.GetTempPath(), $"blam-tests-{Guid.NewGuid():N}.fsb" );
			File.WriteAllBytes( path, file.ToArray() );
			return path;
		}
	}

	static byte[] Bytes( short[] pcm )
	{
		var bytes = new byte[pcm.Length * 2];
		for ( var i = 0; i < pcm.Length; i++ )
			BinaryPrimitives.WriteInt16LittleEndian( bytes.AsSpan( i * 2 ), pcm[i] );
		return bytes;
	}

	static void WithBank( BankBuilder builder, Action<Fsb5Bank> test )
	{
		var path = builder.Write();
		try
		{
			using var bank = new Fsb5Bank( path );
			test( bank );
		}
		finally
		{
			File.Delete( path );
		}
	}

	[Fact]
	public void Fsb5ReadsSampleHeadersChunksAndNames()
	{
		var mono = Sine( 300, 1, 22050, 300 );
		var stereo = Sine( 200, 2, 44100, 300 );
		var builder = new BankBuilder( FsbCodec.Pcm16 )
			.Add( "first", 5, 1, 300, Bytes( mono ) )
			.Add( "second", 8, 2, 200, Bytes( stereo ), (3, [10, 0, 0, 0, 190, 0, 0, 0]), (2, BitConverter.GetBytes( 32000 )) )
			.Add( "third", 9, 1, 0, [], (11, BitConverter.GetBytes( 0xDEADBEEFu )) );
		WithBank( builder, bank =>
		{
			Assert.Equal( FsbCodec.Pcm16, bank.Codec );
			Assert.Equal( 3, bank.Samples.Count );
			var (first, second, third) = (bank.Samples[0], bank.Samples[1], bank.Samples[2]);
			Assert.Equal( ("first", 22050, 1, 300), (first.Name, first.SampleRate, first.Channels, first.SampleCount) );
			Assert.Equal( ("second", 32000, 2, 200, 10, 190), (second.Name, second.SampleRate, second.Channels, second.SampleCount, second.LoopStart, second.LoopEnd) );
			Assert.Equal( ("third", 48000, 0xDEADBEEFu), (third.Name, third.SampleRate, third.VorbisSetupId) );
			Assert.Equal( 0, (second.DataOffset - first.DataOffset) % 32 );
			Assert.True( bank.CanDecode );

			Assert.Equal( mono, bank.Decode( first, out var monoChannels ) );
			Assert.Equal( 1, monoChannels );
			Assert.Equal( stereo, bank.Decode( second, out var stereoChannels ) );
			Assert.Equal( 2, stereoChannels );
		} );
	}

	[Fact]
	public void Fsb5ChannelChunksOverrideAndMultiply()
	{
		var builder = new BankBuilder( FsbCodec.Pcm16 )
			.Add( "override", 8, 1, 10, new byte[40], (1, [2]) )
			.Add( "layers", 8, 2, 10, new byte[160], (14, BitConverter.GetBytes( 2 )) );
		WithBank( builder, bank =>
		{
			Assert.Equal( 2, bank.Samples[0].Channels );
			Assert.Equal( 4, bank.Samples[1].Channels );
		} );
	}

	[Fact]
	public void Fsb5MixesQuadAndSurroundDownToStereo()
	{
		short[] quad = [1000, 2000, 100, 200, -1000, -2000, -100, -200];
		short[] surround = [1000, 2000, 300, 400, 500, 600];
		var builder = new BankBuilder( FsbCodec.Pcm16 )
			// The header's channel field can't say 4, so quad needs a channel count chunk.
			.Add( "quad", 8, 4, 2, Bytes( quad ), (1, [4]) )
			.Add( "surround", 8, 6, 1, Bytes( surround ) );
		WithBank( builder, bank =>
		{
			var mixedQuad = bank.Decode( bank.Samples[0], out var quadChannels );
			Assert.Equal( 2, quadChannels );
			Assert.Equal( [(short)MathF.Round( 1000 + 0.7071f * 100 ), (short)MathF.Round( 2000 + 0.7071f * 200 ), (short)MathF.Round( -1000 - 0.7071f * 100 ), (short)MathF.Round( -2000 - 0.7071f * 200 )], mixedQuad );
			var mixedSurround = bank.Decode( bank.Samples[1], out _ );
			Assert.Equal( [(short)MathF.Round( 1000 + 0.7071f * 300 + 0.7071f * 500 ), (short)MathF.Round( 2000 + 0.7071f * 300 + 0.7071f * 600 )], mixedSurround );
		} );
	}

	[Fact]
	public void Fsb5DecodesImaAdpcmAsXboxAdpcm()
	{
		var pcm = Sine( 256, 2, 44100, 500 );
		var encoded = EncodeXboxAdpcm( pcm, 2 );
		WithBank( new BankBuilder( FsbCodec.ImaAdpcm ).Add( "adpcm", 8, 2, 256, encoded ), bank =>
		{
			Assert.Equal( XboxAdpcm.Decode( encoded, 2, 256 ), bank.Decode( bank.Samples[0], out _ ) );
		} );
	}

	[Fact]
	public void Fsb5DecodesCeltFramesInStreamsOfChannelPairs()
	{
		// Three channels: a stereo stream and a mono one, their frames interleaved, each behind the FMOD CELT frame header.
		var data = new MemoryStream();
		var frames = new List<byte[]>();
		for ( var i = 0; i < 4; i++ )
		{
			var frame = Pseudo.Bytes( 200 + i, 80 );
			frames.Add( frame );
			data.Write( [0x17, 0xC3, 0x0D, 0xF3] );
			data.Write( BitConverter.GetBytes( frame.Length ) );
			data.Write( frame );
		}
		WithBank( new BankBuilder( FsbCodec.Celt ).Add( "celt", 8, 2, 1024, data.ToArray(), (1, [3]) ), bank =>
		{
			var pcm = bank.Decode( bank.Samples[0], out var channels );
			Assert.Equal( 2, channels );
			Assert.Equal( 1024 * 2, pcm.Length );

			// The same frames through two decoders by hand, then mixed down as Fsb5Bank mixes three channels.
			var pair = new CeltDecoder( 2 );
			var single = new CeltDecoder( 1 );
			var a = new float[1024];
			var b = new float[512];
			var expected = new short[1024 * 3];
			for ( var f = 0; f < 2; f++ )
			{
				pair.Decode( frames[f * 2], 0, 80, a );
				single.Decode( frames[f * 2 + 1], 0, 80, b );
				for ( var i = 0; i < 512; i++ )
				{
					expected[(f * 512 + i) * 3] = (short)Math.Clamp( MathF.Round( a[i * 2] * 32768f ), -32768f, 32767f );
					expected[(f * 512 + i) * 3 + 1] = (short)Math.Clamp( MathF.Round( a[i * 2 + 1] * 32768f ), -32768f, 32767f );
					expected[(f * 512 + i) * 3 + 2] = (short)Math.Clamp( MathF.Round( b[i] * 32768f ), -32768f, 32767f );
				}
			}
			// Fsb5Bank mixes the third channel into the left at -3 dB.
			var mixed = new float[1024 * 2];
			var peak = 0f;
			for ( var i = 0; i < 1024; i++ )
			{
				mixed[i * 2] = expected[i * 3] + 0.7071f * expected[i * 3 + 2];
				mixed[i * 2 + 1] = expected[i * 3 + 1];
				peak = MathF.Max( peak, MathF.Max( MathF.Abs( mixed[i * 2] ), MathF.Abs( mixed[i * 2 + 1] ) ) );
			}
			var scale = peak > 32767f ? 32767f / peak : 1f;
			Assert.Equal( mixed.Select( v => (short)MathF.Round( v * scale ) ).ToArray(), pcm );
		} );
	}

	[Fact]
	public void Gen3DistanceInheritanceUsesFlagsForHalo3AndZeroForReach()
	{
		var cls = new Blam.Gen3.SoundClass( DistanceMin: 4, DistanceMax: 40, GainMin: 0, GainMax: 0, Multilingual: false, DontPlayDistance: 1, AttackDistance: 2 );

		// Halo 3: DistanceFlags bits 0..3 decide inheritance, so bit 0 overrides DontPlayDistance=5 with class=1 while AttackDistance=0 stays 0.
		var h3Playback = new Blam.Gen3.SoundPlayback( DistanceFlags: 1, DontPlayDistance: 5, AttackDistance: 0, MinimumDistance: 6, MaximumDistance: 0, SkipFraction: 0, GainBase: 0, GainVariance: 0, RandomPitchMin: 0, RandomPitchMax: 0 );
		Assert.Equal( (1f, 0f, 6f, 40f), Blam.Gen3.SoundTag.ResolveDistances( h3Playback, cls, Blam.Gen3.Gen3Game.Halo3.Offsets.SoundTag.ZeroInheritsClassDistances ) );
		Assert.Equal( (1f, 0f, 6f, 40f), Blam.Gen3.SoundTag.ResolveDistances( h3Playback, cls, Blam.Gen3.Gen3Game.Halo3Odst.Offsets.SoundTag.ZeroInheritsClassDistances ) );

		// Reach: Internal Flags is always 1; nonzero playback distances win (DontPlayDistance=5) and zero distances inherit from the class (AttackDistance=2, MaximumDistance=40).
		Assert.Equal( (5f, 2f, 6f, 40f), Blam.Gen3.SoundTag.ResolveDistances( h3Playback, cls, Blam.Gen3.Gen3Game.HaloReach.Offsets.SoundTag.ZeroInheritsClassDistances ) );

		// Reach: all zeros inherit every field from the sound class.
		var reachZero = new Blam.Gen3.SoundPlayback( DistanceFlags: 1, DontPlayDistance: 0, AttackDistance: 0, MinimumDistance: 0, MaximumDistance: 0, SkipFraction: 0, GainBase: 0, GainVariance: 0, RandomPitchMin: 0, RandomPitchMax: 0 );
		Assert.Equal( (1f, 2f, 4f, 40f), Blam.Gen3.SoundTag.ResolveDistances( reachZero, cls, Blam.Gen3.Gen3Game.HaloReach.Offsets.SoundTag.ZeroInheritsClassDistances ) );
	}

	[Fact]
	public void ReachSoundDistancesMergePitchRangeAndSustain()
	{
		var cls = new Blam.Gen3.SoundClass( DistanceMin: 7, DistanceMax: 20, GainMin: -3, GainMax: -3, Multilingual: false );
		var pb = new Blam.Gen3.SoundPlayback( DistanceFlags: 1, DontPlayDistance: 0, AttackDistance: 0, MinimumDistance: 0, MaximumDistance: 0,
			SkipFraction: 0, GainBase: 0, GainVariance: 0, RandomPitchMin: 0, RandomPitchMax: 0 );

		// Per-pitch-range override (like falcon/turbine1): hi gets max=30, low inherits class max=20.
		var hiPrd = new Blam.Gen3.SoundDistances( 0, 0, 0, 0, 0, 30, 0 );
		var hi = Blam.Gen3.SoundTag.ResolveRangeDistances( pb, cls, zeroInherits: true, hiPrd );
		var low = Blam.Gen3.SoundTag.ResolveRangeDistances( pb, cls, zeroInherits: true, Blam.Gen3.SoundDistances.Zero );
		Assert.Equal( (7f, 30f), (hi.Minimum, hi.Maximum) );
		Assert.Equal( (7f, 20f), (low.Minimum, low.Maximum) );

		// Negative sustain_db on pitch range overrides 0.0 from playback (like target_laser/cap_proj_loop).
		var laserPb = new Blam.Gen3.SoundPlayback( 1, 0, 0, 500, 1500, 0, 0, 0, 0, 0, 0, 675, 725, 0 );
		var laserPrd = new Blam.Gen3.SoundDistances( 0, 0, 500, 675, 725, 1500, -6 );
		var laser = Blam.Gen3.SoundTag.ResolveRangeDistances( laserPb, cls, zeroInherits: true, laserPrd );
		Assert.Equal( (500f, 675f, 725f, 1500f, -6f), (laser.Minimum, laser.SustainBegin, laser.SustainEnd, laser.Maximum, laser.SustainDecibels) );

		// Positive sustain_db without sustain distances does not trigger an override.
		var bogusPos = new Blam.Gen3.SoundDistances( 0, 0, 0, 0, 0, 0, 9f );
		Assert.False( bogusPos.Overrides( low ) );
		Assert.False( bogusPos.Overrides( laser ) );
	}

	[Fact]
	public void ReachSustainPlateauAttenuationMatchesEngineCurve()
	{
		// Two-point Reach curve matches Halo 3 linear * inverse exactly.
		var twoPoint = new Blam.Gen3.SoundDistances( 0, 0, 8, 0, 0, 50, 0 );
		Assert.Equal( 1f, twoPoint.EvaluateReach( 4f ), 5 );
		Assert.Equal( (50f - 20f) / (50f - 8f) * (8f / 20f), twoPoint.EvaluateReach( 20f ), 5 );
		Assert.Equal( 0f, twoPoint.EvaluateReach( 50f ), 5 );

		// Reach class 4 weapon fire: min=8, sustain=15..25 @ -6 dB, max=50.
		var weaponFire = new Blam.Gen3.SoundDistances( 0, 0, 8, 15, 25, 50, -6 );
		var sustainAmp = MathF.Pow( 10f, -6f / 20f );
		Assert.Equal( 1f, weaponFire.EvaluateReach( 8f ), 5 );
		Assert.Equal( sustainAmp, weaponFire.EvaluateReach( 15f ), 5 );
		Assert.Equal( sustainAmp, weaponFire.EvaluateReach( 20f ), 5 );
		Assert.Equal( sustainAmp, weaponFire.EvaluateReach( 25f ), 5 );
		Assert.Equal( 0f, weaponFire.EvaluateReach( 50f ), 5 );
		var frames = weaponFire.ReachFalloffFrames();
		Assert.Equal( (0f, 1f), frames[0] );
		Assert.Equal( (1f, 0f), frames[^1] );
		for ( var i = 1; i < frames.Count; i++ )
			Assert.True( frames[i].Time >= frames[i - 1].Time );

		// Zero-dB sustain extends full volume to sustain_end before rolling off.
		var zeroDbSustain = new Blam.Gen3.SoundDistances( 0, 0, 10, 10, 40, 100, 0 );
		Assert.Equal( 1f, zeroDbSustain.EvaluateReach( 25f ), 5 );
		Assert.Equal( 1f, zeroDbSustain.EvaluateReach( 40f ), 5 );
		Assert.True( zeroDbSustain.EvaluateReach( 70f ) is > 0f and < 1f );

		// Degenerate -64 dB at max and min==max both produce monotonic curves ending at (1, 0).
		var degen = new Blam.Gen3.SoundDistances( 0, 0, 5, 50, 50, 50, -64 ).ReachFalloffFrames();
		Assert.Equal( (1f, 0f), degen[^1] );
		for ( var i = 1; i < degen.Count; i++ )
			Assert.True( degen[i].Time >= degen[i - 1].Time );

		var step = new Blam.Gen3.SoundDistances( 0, 0, 10, 0, 0, 10, 0 ).ReachFalloffFrames();
		Assert.Equal( [(0f, 1f), (0.999f, 1f), (1f, 0f)], step );
	}

	[Fact]
	public void SoundSceneryPlacementFlagsAndBspMaskFollowGameRules()
	{
		var h3Mask = Blam.Gen3.Gen3Game.Halo3.Offsets.Scenario.PlacementNeverPlacedMask;
		var reachMask = Blam.Gen3.Gen3Game.HaloReach.Offsets.Scenario.PlacementNeverPlacedMask;

		// Halo 3: bit 3 (0x8) is NeverPlaced; bit 6 (0x40) is not.
		Assert.False( new Blam.Gen3.SoundSceneryPlacement( 0, null, 0x8, default, 0, 0, [], NeverPlacedMask: h3Mask ).IsPlaced );
		Assert.True( new Blam.Gen3.SoundSceneryPlacement( 0, null, 0x40, default, 0, 0, [], NeverPlacedMask: h3Mask ).IsPlaced );

		// Reach: bit 3 (0x8) is NotOnHard (still placed); bit 6 (0x40) is NeverPlaced; bit 0 (0x1) is NotAutomatically.
		Assert.True( new Blam.Gen3.SoundSceneryPlacement( 0, null, 0x8, default, 0, 0, [], NeverPlacedMask: reachMask ).IsPlaced );
		Assert.False( new Blam.Gen3.SoundSceneryPlacement( 0, null, 0x40, default, 0, 0, [], NeverPlacedMask: reachMask ).IsPlaced );
		Assert.False( new Blam.Gen3.SoundSceneryPlacement( 0, null, 0x1, default, 0, 0, [], NeverPlacedMask: reachMask ).IsPlaced );

		// BspMask: 0 matches every BSP, non-zero matches only its bits.
		var hiddenOnly = new Blam.Gen3.SoundSceneryPlacement( 0, null, 0, default, 0, 0, [], BspMask: 1 << 3, NeverPlacedMask: reachMask );
		Assert.False( hiddenOnly.InAnyBsp( [0, 1, 2] ) );
		Assert.True( hiddenOnly.InAnyBsp( [0, 3] ) );
		Assert.True( new Blam.Gen3.SoundSceneryPlacement( 0, null, 0, default, 0, 0, [], BspMask: 0, NeverPlacedMask: reachMask ).InAnyBsp( [0] ) );
	}

	[Fact]
	public void Gen3CombatMakeupUsesHalo3BoostOnlyForHalo3AndOdst()
	{
		Assert.Equal( 10f, Blam.Gen3.Gen3Game.Halo3.SoundMakeupDecibels( 4 ) );
		Assert.Equal( 10f, Blam.Gen3.Gen3Game.Halo3Odst.SoundMakeupDecibels( 4 ) );
		Assert.Equal( 0f, Blam.Gen3.Gen3Game.Halo3.SoundMakeupDecibels( 30 ) );
		Assert.Equal( 0f, Blam.Gen3.Gen3Game.HaloReach.SoundMakeupDecibels( 4 ) );
		Assert.Equal( 0f, Blam.Gen3.Gen3Game.HaloReach.SoundMakeupDecibels( 56 ) );
		Assert.True( Blam.Gen3.Gen3Game.HaloReach.IsCombatSoundClass( 56 ) );
		Assert.False( Blam.Gen3.Gen3Game.Halo3.IsCombatSoundClass( 56 ) );
	}

	[Fact]
	public void SoundVolumeSphereCylinderAndPillClosestPointMaths()
	{
		// Sphere: point source and finite radius.
		var sphere = new Blam.Gen3.SoundVolumeShape( Blam.Gen3.SoundVolumeType.Sphere, new( 1, 2, 3 ), System.Numerics.Vector3.UnitX, System.Numerics.Vector3.UnitZ, 0f );
		var (sc, sd, sa) = sphere.ClosestPointTo( new( 4, 6, 3 ) );
		Assert.True( sa );
		Assert.Equal( new System.Numerics.Vector3( 1, 2, 3 ), sc );
		Assert.Equal( 5f, sd, 5 );

		var solidSphere = sphere with { Radius = 2f };
		var (ssc, ssd, ssa) = solidSphere.ClosestPointTo( new( 6, 2, 3 ) );
		Assert.True( ssa );
		Assert.Equal( 3f, ssd, 5 );
		Assert.Equal( new System.Numerics.Vector3( 3, 2, 3 ), ssc );
		Assert.Equal( 0f, solidSphere.ClosestPointTo( new( 2, 2, 3 ) ).Distance, 5 );

		// Vertical cylinder: audible only between z=0 and z=10, radial distance only.
		var cyl = new Blam.Gen3.SoundVolumeShape( Blam.Gen3.SoundVolumeType.Cylinder, new( 0, 0, 0 ), System.Numerics.Vector3.UnitX, System.Numerics.Vector3.UnitZ, 10f );
		var (cc, cd, ca) = cyl.ClosestPointTo( new( 3, 4, 6 ) );
		Assert.True( ca );
		Assert.Equal( new System.Numerics.Vector3( 0, 0, 6 ), cc );
		Assert.Equal( 5f, cd, 5 );
		Assert.False( cyl.ClosestPointTo( new( 0, 0, -0.1f ) ).Audible );
		Assert.False( cyl.ClosestPointTo( new( 0, 0, 10.1f ) ).Audible );
		Assert.False( (cyl with { Height = 0f }).ClosestPointTo( new( 0, 0, 0 ) ).Audible );

		// Solid cylinder with radius subtracts radius radially while still gating axial slabs.
		var solidCyl = cyl with { Radius = 2f };
		Assert.Equal( 3f, solidCyl.ClosestPointTo( new( 3, 4, 5 ) ).Distance, 5 );
		Assert.Equal( 0f, solidCyl.ClosestPointTo( new( 1, 0, 5 ) ).Distance, 5 );
		Assert.False( solidCyl.ClosestPointTo( new( 0, 0, 11 ) ).Audible );

		// Tilted pill (capsule) along +X via pitch = -pi/2: segment [0..10] along +X with hemispherical endcaps.
		var (fwd, up) = Blam.Gen3.Tags.ScenarioPlacement.BasisFromAngles( new( 0f, -MathF.PI * 0.5f, 0f ) );
		Assert.Equal( 1f, fwd.Length(), 5 );
		Assert.Equal( 1f, up.Length(), 5 );
		Assert.Equal( 0f, System.Numerics.Vector3.Dot( fwd, up ), 5 );
		var pill = new Blam.Gen3.SoundVolumeShape( Blam.Gen3.SoundVolumeType.Pill, System.Numerics.Vector3.Zero, fwd, up, 10f );

		// Mid-segment projects perpendicularly onto (4, 0, 0).
		var (pm, pmd, pma) = pill.ClosestPointTo( new( 4, 3, 0 ) );
		Assert.True( pma );
		Assert.Equal( 4f, pm.X, 4 );
		Assert.Equal( 0f, pm.Y, 4 );
		Assert.Equal( 3f, pmd, 4 );

		// Beyond both endcaps clamps to the endpoints and remains audible.
		var (p0, p0d, p0a) = pill.ClosestPointTo( new( -3, 4, 0 ) );
		Assert.True( p0a );
		Assert.Equal( System.Numerics.Vector3.Zero, p0 );
		Assert.Equal( 5f, p0d, 4 );

		var (p1, p1d, p1a) = pill.ClosestPointTo( new( 13, 0, 4 ) );
		Assert.True( p1a );
		Assert.Equal( 10f, p1.X, 4 );
		Assert.Equal( 5f, p1d, 4 );

		// Solid capsule with radius subtracts radius from the segment distance.
		var solidPill = pill with { Radius = 1.5f };
		Assert.Equal( 3.5f, solidPill.ClosestPointTo( new( 13, 0, 4 ) ).Distance, 4 );
		Assert.Equal( 0f, solidPill.ClosestPointTo( new( 5, 1, 0 ) ).Distance, 4 );
	}

	[Fact]
	public void SoundConeAttenuationAndCombinedVolumeGainMatchHalo()
	{
		// Deadlock kookaburra cone: inner 45 deg, outer 90 deg, outer gain -15 dB.
		var inner = MathF.PI * 0.25f;
		var outer = MathF.PI * 0.5f;
		var outerGainDb = -15f;
		var outerAmp = MathF.Pow( 10f, outerGainDb / 20f );
		var cone = new Blam.Gen3.SoundCone( inner, outer, outerGainDb );
		var origin = System.Numerics.Vector3.Zero;
		var forward = System.Numerics.Vector3.UnitX;

		// Inside inner cone: unity gain.
		Assert.Equal( 1f, cone.GainAt( forward, origin, new( 10, 0, 0 ) ), 5 );
		Assert.Equal( 1f, cone.GainAt( forward, origin, new( 10, 5, 0 ) ), 5 );

		// Midpoint angle (67.5 deg): linear amplitude midpoint between 1 and outerAmp.
		var midAngle = (inner + outer) * 0.5f;
		var midPos = new System.Numerics.Vector3( MathF.Cos( midAngle ) * 10f, MathF.Sin( midAngle ) * 10f, 0f );
		Assert.Equal( 0.5f * (1f + outerAmp), cone.GainAt( forward, origin, midPos ), 4 );

		// At and behind outer cone: outerAmp.
		Assert.Equal( outerAmp, cone.GainAt( forward, origin, new( 0, 10, 0 ) ), 5 );
		Assert.Equal( outerAmp, cone.GainAt( forward, origin, new( -10, 0, 0 ) ), 5 );

		// Degenerate step cone (inner == outer) drops directly at inner.
		var stepCone = new Blam.Gen3.SoundCone( MathF.PI * 0.5f, MathF.PI * 0.5f, -12f );
		var stepAmp = MathF.Pow( 10f, -12f / 20f );
		Assert.Equal( 1f, stepCone.GainAt( forward, origin, new( 1, 1, 0 ) ), 5 );
		Assert.Equal( stepAmp, stepCone.GainAt( forward, origin, new( -1, 1, 0 ) ), 5 );

		// Zero outer cone gain (default when unattenuated) yields unity gain; negative placement override beats playback.
		var flatCone = new Blam.Gen3.SoundCone( inner, outer, 0f );
		Assert.Equal( 1f, flatCone.GainAt( forward, origin, new( -10, 0, 0 ) ), 5 );
		var merged = new Blam.Gen3.SoundCone( MathF.PI, MathF.PI, -6f ).Merge( new Blam.Gen3.SoundCone( inner, outer, 0f ) );
		Assert.Equal( (inner, outer, -6f), (merged.InnerAngle, merged.OuterAngle, merged.OuterGainDecibels) );

		// Combined pill + cone + Reach sustain curve, and cylinder out-of-slab muting.
		var distances = new Blam.Gen3.SoundDistances( 0, 0, 8, 15, 25, 50, -6 );
		var pillCone = new Blam.Gen3.SoundVolumeShape( Blam.Gen3.SoundVolumeType.Pill, origin, forward, System.Numerics.Vector3.UnitZ, 20f, 0f, cone );
		// Listener at (-20, 0, 10): closest point on pill is (0, 0, 10), distance 20 (on sustain plateau), directly behind forward (outerAmp).
		var expectedSustain = MathF.Pow( 10f, -6f / 20f );
		Assert.Equal( expectedSustain * outerAmp, pillCone.GainAt( new( -20, 0, 10 ), distances, reachFalloff: true ), 4 );

		var cyl = new Blam.Gen3.SoundVolumeShape( Blam.Gen3.SoundVolumeType.Cylinder, origin, forward, System.Numerics.Vector3.UnitZ, 20f );
		Assert.Equal( 1f, cyl.GainAt( new( 5, 0, 10 ), distances, reachFalloff: false ), 5 );
		Assert.Equal( 0f, cyl.GainAt( new( 5, 0, 25 ), distances, reachFalloff: false ), 5 );
	}
}

// Seeded bytes, the same on every run and machine.
public static class Pseudo
{
	public static byte[] Bytes( int seed, int length )
	{
		var bytes = new byte[length];
		var state = (uint)seed * 2654435761u + 12345;
		for ( var i = 0; i < length; i++ )
		{
			state ^= state << 13;
			state ^= state >> 17;
			state ^= state << 5;
			bytes[i] = (byte)(state >> 24);
		}
		return bytes;
	}
}
