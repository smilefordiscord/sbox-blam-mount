using System.Collections.Generic;
using System.Linq;

namespace Blam.Gen3.Tags;

// Inside the namespace so these win over s&box's global vector types when this compiles into the mount.
using Vector2 = System.Numerics.Vector2;

// Where a game moved the globals' (matg) fields from Halo 3's.
public sealed record GlobalsOffsets
{
	// From which Halo 3 offset on a field sits how many bytes later.
	public IReadOnlyList<(int From, int Shift)> Shifts { get; init; } = [];

	// The player information: the element, and where its binoculars zoom count, zoom range and two sounds start.
	public int PlayerInformationSize { get; init; } = 0xC0;
	public int PlayerInformationBinoculars { get; init; } = 0x84;

	public int MaterialSize { get; init; } = 0x170;
	public int MaterialFriction { get; init; } = 0x18;

	// A grenade type: the element and its throwing effect.
	public int GrenadeSize { get; init; } = 0x34;
	public int GrenadeThrowingEffect { get; init; } = 0x4;

	// Whether the binoculars sounds follow the zoom range in the player information; Reach keeps them in each player representation.
	public bool PlayerInformationSounds { get; init; } = true;

	// How PlayerRepresentation finds the multiplayer Spartan: Halo 3 and ODST tag each representation's model (+0x04, 0 Spartan) and class (+0x05, 1 multiplayer); Reach has neither and lists its Spartan first.
	public bool PlayerRepresentationModelAndClass { get; init; } = true;
	public int PlayerRepresentationFirstPersonHands { get; init; } = 0x08;
	internal int SoftCeilings { get; init; } = -1;

	// A Halo 3 offset in this game's globals.
	public int Move( int offset ) => Gen3Offsets.Shift( Shifts, offset );
}

// A global material (matg +0x464 in Halo 3): its name, its parent's name and its friction.
public sealed record GlobalMaterial( string Name, string Parent, float Friction );

// The player information (matg +0x434 in Halo 3, first element): run speed, first-person idle timer and binoculars.
public sealed record PlayerInformation( float RunForward, Vector2 FirstPersonIdleTime, float FirstPersonSkipFraction, int BinocularsZoomCount, Vector2 BinocularsZoomRange,
	TagEntry BinocularsZoomInSound, TagEntry BinocularsZoomOutSound );

// The globals (matg), as far as the mount reads them outside its layout table.
public static class GlobalsTag
{
	// Every global material in order (names may be null), or none without globals.
	public static IReadOnlyList<GlobalMaterial> Materials( CacheFile cache )
	{
		var at = cache.Game.Offsets.Globals;
		var entries = cache.Globals?.Data.Block( at.Move( 0x464 ), at.MaterialSize ).Select( m => (Name: m.StringId( 0 ), Parent: m.StringId( 4 ), Friction: m.F32( at.MaterialFriction ), Unset: m.F32( at.MaterialFriction ) == 0 && m.F32( at.MaterialFriction + 4 ) == 0 && m.F32( at.MaterialFriction + 8 ) == 0) ).ToList();
		if ( entries is null )
			return [];

		// Reach leaves a child material's physics (friction, restitution, density) all zero to take its parent's (soft_terrain_beach takes soft_terrain's 0.85); Halo 3 writes them into every material.
		var byName = new Dictionary<string, int>( StringComparer.Ordinal );
		for ( var i = 0; i < entries.Count; i++ )
		{
			if ( entries[i].Name is { Length: > 0 } name )
				byName.TryAdd( name, i );
		}

		float Friction( int i )
		{
			for ( var depth = 0; depth < 16 && entries[i].Unset && entries[i].Parent is { Length: > 0 } parent && byName.TryGetValue( parent, out var up ); depth++ )
				i = up;
			return entries[i].Friction;
		}

		return entries.Select( ( e, i ) => new GlobalMaterial( e.Name, e.Parent, Friction( i ) ) ).ToList();
	}

	public static PlayerInformation PlayerInformation( CacheFile cache )
	{
		if ( cache.Globals is not { Address: not 0 } globals )
			return null;
		var at = cache.Game.Offsets.Globals;
		var pi = globals.Data.Element( at.Move( 0x434 ), at.PlayerInformationSize, 0 );
		var binoculars = at.PlayerInformationBinoculars;
		if ( pi.IsNull )
			return null;
		if ( at.PlayerInformationSounds )
			return new PlayerInformation( pi.F32( 0x4 ), pi.Vec2( 0x48 ), pi.F32( 0x50 ), pi.I32( binoculars ), pi.Vec2( binoculars + 0x4 ), pi.Reference( binoculars + 0xC ), pi.Reference( binoculars + 0x1C ) );

		var player = PlayerRepresentation.Spartan( cache );
		var r = cache.Layouts.Globals.Element( "player representation" );
		return new PlayerInformation( pi.F32( 0x4 ), pi.Vec2( 0x48 ), pi.F32( 0x50 ), pi.I32( binoculars ), pi.Vec2( binoculars + 0x4 ),
			player.IsNull ? null : player.Reference( r.Offset( "binoculars zoom in sound" ) ), player.IsNull ? null : player.Reference( r.Offset( "binoculars zoom out sound" ) ) );
	}

	// Each grenade type's throwing effect (matg grenades, Halo 3 0x34 each, +0x4), null where it has none; empty without globals.
	public static IReadOnlyList<TagEntry> GrenadeThrowingEffects( CacheFile cache )
	{
		var at = cache.Game.Offsets.Globals;
		return cache.Globals is { Address: not 0 } globals ? globals.Data.Block( at.Move( 0x41C ), at.GrenadeSize ).Select( g => g.Reference( at.GrenadeThrowingEffect ) ).ToList() : [];
	}
}

// Where a game keeps the rasterizer globals' motion blur: Halo 3 has taps and x/y maximum blur and scale; ODST and Reach put a reference at 0x88 and keep one maximum blur and one scale, with x/y centre falloff (the reader takes x).
public sealed record RasterizerGlobalsOffsets
{
	// Negative: the game stores no tap count.
	public int MotionBlurTaps { get; init; } = 0x88;
	public int MotionBlurMaximum { get; init; } = 0x8C;
	public int MotionBlurScale { get; init; } = 0x94;
	public bool MotionBlurSingleMaximumAndScale { get; init; }
	public int MotionBlurCenterFalloff { get; init; } = 0x9C;
	public int MotionBlurExpectedDt { get; init; } = 0xA0;

	// ODST's default vision mode and Reach's material library reference sit where Halo 3's taps were (checked on h100 and 20_sword_slayer).
	public static RasterizerGlobalsOffsets OdstAndReach { get; } = new()
	{
		MotionBlurTaps = -1,
		MotionBlurMaximum = 0x98,
		MotionBlurScale = 0x9C,
		MotionBlurSingleMaximumAndScale = true,
		MotionBlurCenterFalloff = 0xA0,
		MotionBlurExpectedDt = 0xA8,
	};
}

// The motion blur the rasterizer globals (globals\rasterizer_globals) set: taps (0 where the game stores none), maximum blur and blur scale (screen fractions), centre falloff and the frame time it's tuned for.
public sealed record RasterizerMotionBlur( int Taps, Vector2 MaximumBlur, Vector2 BlurScale, float CenterFalloff, float ExpectedDt )
{
	public static RasterizerMotionBlur Read( CacheFile cache )
	{
		var rasg = cache.FindTag( "globals\\rasterizer_globals", "rasg" );
		if ( rasg is null || rasg.Data.IsNull )
			return null;
		var d = rasg.Data;
		var at = cache.Game.Offsets.RasterizerGlobals;
		Vector2 Pair( int field ) => at.MotionBlurSingleMaximumAndScale ? new Vector2( d.F32( field ) ) : d.Vec2( field );
		return new RasterizerMotionBlur( at.MotionBlurTaps < 0 ? 0 : d.I32( at.MotionBlurTaps ), Pair( at.MotionBlurMaximum ), Pair( at.MotionBlurScale ),
			d.F32( at.MotionBlurCenterFalloff ), d.F32( at.MotionBlurExpectedDt ) );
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
