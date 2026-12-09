using System.Text;

namespace Sandbox.Mounting.Blam;

// A JSON text resource a game builds from its maps when it's first loaded.
sealed class JsonDocumentLoader<TMount>( Func<TMount, byte[]> build ) : MccLoader<TMount> where TMount : MccMount<TMount>
{
	protected override object Load() => Encoding.UTF8.GetString( build( Host ) );
}

// Which map's copy each exported tag document (tags/<tag path>.<class>.json) comes from: the first multiplayer copy when a multiplayer map has the tag, since campaign maps hold copies that can differ, else the first.
sealed class TagDocuments
{
	readonly Dictionary<string, (string MapPath, uint TagId, bool Multiplayer)> _tags = new( StringComparer.OrdinalIgnoreCase );

	public void Offer( string resource, string mapPath, uint tagId, bool multiplayer )
	{
		if ( !_tags.TryGetValue( resource, out var found ) || (multiplayer && !found.Multiplayer) )
			_tags[resource] = (mapPath, tagId, multiplayer);
	}

	// Registers each tag's document, which build makes from its map's copy.
	public void Register<TMount>( MountContext context, Func<TMount, string, uint, byte[]> build ) where TMount : MccMount<TMount>
	{
		foreach ( var (path, (mapPath, tagId, _)) in _tags )
			context.Add( ResourceType.Text, path, new JsonDocumentLoader<TMount>( mount => build( mount, mapPath, tagId ) ) );
	}
}
