//
// Halo 3's post-processing (Halo3/Halo3PostFx.cs): MCC's passes and constants.
// While it runs, Halo 3 materials write x = colour * 2^E / 1.4938 (E = this pass's auto exposure, 1.4938 the tone curve's white point) unclamped: MCC's LDR target holds min( x, 1 ) and its HDR target x / 128, both blending linear x, so one float frame holds both.
//
// Halo3PostPass picks the pass:
// 0 bright pass, frame -> quarter: a 4x4 block average of the HDR value (up to 128) and of the LDR value (up to 1), each kept by max( m - T, m * inherent bloom ) / m (m = luminance, kept in alpha), the larger of the two; T = bloom point * max( 1, 2^( E * anti-bloom ) ) / 1.4938.
// 1 downsample, source -> quarter of it: a 9 tap tent at +-2 source texels (MCC's downsample_4x4_block).
// 2 exposure measure, 20x11 -> 1x1: over 4x8 bilinear taps weighted by the auto_exposure_weight bitmap, s * log2( mean luminance ) + ( 1 - s ) * mean of log2 luminance.
// 3 exposure state, 64x1: texel 0 = ( E + the screen effects' exposure boost (what the materials and the bright pass use), E, history index, 1 ), texels 1-60 the last 60 targets, 61 = ( measure, target ), 62 = ( the E before this frame's ): updated once per frame.
// 4 copy.
// 5 horizontal blur: 5 bilinear taps of a 10th row binomial (10 120 252 120 10 / 512) half a texel down.
// 6 vertical blur: the same along y half a texel right, times Halo3PostScale.
// 7 add: original * scale + the smaller level's blur.
// 8 add (alpha): original * scale * add.a + add.
// 10 motion blur, frame -> the LDR value (min( x, 1 )): moved first by the distortion particles' offsets (halo3_distortion.shader, half res), then blurred; the HDR value isn't blurred.
//    Each pixel's own motion, objects' included (s&box's object motion), at Halo's vertical strength both ways and the same frame time scale, its length (not each axis) clamped; the camera's share fades toward the crosshair as Halo's does. A tile max (12, 13) and a depth aware gather either side (McGuire et al. 2012) blur a moving object over what's behind it.
// 14 motion velocity, frame -> full res: per-pixel blur vector, linear depth and overlay flag.
// 12 motion tiles, velocity -> 1/16: the longest blur in each 16x16 block. 13 the longest of a tile's 3x3 neighbours.
// 11 underwater, frame -> frame, after the opaque world and the sky (Halo3PostFx.BuildUnderwater): MCC's underwater fog, before the water surfaces (which fog themselves) and the transparent things.
// 15 Reach's bright pass (docs/reach/bloom.md), frame -> quarter: c = min( 4x4 block of the exposed colour E = x * 1.4938, 8 ), b = min( 2 c ( highlight bloom * lum( c ) + inherent bloom ), 64 ) with no threshold; alpha lum( c ) in frame units for the exposure measure.
// 16 Reach's downsample (downsample_4x4_gaussian), source -> quarter of it: an 8x8 box, rgb at most Halo3BloomClamp, alpha at most the measure rule's clamp.
// 17 resample: one bilinear tap (Reach's copy from the quarter screen to its fixed 288x180 level).
// Reach clamps every blur and add at Halo3BloomClamp (2 in E units); its levels hold E, and its composite adds the bloom to E.
// 9 composite: the LDR value + bloom, hue/saturation matrix, contrast, tone curve, MCC's identity colour grading LUT (* 15/16); written as linear light (MCC's composite goes to an sRGB target shown as is).
//

#include "sbox/pass.slangh"

Mode( Default );
Mode( Forward );

#include "sbox/post/shared.slangh"

struct VertexInput
{
	float3 vPositionOs : POSITION < Semantic( PosXyz ); >;
	float2 vTexCoord : TEXCOORD0 < Semantic( LowPrecisionUv ); >;
};

struct PixelInput
{
	float2 vTexCoord : TEXCOORD0;

	float4 vPositionPs : SV_Position;
	property float4 vPositionSs { get { return vPositionPs; } }
};

[shader( "vertex" )] PixelInput MainVs( VertexInput i )
{
	PixelInput o;
	o.vPositionPs = float4( i.vPositionOs.xy, 0.0f, 1.0f );
	o.vTexCoord = i.vTexCoord;
	return o;
}

#include "sbox/post/common.slangh"
#include "sbox/classes/depth.slangh"
#include "sbox/classes/motion.slangh"

RenderState( DepthEnable, false );
RenderState( DepthWriteEnable, false );
RenderState( BlendEnable, false );

Texture2D g_tSource < Attribute( "Halo3PostSource" ); SrgbRead( false ); >;
Texture2D g_tAdd < Attribute( "Halo3PostAdd" ); SrgbRead( false ); >;
Texture2D g_tBloom < Attribute( "Halo3PostBloom" ); SrgbRead( false ); >;
Texture2D g_tState < Attribute( "Halo3PostState" ); SrgbRead( false ); >;
// The distortion particles' uv offsets (Halo3Distortion), when any are drawn.
Texture2D g_tDistortion < Attribute( "Halo3PostDistortion" ); SrgbRead( false ); >;
float g_flHasDistortion < Attribute( "Halo3HasDistortion" ); Default( 0.0 ); >;
// The longest blur around each 16x16 tile (pass 13), and precomputed per-pixel blur/depth/overlay (pass 14).
Texture2D g_tTiles < Attribute( "Halo3PostTiles" ); SrgbRead( false ); >;
Texture2D g_tVelocity < Attribute( "Halo3PostVelocity" ); SrgbRead( false ); >;
Texture2D g_tFrameDepth < Attribute( "Halo3PostDepth" ); SrgbRead( false ); >;
// The LDR value after motion blur (pass 10), for the bright pass and the composite.
Texture2D g_tLdr < Attribute( "Halo3PostLdr" ); SrgbRead( false ); >;
Texture2D g_tWeights < Attribute( "Halo3PostWeights" ); SrgbRead( false ); >;
// What changes from frame to frame (Halo3PostFx.Update): texels 0-2 the hue/saturation matrix rows (Reach's colour matrix), 3 = ( contrast, exposure boost, 0, 0 ), 4 = ( motion blur's expected / last frame time, 1 to blur, crosshair NDC x, y ), 5 = ( max blur x, y, blur scale x, y ), 6 = ( taps, centre falloff, 0, s&box's motion blur strength ), 7 = ( 1 underwater, murkiness, world units per s&box unit, 0 ), 8 = ( underwater fog colour, 0 ), 9 = ( 1 for Reach's composite, half its gamma, darkness noise, additive noise ).
Texture2D g_tParams < Attribute( "Halo3PostParams" ); SrgbRead( false ); >;
SamplerState g_sLinear < Filter( Bilinear ); AddressU( CLAMP ); AddressV( CLAMP ); >;
SamplerState g_sPoint < Filter( Point ); AddressU( CLAMP ); AddressV( CLAMP ); >;

int g_nPass < Attribute( "Halo3PostPass" ); Default( 0 ); >;
float4 g_vScale < Attribute( "Halo3PostScale" ); Default4( 1.0, 1.0, 1.0, 1.0 ); >;

// Bloom point, inherent bloom, anti-bloom (camera fx); Reach: highlight bloom, inherent bloom, 0.
float3 g_vBloomThreshold < Attribute( "Halo3BloomThreshold" ); Default3( 1.2, 0.2, 0.0 ); >;
// What every Reach bloom blur and add stops at (E units); none on Halo 3.
float g_flBloomClamp < Attribute( "Halo3BloomClamp" ); Default( 1000000000.0 ); >;
// 1 when the bloom is Reach's, held in E units (the composite adds it to E).
float g_flReachBloom < Attribute( "Halo3ReachBloom" ); Default( 0.0 ); >;
// The HDR target's range: MCC writes x / 128 into a unorm target (2^render_HDR_target_stops, g_exposure.y).
float g_flHdrRange < Attribute( "Halo3HdrRange" ); Default( 128.0 ); >;
// Exposure measure: the share of log2( mean luminance ) (cfxs +0x24); 1 when Halo3PostWeights holds the weight bitmap.
float g_flMeasureMix < Attribute( "Halo3ExposureMeasureMix" ); Default( 0.0 ); >;
// The game's measure rule: x the frame value each tap stops at, y the stops the measure reads more (Halo 3: none; Reach: CameraFxOffsets).
float2 g_vMeasureRule < Attribute( "Halo3ExposureMeasureRule" ); Default2( 1000000000.0, 0.0 ); >;
float g_flHasWeights < Attribute( "Halo3HasExposureWeights" ); Default( 0.0 ); >;
// Exposure: x = the stops to start from (and the fixed exposure), y = 1 for auto exposure, z = targets that must agree (1-60), w = rate per frame; range min, max, auto exposure target brightness.
float4 g_vExposure < Attribute( "Halo3ExposureControl" ); Default4( 0.0, 1.0, 1.0, 0.01 ); >;
float3 g_vExposureRange < Attribute( "Halo3ExposureRange" ); Default3( -6.0, 6.0, -4.8365 ); >;
// Composite: tone curve min( c, x ) * ( y + z c + w c^2 ).
float4 g_vToneCurve < Attribute( "Halo3ToneCurve" ); Default4( 1.0, 1.5, 0.0, -0.5 ); >;
// Debug views (halo3_postfx_debug): 1 the bloom alone, 2 the frame without bloom, 4 the exposure as grey (-6..6 stops), 5 a linear ramp (32 steps), 6 the frame's luminance / 16, 7 the frame as it is.
int g_nDebug < Attribute( "Halo3PostDebug" ); Default( 0 ); >;

#define Luma float3( 0.299, 0.587, 0.114 )
#include "halo/halo3_tone.slangh"
#include "halo/color.slangh"
#include "halo/motion_blur.slangh"
static const int History = 60;

float2 TexelOf( Texture2D t )
{
	float2 size;
	t.GetDimensions( size.x, size.y );
	return 1.0 / size;
}

float4 Tap( float2 uv )
{
	return g_tSource.SampleLevel( g_sLinear, uv, 0 );
}

float Stops()
{
	return g_tState.Load( int3( 0, 0, 0 ) ).x;
}

// downsample_4x4_block_bloom / downsize_2x_to_bloom: c *= max( m - T, m * inherent ) / m, luminance in alpha.
float4 KeepBright( float3 c, float threshold )
{
	float m = dot( c, Luma );
	float keep = max( m - threshold, m * g_vBloomThreshold.y ) / max( m, 1e-6 );
	return float4( c * keep, m );
}

// The 4x4 block average of the HDR value (each texel up to the HDR range) about a quarter-res pixel, as MCC's bilinear taps between 2x2 texels average the target's clamped values.
float3 HdrBlock( float2 uv, float2 texel )
{
	float3 hdr = 0;
	[unroll] for ( int k = 0; k < 4; k++ )
	{
		float2 at = uv + float2( ( k & 1 ) ? 1 : -1, ( k & 2 ) ? 1 : -1 ) * texel;
		float2 base = ( floor( at / texel - 0.5 ) + 0.5 ) * texel;
		float2 f = frac( at / texel - 0.5 );
		float3 x00 = g_tSource.SampleLevel( g_sPoint, base, 0 ).rgb;
		float3 x10 = g_tSource.SampleLevel( g_sPoint, base + float2( texel.x, 0 ), 0 ).rgb;
		float3 x01 = g_tSource.SampleLevel( g_sPoint, base + float2( 0, texel.y ), 0 ).rgb;
		float3 x11 = g_tSource.SampleLevel( g_sPoint, base + texel, 0 ).rgb;
		float4 w = float4( ( 1 - f.x ) * ( 1 - f.y ), f.x * ( 1 - f.y ), ( 1 - f.x ) * f.y, f.x * f.y );
		hdr += clamp( x00, 0, g_flHdrRange ) * w.x + clamp( x10, 0, g_flHdrRange ) * w.y + clamp( x01, 0, g_flHdrRange ) * w.z + clamp( x11, 0, g_flHdrRange ) * w.w;
	}
	return hdr * 0.25;
}

// downsample_2x2_block_bloom: a multiplier rising with luminance, in E units, capped at 64 (8 stored).
float4 ReachBrightPass( float2 uv, float2 texel )
{
	float3 c = min( HdrBlock( uv, texel ) * H3WhitePoint, 8 );
	float lum = dot( c, Luma );
	return float4( min( 2 * c * ( g_vBloomThreshold.x * lum + g_vBloomThreshold.y ), 64 ), lum / H3WhitePoint );
}

// downsample_4x4_gaussian: 16 bilinear taps at +-1 and +-3 source texels, an 8x8 box.
float4 ReachDownsample( float2 uv, float2 texel )
{
	float4 sum = 0;
	[unroll] for ( int x = -3; x <= 3; x += 2 )
	{
		[unroll] for ( int y = -3; y <= 3; y += 2 )
			sum += Tap( uv + float2( x, y ) * texel );
	}
	sum /= 16;
	return float4( min( sum.rgb, g_flBloomClamp ), min( sum.a, g_vMeasureRule.x ) );
}

float4 BrightPass( float2 uv, float2 texel )
{
	float3 ldr = 0;
	[unroll] for ( int k = 0; k < 4; k++ )
		ldr += g_tLdr.SampleLevel( g_sLinear, uv + float2( ( k & 1 ) ? 1 : -1, ( k & 2 ) ? 1 : -1 ) * texel, 0 ).rgb;
	float threshold = g_vBloomThreshold.x * max( 1, exp2( Stops() * g_vBloomThreshold.z ) ) / H3WhitePoint;
	return max( KeepBright( HdrBlock( uv, texel ), threshold ), KeepBright( ldr * 0.25, threshold ) );
}

float4 Downsample( float2 uv, float2 texel )
{
	float4 sum = Tap( uv ) * 0.25;
	sum += ( Tap( uv + texel * float2( -2, 0 ) ) + Tap( uv + texel * float2( 2, 0 ) ) + Tap( uv + texel * float2( 0, -2 ) ) + Tap( uv + texel * float2( 0, 2 ) ) ) * 0.125;
	sum += ( Tap( uv + texel * float2( -2, -2 ) ) + Tap( uv + texel * float2( 2, -2 ) ) + Tap( uv + texel * float2( -2, 2 ) ) + Tap( uv + texel * float2( 2, 2 ) ) ) * 0.0625;
	return sum;
}

// exposure_downsample as compiled: 4 columns (-3..3) by 8 rows (-7..7) of source texels about the middle, so only the screen's centre counts.
float4 MeasureExposure( float2 uv, float2 texel )
{
	float3 sum = 0;
	[unroll] for ( int x = -3; x <= 3; x += 2 )
	{
		[unroll] for ( int y = -7; y <= 7; y += 2 )
		{
			float2 at = uv + float2( x, y ) * texel;
			float w = g_flHasWeights > 0.5 ? g_tWeights.SampleLevel( g_sLinear, at, 0 ).g : 1.0;
			float l = min( g_tSource.SampleLevel( g_sLinear, at, 0 ).a, g_vMeasureRule.x );
			sum += w * float3( log2( l + 1e-5 ), l, 1 );
		}
	}
	float2 mean = sum.xy / max( sum.z, 1e-6 );
	return float4( g_flMeasureMix * log2( mean.y + 1e-5 ) + ( 1 - g_flMeasureMix ) * mean.x + g_vMeasureRule.y, mean.y, 0, 1 );
}

// Exposure update: target = clamp( auto ? brightness + E_before - measure : fixed, min, max ); E moves by min( 0.05 |E - target|, rate ) of the way, only when the last n targets are all on the same side of it.
float4 ExposureState( int texel )
{
	float4 last = g_tState.Load( int3( 0, 0, 0 ) );
	float earlier = g_tState.Load( int3( History + 2, 0, 0 ) ).x;
	bool fresh = !( last.w > 0.5 && last.w < 1.5 ) || !( abs( last.y ) < 64 ) || !( abs( earlier ) < 64 );
	float e = fresh ? g_vExposure.x : last.y;
	float before = fresh ? e : earlier;
	int at = fresh ? 0 : (int)last.z;

	float measure = g_tAdd.Load( int3( 0, 0, 0 ) ).x;
	float target = g_vExposure.y > 0.5 ? g_vExposureRange.z + before - measure : g_vExposure.x;
	target = clamp( target, g_vExposureRange.x, g_vExposureRange.y );
	int slot = at % History;

	if ( texel >= 1 && texel <= History )
	{
		if ( texel - 1 == slot )
			return float4( target, 0, 0, 1 );
		return fresh ? float4( e, 0, 0, 1 ) : g_tState.Load( int3( texel, 0, 0 ) );
	}
	if ( texel == History + 1 )
		return float4( measure, target, 0, 1 );
	if ( texel == History + 2 )
		return float4( e, 0, 0, 1 );
	if ( texel > History )
		return 0;

	float lowest = target, highest = target;
	int agree = (int)clamp( g_vExposure.z, 1, History );
	for ( int k = 1; k < agree; k++ )
	{
		float t = fresh ? e : g_tState.Load( int3( 1 + ( slot - k + History ) % History, 0, 0 ) ).x;
		lowest = min( lowest, t );
		highest = max( highest, t );
	}
	float next = e;
	if ( lowest > e || highest < e )
	{
		float a = min( 0.05 * abs( e - target ), saturate( g_vExposure.w ) );
		next = e + a * ( target - e );
	}
	float boost = g_tParams.Load( int3( 3, 0, 0 ) ).y;
	return float4( next + boost, next, ( slot + 1 ) % History, 1 );
}

float4 BlurHorizontal( float2 uv, float2 texel )
{
	float4 sum = Tap( uv + texel * float2( -4.1, 0.5 ) ) * 10;
	sum += Tap( uv + texel * float2( -2.3, 0.5 ) ) * 120;
	sum += Tap( uv + texel * float2( -0.5, 0.5 ) ) * 252;
	sum += Tap( uv + texel * float2( 1.3, 0.5 ) ) * 120;
	sum += Tap( uv + texel * float2( 3.1, 0.5 ) ) * 10;
	return min( sum / 512, g_flBloomClamp );
}

float4 BlurVertical( float2 uv, float2 texel )
{
	float4 sum = Tap( uv + texel * float2( 0.5, -4.1 ) ) * 0.0195312;
	sum += Tap( uv + texel * float2( 0.5, -2.3 ) ) * 0.234375;
	sum += Tap( uv + texel * float2( 0.5, -0.5 ) ) * 0.492188;
	sum += Tap( uv + texel * float2( 0.5, 1.3 ) ) * 0.234375;
	sum += Tap( uv + texel * float2( 0.5, 3.1 ) ) * 0.0195312;
	return min( sum * g_vScale, g_flBloomClamp );
}

float4 Composite( float2 uv )
{
	float4 frame = g_tSource.SampleLevel( g_sPoint, uv, 0 );
	float3 bloom = g_tBloom.SampleLevel( g_sLinear, uv, 0 ).rgb;
	if ( g_nDebug == 1 )
		return float4( bloom, frame.a );
	if ( g_nDebug == 2 )
		bloom = 0;
	if ( g_nDebug == 4 )
		return float4( saturate( ( Stops() + 6 ) / 12 ).xxx, frame.a );
	if ( g_nDebug == 5 )
		return float4( ( floor( uv.x * 32 ) / 31 ).xxx, frame.a );
	if ( g_nDebug == 6 )
		return float4( saturate( dot( frame.rgb, Luma ) / 16 ).xxx, frame.a );
	if ( g_nDebug == 7 )
		return float4( saturate( frame.rgb ), frame.a );

	// Reach's composite (docs/reach/fog-composite.md §4.2): the exposed colour (x times the white point the materials divide by) plus bloom to the power of half its gamma, through its screen effects' colour matrix, then film grain; it shows that value as it is, so it goes out as the light the display would make of it.
	float4 reach = g_tParams.Load( int3( 9, 0, 0 ) );
	if ( reach.x > 0.5 )
	{
		float3 exposed = g_tLdr.SampleLevel( g_sPoint, uv, 0 ).rgb * H3WhitePoint + bloom * ( g_flReachBloom > 0.5 ? 1 : H3WhitePoint );
		float4 encoded = float4( pow( max( exposed, 0 ), reach.y ), 1 );
		float3 matrixed = saturate( float3( dot( encoded, g_tParams.Load( int3( 0, 0, 0 ) ) ), dot( encoded, g_tParams.Load( int3( 1, 0, 0 ) ) ), dot( encoded, g_tParams.Load( int3( 2, 0, 0 ) ) ) ) );
		// White noise per pixel and frame in place of Reach's tiled noise texture.
		float2 pixel = floor( uv * g_vViewportSize ) + frac( g_flTime * float2( 61.7, 97.3 ) ) * 4096;
		float n = frac( sin( dot( pixel, float2( 12.9898, 78.233 ) ) ) * 43758.5453 );
		return float4( GammaToLinear( matrixed * ( 1 + ( 2 * n - 1 ) * reach.z ) + n * reach.w ), frame.a );
	}

	// The LDR target holds x up to 1, motion blurred.
	float4 c = float4( g_tLdr.SampleLevel( g_sPoint, uv, 0 ).rgb + bloom, 1 );
	float3 graded = float3( dot( c, g_tParams.Load( int3( 0, 0, 0 ) ) ), dot( c, g_tParams.Load( int3( 1, 0, 0 ) ) ), dot( c, g_tParams.Load( int3( 2, 0, 0 ) ) ) );
	float contrast = g_tParams.Load( int3( 3, 0, 0 ) ).x;
	float average = dot( graded, 0.333 );
	if ( average > 0 )
		graded *= exp2( log2( average ) * contrast ) / average;

	// MCC's identity colour grading LUT holds trunc( 255 i / 16 ) at texel i but is sampled at c * 15/16 + 1/32 as if it held i / 15: c * 15/16, white at 239/255.
	return float4( H3ToneCurve( graded, g_vToneCurve ) * ( 15.0 / 16.0 ), frame.a );
}

// MCC's underwater pass (water_ripple shadow_apply) on the LDR value: fog + 0.5 * e^( -murkiness * distance ) * ( scene - fog ), written to its HDR target too, so the value is clipped.
float3 Underwater( float3 c, float2 uv )
{
	float4 water = g_tParams.Load( int3( 7, 0, 0 ) );
	if ( water.x < 0.5 )
		return c;
	float3 fog = g_tParams.Load( int3( 8, 0, 0 ) ).rgb;
	float d = length( Depth::GetWorldPosition( uv * g_vViewportSize ) - g_vCameraPositionWs ) * water.z;
	return max( fog + 0.5 * min( exp( -water.y * d ), 1 ) * ( c - fog ), 0 );
}

float4 MotionVelocity( float2 pixel )
{
	return HaloMotionVelocity( g_tFrameDepth, pixel, g_tParams.Load( int3( 4, 0, 0 ) ), g_tParams.Load( int3( 5, 0, 0 ) ), g_tParams.Load( int3( 6, 0, 0 ) ), g_sPoint );
}

float4 MotionTile( float2 tilePixel )
{
	return HaloMotionTile( g_tVelocity, tilePixel, g_tParams.Load( int3( 4, 0, 0 ) ) );
}

float4 MotionNeighbours( float2 tilePixel )
{
	return HaloMotionNeighbours( g_tSource, tilePixel );
}

float4 MotionBlur( float2 uv, float2 pixel )
{
	if ( g_flHasDistortion > 0.5 )
		uv += g_tDistortion.SampleLevel( g_sLinear, uv, 0 ).xy;
	float3 c = saturate( g_tSource.SampleLevel( g_sLinear, uv, 0 ).rgb );
	float4 motion = g_tParams.Load( int3( 4, 0, 0 ) );
	if ( !HaloMotionBlurOn( motion ) )
		return float4( c, 1 );
	return float4( HaloPerPixelMotionBlur( g_tSource, g_sPoint, g_tTiles, g_tVelocity, uv, pixel, c, g_tParams.Load( int3( 6, 0, 0 ) ), true ), 1 );
}

[shader( "pixel" )] float4 MainPs( PixelInput i ) : SV_Target0
{
	float2 uv = i.vTexCoord;
	float2 texel = TexelOf( g_tSource );

	switch ( g_nPass )
	{
		case 0: return BrightPass( uv, texel );
		case 1: return Downsample( uv, texel );
		case 2: return MeasureExposure( uv, texel );
		case 3: return ExposureState( (int)i.vPositionSs.x );
		case 4: return g_tSource.Load( int3( (int)i.vPositionSs.x, (int)i.vPositionSs.y, 0 ) );
		case 5: return BlurHorizontal( uv, texel );
		case 6: return BlurVertical( uv, texel );
		case 7: return float4( min( g_tSource.SampleLevel( g_sLinear, uv, 0 ).rgb * g_vScale.rgb + g_tAdd.SampleLevel( g_sLinear, uv, 0 ).rgb, g_flBloomClamp ), 1 );
		case 15: return ReachBrightPass( uv, texel );
		case 16: return ReachDownsample( uv, texel );
		case 17: return g_tSource.SampleLevel( g_sLinear, uv, 0 );
		case 10: return MotionBlur( uv, i.vPositionSs.xy );
		case 12: return MotionTile( i.vPositionSs.xy );
		case 13: return MotionNeighbours( i.vPositionSs.xy );
		case 14: return MotionVelocity( i.vPositionSs.xy );
		case 11:
		{
			float4 frame = g_tSource.Load( int3( (int)i.vPositionSs.x, (int)i.vPositionSs.y, 0 ) );
			return float4( Underwater( saturate( frame.rgb ), uv ), frame.a );
		}
		case 8:
		{
			float4 add = g_tAdd.SampleLevel( g_sLinear, uv, 0 );
			return float4( g_tSource.SampleLevel( g_sLinear, uv, 0 ).rgb * g_vScale.rgb * add.a + add.rgb, add.a );
		}
	}
	return Composite( uv );
}
