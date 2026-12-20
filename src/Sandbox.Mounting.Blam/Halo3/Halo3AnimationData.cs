using Blam.Halo3;
using Blam.Halo3.Tags;

namespace Sandbox.Mounting.Blam.Halo3;

// Every model tag's animations as JSON text resources with their decoded frames (AnimationDataExport), as Halo2AnimationData: mount://halo3/anims/<hlmt path>.json and mount://halo3/anims/<hlmt path>/<animation name, ':' as '/'>.json.
// A model tag's documents come from the copy its .vmdl is built from (Halo3Models' order: live geometry, most variants, map order).
sealed class Halo3AnimationData : AnimationDocuments<Halo3Mount, Halo3AnimationData.Source>
{
	// A model tag and its animations.
	public sealed record Source( TagEntry Tag, ModelAnimationSet Set );

	// Notes a map's model tags with animation graphs and their animations' names (tag data only).
	public void Collect( CacheFile cache )
	{
		foreach ( var tag in cache.TagsOf( "hlmt" ) )
		{
			if ( string.IsNullOrEmpty( tag.Path ) || tag.Address == 0 )
				continue;

			var hlmt = new ModelTag( tag );
			if ( hlmt.RenderModel is not { } renderModel || hlmt.Animation is null )
				continue;

			var live = cache.Resources.Get( renderModel.Data.U32( RenderGeometry.RenderModelOffset + 0x7C ) ) is not null;
			var rank = ((live ? 1L : 0L) << 32) | (uint)hlmt.VariantCount;
			Offer( $"anims/{Halo3Mount.ResourcePath( tag.Path )}.json", cache.FilePath, tag.Id, rank, () =>
				ModelAnimationSet.For( new RenderModelTag( renderModel ), hlmt ) is { Animations.Count: > 0 } set ? AnimationDataExport.AnimationResources( tag, set ) : null );
		}
	}

	protected override Source Read( Halo3Mount mount, string mapPath, uint id )
	{
		var tag = mount.GetCache( mapPath ).GetTag( id );
		var hlmt = new ModelTag( tag );
		return hlmt.RenderModel is { } renderModel && ModelAnimationSet.For( new RenderModelTag( renderModel ), hlmt ) is { } set ? new Source( tag, set ) : null;
	}

	protected override byte[] Graph( Source source ) => AnimationDataExport.Graph( source.Tag, source.Set );

	protected override byte[] Animation( Source source, int index ) =>
		index < source.Set.Animations.Count ? AnimationDataExport.Animation( source.Tag, source.Set, index, Halo3Mount.WorldScale ) : null;
}
