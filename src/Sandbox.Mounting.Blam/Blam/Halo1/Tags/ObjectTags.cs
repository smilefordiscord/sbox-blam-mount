using Blam.Halo1.TagData;

namespace Blam.Halo1.Tags;

// Inside the namespace so these win over s&box's global Vector2/Vector3 when this compiles into the mount.
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

/// <summary>
/// Readers for the parts of object and sky tags the mount uses.
/// </summary>
public static class ObjectTags
{
	/// <summary>
	/// The model of any object tag (scenery, vehicle, weapon, biped...). Every object type starts
	/// with the shared object definition, which has the model reference.
	/// </summary>
	public static TagEntry GetObjectModel( CacheFile cache, TagEntry objectTag ) =>
		cache.GetTagReference( cache.TagData, objectTag.Address + TagLayouts.ObjectDefinition["model"] );

	/// <summary>
	/// The animation graph (<c>antr</c>) of any object tag.
	/// </summary>
	public static TagEntry GetObjectAnimations( CacheFile cache, TagEntry objectTag ) =>
		cache.GetTagReference( cache.TagData, objectTag.Address + TagLayouts.ObjectDefinition["animation graph"] );

	/// <summary>
	/// The collision model (<c>coll</c>) of any object tag, or null for objects nothing
	/// collides with.
	/// </summary>
	public static TagEntry GetObjectCollisionModel( CacheFile cache, TagEntry objectTag ) =>
		cache.GetTagReference( cache.TagData, objectTag.Address + TagLayouts.ObjectDefinition["collision model"] );

	/// <summary>
	/// The physics (<c>phys</c>) of any object tag: the mass points vehicles are simulated with.
	/// </summary>
	public static TagEntry GetObjectPhysics( CacheFile cache, TagEntry objectTag ) =>
		cache.GetTagReference( cache.TagData, objectTag.Address + TagLayouts.ObjectDefinition["physics"] );

	/// <summary>
	/// Whether an object's transparent parts hide its own farther surfaces ("transparent self
	/// occlusion", bit 0x2 of the object flags): Cortana's eyelids cover her eyes.
	/// </summary>
	public static bool TransparencySelfOccludes( CacheFile cache, TagEntry objectTag ) =>
		(cache.TagData.U16( objectTag.Address + TagLayouts.ObjectDefinition["flags"] ) & 0x2) != 0;

	/// <summary>
	/// Whether an object never casts a shadow ("does not cast shadow", bit 0x1 of the object flags).
	/// </summary>
	public static bool DoesNotCastShadow( CacheFile cache, TagEntry objectTag ) =>
		(cache.TagData.U16( objectTag.Address + TagLayouts.ObjectDefinition["flags"] ) & 0x1) != 0;

	static readonly TagClass ActorVariant = new( "actv" );

	/// <summary>
	/// Every model some object or actor variant draws with a forced shader permutation, and that
	/// permutation: the object definition's, and an actor variant's for its unit. Every part of the model then draws that image of its shader's bitmaps in place
	/// of its own permutation's (the elite ranks' colored reflections). Zero forces none.
	/// </summary>
	public static IEnumerable<(TagEntry Model, int Permutation)> ForcedShaderPermutations( CacheFile cache )
	{
		var data = cache.TagData;
		foreach ( var tag in cache.Tags )
		{
			TagEntry objectTag;
			int permutation;
			if ( tag.Is( TagClasses.Object ) )
			{
				objectTag = tag;
				permutation = data.I16( tag.Address + TagLayouts.ObjectDefinition["forced shader permutation index"] );
			}
			else if ( tag.Class == ActorVariant )
			{
				objectTag = cache.GetTagReference( data, tag.Address + TagLayouts.ActorVariant["unit"] );
				permutation = data.I16( tag.Address + TagLayouts.ActorVariant["forced shader permutation"] );
			}
			else
				continue;

			if ( permutation > 0 && objectTag is not null && GetObjectModel( cache, objectTag ) is { } model && model.Class == TagClasses.GbxModel )
				yield return (model, permutation);
		}
	}

	// A cache can have several models preparing concurrently. Publish only a completed index,
	// and let it go with the cache, including all of its tag references.
	static readonly ConditionalWeakTable<CacheFile, Lazy<ModelIndex>> Indices = new();

	static ModelIndex Index( CacheFile cache ) =>
		Indices.GetValue( cache, static c => new Lazy<ModelIndex>( () => new ModelIndex( c ) ) ).Value;

	sealed class ModelUsers
	{
		public readonly List<TagEntry> Objects = new();
		public List<TagEntry> Graphs = new();
		public bool SelfOccludes;
		public TagEntry Collision;
	}

	sealed class ModelIndex
	{
		public readonly Dictionary<uint, ModelUsers> Models = new();
		public readonly List<TagEntry> UnusedGraphs = new();

		public ModelIndex( CacheFile cache )
		{
			var used = new HashSet<uint>();
			foreach ( var tag in cache.Tags )
			{
				if ( tag.Class == TagClasses.ModelAnimations )
					UnusedGraphs.Add( tag );
				if ( !tag.Is( TagClasses.Object ) )
					continue;

				// A graph is used even when the referring object has no model.
				var graph = GetObjectAnimations( cache, tag );
				if ( graph?.Class == TagClasses.ModelAnimations )
					used.Add( graph.Id );
				else
					graph = null;

				if ( GetObjectModel( cache, tag ) is not { } model )
					continue;
				if ( !Models.TryGetValue( model.Id, out var users ) )
					Models.Add( model.Id, users = new ModelUsers() );

				users.Objects.Add( tag );
				users.SelfOccludes |= TransparencySelfOccludes( cache, tag );
				if ( graph is not null && !users.Graphs.Contains( graph ) )
					users.Graphs.Add( graph );
			}

			UnusedGraphs.RemoveAll( g => used.Contains( g.Id ) );
			foreach ( var users in Models.Values )
			{
				users.Collision = ChooseCollision( cache, users.Objects );
				if ( users.Graphs.Count > 1 )
				{
					// Stable, so equal sizes retain the first referring object's tag order.
					users.Graphs = users.Graphs.OrderByDescending( g => ModelAnimationsTag.CountAnimations( cache, g ) ).ToList();
				}
			}
		}
	}

	internal static IReadOnlyList<TagEntry> AnimationGraphs( CacheFile cache, TagEntry modelTag ) =>
		Index( cache ).Models.TryGetValue( modelTag.Id, out var users ) ? users.Graphs : [];

	internal static IReadOnlyList<TagEntry> UnusedAnimationGraphs( CacheFile cache ) => Index( cache ).UnusedGraphs;

	/// <summary>
	/// Whether any object using the model has <see cref="TransparencySelfOccludes"/>.
	/// </summary>
	public static bool ModelSelfOccludes( CacheFile cache, TagEntry modelTag ) =>
		Index( cache ).Models.TryGetValue( modelTag.Id, out var users ) && users.SelfOccludes;

	/// <summary>
	/// The collision model to give a model: the one the most objects using the model have (ties
	/// go to the first in tag order), or null if none of them has one. Objects sharing a model
	/// nearly always share its collision too (<c>BlamInspect &lt;map&gt; collision</c>).
	/// </summary>
	public static TagEntry FindCollisionModel( CacheFile cache, TagEntry modelTag ) =>
		Index( cache ).Models.GetValueOrDefault( modelTag.Id )?.Collision;

	static TagEntry ChooseCollision( CacheFile cache, List<TagEntry> objects )
	{
		var counts = new Dictionary<uint, (TagEntry Tag, int Count, int Order)>();
		foreach ( var tag in objects )
		{
			if ( GetObjectCollisionModel( cache, tag ) is not { } collision || collision.Class != CollisionModelTag.Class )
				continue;

			counts[collision.Id] = counts.TryGetValue( collision.Id, out var c ) ? (c.Tag, c.Count + 1, c.Order) : (collision, 1, counts.Count);
		}

		return counts.Values.OrderByDescending( c => c.Count ).ThenBy( c => c.Order ).Select( c => c.Tag ).FirstOrDefault();
	}
}

/// <summary>
/// A light in the sky (the sun) that lit the level when its lightmaps were made.
/// </summary>
/// <param name="Direction">Yaw and pitch in radians, pointing from the level toward the light.</param>
public sealed record SkyLight( Vector3 Color, float Power, Vector2 Direction );

/// <summary>
/// Reader for <c>sky</c> tags: the sky model, drawn around the camera at infinite distance, and
/// the atmospheric fog it gives the level: the outdoor fog while the camera's cluster has this sky,
/// the indoor fog while it has none.
/// </summary>
/// <remarks>
/// Offsets: model 0x0, outdoor ambient color/power 0x48/0x54, outdoor fog color 0x58, maximum
/// density 0x6C, start distance 0x70, opaque distance 0x74, indoor fog the same from 0x78
/// (distances in world units), lights block 0xC4 (116 bytes: color 0x50, power 0x5C, direction
/// 0x68). A maximum density of 0 is taken as 1.
/// </remarks>
public sealed class SkyTag
{
	public TagEntry Model { get; }
	public Vector3 OutdoorAmbientColor { get; }
	public float OutdoorAmbientPower { get; }
	public IReadOnlyList<SkyLight> Lights { get; }
	public Vector3 OutdoorFogColor { get; }
	public float OutdoorFogMaximumDensity { get; }
	public float OutdoorFogStartDistance { get; }
	public float OutdoorFogOpaqueDistance { get; }
	public Vector3 IndoorFogColor { get; }
	public float IndoorFogMaximumDensity { get; }
	public float IndoorFogStartDistance { get; }
	public float IndoorFogOpaqueDistance { get; }

	public SkyTag( CacheFile cache, TagEntry tag )
	{
		var data = cache.TagData;
		var a = tag.Address;

		Model = cache.GetTagReference( data, a );
		OutdoorAmbientColor = data.Vec3( a + 0x48 );
		OutdoorAmbientPower = data.F32( a + 0x54 );

		var lights = new List<SkyLight>();
		foreach ( var light in data.Block( a + 0xC4, 0x74 ) )
			lights.Add( new SkyLight( data.Vec3( light + 0x50 ), data.F32( light + 0x5C ), data.Vec2( light + 0x68 ) ) );
		Lights = lights;
		OutdoorFogColor = data.Vec3( a + 0x58 );
		var density = data.F32( a + 0x6C );
		OutdoorFogMaximumDensity = density == 0 ? 1 : density;
		OutdoorFogStartDistance = data.F32( a + 0x70 );
		OutdoorFogOpaqueDistance = data.F32( a + 0x74 );
		IndoorFogColor = data.Vec3( a + 0x78 );
		density = data.F32( a + 0x8C );
		IndoorFogMaximumDensity = density == 0 ? 1 : density;
		IndoorFogStartDistance = data.F32( a + 0x90 );
		IndoorFogOpaqueDistance = data.F32( a + 0x94 );
	}
}
