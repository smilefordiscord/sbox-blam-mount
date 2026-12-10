// A Halo CE dynamic light (fires, flashing lights, vehicle headlights) on the level, shared by Halo 1's level and the Halo 3 levels a game puts CE objects on (pixel shaders, after common/pixel.hlsl).
#ifndef HALO1_LEVEL_LIGHT_HLSL
#define HALO1_LEVEL_LIGHT_HLSL

// The mount marks Halo CE's lights (ObjectLights, EffectBuilder, projectiles) by their transmissive contribution; Halo 3's effect lights have a negative linear falloff instead.
bool IsHalo1Light( BinnedLight data )
{
	return data.Type != LightType::LightTypeDirectional && data.IsTransmissiveEnabled() && data.LinearFalloff >= 0;
}

// Halo's own (gamma space) light value it adds to the lightmap: color times gel times its distance attenuation times N.L, diffuse only.
// A spot light with a gel (the flashlight, headlights) is cut off at its cone and shaped by the gel alone, with no soft edge; one without keeps the cone's falloff.
float3 Halo1LevelLight( BinnedLight data, float3 positionWs, float3 normalWs )
{
	float3 ray = data.GetPosition() - positionWs;
	float distance = length( ray );
	float3 toLight = ray / max( distance, 0.0001 );

	float3 color = data.Color;
	float cone = 1;
	if ( data.IsSpotLight() )
	{
		float toCone = dot( toLight, -data.GetDirection() ) - data.SpotLightInnerOuterConeCosines.y;
		if ( toCone <= 0 )
			return 0;

		if ( data.HasLightCookie() )
		{
			float4 cookie = data.SampleLightCookie( data.GetCookieUV( positionWs ) );
			color *= cookie.rgb * cookie.a;
		}
		else
			cone = saturate( toCone * data.SpotLightInnerOuterConeCosines.z );
	}

	// Halo's distance attenuation map, (1 - x^1.65)^1.8 out to the light's radius.
	float x = saturate( distance / max( data.Radius, 0.0001 ) );
	float attenuation = pow( saturate( 1 - pow( x, 1.65 ) ), 1.8 );

	// The mount scales Halo's colors up by pi for s&box's lighting.
	return color * cone * attenuation * saturate( dot( normalWs, toLight ) ) / 3.14159265;
}

#endif
