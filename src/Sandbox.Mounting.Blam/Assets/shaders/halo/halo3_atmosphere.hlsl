// Halo 3's atmosphere (Halo3Atmosphere.Apply), in Halo world units: Rayleigh + Mie single scattering as MCC's AtmosphereVS.
#ifndef HALO3_ATMOSPHERE_HLSL
#define HALO3_ATMOSPHERE_HLSL

// Optical depth along the view through an exponential atmosphere of height scale H above the sea level (heights clamped at 0), as AtmosphereVS.
float H3OpticalDepth( float dist, float hc, float hp, float h )
{
	h = max( h, 1e-3 );
	if ( abs( hp - hc ) < 1e-3 )
		return dist * exp( -hc / h );
	return dist * h * ( exp( -hc / h ) - exp( -hp / h ) ) / ( hp - hc );
}

// The inscattered light between the camera and a point (HDR, before exposure), the extinction through out.
// sun: direction and distance bias; sunColor: colour x intensity and max fog thickness; mie: beta and phase g; rayleigh: beta and sea level; rayleighTheta, mieTheta: theta prefix and height scale; scale: 1 / s&box units per world unit.
float3 H3Scattering( float3 positionWs, float4 sun, float4 sunColor, float4 mie, float4 rayleigh, float4 rayleighTheta, float4 mieTheta, float scale, out float3 extinction )
{
	float3 p = positionWs * scale;
	float3 camera = g_vCameraPositionWs * scale;
	float3 toPoint = p - camera;
	float len = length( toPoint );
	float dist = clamp( len + sun.w, 0, sunColor.w );
	float hc = max( camera.z - rayleigh.w, 0 ), hp = max( p.z - rayleigh.w, 0 );
	float depthR = H3OpticalDepth( dist, hc, hp, rayleighTheta.w );
	float depthM = H3OpticalDepth( dist, hc, hp, mieTheta.w );
	extinction = exp( -( rayleigh.rgb * depthR + mie.rgb * depthM ) );

	// Phases toward the sun as MCC's AtmosphereVS: Rayleigh (1 + cos^2), Mie (1 + g - 2 g cos)^-1.5 (its constants: 1 + g, not 1 + g^2; the (1 - g^2) is in MieTheta); the theta prefixes over the total beta give the scattered fraction.
	float cosTheta = len > 1e-4 ? dot( toPoint / len, sun.xyz ) : 0;
	float g = mie.w;
	float phase = pow( max( 1 + g - 2 * g * cosTheta, 1e-3 ), -1.5 );
	float3 beta = max( rayleigh.rgb + mie.rgb, 1e-6 );
	float3 scatter = ( rayleighTheta.rgb * ( 1 + cosTheta * cosTheta ) + mieTheta.rgb * phase ) / beta;
	return scatter * sunColor.rgb * ( 1 - extinction );
}

#endif
