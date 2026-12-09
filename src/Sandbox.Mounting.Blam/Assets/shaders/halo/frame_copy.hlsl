// Reading s&box's copy of the frame (FrameBufferCopyTexture), which can be larger than the viewport.
#ifndef HALO_FRAME_COPY_HLSL
#define HALO_FRAME_COPY_HLSL

#include "color.hlsl"

// Where a point of the viewport (0-1) is in the copy.
float2 FrameCopyUv( float2 screenUv )
{
	return screenUv * g_vFrameBufferCopyInvSizeAndUvScale.zw;
}

// Where a pixel position (SV_Position) is in the copy.
float2 PixelFrameCopyUv( float2 pixel )
{
	return pixel * g_vInvViewportSize * g_vFrameBufferCopyInvSizeAndUvScale.zw;
}

// What a colour adds in gamma space over a linear background colour.
float3 AddedInGammaSpaceOver( float3 behind, float3 added )
{
	float3 clamped = saturate( behind );
	return max( GammaToLinear( saturate( LinearToGamma( clamped ) + added ) ) - clamped, 0 );
}

// What a colour adds to the frame where Halo adds it in its gamma space frame buffer: the sum is taken in gamma space against the copy and the difference returned.
float3 AddedInGammaSpace( Texture2D frameCopy, SamplerState copySampler, float2 pixel, float3 added )
{
	return AddedInGammaSpaceOver( frameCopy.SampleLevel( copySampler, PixelFrameCopyUv( pixel ), 0 ).rgb, added );
}

#endif
