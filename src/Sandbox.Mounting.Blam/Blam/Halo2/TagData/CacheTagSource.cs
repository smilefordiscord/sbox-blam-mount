namespace Blam.Halo2.TagData;

// A Halo 2 map's tag data for layouts: references are class, id. A tag a multiplayer map takes from shared.map needs shared.map's source.
public sealed class CacheTagSource( CacheFile cache ) : MemoryTagSource( cache.TagData, TagFormat.Halo2 )
{
	public CacheFile Cache { get; } = cache;

	public override ITagEntry Reference( uint address ) => Cache.GetTagReference( address );

	public override string StringIdText( uint id ) => Cache.GetString( id ) ?? "";

	public override bool Holds( ITagEntry tag ) => tag is TagEntry entry && entry.Cache == Cache;
}
