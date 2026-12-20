using System;

namespace Blam.Gen3.Tags;

// Reach per-vertex wetness BSP data (wetn), referenced at +0x10 of each sLdT BSP entry.
internal sealed class WetnessBspTag
{
	readonly byte[] _bitmapBytes;
	readonly uint[] _singleBits;
	readonly int[] _clusterOffsets;
	readonly (int Offset, int SingleBit)[] _instances;

	internal WetnessBspTag( byte[] bitmapBytes, uint[] singleBits, int[] clusterOffsets, (int Offset, int SingleBit)[] instances )
	{
		_bitmapBytes = bitmapBytes;
		_singleBits = singleBits ?? [];
		_clusterOffsets = clusterOffsets ?? [];
		_instances = instances ?? [];
	}

	WetnessBspTag( TagEntry tag )
	{
		var data = tag.Data;
		var bitm = data.Reference( 0x1C );
		if ( bitm is { Address: not 0 } )
		{
			var images = BitmapTag.ImagesOf( bitm );
			if ( images.Count > 0 )
			{
				try
				{
					var pixels = BitmapPixels.Read( images[0] );
					if ( pixels.Levels.Length > 0 && pixels.Levels[0].Length > 0 )
						_bitmapBytes = pixels.Levels[0][0].ToArray();
				}
				catch ( Exception )
				{
				}
			}
		}

		var bitBlock = data.Block( 0x2C, 4 );
		_singleBits = new uint[bitBlock.Count];
		for ( var i = 0; i < bitBlock.Count; i++ )
			_singleBits[i] = bitBlock[i].U32( 0 );

		var clusterBlock = data.Block( 0x44, 4 );
		_clusterOffsets = new int[clusterBlock.Count];
		for ( var i = 0; i < clusterBlock.Count; i++ )
			_clusterOffsets[i] = clusterBlock[i].I32( 0 );

		var instBlock = data.Block( 0x50, 8 );
		_instances = new (int, int)[instBlock.Count];
		for ( var i = 0; i < instBlock.Count; i++ )
			_instances[i] = (instBlock[i].I32( 0 ), instBlock[i].I32( 4 ));
	}

	// Loads the Reach wetn tag for the given BSP index from sLdT, or null when absent.
	internal static WetnessBspTag ForBsp( CacheFile cache, int bspIndex )
	{
		if ( cache?.Scenario is not { Address: not 0 } scnr )
			return null;
		var at = cache.Game.Offsets.Scenario;
		if ( !at.LightmapBspsInOrder || at.LightmapDataReferenceSize < 0x20 || bspIndex < 0 )
			return null;
		var sldt = scnr.Data.Reference( at.Lightmap );
		if ( sldt is null || sldt.Data.IsNull )
			return null;
		var block = sldt.Data.Block( 0x4, at.LightmapDataReferenceSize );
		if ( bspIndex >= block.Count )
			return null;
		var wetn = block[bspIndex].Reference( 0x10 );
		return wetn is { Address: not 0 } ? new WetnessBspTag( wetn ) : null;
	}

	// Returns 1 when the cluster vertex is rain-exposed and 0 when sheltered.
	internal float ClusterVertex( int clusterIndex, int vertexIndex )
	{
		if ( _bitmapBytes is null || clusterIndex < 0 || clusterIndex >= _clusterOffsets.Length )
			return 1f;
		return SampleBitmap( _clusterOffsets[clusterIndex] + vertexIndex );
	}

	// Returns 1 when the instanced geometry vertex is rain-exposed and 0 when sheltered.
	internal float InstanceVertex( int instanceIndex, int vertexIndex )
	{
		if ( instanceIndex < 0 || instanceIndex >= _instances.Length )
			return 1f;
		var (offset, singleBit) = _instances[instanceIndex];
		if ( singleBit != 0 )
		{
			var word = offset >> 5;
			if ( offset < 0 || word >= _singleBits.Length )
				return 1f;
			return ((_singleBits[word] >> (offset & 31)) & 1u) != 0 ? 1f : 0f;
		}
		return _bitmapBytes is null ? 1f : SampleBitmap( offset + vertexIndex );
	}

	// Unpacks one vertex's wetness bit from the 4-bits-per-texel R8 bitmap.
	float SampleBitmap( int index )
	{
		if ( index < 0 )
			return 1f;
		var byteIndex = index >> 2;
		if ( byteIndex >= _bitmapBytes.Length )
			return 1f;
		return ((_bitmapBytes[byteIndex] >> (index & 3)) & 1) != 0 ? 1f : 0f;
	}
}
