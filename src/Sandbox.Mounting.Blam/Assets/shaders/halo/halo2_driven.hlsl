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

// Row n of the table at entry n's function, and whether that function is set.
float4 DrivenSampleNow( float4 entry, int row, out bool set )
{
	float f = ObjectFunction( entry.x );
	set = f >= 0;
	float x = saturate( f ) * 15;
	int i = min( (int)x, 14 );
	return lerp( g_tDrivenTable.Load( int3( i, row, 0 ) ), g_tDrivenTable.Load( int3( i + 1, row, 0 ) ), x - i );
}

// A shader that reads many parameters defines HALO2_DRIVEN_PREPARED and calls DrivenPrepare first, so each entry is read and sampled once per pixel instead of inlined again at every read.
#ifdef HALO2_DRIVEN_PREPARED
static float4 s_vDrivenEntry[4];
static float4 s_vDrivenFrame[4];
static float4 s_vDrivenSample[4];
static bool s_bDrivenSet[4];

#define DrivenEntryParam( n ) s_vDrivenEntry[n]
#define DrivenFrameParam( n ) s_vDrivenFrame[n]

void DrivenPrepareEntry( int n, float4 entry, float4 frame )
{
	bool set;
	s_vDrivenEntry[n] = entry;
	s_vDrivenFrame[n] = frame;
	s_vDrivenSample[n] = DrivenSampleNow( entry, n, set );
	s_bDrivenSet[n] = set;
}

void DrivenPrepare()
{
	DrivenPrepareEntry( 0, g_vDriven0, g_vDrivenFrame0 );
	DrivenPrepareEntry( 1, g_vDriven1, g_vDrivenFrame1 );
	DrivenPrepareEntry( 2, g_vDriven2, g_vDrivenFrame2 );
	DrivenPrepareEntry( 3, g_vDriven3, g_vDrivenFrame3 );
}
#else
#define DrivenEntryParam( n ) g_vDriven##n
#define DrivenFrameParam( n ) g_vDrivenFrame##n
#endif

float4 DrivenSample( float4 entry, int row, out bool set )
{
	#ifdef HALO2_DRIVEN_PREPARED
		set = s_bDrivenSet[row];
		return s_vDrivenSample[row];
	#else
		return DrivenSampleNow( entry, row, set );
	#endif
}

float4 DrivenEntry( float4 entry, int row, float kind, float target, float4 value )
{
	if ( entry.x < -0.5 || abs( entry.y - kind ) > 0.5 || abs( entry.z - target ) > 0.5 )
		return value;

	bool set;
	float4 sampled = DrivenSample( entry, row, set );
	return set ? sampled : value;
}

// A parameter of a kind and target with the object's functions applied, if any drives it.
float4 Driven( float kind, float target, float4 value )
{
	value = DrivenEntry( DrivenEntryParam( 0 ), 0, kind, target, value );
	value = DrivenEntry( DrivenEntryParam( 1 ), 1, kind, target, value );
	value = DrivenEntry( DrivenEntryParam( 2 ), 2, kind, target, value );
	value = DrivenEntry( DrivenEntryParam( 3 ), 3, kind, target, value );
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
	bool set;
	float v = DrivenSample( entry, row, set ).x;
	if ( set )
		image = v < 0 ? 0 : floor( fmod( v + 0.001, frame.x ) );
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
	t = FrameEntry( DrivenEntryParam( 0 ), DrivenFrameParam( 0 ), 0, role, t );
	t = FrameEntry( DrivenEntryParam( 1 ), DrivenFrameParam( 1 ), 1, role, t );
	t = FrameEntry( DrivenEntryParam( 2 ), DrivenFrameParam( 2 ), 2, role, t );
	t = FrameEntry( DrivenEntryParam( 3 ), DrivenFrameParam( 3 ), 3, role, t );
	return t;
}

float2 DrivenFrame( int set, float2 uv )
{
	uv = FrameEntry( DrivenEntryParam( 0 ), DrivenFrameParam( 0 ), 0, set, uv );
	uv = FrameEntry( DrivenEntryParam( 1 ), DrivenFrameParam( 1 ), 1, set, uv );
	uv = FrameEntry( DrivenEntryParam( 2 ), DrivenFrameParam( 2 ), 2, set, uv );
	uv = FrameEntry( DrivenEntryParam( 3 ), DrivenFrameParam( 3 ), 3, set, uv );
	return uv;
}

// A texture coordinate set's rows with the offsets the object's functions drive (kind 4).
float4 DrivenU( int set, float4 u, float4 v ) { u.z = Driven( 4, set, float4( u.z, v.z, 0, 0 ) ).x; return u; }
float4 DrivenV( int set, float4 u, float4 v ) { v.z = Driven( 4, set, float4( u.z, v.z, 0, 0 ) ).y; return v; }

#endif
