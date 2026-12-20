using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using Blam.Halo2;

namespace Blam.Halo3;

// Reads a Gen3 0xC0000004 font package (e.g. haloreach/maps/fonts/font_package_icon_x3.bin) and decodes individual ARGB4444 RLE glyphs.
public sealed class FontPackage
{
	const uint Version = 0xC0000004;
	const int PageSize = 0xC000;
	const int SlotMapOffset = 0x308;
	const int SlotMapCount = 64;

	readonly byte[] _data;
	readonly int[] _slotMap;
	readonly Dictionary<uint, (int PageBase, int GlyphOffset)> _glyphs = new();

	public int GlyphCount => _glyphs.Count;

	public FontPackage( string path )
	{
		_data = File.ReadAllBytes( path );
		if ( _data.Length < PageSize || U32( 0 ) != Version )
			throw new InvalidDataException( $"'{path}' is not a Gen3 font package" );

		_slotMap = new int[SlotMapCount];
		for ( var i = 0; i < SlotMapCount; i++ )
			_slotMap[i] = I32( SlotMapOffset + i * 4 );

		var tableCount = (int)U32( 0x414 );
		for ( var p = 0; p < tableCount; p++ )
		{
			var pageBase = (1 + p) * PageSize;
			if ( pageBase + 8 > _data.Length ) break;
			var entryOffset = U16( pageBase );
			var entryCount = U16( pageBase + 2 );
			for ( var e = 0; e < entryCount; e++ )
			{
				var at = pageBase + entryOffset + e * 8;
				if ( at + 8 > _data.Length ) break;
				var key = U32( at );
				var glyphOffset = (int)U32( at + 4 );
				_glyphs.TryAdd( key, (pageBase, glyphOffset) );
			}
		}
	}

	// Maps an engine font slot (e.g. 6 = HUD weapon icons) to the package's font index, or -1.
	public int FontForSlot( int slot ) => (uint)slot < (uint)_slotMap.Length ? _slotMap[slot] : -1;

	// Decodes one glyph by engine font slot and Unicode code point into tight-cropped RGBA8888, or null when missing.
	public (byte[] Rgba, int Width, int Height)? ReadGlyph( int fontSlot, int codePoint )
	{
		var fontIndex = FontForSlot( fontSlot );
		return fontIndex >= 0 ? ReadGlyphByFont( fontIndex, codePoint ) : null;
	}

	// Decodes one glyph by package font index and Unicode code point into tight-cropped RGBA8888, or null when missing.
	public (byte[] Rgba, int Width, int Height)? ReadGlyphByFont( int fontIndex, int codePoint )
	{
		var key = ((uint)fontIndex << 16) | ((uint)codePoint & 0xFFFFu);
		if ( !_glyphs.TryGetValue( key, out var loc ) )
			return null;

		var at = loc.PageBase + loc.GlyphOffset;
		if ( at + 16 > _data.Length )
			return null;

		var packedSize = (int)U32( at + 4 );
		var w = (int)I16( at + 8 );
		var h = (int)I16( at + 10 );
		if ( w <= 0 || h <= 0 || packedSize <= 0 || at + 16 + packedSize > _data.Length )
			return null;

		var pixels = new List<ushort>( w * h );
		FontFile.Decompress( _data.AsSpan( at + 16, packedSize ), pixels );
		var count = Math.Min( pixels.Count, w * h );
		if ( count == 0 )
			return null;

		int minX = w, minY = h, maxX = -1, maxY = -1;
		for ( var i = 0; i < count; i++ )
		{
			var a = (pixels[i] >> 12) * 17;
			if ( a <= 8 ) continue;
			var x = i % w;
			var y = i / w;
			if ( x < minX ) minX = x;
			if ( y < minY ) minY = y;
			if ( x > maxX ) maxX = x;
			if ( y > maxY ) maxY = y;
		}
		if ( maxX < minX || maxY < minY )
			return null;

		var cw = maxX - minX + 1;
		var ch = maxY - minY + 1;
		var rgba = new byte[cw * ch * 4];
		for ( var y = minY; y <= maxY; y++ )
		{
			var row = y * w;
			var dstRow = (y - minY) * cw;
			for ( var x = minX; x <= maxX; x++ )
			{
				var src = row + x;
				if ( src >= count ) continue;
				var p = pixels[src];
				var o = (dstRow + (x - minX)) * 4;
				rgba[o] = (byte)(((p >> 8) & 0xF) * 17);
				rgba[o + 1] = (byte)(((p >> 4) & 0xF) * 17);
				rgba[o + 2] = (byte)((p & 0xF) * 17);
				rgba[o + 3] = (byte)((p >> 12) * 17);
			}
		}
		return (rgba, cw, ch);
	}

	ushort U16( int offset ) => BinaryPrimitives.ReadUInt16LittleEndian( _data.AsSpan( offset ) );
	short I16( int offset ) => BinaryPrimitives.ReadInt16LittleEndian( _data.AsSpan( offset ) );
	int I32( int offset ) => BinaryPrimitives.ReadInt32LittleEndian( _data.AsSpan( offset ) );
	uint U32( int offset ) => BinaryPrimitives.ReadUInt32LittleEndian( _data.AsSpan( offset ) );
}
