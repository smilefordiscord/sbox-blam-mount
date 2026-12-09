// Cube faces rendered or packed as six 90 degree views.
#ifndef HALO_CUBE_FACE_HLSL
#define HALO_CUBE_FACE_HLSL

// The face a direction points into (+x, -x, +y, -y, +z, -z), with that face's view forward and up; its right is forward x up.
int CubeFace( float3 dir, out float3 forward, out float3 up )
{
	float3 a = abs( dir );
	int face;
	if ( a.x >= a.y && a.x >= a.z )
	{
		face = dir.x > 0 ? 0 : 1;
		forward = float3( sign( dir.x ), 0, 0 );
		up = float3( 0, 0, 1 );
	}
	else if ( a.y >= a.z )
	{
		face = dir.y > 0 ? 2 : 3;
		forward = float3( 0, sign( dir.y ), 0 );
		up = float3( 0, 0, 1 );
	}
	else
	{
		face = dir.z > 0 ? 4 : 5;
		forward = float3( 0, 0, sign( dir.z ) );
		up = float3( -sign( dir.z ), 0, 0 );
	}
	return face;
}

#endif
