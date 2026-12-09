using System.Collections.Generic;

using Blam.Halo1.TagData;

namespace Blam.Halo1.Tags;

/// <summary>
/// Reader for Halo CE's <c>cont</c> (contrail) tags (see <see cref="ContrailDefinition"/>).
/// </summary>
/// <remarks>
/// Offsets come from TagLayouts.Contrail, except the shader flags at 0xAC (0x2 nonlinear tint),
/// which the JSON leaves out. Flags: 0x1 first point unfaded, 0x2 last point unfaded. The point
/// generation rate is points per second, point velocity a range in world units per second, texture
/// animation repeats per second; point state colors are ARGB bounds.
/// </remarks>
public sealed class ContrailTag : ContrailDefinition
{
	public TagEntry Bitmap { get; }
	public FramebufferBlendFunction BlendFunction { get; }

	// Each point state's point physics.
	public IReadOnlyList<TagEntry> PointPhysics { get; }

	public ContrailTag( CacheFile cache, TagEntry tag )
	{
		var data = cache.TagData;
		var a = tag.Address;
		var l = TagLayouts.Contrail;
		Flags = data.U16( a + l["flags"] );
		PointRate = data.F32( a + l["point generation rate"] );
		PointVelocity = data.Vec2( a + l["point velocity"] );
		ConeAngle = data.F32( a + l["point velocity cone angle"] );
		InheritedVelocity = data.F32( a + l["inherited velocity fraction"] );
		RenderType = (ContrailRenderType)data.U16( a + l["render type"] );
		TextureRepeats = data.Vec2( a + l["texture repeats u"] );
		TextureAnimation = data.Vec2( a + l["texture animation u"] );
		AnimationRate = data.F32( a + l["animation rate"] );
		Bitmap = cache.GetTagReference( data, a + l["bitmap"] );
		FirstSequence = data.I16( a + l["first sequence index"] );
		SequenceCount = data.I16( a + l["sequence count"] );
		BlendFunction = (FramebufferBlendFunction)data.U16( a + l["framebuffer blend function"] );
		ShaderFlags = data.U16( a + 0xAC );

		var states = new List<ContrailPointState>();
		var physics = new List<TagEntry>();
		var state = l.Element( "point states" );
		foreach ( var s in data.Block( a + l["point states"], state.Size ) )
		{
			states.Add( new ContrailPointState(
				Duration: data.Vec2( s + state["duration"] ),
				Transition: data.Vec2( s + state["transition duration"] ),
				Width: data.F32( s + state["width"] ),
				ColorLower: WeatherParticleSystemTag.ReadArgb( data, s + state["color lower bound"] ),
				ColorUpper: WeatherParticleSystemTag.ReadArgb( data, s + state["color upper bound"] ) ) );
			physics.Add( cache.GetTagReference( data, s + state["physics"] ) );
		}
		PointStates = states;
		PointPhysics = physics;
	}
}
