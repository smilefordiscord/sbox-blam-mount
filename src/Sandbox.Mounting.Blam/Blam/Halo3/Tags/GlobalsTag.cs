using System.Collections.Generic;
using System.Linq;

namespace Blam.Halo3.Tags;

// Inside the namespace so these win over s&box's global vector types when this compiles into the mount.
using Vector2 = System.Numerics.Vector2;

// A global material (matg +0x464, 0x170 each): its name, its parent's name and its friction.
public sealed record GlobalMaterial( string Name, string Parent, float Friction );

// The player information (matg +0x434, 0xC0, first element): run speed, first-person idle timer and binoculars.
public sealed record PlayerInformation( float RunForward, Vector2 FirstPersonIdleTime, float FirstPersonSkipFraction, int BinocularsZoomCount, Vector2 BinocularsZoomRange,
	TagEntry BinocularsZoomInSound, TagEntry BinocularsZoomOutSound );

// The globals (matg), as far as the mount reads them outside its layout table.
public static class GlobalsTag
{
	// Every global material in order (names may be null), or none without globals.
	public static IReadOnlyList<GlobalMaterial> Materials( CacheFile cache ) =>
		cache.Globals?.Data.Block( 0x464, 0x170 ).Select( m => new GlobalMaterial( m.StringId( 0 ), m.StringId( 4 ), m.F32( 0x18 ) ) ).ToList() ?? [];

	public static PlayerInformation PlayerInformation( CacheFile cache )
	{
		if ( cache.Globals is not { Address: not 0 } globals )
			return null;
		var pi = globals.Data.Element( 0x434, 0xC0, 0 );
		return pi.IsNull ? null : new PlayerInformation( pi.F32( 0x4 ), pi.Vec2( 0x48 ), pi.F32( 0x50 ), pi.I32( 0x84 ), pi.Vec2( 0x88 ), pi.Reference( 0x90 ), pi.Reference( 0xA0 ) );
	}

	// Each grenade type's throwing effect (matg +0x41C grenades, 0x34 each, +0x4), null where it has none; empty without globals.
	public static IReadOnlyList<TagEntry> GrenadeThrowingEffects( CacheFile cache ) =>
		cache.Globals is { Address: not 0 } globals ? globals.Data.Block( 0x41C, 0x34 ).Select( g => g.Reference( 0x4 ) ).ToList() : [];
}

// The motion blur the rasterizer globals (globals\rasterizer_globals) set: taps, maximum blur and blur scale (screen fractions), centre falloff and the frame time it's tuned for.
public sealed record RasterizerMotionBlur( int Taps, Vector2 MaximumBlur, Vector2 BlurScale, float CenterFalloff, float ExpectedDt )
{
	public static RasterizerMotionBlur Read( CacheFile cache )
	{
		var rasg = cache.FindTag( "globals\\rasterizer_globals", "rasg" );
		if ( rasg is null || rasg.Data.IsNull )
			return null;
		var d = rasg.Data;
		return new RasterizerMotionBlur( d.I32( 0x88 ), d.Vec2( 0x8C ), d.Vec2( 0x94 ), d.F32( 0x9C ), d.F32( 0xA0 ) );
	}
}

// The multiplayer globals (mulg), as far as the mount reads them.
public static class MultiplayerGlobalsTag
{
	static readonly TagClass Class = new( "mulg" );

	// The teleporter recharge time in seconds (runtime +0xC, 0x12C; its constants +0x120, 0x140; +0x13C), or 0 when absent or not positive.
	public static float TeleporterRechargeTime( CacheFile cache )
	{
		var mulg = cache.Tags.FirstOrDefault( t => t.Class == Class && t.Address != 0 );
		if ( mulg is null )
			return 0;

		var runtime = mulg.Data.Block( 0xC, 0x12C );
		if ( runtime.Count == 0 )
			return 0;

		var constants = runtime[0].Block( 0x120, 0x140 );
		if ( constants.Count == 0 )
			return 0;

		var seconds = constants[0].F32( 0x13C );
		return float.IsFinite( seconds ) && seconds > 0 ? seconds : 0;
	}
}
