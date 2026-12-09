// The depth buffer for flare occlusion tests (pixel shaders, after common/pixel.hlsl).
#ifndef HALO_SCENE_DEPTH_HLSL
#define HALO_SCENE_DEPTH_HLSL

// s&box keeps reverse-Z depth 0-0.02 for the 3D skybox; the world is drawn over 0.02-1.
static const float WorldMinZ = 0.02;

// The depth buffer at a pixel, normalized (0 far, 1 near) to compare with projected z / w.
// A first person weapon and its flares can draw in s&box's overlay layer, whose viewport depth is 0.99-1 while the depth buffer still holds the world (and the weapon, prepassed at its real depth) over 0.02-1, so there it normalizes to the world's range instead.
float SceneDepth( float2 pixel )
{
	if ( g_flViewportMinZ > 0.5 )
		return RemapValClamped( Depth::Get( pixel ), WorldMinZ, 1.0, 0.0, 1.0 );
	return Depth::GetNormalized( pixel );
}

// The linear depth at a pixel, or as far as it gets where nothing wrote depth (the sky's layers don't).
float SceneLinearDepth( float2 pixel )
{
	float raw = Depth::Get( pixel );
	return raw > 0 ? Depth::GetLinear( pixel ) : 1e9;
}

#endif
