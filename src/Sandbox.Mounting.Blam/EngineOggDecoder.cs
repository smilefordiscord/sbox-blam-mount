using System.Reflection;
using System.Runtime.InteropServices;

namespace Sandbox.Mounting.Blam;

// s&box's native Ogg Vorbis decoder (the internal Sandbox.SoundData.FromOGG behind SoundFile.FromOgg), which returns PCM and is safe off the main thread.
static class EngineOggDecoder
{
	delegate object FromOggCall( Span<byte> data );

	static readonly Lazy<Func<byte[], (short[] Pcm, int Channels)>> Decoder = new( Bind );

	// The decoder, or null if this s&box build doesn't have it.
	public static Func<byte[], (short[] Pcm, int Channels)> Get() => Decoder.Value;

	static Func<byte[], (short[] Pcm, int Channels)> Bind()
	{
		var type = typeof( SoundFile ).Assembly.GetType( "Sandbox.SoundData" );
		var method = type?.GetMethod( "FromOGG", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, [typeof( Span<byte> )] );
		var pcmData = type?.GetProperty( "PCMData" );
		var channels = type?.GetProperty( "Channels" );
		var bits = type?.GetProperty( "BitsPerSample" );
		if ( method is null || pcmData is null || channels is null || bits is null )
			return null;

		var fromOgg = (FromOggCall)Delegate.CreateDelegate( typeof( FromOggCall ), method );
		return ogg =>
		{
			var data = fromOgg( ogg );
			var bytes = (byte[])pcmData.GetValue( data );
			var channelCount = Convert.ToInt32( channels.GetValue( data ) );
			return Convert.ToInt32( bits.GetValue( data ) ) switch
			{
				16 => (MemoryMarshal.Cast<byte, short>( bytes ).ToArray(), channelCount),
				32 => (FromFloat( MemoryMarshal.Cast<byte, float>( bytes ) ), channelCount),
				var b => throw new InvalidDataException( $"s&box decoded Vorbis to {b} bit samples" ),
			};
		};
	}

	static short[] FromFloat( ReadOnlySpan<float> samples )
	{
		var output = new short[samples.Length];
		for ( var i = 0; i < samples.Length; i++ )
			output[i] = (short)Math.Clamp( MathF.Round( samples[i] * 32767f ), -32768f, 32767f );
		return output;
	}
}
