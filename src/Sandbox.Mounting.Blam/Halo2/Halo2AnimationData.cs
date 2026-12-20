using Blam.Halo2;
using Blam.Halo2.Tags;

namespace Sandbox.Mounting.Blam.Halo2;

/// <summary>
/// Every model tag's animations as JSON text resources with their decoded frames, for games that pose bones themselves
/// (see <see cref="AnimationDataExport"/>), like the Halo CE mount's animation data:
/// <list type="bullet">
/// <item><c>mount://halo2/anims/&lt;hlmt path&gt;.json</c>: bones, labels, blend screens and the animations without
/// frames.</item>
/// <item><c>mount://halo2/anims/&lt;hlmt path&gt;/&lt;animation name, ':' as '/'&gt;.json</c>: one animation, e.g.
/// <c>anims/objects/characters/masterchief/masterchief_mp/combat/rifle/idle.json</c>.</item>
/// </list>
/// </summary>
/// <remarks>
/// <code>
/// var loader = Sandbox.Mounting.Directory.Get( "halo2" )?.GetByPath( "mount://halo2/anims/objects/characters/masterchief/masterchief_mp.json" );
/// var json = loader is null ? null : await loader.GetOrCreate() as string;
/// </code>
/// A model tag's documents come from the copy its .vmdl is built from (the one with the most variants, the first of
/// those), so the frames are exactly the model's.
/// </remarks>
sealed class Halo2AnimationData : AnimationDocuments<Halo2Mount, Halo2AnimationData.Source>
{
	// A model tag and its animations.
	public sealed record Source( TagEntry Tag, ModelAnimationSet Set );

	/// <summary>
	/// Notes a map's model tags with animation graphs and their animations' names.
	/// </summary>
	public void Collect( CacheFile cache )
	{
		foreach ( var tag in cache.Tags )
		{
			if ( tag.Class != ModelTag.Class || string.IsNullOrEmpty( tag.Path ) || tag.Cache != cache || tag.Address == 0 )
				continue;

			Offer( $"anims/{Halo2Mount.ResourcePath( tag.Path )}.json", cache.FilePath, tag.Id, ModelTag.VariantCount( tag ), () =>
				Set( new ModelTag( tag ) ) is { Animations.Count: > 0 } set ? AnimationDataExport.AnimationResources( tag, set ) : null );
		}
	}

	static ModelAnimationSet Set( ModelTag hlmt ) =>
		hlmt.Animations is { Address: not 0 } graph && graph.Class == AnimationGraphTag.Class
		&& hlmt.RenderModel is { Address: not 0 } renderModel && renderModel.Class == RenderModelTag.Class
			? ModelAnimationSet.For( new RenderModelTag( renderModel ), hlmt )
			: null;

	protected override Source Read( Halo2Mount mount, string mapPath, uint id )
	{
		var tag = mount.GetCache( mapPath ).GetTag( id );
		return Set( new ModelTag( tag ) ) is { } set ? new Source( tag, set ) : null;
	}

	protected override byte[] Graph( Source source ) => AnimationDataExport.Graph( source.Tag, source.Set );

	protected override byte[] Animation( Source source, int index ) =>
		index < source.Set.Animations.Count ? AnimationDataExport.Animation( source.Tag, source.Set, index, Halo2Mount.WorldScale ) : null;
}
