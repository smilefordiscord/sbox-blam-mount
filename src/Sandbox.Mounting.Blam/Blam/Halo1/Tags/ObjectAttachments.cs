using System;
using System.Collections.Generic;

using Blam.Halo1.TagData;

namespace Blam.Halo1.Tags;

// Inside the namespace so these win over s&box's global Vector3 when this compiles into the mount.
using Vector3 = System.Numerics.Vector3;
using Quaternion = System.Numerics.Quaternion;

/// <summary>
/// Something an object carries around at one of its model's markers: a light, a looping
/// effect, a particle system, a contrail or a looping sound.
/// </summary>
/// <param name="Marker">Model marker it's attached to. Empty means the object's origin.</param>
/// <param name="PrimaryScale">Object function output (1-4: A-D out) that scales it, 0 if none. Used for blinking or power-driven lights.</param>
/// <param name="SecondaryScale">A second function output (1-4: A-D out, 0 none), which only effects use (their "B" scale).</param>
/// <param name="ChangeColor">Change color (1-4: A-D, 0 none) that tints lights and effects.</param>
public sealed record ObjectAttachment( TagEntry Type, string Marker, int PrimaryScale, int SecondaryScale = 0, int ChangeColor = 0 );

/// <summary>
/// A marker in a model: a named point (and orientation) that effects, lights and weapons attach to.
/// </summary>
/// <param name="Position">Position in the model's space, in world units.</param>
/// <param name="Rotation">Orientation in the model's space; its forward (+X) is the marker's direction.</param>
public sealed record ModelMarker( string Name, int Region, int Permutation, Vector3 Position, Quaternion Rotation );

/// <summary>
/// Readers for object attachments and the model markers they're placed at.
/// </summary>
/// <remarks>
/// Offsets come from TagLayouts. Every object type starts with the shared object definition:
/// attachments (type reference, marker name, primary/secondary scale, change color) and widgets
/// (a reference to an antenna, flag, glow, meter or lightning tag).
///
/// In gbxmodels, markers (name, instances of region, permutation and node index as bytes,
/// translation, rotation quaternion i, j, k, w) are relative to a node, and nodes (parent,
/// default translation and rotation) relative to their parent. Like animation data, the stored
/// rotations are inverted (conjugated) relative to the usual convention.
/// </remarks>
public static class ObjectAttachments
{
	public static IReadOnlyList<ObjectAttachment> Read( CacheFile cache, TagEntry objectTag )
	{
		var data = cache.TagData;
		var list = new List<ObjectAttachment>();
		var attachment = TagLayouts.ObjectDefinition.Element( "attachments" );
		foreach ( var entry in data.Block( objectTag.Address + TagLayouts.ObjectDefinition["attachments"], attachment.Size ) )
		{
			var type = cache.GetTagReference( data, entry );
			if ( type is null )
				continue;

			list.Add( new ObjectAttachment( type, data.CString( entry + attachment["marker"], 32 ), data.U16( entry + attachment["primary scale"] ), data.U16( entry + attachment["secondary scale"] ), data.U16( entry + attachment["change color"] ) ) );
		}

		return list;
	}

	/// <summary>
	/// The object's widgets: antennas, flags, glows, meters and lightning. Unlike attachments they
	/// name no marker; their tags say which markers they use.
	/// </summary>
	public static IReadOnlyList<TagEntry> ReadWidgets( CacheFile cache, TagEntry objectTag )
	{
		var data = cache.TagData;
		var list = new List<TagEntry>();
		foreach ( var entry in data.Block( objectTag.Address + TagLayouts.ObjectDefinition["widgets"], TagLayouts.ObjectDefinition.Element( "widgets" ).Size ) )
		{
			var type = cache.GetTagReference( data, entry );
			if ( type is not null )
				list.Add( type );
		}

		return list;
	}

	/// <summary>
	/// Reads a gbxmodel's markers in model space: each marker instance's transform composed with
	/// its node's default pose.
	/// </summary>
	public static IReadOnlyList<ModelMarker> ReadMarkers( CacheFile cache, TagEntry modelTag )
	{
		var data = cache.TagData;
		var markers = new List<ModelMarker>();
		if ( modelTag is null || modelTag.Class != TagClasses.GbxModel )
			return markers;

		// Default pose of each node in model space. Parents always come before their children.
		var nodes = new List<(Vector3 Position, Quaternion Rotation)>();
		var nodeLayout = TagLayouts.ModelSkeleton.Element( "nodes" );
		foreach ( var node in data.Block( modelTag.Address + TagLayouts.ModelSkeleton["nodes"], nodeLayout.Size ) )
		{
			var parent = data.I16( node + nodeLayout["parent node index"] );
			var position = data.Vec3( node + nodeLayout["default translation"] );
			var rotation = Quaternion.Conjugate( ReadQuaternion( data, node + nodeLayout["default rotation"] ) );

			if ( parent >= 0 && parent < nodes.Count )
			{
				var p = nodes[parent];
				position = p.Position + Vector3.Transform( position, p.Rotation );
				rotation = p.Rotation * rotation;
			}

			nodes.Add( (position, rotation) );
		}

		var markerLayout = TagLayouts.ModelSkeleton.Element( "markers" );
		var instanceLayout = markerLayout.Element( "instances" );
		foreach ( var marker in data.Block( modelTag.Address + TagLayouts.ModelSkeleton["markers"], markerLayout.Size ) )
		{
			var name = data.CString( marker, 32 );
			foreach ( var instance in data.Block( marker + markerLayout["instances"], instanceLayout.Size ) )
			{
				var nodeIndex = (sbyte)data.U8( instance + instanceLayout["node index"] );
				var position = data.Vec3( instance + instanceLayout["translation"] );
				var rotation = Quaternion.Conjugate( ReadQuaternion( data, instance + instanceLayout["rotation"] ) );

				if ( nodeIndex >= 0 && nodeIndex < nodes.Count )
				{
					var node = nodes[nodeIndex];
					position = node.Position + Vector3.Transform( position, node.Rotation );
					rotation = node.Rotation * rotation;
				}

				markers.Add( new ModelMarker( name, (sbyte)data.U8( instance + instanceLayout["region index"] ), (sbyte)data.U8( instance + instanceLayout["permutation index"] ), position, Quaternion.Normalize( rotation ) ) );
			}
		}

		return markers;
	}

	static Quaternion ReadQuaternion( IO.MemoryRegion data, uint address )
	{
		var q = new Quaternion( data.F32( address ), data.F32( address + 4 ), data.F32( address + 8 ), data.F32( address + 12 ) );
		return q.LengthSquared() < 1e-6f ? Quaternion.Identity : Quaternion.Normalize( q );
	}
}
