using Blam.Halo1;
using Blam.Halo1.TagData;
using Blam.Halo1.Tags;

namespace Sandbox.Mounting.Blam.Halo1;

/// <summary>
/// Every animation graph's animations as JSON text resources with their decoded frames, for games
/// that pose bones themselves (see <see cref="AnimationExport"/>):
/// <list type="bullet">
/// <item><c>mount://haloce/anims/&lt;graph tag path&gt;/&lt;animation name&gt;.json</c>: one
/// animation, e.g. <c>anims/weapons/assault rifle/fp/fp/first-person overlays.json</c>.</item>
/// <item><c>mount://haloce/anims/&lt;graph tag path&gt;.json</c>: the graph's bones, sounds, first
/// person slots and animations without frames.</item>
/// </list>
/// </summary>
/// <remarks>
/// Read like the tag data (see <see cref="TagDataResources"/>):
/// <code>
/// var loader = Sandbox.Mounting.Directory.Get( "haloce" )?.GetByPath( "mount://haloce/anims/weapons/pistol/fp/fp/first-person moving.json" );
/// var json = loader is null ? null : await loader.GetOrCreate() as string;
/// </code>
/// A graph comes from the first map that has it, the map the mount builds its models from,
/// so the frames are exactly those of the models' animations.
/// </remarks>
sealed class AnimationDataResources : AnimationDocuments<HaloCeMount, AnimationSkeleton>
{
	/// <summary>
	/// Notes the animation graphs of a map and their animations' names.
	/// </summary>
	public void Collect( CacheFile cache )
	{
		foreach ( var tag in cache.Tags )
		{
			if ( tag.Class != TagClasses.ModelAnimations || string.IsNullOrEmpty( tag.Path ) )
				continue;

			Offer( AnimationExport.GraphResource( tag ), cache.FilePath, tag.Id, 0, () => AnimationExport.AnimationResources( new ModelAnimationsTag( cache, tag ) ) );
		}
	}

	// The skeleton a graph is written for.
	protected override AnimationSkeleton Read( HaloCeMount mount, string mapPath, uint id )
	{
		var cache = mount.GetCache( mapPath );
		return AnimationSkeleton.Find( cache, new ModelAnimationsTag( cache, cache.GetTag( id ) ) );
	}

	protected override byte[] Graph( AnimationSkeleton skeleton ) => AnimationExport.Graph( skeleton );

	protected override byte[] Animation( AnimationSkeleton skeleton, int index ) => AnimationExport.Animation( skeleton, index, HaloCeMount.WorldScale );
}
