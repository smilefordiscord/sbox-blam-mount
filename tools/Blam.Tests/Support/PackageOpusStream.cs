using Blam.Audio;
using Concentus.Structs;

namespace Blam.Tests.Support;

// The Concentus package's decoder as the Opus stream the mount gets from s&box's libopus; tests only, the package never ships.
sealed class PackageOpusStream( int channels ) : IOpusStream
{
#pragma warning disable CS0618
	readonly OpusDecoder _decoder = new( 48000, channels );
#pragma warning restore CS0618

	public static IOpusStream Open( int channels ) => new PackageOpusStream( channels );

	public int Decode( ReadOnlySpan<byte> packet, Span<short> pcm ) => _decoder.Decode( packet, pcm, pcm.Length / channels );

	public void Dispose()
	{
	}
}
