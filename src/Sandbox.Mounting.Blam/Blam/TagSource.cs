using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;
using Blam.IO;

namespace Blam;

// A tag of any game's cache, as layouts and tag JSON see it.
public interface ITagEntry
{
	string Path { get; }
	TagClass Class { get; }

	// Where the tag's data starts, as the cache stores it (a packed pointer in Halo 3).
	uint Address { get; }
}

// One cache's tag data as layouts read it: 32 bit addresses, and how the game stores blocks, tag references, data references and string ids.
// Halo CE and Halo 2 address their tag data directly; Halo 3 maps its packed pointers to offsets in the tag section (see Halo3.TagData.CacheTagSource).
public abstract class TagSource
{
	// Blocks claiming more elements than this are treated as corrupt and read as empty.
	public const int MaximumBlockCount = 0x10000;

	public TagFormat Format { get; }

	protected TagSource( TagFormat format ) => Format = format;

	public abstract bool Contains( uint address, int length = 1 );

	// The bytes at an address, which must be tag data.
	public abstract ReadOnlySpan<byte> Slice( uint address, int length );

	// The address a block's or data reference's stored pointer points at.
	public virtual uint Pointer( uint stored ) => stored;

	// The tag the tag reference at an address points at, or null.
	public abstract ITagEntry Reference( uint address );

	// The text of a string id.
	public abstract string StringIdText( uint id );

	// True if a tag's data is in this cache (a Halo 2 multiplayer map's shared tags are in shared.map).
	public virtual bool Holds( ITagEntry tag ) => true;

	// Where a tag's data starts.
	public uint TagAddress( ITagEntry tag ) => Pointer( tag.Address );

	public byte U8( uint address ) => Slice( address, 1 )[0];
	public short I16( uint address ) => BinaryPrimitives.ReadInt16LittleEndian( Slice( address, 2 ) );
	public ushort U16( uint address ) => BinaryPrimitives.ReadUInt16LittleEndian( Slice( address, 2 ) );
	public int I32( uint address ) => BinaryPrimitives.ReadInt32LittleEndian( Slice( address, 4 ) );
	public uint U32( uint address ) => BinaryPrimitives.ReadUInt32LittleEndian( Slice( address, 4 ) );
	public float F32( uint address ) => BinaryPrimitives.ReadSingleLittleEndian( Slice( address, 4 ) );
	public string StringId( uint address ) => StringIdText( U32( address ) );

	// A null-terminated 8 bit string of at most maxLength bytes.
	public string CString( uint address, int maxLength = 256 )
	{
		var bytes = Slice( address, maxLength );
		var end = bytes.IndexOf( (byte)0 );
		return Encoding.ASCII.GetString( end < 0 ? bytes : bytes[..end] );
	}

	// The addresses of a block's elements (count at +0, pointer at +4 in every game), or none if the block doesn't point into the tag data.
	public IEnumerable<uint> BlockElements( uint address, int elementSize )
	{
		var count = I32( address );
		if ( count <= 0 || count > MaximumBlockCount )
			yield break;

		var first = Pointer( U32( address + 4 ) );
		if ( !Contains( first, count * elementSize ) )
			yield break;

		for ( var i = 0; i < count; i++ )
			yield return first + (uint)(i * elementSize);
	}

	// The address of element index of a block, or 0 if it doesn't have that many.
	public uint BlockElement( uint address, int elementSize, int index )
	{
		var count = I32( address );
		if ( index < 0 || index >= count )
			return 0;

		var element = Pointer( U32( address + 4 ) ) + (uint)(index * elementSize);
		return Contains( element, elementSize ) ? element : 0;
	}

	// The bytes a data reference holds, or null if its size or pointer is bad (empty for size 0).
	public byte[] DataBytes( uint address )
	{
		var size = I32( address );
		if ( size == 0 )
			return [];

		var pointer = Pointer( U32( address + (uint)Format.DataPointerOffset ) );
		return size > 0 && Contains( pointer, size ) ? Slice( pointer, size ).ToArray() : null;
	}
}

// Tag data held in memory at its own addresses (Halo CE and Halo 2).
public abstract class MemoryTagSource( MemoryRegion region, TagFormat format ) : TagSource( format )
{
	public MemoryRegion Region { get; } = region;

	public override bool Contains( uint address, int length = 1 ) => Region.Contains( address, length );

	public override ReadOnlySpan<byte> Slice( uint address, int length ) => Region.Slice( address, length );
}
