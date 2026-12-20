using System;
using System.Collections.Generic;

namespace Blam.Halo3.Tags;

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
	public TagEntry Digits { get; private set; }
	public uint[] Palette { get; private set; }

	// The player's own HUD (grenades, binoculars), as Get takes it.
	public string UnitHud { get; private set; }

	public void Collect( CacheFile cache )
	{
		if ( !cache.Game.Offsets.HudInterface.WeaponHud )
			return;
		foreach ( var tag in cache.TagsOf( "chdt" ) )
			if ( tag.Address != 0 && !string.IsNullOrEmpty( tag.Path ) )
				_tags.TryAdd( tag.Path.Replace( '\\', '/' ) + ".chdt", tag );
		var at = cache.Game.Offsets.Hud;
		UnitHud ??= at.UnitHud.Replace( '\\', '/' ) + ".chdt";
		Digits ??= cache.FindTag( @"objects\weapons\rifle\battle_rifle\bitmaps\numbers_plate", "bitm" );
		if ( Palette is null && cache.FindTag( @"ui\chud\globals", "chgd" ) is { Address: not 0 } globals )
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

	// Resolves a chud_render_data color_input index to ARGB32 (chud_render_data_fetch_color_output).
	public uint ResolveColor( int outputIndex, uint customA, uint customB, uint customC, uint customD ) => outputIndex switch
	{
		0 => customA,
		1 => customB,
		2 => customC,
		3 => customD,
		>= 14 when Palette is not null && outputIndex - 14 < Palette.Length => Palette[outputIndex - 14],
		14 => 0x00031C38u,
		15 => 0x00248BFFu,
		16 => 0x005DA9FFu,
		17 => 0x00F02525u,
		18 => 0x003795FFu,
		19 => 0x00F60606u,
		20 => 0x0000FF00u,
		_ => 0u,
	};

	public WeaponHud Get( string path )
	{
		if ( string.IsNullOrEmpty( path ) ) return null;
		if ( _parsed.TryGetValue( path, out var hud ) ) return hud;
		return _tags.TryGetValue( path, out var tag ) ? _parsed[path] = new WeaponHud( tag.Data ) : null;
	}
}

public enum HudAnchor { TopLeft, TopRight, Crosshair = 4, Frag = 6, Plasma, Spike, Fire, Parent = 12, Center }
public enum HudInput { Loaded = 8, Reserve, Heat, Battery, GrenadeSelected = 14, GrenadeCount, Charge, Yaw = 28, Pitch = 29 }
public enum HudShader { Simple, Meter, Text, Gradient = 4, Crosshair }
public enum HudTarget { Normal = 1, Enemy = 4, Headshot = 8, PlasmaTrack = 128 }

// Active (slot 1) CHUD widget animation (.chad) keyframes sampled in Halo3WeaponHud.
public sealed record HudAnimation(
	int InputSlot, bool Reverse, float PeriodMs,
	(float TimeMs, float Yaw)[] Rotation,
	(float TimeMs, float X, float Y)[] Scale,
	(float TimeMs, float Alpha)[] Alpha,
	(float TimeMs, float Su, float Sv, float Tu, float Tv)[] Texture )
{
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
		var rot = ReadRot( d.Element( 0x10, 0x20, 0 ) );
		var scl = ReadScale( d.Element( 0x1C, 0x20, 0 ) );
		var alp = ReadAlpha( d.Element( 0x34, 0x20, 0 ) );
		var tex = ReadTex( d.Element( 0x4C, 0x20, 0 ) );
		if ( rot.Length == 0 && scl.Length == 0 && alp.Length == 0 && tex.Length == 0 )
			return null;
		return new HudAnimation( inputSlot, (flags & 1) != 0, period, rot, scl, alp, tex );
	}

	static (float, float)[] ReadRot( TagView ch )
	{
		if ( ch.IsNull ) return [];
		var list = new List<(float, float)>();
		foreach ( var kf in ch.Block( 0, 16 ) )
			list.Add( (kf.U32( 0 ), kf.F32( 4 )) );
		return list.ToArray();
	}

	static (float, float, float)[] ReadScale( TagView ch )
	{
		if ( ch.IsNull ) return [];
		var list = new List<(float, float, float)>();
		foreach ( var kf in ch.Block( 0, 12 ) )
			list.Add( (kf.U32( 0 ), kf.F32( 4 ), kf.F32( 8 )) );
		return list.ToArray();
	}

	static (float, float)[] ReadAlpha( TagView ch )
	{
		if ( ch.IsNull ) return [];
		var list = new List<(float, float)>();
		foreach ( var kf in ch.Block( 0, 8 ) )
			list.Add( (kf.U32( 0 ), kf.F32( 4 )) );
		return list.ToArray();
	}

	static (float, float, float, float, float)[] ReadTex( TagView ch )
	{
		if ( ch.IsNull ) return [];
		var list = new List<(float, float, float, float, float)>();
		foreach ( var kf in ch.Block( 0, 20 ) )
			list.Add( (kf.U32( 0 ), kf.F32( 4 ), kf.F32( 8 ), kf.F32( 12 ), kf.F32( 16 )) );
		return list.ToArray();
	}

	// A time animation runs once from when its widget became active and holds its last key.
	public float SampleTimeMs( float input01, float activeMs )
	{
		var t = InputSlot == 0 ? (PeriodMs > 0 ? Math.Clamp( activeMs / PeriodMs, 0f, 1f ) : 1f) : Math.Clamp( input01, 0f, 1f );
		if ( Reverse ) t = 1f - t;
		return t * (PeriodMs > 0 ? PeriodMs : 1000f);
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

	public static HudSprite Read( TagEntry bitmap, int sequence )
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
		if ( image.IsNull || !(right > left && bottom > top) ) return null;
		return new( bitmap, index, (int)MathF.Round( (right - left) * image.U16( 4 + o.ImageEntryShift ) ),
			(int)MathF.Round( (bottom - top) * image.U16( 6 + o.ImageEntryShift ) ), left, top, right, bottom )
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
		public uint CustomColorA { get; init; }
		public uint CustomColorB { get; init; }
		public uint CustomColorC { get; init; }
		public uint CustomColorD { get; init; }
		public float[] CustomScalars { get; init; }
		// Where each of the shader's six scalars comes from: 0 and 1 the external inputs, 2 to 5 the custom scalars.
		public int[] ScalarOutputs { get; init; }
		public HudAnimation ActiveAnim { get; init; }

		public bool ScalarIsInput( int output ) => ScalarOutputs[output] is 0 or 1;
		public HudInput ScalarInput( int output ) => ScalarOutputs[output] == 1 ? Input2 : Input;
		public float CustomScalar( int output ) => ScalarOutputs[output] is >= 2 and <= 5 and var i ? CustomScalars[i - 2] : 0f;

		public bool Visible( int zoom, bool left, HudTarget target = HudTarget.Normal ) =>
			(ZoomMask & (1 << (zoom + 1))) != 0 && (HandMask & (left ? 2 : 1)) != 0 &&
			(TargetMask == 0 || (TargetMask & (int)target) != 0);

		public int Grenade => Anchor is >= HudAnchor.Frag and <= HudAnchor.Fire ? (int)Anchor - (int)HudAnchor.Frag : -1;
	}

	internal WeaponHud( TagView data )
	{
		LowAmmo = data.I32( 0xC );
		LowBattery = data.I32( 0x14 );
		var at = data.Cache.Game.Offsets.Hud;
		var widgets = new List<Widget>();
		Widgets = widgets;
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
}
