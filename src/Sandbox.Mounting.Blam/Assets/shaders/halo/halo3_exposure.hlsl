// Halo 3's auto exposure while its post-processing runs. The including shader declares g_flHdr (1 while it runs) and g_flExposureState (its state's bindless index, negative for none) first.
#ifndef HALO3_EXPOSURE_HLSL
#define HALO3_EXPOSURE_HLSL

// Whether the exposure comes from the auto exposure's state.
bool H3LiveExposure()
{
	return g_flHdr > 0.5 && g_flExposureState >= 0;
}

// The auto exposure's stops (the state's texel 0's x).
float H3LiveStops()
{
	return Bindless::GetTexture2D( (int)round( g_flExposureState ) ).Load( int3( 0, 0, 0 ) ).x;
}

#endif
