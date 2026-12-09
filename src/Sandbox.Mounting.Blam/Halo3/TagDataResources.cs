using System.Text;
using Blam;
using Blam.Halo3;
using Blam.Halo3.TagData;

namespace Sandbox.Mounting.Blam.Halo3;

// Halo 3 tag data as JSON text resources (game.json, hud.json, tags/<tag path>.<class>.json; see TagExport).
// A tag comes from a multiplayer map when one has it, else from the first map that does, since every map holds its own copy.
// Documents are built when first loaded; registering them only notes names.
sealed class TagDataResources
{
	readonly TagJsonIndex _tags = new();
	readonly List<string> _multiplayerMaps = new();

	// Notes the exportable tags of a map, while the mount goes through them.
	public void Collect( CacheFile cache )
	{
		var multiplayer = cache.Type == CacheType.Multiplayer;
		if ( multiplayer )
			_multiplayerMaps.Add( cache.FilePath );

		foreach ( var tag in cache.Tags )
		{
			if ( TagExport.CanExport( tag ) )
				_tags.Add( tag, tag.Id, cache.FilePath, multiplayer );
		}
	}

	public void Register( MountContext context )
	{
		context.Add( ResourceType.Text, "game.json", new GameJsonLoader( _multiplayerMaps.ToArray(), hud: false ) );
		context.Add( ResourceType.Text, "hud.json", new GameJsonLoader( _multiplayerMaps.ToArray(), hud: true ) );

		foreach ( var (path, mapPath, tagId) in _tags.Tags )
			context.Add( ResourceType.Text, path, new TagJsonLoader( mapPath, tagId ) );
	}

	sealed class TagJsonLoader( string mapPath, uint tagId ) : Halo3Loader
	{
		protected override object Load() => Host.Read( () => Encoding.UTF8.GetString( TagExport.Tag( Host.GetCache( mapPath ).GetTag( tagId ) ) ) );
	}

	// game.json or hud.json, from the multiplayer maps (the mount keeps them open already).
	sealed class GameJsonLoader( string[] multiplayerMaps, bool hud ) : Halo3Loader
	{
		protected override object Load() => Host.Read( () =>
		{
			var maps = multiplayerMaps.Select( Host.GetCache );
			return Encoding.UTF8.GetString( hud ? TagExport.Hud( maps ) : TagExport.Game( maps ) );
		} );
	}
}
