//
// Halo 2's HUD shader templates (shaders\hud\*), drawn into a layer the way Halo blends them: in gamma space.
//
// Halo 2 draws its HUD into an 8-bit gamma space frame. HudRenderer draws every widget here instead, into a layer
// cleared to nothing, as premultiplied colour and coverage with blend ONE, INV_SRC_ALPHA, so each widget's own
// blend composes into one (C, A) pair: a SRC_ALPHA, INV_SRC_ALPHA widget writes (rgb * a, a), shield_test's
// ONE, INV_SRC_ALPHA writes (rgb, a) as it is, and an additive draw writes (rgb, 0). halo2_hud_composite.shader then
// lays the layer over the frame in gamma space: frame' = C + frame * (1 - A).
//
// Each template is Halo 2's pixel shader with its constants c1-c8 as the widget sets them (HudRenderer): the tag's
// constants, their animations by HUD input, and the engine's externs (HUD_global_fade, HUD_custom_1-3). The bitmap
// is read as Halo's bytes, not sRGB decoded, since the meters compare its channels with values.
//

HEADER
{
	Description = "Halo 2 HUD widgets, accumulated in gamma space";
	DevShader = true;
}

MODES
{
	Default();
	Forward();
}

COMMON
{
	#include "sbox/system.slangh"
	#include "sbox/view.slangh"
}

// s&box's Vertex, filled by HudRenderer.
struct VertexInput
{
	// Clip space (the layer covers the screen).
	float3 vPosition : POSITION < Semantic( None ); >;
	float4 vUnused0 : COLOR0 < Semantic( None ); >;
	float3 vUnused1 : NORMAL < Semantic( None ); >;
	// xy: the bitmap's uv; zw: the quad's own 0-1 position, for the motion sensor.
	float4 vUv : TEXCOORD0 < Semantic( None ); >;
	// The vertex colour: a glyph's text colour (Halo's COLOR0).
	float4 vColor : TEXCOORD1 < Semantic( None ); >;
	float4 vUnused2 : TANGENT < Semantic( None ); >;
};

struct PixelInput
{
	float4 vPositionPs : SV_Position;
	float4 vUv : TEXCOORD0;
	float4 vColor : TEXCOORD1;
};

VS
{
	PixelInput MainVs( VertexInput i )
	{
		PixelInput o;
		o.vPositionPs = float4( i.vPosition.xy, 0.5, 1.0 );
		o.vUv = i.vUv;
		o.vColor = i.vColor;
		return o;
	}
}

PS
{
	RenderState( DepthEnable, false );
	RenderState( DepthWriteEnable, false );
	RenderState( CullMode, NONE );
	RenderState( BlendEnable, true );
	RenderState( SrcBlend, ONE );
	RenderState( DstBlend, INV_SRC_ALPHA );
	RenderState( BlendOp, ADD );
	RenderState( SrcBlendAlpha, ONE );
	RenderState( DstBlendAlpha, INV_SRC_ALPHA );
	RenderState( BlendOpAlpha, ADD );

	SamplerState g_sHud < Filter( Bilinear ); AddressU( CLAMP ); AddressV( CLAMP ); >;

	// The widget's bitmap frame (Halo's extern 16) or the font page (extern 15); waypoint_emblem's background.
	Texture2D g_tHud < Attribute( "Halo2HudTexture" ); SrgbRead( false ); >;
	// waypoint_emblem's foreground; the motion sensor's sweep.
	Texture2D g_tHud2 < Attribute( "Halo2HudTexture2" ); SrgbRead( false ); >;
	// The motion sensor's sweep mask.
	Texture2D g_tHud3 < Attribute( "Halo2HudTexture3" ); SrgbRead( false ); >;

	float g_flTemplate < Attribute( "Halo2HudTemplate" ); Default( 0.0 ); >;
	float4 g_vC1 < Attribute( "Halo2HudC1" ); Default4( 0.0, 0.0, 0.0, 0.0 ); >;
	float4 g_vC2 < Attribute( "Halo2HudC2" ); Default4( 0.0, 0.0, 0.0, 0.0 ); >;
	float4 g_vC3 < Attribute( "Halo2HudC3" ); Default4( 0.0, 0.0, 0.0, 0.0 ); >;
	float4 g_vC4 < Attribute( "Halo2HudC4" ); Default4( 0.0, 0.0, 0.0, 0.0 ); >;
	float4 g_vC5 < Attribute( "Halo2HudC5" ); Default4( 0.0, 0.0, 0.0, 0.0 ); >;
	float4 g_vC6 < Attribute( "Halo2HudC6" ); Default4( 0.0, 0.0, 0.0, 0.0 ); >;
	float4 g_vC7 < Attribute( "Halo2HudC7" ); Default4( 0.0, 0.0, 0.0, 0.0 ); >;
	float4 g_vC8 < Attribute( "Halo2HudC8" ); Default4( 0.0, 0.0, 0.0, 0.0 ); >;

	// The motion sensor's blips, two entries each: (x, y, half size, 0) in its 128 x 128 space, then the colour.
	StructuredBuffer<float4> g_Blips < Attribute( "Halo2HudBlips" ); >;

	// Templates, HudRenderer.Template's values.
	#define T_SIMPLE_FLASH 1
	#define T_SIMPLE_CUSTOM 2
	#define T_GRADIENT_FLASH 3
	#define T_METER 4
	#define T_SHIELD 5
	#define T_TEXT_FLASH 6
	#define T_DASHLIGHT 7
	#define T_EMBLEM 8
	#define T_TEXT 9
	#define T_MOTION_SENSOR 10

	// Straight colour and alpha to the layer's premultiplied pair.
	float4 Over( float3 rgb, float a ) { return float4( rgb * a, a ); }

	// The bitmap's full size image, as MCC samples its mipless HUD bitmaps; the reticles' 2x art draws at about half size, where a lower mip would halve their resolution.
	float4 SampleFull( Texture2D tex, float2 uv )
	{
		float2 size;
		tex.GetDimensions( size.x, size.y );
		float2 dx = ddx( uv ) * 0.25;
		float2 dy = ddy( uv ) * 0.25;
		float footprint = 4 * max( length( dx * size ), length( dy * size ) );
		// Past two texels a pixel one bilinear tap skips texels, so four taps spread over the pixel keep thin lines.
		[branch] if ( footprint > 2 )
		{
			return 0.25 * ( tex.SampleLevel( g_sHud, uv - dx - dy, 0 ) + tex.SampleLevel( g_sHud, uv + dx - dy, 0 )
				+ tex.SampleLevel( g_sHud, uv - dx + dy, 0 ) + tex.SampleLevel( g_sHud, uv + dx + dy, 0 ) );
		}
		return tex.SampleLevel( g_sHud, uv, 0 );
	}

	// hud\widget_simple_flash: c1 colour lerped to the flash colour c2 by c1.w; c2.w fade.
	float4 SimpleFlash( float4 t )
	{
		return Over( saturate( g_vC1.rgb * ( 1 - g_vC1.w ) + g_vC2.rgb * g_vC1.w ), saturate( t.a * g_vC2.w ) );
	}

	// hud\widget_gradient_flash: green picks the body gradient (c3 to c2, flashing c5 to c4), blue the edge colour
	// (c6, flashing c7); c1.w flash, c6.w fade.
	float4 GradientFlash( float4 t )
	{
		float f = saturate( g_vC1.w );
		float3 body = saturate( lerp( g_vC3.rgb, g_vC2.rgb, t.g ) );
		float3 flash = saturate( lerp( g_vC5.rgb, g_vC4.rgb, t.g ) );
		body = min( 1, flash * f + body * ( 1 - f ) );
		float3 edge = saturate( g_vC6.rgb * ( 1 - f ) + g_vC7.rgb * f );
		return Over( body * ( 1 - t.b ) + edge * t.b, saturate( t.a * g_vC6.w ) );
	}

	// hud\ammo_meter, widget_legacy_meter and widget_meter_custom: lit where blue is at most the value c2.w, with
	// the c4-c5 gradient by blue, else the empty colour c6; lit texels add green to the coverage; c8.w fade.
	float4 Meter( float4 t )
	{
		float on = round( g_vC2.w - t.b + 0.501961 );
		float3 gradient = saturate( g_vC4.rgb * ( 1 - t.b ) + g_vC5.rgb * t.b );
		float3 rgb = saturate( on * ( gradient - g_vC6.rgb ) + g_vC6.rgb );
		float a = saturate( min( 1, saturate( on ) * t.g + t.a ) * g_vC8.w );
		return Over( rgb, a );
	}

	// hud\shield_test, blend ONE, INV_SRC_ALPHA: blue is the meter ramp, alpha the coverage.
	// c1 low and c3 high colour with c1.w the shield, c4 the lost-shield highlight with c4.w its trailing value,
	// c5 the colour past it, c6.w the meter's transparency, c7.w fade.
	float4 Shield( float4 t )
	{
		if ( t.a - 0.0001 < 0 ) discard;
		float k = min( 1, 8 * t.b );
		float3 col = saturate( lerp( g_vC1.rgb, g_vC3.rgb, k ) );
		col = saturate( col + max( 0, 1 - 2 * saturate( 4 * ( g_vC1.w - t.b ) ) ) * g_vC4.rgb );
		float s = round( clamp( t.b - g_vC4.w + 0.5, -1, 1 ) );
		col = saturate( col + s * ( g_vC5.rgb - col ) );
		col = saturate( col * g_vC7.w );
		return float4( t.a * col, saturate( ( 1 - saturate( s * ( 1 - g_vC6.w ) + g_vC6.w ) ) * g_vC7.w ) );
	}

	// hud\text_flash: the vertex colour v picks the c1/c2 flash pair (alpha c5.w) over the c3/c4 pair (alpha
	// c6.w), times the glyph; c2.w fade.
	float4 TextFlash( float4 t, float4 vertex )
	{
		float3 v = saturate( vertex.rgb );
		float3 a = saturate( g_vC1.rgb * ( 1 - g_vC1.w ) + g_vC2.rgb * g_vC1.w );
		float3 b = saturate( g_vC3.rgb * ( 1 - g_vC3.w ) + g_vC4.rgb * g_vC3.w );
		float3 col = min( 1, v * a + ( 1 - v ) * b );
		float alpha = saturate( v.b * g_vC5.w + ( 1 - v.b ) * g_vC6.w );
		return Over( col * t.rgb, alpha * saturate( t.a * g_vC2.w ) );
	}

	// hud\dashlight_generic: red and green tint by c4 and c5, blue the pulse highlight c6 by c3.z; c1.w alpha.
	float4 Dashlight( float4 t )
	{
		float3 col = saturate( saturate( t.r * g_vC4.rgb ) + g_vC5.rgb * t.g );
		float k = saturate( t.b * g_vC3.z );
		return Over( saturate( ( 1 - k ) * col + k * g_vC6.rgb ), saturate( t.a * g_vC1.w ) );
	}

	// hud\waypoint_emblem: the background (red and blue tinted by c3 and c4, green plus alpha its coverage) under
	// the foreground (red by c5, blue by c6, green c5.w its coverage, c7.w its toggle); c8.w fade.
	float4 Emblem( float4 bg, float4 fg )
	{
		float3 back = min( 1, saturate( bg.r * g_vC3.rgb ) + saturate( bg.b * g_vC4.rgb ) );
		float backA = min( 1, bg.g + bg.a );
		float3 fgB = saturate( fg.b * g_vC6.rgb );
		float3 fgR = saturate( fg.r * g_vC5.rgb );
		float fgG = saturate( fg.g * g_vC5.w );
		float3 front = saturate( fgR * g_vC7.w );
		float frontA = min( 1, ( 1 - fgG ) * fg.a + fgG );
		front = min( 1, ( 1 - fgG ) * fgB + front );
		float3 rgb = ( 1 - frontA ) * back + front;
		float a = saturate( min( 1, ( 1 - frontA ) * backA + frontA ) * g_vC8.w );
		return Over( rgb, a );
	}

	// The motion sensor, worked out per pixel of its square: the blips by MAX into a cleared target, the sweep
	// (scaled 1/c1.x about the centre) over them with ONE, SRC_ALPHA, then the mask's alpha with ZERO, SRC_ALPHA,
	// all added to the screen. c1.y: blip count; c2: the sweep colour; c1.w fade.
	float4 MotionSensor( float2 quad )
	{
		float2 p = quad * 128.0;
		float3 dst = 0;
		int count = (int)g_vC1.y;
		for ( int k = 0; k < count; k++ )
		{
			float4 blip = g_Blips[k * 2];
			float2 uv = ( p - blip.xy ) / ( 2 * blip.z ) + 0.5;
			if ( any( uv < 0 ) || any( uv > 1 ) ) continue;
			dst = max( dst, saturate( g_tHud.SampleLevel( g_sHud, uv, 0 ).rgb * g_Blips[k * 2 + 1].rgb * g_vC1.w ) );
		}

		float2 ndc = float2( quad.x * 2 - 1, 1 - quad.y * 2 );
		float2 suv = float2( 0.5 - g_vC1.x * 0.5 * ndc.y, 0.5 + g_vC1.x * 0.5 * ndc.x );
		float4 sweep = ( any( suv < 0 ) || any( suv > 1 ) ) ? 0 : g_tHud2.SampleLevel( g_sHud, suv, 0 );
		dst = saturate( sweep.rgb * g_vC2.rgb * g_vC1.w + dst * max( sweep.a, 0.19216 ) );
		dst *= g_tHud3.SampleLevel( g_sHud, quad, 0 ).a;
		return float4( dst * g_vC1.w, 0 );
	}

	float4 MainPs( PixelInput i ) : SV_Target0
	{
		int template = (int)g_flTemplate;
		if ( template == T_MOTION_SENSOR ) return MotionSensor( i.vUv.zw );

		float4 t = saturate( SampleFull( g_tHud, i.vUv.xy ) );
		if ( template == T_SIMPLE_FLASH ) return SimpleFlash( t );
		if ( template == T_SIMPLE_CUSTOM ) return Over( saturate( g_vC1.rgb ), saturate( t.a * g_vC1.w ) );
		if ( template == T_GRADIENT_FLASH ) return GradientFlash( t );
		if ( template == T_METER ) return Meter( t );
		if ( template == T_SHIELD ) return Shield( t );
		if ( template == T_TEXT_FLASH ) return TextFlash( t, i.vColor );
		if ( template == T_DASHLIGHT ) return Dashlight( t );
		if ( template == T_EMBLEM ) return Emblem( t, saturate( SampleFull( g_tHud2, i.vUv.xy ) ) );

		// Plain text in a colour: the HUD messages and player names.
		return Over( t.rgb * i.vColor.rgb, t.a * i.vColor.a );
	}
}
