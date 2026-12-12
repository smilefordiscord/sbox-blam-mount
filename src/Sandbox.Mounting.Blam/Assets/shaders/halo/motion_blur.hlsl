// Halo 3's per-pixel motion blur (pixel shaders, after Depth.hlsl and Motion.hlsl):
// Each pixel's own motion, objects' included (s&box's object motion), at Halo's vertical strength both ways and the same 30 fps frame time scale, its length (not each axis) clamped; the camera's share fades toward the crosshair as Halo's does. A 16x16 tile max and a depth-aware gather either side (McGuire et al. 2012) blur a moving object over what's behind it.
// Parameters:
//   motion = ( expected / last frame time, 1 to blur, crosshair NDC x, y )
//   blur   = ( max blur x, y, blur scale x, y )
//   taps   = ( tap count, centre falloff, 0, s&box's motion blur strength )
#ifndef HALO_MOTION_BLUR_HLSL
#define HALO_MOTION_BLUR_HLSL

// Depths within this (s&box units) of each other are side by side, for the gather.
static const float HaloMotionBlurSoftDepth = 4.0;

// Borealis draws viewmodels in the nearest 1% of the depth buffer (GameOverlayDepthLayer: 0.99..1.0 in reverse-Z)
// after DepthChainLayer, so g_tDepthChain holds only the world behind them while the grabbed frame depth holds them.
static const float HaloMotionBlurOverlayDepth = 0.99;

bool HaloMotionBlurOn( float4 motion )
{
	return motion.y > 0.5;
}

bool HaloMotionBlurIsOverlay( Texture2D frameDepth, float2 pixel, SamplerState pointSampler )
{
	return frameDepth.SampleLevel( pointSampler, pixel * g_vInvViewportSize, 0 ).r > HaloMotionBlurOverlayDepth;
}

// Half a pixel's blur, in pixels: its motion this frame (the camera's share fading toward the crosshair), scaled to Halo's 30 fps frame and s&box's strength setting, no longer than Halo's vertical limit.
float2 HaloMotionBlurHalf( Texture2D frameDepth, float2 pixel, float4 motion, float4 blur, float4 taps, SamplerState pointSampler )
{
	if ( HaloMotionBlurIsOverlay( frameDepth, pixel, pointSampler ) )
		return 0;

	float3 world = Depth::GetWorldPosition( pixel );
	float2 camera = pixel - Motion::GetFromWorldPosition( world ).xy;
	float2 total = camera;
	if ( g_nObjectMotion != 0 )
		total = pixel - Motion::GetFromWorldPosition( world + g_tObjectMotion.SampleLevel( pointSampler, pixel * g_vInvViewportSize, 0 ).xyz ).xy;

	float2 ndc = float2( pixel.x * g_vInvViewportSize.x * 2 - 1, 1 - pixel.y * g_vInvViewportSize.y * 2 );
	float2 fromCrosshair = ndc - motion.zw;
	float fall = min( dot( fromCrosshair, fromCrosshair ) * taps.y, 1 );

	// Only fade the portion of the pixel's screen motion attributable to the camera toward the crosshair;
	// fading camera separately from (total - camera) leaves -camera * (1 - fall) on objects moving with the camera.
	float cameraLength = length( camera );
	float2 motionPx = total;
	if ( cameraLength > 1e-4 )
	{
		float2 dir = camera / cameraLength;
		float cameraShare = clamp( dot( total, dir ), 0.0, cameraLength );
		motionPx = total - dir * ( cameraShare * ( 1.0 - fall ) );
	}

	float2 v = motionPx * ( motion.x * blur.w * taps.w * 0.5 );
	float most = blur.y * g_vViewportSize.y * 0.25 * taps.w;
	float length2 = dot( v, v );
	return length2 > most * most ? v * ( most * rsqrt( length2 ) ) : v;
}

// The longest blur in a 16x16 tile, from every other pixel.
float4 HaloMotionTile( Texture2D frameDepth, float2 tilePixel, float4 motion, float4 blur, float4 taps, SamplerState pointSampler )
{
	if ( !HaloMotionBlurOn( motion ) )
		return 0;
	int2 tile = (int2)tilePixel;
	float2 best = 0;
	float bestLength = 0;
	for ( int y = 0; y < 8; y++ )
	for ( int x = 0; x < 8; x++ )
	{
		float2 pixel = tile * 16 + float2( x, y ) * 2 + 1;
		if ( pixel.x >= g_vViewportSize.x || pixel.y >= g_vViewportSize.y )
			continue;
		float2 v = HaloMotionBlurHalf( frameDepth, pixel, motion, blur, taps, pointSampler );
		float l = dot( v, v );
		if ( l > bestLength )
		{
			bestLength = l;
			best = v;
		}
	}
	return float4( best, 0, 0 );
}

// The longest of a tile's 3x3 neighbours' blurs.
float4 HaloMotionNeighbours( Texture2D tiles, float2 tilePixel )
{
	int2 size;
	tiles.GetDimensions( size.x, size.y );
	int2 tile = (int2)tilePixel;
	float2 best = 0;
	float bestLength = 0;
	for ( int y = -1; y <= 1; y++ )
	for ( int x = -1; x <= 1; x++ )
	{
		float2 v = tiles.Load( int3( clamp( tile + int2( x, y ), 0, size - 1 ), 0 ) ).xy;
		float l = dot( v, v );
		if ( l > bestLength )
		{
			bestLength = l;
			best = v;
		}
	}
	return float4( best, 0, 0 );
}

// McGuire et al.'s reconstruction filter: samples along the neighbourhood's longest blur, each counted where its own blur reaches this pixel (in front) or this pixel's reaches it (behind).
float3 HaloPerPixelMotionBlur( Texture2D source, SamplerState pointSampler, Texture2D tiles, Texture2D frameDepth, float2 uv, float2 pixel, float3 c, float4 motion, float4 blur, float4 taps, bool clampLdr )
{
	if ( HaloMotionBlurIsOverlay( frameDepth, pixel, pointSampler ) )
		return c;

	int2 size;
	tiles.GetDimensions( size.x, size.y );
	float2 longest = tiles.Load( int3( min( (int2)( pixel / 16 ), size - 1 ), 0 ) ).xy;
	float longestLength = length( longest );
	if ( longestLength < 0.5 )
		return c;

	float centreLength = max( length( HaloMotionBlurHalf( frameDepth, pixel, motion, blur, taps, pointSampler ) ), 0.5 );
	float centreDepth = Depth::GetLinear( pixel );
	int count = clamp( (int)taps.x * 2, 8, 24 );
	float jitter = frac( 52.9829189 * frac( dot( pixel, float2( 0.06711056, 0.00583715 ) ) ) ) - 0.5;

	float weightSum = 1 / centreLength;
	float3 sum = c * weightSum;
	for ( int k = 0; k < count; k++ )
	{
		float t = ( ( k + 0.5 + jitter ) / count ) * 2 - 1;
		float2 at = pixel + longest * t;
		float2 atUv = uv + longest * t * g_vInvViewportSize;
		if ( any( at < 0 ) || any( at >= g_vViewportSize ) )
			continue;
		if ( HaloMotionBlurIsOverlay( frameDepth, at, pointSampler ) )
			continue;
		float depth = Depth::GetLinear( at );
		float sampleLength = max( length( HaloMotionBlurHalf( frameDepth, at, motion, blur, taps, pointSampler ) ), 0.5 );
		float distance = abs( t ) * longestLength;
		float front = saturate( 1 - ( depth - centreDepth ) / HaloMotionBlurSoftDepth );
		float back = saturate( 1 - ( centreDepth - depth ) / HaloMotionBlurSoftDepth );
		float weight = front * saturate( 1 - distance / sampleLength ) + back * saturate( 1 - distance / centreLength )
			+ ( 1 - smoothstep( 0.95 * sampleLength, 1.05 * sampleLength, distance ) ) * ( 1 - smoothstep( 0.95 * centreLength, 1.05 * centreLength, distance ) ) * 2;
		float3 s = source.SampleLevel( pointSampler, atUv, 0 ).rgb;
		sum += ( clampLdr ? saturate( s ) : max( s, 0 ) ) * weight;
		weightSum += weight;
	}
	return sum / weightSum;
}

#endif
