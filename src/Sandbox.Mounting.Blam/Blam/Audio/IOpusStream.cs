using System;

namespace Blam.Audio;

// One Opus stream decoded packet by packet, keeping its state between packets; the mount supplies s&box's own libopus.
public interface IOpusStream : IDisposable
{
	// Decodes a packet into interleaved 16 bit PCM and returns the samples per channel, at most 5760 (120 ms at 48 kHz).
	int Decode( ReadOnlySpan<byte> packet, Span<short> pcm );
}
