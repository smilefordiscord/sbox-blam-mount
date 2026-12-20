using System;
using System.Collections.Generic;
using System.Linq;

namespace Blam.Gen3.Tags;

// Inside the namespace so these win over s&box's global vector types when this compiles into the mount.
using Vector3 = System.Numerics.Vector3;
using Vector4 = System.Numerics.Vector4;

// Where a game keeps its VISR (vision mode) references; -1 when the game has no VISR (Halo 3).
public sealed record VisionModeOffsets
{
	// Default vision mode (vmdx) reference in rasterizer_globals (rasg).
	public int RasterizerDefault { get; init; } = -1;

	// Scenario (scnr) overrides: mission vision effect (effe), vision mode (vmdx), and scavenger hunt objects block.
	public int ScenarioEffect { get; init; } = -1;
	public int ScenarioVisionMode { get; init; } = -1;
	public int ScenarioScavengerHunt { get; init; } = -1;
}

// One mode's (on-foot, in-vehicle, or flying) VISR outline range and ping wave parameters (0x14 bytes).
public readonly record struct VisionPingParams( float MaxDistance, float PingSpeed, float PingWidth, float UnusedW, float PingDelay )
{
	public static VisionPingParams Read( TagView data, int offset ) =>
		new( data.F32( offset ), data.F32( offset + 0x04 ), data.F32( offset + 0x08 ), data.F32( offset + 0x0C ), data.F32( offset + 0x10 ) );

	// Total distance the ping wavefront travels per cycle, including trailing width and pause.
	public float CycleDistance => MaxDistance + PingWidth + PingSpeed * PingDelay;

	// Duration of one ping wave cycle in seconds.
	public float CycleTime => PingSpeed > 0f ? MathF.Max( CycleDistance / PingSpeed, 0.01f ) : 1f;
}

// One VISR classification category (0x38 bytes): base and ping colour curves, intensities, and interior-edge attenuation.
public sealed class VisionModeCategory
{
	public const int Size = 0x38;

	public Gen3Function BaseColor { get; }
	public Gen3Function PingColor { get; }
	public float Alpha { get; }
	public float BaseIntensity { get; }
	public float PingIntensity { get; }
	public float InnerEdgeScale { get; }

	public VisionModeCategory( TagView data, int offset )
	{
		BaseColor = new Gen3Function( data.Data( offset ).ToArray() );
		PingColor = new Gen3Function( data.Data( offset + 0x14 ).ToArray() );
		Alpha = data.F32( offset + 0x28 );
		BaseIntensity = data.F32( offset + 0x2C );
		PingIntensity = data.F32( offset + 0x30 );
		InnerEdgeScale = data.F32( offset + 0x34 );
	}

	public Vector3 EvaluateBaseColor( float t ) => EvaluateColor( BaseColor, t );

	public Vector3 EvaluatePingColor( float t ) => EvaluateColor( PingColor, t );

	static Vector3 EvaluateColor( Gen3Function fn, float t ) =>
		fn.IsEmpty ? Vector3.One : fn.IsColor ? Gen3Function.ToVector( fn.ColorAt( fn.Curve( t, 0f ) ) ) : new Vector3( fn.Evaluate( t, 0f ) );
}

// An ODST vision mode tag (vmdx, 0x188 bytes): ping parameters, five outline categories (item, ally, enemy, objective, world), visor cutout mask, and optional camera fx override.
public sealed class VisionModeTag
{
	public static readonly TagClass Class = new( "vmdx" );

	public const int CategoryItem = 0;
	public const int CategoryAlly = 1;
	public const int CategoryEnemy = 2;
	public const int CategoryObjective = 3;
	public const int CategoryWorld = 4;
	public const int CategoryCount = 5;

	public const string DefaultEffectPath = @"objects\characters\odst_recon\fx\vision_mode\vision_mode";
	public const string DefaultFlashlightPath = @"objects\characters\odst_recon\recon_flashlight_1p";

	public TagEntry Tag { get; }
	public VisionPingParams OnFoot { get; }
	public VisionPingParams InVehicle { get; }
	public VisionPingParams Flying { get; }
	public TagEntry PingSound { get; }
	public IReadOnlyList<VisionModeCategory> Categories { get; }
	public TagEntry Mask { get; }
	public TagEntry CameraFx { get; }

	public VisionModeTag( TagEntry tag )
	{
		Tag = tag;
		var d = tag.Data;
		OnFoot = VisionPingParams.Read( d, 0x04 );
		InVehicle = VisionPingParams.Read( d, 0x18 );
		Flying = VisionPingParams.Read( d, 0x2C );
		PingSound = d.Reference( 0x40 );

		var categories = new VisionModeCategory[CategoryCount];
		for ( var i = 0; i < CategoryCount; i++ )
			categories[i] = new VisionModeCategory( d, 0x50 + i * VisionModeCategory.Size );
		Categories = categories;

		Mask = d.Reference( 0x168 );
		CameraFx = d.Reference( 0x178 );
	}

	public static bool IsVisionMode( TagEntry tag ) => tag is not null && tag.Address != 0 && tag.Class == Class;

	// The active vmdx for a scenario: scnr override if set, else rasg default; null for games without VISR offsets.
	public static VisionModeTag ForScenario( CacheFile cache )
	{
		if ( cache is null )
			return null;
		var at = cache.Game.Offsets.VisionMode;
		if ( at.ScenarioVisionMode < 0 && at.RasterizerDefault < 0 )
			return null;

		TagEntry tag = null;
		var scenario = cache.Scenario?.Data ?? default;
		if ( at.ScenarioVisionMode >= 0 && !scenario.IsNull )
			tag = scenario.Reference( at.ScenarioVisionMode );
		if ( !IsVisionMode( tag ) && at.RasterizerDefault >= 0 )
		{
			var rasg = cache.FindTag( "globals\\rasterizer_globals", "rasg" );
			if ( rasg is not null && !rasg.Data.IsNull )
				tag = rasg.Data.Reference( at.RasterizerDefault );
		}
		return IsVisionMode( tag ) ? new VisionModeTag( tag ) : null;
	}

	// The active VISR area screen effect: from scnr's mission vision effect (or the default ODST vision effect), else null.
	public static ScreenEffectTag ScreenEffectForScenario( CacheFile cache )
	{
		if ( cache is null )
			return null;
		var at = cache.Game.Offsets.VisionMode;
		if ( at.ScenarioEffect < 0 && at.RasterizerDefault < 0 )
			return null;

		TagEntry effe = null;
		var scenario = cache.Scenario?.Data ?? default;
		if ( at.ScenarioEffect >= 0 && !scenario.IsNull )
			effe = scenario.Reference( at.ScenarioEffect );
		if ( !EffectTag.IsEffect( effe ) )
			effe = cache.FindTag( DefaultEffectPath, "effe" );

		if ( EffectTag.IsEffect( effe ) )
		{
			foreach ( var (part, _) in EffectTag.EnabledParts( effe ) )
			{
				if ( ScreenEffectTag.IsScreenEffect( part.Type ) )
					return new ScreenEffectTag( part.Type );
			}
		}

		var fallback = cache.FindTag( DefaultEffectPath, "sefc" );
		return ScreenEffectTag.IsScreenEffect( fallback ) ? new ScreenEffectTag( fallback ) : null;
	}

	// The ODST near-field fill light attached to the player's head while VISR is active, or null.
	public static LightTag FlashlightForScenario( CacheFile cache )
	{
		if ( cache is null || ForScenario( cache ) is null )
			return null;
		var tag = cache.FindTag( DefaultFlashlightPath, "ligh" );
		return LightTag.IsLight( tag ) ? new LightTag( tag ) : null;
	}

	// The VISR toggle on/off sounds from matg player information (vision_on, vision_off in ODST).
	public static (TagEntry On, TagEntry Off) ToggleSounds( CacheFile cache )
	{
		if ( cache is null || ForScenario( cache ) is null )
			return (null, null);
		var pi = GlobalsTag.PlayerInformation( cache );
		return pi is null ? (null, null) : (pi.BinocularsZoomInSound, pi.BinocularsZoomOutSound);
	}

	// Scenario object names promoted to Objective (yellow) outlines by scnr's scavenger hunt objects block.
	public static HashSet<string> ScavengerHuntObjectNames( CacheFile cache )
	{
		var names = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		var at = cache?.Game.Offsets.VisionMode;
		var scenario = cache?.Scenario?.Data ?? default;
		if ( at is null || at.ScenarioScavengerHunt < 0 || scenario.IsNull )
			return names;

		var objectNames = scenario.Block( cache.Game.Offsets.Scenario.ObjectNames, 0x24 )
			.Select( e => ReadCString( e.Bytes( 0, 32 ) ) )
			.ToList();

		foreach ( var e in scenario.Block( at.ScenarioScavengerHunt, 0x24 ) )
		{
			var name = ReadCString( e.Bytes( 0, 32 ) );
			if ( !string.IsNullOrEmpty( name ) )
				names.Add( name );
			var idx = e.I16( 0x20 );
			if ( idx >= 0 && idx < objectNames.Count && !string.IsNullOrEmpty( objectNames[idx] ) )
				names.Add( objectNames[idx] );
		}
		return names;
	}

	static string ReadCString( ReadOnlySpan<byte> bytes )
	{
		var end = bytes.IndexOf( (byte)0 );
		return System.Text.Encoding.Latin1.GetString( end < 0 ? bytes : bytes[..end] );
	}

	// Extracts the scenario object name inside "file (placementName)" as ScenarioObjectsBuilder formats it, or returns name as-is.
	public static string ExtractPlacementName( string objectName )
	{
		if ( string.IsNullOrEmpty( objectName ) )
			return "";
		var open = objectName.LastIndexOf( '(' );
		var close = objectName.LastIndexOf( ')' );
		return open >= 0 && close > open + 1 ? objectName.Substring( open + 1, close - open - 1 ) : objectName;
	}

	// Default campaign allegiance for placed biped/giant models when no dynamic team is attached: Ally (1), Enemy (2), or Neutral/Item (0).
	public static int ClassifyBipedName( string name )
	{
		if ( string.IsNullOrEmpty( name ) )
			return CategoryItem;
		var n = name.ToLowerInvariant();
		if ( n.Contains( "brute" ) || n.Contains( "grunt" ) || n.Contains( "jackal" ) || n.Contains( "hunter" )
			|| n.Contains( "bugger" ) || n.Contains( "drone" ) || n.Contains( "flood" ) || n.Contains( "prophet" )
			|| n.Contains( "truth" ) || n.Contains( "scarab" ) || n.Contains( "chieftain" ) || n.Contains( "elite" ) )
			return CategoryEnemy;
		if ( n.Contains( "odst" ) || n.Contains( "marine" ) || n.Contains( "spartan" ) || n.Contains( "masterchief" )
			|| n.Contains( "civilian" ) || n.Contains( "police" ) || n.Contains( "nmpd" ) || n.Contains( "johnson" )
			|| n.Contains( "miranda" ) || n.Contains( "hood" ) || n.Contains( "dare" ) || n.Contains( "buck" )
			|| n.Contains( "romeo" ) || n.Contains( "mickey" ) || n.Contains( "dutch" ) || n.Contains( "rookie" )
			|| n.Contains( "vergil" ) || n.Contains( "engineer" ) || n.Contains( "cortana" ) || n.Contains( "worker" )
			|| n.Contains( "crewman" ) )
			return CategoryAlly;
		return CategoryItem;
	}
}

// Inputs for evaluating an ODST rmss screen shader's animated overlays.
public readonly record struct VisionShaderInputs( float FlashlightIntensity, float Health = 1f, float StaminaDamage = 0f, float HealthDamage = 0f, float Alpha = 1f );

// An ODST screen shader (rmss, 0x48 bytes): wraps the render method at +0x00 and its three screen control bytes at +0x44..+0x46.
public sealed class ScreenShaderTag
{
	public static readonly TagClass Class = new( "rmss" );

	public TagEntry Tag { get; }
	public ShaderTag RenderMethod { get; }

	// 0 before HUD, 1 after HUD.
	public int Layer { get; }
	public int SortOrder { get; }
	public bool ReadsScreen { get; }

	public ShaderTexture WarpMap { get; }
	public ShaderTexture DetailMapA { get; }
	public ShaderTexture DetailMaskA { get; }
	public bool WarpIsSigned { get; }
	public float BaseWarpAmount { get; }
	public float BaseDetailFadeA { get; }
	public float DetailMultiplierA { get; }

	public ScreenShaderTag( TagEntry tag )
	{
		Tag = tag;
		var d = tag.Data;
		RenderMethod = ShaderTag.Get( tag, d );
		Layer = d.U8( 0x44 );
		SortOrder = d.U8( 0x45 );
		ReadsScreen = (d.U8( 0x46 ) & 1) != 0;

		if ( RenderMethod is null )
			return;

		WarpMap = RenderMethod.Texture( "warp_map" );
		DetailMapA = RenderMethod.Texture( "detail_map_a" );
		DetailMaskA = RenderMethod.Texture( "detail_mask_a" );
		WarpIsSigned = WarpMap?.Bitmap is { } wb && ShaderBitmaps.IsSignedBump( wb, WarpMap.BitmapIndex );
		BaseWarpAmount = RenderMethod.Scalar( "warp_amount", 0f );
		BaseDetailFadeA = RenderMethod.Scalar( "detail_fade_a", 0f );
		DetailMultiplierA = RenderMethod.Scalar( "detail_multiplier_a", 1f );
	}

	public static bool IsScreenShader( TagEntry tag ) => tag is not null && tag.Address != 0 && tag.Class == Class;

	// Evaluates the animated warp/detail UV transforms and scalar strengths for the current time and flashlight intensity.
	public (Vector4 WarpXform, Vector4 DetailXform, float WarpAmount, float DetailFadeA) Evaluate( float time, float flashlightIntensity ) =>
		Evaluate( time, new VisionShaderInputs( flashlightIntensity ) );

	// Evaluates the animated warp/detail UV transforms and scalar strengths for the current time and ODST VISR inputs.
	public (Vector4 WarpXform, Vector4 DetailXform, float WarpAmount, float DetailFadeA) Evaluate( float time, in VisionShaderInputs inputs )
	{
		var warpXform = WarpMap?.Transform ?? new Vector4( 1, 1, 0, 0 );
		var detailXform = DetailMapA?.Transform ?? new Vector4( 1, 1, 0, 0 );
		var warpAmount = BaseWarpAmount;
		var detailFade = BaseDetailFadeA;

		if ( RenderMethod is null )
			return (warpXform, detailXform, warpAmount, detailFade);

		foreach ( var ov in RenderMethod.Overlays )
		{
			var fn = new Gen3Function( ov.Function );
			if ( fn.IsEmpty )
				continue;

			if ( !TryResolveInput( ov.Input, ov.Period, time, inputs, out var x ) )
				continue;
			var y = !string.IsNullOrEmpty( ov.Range ) && TryResolveInput( ov.Range, ov.Period, time, inputs, out var ry ) ? ry : 0f;

			var v = fn.Evaluate( x, y );
			if ( ov.Target == "warp_map" )
				ApplyTransform( ref warpXform, ov.Type, v );
			else if ( ov.Target == "detail_map_a" )
				ApplyTransform( ref detailXform, ov.Type, v );
			else if ( ov.Target == "warp_amount" && ov.Type == 0 )
				warpAmount = v;
			else if ( ov.Target == "detail_fade_a" && ov.Type == 0 )
				detailFade = v;
		}

		return (warpXform, detailXform, warpAmount, detailFade);
	}

	static bool TryResolveInput( string name, float period, float time, in VisionShaderInputs inputs, out float value )
	{
		if ( string.IsNullOrEmpty( name ) || string.Equals( name, "render_time", StringComparison.OrdinalIgnoreCase ) )
		{
			var p = period > 0f ? period : 1f;
			var t = time / p;
			value = t - MathF.Floor( t );
			return true;
		}
		if ( string.Equals( name, "flashlight_intensity", StringComparison.OrdinalIgnoreCase ) )
		{
			value = Math.Clamp( inputs.FlashlightIntensity, 0f, 1f );
			return true;
		}
		if ( string.Equals( name, "odst_health", StringComparison.OrdinalIgnoreCase ) )
		{
			value = Math.Clamp( inputs.Health, 0f, 1f );
			return true;
		}
		if ( string.Equals( name, "odst_damage_stamina", StringComparison.OrdinalIgnoreCase ) )
		{
			value = Math.Clamp( inputs.StaminaDamage, 0f, 1f );
			return true;
		}
		if ( string.Equals( name, "odst_damage_health", StringComparison.OrdinalIgnoreCase ) )
		{
			value = Math.Clamp( inputs.HealthDamage, 0f, 1f );
			return true;
		}
		if ( string.Equals( name, "alpha", StringComparison.OrdinalIgnoreCase ) )
		{
			value = Math.Clamp( inputs.Alpha, 0f, 1f );
			return true;
		}
		value = 0f;
		return false;
	}

	static void ApplyTransform( ref Vector4 xform, int type, float v )
	{
		if ( type == 2 ) { xform.X = v; xform.Y = v; }
		else if ( type == 3 ) xform.X = v;
		else if ( type == 4 ) xform.Y = v;
		else if ( type == 5 ) xform.Z = v;
		else if ( type == 6 ) xform.W = v;
	}
}

// Engine-free tracker for ODST's current_shield_damage (stamina) and current_body_damage (health) VISR overlay pulses.
public struct VisionDamageState
{
	// ODST splits total vitality into 45 body health and 70 stamina (45/115 body fraction).
	public const float BodyFraction = 45f / 115f;
	public const float DecaySeconds = 0.80f;

	public float HealthFraction;
	public float StaminaDamage;
	public float HealthDamage;

	bool _initialized;
	float _prevHealth;
	float _prevArmour;

	// Updates remaining health fraction and recent stamina/health damage pulses from the player's current vitals.
	public void Step( float dt, float health, float maxHealth, float armour, float maxArmour )
	{
		dt = Math.Clamp( dt, 0f, 0.25f );
		StaminaDamage = MathF.Max( 0f, StaminaDamage - dt / DecaySeconds );
		HealthDamage = MathF.Max( 0f, HealthDamage - dt / DecaySeconds );

		var safeMax = maxHealth > 0f ? maxHealth : 100f;
		var clampedHealth = Math.Clamp( health, 0f, safeMax );
		var clampedArmour = MathF.Max( 0f, armour );
		var bodyMax = safeMax * BodyFraction;
		var staminaMax = MathF.Max( safeMax - bodyMax, 1f );
		HealthFraction = Math.Clamp( clampedHealth / MathF.Max( bodyMax, 1f ), 0f, 1f );

		if ( !_initialized || (_prevHealth <= 0f && clampedHealth > 0f) )
		{
			_initialized = true;
			_prevHealth = clampedHealth;
			_prevArmour = clampedArmour;
			if ( clampedHealth > 0f )
			{
				StaminaDamage = 0f;
				HealthDamage = 0f;
			}
			return;
		}

		if ( clampedArmour < _prevArmour )
		{
			var armourScale = maxArmour > 0f ? maxArmour : 100f;
			StaminaDamage = MathF.Min( 1f, StaminaDamage + (_prevArmour - clampedArmour) / armourScale );
		}

		if ( clampedHealth < _prevHealth )
		{
			var staminaDrop = MathF.Max( 0f, _prevHealth - MathF.Max( clampedHealth, bodyMax ) );
			var bodyDrop = MathF.Max( 0f, MathF.Min( _prevHealth, bodyMax ) - clampedHealth );
			if ( staminaDrop > 0f )
				StaminaDamage = MathF.Min( 1f, StaminaDamage + staminaDrop / staminaMax );
			if ( bodyDrop > 0f )
				HealthDamage = MathF.Min( 1f, HealthDamage + bodyDrop / MathF.Max( bodyMax, 1f ) );
		}

		_prevHealth = clampedHealth;
		_prevArmour = clampedArmour;
	}

	public void Reset()
	{
		_initialized = false;
		HealthFraction = 1f;
		StaminaDamage = 0f;
		HealthDamage = 0f;
	}
}

// Engine-free VISR runtime clock: toggle ramp (0->1 in 0.20s, 1->0 in 0.80s) and ping wave cycle.
public struct VisionModeState
{
	public const float RampOnSeconds = 0.20f;
	public const float RampOffSeconds = 0.80f;
	public const float OverbrightnessThreshold = 1.5f;
	public const float OverbrightnessMinDistance = 5.0f;

	// Current toggle state and 0..1 ramped flashlight/vision intensity.
	public bool Enabled;
	public float Intensity;

	// Normalized ping clock: 0..1 on the initial activation sweep, then wraps to 1 + frac so ping.y stays clamped at maxDistance.
	public float PingTime;

	// Steps intensity and ping clock by dt seconds; returns true on the frame a ping cycle wraps (for optional ping sound).
	public bool Step( float dt, VisionPingParams ping )
	{
		dt = Math.Clamp( dt, 0f, 0.25f );
		if ( Enabled )
			Intensity = MathF.Min( 1f, Intensity + dt / RampOnSeconds );
		else
			Intensity = MathF.Max( 0f, Intensity - dt / RampOffSeconds );

		if ( Intensity <= 0f )
		{
			PingTime = 0f;
			return false;
		}

		var prevFloor = MathF.Floor( PingTime );
		PingTime += dt / ping.CycleTime;
		if ( MathF.Floor( PingTime ) > prevFloor )
		{
			PingTime = 1f + (PingTime - MathF.Floor( PingTime ));
			return true;
		}
		return false;
	}

	// Compresses maxDistance toward 5 WU when scene exposure drops below +1.5 stops (daylight adaptation).
	public static float EffectiveMaxDistance( float maxDistance, float exposureStops, float minExposureStops )
	{
		if ( exposureStops >= OverbrightnessThreshold || maxDistance <= OverbrightnessMinDistance )
			return maxDistance;
		var denom = MathF.Max( MathF.Abs( minExposureStops - OverbrightnessThreshold ), 0.001f );
		var t = Math.Clamp( (OverbrightnessThreshold - exposureStops) / denom, 0f, 1f );
		return maxDistance + (OverbrightnessMinDistance - maxDistance) * t;
	}

	// Computes the shader's ping vector: (wavefront dist, initial sweep ceiling, -1/width, unused_w).
	public readonly Vector4 PingVector( VisionPingParams ping, float effectiveMaxDistance )
	{
		var cycleDist = MathF.Max( effectiveMaxDistance + ping.PingWidth + ping.PingSpeed * ping.PingDelay, 0.001f );
		var frac = PingTime - MathF.Floor( PingTime );
		var waveDist = frac * cycleDist;
		var sweepCeiling = PingTime >= 1f ? effectiveMaxDistance : MathF.Min( PingTime * cycleDist, effectiveMaxDistance );
		var invWidth = ping.PingWidth > 0f ? -1f / ping.PingWidth : -1f;
		return new Vector4( waveDist, sweepCeiling, invWidth, ping.UnusedW );
	}
}
