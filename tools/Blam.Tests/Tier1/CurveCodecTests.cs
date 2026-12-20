using System.Buffers.Binary;
using System.Numerics;
using Blam.Halo1.Tags;
using Blam.Halo3;
using Blam.Halo3.Tags;
using Xunit;

namespace Blam.Tests.Tier1;

// Reach's curve codec (9) on hand-built blocks: keyed rotations, a value-per-frame translation, a keyed scale with uneven tangents, and empty tables with junk offsets.
public sealed class CurveCodecTests
{
	const float Half = 0.70710677f;

	// Rotation ints for a quaternion with x = a * s, z = +sqrt(1 - a^2) * s (b = 0), w = 2|c| - 1.
	static readonly byte[] Identity = Shorts( 0, 0, 32767 );
	static readonly byte[] QuarterTurnZ = Shorts( 0, 0, Int( (1 + Half) / 2 ) );
	static readonly byte[] QuarterTurnX = Shorts( 32767, 0, Int( (1 + Half) / 2 ) );

	static int Int( float v ) => (int)MathF.Round( v * 32767 );

	[Fact]
	public void DecodesKeyedFullFrameAndScaleTracks()
	{
		var block = new CurveBlock( rotated: 1, translated: 1, scaled: 1 );

		// Keys at 0, 2, 4; tangent nibbles 7 make each segment a straight line.
		block.Rotation( Track( keyCount: 2, perFrame: false ), [2, 2], [.. Identity, 0x77, 0x77, 0x77, 0x77, .. QuarterTurnZ, 0x77, 0x77, 0x77, 0x77, .. QuarterTurnX] );

		// One value per frame: value = scale * int / 32767 + offset.
		var translation = new List<byte>();
		for ( var f = 0; f < 5; f++ )
			translation.AddRange( Shorts( f * 1000, -f * 1000, 32767 ) );
		block.Translation( Track( keyCount: 0, perFrame: true ), new Vector3( 1, 2, 3 ), 0.5f, translation.ToArray() );

		// One segment from 0 to 0.5 over frames 0-4, start tangent nibble 15, end tangent nibble 0.
		block.Scale( Track( keyCount: 1, perFrame: false ), offset: 1, scale: 2, [4], [.. Shorts( 0 ), 0xF0, .. Shorts( 16384 )] );

		var tracks = AnimationCodecs.Decode( block.Build(), 5 );
		Assert.Equal( AnimationCodecs.Curve, tracks.Codec );

		var r = tracks.Rotations[0];
		AssertRotation( Quaternion.Identity, r[0] );
		AssertRotation( Quaternion.Normalize( new Quaternion( 0, 0, Half / 2, (1 + Half) / 2 ) ), r[1] );
		AssertRotation( new Quaternion( 0, 0, Half, Half ), r[2] );
		AssertRotation( new Quaternion( Half, 0, 0, Half ), r[4] );

		for ( var f = 0; f < 5; f++ )
		{
			var expected = new Vector3( f * 1000 / 32767f, -f * 1000 / 32767f, 1 ) * 0.5f + new Vector3( 1, 2, 3 );
			Assert.True( Vector3.Distance( expected, tracks.Translations[0][f] ) < 1e-5f, $"frame {f}: {tracks.Translations[0][f]} vs {expected}" );
		}

		var end = 16384 / 32767f;
		var m0 = MathF.Abs( 8 / 7f ) * (8 / 7f) * 0.3f + end;
		var m1 = -1 * 0.3f + end;
		for ( var f = 0; f < 5; f++ )
		{
			var t = f / 4f;
			var h = (2 * t * t * t - 3 * t * t + 1) * 0 + (t * t * t - 2 * t * t + t) * m0 + (3 * t * t - 2 * t * t * t) * end + (t * t * t - t * t) * m1;
			Assert.Equal( h * 2 + 1, tracks.Scales[0][f], 5 );
		}
	}

	[Fact]
	public void IgnoresTableOffsetsOfEmptyTables()
	{
		var block = new CurveBlock( rotated: 1, translated: 0, scaled: 0 ) { TranslationTable = 0xFF, ScaleTable = 0xFF };
		block.Rotation( Track( keyCount: 0, perFrame: true ), [], [.. Identity, .. QuarterTurnZ] );

		var tracks = AnimationCodecs.Decode( block.Build(), 2 );
		AssertRotation( Quaternion.Identity, tracks.Rotations[0][0] );
		AssertRotation( new Quaternion( 0, 0, Half, Half ), tracks.Rotations[0][1] );
		Assert.Empty( tracks.Translations );
		Assert.Empty( tracks.Scales );
	}

	[Fact]
	public void RejectsTracksPastTheBlock()
	{
		var block = new CurveBlock( rotated: 1, translated: 0, scaled: 0 );
		block.Rotation( Track( keyCount: 3, perFrame: false ), [1, 1, 1], [.. Identity] );
		Assert.Throws<InvalidDataException>( () => AnimationCodecs.Decode( block.Build(), 4 ) );
	}

	[Fact]
	public void RejectsNanRotationInAnimationData()
	{
		var animation = new GraphAnimation { Name = "nan_test", FrameCount = 1, NodeCount = 1 };
		bool[][] none = [[false], [false], [false]];
		bool[][] rot = [[true], [false], [false]];
		var tracks = new CodecTracks { Codec = AnimationCodecs.Curve, Rotations = [[Quaternion.Normalize( default )]], Translations = [], Scales = [] };
		Assert.Throws<InvalidDataException>( () => new AnimationData( animation, 1, rot, none, tracks, null ) );
	}

	[Fact]
	public void DecodesFrameInfoType4RodriguesMovement()
	{
		var animation = new GraphAnimation { Name = "trick", FrameCount = 2, NodeCount = 0 };
		bool[][] empty = [[], [], []];
		var data = new AnimationData( animation, 0, empty, empty, null, null );

		// Two 24-byte frames: pitch-up backflip (-Y) and zero rotation.
		var raw = new byte[48];
		float[] values = [1.5f, -0.25f, 0.5f, 0f, -MathF.PI / 2, 0f, 2f, 0f, 0f, 0f, 0f, 0f];
		for ( var i = 0; i < values.Length; i++ )
			BinaryPrimitives.WriteSingleLittleEndian( raw.AsSpan( i * 4 ), values[i] );

		data.ReadMovement( raw, AnimationFrameInfoType.DxDyDzDangleAxis );
		Assert.Equal( 2, data.Movement.Length );
		Assert.Equal( new Vector3( 1.5f, -0.25f, 0.5f ), data.Movement[0].Translation );
		Assert.Equal( new Vector3( 0, -MathF.PI / 2, 0 ), data.Movement[0].Rotation );
		AssertRotation( Quaternion.CreateFromAxisAngle( -Vector3.UnitY, MathF.PI / 2 ), data.Movement[0].DeltaRotation() );
		AssertRotation( Quaternion.Identity, data.Movement[1].DeltaRotation() );

		// Types 2-3 still populate Yaw and (0, 0, yaw) consistently.
		var yawOnly = new AnimationFrameInfo( new Vector3( 1, 2, 3 ), MathF.PI / 2 );
		Assert.Equal( MathF.PI / 2, yawOnly.Yaw );
		Assert.Equal( new Vector3( 0, 0, MathF.PI / 2 ), yawOnly.Rotation );
		AssertRotation( Quaternion.CreateFromAxisAngle( Vector3.UnitZ, MathF.PI / 2 ), yawOnly.DeltaRotation() );
	}

	static void AssertRotation( Quaternion expected, Quaternion actual )
	{
		var dot = MathF.Abs( Quaternion.Dot( expected, actual ) );
		Assert.True( dot > 0.99999f, $"{actual} is not {expected}" );
		Assert.Equal( 1, actual.Length(), 5 );
	}

	static byte[] Track( int keyCount, bool perFrame ) => [0, 0, (byte)keyCount, (byte)(keyCount >> 8), (byte)(perFrame ? 1 : 0), 0, 0, 0];

	static byte[] Shorts( params int[] values ) => values.SelectMany( v => BitConverter.GetBytes( (short)v ) ).ToArray();

	// A curve block: the 0x20 byte header, the payload's three offset tables, then each track 4-byte aligned.
	sealed class CurveBlock( int rotated, int translated, int scaled )
	{
		readonly List<byte[]> _rotations = [], _translations = [], _scales = [];

		public int? TranslationTable { get; init; }
		public int? ScaleTable { get; init; }

		public void Rotation( byte[] header, byte[] keys, byte[] values ) => _rotations.Add( [.. header, .. keys, .. values] );

		public void Translation( byte[] header, Vector3 offset, float scale, byte[] values ) =>
			_translations.Add( [.. header, .. Floats( offset.X, offset.Y, offset.Z, scale ), .. values] );

		public void Scale( byte[] header, float offset, float scale, byte[] keys, byte[] values ) => _scales.Add( [.. header, .. Floats( offset, scale ), .. keys, .. values] );

		static byte[] Floats( params float[] values ) => values.SelectMany( v => BitConverter.GetBytes( v ) ).ToArray();

		public byte[] Build()
		{
			var tables = (rotated + translated + scaled) * 4;
			var payload = new List<byte>( new byte[tables] );
			var offsets = new List<int>();
			foreach ( var track in _rotations.Concat( _translations ).Concat( _scales ) )
			{
				while ( payload.Count % 4 != 0 )
					payload.Add( 0 );
				offsets.Add( payload.Count );
				payload.AddRange( track );
			}
			while ( payload.Count % 4 != 0 )
				payload.Add( 0 );

			var bytes = payload.ToArray();
			for ( var i = 0; i < offsets.Count; i++ )
				BitConverter.GetBytes( offsets[i] ).CopyTo( bytes, i * 4 );

			var header = new byte[0x20];
			header[0] = AnimationCodecs.Curve;
			header[1] = (byte)rotated;
			header[2] = (byte)translated;
			header[3] = (byte)scaled;
			BitConverter.GetBytes( TranslationTable ?? rotated * 4 ).CopyTo( header, 0xC );
			BitConverter.GetBytes( ScaleTable ?? (rotated + translated) * 4 ).CopyTo( header, 0x10 );
			BitConverter.GetBytes( 0x20 ).CopyTo( header, 0x14 );
			BitConverter.GetBytes( 0x20 + bytes.Length ).CopyTo( header, 0x18 );
			return [.. header, .. bytes];
		}
	}
}
