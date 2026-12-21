using System;
using System.Linq;

namespace Blam.Gen3.Tags;

// Inside the namespace so these win over s&box's global vector types when this compiles into the mount.
using Vector3 = System.Numerics.Vector3;
using Vector4 = System.Numerics.Vector4;

// One height fog layer of a fogg: base height, height above it, thickness (% per world unit), falloff end distance, colour with its intensity in it.
public readonly record struct FogLayer( float BaseHeight, float Height, float Thickness, float FalloffEnd, Vector3 Color );

// Reach's atmosphere_fog (fogg, 0xBC): sky and ground height fog and the fog light, all the fog table reads (docs/reach/fog-composite.md §1.2).
// The fog light: a non-unit direction whose length sets the cone, colour with its intensity in it, its weight (on above 0), angular falloff, depth falloff, depth bias.
public sealed record AtmosphereFogTag( float DistanceBias, float DepthFadeFactor, FogLayer Sky, FogLayer Ground, Vector3 LightDirection, Vector3 LightColor, float LightIntensity, float LightAngularFalloff, float LightDepthFalloff, float LightDepthBias )
{
	public static readonly TagClass Class = new( "fogg" );

	public static AtmosphereFogTag Read( TagEntry tag )
	{
		var d = tag.Data;
		return new AtmosphereFogTag( d.F32( 0x04 ), d.F32( 0x08 ),
			new FogLayer( d.F32( 0x0C ), d.F32( 0x10 ), d.F32( 0x14 ), d.F32( 0x18 ), d.Vec3( 0x1C ) ),
			new FogLayer( d.F32( 0x2C ), d.F32( 0x30 ), d.F32( 0x34 ), d.F32( 0x38 ), d.Vec3( 0x3C ) ),
			d.Vec3( 0x4C ), d.Vec3( 0x58 ), d.F32( 0x64 ), d.F32( 0x68 ), d.F32( 0x6C ), d.F32( 0x70 ) );
	}

	// The scenario's first fog palette entry, what a map with one fogg (17 of Reach's 20 multiplayer maps) always uses; null without one or without atmosphere globals, which switch the fog off.
	public static AtmosphereFogTag ForScenario( CacheFile cache ) => Palette( cache ).FirstOrDefault( f => f is not null );

	// The scenario's fog palette (scnr +0x534) read in order, null where an entry has no fogg; empty without atmosphere globals.
	public static AtmosphereFogTag[] Palette( CacheFile cache )
	{
		if ( cache?.Scenario is not { } entry || entry.Data.IsNull )
			return [];
		var scenario = new ScenarioTag( entry );
		if ( scenario.AtmosphereGlobals() is not { Address: not 0 } )
			return [];
		return scenario.FogPalette().Select( p => p.Fog is { Address: not 0 } f && f.Class == Class ? Read( f ) : null ).ToArray();
	}

	// The fog a camera cluster uses with several entries (fog-composite.md §2.2, without the atmosphere volumes multiplayer maps don't have): the cluster's palette entry, else entry 0.
	public static AtmosphereFogTag ForCluster( AtmosphereFogTag[] palette, int clusterFog ) => Pick( palette, clusterFog );

	// The patchy fog a camera cluster uses, picked as ForCluster picks its fog.
	public static ReachPatchyFog PatchyForCluster( ReachPatchyFog[] palette, int clusterFog ) => Pick( palette, clusterFog );

	static T Pick<T>( T[] palette, int clusterFog ) where T : class =>
		clusterFog >= 0 && clusterFog < palette.Length && palette[clusterFog] is { } fog ? fog : palette.FirstOrDefault( f => f is not null );

	// Reach's patchy fog sheets from the scenario's atmosphere globals (atgf, scnr +0x6E8: +0x00 noise bitmap, +0x10 repeat, +0x14 sheet spacing, +0x18 depth fade, +0x1C sort distance), or null without them.
	public static PatchyFogSheets PatchySheets( CacheFile cache )
	{
		if ( cache?.Scenario is not { } entry || entry.Data.IsNull || new ScenarioTag( entry ).AtmosphereGlobals() is not { Address: not 0 } atgf || atgf.Data.IsNull )
			return null;
		var d = atgf.Data;
		return new PatchyFogSheets( d.Reference( 0x00 ), d.F32( 0x10 ), d.F32( 0x14 ), d.F32( 0x18 ), d.F32( 0x1C ) );
	}

	// Each fog palette entry's patchy fog (fogg +0x74 to +0xAB), in Palette's order: null where an entry has no fogg.
	public static ReachPatchyFog[] PatchyPalette( CacheFile cache )
	{
		if ( cache?.Scenario is not { } entry || entry.Data.IsNull )
			return [];
		var scenario = new ScenarioTag( entry );
		if ( scenario.AtmosphereGlobals() is not { Address: not 0 } )
			return [];
		return scenario.FogPalette().Select( p => p.Fog is { Address: not 0 } f && f.Class == Class ? ReachPatchyFog.Read( f.Data ) : null ).ToArray();
	}
}

// A fogg's patchy fog: sheet density, tint where the sheets are thin and where they are thick, the heights of full and of half intensity (above the reference plane, world units here) and the wind it drifts in.
public sealed record ReachPatchyFog( float Density, Vector3 Tint, Vector3 InnerTint, float FullHeight, float HalfHeight, Vector3 Wind )
{
	public static ReachPatchyFog Read( TagView d )
	{
		var reference = d.F32( 0xA8 );
		return new ReachPatchyFog( d.F32( 0x74 ), d.Vec3( 0x78 ), d.Vec3( 0x84 ), reference + d.F32( 0x94 ), reference + d.F32( 0x98 ), d.Vec3( 0x9C ) );
	}
}

// The fog table's constants for a camera height, as Reach packs them every frame (fog-composite.md §2.3): atmosphere (sky colour and extinction, sky heights and distance bias, ground colour and extinction, ground heights and depth fade), fog light, table bounds.
public readonly record struct ReachFogConstants( Vector4 Atm0, Vector4 Atm1, Vector4 Atm2, Vector4 Atm3, Vector4 Fog0, Vector4 Fog1, Vector4 Fog2, Vector4 Lut0, Vector4 Lut1, Vector4 Lut2, bool HasFogLight )
{
	// Thickness in % per world unit as an extinction per world unit, smoothly zero at 0.0001 and below.
	public static float Extinction( float thickness ) => 0.01f * (thickness >= 0.0002f ? thickness : Math.Max( 0, 2 * (thickness - 0.0001f) ));

	public static ReachFogConstants Build( AtmosphereFogTag fog, float cameraZ )
	{
		var sky = fog.Sky;
		var ground = fog.Ground;
		var hasSky = sky.Thickness > 0;
		var hasGround = ground.Thickness > 0;
		var sigmaSky = hasSky ? Extinction( sky.Thickness ) : 0;
		var sigmaGround = hasGround ? Extinction( ground.Thickness ) : 0;

		// The distance over which each layer reaches 0.001 transmittance.
		const float k = 9.965784f;
		var reachGround = sigmaGround > 1e-6f ? k / sigmaGround : 100;
		var reachSky = sigmaSky > 1e-6f ? k / sigmaSky : 100;
		var groundTop = ground.BaseHeight + ground.Height;
		var skyTop = sky.BaseHeight + sky.Height;
		if ( !hasGround )
			(groundTop, reachGround) = (skyTop - 1, reachSky);
		if ( !hasSky )
			(skyTop, reachSky) = (groundTop + 1, reachGround);
		skyTop = Math.Max( skyTop, groundTop + 30 );

		var zMax = Math.Min( cameraZ + reachSky, skyTop );
		var zMin = Math.Min( cameraZ, groundTop ) - reachGround;
		var zMid = hasGround && hasSky ? Math.Min( 0.5f * (zMax + zMin), groundTop ) : 0.5f * (zMax + zMin);
		var span = MathF.Log2( zMax - zMin );
		var mid = MathF.Log2( zMid - zMin );
		var p = span - mid;
		var powValue = MathF.Pow( 2, span / p );

		var d = fog.LightDirection;
		var length = d.Length();
		var direction = length >= 1e-4f ? d / length : d;
		var t = (1 - (length >= 1e-4f ? length : 0)) / 0.9f;
		var inverse = 1 / (1.001f - t);

		return new ReachFogConstants(
			new Vector4( sky.Color, Extinction( sky.Thickness ) ),
			new Vector4( sky.Height, sky.BaseHeight, sky.FalloffEnd, fog.DistanceBias ),
			new Vector4( ground.Color, Extinction( ground.Thickness ) ),
			new Vector4( ground.Height, ground.BaseHeight, ground.FalloffEnd, Math.Clamp( 1 - fog.DepthFadeFactor, 0, 1 ) ),
			new Vector4( direction, inverse ),
			new Vector4( fog.LightColor, -t * inverse ),
			new Vector4( fog.LightAngularFalloff, fog.LightDepthFalloff, fog.LightDepthBias, 0 ),
			new Vector4( 10000, 0.0001f, zMin, zMax ),
			new Vector4( powValue, p, Math.Clamp( cameraZ, zMin, zMax ), zMid ),
			new Vector4( 1 / p, span / p, span / p, 0 ),
			fog.LightIntensity > 0 );
	}

	// The fog between the camera and a point (Halo world units): inscattered light before exposure and transmittance, evaluating the table's texel function at the point's own (u, v) as halo3_shader's ReachFog does.
	public (Vector3 Inscatter, float Transmittance) Evaluate( Vector3 point, Vector3 camera )
	{
		var view = point - camera;
		var distance = view.Length();
		var zClamped = Math.Clamp( point.Z, Lut0.Z, Lut0.W );
		var u = MathF.Min( MathF.Sqrt( distance * Lut0.Y * (MathF.Abs( zClamped - Math.Clamp( camera.Z, Lut0.Z, Lut0.W ) ) + 1e-4f) / (MathF.Abs( view.Z ) + 1e-4f) ), 1 );
		var v = MathF.Min( MathF.Pow( 2, MathF.Log2( MathF.Max( point.Z - Lut0.Z, 1e-4f ) ) * Lut2.X - Lut2.Y ), 1 );
		var (inscatter, transmittance) = Texel( u, v, camera.Z );
		if ( HasFogLight && distance > 1e-6f )
		{
			var phase = Math.Clamp( Vector3.Dot( view / distance, new Vector3( Fog0.X, Fog0.Y, Fog0.Z ) ) * Fog0.W + Fog1.W, 0, 1 );
			var depth = Math.Clamp( (1 - transmittance - Fog2.Z) / (1 - Fog2.Z), 0, 1 );
			inscatter += new Vector3( Fog1.X, Fog1.Y, Fog1.Z ) * MathF.Pow( phase, Fog2.X ) * MathF.Pow( depth, Fog2.Y );
		}
		return (inscatter, transmittance);
	}

	// One fog table texel (fog-composite.md §2.4): inscatter (not square rooted) and transmittance.
	public (Vector3 Inscatter, float Transmittance) Texel( float u, float v, float cameraZ )
	{
		var z = MathF.Pow( v * Lut1.X, Lut1.Y ) + Lut0.Z;
		var zHi = MathF.Max( z, cameraZ ) + 0.001f;
		var zLo = MathF.Min( z, cameraZ );
		var dz = zHi - zLo;
		var groundTop = Atm3.Y + Atm3.X;

		var skyLo = MathF.Max( groundTop, zLo ) - Atm1.Y;
		var dzSky = MathF.Min( zHi - Atm1.Y, Atm1.X ) - skyLo;
		var sky = Math.Clamp( (Atm1.X - skyLo) / Atm1.X, 0, 1 );
		var sigmaSky = sky * sky * Atm0.W;

		var groundLo = zLo - Atm3.Y;
		var dzGround = MathF.Min( MathF.Min( groundTop, zHi ) - Atm3.Y, Atm3.X ) - groundLo;
		var ground = Math.Clamp( (Atm3.X - groundLo) / Atm3.X, 0, 1 );
		var sigmaGround = ground * ground * Atm2.W;

		var distance = u * u * Lut0.X;
		var skyRaw = MathF.Max( distance * Math.Clamp( dzSky / dz, 0, 1 ) + Atm1.W, 0 );
		var groundRaw = MathF.Max( distance * Math.Clamp( dzGround / dz, 0, 1 ) + Atm1.W, 0 );
		var dSky = MathF.Min( skyRaw, Atm1.Z );
		var dSkyInGround = MathF.Min( groundRaw, Atm1.Z - dSky );
		var dGround = MathF.Min( groundRaw, Atm3.Z );

		var above = MathF.Min( MathF.Exp( -dSky * sigmaSky ), 1 );
		var tauSkyGround = dSkyInGround * Atm0.W;
		var tauGround = dGround * sigmaGround;
		var lower = MathF.Min( MathF.Exp( -tauSkyGround ), 1 ) * MathF.Min( MathF.Exp( -tauGround ), 1 );

		var skyColor = new Vector3( Atm0.X, Atm0.Y, Atm0.Z );
		var groundColor = new Vector3( Atm2.X, Atm2.Y, Atm2.Z );
		var inAbove = (1 - above) * skyColor;
		var inLower = (1 - lower) * ((tauSkyGround * skyColor + tauGround * groundColor) / MathF.Max( tauSkyGround + tauGround, 1e-5f ));
		var groundFront = inAbove * lower + inLower;
		var skyFront = inLower * above + inAbove;
		var order = Math.Clamp( (groundTop - cameraZ) / Atm3.X * Atm2.W / MathF.Max( Atm0.W, 1e-5f ), 0, 1 );
		return (Vector3.Max( skyFront + order * (groundFront - skyFront), Vector3.Zero ), lower * above);
	}
}
