// A material's parameter texture (MaterialParamTable.cs): one float4 texel per slot, reached by the bindless index the material holds.
// Each shader declares its index and names its own macros over these, since MaterialParamTable reads the layout from that shader's defines.
#ifndef HALO_PARAM_TABLE_HLSL
#define HALO_PARAM_TABLE_HLSL

// A slot's value, or the fallback while the material has no parameter texture (a negative index).
float4 HaloParam( float table, int slot, float4 fallback )
{
	int index = (int)round( table );
	float4 v = Bindless::GetTexture2D( max( index, 0 ) ).Load( int3( slot, 0, 0 ) );
	return index < 0 ? fallback : v;
}

// A texture slot's texture by the bindless index in the slot's x.
#define HaloParamTexture( table, slot ) Bindless::GetTexture2D( max( (int)round( HaloParam( table, slot, float4( -1.0, 0.0, 0.0, 0.0 ) ).x ), 0 ) )

#endif
