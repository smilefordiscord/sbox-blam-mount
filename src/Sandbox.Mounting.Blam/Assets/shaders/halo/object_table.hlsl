// The object lighting table (Halo1/ObjectLightingTable.cs, Halo2/ObjectLightingTable.cs): 128 objects per row, HALO_OBJECT_TEXELS texels each.
// The including shader defines HALO_OBJECT_TEXELS, HALO_OBJECT_FIRST (the first live row), HALO_OBJECT_CHECK_TEXEL (the texel whose w holds the row's own index), g_tObjectTable and g_flObjectCount first.
#ifndef HALO_OBJECT_TABLE_HLSL
#define HALO_OBJECT_TABLE_HLSL

float4 ObjectTexel( int index, int texel )
{
	return g_tObjectTable.Load( int3( ( index % 128 ) * HALO_OBJECT_TEXELS + texel, index / 128, 0 ) );
}

// The row index a renderer tint carries, one byte per channel.
int ObjectIndexFromBytes( float3 channels )
{
	float3 bytes = round( saturate( channels ) * 255.0 );
	return (int)( bytes.r + bytes.g * 256.0 + bytes.b * 65536.0 + 0.5 );
}

// Whether an index is a live row: from the first, below the object count, and stored in the row's check texel.
bool IsObjectRow( int index )
{
	return index >= HALO_OBJECT_FIRST && index < (int)g_flObjectCount && abs( ObjectTexel( index, HALO_OBJECT_CHECK_TEXEL ).w - index ) < 0.5;
}

// Whether the renderer tint holds a live row, and the index it holds.
bool FindObject( float3 tint, out int index )
{
	index = ObjectIndexFromBytes( tint );
	return IsObjectRow( index );
}

// The object's row from its renderer tint, or -1 without one.
int ObjectIndex( float3 tint )
{
	int index = ObjectIndexFromBytes( tint );
	if ( IsObjectRow( index ) )
		return index;
	return -1;
}

#endif
