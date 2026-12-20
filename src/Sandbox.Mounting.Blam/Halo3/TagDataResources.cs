using Blam;
using Blam.Halo3;
using Blam.Halo3.TagData;

namespace Sandbox.Mounting.Blam.Halo3;

// Halo 3 tag data as JSON text resources (game.json, hud.json, tags/<tag path>.<class>.json; see TagExport).
// A tag comes from a sandbox source map (Gen3Profile.SandboxSource) when one has it, else from the first map that does, since every map holds its own copy.
// Documents are built when first loaded; registering them only notes names.
sealed class TagDataResources( Func<CacheFile, bool> sandboxSource )
{
	readonly TagJsonIndex _tags = new();
	readonly List<string> _sourceMaps = new();

	// Notes the exportable tags of a map, while the mount goes through them.
	public void Collect( CacheFile cache )
	{
		var source = sandboxSource( cache );
		if ( source )
			_sourceMaps.Add( cache.FilePath );

		foreach ( var tag in cache.Tags )
		{
			if ( TagExport.CanExport( tag ) )
				_tags.Add( tag, tag.Id, cache.FilePath, source );
		}
	}

	// game.json and hud.json come from the sandbox source maps, which the mount keeps open already.
	public void Register( MountContext context )
	{
		var sourceMaps = _sourceMaps.ToArray();
		context.Add( ResourceType.Text, "game.json", new JsonDocumentLoader<Gen3Mount>( host => TagExport.Game( sourceMaps.Select( host.GetCache ) ) ) );
		context.Add( ResourceType.Text, "hud.json", new JsonDocumentLoader<Gen3Mount>( host => TagExport.Hud( sourceMaps.Select( host.GetCache ) ) ) );
		TagDocuments.Register<Gen3Mount>( context, _tags, ( host, mapPath, tagId ) => TagExport.Tag( host.GetCache( mapPath ).GetTag( tagId ) ) );
	}
}
