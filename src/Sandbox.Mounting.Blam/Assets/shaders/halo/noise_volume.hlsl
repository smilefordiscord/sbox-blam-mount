// Plasma noise volumes. The including shader declares g_sVolumeWrap (trilinear, wrapping) first.
#ifndef HALO_NOISE_VOLUME_HLSL
#define HALO_NOISE_VOLUME_HLSL

// A 3D noise volume by its bindless index at uvw in volume lengths; mid grey without one.
float4 SampleNoiseVolume( float volumeIndex, float3 uvw )
{
	if ( volumeIndex < 0 )
		return 0.5;
	return Bindless::GetTexture3D( (int)round( volumeIndex ) ).Sample( g_sVolumeWrap, uvw );
}

#endif
