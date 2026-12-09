// Halo 2 parameters that follow the object's functions while a game plays (Halo2/DrivenParameters.cs).
// The including shader declares g_flHaloFunction0-7 (the functions the game sets, 0-1, below 0 unset), g_vDriven0-3 (x the function's slot, -1 none; y the kind; z the target), g_vDrivenFrame0-3 (x the image count, y the image at rest) and g_tDrivenTable (row n holds parameter n's values over the function, 16 samples from 0 to 1).
#ifndef HALO2_DRIVEN_HLSL
#define HALO2_DRIVEN_HLSL

float ObjectFunction( float slot )
{
	if ( slot < 0.5 ) return g_flHaloFunction0;
	if ( slot < 1.5 ) return g_flHaloFunction1;
	if ( slot < 2.5 ) return g_flHaloFunction2;
	if ( slot < 3.5 ) return g_flHaloFunction3;
	if ( slot < 4.5 ) return g_flHaloFunction4;
	if ( slot < 5.5 ) return g_flHaloFunction5;
	if ( slot < 6.5 ) return g_flHaloFunction6;
	return g_flHaloFunction7;
}

float4 DrivenEntry( float4 entry, int row, float kind, float target, float4 value )
{
	if ( entry.x < -0.5 || abs( entry.y - kind ) > 0.5 || abs( entry.z - target ) > 0.5 )
		return value;

	float f = ObjectFunction( entry.x );
	if ( f < 0 )
		return value;

	float x = saturate( f ) * 15;
	int i = min( (int)x, 14 );
	return lerp( g_tDrivenTable.Load( int3( i, row, 0 ) ), g_tDrivenTable.Load( int3( i + 1, row, 0 ) ), x - i );
}

// A parameter of a kind and target with the object's functions applied, if any drives it.
float4 Driven( float kind, float target, float4 value )
{
	value = DrivenEntry( g_vDriven0, 0, kind, target, value );
	value = DrivenEntry( g_vDriven1, 1, kind, target, value );
	value = DrivenEntry( g_vDriven2, 2, kind, target, value );
	value = DrivenEntry( g_vDriven3, 3, kind, target, value );
	return value;
}

// Whether an entry drives a target's frame (kind 5).
bool DrivesFrame( float4 entry, float target )
{
	return !( entry.x < -0.5 || abs( entry.y - 5 ) > 0.5 || abs( entry.z - target ) > 0.5 );
}

// The image an entry's function picks, as Halo does, floor( value mod count ); the image at rest while the function is unset.
// The stage's texture is the bitmap's images stacked top to bottom, and the table holds the curve's value before the floor.
float DrivenImage( float4 entry, float4 frame, int row )
{
	float image = frame.y;
	float f = ObjectFunction( entry.x );
	if ( f >= 0 )
	{
		float x = saturate( f ) * 15;
		int i = min( (int)x, 14 );
		float v = lerp( g_tDrivenTable.Load( int3( i, row, 0 ) ).x, g_tDrivenTable.Load( int3( i + 1, row, 0 ) ).x, x - i );
		image = v < 0 ? 0 : floor( fmod( v + 0.001, frame.x ) );
	}
	return image;
}

// A texture transform (xy scale, zw offset) narrowed to its driven image.
float4 FrameEntry( float4 entry, float4 frame, int row, float role, float4 t )
{
	if ( !DrivesFrame( entry, role ) )
		return t;
	return float4( t.x, t.y / frame.x, t.z, ( t.w + DrivenImage( entry, frame, row ) ) / frame.x );
}

// A texture coordinate set's coordinates moved into its driven image.
float2 FrameEntry( float4 entry, float4 frame, int row, int set, float2 uv )
{
	if ( !DrivesFrame( entry, set ) )
		return uv;
	return float2( uv.x, ( uv.y + DrivenImage( entry, frame, row ) ) / frame.x );
}

float4 DrivenFrame( float role, float4 t )
{
	t = FrameEntry( g_vDriven0, g_vDrivenFrame0, 0, role, t );
	t = FrameEntry( g_vDriven1, g_vDrivenFrame1, 1, role, t );
	t = FrameEntry( g_vDriven2, g_vDrivenFrame2, 2, role, t );
	t = FrameEntry( g_vDriven3, g_vDrivenFrame3, 3, role, t );
	return t;
}

float2 DrivenFrame( int set, float2 uv )
{
	uv = FrameEntry( g_vDriven0, g_vDrivenFrame0, 0, set, uv );
	uv = FrameEntry( g_vDriven1, g_vDrivenFrame1, 1, set, uv );
	uv = FrameEntry( g_vDriven2, g_vDrivenFrame2, 2, set, uv );
	uv = FrameEntry( g_vDriven3, g_vDrivenFrame3, 3, set, uv );
	return uv;
}

// A texture coordinate set's rows with the offsets the object's functions drive (kind 4).
float4 DrivenU( int set, float4 u, float4 v ) { u.z = Driven( 4, set, float4( u.z, v.z, 0, 0 ) ).x; return u; }
float4 DrivenV( int set, float4 u, float4 v ) { v.z = Driven( 4, set, float4( u.z, v.z, 0, 0 ) ).y; return v; }

#endif
