#ifndef HALO_STOCK_LIGHT_HLSL
#define HALO_STOCK_LIGHT_HLSL

// s&box lights on the Halo CE and Halo 2 shaders. The mount marks a Halo light it makes (Halo CE's dynamic lights, Halo 2's light tags) by turning its transmissive contribution off, and those shaders light it Halo's way.
// s&box turns transmissive on for every light by default (Sandbox's flashlight has it), so it marks the lights that aren't Halo's; marked by having it, the flashlight was lit Halo's way at its full 12.7 colour.
// Every other light (Sandbox's flashlight, a stock light a game places) is read as Borealis's lighting.slangh reads it: its colour by its distance falloff and spot cone, or by its cookie in place of the cone, shadowed by its shadow map.
// Its light is linear, so it goes onto the gamma space Halo colour as s&box adds it to the frame (AddLinearLight), not added in gamma space, which brightened and widened it.

bool IsHaloLight( BinnedLight data )
{
	return !data.IsTransmissiveEnabled();
}

// A stock light's colour reaching a point, 0 outside its radius or cone, before N.L.
float3 StockLightColor( BinnedLight data, float3 positionWs, float3 vertexNormalWs, float2 positionSs )
{
	float3 ray = data.GetPosition() - positionWs;
	float distanceSquared = dot( ray, ray );
	if ( distanceSquared > data.RadiusSquared )
		return 0;

	float3 toLightWs = ray * rsqrt( max( distanceSquared, 1e-8 ) );
	float toCone = dot( toLightWs, -data.GetDirection() ) - data.SpotLightInnerOuterConeCosines.y;
	if ( toCone <= 0 )
		return 0;

	float visibility = LightShadow::Visibility( data, positionWs, vertexNormalWs, positionSs, 1, true );
	if ( visibility <= 0 )
		return 0;

	float3 color = data.Color * CalculateDistanceFalloff( distanceSquared, data.LinearFalloff, data.QuadraticFalloff, data.FalloffBias, 1.0 ) * visibility;
	if ( data.HasLightCookie() )
	{
		float4 cookie = data.SampleLightCookie( data.GetCookieUV( positionWs ) );
		return color * cookie.rgb * cookie.a;
	}
	return color * toCone * data.SpotLightInnerOuterConeCosines.z;
}

// A gamma space colour with linear light (albedo x light, in linear) added to it.
float3 AddLinearLight( float3 gammaColor, float3 linearLight )
{
	return saturate( SrgbLinearToGamma( SrgbGammaToLinear( saturate( gammaColor ) ) + linearLight ) );
}

#endif
