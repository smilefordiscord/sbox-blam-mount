using System.Buffers.Binary;
using System.Numerics;
using Blam.Halo3.Tags;
using Xunit;

namespace Blam.Tests.Tier1;

// Tier 1 tests (synthetic inputs, engine-free) for Halo 3 trigger volumes, cutscene flags, zone-set BSP mask switching, and beam/contrail tag parsing.
public sealed class ScriptHostAndZoneSetTests
{
	[Fact]
	public void TriggerVolumeFromBytesParsesAndTestsOrientedBox()
	{
		var buf = new byte[ScenarioTriggerVolume.Size];
		BinaryPrimitives.WriteInt16LittleEndian( buf.AsSpan( 0x4, 2 ), 7 );
		BinaryPrimitives.WriteInt16LittleEndian( buf.AsSpan( 0x6, 2 ), 2 );
		// Forward = (0, 1, 0), Up = (0, 0, 1) => Left = Up x Forward = (-1, 0, 0).
		WriteVec3( buf, 0xC, new Vector3( 0, 1, 0 ) );
		WriteVec3( buf, 0x18, new Vector3( 0, 0, 1 ) );
		WriteVec3( buf, 0x24, new Vector3( 10, 20, 5 ) );
		WriteVec3( buf, 0x30, new Vector3( 4, 6, 3 ) );

		var volume = ScenarioTriggerVolume.FromBytes( buf, "tv_rotated", "root" );
		Assert.Equal( "tv_rotated", volume.Name );
		Assert.Equal( 7, volume.ObjectNameIndex );
		Assert.Equal( 2, volume.NodeIndex );
		Assert.Equal( "root", volume.NodeName );

		// Point at f=2 (y=22), l=3 (x=7), u=1.5 (z=6.5) is inside.
		Assert.True( volume.Contains( new Vector3( 7, 22, 6.5f ) ) );
		// Origin corner and far corner are on the boundary (inside).
		Assert.True( volume.Contains( new Vector3( 10, 20, 5 ) ) );
		Assert.True( volume.Contains( new Vector3( 4, 24, 8 ) ) );
		// Past forward (+Y > 24), past left (-X < 4), or below origin (Z < 5) are outside.
		Assert.False( volume.Contains( new Vector3( 7, 24.1f, 6.5f ) ) );
		Assert.False( volume.Contains( new Vector3( 3.9f, 22, 6.5f ) ) );
		Assert.False( volume.Contains( new Vector3( 10.1f, 22, 6.5f ) ) );
		Assert.False( volume.Contains( new Vector3( 7, 22, 4.9f ) ) );
	}

	[Fact]
	public void CutsceneFlagFromBytesComputesOrthonormalForwardAndUp()
	{
		var buf = new byte[ScenarioCutsceneFlag.Size];
		WriteVec3( buf, 0x4, new Vector3( 1.5f, -2.5f, 3.0f ) );
		BinaryPrimitives.WriteSingleLittleEndian( buf.AsSpan( 0x10, 4 ), MathF.PI * 0.5f );
		BinaryPrimitives.WriteSingleLittleEndian( buf.AsSpan( 0x14, 4 ), MathF.PI * 0.25f );

		var flag = ScenarioCutsceneFlag.FromBytes( buf, "fx_explosion_flag" );
		Assert.Equal( "fx_explosion_flag", flag.Name );
		Assert.Equal( new Vector3( 1.5f, -2.5f, 3.0f ), flag.Position );

		var forward = flag.Forward;
		var up = flag.Up;
		Assert.InRange( forward.Length(), 0.9999f, 1.0001f );
		Assert.InRange( up.Length(), 0.9999f, 1.0001f );
		Assert.InRange( Vector3.Dot( forward, up ), -1e-4f, 1e-4f );
		// At yaw = +90 deg, pitch = +45 deg: Forward = (0, cos45, sin45), Up = (0, -sin45, cos45).
		var halfSqrt2 = MathF.Sqrt( 0.5f );
		Assert.InRange( forward.X, -1e-4f, 1e-4f );
		Assert.InRange( forward.Y, halfSqrt2 - 1e-4f, halfSqrt2 + 1e-4f );
		Assert.InRange( forward.Z, halfSqrt2 - 1e-4f, halfSqrt2 + 1e-4f );
		Assert.InRange( up.Z, halfSqrt2 - 1e-4f, halfSqrt2 + 1e-4f );
	}

	[Fact]
	public void ZoneSetSwitchVolumeFromBytesParsesIndicesAndResolvesTriggerVolume()
	{
		var tv0 = AxisBox( "begin_zone_set:set_b", new Vector3( 10, 0, 0 ), new Vector3( 2, 4, 4 ) );
		var tv1 = AxisBox( "zone_set:set_b", new Vector3( 14, 0, 0 ), new Vector3( 2, 4, 4 ) );
		var volumes = new[] { tv0, tv1 };

		var raw = new byte[ZoneSetSwitchVolume.Size];
		BinaryPrimitives.WriteUInt16LittleEndian( raw.AsSpan( 0x0, 2 ), 1 );
		BinaryPrimitives.WriteInt16LittleEndian( raw.AsSpan( 0x2, 2 ), 1 );
		BinaryPrimitives.WriteInt16LittleEndian( raw.AsSpan( 0x4, 2 ), 0 );
		BinaryPrimitives.WriteInt16LittleEndian( raw.AsSpan( 0x6, 2 ), -1 );

		var sw = ZoneSetSwitchVolume.FromBytes( raw, volumes );
		Assert.Equal( (ushort)1, sw.Flags );
		Assert.Equal( 1, sw.BeginZoneSet );
		Assert.Equal( 0, sw.TriggerVolumeIndex );
		Assert.Equal( -1, sw.CommitZoneSet );
		Assert.Same( tv0, sw.Volume );
	}

	[Fact]
	public void ZoneSetEvaluatorNoOpsOnSingleBspMultiplayerMap()
	{
		var zoneSets = new[] { new ScenarioZoneSet( 0, "levels\\multi\\guardian\\guardian", 0b1u ) };
		var evaluator = new ZoneSetSwitchEvaluator( zoneSets, Array.Empty<ZoneSetSwitchVolume>(), _ => 0b1u );

		var mask = evaluator.Evaluate( Vector3.Zero, availableBspsMask: 0b1u );
		Assert.Equal( 0u, mask );
		Assert.True( ZoneSetSwitchEvaluator.IsBspShown( mask, 0 ) );
		Assert.True( ZoneSetSwitchEvaluator.IsBspShown( mask, 5 ) );
	}

	[Fact]
	public void ZoneSetEvaluatorSwitchesAcrossBeginCommitDebounceFallbackAndOutside()
	{
		// Three campaign zone sets over 4 BSPs (0..3):
		// set_a = {0, 1}, set_b = {1, 2}, set_c = {2, 3}.
		var zoneSets = new[]
		{
			new ScenarioZoneSet( 0, "set_a", 0b0011u ),
			new ScenarioZoneSet( 1, "set_b", 0b0110u ),
			new ScenarioZoneSet( 2, "set_c", 0b1100u ),
		};

		var beginB = AxisBox( "begin_zone_set:set_b", new Vector3( 10, -2, 0 ), new Vector3( 2, 4, 4 ) );
		var commitB = AxisBox( "zone_set:set_b", new Vector3( 14, -2, 0 ), new Vector3( 2, 4, 4 ) );
		var switches = new[]
		{
			new ZoneSetSwitchVolume( 0, BeginZoneSet: 1, TriggerVolumeIndex: 0, CommitZoneSet: -1, Volume: beginB ),
			new ZoneSetSwitchVolume( 0, BeginZoneSet: -1, TriggerVolumeIndex: 1, CommitZoneSet: 1, Volume: commitB ),
		};

		// BSP cluster bounds along X: BSP 0 [0..12], BSP 1 [8..20], BSP 2 [16..30], BSP 3 [28..40].
		uint Containing( Vector3 p )
		{
			if ( p.Y < -5 || p.Y > 5 || p.Z < 0 || p.Z > 10 )
				return 0;
			uint mask = 0;
			if ( p.X >= 0 && p.X <= 12 ) mask |= 1u << 0;
			if ( p.X >= 8 && p.X <= 20 ) mask |= 1u << 1;
			if ( p.X >= 16 && p.X <= 30 ) mask |= 1u << 2;
			if ( p.X >= 28 && p.X <= 40 ) mask |= 1u << 3;
			return mask;
		}

		const uint allAvailable = 0b1111u;
		var evaluator = new ZoneSetSwitchEvaluator( zoneSets, switches, Containing );

		// 1. Spawn in BSP 0 -> selects set_a ({0, 1}).
		var m0 = evaluator.Evaluate( new Vector3( 4, 0, 2 ), allAvailable );
		Assert.Equal( 0b0011u, m0 );
		Assert.Equal( 0, evaluator.ActiveZoneSetIndex );
		Assert.True( ZoneSetSwitchEvaluator.IsBspShown( m0, 0 ) );
		Assert.True( ZoneSetSwitchEvaluator.IsBspShown( m0, 1 ) );
		Assert.False( ZoneSetSwitchEvaluator.IsBspShown( m0, 2 ) );

		// 2. Enter begin_zone_set:set_b -> preloads union of set_a | set_b = {0, 1, 2}.
		var mBegin = evaluator.Evaluate( new Vector3( 11, 0, 2 ), allAvailable );
		Assert.Equal( 0b0111u, mBegin );
		Assert.True( ZoneSetSwitchEvaluator.IsBspShown( mBegin, 0 ) );
		Assert.True( ZoneSetSwitchEvaluator.IsBspShown( mBegin, 2 ) );

		// 3. Walk out of begin into commit zone_set:set_b -> commits strictly to set_b ({1, 2}), hiding BSP 0.
		var mCommit = evaluator.Evaluate( new Vector3( 15, 0, 2 ), allAvailable );
		Assert.Equal( 0b0110u, mCommit );
		Assert.Equal( 1, evaluator.ActiveZoneSetIndex );
		Assert.False( ZoneSetSwitchEvaluator.IsBspShown( mCommit, 0 ) );
		Assert.True( ZoneSetSwitchEvaluator.IsBspShown( mCommit, 1 ) );
		Assert.True( ZoneSetSwitchEvaluator.IsBspShown( mCommit, 2 ) );

		// 4. Staying inside commit volume keeps set_b stably (debounced).
		Assert.Equal( 0b0110u, evaluator.Evaluate( new Vector3( 15.5f, 0, 2 ), allAvailable ) );

		// 5. Teleport/noclip into BSP 3 -> falls back to set_c ({2, 3}).
		var mTeleport = evaluator.Evaluate( new Vector3( 35, 0, 2 ), allAvailable );
		Assert.Equal( 0b1100u, mTeleport );
		Assert.Equal( 2, evaluator.ActiveZoneSetIndex );
		Assert.False( ZoneSetSwitchEvaluator.IsBspShown( mTeleport, 1 ) );
		Assert.True( ZoneSetSwitchEvaluator.IsBspShown( mTeleport, 3 ) );

		// 6. Fly outside every BSP (e.g. editor camera) -> returns 0 (show all BSPs).
		Assert.Equal( 0u, evaluator.Evaluate( new Vector3( 500, 500, 500 ), allAvailable ) );
	}

	[Fact]
	public void BeamSystemFromBytesParsesLayoutAndEvaluatesProperties()
	{
		var buf = new byte[BeamSystem.Size];
		BinaryPrimitives.WriteUInt16LittleEndian( buf.AsSpan( 0x44, 2 ), 0x1 ); // DoubleSided
		buf[0x46] = (byte)BeamProfileShape.Cross;
		buf[0x47] = 6;
		WriteVec2( buf, 0x48, new Vector2( 2.0f, 1.0f ) ); // UvTiling
		WriteVec2( buf, 0x50, new Vector2( -1.5f, 0.25f ) ); // UvScrolling
		BinaryPrimitives.WriteSingleLittleEndian( buf.AsSpan( 0x58, 4 ), 0.5f ); // OriginFadeRange
		BinaryPrimitives.WriteSingleLittleEndian( buf.AsSpan( 0x5C, 4 ), 0.1f ); // OriginFadeCutoff
		BinaryPrimitives.WriteSingleLittleEndian( buf.AsSpan( 0x60, 4 ), 15f ); // EdgeFadeRange
		BinaryPrimitives.WriteSingleLittleEndian( buf.AsSpan( 0x64, 4 ), 5f ); // EdgeFadeCutoff
		WriteVec2( buf, 0xE8, new Vector2( -0.2f, 0.1f ) ); // ProfileOffsetStart
		WriteVec2( buf, 0xF0, new Vector2( 0.2f, -0.1f ) ); // ProfileOffsetEnd
		BinaryPrimitives.WriteInt32LittleEndian( buf.AsSpan( 0x1E0, 4 ), 24 ); // MaxProfileCount

		// Property headers: input variable at +0, range +1, modifier +2, modifier input +3.
		buf[0x68] = (byte)BeamInput.BeamAge; // Length
		buf[0xA8] = (byte)BeamInput.BeamAge; // ProfileDensity
		buf[0x118] = (byte)BeamInput.ProfilePosition; // ProfileThickness
		buf[0x138] = (byte)BeamInput.ProfilePosition; // ProfileColor
		buf[0x158] = (byte)BeamInput.ProfilePosition; // ProfileAlpha
		buf[0x1B8] = (byte)BeamInput.BeamAge; // ProfileIntensity

		var blobs = new Dictionary<int, byte[]>
		{
			[0x68] = ConstantScalarBlob( 12.5f ),
			[0xA8] = ConstantScalarBlob( 4.0f ),
			[0x118] = IdentityScalarBlob( 0.2f, 0.6f ),
			[0x138] = ConstantColorBlob( 0xFF3366CC ),
			[0x158] = ConstantScalarBlob( 0.8f ),
			[0x1B8] = ConstantScalarBlob( 2.5f ),
		};

		var options = new Dictionary<string, string> { ["blend_mode"] = "additive", ["fog"] = "on" };
		var beam = BeamSystem.FromBytes( buf, off => blobs.GetValueOrDefault( off ), "sentinel_beam", options );

		Assert.Equal( "sentinel_beam", beam.Name );
		Assert.True( beam.DoubleSided );
		Assert.Equal( BeamProfileShape.Cross, beam.ProfileShape );
		Assert.Equal( 6, beam.NGonSides );
		Assert.Equal( new Vector2( 2.0f, 1.0f ), beam.UvTiling );
		Assert.Equal( new Vector2( -1.5f, 0.25f ), beam.UvScrolling );
		Assert.Equal( 0.5f, beam.OriginFadeRange );
		Assert.Equal( 0.1f, beam.OriginFadeCutoff );
		Assert.Equal( 15f, beam.EdgeFadeRange );
		Assert.Equal( 5f, beam.EdgeFadeCutoff );
		Assert.Equal( new Vector2( -0.2f, 0.1f ), beam.ProfileOffsetStart );
		Assert.Equal( new Vector2( 0.2f, -0.1f ), beam.ProfileOffsetEnd );
		Assert.Equal( 24, beam.MaxProfileCount );
		Assert.Equal( "additive", beam.Option( "blend_mode" ) );
		Assert.Equal( "on", beam.Option( "fog" ) );

		var inputs = new float[12];
		inputs[(int)BeamInput.ProfilePosition] = 0.5f;
		Assert.Equal( 12.5f, beam.Length.Evaluate( inputs ), 3 );
		Assert.Equal( 4.0f, beam.ProfileDensity.Evaluate( inputs ), 3 );
		Assert.Equal( 0.4f, beam.ProfileThickness.Evaluate( inputs ), 3 );
		Assert.Equal( 0.8f, beam.ProfileAlpha.Evaluate( inputs ), 3 );
		Assert.Equal( 2.5f, beam.ProfileIntensity.Evaluate( inputs ), 3 );

		var color = beam.ProfileColor.EvaluateColor( inputs );
		Assert.InRange( color.X, 0x33 / 255f - 0.005f, 0x33 / 255f + 0.005f );
		Assert.InRange( color.Y, 0x66 / 255f - 0.005f, 0x66 / 255f + 0.005f );
		Assert.InRange( color.Z, 0xCC / 255f - 0.005f, 0xCC / 255f + 0.005f );
	}

	[Fact]
	public void ContrailSystemFromBytesParsesLayoutLodAndProperties()
	{
		var buf = new byte[ContrailSystem.Size];
		BinaryPrimitives.WriteSingleLittleEndian( buf.AsSpan( 0x4, 4 ), 0.3f ); // OriginFadeRange
		BinaryPrimitives.WriteSingleLittleEndian( buf.AsSpan( 0x8, 4 ), 0.05f ); // OriginFadeCutoff
		BinaryPrimitives.WriteSingleLittleEndian( buf.AsSpan( 0xC, 4 ), 10f ); // EdgeFadeRange
		BinaryPrimitives.WriteSingleLittleEndian( buf.AsSpan( 0x10, 4 ), 2f ); // EdgeFadeCutoff
		BinaryPrimitives.WriteSingleLittleEndian( buf.AsSpan( 0x14, 4 ), 2f ); // LodIn
		BinaryPrimitives.WriteSingleLittleEndian( buf.AsSpan( 0x18, 4 ), 2f ); // LodFeatherIn
		BinaryPrimitives.WriteSingleLittleEndian( buf.AsSpan( 0x1C, 4 ), 50f ); // LodOut
		BinaryPrimitives.WriteSingleLittleEndian( buf.AsSpan( 0x20, 4 ), 10f ); // LodFeatherOut
		WriteVec3( buf, 0x84, new Vector3( 0, 0, -1 ) ); // SelfAccelerationStart
		WriteVec3( buf, 0x90, new Vector3( 0, 0, 2 ) ); // SelfAccelerationEnd
		BinaryPrimitives.WriteUInt16LittleEndian( buf.AsSpan( 0x12C, 2 ), 0x2 | 0x4 | 0x8 ); // DoubleSided | OpacityFromScaleA | RandomUOffset
		buf[0x12E] = (byte)BeamProfileShape.NGon;
		buf[0x12F] = 5;
		WriteVec2( buf, 0x170, new Vector2( 0.5f, 1.0f ) ); // UvTiling
		WriteVec2( buf, 0x178, new Vector2( 0.0f, -0.5f ) ); // UvScrolling

		buf[0x24] = (byte)ContrailInput.ContrailAge; // EmissionRate
		buf[0x44] = (byte)ContrailInput.ContrailAge; // ProfileLifespan
		buf[0x9C] = (byte)ContrailInput.ProfileAge; // ProfileSize
		buf[0x180] = (byte)ContrailInput.ProfileAge; // ProfileColor
		buf[0x1A0] = (byte)ContrailInput.ProfileAge; // ProfileAlpha
		buf[0x220] = (byte)ContrailInput.ProfileAge; // ProfileIntensity

		var blobs = new Dictionary<int, byte[]>
		{
			[0x24] = ConstantScalarBlob( 60f ),
			[0x44] = ConstantScalarBlob( 0.75f ),
			[0x9C] = IdentityScalarBlob( 0.3f, 0.05f ),
			[0x180] = ConstantColorBlob( 0xFF00FF80 ),
			[0x1A0] = IdentityScalarBlob( 1.0f, 0.0f ),
			[0x220] = ConstantScalarBlob( 1.5f ),
		};

		var contrail = ContrailSystem.FromBytes( buf, off => blobs.GetValueOrDefault( off ), "plasma_trail" );
		Assert.Equal( "plasma_trail", contrail.Name );
		Assert.True( contrail.DoubleSided );
		Assert.True( contrail.OpacityFromScaleA );
		Assert.True( contrail.RandomUOffset );
		Assert.False( contrail.RandomVOffset );
		Assert.Equal( BeamProfileShape.NGon, contrail.ProfileShape );
		Assert.Equal( 5, contrail.NGonSides );
		Assert.Equal( new Vector3( 0, 0, -1 ), contrail.SelfAccelerationStart );
		Assert.Equal( new Vector3( 0, 0, 2 ), contrail.SelfAccelerationEnd );
		Assert.Equal( new Vector2( 0.5f, 1.0f ), contrail.UvTiling );
		Assert.Equal( new Vector2( 0.0f, -0.5f ), contrail.UvScrolling );

		// LOD curve checks: <=2 -> 0, 3 -> 0.5, 20 -> 1, 45 -> 0.5, >=50 -> 0.
		Assert.Equal( 0f, contrail.LodAt( 1.5f ), 3 );
		Assert.Equal( 0.5f, contrail.LodAt( 3f ), 3 );
		Assert.Equal( 1f, contrail.LodAt( 20f ), 3 );
		Assert.Equal( 0.5f, contrail.LodAt( 45f ), 3 );
		Assert.Equal( 0f, contrail.LodAt( 55f ), 3 );

		var inputs = new float[16];
		inputs[(int)ContrailInput.ProfileAge] = 0.5f;
		Assert.Equal( 60f, contrail.EmissionRate.Evaluate( inputs ), 3 );
		Assert.Equal( 0.75f, contrail.ProfileLifespan.Evaluate( inputs ), 3 );
		Assert.Equal( 0.175f, contrail.ProfileSize.Evaluate( inputs ), 3 );
		Assert.Equal( 0.5f, contrail.ProfileAlpha.Evaluate( inputs ), 3 );
		Assert.Equal( 1.5f, contrail.ProfileIntensity.Evaluate( inputs ), 3 );
		var color = contrail.ProfileColor.EvaluateColor( inputs );
		Assert.InRange( color.X, -0.005f, 0.005f );
		Assert.InRange( color.Y, 0.995f, 1.005f );
		Assert.InRange( color.Z, 0x80 / 255f - 0.005f, 0x80 / 255f + 0.005f );
	}

	static ScenarioTriggerVolume AxisBox( string name, Vector3 position, Vector3 extents ) =>
		new( name, -1, -1, "", Vector3.UnitX, Vector3.UnitZ, position, extents );

	static void WriteVec2( byte[] buf, int offset, Vector2 v )
	{
		BinaryPrimitives.WriteSingleLittleEndian( buf.AsSpan( offset, 4 ), v.X );
		BinaryPrimitives.WriteSingleLittleEndian( buf.AsSpan( offset + 4, 4 ), v.Y );
	}

	static void WriteVec3( byte[] buf, int offset, Vector3 v )
	{
		BinaryPrimitives.WriteSingleLittleEndian( buf.AsSpan( offset, 4 ), v.X );
		BinaryPrimitives.WriteSingleLittleEndian( buf.AsSpan( offset + 4, 4 ), v.Y );
		BinaryPrimitives.WriteSingleLittleEndian( buf.AsSpan( offset + 8, 4 ), v.Z );
	}

	static byte[] ConstantScalarBlob( float value )
	{
		var blob = new byte[0x20];
		blob[0] = Halo3Function.Constant;
		BinaryPrimitives.WriteSingleLittleEndian( blob.AsSpan( 0x4, 4 ), value );
		BinaryPrimitives.WriteSingleLittleEndian( blob.AsSpan( 0x8, 4 ), value );
		return blob;
	}

	static byte[] IdentityScalarBlob( float min, float max )
	{
		var blob = new byte[0x20];
		blob[0] = Halo3Function.Identity;
		BinaryPrimitives.WriteSingleLittleEndian( blob.AsSpan( 0x4, 4 ), min );
		BinaryPrimitives.WriteSingleLittleEndian( blob.AsSpan( 0x8, 4 ), max );
		return blob;
	}

	static byte[] ConstantColorBlob( uint argb )
	{
		var blob = new byte[0x20];
		blob[0] = Halo3Function.Constant;
		blob[2] = 1; // 1 color stop
		BinaryPrimitives.WriteUInt32LittleEndian( blob.AsSpan( 0x4, 4 ), argb );
		return blob;
	}
}
