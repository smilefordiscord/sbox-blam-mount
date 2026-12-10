#ifndef HALO_STOCK_LIGHT_HLSL
#define HALO_STOCK_LIGHT_HLSL

// s&box lights on the Halo CE and Halo 2 shaders. The mount marks a Halo light it makes (Halo CE's dynamic lights, Halo 2's light tags) by its transmissive contribution, and those shaders light it Halo's way.
// Every other light (Sandbox's flashlight, a stock light a game places) is read as Borealis's lighting.slangh reads it: its colour by its distance falloff and spot cone, or by its cookie in place of the cone, shadowed by its shadow map.

bool IsHaloLight( BinnedLight data )
{
	return data.IsTransmissiveEnabled();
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

#endif
