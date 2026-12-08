using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Numerics;

namespace Blam.Audio;

// FMOD's Vorbis samples: no Ogg pages or headers, just u16-length-prefixed audio packets; the setup header is named by its CRC32 (chunk 11) and lives with the game.
public static class Fsb5Vorbis
{
	// FMOD always encodes with 256/2048 sample blocks.
	const int ShortBlockExponent = 8;
	const int LongBlockExponent = 11;
	const uint OggSerial = 0x46534235;

	// Decodes a whole Ogg Vorbis stream to interleaved 16 bit PCM and its channel count; the mount sets it to s&box's decoder.
	public static Func<byte[], (short[] Pcm, int Channels)> OggDecoder { get; set; }

	// Decodes one sample to interleaved 16 bit PCM in Vorbis channel order (6ch: FL C FR RL RR LFE), exactly sampleCount frames.
	public static short[] Decode( byte[] data, int channels, int sampleRate, int sampleCount, byte[] setup )
	{
		var decoder = OggDecoder ?? throw new InvalidOperationException( "No Ogg Vorbis decoder is set" );
		var (pcm, decodedChannels) = decoder( ToOgg( data, channels, sampleRate, sampleCount, setup ) );
		if ( decodedChannels != channels )
			throw new InvalidDataException( $"Decoded {decodedChannels} channels from a {channels} channel sample" );

		var length = sampleCount * channels;
		if ( pcm.Length == length )
			return pcm;

		var output = new short[length];
		pcm.AsSpan( 0, Math.Min( pcm.Length, length ) ).CopyTo( output );
		return output;
	}

	// Wraps a sample in an Ogg Vorbis stream: the three headers, then its packets on pages whose granule positions count the samples they finish, the last one trimmed to the sample count.
	public static byte[] ToOgg( byte[] data, int channels, int sampleRate, int sampleCount, byte[] setup )
	{
		var blockFlags = ModeBlockFlags( setup );
		var modeBits = blockFlags.Length <= 1 ? 0 : 32 - BitOperations.LeadingZeroCount( (uint)(blockFlags.Length - 1) );

		using var output = new MemoryStream( data.Length + data.Length / 32 + setup.Length + 256 );
		var sequence = 0u;
		WritePage( output, ref sequence, 0x02, 0, [IdentificationHeader( channels, sampleRate )] );
		WritePage( output, ref sequence, 0x00, 0, [CommentHeader, setup] );

		var page = new List<ArraySegment<byte>>();
		var segments = 0;
		var total = 0L;
		var previousBlock = 0;
		for ( var p = 0; p + 2 <= data.Length; )
		{
			var size = BinaryPrimitives.ReadUInt16LittleEndian( data.AsSpan( p ) );
			if ( size == 0 || size == 0xFFFF || p + 2 + size > data.Length )
				break;

			// FMOD pads some samples with packets past their end; stopping keeps the trim inside the last packet, which every decoder honours.
			if ( previousBlock != 0 && total >= sampleCount )
				break;

			var packetSegments = size / 255 + 1;
			if ( segments + packetSegments > 255 )
			{
				WritePage( output, ref sequence, 0x00, total, page );
				page.Clear();
				segments = 0;
			}

			// A packet adds a quarter of the previous and of its own block (the first adds none); bit 0 is the packet type, then the mode number.
			var mode = (int)ReadBits( data.AsSpan( p + 2, size ), 1, modeBits );
			var block = 1 << (mode < blockFlags.Length && blockFlags[mode] ? LongBlockExponent : ShortBlockExponent);
			if ( previousBlock != 0 )
				total += previousBlock / 4 + block / 4;
			previousBlock = block;

			page.Add( new ArraySegment<byte>( data, p + 2, size ) );
			segments += packetSegments;
			p += 2 + size;
		}

		WritePage( output, ref sequence, 0x04, Math.Min( total, sampleCount ), page );
		return output.ToArray();
	}

	// Reorders 6ch Vorbis (FL C FR RL RR LFE) to FMOD's 5.1 order (FL FR C LFE RL RR) in place; other counts are the same in both.
	public static void ToFmodOrder( short[] pcm, int channels )
	{
		if ( channels != 6 )
			return;

		for ( var i = 0; i + 6 <= pcm.Length; i += 6 )
		{
			var (fl, c, fr, rl, rr, lfe) = (pcm[i], pcm[i + 1], pcm[i + 2], pcm[i + 3], pcm[i + 4], pcm[i + 5]);
			pcm[i] = fl;
			pcm[i + 1] = fr;
			pcm[i + 2] = c;
			pcm[i + 3] = lfe;
			pcm[i + 4] = rl;
			pcm[i + 5] = rr;
		}
	}

	// zlib's CRC32, which FMOD names setup headers by.
	public static uint Crc32( ReadOnlySpan<byte> data )
	{
		var table = CrcTable.Value;
		var crc = 0xFFFFFFFFu;
		foreach ( var b in data )
			crc = table[(crc ^ b) & 0xFF] ^ (crc >> 8);

		return ~crc;
	}

	static readonly Lazy<uint[]> CrcTable = new( () =>
	{
		var table = new uint[256];
		for ( var i = 0u; i < 256; i++ )
		{
			var c = i;
			for ( var k = 0; k < 8; k++ )
				c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
			table[i] = c;
		}
		return table;
	} );

	// Ogg's CRC32: polynomial 0x04C11DB7, not reflected, no inversion.
	static readonly uint[] OggCrcTable = BuildOggCrcTable();

	static uint[] BuildOggCrcTable()
	{
		var table = new uint[256];
		for ( var i = 0u; i < 256; i++ )
		{
			var r = i << 24;
			for ( var k = 0; k < 8; k++ )
				r = (r & 0x80000000) != 0 ? (r << 1) ^ 0x04C11DB7u : r << 1;
			table[i] = r;
		}
		return table;
	}

	static uint OggCrc( uint crc, ReadOnlySpan<byte> data )
	{
		foreach ( var b in data )
			crc = (crc << 8) ^ OggCrcTable[(crc >> 24) ^ b];
		return crc;
	}

	static void WritePage( MemoryStream output, ref uint sequence, byte flags, long granule, IReadOnlyList<ArraySegment<byte>> packets )
	{
		var laceCount = 0;
		foreach ( var packet in packets )
			laceCount += packet.Count / 255 + 1;

		var header = new byte[27 + laceCount];
		"OggS"u8.CopyTo( header );
		header[5] = flags;
		BinaryPrimitives.WriteInt64LittleEndian( header.AsSpan( 6 ), granule );
		BinaryPrimitives.WriteUInt32LittleEndian( header.AsSpan( 14 ), OggSerial );
		BinaryPrimitives.WriteUInt32LittleEndian( header.AsSpan( 18 ), sequence++ );
		header[26] = (byte)laceCount;

		var lace = 27;
		foreach ( var packet in packets )
		{
			var n = packet.Count;
			for ( ; n >= 255; n -= 255 )
				header[lace++] = 255;
			header[lace++] = (byte)n;
		}

		var crc = OggCrc( 0, header );
		foreach ( var packet in packets )
			crc = OggCrc( crc, packet );
		BinaryPrimitives.WriteUInt32LittleEndian( header.AsSpan( 22 ), crc );

		output.Write( header );
		foreach ( var packet in packets )
			output.Write( packet );
	}

	static byte[] IdentificationHeader( int channels, int sampleRate )
	{
		var header = new byte[30];
		"\u0001vorbis"u8.CopyTo( header );
		header[11] = (byte)channels;
		BinaryPrimitives.WriteInt32LittleEndian( header.AsSpan( 12 ), sampleRate );
		header[28] = (byte)((LongBlockExponent << 4) | ShortBlockExponent);
		header[29] = 1;
		return header;
	}

	static readonly byte[] CommentHeader = [3, (byte)'v', (byte)'o', (byte)'r', (byte)'b', (byte)'i', (byte)'s', 0, 0, 0, 0, 0, 0, 0, 0, 1];

	// Each mode's blockflag, read from the end of the setup header: a 6 bit count, then per mode blockflag (1), window and transform types (16 + 16, both 0) and mapping (8), then the framing bit.
	static bool[] ModeBlockFlags( byte[] setup )
	{
		var last = setup.Length - 1;
		while ( last >= 0 && setup[last] == 0 )
			last--;
		if ( last < 0 )
			throw new InvalidDataException( "Empty Vorbis setup header" );

		var framing = last * 8 + (31 - BitOperations.LeadingZeroCount( (uint)setup[last] ));

		var available = 0;
		while ( available < 64 && framing - 41 * (available + 1) >= 0 && ReadBits( setup, framing - 41 * (available + 1) + 1, 32 ) == 0 )
			available++;

		for ( var count = available; count > 0; count-- )
		{
			var countBit = framing - 41 * count - 6;
			if ( countBit < 0 || ReadBits( setup, countBit, 6 ) != (uint)(count - 1) )
				continue;

			var flags = new bool[count];
			for ( var m = 0; m < count; m++ )
				flags[m] = ReadBits( setup, framing - 41 * (count - m), 1 ) != 0;
			return flags;
		}

		throw new InvalidDataException( "Couldn't find the Vorbis setup header's modes" );
	}

	// Vorbis packs bits least significant first.
	static uint ReadBits( ReadOnlySpan<byte> data, int bit, int count )
	{
		var value = 0u;
		for ( var i = 0; i < count; i++, bit++ )
		{
			if ( (data[bit >> 3] >> (bit & 7) & 1) != 0 )
				value |= 1u << i;
		}
		return value;
	}
}


// Vorbis setup headers by id (CRC32), as FSB5 chunk 11 names them.
public sealed class FsbVorbisSetups
{
	readonly Dictionary<uint, byte[]> _setups = new();

	public int Count => _setups.Count;
	public IEnumerable<uint> Ids => _setups.Keys;

	public byte[] Get( uint id ) => _setups.GetValueOrDefault( id );

	public bool Add( byte[] packet )
	{
		var id = Fsb5Vorbis.Crc32( packet );
		return _setups.TryAdd( id, packet );
	}

	// Finds a setup header in an executable image: a "\x05vorbis" packet of the given length that, with the given bytes patched, has the given CRC.
	public bool AddFromImage( ReadOnlySpan<byte> image, uint id, int length, ReadOnlySpan<(int Offset, byte Value)> patches )
	{
		ReadOnlySpan<byte> magic = "\u0005vorbis"u8;
		var start = 0;
		while ( true )
		{
			var found = image[start..].IndexOf( magic );
			if ( found < 0 )
				return false;

			var at = start + found;
			start = at + 1;
			if ( at + length > image.Length )
				return false;

			var packet = image.Slice( at, length ).ToArray();
			foreach ( var (offset, value) in patches )
				packet[offset] = value;

			if ( Fsb5Vorbis.Crc32( packet ) == id )
			{
				_setups[id] = packet;
				return true;
			}
		}
	}
}
