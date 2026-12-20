using System;
using System.Buffers.Binary;
using System.IO;

namespace Blam.Halo3;

// Inside the namespace so these win over s&box's global vector types when this compiles into the mount.
using Quaternion = System.Numerics.Quaternion;
using Vector3 = System.Numerics.Vector3;

// The tracks of one codec block: per rotated, translated and scaled node (in node order, by the animation's node flags), a value per frame (one for a static block).
public sealed class CodecTracks
{
	public int Codec { get; init; }
	public Quaternion[][] Rotations { get; init; }
	public Vector3[][] Translations { get; init; }
	public float[][] Scales { get; init; }
}

// Halo 3's animation codec blocks, the same family as Halo 2's (Blam/Halo2/AnimationCodecs.cs): a block starts u8 codec, u8 rotated, u8 translated, u8 scaled node counts, f32 error, f32 compression rate.
// Full frame codecs (1 static, 2 animated, 3 quantized rotations, 8 blend screen): +0xC translation data offset, +0x10 scale data offset, +0x14..0x1C bytes per node track; rotations from 0x20, node major; rotations int16 / 32767 (codec 8: floats), translations three floats, scales a float.
// Keyframe codecs (4 byte keys, 5 word keys, 6/7 the same stored back to front): +0xC eight offsets (translation key headers, scale key headers, rotation keys, translation keys, scale keys, rotation values, translation values, scale values), rotation key headers from 0x30; a header is count (low 12 bits) | first key << 12.
public static class AnimationCodecs
{
	public const int UncompressedStatic = 1;
	public const int UncompressedAnimated = 2;
	public const int QuantizedRotationOnly = 3;
	public const int ByteKeyframe = 4;
	public const int WordKeyframe = 5;
	public const int ReverseByteKeyframe = 6;
	public const int ReverseWordKeyframe = 7;
	public const int BlendScreen = 8;
	public const int Curve = 9;
	public const int RevisedCurve = 10;
	public const int SharedStatic = 11;

	public static string Name( int codec ) => codec switch
	{
		UncompressedStatic => "uncompressed static",
		UncompressedAnimated => "uncompressed animated",
		QuantizedRotationOnly => "8-byte quantized rotation only",
		ByteKeyframe => "byte keyframe",
		WordKeyframe => "word keyframe",
		ReverseByteKeyframe => "reverse byte keyframe",
		ReverseWordKeyframe => "reverse word keyframe",
		BlendScreen => "blend screen",
		Curve => "curve",
		RevisedCurve => "revised curve",
		SharedStatic => "shared static",
		_ => $"codec {codec}",
	};

	// Decodes a codec block; frames is the track length (1 for the static block). Throws InvalidDataException for codecs this doesn't read or data that doesn't fit.
	public static CodecTracks Decode( ReadOnlySpan<byte> block, int frames )
	{
		if ( block.Length < 0x20 )
			throw new InvalidDataException( $"codec block of {block.Length} bytes" );

		int codec = block[0], rotated = block[1], translated = block[2], scaled = block[3];
		return codec switch
		{
			UncompressedStatic => FullFrames( block, codec, rotated, translated, scaled, 1 ),
			UncompressedAnimated or QuantizedRotationOnly or BlendScreen => FullFrames( block, codec, rotated, translated, scaled, frames ),
			ByteKeyframe or ReverseByteKeyframe => Keyframes( block, codec, rotated, translated, scaled, frames, 1 ),
			WordKeyframe or ReverseWordKeyframe => Keyframes( block, codec, rotated, translated, scaled, frames, 2 ),
			Curve => Curves( block, rotated, translated, scaled, frames ),
			_ => throw new InvalidDataException( $"unsupported codec {Name( codec )}" ),
		};
	}

	static CodecTracks FullFrames( ReadOnlySpan<byte> b, int codec, int rotated, int translated, int scaled, int frames )
	{
		var translations = (int)U32( b, 0xC );
		var scales = (int)U32( b, 0x10 );
		var floatRotations = codec == BlendScreen;
		var rotationSize = floatRotations ? 16 : 8;

		Check( b, 0x20, rotated * frames * rotationSize );
		Check( b, translations, translated * frames * 12 );
		Check( b, scales, scaled * frames * 4 );

		var r = new Quaternion[rotated][];
		for ( var n = 0; n < rotated; n++ )
		{
			r[n] = new Quaternion[frames];
			for ( var f = 0; f < frames; f++ )
			{
				var at = 0x20 + (n * frames + f) * rotationSize;
				r[n][f] = floatRotations ? new Quaternion( F32( b, at ), F32( b, at + 4 ), F32( b, at + 8 ), F32( b, at + 12 ) ) : Quantized( b, at );
			}
		}

		var t = new Vector3[translated][];
		for ( var n = 0; n < translated; n++ )
		{
			t[n] = new Vector3[frames];
			for ( var f = 0; f < frames; f++ )
				t[n][f] = Vec3( b, translations + (n * frames + f) * 12 );
		}

		var s = new float[scaled][];
		for ( var n = 0; n < scaled; n++ )
		{
			s[n] = new float[frames];
			for ( var f = 0; f < frames; f++ )
				s[n][f] = F32( b, scales + (n * frames + f) * 4 );
		}

		return new CodecTracks { Codec = codec, Rotations = r, Translations = t, Scales = s };
	}

	static CodecTracks Keyframes( ReadOnlySpan<byte> b, int codec, int rotated, int translated, int scaled, int frames, int keySize )
	{
		Check( b, 0xC, 0x24 + rotated * 4 );
		var headers = new[] { 0x30, (int)U32( b, 0xC ), (int)U32( b, 0x10 ) };
		var keys = new[] { (int)U32( b, 0x14 ), (int)U32( b, 0x18 ), (int)U32( b, 0x1C ) };
		var values = new[] { (int)U32( b, 0x20 ), (int)U32( b, 0x24 ), (int)U32( b, 0x28 ) };

		var r = new Quaternion[rotated][];
		var t = new Vector3[translated][];
		var s = new float[scaled][];
		var counts = new[] { rotated, translated, scaled };
		var valueSizes = new[] { 8, 12, 4 };
		Span<int> keyFrames = stackalloc int[4096];

		for ( var component = 0; component < 3; component++ )
		{
			Check( b, headers[component], counts[component] * 4 );
			for ( var n = 0; n < counts[component]; n++ )
			{
				var header = U32( b, headers[component] + 4 * n );
				var count = (int)(header & 0xFFF);
				var first = (int)(header >> 12);
				if ( count == 0 )
					throw new InvalidDataException( $"{Name( codec )}: track with no keys" );

				Check( b, keys[component] + first * keySize, count * keySize );
				Check( b, values[component] + first * valueSizes[component], count * valueSizes[component] );
				for ( var k = 0; k < count; k++ )
				{
					var at = keys[component] + (first + k) * keySize;
					keyFrames[k] = keySize == 1 ? b[at] : BinaryPrimitives.ReadUInt16LittleEndian( b[at..] );
				}

				var valueBase = values[component] + first * valueSizes[component];
				var cursor = 0;
				switch ( component )
				{
					case 0:
						r[n] = new Quaternion[frames];
						for ( var f = 0; f < frames; f++ )
						{
							var (k, x) = Locate( keyFrames[..count], f, ref cursor );
							var a = Quantized( b, valueBase + k * 8 );
							r[n][f] = x == 0 ? a : Nlerp( a, Quantized( b, valueBase + (k + 1) * 8 ), x );
						}
						break;
					case 1:
						t[n] = new Vector3[frames];
						for ( var f = 0; f < frames; f++ )
						{
							var (k, x) = Locate( keyFrames[..count], f, ref cursor );
							var a = Vec3( b, valueBase + k * 12 );
							t[n][f] = x == 0 ? a : Vector3.Lerp( a, Vec3( b, valueBase + (k + 1) * 12 ), x );
						}
						break;
					default:
						s[n] = new float[frames];
						for ( var f = 0; f < frames; f++ )
						{
							var (k, x) = Locate( keyFrames[..count], f, ref cursor );
							var a = F32( b, valueBase + k * 4 );
							s[n][f] = x == 0 ? a : a + (F32( b, valueBase + (k + 1) * 4 ) - a) * x;
						}
						break;
				}
			}
		}

		return new CodecTracks { Codec = codec, Rotations = r, Translations = t, Scales = s };
	}

	// Reach's curve codec: +0xC translation table, +0x10 scale table (both from the payload), +0x14 payload offset, +0x18 block size; the rotation table (a u32 per node, from the payload) opens the payload.
	// A track is u16, u16 key count, u8 flags (bit 0: a value per frame), u8, i16, then for translations offset xyz and scale, for scales offset and scale (value = scale * int16 / 32767 + offset).
	// A keyed track has its key count of frame steps (keys at 0 and their running sums), then values with tangent bytes between them (v0 t0 v1 ... vk), a nibble per component for each segment end.
	static CodecTracks Curves( ReadOnlySpan<byte> b, int rotated, int translated, int scaled, int frames )
	{
		var translationTable = (int)U32( b, 0xC );
		var scaleTable = (int)U32( b, 0x10 );
		var payload = (int)U32( b, 0x14 );
		var size = (int)U32( b, 0x18 );
		if ( size < 0x20 || size > b.Length )
			throw new InvalidDataException( $"curve: block size {size} in a {b.Length} byte block" );

		// A table's offset is junk when it has no nodes (0xFF in a few blocks).
		b = b[..size];
		Check( b, payload, rotated * 4 );
		if ( translated > 0 )
			Check( b, payload + translationTable, translated * 4 );
		if ( scaled > 0 )
			Check( b, payload + scaleTable, scaled * 4 );

		Span<float> value = stackalloc float[4];
		var r = new Quaternion[rotated][];
		for ( var n = 0; n < rotated; n++ )
		{
			r[n] = new Quaternion[frames];
			var track = new CurveTrack( b, payload + (int)U32( b, payload + n * 4 ), 8, 3, true, frames );
			for ( var f = 0; f < frames; f++ )
			{
				track.Next( b, value );
				r[n][f] = Quaternion.Normalize( new Quaternion( value[0], value[1], value[2], value[3] ) );
			}
		}

		var t = new Vector3[translated][];
		for ( var n = 0; n < translated; n++ )
		{
			t[n] = new Vector3[frames];
			var at = payload + (int)U32( b, payload + translationTable + n * 4 );
			var track = new CurveTrack( b, at, 24, 3, false, frames );
			var offset = Vec3( b, at + 8 );
			var scale = F32( b, at + 20 );
			for ( var f = 0; f < frames; f++ )
			{
				track.Next( b, value );
				t[n][f] = new Vector3( value[0], value[1], value[2] ) * scale + offset;
			}
		}

		var s = new float[scaled][];
		for ( var n = 0; n < scaled; n++ )
		{
			s[n] = new float[frames];
			var at = payload + (int)U32( b, payload + scaleTable + n * 4 );
			var track = new CurveTrack( b, at, 16, 1, false, frames );
			var offset = F32( b, at + 8 );
			var scale = F32( b, at + 12 );
			for ( var f = 0; f < frames; f++ )
			{
				track.Next( b, value );
				s[n][f] = value[0] * scale + offset;
			}
		}

		return new CodecTracks { Codec = Curve, Rotations = r, Translations = t, Scales = s };
	}

	// One curve track read frame by frame from the first: Stored is the int16s per value; a rotation's three become x, y, z, w, which its four tangent bytes cover.
	struct CurveTrack
	{
		readonly int _keys, _values, _keyCount, _stored, _stride;
		readonly bool _perFrame, _rotation;
		int _frame, _segment, _start, _end;

		public CurveTrack( ReadOnlySpan<byte> b, int at, int header, int stored, bool rotation, int frames )
		{
			Check( b, at, header );
			_keyCount = BinaryPrimitives.ReadUInt16LittleEndian( b[(at + 2)..] );
			_perFrame = (b[at + 4] & 1) != 0;
			_stored = stored;
			_rotation = rotation;
			_stride = stored * 2 + (rotation ? 4 : stored);
			_keys = at + header;
			_values = _perFrame ? _keys : _keys + _keyCount;
			if ( _perFrame )
				Check( b, _values, frames * stored * 2 );
			else
				Check( b, _keys, _keyCount + _keyCount * _stride + stored * 2 );
			_end = !_perFrame && _keyCount > 0 ? b[_keys] : 0;
		}

		// The value at the next frame.
		public void Next( ReadOnlySpan<byte> b, Span<float> value )
		{
			var frame = _frame++;
			if ( _perFrame )
			{
				Read( b, _values + frame * _stored * 2, value );
				return;
			}

			if ( _keyCount == 0 )
			{
				Read( b, _values, value );
				return;
			}

			// The segment holding the frame; past the last key the last segment holds its end value.
			while ( _segment + 1 < _keyCount && _end <= frame )
			{
				_start = _end;
				_end += b[_keys + ++_segment];
			}

			var at = _values + _segment * _stride;
			Span<float> next = stackalloc float[4];
			Read( b, at, value );
			Read( b, at + _stride, next );
			var x = _end > _start ? Math.Clamp( (float)(frame - _start) / (_end - _start), 0, 1 ) : 0;
			var tangents = at + _stored * 2;
			var count = _rotation ? 4 : _stored;
			for ( var c = 0; c < count; c++ )
			{
				int nibbles = b[tangents + c];
				var p0 = value[c];
				var p1 = next[c];
				value[c] = Hermite( x, p0, Tangent( nibbles >> 4, p0, p1 ), p1, Tangent( nibbles & 15, p0, p1 ) );
			}
		}

		readonly void Read( ReadOnlySpan<byte> b, int at, Span<float> value )
		{
			for ( var i = 0; i < _stored; i++ )
				value[i] = BinaryPrimitives.ReadInt16LittleEndian( b[(at + i * 2)..] ) / 32767f;
			if ( _rotation )
				CurveRotation( value );
		}

		// A nibble's tangent: the chord plus a signed adjustment, s = nibble - 7.
		static float Tangent( int nibble, float p0, float p1 )
		{
			var s = (nibble - 7) / 7f;
			return MathF.Abs( s ) * s * 0.3f + (p1 - p0);
		}

		static float Hermite( float t, float p0, float m0, float p1, float m1 )
		{
			var t2 = t * t;
			var t3 = t2 * t;
			return (2 * t3 - 3 * t2 + 1) * p0 + (t3 - 2 * t2 + t) * m0 + (3 * t2 - 2 * t3) * p1 + (t3 - t2) * m1;
		}
	}

	// A curve rotation from three int16s a, b, c (in q[0..2], already / 32767): z = sqrt(1 - a^2 - b^2) with c's sign, w = 2|c| - 1, and (a, b, z) scaled by sqrt(1 - w^2).
	static void CurveRotation( Span<float> q )
	{
		float a = q[0], b = q[1], c = q[2];
		var z = MathF.Sqrt( MathF.Max( 0, 1 - a * a - b * b ) );
		if ( c < 0 )
			z = -z;
		var w = MathF.Abs( c ) * 2 - 1;
		var s = MathF.Sqrt( MathF.Max( 0, 1 - w * w ) );
		q[0] = a * s;
		q[1] = b * s;
		q[2] = z * s;
		q[3] = w;
	}

	// The key at or before a frame and how far the frame is towards the next key (0 at a key, and outside the keys, which hold their value).
	static (int Key, float Fraction) Locate( ReadOnlySpan<int> keys, int frame, ref int k )
	{
		while ( k + 1 < keys.Length && keys[k + 1] <= frame )
			k++;

		if ( k + 1 >= keys.Length || keys[k] > frame || keys[k + 1] == keys[k] )
			return (k, 0);

		return (k, (float)(frame - keys[k]) / (keys[k + 1] - keys[k]));
	}

	// Linear interpolation the short way round, normalised.
	public static Quaternion Nlerp( Quaternion a, Quaternion b, float t )
	{
		if ( Quaternion.Dot( a, b ) < 0 )
			b = Quaternion.Negate( b );

		var q = Quaternion.Add( Quaternion.Multiply( a, 1 - t ), Quaternion.Multiply( b, t ) );
		var length = q.Length();
		return length > 1e-8f ? Quaternion.Multiply( q, 1 / length ) : a;
	}

	static void Check( ReadOnlySpan<byte> b, int offset, int length )
	{
		if ( offset < 0 || length < 0 || (long)offset + length > b.Length )
			throw new InvalidDataException( $"data at 0x{offset:X} (+{length}) is outside the {b.Length} byte block" );
	}

	static Quaternion Quantized( ReadOnlySpan<byte> b, int at ) => new(
		BinaryPrimitives.ReadInt16LittleEndian( b[at..] ) / 32767f,
		BinaryPrimitives.ReadInt16LittleEndian( b[(at + 2)..] ) / 32767f,
		BinaryPrimitives.ReadInt16LittleEndian( b[(at + 4)..] ) / 32767f,
		BinaryPrimitives.ReadInt16LittleEndian( b[(at + 6)..] ) / 32767f );

	static uint U32( ReadOnlySpan<byte> b, int at ) => BinaryPrimitives.ReadUInt32LittleEndian( b[at..] );
	static float F32( ReadOnlySpan<byte> b, int at ) => BinaryPrimitives.ReadSingleLittleEndian( b[at..] );
	static Vector3 Vec3( ReadOnlySpan<byte> b, int at ) => new( F32( b, at ), F32( b, at + 4 ), F32( b, at + 8 ) );
}
