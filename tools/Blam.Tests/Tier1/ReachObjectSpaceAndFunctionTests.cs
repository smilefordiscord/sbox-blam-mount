using System.Buffers.Binary;
using System.Numerics;
using Blam.Gen3.Tags;
using Xunit;

namespace Blam.Tests.Tier1;

// Reach's jmad extra slot 3 (object-space overlay nodes) and the 0x40 object functions' interpolation, on synthetic data.
public sealed class ReachObjectSpaceAndFunctionTests
{
	// Slot 3 as Reach lays it out: u8 count, i32 node list offset 0x4, i32 transform offset 0x8, then 0x20 per node per frame.
	static byte[] ObjectSpaceSlot( short[] nodes, (Quaternion Rotation, Vector3 Position)[][] frames )
	{
		var nodesAt = 12;
		var transformsAt = nodesAt + nodes.Length * 2;
		var frameCount = frames[0].Length;
		var bytes = new byte[transformsAt + nodes.Length * frameCount * 0x20];
		bytes[0] = (byte)nodes.Length;
		BinaryPrimitives.WriteInt32LittleEndian( bytes.AsSpan( 4 ), nodesAt );
		BinaryPrimitives.WriteInt32LittleEndian( bytes.AsSpan( 8 ), transformsAt );
		for ( var i = 0; i < nodes.Length; i++ )
		{
			BinaryPrimitives.WriteInt16LittleEndian( bytes.AsSpan( nodesAt + i * 2 ), nodes[i] );
			for ( var f = 0; f < frameCount; f++ )
			{
				var at = bytes.AsSpan( transformsAt + (i * frameCount + f) * 0x20 );
				var (q, p) = frames[i][f];
				float[] values = [q.X, q.Y, q.Z, q.W, p.X, p.Y, p.Z, 0];
				for ( var v = 0; v < values.Length; v++ )
					BinaryPrimitives.WriteSingleLittleEndian( at[(v * 4)..], values[v] );
			}
		}
		return bytes;
	}

	[Fact]
	public void ObjectSpaceSlotDecodesPerNodePerFrame()
	{
		var pitch = Quaternion.CreateFromAxisAngle( Vector3.UnitY, 0.5f );
		var bytes = ObjectSpaceSlot( [2, -1], [
			[(Quaternion.Identity, Vector3.Zero), (pitch * 2, new Vector3( -0.05f, 0.01f, -0.09f ))],
			[(Quaternion.Identity, Vector3.One), (Quaternion.Identity, Vector3.One)],
		] );

		var tracks = ObjectSpaceTrack.Decode( bytes, 2 );

		var track = Assert.Single( tracks );
		Assert.Equal( 2, track.Node );
		Assert.Equal( Quaternion.Identity, track.Rotations[0] );
		Assert.Equal( 1, track.Rotations[1].Length(), 5 );
		Assert.Equal( pitch.Y, track.Rotations[1].Y, 5 );
		Assert.Equal( new Vector3( -0.05f, 0.01f, -0.09f ), track.Translations[1] );
	}

	[Fact]
	public void ObjectSpaceSlotRejectsShortData()
	{
		var bytes = ObjectSpaceSlot( [1], [[(Quaternion.Identity, Vector3.Zero), (Quaternion.Identity, Vector3.Zero)]] );
		Assert.Empty( ObjectSpaceTrack.Decode( bytes, 3 ) );
		Assert.Empty( ObjectSpaceTrack.Decode( bytes.AsSpan( 0, 8 ), 2 ) );
	}

	[Fact]
	public void ObjectSpaceNodesReplaceTheirCodecTracks()
	{
		var animation = new GraphAnimation { Name = "combat:rifle:aim_still_down", FrameCount = 2, Type = AnimationType.Overlay };
		bool[][] none = [new bool[3], new bool[3], new bool[3]];
		var data = new AnimationData( animation, 3, none, none, null, null );
		data.ReadObjectSpace( ObjectSpaceSlot( [1], [[(Quaternion.Identity, Vector3.Zero), (Quaternion.Identity, Vector3.UnitX)]] ) );

		var track = Assert.Single( data.ObjectSpace );
		Assert.Equal( 1, track.Node );
		Assert.False( data.SetsRotation( 1 ) );
		Assert.False( data.SetsTranslation( 1 ) );
		Assert.Equal( Vector3.UnitX, track.Translations[1] );
	}

	static FunctionInterpolation Mode( int mode, float travel = 0, float acceleration = 0, float k = 0, float c = 0, float fraction = 0 ) => new( mode, travel, acceleration, k, c, fraction );

	[Fact]
	public void ConstantVelocityCoversOnePerTravelTime()
	{
		var step = Mode( 0, travel: 0.5f );
		Assert.Equal( 0.2f, step.Advance( 0, 0, 1, 0.1f ).Value, 5 );
		Assert.Equal( 1f, step.Advance( 0.9f, 0, 1, 0.1f ).Value, 5 );
		Assert.Equal( 0.8f, step.Advance( 1, 0, 0, 0.1f ).Value, 5 );
		Assert.Equal( 1f, Mode( 0 ).Advance( 0, 0, 1, 0.1f ).Value );
	}

	[Fact]
	public void LinearAccelerationSpeedsUpToItsTravelLimit()
	{
		var step = Mode( 1, travel: 1, acceleration: 2 );
		var (value, velocity) = step.Advance( 0, 0, 1, 0.25f );
		Assert.Equal( 0.5f, velocity, 5 );
		Assert.Equal( 0.125f, value, 5 );
		(value, velocity) = step.Advance( value, velocity, 1, 0.25f );
		Assert.Equal( 1f, velocity, 5 );
		Assert.Equal( 0.375f, value, 5 );
		(value, velocity) = step.Advance( value, velocity, 1, 0.25f );
		Assert.Equal( 1f, velocity, 5 );

		// Turning back starts from rest.
		Assert.Equal( -0.5f, step.Advance( 0.5f, 1, 0, 0.25f ).Velocity, 5 );
	}

	[Fact]
	public void FractionalCoversItsFractionEachTick()
	{
		var step = Mode( 3, fraction: 0.25f );
		Assert.Equal( 0.25f, step.Advance( 0, 0, 1, 1 / 30f ).Value, 4 );
		Assert.Equal( 1 - 0.75f * 0.75f, step.Advance( 0, 0, 1, 2 / 30f ).Value, 4 );
		Assert.Equal( 1f, Mode( 3, fraction: 1 ).Advance( 0, 0, 1, 1 / 30f ).Value );
	}

	[Fact]
	public void DampedSpringSettlesOnTheTarget()
	{
		var step = Mode( 2, k: 100, c: 20 );
		var (value, velocity) = (0f, 0f);
		for ( var i = 0; i < 90; i++ )
			(value, velocity) = step.Advance( value, velocity, 1, 1 / 30f );
		Assert.Equal( 1f, value, 2 );
	}

	[Fact]
	public void TwoElementsRiseByTheFirstAndFallByTheSecond()
	{
		// Reach's night vision: on over 1 s, off at once.
		var functions = new ObjectFunctionSet( [
			new ObjectFunctionSet.Function( 0, "night_vision", "nightvision_activate", "", 0, Gen3Function.Empty, "" ) { Interpolation = [Mode( 0, travel: 1 ), Mode( 0 )] },
		] );
		var on = 0f;
		float? Input( string name ) => name == "night_vision" ? on : null;
		var state = new ObjectFunctionInterpolation();

		Assert.Equal( (0f, false), functions.Evaluate( "nightvision_activate", Input, state ) );
		on = 1;
		state.Time = 0.25;
		Assert.Equal( 0.25f, functions.Evaluate( "nightvision_activate", Input, state ).Value, 5 );
		Assert.Equal( 0.25f, functions.Value( "nightvision_activate", Input, state ), 5 );
		state.Time = 0.5;
		Assert.Equal( (0.5f, true), functions.Evaluate( "nightvision_activate", Input, state ) );
		on = 0;
		state.Time = 0.55;
		Assert.Equal( (0f, false), functions.Evaluate( "nightvision_activate", Input, state ) );

		// Without a state the function is evaluated as before.
		on = 1;
		Assert.Equal( (1f, true), functions.Evaluate( "nightvision_activate", Input ) );
	}

	[Fact]
	public void OneElementEasesBothWays()
	{
		var functions = new ObjectFunctionSet( [
			new ObjectFunctionSet.Function( 0, "heat", "auto_venting", "", 0, Gen3Function.Empty, "" ) { Interpolation = [Mode( 0, travel: 2 )] },
		] );
		var heat = 1f;
		float? Input( string name ) => name == "heat" ? heat : null;
		var state = new ObjectFunctionInterpolation();
		Assert.Equal( 1f, functions.Value( "auto_venting", Input, state ) );
		heat = 0;
		state.Time = 1;
		Assert.Equal( 0.5f, functions.Value( "auto_venting", Input, state ), 5 );
	}
}
