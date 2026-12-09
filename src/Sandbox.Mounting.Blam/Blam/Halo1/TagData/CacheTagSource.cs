using System;

namespace Blam.Halo1.TagData;

// A Halo CE map's tag data for layouts: references are class, path, path length, id, and there are no string ids.
public sealed class CacheTagSource( CacheFile cache ) : MemoryTagSource( cache.TagData, TagFormat.Halo1 )
{
	public CacheFile Cache { get; } = cache;

	public override ITagEntry Reference( uint address ) => Cache.GetTagReference( Region, address );

	public override string StringIdText( uint id ) => throw new InvalidOperationException( "Halo CE tags have no string ids" );
}
