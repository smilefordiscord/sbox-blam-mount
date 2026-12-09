using System.Linq;

using Blam.Halo2.TagData;

namespace Blam.Halo2.Tags;

using Vector4 = System.Numerics.Vector4;

// Halo 2's contrail (cont): Halo CE's contrail fields at the same offsets (ContrailDefinition), then a shorter shader part.
// Layout, checked on every multiplayer map (0xF0 bytes, point states after it).
// Bitmap 0x30, first sequence 0x38, sequence count 0x3A.
// Offsets come from TagLayouts.Contrail; a point state's color bounds are ARGB floats.
public sealed class ContrailTag : ContrailDefinition
{
	public static readonly TagClass Class = new( "cont" );

	public TagEntry Tag { get; }
	public TagEntry Bitmap { get; }

	// Halo CE's eight (alpha blend, multiply, double multiply, add, subtract, min, max, alpha-multiply add).
	// Then 8 constant color blend, 9 inverse constant color blend and 10 none.
	public int BlendFunction { get; }

	public ContrailTag( TagEntry tag )
	{
		Tag = tag;
		var cache = tag.Cache;
		var data = cache.TagData;
		var a = tag.Address;
		var l = TagLayouts.Contrail;
		var state = l.Element( "point states" );
		Flags = data.U16( a + l["flags"] );
		PointRate = data.F32( a + l["point generation rate"] );
		PointVelocity = data.Vec2( a + l["point velocity"] );
		ConeAngle = data.F32( a + l["point velocity cone angle"] );
		InheritedVelocity = data.F32( a + l["inherited velocity fraction"] );
		RenderType = (ContrailRenderType)data.U16( a + l["render type"] );
		TextureRepeats = data.Vec2( a + l["texture repeats u"] );
		TextureAnimation = data.Vec2( a + l["texture animation u"] );
		AnimationRate = data.F32( a + l["animation rate"] );
		Bitmap = cache.GetTagReference( a + l["bitmap"] );
		FirstSequence = data.I16( a + l["first sequence index"] );
		SequenceCount = data.I16( a + l["sequence count"] );
		ShaderFlags = data.U16( a + l["shader flags"] );
		BlendFunction = data.U16( a + l["framebuffer blend function"] );

		Vector4 Argb( uint at ) => new( data.F32( at + 4 ), data.F32( at + 8 ), data.F32( at + 12 ), data.F32( at ) );
		PointStates = data.Elements( a + l["point states"], state.Size )
			.Select( s => new ContrailPointState( data.Vec2( s + state["duration"] ), data.Vec2( s + state["transition duration"] ), data.F32( s + state["width"] ), Argb( s + state["color lower bound"] ), Argb( s + state["color upper bound"] ) ) )
			.ToList();
	}

	// One of Halo CE's eight blend functions, which halo1_contrail.shader draws.
	public bool HasClassicBlend => BlendFunction is >= 0 and <= 7;

	// Adds light rather than covering what's behind: add, component max, alpha-multiply add.
	public bool IsAdditive => BlendFunction is 3 or 6 or 7;

	public static bool IsContrail( TagEntry tag ) => tag is not null && tag.Address != 0 && tag.Class == Class;
}
