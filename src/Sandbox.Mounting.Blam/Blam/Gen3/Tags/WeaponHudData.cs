using System;
using System.Collections.Generic;

namespace Blam.Gen3.Tags;

// Where a game keeps the HUD fields that moved from Halo 3's: chud state data (ODST inserts skull, survival and PDA state before the unit and weapon masks), render data, the chgd HUD globals row, and the unit HUD.
public sealed record HudOffsets
{
	public int StateSize { get; init; } = 0x2C;
	// How many bytes later than Halo 3's the unit and weapon state masks sit.
	public int StateUnitShift { get; init; }
	// ODST's PDA state (negative: none), which must allow PDA inactive.
	public int StatePda { get; init; } = -1;
	public int RenderSize { get; init; } = 0x40;
	public int GlobalsRowSize { get; init; } = 0x1C8;
	public string UnitHud { get; init; } = @"ui\chud\spartan";

	// A Halo 3 state data offset in this game's state data.
	public int State( int offset ) => offset >= 0x14 ? offset + StateUnitShift : offset;
}

// Index the same maps in the same order as combat data. Keep the widget and bitmap
// references in their original cache, where the tag indices and sprite pages agree.
public sealed class WeaponHudData
{
	readonly Dictionary<string, TagEntry> _tags = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<string, WeaponHud> _parsed = new( StringComparer.OrdinalIgnoreCase );
	int _paletteBase = 14;
	public TagEntry Digits { get; private set; }
	public uint[] Palette { get; private set; }
	public uint[] ElitePalette { get; private set; }

	// The player's own HUD (grenades, binoculars, Reach shield/health), as Get takes it.
	public string UnitHud { get; private set; }
	public string EliteUnitHud { get; private set; }

	public void Collect( CacheFile cache )
	{
		if ( !cache.Game.Offsets.HudInterface.WeaponHud )
			return;
		var reach = cache.Game.Offsets.HudInterface.ReachHud;
		if ( reach ) _paletteBase = 18;
		foreach ( var tag in cache.TagsOf( "chdt" ) )
			if ( tag.Address != 0 && !string.IsNullOrEmpty( tag.Path ) )
				_tags.TryAdd( tag.Path.Replace( '\\', '/' ) + ".chdt", tag );
		var at = cache.Game.Offsets.Hud;
		UnitHud ??= at.UnitHud.Replace( '\\', '/' ) + ".chdt";
		if ( reach ) EliteUnitHud ??= "ui/chud/elite.chdt";
		Digits ??= cache.FindTag( @"objects\weapons\rifle\battle_rifle\bitmaps\numbers_plate", "bitm" )
			?? cache.FindTag( @"objects\weapons\rifle\assault_rifle\bitmaps\numbers_plate", "bitm" );
		if ( Palette is null && cache.FindTag( @"ui\chud\globals", "chgd" ) is { Address: not 0 } globals )
		{
			if ( reach )
			{
				// Reach's chgd block 0 (stride 0x534) holds 32 linear float4 (a, r, g, b) palette colours at +4 (outputs 18..49); row 0 Spartan, row 1 Elite.
				Palette = ReadReachPalette( globals.Data.Element( 0, 0x534, 0 ) );
				ElitePalette = ReadReachPalette( globals.Data.Element( 0, 0x534, 1 ) );
			}
			else
			{
				// First row of chgd block 0 is the Spartan (ODST: the ODST) HUD skin; 28 ARGB32 palette colours start at +4 (outputs 14..41).
				var row = globals.Data.Element( 0, at.GlobalsRowSize, 0 );
				if ( !row.IsNull )
				{
					var colors = new uint[28];
					for ( var i = 0; i < colors.Length; i++ )
						colors[i] = row.U32( 4 + i * 4 );
					Palette = colors;
				}
			}
		}
	}

	static uint[] ReadReachPalette( TagView row )
	{
		if ( row.IsNull ) return null;
		var colors = new uint[32];
		for ( var i = 0; i < colors.Length; i++ )
			colors[i] = PackLinearRgb( row.F32( 8 + i * 16 ), row.F32( 12 + i * 16 ), row.F32( 16 + i * 16 ) );
		return colors;
	}

	internal static uint PackLinearRgb( float r, float g, float b )
	{
		static uint Byte( float v ) => (uint)Math.Clamp( (int)MathF.Round( v * 255f ), 0, 255 );
		return (Byte( r ) << 16) | (Byte( g ) << 8) | Byte( b );
	}

	// Resolves a chud_render_data color_input index to ARGB32 (chud_render_data_fetch_color_output).
	public uint ResolveColor( int outputIndex, uint customA, uint customB, uint customC, uint customD ) =>
		ResolveColor( outputIndex, customA, customB, customC, customD, false );

	public uint ResolveColor( int outputIndex, uint customA, uint customB, uint customC, uint customD, bool elite )
	{
		if ( outputIndex is >= 0 and <= 3 )
			return outputIndex switch { 0 => customA, 1 => customB, 2 => customC, _ => customD };
		var palette = elite && ElitePalette is not null ? ElitePalette : Palette;
		if ( outputIndex >= _paletteBase && palette is not null && outputIndex - _paletteBase < palette.Length )
			return palette[outputIndex - _paletteBase];
		return outputIndex switch
		{
			14 => 0x00031C38u,
			15 => 0x00248BFFu,
			16 => 0x005DA9FFu,
			17 => 0x00F02525u,
			18 => 0x003795FFu,
			19 => 0x00F60606u,
			20 => 0x0000FF00u,
			_ => 0u,
		};
	}

	public WeaponHud Get( string path )
	{
		if ( string.IsNullOrEmpty( path ) ) return null;
		if ( _parsed.TryGetValue( path, out var hud ) ) return hud;
		var key = path.Contains( '\\' ) ? path.Replace( '\\', '/' ) : path;
		if ( !key.EndsWith( ".chdt", StringComparison.OrdinalIgnoreCase ) ) key += ".chdt";
		if ( _parsed.TryGetValue( key, out hud ) ) return hud;
		return _tags.TryGetValue( key, out var tag ) ? _parsed[key] = new WeaponHud( tag.Data ) : null;
	}
}

public enum HudAnchor { TopLeft, TopRight, TopCenter = 2, Crosshair = 4, BottomLeft = 5, Frag = 6, Plasma, Spike, Fire, Parent = 12, Center }
public enum HudInput
{
	Loaded = 8, Reserve, Heat, Battery, GrenadeSelected = 14, GrenadeCount, Charge,
	Yaw = 28, Pitch = 29, WeaponError = 55, WeaponError2 = 56, Autoaim = 57, RemoteDetonate = 69,
	UnitHealth = 100, UnitShield, UnitShieldTrailing, Overshield1, Overshield2, Overshield3,
	Overshield1Trailing, Overshield2Trailing, Overshield3Trailing, BoostEnergy, EquipmentEnergy,
}
public enum HudShader { Simple, Meter, Text, Gradient = 4, Crosshair, SingleColorMeter = 9, ShieldMeter = 11 }
public enum HudTarget { Normal = 1, Enemy = 4, Headshot = 8, PlasmaTrack = 128 }

// Dynamic Reach CHUD state flags evaluated per frame for meters (shield/health, equipment energy, vehicle boost).
[Flags]
public enum ReachHudFlags
{
	None = 0,
	HasShield = 1 << 0,
	ShieldWarning = 1 << 1,
	Overshield1 = 1 << 2,
	Overshield2 = 1 << 3,
	Overshield3 = 1 << 4,
	HasHealth = 1 << 5,
	EquipmentReady = 1 << 6,
	EquipmentDisabled = 1 << 7,
	MotionSensor = 1 << 8,
}

// Active (slot 1) CHUD widget animation (.chad) keyframes sampled in Gen3WeaponHud.
public sealed record HudAnimation(
	int InputSlot, bool Reverse, float PeriodMs,
	(float TimeMs, float Yaw)[] Rotation,
	(float TimeMs, float X, float Y)[] Scale,
	(float TimeMs, float Alpha)[] Alpha,
	(float TimeMs, float Su, float Sv, float Tu, float Tv)[] Texture )
{
	public (float TimeMs, float X, float Y)[] Position { get; init; } = [];
	public int Flags { get; init; }
	public Gen3Function ColorCurve { get; init; }
	public (float TimeMs, float Value)[] Flash { get; init; } = [];
	public bool IsReach { get; init; }

	public static HudAnimation Read( TagView widget )
	{
		var animData = widget.Element( 0x20, 0x78, 0 );
		if ( animData.IsNull ) return null;
		// Slot 1 = active animation (entry stride 0x14 -> offset 0x14).
		var entry = animData.At( 0x14 );
		var flags = entry.U16( 0 );
		var inputSlot = entry.I16( 2 );
		var chad = entry.Reference( 4 );
		if ( chad is null || chad.Address == 0 ) return null;

		var d = chad.Data;
		var period = (float)d.U32( 0x58 );
		var rot = ReadRot( d.Element( 0x10, 0x20, 0 ), false );
		var scl = ReadScale( d.Element( 0x1C, 0x20, 0 ), false );
		var alp = ReadAlpha( d.Element( 0x34, 0x20, 0 ), false );
		var tex = ReadTex( d.Element( 0x4C, 0x20, 0 ), false );
		if ( rot.Length == 0 && scl.Length == 0 && alp.Length == 0 && tex.Length == 0 )
			return null;
		return new HudAnimation( inputSlot, (flags & 1) != 0, period, rot, scl, alp, tex );
	}

	public static HudAnimation ReadReach( TagView widget ) => ReadReachSlot( widget, 1 );

	public static HudAnimation ReadReachSlot( TagView widget, int slot )
	{
		var animData = widget.Element( 0x54, 0x64, 0 );
		if ( animData.IsNull ) return null;
		// Each animation slot has stride 0x14: u8 flags, u8 function, tagRef chad at +4 (1 = active, 2 = flashing).
		var entry = animData.At( slot * 0x14 );
		var flags = entry.U8( 0 );
		var inputSlot = entry.U8( 1 );
		var chad = entry.Reference( 4 );
		if ( chad is null || chad.Address == 0 ) return null;

		var d = chad.Data;
		var chadFlags = d.U16( 0 );
		var period = d.F32( 0x70 );
		var pos = ReadPos( d.Element( 0x04, 0x20, 0 ), true );
		var rot = ReadRot( d.Element( 0x10, 0x20, 0 ), true );
		var scl = ReadScale( d.Element( 0x1C, 0x20, 0 ), true );
		var colBlock = d.Element( 0x28, 0x20, 0 );
		var colorCurve = colBlock.IsNull ? null : new Gen3Function( colBlock.Data( 0x0C ).ToArray() );
		if ( colorCurve is { IsEmpty: true } ) colorCurve = null;
		var alp = ReadAlpha( d.Element( 0x34, 0x20, 0 ), true );
		var fls = ReadAlpha( d.Element( 0x40, 0x20, 0 ), true );
		var tex = ReadTex( d.Element( 0x4C, 0x20, 0 ), true );
		if ( pos.Length == 0 && rot.Length == 0 && scl.Length == 0 && colorCurve is null && alp.Length == 0 && fls.Length == 0 && tex.Length == 0 )
			return null;
		return new HudAnimation( inputSlot, (flags & 1) != 0, period, rot, scl, alp, tex )
		{
			Position = pos,
			Flags = chadFlags,
			ColorCurve = colorCurve,
			Flash = fls,
			IsReach = true,
		};
	}

	static float KeyTime( TagView kf, bool reach ) => reach ? kf.F32( 0 ) : kf.U32( 0 );

	static (float, float, float)[] ReadPos( TagView ch, bool reach )
	{
		if ( ch.IsNull ) return [];
		var list = new List<(float, float, float)>();
		foreach ( var kf in ch.Block( 0, 16 ) )
			list.Add( (KeyTime( kf, reach ), kf.F32( 4 ), kf.F32( 8 )) );
		return list.ToArray();
	}

	static (float, float)[] ReadRot( TagView ch, bool reach )
	{
		if ( ch.IsNull ) return [];
		var list = new List<(float, float)>();
		foreach ( var kf in ch.Block( 0, 16 ) )
			list.Add( (KeyTime( kf, reach ), kf.F32( 4 )) );
		return list.ToArray();
	}

	static (float, float, float)[] ReadScale( TagView ch, bool reach )
	{
		if ( ch.IsNull ) return [];
		var list = new List<(float, float, float)>();
		foreach ( var kf in ch.Block( 0, 12 ) )
			list.Add( (KeyTime( kf, reach ), kf.F32( 4 ), kf.F32( 8 )) );
		return list.ToArray();
	}

	static (float, float)[] ReadAlpha( TagView ch, bool reach )
	{
		if ( ch.IsNull ) return [];
		var list = new List<(float, float)>();
		foreach ( var kf in ch.Block( 0, 8 ) )
			list.Add( (KeyTime( kf, reach ), kf.F32( 4 )) );
		return list.ToArray();
	}

	static (float, float, float, float, float)[] ReadTex( TagView ch, bool reach )
	{
		if ( ch.IsNull ) return [];
		var list = new List<(float, float, float, float, float)>();
		foreach ( var kf in ch.Block( 0, 20 ) )
			list.Add( (KeyTime( kf, reach ), kf.F32( 4 ), kf.F32( 8 ), kf.F32( 12 ), kf.F32( 16 )) );
		return list.ToArray();
	}

	// A time animation runs once from when its widget became active and holds its last key, unless Reach's loop (bit 1) or ping-pong (bit 2) flag is set.
	// Reach extern animations (slots 1/2) sample directly at rawInput * 1000 (milliradians for weapon error, 0..255000 for 0..255 inputs), and slot 3 holds 0.
	public float SampleTimeMs( float input01, float activeMs )
	{
		if ( IsReach )
		{
			if ( InputSlot == 3 ) return 0f;
			float raw;
			if ( InputSlot == 0 )
			{
				raw = activeMs;
			}
			else
			{
				raw = MathF.Max( 0f, input01 * 1000f );
			}
			if ( PeriodMs > 0f )
			{
				if ( (Flags & 2) != 0 ) raw %= PeriodMs;
				else if ( (Flags & 4) != 0 )
				{
					var span = PeriodMs * 2f;
					raw %= span;
					if ( raw > PeriodMs ) raw = span - raw;
				}
				else if ( InputSlot == 0 ) raw = Math.Clamp( raw, 0f, PeriodMs );
			}
			if ( Reverse ) raw = PeriodMs > 0f ? MathF.Max( 0f, PeriodMs - MathF.Min( PeriodMs, raw ) ) : 0f;
			return MathF.Max( 0f, raw );
		}
		var t = InputSlot == 0 ? (PeriodMs > 0 ? Math.Clamp( activeMs / PeriodMs, 0f, 1f ) : 1f) : Math.Clamp( input01, 0f, 1f );
		if ( Reverse ) t = 1f - t;
		return t * (PeriodMs > 0 ? PeriodMs : 1000f);
	}

	public uint? SampleColor( float timeMs )
	{
		if ( ColorCurve is null || ColorCurve.IsEmpty ) return null;
		var t = PeriodMs > 0f ? Math.Clamp( timeMs / PeriodMs, 0f, 1f ) : 0f;
		return ColorCurve.ColorAt( ColorCurve.Evaluate( t ) );
	}

	public float SampleFlash( float timeMs )
	{
		if ( Flash is not { Length: > 0 } ) return 0f;
		if ( Flash.Length == 1 || timeMs <= Flash[0].TimeMs ) return Flash[0].Value;
		if ( timeMs >= Flash[^1].TimeMs ) return Flash[^1].Value;
		for ( var i = 0; i < Flash.Length - 1; i++ )
		{
			if ( timeMs <= Flash[i + 1].TimeMs )
			{
				var span = MathF.Max( 1e-4f, Flash[i + 1].TimeMs - Flash[i].TimeMs );
				var frac = (timeMs - Flash[i].TimeMs) / span;
				return Flash[i].Value + (Flash[i + 1].Value - Flash[i].Value) * frac;
			}
		}
		return Flash[^1].Value;
	}

	public (float X, float Y) SamplePosition( float timeMs )
	{
		if ( Position is not { Length: > 0 } ) return (0f, 0f);
		if ( Position.Length == 1 || timeMs <= Position[0].TimeMs ) return (Position[0].X, Position[0].Y);
		if ( timeMs >= Position[^1].TimeMs ) return (Position[^1].X, Position[^1].Y);
		for ( var i = 0; i < Position.Length - 1; i++ )
		{
			if ( timeMs <= Position[i + 1].TimeMs )
			{
				var span = MathF.Max( 1e-4f, Position[i + 1].TimeMs - Position[i].TimeMs );
				var frac = (timeMs - Position[i].TimeMs) / span;
				return (Position[i].X + (Position[i + 1].X - Position[i].X) * frac, Position[i].Y + (Position[i + 1].Y - Position[i].Y) * frac);
			}
		}
		return (Position[^1].X, Position[^1].Y);
	}

	public float SampleRotation( float timeMs )
	{
		if ( Rotation.Length == 0 ) return 0f;
		if ( Rotation.Length == 1 || timeMs <= Rotation[0].TimeMs ) return Rotation[0].Yaw;
		if ( timeMs >= Rotation[^1].TimeMs ) return Rotation[^1].Yaw;
		for ( var i = 0; i < Rotation.Length - 1; i++ )
		{
			if ( timeMs <= Rotation[i + 1].TimeMs )
			{
				var span = MathF.Max( 1e-4f, Rotation[i + 1].TimeMs - Rotation[i].TimeMs );
				var frac = (timeMs - Rotation[i].TimeMs) / span;
				return Rotation[i].Yaw + (Rotation[i + 1].Yaw - Rotation[i].Yaw) * frac;
			}
		}
		return Rotation[^1].Yaw;
	}

	public (float X, float Y) SampleScale( float timeMs )
	{
		if ( Scale.Length == 0 ) return (1f, 1f);
		if ( Scale.Length == 1 || timeMs <= Scale[0].TimeMs ) return (Scale[0].X, Scale[0].Y);
		if ( timeMs >= Scale[^1].TimeMs ) return (Scale[^1].X, Scale[^1].Y);
		for ( var i = 0; i < Scale.Length - 1; i++ )
		{
			if ( timeMs <= Scale[i + 1].TimeMs )
			{
				var span = MathF.Max( 1e-4f, Scale[i + 1].TimeMs - Scale[i].TimeMs );
				var frac = (timeMs - Scale[i].TimeMs) / span;
				return (Scale[i].X + (Scale[i + 1].X - Scale[i].X) * frac, Scale[i].Y + (Scale[i + 1].Y - Scale[i].Y) * frac);
			}
		}
		return (Scale[^1].X, Scale[^1].Y);
	}

	public float SampleAlpha( float timeMs )
	{
		if ( Alpha.Length == 0 ) return 1f;
		if ( Alpha.Length == 1 || timeMs <= Alpha[0].TimeMs ) return Alpha[0].Alpha;
		if ( timeMs >= Alpha[^1].TimeMs ) return Alpha[^1].Alpha;
		for ( var i = 0; i < Alpha.Length - 1; i++ )
		{
			if ( timeMs <= Alpha[i + 1].TimeMs )
			{
				var span = MathF.Max( 1e-4f, Alpha[i + 1].TimeMs - Alpha[i].TimeMs );
				var frac = (timeMs - Alpha[i].TimeMs) / span;
				return Alpha[i].Alpha + (Alpha[i + 1].Alpha - Alpha[i].Alpha) * frac;
			}
		}
		return Alpha[^1].Alpha;
	}

	public (float Su, float Sv, float Tu, float Tv)? SampleTexture( float timeMs )
	{
		if ( Texture.Length == 0 ) return null;
		if ( Texture.Length == 1 || timeMs <= Texture[0].TimeMs ) return (Texture[0].Su, Texture[0].Sv, Texture[0].Tu, Texture[0].Tv);
		if ( timeMs >= Texture[^1].TimeMs ) return (Texture[^1].Su, Texture[^1].Sv, Texture[^1].Tu, Texture[^1].Tv);
		for ( var i = 0; i < Texture.Length - 1; i++ )
		{
			if ( timeMs <= Texture[i + 1].TimeMs )
			{
				var span = MathF.Max( 1e-4f, Texture[i + 1].TimeMs - Texture[i].TimeMs );
				var frac = (timeMs - Texture[i].TimeMs) / span;
				var a = Texture[i];
				var b = Texture[i + 1];
				return (a.Su + (b.Su - a.Su) * frac, a.Sv + (b.Sv - a.Sv) * frac,
					a.Tu + (b.Tu - a.Tu) * frac, a.Tv + (b.Tv - a.Tv) * frac);
			}
		}
		var last = Texture[^1];
		return (last.Su, last.Sv, last.Tu, last.Tv);
	}
}

// A bitmap sequence points into an atlas, with normalized left/right/top/bottom bounds.
// A stand-alone bitmap can carry an unused sequence index (e.g. the laser's outer ring).
public sealed record HudSprite( TagEntry Bitmap, int Image, int Width, int Height, float Left, float Top, float Right, float Bottom )
{
	public int Sequence { get; init; }

	public static HudSprite Read( TagEntry bitmap, int sequence, bool manualRect = false, int manualTop = 0, int manualLeft = 0, int manualBottom = 0, int manualRight = 0 )
	{
		if ( bitmap is null || bitmap.Address == 0 ) return null;
		var data = bitmap.Data;
		var o = bitmap.Cache.Game.Offsets.Bitmap;
		var index = 0;
		float left = 0, top = 0, right = 1, bottom = 1;
		if ( data.Count( o.Sequences ) > 0 )
		{
			var seq = data.Element( o.Sequences, 0x40, sequence );
			if ( seq.IsNull ) return null;
			var sprite = seq.Element( 0x34, 0x20, 0 );
			index = sprite.IsNull ? seq.I16( 0x20 ) : sprite.I16( 0 );
			if ( !sprite.IsNull )
			{
				left = sprite.F32( 8 );
				right = sprite.F32( 12 );
				top = sprite.F32( 16 );
				bottom = sprite.F32( 20 );
			}
		}
		var image = data.Element( o.Images, 0x38, index );
		if ( image.IsNull ) return null;
		var imgW = image.U16( 4 + o.ImageEntryShift );
		var imgH = image.U16( 6 + o.ImageEntryShift );
		if ( imgW <= 0 || imgH <= 0 ) return null;

		if ( o.ReachFormatEnum )
		{
			// Reach MCC upscaled HUD bitmaps in-place to 2x (more_flags bit 0) or 3x (bit 4); logical canvas size divides by D.
			var moreFlags = image.U8( 9 + o.ImageEntryShift );
			var divisor = (moreFlags & 0x10) != 0 ? 3f : (moreFlags & 0x01) != 0 ? 2f : 1f;
			if ( manualRect )
			{
				if ( manualRight <= manualLeft || manualBottom <= manualTop ) return null;
				left = manualLeft * divisor / imgW;
				right = manualRight * divisor / imgW;
				top = manualTop * divisor / imgH;
				bottom = manualBottom * divisor / imgH;
				return new( bitmap, index, manualRight - manualLeft, manualBottom - manualTop, left, top, right, bottom )
				{
					Sequence = sequence,
				};
			}
			if ( !(right > left && bottom > top) ) return null;
			return new( bitmap, index, (int)MathF.Round( (right - left) * imgW / divisor ),
				(int)MathF.Round( (bottom - top) * imgH / divisor ), left, top, right, bottom )
			{
				Sequence = sequence,
			};
		}

		if ( !(right > left && bottom > top) ) return null;
		return new( bitmap, index, (int)MathF.Round( (right - left) * imgW ),
			(int)MathF.Round( (bottom - top) * imgH ), left, top, right, bottom )
		{
			Sequence = sequence,
		};
	}
}

public sealed class WeaponHud
{
	public int LowAmmo { get; }
	public int LowBattery { get; }
	public IReadOnlyList<Widget> Widgets { get; }

	// Zoom masks in chdt use bit 0 for unzoomed. Combat uses -1 for unzoomed.
	public sealed record Widget( HudAnchor Anchor, int ZoomMask, int HandMask, int TargetMask, HudShader Shader, HudInput Input,
		float X, float Y, float OriginX, float OriginY, float ScaleX, float ScaleY,
		bool MirrorX, bool MirrorY, bool Extend, HudSprite Sprite )
	{
		public int ZoomLabel { get; init; }
		public HudInput Input2 { get; init; }
		public bool Wrap { get; init; }
		public int ColorInputA { get; init; }
		public int ColorInputB { get; init; }
		public int ColorInputC { get; init; }
		public int ColorInputD { get; init; }
		public int ColorInputE { get; init; }
		public uint CustomColorA { get; init; }
		public uint CustomColorB { get; init; }
		public uint CustomColorC { get; init; }
		public uint CustomColorD { get; init; }
		public float[] CustomScalars { get; init; }
		// Where each of the shader's six scalars comes from: 0 and 1 the external inputs, 2 to 5 the custom scalars, -2 constant one, -3 flash.
		public int[] ScalarOutputs { get; init; }
		public HudAnimation ActiveAnim { get; init; }
		public HudAnimation FlashAnim { get; init; }
		public ReachHudFlags ReachRequireAll { get; init; }
		public ReachHudFlags ReachRequireAny { get; init; }
		public ReachHudFlags ReachForbidAny { get; init; }
		public ReachHudFlags ReachFlashAny { get; init; }
		public bool HasReachFlash { get; init; }
		public bool IsReach { get; init; }
		internal bool Additive { get; init; }

		public bool ScalarIsInput( int output ) => ScalarOutputs[output] is 0 or 1;
		public bool ScalarIsFlash( int output ) => ScalarOutputs[output] == -3;
		public HudInput ScalarInput( int output ) => ScalarOutputs[output] == 1 ? Input2 : Input;
		public float CustomScalar( int output ) => ScalarOutputs[output] switch
		{
			-2 => 1f,
			>= 2 and <= 5 and var i => CustomScalars[i - 2],
			_ => 0f,
		};

		public bool Visible( int zoom, bool left, HudTarget target = HudTarget.Normal ) =>
			(ZoomMask & (1 << (zoom + 1))) != 0 && (HandMask & (left ? 2 : 1)) != 0 &&
			(TargetMask == 0 || (TargetMask & (int)target) != 0);

		public bool VisibleReach( ReachHudFlags flags ) =>
			(flags & ReachRequireAll) == ReachRequireAll &&
			(ReachRequireAny == ReachHudFlags.None || (flags & ReachRequireAny) != 0) &&
			(flags & ReachForbidAny) == 0;

		public bool IsReachFlashing( ReachHudFlags flags ) =>
			HasReachFlash && (flags & ReachFlashAny) != 0;

		public int Grenade => Anchor is >= HudAnchor.Frag and <= HudAnchor.Fire ? (int)Anchor - (int)HudAnchor.Frag : -1;
	}

	internal WeaponHud( TagView data )
	{
		LowAmmo = data.I32( 0xC );
		LowBattery = data.I32( 0x14 );
		var at = data.Cache.Game.Offsets.Hud;
		var widgets = new List<Widget>();
		Widgets = widgets;
		if ( data.Cache.Game.Offsets.HudInterface.ReachHud )
		{
			ReadReach( data, widgets );
			return;
		}
		foreach ( var group in data.Block( 0, 0x50 ) )
		{
			// Weapon stats, crosshair and the grenade collections of the Spartan HUD.
			if ( group.I16( 4 ) is not (1 or 2 or 4 or 7 or 8) ) continue;
			var parent = group.Element( 0x14, 0x1C, 0 );
			var anchor = parent.IsNull ? HudAnchor.Crosshair : (HudAnchor)parent.I16( 0 );
			if ( group.I16( 4 ) == 1 && (parent.IsNull || anchor is not (HudAnchor.TopRight or HudAnchor.TopLeft or HudAnchor.Crosshair)) ) continue;
			if ( group.I16( 4 ) == 2 && anchor is not (HudAnchor.Crosshair or HudAnchor.Center) ) continue;
			// The sniper's halfscreen headshot dot has no window condition of its own.
			if ( group.StringId( 0 )?.EndsWith( "_halfscreen" ) == true ) continue;
			var zoom = 7;
			var hands = 3;
			if ( !ApplyState( at, group, ref zoom, ref hands ) ) continue;
			foreach ( var bitmap in group.Block( 0x38, 0x54 ) ) Add( at, bitmap, false, parent, anchor, zoom, hands, widgets );
			foreach ( var text in group.Block( 0x44, 0x48 ) ) Add( at, text, true, parent, anchor, zoom, hands, widgets );
		}
	}

	// Fullscreen Spartan, normal crosshair, no transient pickup/lock-on animations, PDA closed (ODST).
	// Flash conditions affect the color of a meter, never whether it exists.
	static bool ApplyState( HudOffsets at, TagView widget, ref int zoom, ref int hands )
	{
		var s = widget.Element( 8, at.StateSize, 0 );
		if ( s.IsNull ) return true;
		if ( !Matches( s.U16( 4 ), 1 ) || !Matches( s.U16( 10 ), 1 ) || s.U16( at.State( 0x14 ) ) != 0 ||
			!Matches( s.U16( at.State( 0x18 ) ), 0xE ) || s.U16( at.State( 0x1C ) ) != 0 || !Matches( s.U16( at.State( 0x22 ) ), 4 ) ) return false;
		if ( at.StatePda >= 0 && !Matches( s.U16( at.StatePda ), 2 ) ) return false;
		if ( s.U16( at.State( 0x16 ) ) != 0 ) zoom &= s.U16( at.State( 0x16 ) );
		if ( s.U16( at.State( 0x1E ) ) != 0 ) hands &= s.U16( at.State( 0x1E ) );
		if ( (s.U16( at.State( 0x28 ) ) & 1) != 0 ) zoom &= 1;
		return hands != 0 && zoom != 0;

		static bool Matches( int mask, int value ) => mask == 0 || (mask & value) != 0;
	}

	static void Add( HudOffsets at, TagView w, bool text, TagView parent, HudAnchor anchor, int zoom, int hands, List<Widget> widgets )
	{
		if ( !ApplyState( at, w, ref zoom, ref hands ) ) return;
		var placement = w.Element( 0x14, 0x1C, 0 );
		var render = w.Element( 0x2C, at.RenderSize, 0 );
		if ( placement.IsNull || render.IsNull ) return;
		var shader = (HudShader)render.I16( 0 );
		var input = (HudInput)render.I16( 4 );
		int zoomLabel = 0;
		if ( text && input is not (HudInput.Loaded or HudInput.Reserve or HudInput.Battery or HudInput.GrenadeCount) )
		{
			var label = w.StringId( 0x44 );
			if ( label?.EndsWith( 'x' ) != true || !int.TryParse( label[..^1], out zoomLabel ) ) return;
		}
		if ( !text && shader is not (HudShader.Simple or HudShader.Crosshair or HudShader.Meter or HudShader.Gradient) ) return;
		if ( shader == HudShader.Meter && (input != HudInput.Loaded || w.StringId( 0 )?.StartsWith( "meter_border" ) == true) ) return;
		var sprite = text ? null : HudSprite.Read( w.Reference( 0x40 ), w.U8( 0x50 ) );
		if ( !text && sprite is null ) return;
		var flags = text ? 0 : w.U16( 0x3C );
		var x = placement.F32( 12 );
		var y = placement.F32( 16 );
		var sx = placement.F32( 20 );
		var sy = placement.F32( 24 );
		if ( (HudAnchor)placement.I16( 0 ) == HudAnchor.Parent && !parent.IsNull )
		{
			x = parent.F32( 12 ) + x * parent.F32( 20 );
			y = parent.F32( 16 ) + y * parent.F32( 24 );
			sx *= parent.F32( 20 );
			sy *= parent.F32( 24 );
		}
		else anchor = (HudAnchor)placement.I16( 0 );
		var state = w.Element( 8, at.StateSize, 0 );
		var input2 = (HudInput)render.I16( 6 );
		var customA = render.U32( 0x08 );
		var customB = render.U32( 0x0C );
		var customC = render.U32( 0x10 );
		var customD = render.U32( 0x14 );
		var colorInputA = render.U16( 0x28 );
		var colorInputB = render.U16( 0x2A );
		var colorInputC = render.U16( 0x2C );
		var colorInputD = render.U16( 0x2E );
		var anim = text ? null : HudAnimation.Read( w );
		widgets.Add( new( anchor, zoom, hands, state.IsNull ? 0 : state.U16( at.State( 0x20 ) ), shader, input, x, y, placement.F32( 4 ), placement.F32( 8 ), sx, sy,
			(flags & 1) != 0, (flags & 2) != 0, (flags & 4) != 0, sprite )
		{
			ZoomLabel = zoomLabel,
			Input2 = input2,
			Wrap = (flags & 0x10) != 0,
			ColorInputA = colorInputA,
			ColorInputB = colorInputB,
			ColorInputC = colorInputC,
			ColorInputD = colorInputD,
			CustomColorA = customA,
			CustomColorB = customB,
			CustomColorC = customC,
			CustomColorD = customD,
			CustomScalars = [render.F32( 0x18 ), render.F32( 0x1C ), render.F32( 0x20 ), render.F32( 0x24 )],
			ScalarOutputs = [render.U16( 0x34 ), render.U16( 0x36 ), render.U16( 0x38 ), render.U16( 0x3A ), render.U16( 0x3C ), render.U16( 0x3E )],
			ActiveAnim = anim,
		} );
	}

	struct ReachState
	{
		public int Zoom;
		public int Hands;
		public int Target;
		public bool Binoculars;
		public int GrenadeSelect;
		public ReachHudFlags RequireAll;
		public ReachHudFlags RequireAny;
		public ReachHudFlags ForbidAny;
		public ReachHudFlags FlashAny;
		public bool HasFlash;
	}

	static void ReadReach( TagView data, List<Widget> widgets )
	{
		foreach ( var group in data.Block( 0, 0xDC ) )
		{
			var cls = group.U8( 4 );
			var groupName = group.StringId( 0 );
			var isHealthMeter = cls == 0 && string.Equals( groupName, "health_meter", StringComparison.OrdinalIgnoreCase );
			if ( cls is not (1 or 2 or 3 or 4) && !isHealthMeter ) continue;
			if ( groupName?.EndsWith( "_halfscreen", StringComparison.OrdinalIgnoreCase ) == true ) continue;

			var state = new ReachState { Zoom = 7, Hands = 3 };
			if ( !ApplyReachState( group, ref state ) ) continue;

			var parent = group.Element( 0x38, 0x1C, 0 );
			var anchor = parent.IsNull ? HudAnchor.Crosshair : MapReachAnchor( parent.U8( 1 ) );

			// Spartan grenades use one collection with a Datasource (stride 0x20, count at +0x6 = 2: Frag, Plasma) and flag bit 8 to index sprites.
			if ( cls == 4 )
			{
				var ds = group.Element( 0x8C, 0x20, 0 );
				var count = ds.IsNull ? 2 : Math.Clamp( ds.U16( 6 ) is > 0 and var n ? n : 2, 1, 2 );
				float iconX = 0, iconY = 0;
				var hasIconOrigin = false;
				foreach ( var bw in group.Block( 0x98, 0x9C ) )
				{
					var ws = state;
					if ( !ApplyReachState( bw, ref ws ) || ws.GrenadeSelect != 1 ) continue;
					var pl = bw.Element( 0x38, 0x1C, 0 );
					if ( !pl.IsNull )
					{
						iconX = pl.F32( 12 );
						iconY = pl.F32( 16 );
						hasIconOrigin = true;
					}
					for ( var g = 0; g < count; g++ )
						AddReach( bw, false, default, HudAnchor.Frag + g, ws, widgets, grenadeOffset: g, overrideOffset: (0f, 0f) );
				}
				foreach ( var tw in group.Block( 0xA4, 0x84 ) )
				{
					var ws = state;
					if ( !ApplyReachState( tw, ref ws ) || ws.GrenadeSelect != 1 ) continue;
					var pl = tw.Element( 0x38, 0x1C, 0 );
					var dx = hasIconOrigin && !pl.IsNull ? pl.F32( 12 ) - iconX : 24f;
					var dy = hasIconOrigin && !pl.IsNull ? pl.F32( 16 ) - iconY : -16f;
					for ( var g = 0; g < count; g++ )
						AddReach( tw, true, default, HudAnchor.Frag + g, ws, widgets, grenadeOffset: g, overrideOffset: (dx, dy) );
				}
				continue;
			}

			if ( cls == 1 && !parent.IsNull && anchor is not (HudAnchor.TopRight or HudAnchor.TopLeft or HudAnchor.Crosshair or HudAnchor.BottomLeft) ) continue;
			if ( cls == 2 && !parent.IsNull && !state.Binoculars && anchor is not (HudAnchor.Crosshair or HudAnchor.Center) ) continue;
			if ( (cls == 3 || isHealthMeter) && !parent.IsNull && anchor != HudAnchor.TopCenter ) continue;
			foreach ( var bitmap in group.Block( 0x98, 0x9C ) ) AddReach( bitmap, false, parent, anchor, state, widgets );
			foreach ( var text in group.Block( 0xA4, 0x84 ) ) AddReach( text, true, parent, anchor, state, widgets );
		}
	}

	static void AddReach( TagView w, bool text, TagView parent, HudAnchor anchor, ReachState state, List<Widget> widgets,
		int grenadeOffset = -1, (float X, float Y)? overrideOffset = null )
	{
		if ( !ApplyReachState( w, ref state ) ) return;
		var placement = w.Element( 0x38, 0x1C, 0 );
		var render = w.Element( 0x70, 0x78, 0 );
		if ( placement.IsNull || render.IsNull ) return;

		if ( state.Binoculars )
		{
			anchor = HudAnchor.Center;
			state.Zoom &= 6;
		}
		if ( state.Zoom == 0 ) return;

		var shader = MapReachShader( render.U8( 0 ) );
		if ( (int)shader < 0 ) return;

		var widgetName = w.StringId( 0 );
		var input = MapReachInput( w.U16( 8 ) );
		var input2 = MapReachInput( w.U16( 10 ) );
		var zoomLabel = 0;
		if ( text && input is not (HudInput.Loaded or HudInput.Reserve or HudInput.Battery or HudInput.GrenadeCount) )
		{
			var label = w.StringId( 0x80 );
			if ( label?.EndsWith( 'x' ) != true || !int.TryParse( label[..^1], out zoomLabel ) ) return;
		}
		if ( !text && shader is not (HudShader.Simple or HudShader.Crosshair or HudShader.Meter or HudShader.Gradient or HudShader.SingleColorMeter or HudShader.ShieldMeter) ) return;
		if ( !text && shader == HudShader.Meter && (input is not (HudInput.Loaded or HudInput.Battery or HudInput.Charge or HudInput.Heat or HudInput.BoostEnergy or HudInput.EquipmentEnergy or HudInput.UnitHealth) || widgetName?.StartsWith( "meter_border" ) == true) )
			return;
		// Skip the boot-only flash blob inside Reach's health_meter collection.
		if ( !text && string.Equals( widgetName, "shield_boot_blob", StringComparison.OrdinalIgnoreCase ) )
			return;

		var anim = text ? null : HudAnimation.ReadReachSlot( w, 1 );
		var flashAnim = text ? null : HudAnimation.ReadReachSlot( w, 2 );
		// Skip dormant flash overlays whose active animation holds alpha at 0 (unless they have a dynamic flash state).
		if ( !state.HasFlash && anim is { Alpha.Length: > 0 } && Array.TrueForAll( anim.Alpha, k => k.Alpha <= 0.001f ) )
			return;

		var flags = text ? 0u : w.U32( 0x7C );
		HudSprite sprite = null;
		if ( !text )
		{
			var seq = w.U8( 0x90 ) + (grenadeOffset >= 0 && (flags & 0x100) != 0 ? grenadeOffset : 0);
			var manual = (flags & 0x800000) != 0;
			sprite = HudSprite.Read( w.Reference( 0x80 ), seq, manual, w.I16( 0x94 ), w.I16( 0x96 ), w.I16( 0x98 ), w.I16( 0x9A ) );
			if ( sprite is null ) return;
		}

		var x = overrideOffset?.X ?? placement.F32( 12 );
		var y = overrideOffset?.Y ?? placement.F32( 16 );
		var sx = placement.F32( 20 );
		var sy = placement.F32( 24 );
		var childAnchor = MapReachAnchor( placement.U8( 1 ) );
		if ( grenadeOffset >= 0 )
		{
			// Grenade expansion passes the target Frag/Plasma anchor directly.
		}
		else if ( state.Binoculars )
		{
			// Reach's binoculars collection sits at Crosshair B with y=-120 to undo Reach's lowered crosshair; keep its scale centered on the screen.
			if ( childAnchor == HudAnchor.Parent && !parent.IsNull )
			{
				x *= parent.F32( 20 );
				y *= parent.F32( 24 );
				sx *= parent.F32( 20 );
				sy *= parent.F32( 24 );
			}
			anchor = HudAnchor.Center;
		}
		else if ( childAnchor == HudAnchor.Parent && !parent.IsNull )
		{
			x = parent.F32( 12 ) + x * parent.F32( 20 );
			y = parent.F32( 16 ) + y * parent.F32( 24 );
			sx *= parent.F32( 20 );
			sy *= parent.F32( 24 );
		}
		else
		{
			anchor = childAnchor;
		}
		if ( (int)anchor < 0 ) return;

		// Reach stores Origin in [0, 1] with (0.5, 0.5) centered; Halo 3 uses [-1, +1] with (0, 0) centered.
		var originX = placement.F32( 4 ) * 2f - 1f;
		var originY = placement.F32( 8 ) * 2f - 1f;
		var customA = WeaponHudData.PackLinearRgb( render.F32( 0x08 ), render.F32( 0x0C ), render.F32( 0x10 ) );
		var customB = WeaponHudData.PackLinearRgb( render.F32( 0x18 ), render.F32( 0x1C ), render.F32( 0x20 ) );
		var customC = WeaponHudData.PackLinearRgb( render.F32( 0x28 ), render.F32( 0x2C ), render.F32( 0x30 ) );
		var customD = WeaponHudData.PackLinearRgb( render.F32( 0x38 ), render.F32( 0x3C ), render.F32( 0x40 ) );

		widgets.Add( new( anchor, state.Zoom, state.Hands, state.Target, shader, input, x, y, originX, originY, sx, sy,
			(flags & 1) != 0, (flags & 2) != 0, (flags & 8) != 0, sprite )
		{
			ZoomLabel = zoomLabel,
			Input2 = input2,
			Wrap = (flags & 0x20) != 0,
			ColorInputA = render.U16( 0x54 ),
			ColorInputB = render.U16( 0x56 ),
			ColorInputC = render.U16( 0x58 ),
			ColorInputD = render.U16( 0x5A ),
			ColorInputE = render.U16( 0x5C ),
			CustomColorA = customA,
			CustomColorB = customB,
			CustomColorC = customC,
			CustomColorD = customD,
			CustomScalars = [render.F32( 0x44 ), render.F32( 0x48 ), render.F32( 0x4C ), render.F32( 0x50 )],
			ScalarOutputs =
			[
				MapReachScalarOutput( render.U16( 0x60 ) ), MapReachScalarOutput( render.U16( 0x62 ) ),
				MapReachScalarOutput( render.U16( 0x64 ) ), MapReachScalarOutput( render.U16( 0x66 ) ),
				MapReachScalarOutput( render.U16( 0x68 ) ), MapReachScalarOutput( render.U16( 0x6A ) ),
			],
			ActiveAnim = anim,
			FlashAnim = flashAnim,
			ReachRequireAll = state.RequireAll,
			ReachRequireAny = state.RequireAny,
			ReachForbidAny = state.ForbidAny,
			ReachFlashAny = state.FlashAny,
			HasReachFlash = state.HasFlash,
			IsReach = true,
			Additive = render.I16( 0x74 ) == 1,
		} );
	}

	// Converts s&box CCW view yaw (degrees) and Reach scenario north offset (radians) to Reach's 0..1 CHUD yaw input.
	internal static float ReachYawInput( float viewYawDegrees, float localNorthRadians = 0f )
	{
		var turns = (-viewYawDegrees + localNorthRadians * (180f / MathF.PI)) / 360f;
		return turns - MathF.Floor( turns );
	}

	// Applies CHUD texture animation scale and translation to normalized sprite bounds, wrapping the start into [0, 1) when looping.
	internal static (float U0, float V0, float USpan, float VSpan) ApplyTextureTransform(
		float left, float top, float right, float bottom,
		float su, float sv, float tu, float tv, bool wrap, bool isReach )
	{
		var scaleU = su != 0f ? su : 1f;
		var scaleV = sv != 0f ? sv : 1f;
		var uSpan = (right - left) * scaleU;
		var vSpan = (bottom - top) * scaleV;
		var u0 = isReach ? left * scaleU + tu : left + (right - left) * tu;
		var v0 = isReach ? top * scaleV + tv : top + (bottom - top) * tv;
		if ( wrap )
		{
			u0 -= MathF.Floor( u0 );
			v0 -= MathF.Floor( v0 );
		}
		return (u0, v0, uSpan, vSpan);
	}

	// Reach State Data (0x38): CNF Yes groups (+0x00), Flash groups (+0x0C) and forbidden No groups (+0x18).
	static bool ApplyReachState( TagView widget, ref ReachState state )
	{
		var s = widget.Element( 0x1C, 0x38, 0 );
		if ( s.IsNull ) return true;

		foreach ( var group in s.Block( 0x00, 0x0C ) )
		{
			var triggers = group.Block( 0, 8 );
			if ( triggers.Count == 0 ) continue;
			var staticPass = false;
			var zoomMask = 0;
			var handMask = 0;
			var targetMask = 0;
			var binoculars = false;
			var grenadeSelect = 0;
			var posFlags = ReachHudFlags.None;
			var negFlags = ReachHudFlags.None;
			var posCount = 0;

			foreach ( var t in triggers )
			{
				var inverted = (t.U8( 0 ) & 1) != 0;
				var id = t.I32( 4 );
				if ( MapReachFlag( id ) is { } mapped )
				{
					if ( inverted == mapped.Inverted )
					{
						posFlags |= mapped.Flag;
						posCount++;
					}
					else
					{
						negFlags |= mapped.Flag;
					}
					continue;
				}
				switch ( id )
				{
					case 83: zoomMask |= inverted ? 1 : 6; break;
					case 84: zoomMask |= inverted ? 6 : 1; break;
					case 85: zoomMask |= inverted ? 5 : 2; break;
					case 86: zoomMask |= inverted ? 3 : 4; break;
					case 97: handMask |= inverted ? 2 : 1; break;
					case 98: handMask |= inverted ? 1 : 2; break;
					case 102: targetMask |= inverted ? (int)HudTarget.Normal : (int)(HudTarget.Enemy | HudTarget.Headshot); break;
					case 103: targetMask |= inverted ? (int)(HudTarget.Normal | HudTarget.Enemy) : (int)HudTarget.Headshot; break;
					case 106: if ( !inverted ) targetMask |= (int)HudTarget.PlasmaTrack; else staticPass = true; break;
					case 49: if ( !inverted ) binoculars = true; else staticPass = true; break;
					case 93: if ( !inverted ) grenadeSelect |= 1; else grenadeSelect |= 2; break;
					case 94: if ( !inverted ) grenadeSelect |= 2; else grenadeSelect |= 1; break;
					case 1:
					case 67:
						if ( !inverted ) staticPass = true;
						break;
					default:
						if ( inverted ) staticPass = true;
						break;
				}
			}

			if ( staticPass ) continue;
			if ( zoomMask != 0 ) { state.Zoom &= zoomMask; continue; }
			if ( handMask != 0 ) { state.Hands &= handMask; continue; }
			if ( targetMask != 0 ) { state.Target = state.Target == 0 ? targetMask : (state.Target & targetMask); continue; }
			if ( binoculars ) { state.Binoculars = true; continue; }
			if ( grenadeSelect != 0 ) { state.GrenadeSelect = grenadeSelect; continue; }
			if ( posCount > 0 )
			{
				if ( posCount == 1 ) state.RequireAll |= posFlags;
				else state.RequireAny |= posFlags;
				continue;
			}
			if ( negFlags != ReachHudFlags.None )
			{
				state.ForbidAny |= negFlags;
				continue;
			}
			return false;
		}

		foreach ( var group in s.Block( 0x0C, 0x0C ) )
		{
			foreach ( var t in group.Block( 0, 8 ) )
			{
				var inverted = (t.U8( 0 ) & 1) != 0;
				var id = t.I32( 4 );
				if ( MapReachFlag( id ) is { } mapped && inverted == mapped.Inverted )
				{
					state.HasFlash = true;
					state.FlashAny |= mapped.Flag;
				}
			}
		}

		foreach ( var group in s.Block( 0x18, 0x0C ) )
		{
			foreach ( var t in group.Block( 0, 8 ) )
			{
				var inverted = (t.U8( 0 ) & 1) != 0;
				var id = t.I32( 4 );
				if ( MapReachFlag( id ) is { } mapped )
				{
					// A No trigger hides the widget when its condition holds: forbid positive flags, require negated ones.
					if ( inverted == mapped.Inverted ) state.ForbidAny |= mapped.Flag;
					else state.RequireAll |= mapped.Flag;
					continue;
				}
				if ( inverted ) continue;
				switch ( id )
				{
					case 83: state.Zoom &= ~6; break;
					case 84: state.Zoom &= ~1; break;
					case 85: state.Zoom &= ~2; break;
					case 86: state.Zoom &= ~4; break;
					case 97: state.Hands &= ~1; break;
					case 98: state.Hands &= ~2; break;
					case 1:
					case 67:
						return false;
				}
			}
		}

		return state.Zoom != 0 && state.Hands != 0;
	}

	static (ReachHudFlags Flag, bool Inverted)? MapReachFlag( int triggerId ) => triggerId switch
	{
		31 => (ReachHudFlags.ShieldWarning, false),
		32 => (ReachHudFlags.HasShield, false),
		33 => (ReachHudFlags.Overshield1, false),
		34 => (ReachHudFlags.Overshield2, false),
		35 => (ReachHudFlags.Overshield3, false),
		47 => (ReachHudFlags.MotionSensor, false),
		48 => (ReachHudFlags.MotionSensor, true),
		50 => (ReachHudFlags.HasHealth, false),
		53 => (ReachHudFlags.EquipmentDisabled, false),
		54 => (ReachHudFlags.EquipmentReady, false),
		_ => null,
	};

	static HudAnchor MapReachAnchor( int anchor ) => anchor switch
	{
		0 => HudAnchor.Parent,
		1 => HudAnchor.TopLeft,
		2 => HudAnchor.TopCenter,
		3 => HudAnchor.TopRight,
		4 => HudAnchor.Center,
		5 => HudAnchor.BottomLeft,
		17 => HudAnchor.Crosshair,
		_ => (HudAnchor)(-1),
	};

	static HudShader MapReachShader( int shader ) => shader switch
	{
		0 or 1 => HudShader.Simple,
		2 => HudShader.Meter,
		3 => HudShader.Text,
		4 => HudShader.ShieldMeter,
		5 => HudShader.Gradient,
		6 => HudShader.Crosshair,
		10 => HudShader.SingleColorMeter,
		_ => (HudShader)(-1),
	};

	static HudInput MapReachInput( int input ) => input switch
	{
		1 => (HudInput)1,
		23 => HudInput.UnitHealth,
		25 => HudInput.UnitShield,
		26 => HudInput.Overshield1,
		27 => HudInput.Overshield2,
		28 => HudInput.Overshield3,
		29 => HudInput.UnitShieldTrailing,
		30 => HudInput.Overshield1Trailing,
		31 => HudInput.Overshield2Trailing,
		32 => HudInput.Overshield3Trailing,
		35 => HudInput.BoostEnergy,
		37 => HudInput.Yaw,
		38 => HudInput.Pitch,
		47 => HudInput.Loaded,
		48 => HudInput.Reserve,
		50 => HudInput.Heat,
		52 => HudInput.Battery,
		55 => HudInput.WeaponError,
		56 => HudInput.WeaponError2,
		57 => HudInput.Autoaim,
		64 => HudInput.GrenadeCount,
		66 => HudInput.Charge,
		69 => HudInput.RemoteDetonate,
		73 => HudInput.EquipmentEnergy,
		_ => 0,
	};

	// Reach scalar outputs shift +2 (0=Zero, 1=One, 2=InputA, 3=InputB, 4..7=CustomA..D, 8=Flash) vs Halo 3 (0=InputA, 1=InputB, 2..5=CustomA..D).
	static int MapReachScalarOutput( int output ) => output switch
	{
		1 => -2,
		2 => 0,
		3 => 1,
		>= 4 and <= 7 => output - 2,
		8 => -3,
		_ => -1,
	};
}
