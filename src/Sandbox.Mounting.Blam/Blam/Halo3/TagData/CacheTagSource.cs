using System;
using System.IO;

namespace Blam.Halo3.TagData;

// A Halo 3 map's tag data for layouts. Addresses are file offsets (maps are well under 4 GB), and a stored pointer is the cache's packed pointer, 0 if it points outside the tag data.
public sealed class CacheTagSource( CacheFile cache ) : TagSource( TagFormat.Halo3 )
{
	public CacheFile Cache { get; } = cache;

	public override bool Contains( uint address, int length = 1 ) => address != 0 && length >= 0 && address + (long)length <= Cache.File.Length;

	public override ReadOnlySpan<byte> Slice( uint address, int length ) => Cache.File.Span( address, length );

	public override uint Pointer( uint stored )
	{
		if ( stored == 0 )
			return 0;

		try
		{
			var offset = Cache.PointerOffset( stored );
			return offset <= uint.MaxValue ? (uint)offset : 0;
		}
		catch ( InvalidDataException )
		{
			return 0;
		}
	}

	// A reference is group, two unused words, then the tag's datum.
	public override ITagEntry Reference( uint address ) => Cache.GetTag( U32( address + 12 ) );

	public override string StringIdText( uint id ) => Cache.GetString( id ) ?? "";

	public override bool Holds( ITagEntry tag ) => tag is TagEntry entry && entry.Cache == Cache;
}
