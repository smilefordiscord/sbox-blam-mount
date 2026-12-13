using System;
using System.Collections.Generic;
using System.Linq;

namespace HaloShared;

// A model's skeleton and markers without its meshes, materials, textures, animations or physics.
// Used by headless body posing (HaloBodyPose / SpartanAnimation) so equipping a weapon doesn't
// build and upload a full character model just to read its rest pose and hand markers.
public sealed class HaloSkeleton
{
	public readonly record struct Bone( string Name, int Parent, Transform ModelTransform );
	public readonly record struct Marker( string Bone, Transform LocalTransform );

	public string Name { get; }
	public Bone[] Bones { get; }
	public IReadOnlyDictionary<string, Marker> Markers { get; }

	public HaloSkeleton( string name, Bone[] bones, IReadOnlyDictionary<string, Marker> markers )
	{
		Name = name ?? "";
		Bones = bones ?? [];
		Markers = markers ?? new Dictionary<string, Marker>( StringComparer.OrdinalIgnoreCase );
	}

	public static HaloSkeleton FromModel( Model model )
	{
		if ( model is null ) return null;
		var all = model.Bones.AllBones.ToList();
		var bones = new Bone[all.Count];
		var index = new Dictionary<BoneCollection.Bone, int>( all.Count );
		for ( var i = 0; i < all.Count; i++ ) index[all[i]] = i;
		for ( var i = 0; i < all.Count; i++ )
		{
			var b = all[i];
			var parent = b.Parent is { } p && index.TryGetValue( p, out var pi ) ? pi : -1;
			bones[i] = new Bone( b.Name, parent, b.LocalTransform );
		}

		var markers = new Dictionary<string, Marker>( StringComparer.OrdinalIgnoreCase );
		if ( model.Attachments is not null )
		{
			foreach ( var a in model.Attachments.All )
			{
				if ( a.Bone is not null && !string.IsNullOrEmpty( a.Name ) )
					markers.TryAdd( a.Name, new Marker( a.Bone.Name, a.LocalTransform ) );
			}
		}
		return new HaloSkeleton( model.ResourcePath, bones, markers );
	}

	public bool TryGetMarker( string name, out Marker marker )
	{
		if ( string.IsNullOrEmpty( name ) )
		{
			marker = default;
			return false;
		}
		return Markers.TryGetValue( name, out marker );
	}
}
