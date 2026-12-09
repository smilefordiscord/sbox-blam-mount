using System;

using Blam.Halo1.TagData;

namespace Blam.Halo1.Tags;

// Inside the namespace so these win over s&box's global Vector2/Vector3 when this compiles into the mount.
using Vector3 = System.Numerics.Vector3;

/// <summary>
/// Reader for <c>deca</c> (decal) tags: painted signs, markings, scorch marks, blood.
/// </summary>
/// <remarks>
/// Offsets come from TagLayouts.Decal. Flags: bit 3 = no random rotation, bit 8 = preserve aspect.
/// Radius in world units, animation loop frame and speed int16, lifetime and decay time in seconds,
/// the framebuffer blend function has the same values as transparent shaders, the map is usually a
/// sprite sheet, and the maximum sprite extent is in pixels.
/// </remarks>
public sealed class DecalTag
{
	public bool NoRandomRotation { get; }

	/// <summary>
	/// A whole bitmap keeps its aspect ratio instead of filling the decal's square; a sprite's
	/// height is scaled to its width the same way.
	/// </summary>
	public bool PreserveAspect { get; }
	public DecalType Type { get; }
	public DecalLayer Layer { get; }

	/// <summary>
	/// A decal to place along with this one (e.g. a burn mark under a scorch), or null.
	/// </summary>
	public TagEntry NextInChain { get; }

	public float RadiusMin { get; }
	public float RadiusMax { get; }
	public float IntensityMin { get; }
	public float IntensityMax { get; }

	/// <summary>
	/// Seconds a decal made at runtime stays at full strength, then fades for <see cref="DecayTimeMin"/>
	/// to <see cref="DecayTimeMax"/>. Zero means it stays until the game runs out of decals.
	/// </summary>
	public float LifetimeMin { get; }
	public float LifetimeMax { get; }
	public float DecayTimeMin { get; }
	public float DecayTimeMax { get; }

	public short AnimationLoopFrame { get; }
	public short AnimationSpeed { get; }

	/// <summary>
	/// The largest a sprite may be drawn, in pixels of its bitmap (0 for no limit).
	/// </summary>
	public float MaximumSpriteExtent { get; }
	public Vector3 ColorLower { get; }
	public Vector3 ColorUpper { get; }
	public FramebufferBlendFunction BlendFunction { get; }
	public TagEntry Map { get; }

	/// <summary>
	/// The color to tint the map with. Both bounds left at black means untinted.
	/// </summary>
	public Vector3 Color
	{
		get
		{
			var color = (ColorLower + ColorUpper) * 0.5f;
			return color == Vector3.Zero ? Vector3.One : color;
		}
	}

	public DecalTag( CacheFile cache, TagEntry tag )
	{
		var data = cache.TagData;
		var a = tag.Address;

		var l = TagLayouts.Decal;
		NoRandomRotation = (data.U16( a + l["flags"] ) & (1 << 3)) != 0;
		PreserveAspect = (data.U16( a + l["flags"] ) & (1 << 8)) != 0;
		Type = (DecalType)data.U16( a + l["type"] );
		Layer = (DecalLayer)data.U16( a + l["layer"] );
		NextInChain = cache.GetTagReference( data, a + l["next decal in chain"] );
		RadiusMin = data.F32( a + l["radius"] );
		RadiusMax = MathF.Max( RadiusMin, data.F32( a + l["radius"] + 4 ) );
		IntensityMin = data.F32( a + l["intensity"] );
		IntensityMax = MathF.Max( IntensityMin, data.F32( a + l["intensity"] + 4 ) );
		AnimationLoopFrame = data.I16( a + l["animation loop frame"] );
		AnimationSpeed = data.I16( a + l["animation speed"] );
		LifetimeMin = data.F32( a + l["lifetime"] );
		LifetimeMax = MathF.Max( LifetimeMin, data.F32( a + l["lifetime"] + 4 ) );
		DecayTimeMin = data.F32( a + l["decay time"] );
		DecayTimeMax = MathF.Max( DecayTimeMin, data.F32( a + l["decay time"] + 4 ) );
		MaximumSpriteExtent = data.F32( a + l["maximum sprite extent"] );
		ColorLower = data.Vec3( a + l["color lower bounds"] );
		ColorUpper = data.Vec3( a + l["color upper bounds"] );
		BlendFunction = (FramebufferBlendFunction)data.U16( a + l["framebuffer blend function"] );
		Map = cache.GetTagReference( data, a + l["map"] );
	}
}

public enum DecalType : ushort
{
	Scratch,
	Splatter,
	Burn,
	PaintedSign,
}

/// <summary>
/// How a decal is drawn over the surface: primary and secondary are the usual blended layers,
/// light is additive, alpha-tested is cut out, water lies on water.
/// </summary>
public enum DecalLayer : ushort
{
	Primary,
	Secondary,
	Light,
	AlphaTested,
	Water,
}
