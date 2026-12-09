// Halo 1's detail map blends and reflection cube map. The including shader declares g_flReflectionCube (a bindless cube index, negative for none) and g_sCubeTrilinear first.
#ifndef HALO1_MAPS_HLSL
#define HALO1_MAPS_HLSL

// A detail map over a color: 0 double biased multiply, 1 multiply, 2 double biased add.
float3 ApplyDetail( float3 color, float3 detail, float function )
{
	if ( function < 0.5 ) return saturate( color * detail * 2.0 );
	if ( function < 1.5 ) return color * detail;
	return saturate( color + 2.0 * detail - 1.0 );
}

// The reflection cube map, or nothing without one.
float3 SampleReflection( float3 dir )
{
	if ( g_flReflectionCube >= 0 )
		return Bindless::GetTextureCube( (int)round( g_flReflectionCube ) ).Sample( g_sCubeTrilinear, dir ).rgb;
	return 0;
}

#endif
