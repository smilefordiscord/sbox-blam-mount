using System.Text;
using Blam;

namespace Sandbox.Mounting.Blam;

// A JSON text resource a game builds from its maps when it's first loaded.
sealed class JsonDocumentLoader<TMount>( Func<TMount, byte[]> build ) : MccLoader<TMount> where TMount : MccMount<TMount>
{
	protected override object Load() => Encoding.UTF8.GetString( build( Host ) );
}

// Serves every game's exported tag documents (tags/<tag path>.<class>.json) from the map TagJsonIndex picked for each.
static class TagDocuments
{
	// Registers each tag's document, which build makes from its map's copy.
	public static void Register<TMount>( MountContext context, TagJsonIndex tags, Func<TMount, string, uint, byte[]> build ) where TMount : MccMount<TMount>
	{
		foreach ( var (path, mapPath, tagId) in tags.Tags )
			context.Add( ResourceType.Text, path, new JsonDocumentLoader<TMount>( mount => build( mount, mapPath, tagId ) ) );
	}
}
