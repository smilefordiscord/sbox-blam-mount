using System.Text.Json;
using Halo2.Data;

namespace Halo2.UI;

// The parts of Halo 2's hud.json the weapon HUD reads, as halo2sbox's HudDefinitions: the unit's and each weapon's HUD, their shaders and bitmaps.
public sealed class Halo2HudData {
	public string MultiplayerUnitHud { get; set; }
	public Dictionary<string, string> WeaponHudFor { get; set; } = new();
	public Dictionary<string, Halo2HudDefinition> Huds { get; set; } = new();
	public Dictionary<string, Halo2HudShader> Shaders { get; set; } = new();
	public Dictionary<string, Halo2HudBitmap> Bitmaps { get; set; } = new();

	public Halo2HudDefinition Hud( string path ) => path is not null && Huds.TryGetValue( path, out var hud ) ? hud : null;
	public Halo2HudShader Shader( string path ) => path is not null && Shaders.TryGetValue( path, out var shader ) ? shader : null;
	public Halo2HudBitmap Bitmap( string path ) => path is not null && Bitmaps.TryGetValue( path, out var bitmap ) ? bitmap : null;

	// The weapon's HUD; the mount keys weapons by backslashed tag paths.
	public Halo2HudDefinition WeaponHud( string weapon ) {
		if ( string.IsNullOrEmpty( weapon ) ) return null;
		if ( WeaponHudFor.TryGetValue( weapon, out var nhdt ) || WeaponHudFor.TryGetValue( weapon.Replace( '/', '\\' ), out nhdt ) || WeaponHudFor.TryGetValue( weapon.Replace( '\\', '/' ), out nhdt ) ) return Hud( nhdt );
		return null;
	}

	static Halo2HudData _loaded;
	static int _failedState = -1;

	// Read once; a failed read waits for the mount's state to change.
	public static Halo2HudData Current {
		get {
			if ( _loaded is not null ) return _loaded;
			var state = HaloMountCheck.MountState;
			if ( state == _failedState ) return null;

			var json = HaloDataStore.ReadMount( "hud.json" );
			try {
				_loaded = string.IsNullOrEmpty( json ) ? null : Json.Deserialize<Halo2HudData>( json );
			}
			catch ( Exception e ) {
				Log.Warning( $"Couldn't read Halo 2's hud.json: {e.Message}" );
				_loaded = null;
			}
			if ( _loaded is null ) {
				_failedState = state;
				Log.Warning( $"No Halo 2 HUD data (mount://{HaloMountCheck.Ident}/hud.json): Halo 2 weapons draw a plain crosshair." );
			}
			return _loaded;
		}
	}
}

public sealed class Halo2HudDefinition {
	public List<Halo2HudBitmapWidget> BitmapWidgets { get; set; } = new();
}

// A bitmap widget: its inputs, the state flags that show it, its anchor, shader, bitmap and effect.
public sealed class Halo2HudBitmapWidget {
	public string Name { get; set; }
	public string Input1 { get; set; }
	public string Input2 { get; set; }
	public string Input3 { get; set; }
	public string Input4 { get; set; }
	public string[] YesUnitFlags { get; set; } = Array.Empty<string>();
	public string[] YesExtraFlags { get; set; } = Array.Empty<string>();
	public string[] YesWeaponFlags { get; set; } = Array.Empty<string>();
	public string[] YesGameEngineStateFlags { get; set; } = Array.Empty<string>();
	public string[] NoUnitFlags { get; set; } = Array.Empty<string>();
	public string[] NoExtraFlags { get; set; } = Array.Empty<string>();
	public string[] NoWeaponFlags { get; set; } = Array.Empty<string>();
	public string[] NoGameEngineStateFlags { get; set; } = Array.Empty<string>();
	public float AgeCutoff { get; set; }
	public string Anchor { get; set; }
	public string[] Flags { get; set; } = Array.Empty<string>();
	public string Shader { get; set; }
	public float[] FullscreenOffset { get; set; }
	public List<Halo2HudWidgetEffect> Effect { get; set; } = new();
	public string Bitmap { get; set; }
	public int FullscreenSequenceIndex { get; set; }
	public float[] FullscreenRegistrationPoint { get; set; }
	public string SpecialHudType { get; set; }

	public bool HasFlag( string flag ) => Array.IndexOf( Flags, flag ) >= 0;
	public Vector2 Offset => FullscreenOffset is { Length: 2 } o ? new Vector2( o[0], o[1] ) : Vector2.Zero;
	public Vector2 RegistrationPoint => FullscreenRegistrationPoint is { Length: 2 } r ? new Vector2( r[0], r[1] ) : Vector2.Zero;
	public string Input( int i ) => i switch { 0 => Input1, 1 => Input2, 2 => Input3, _ => Input4 };
	public bool IsScope => HasFlag( "scope mirror horizontally" ) || HasFlag( "scope mirror vertically" ) || HasFlag( "scope stretch" );
}

// Scale x and y, theta and offset x and y, each a function of a HUD input.
public sealed class Halo2HudWidgetEffect {
	public string[] Flags { get; set; } = Array.Empty<string>();
	public string HorizontalScaleInput { get; set; }
	public string VerticalScaleInput { get; set; }
	public string ThetaInput { get; set; }
	public string HorizontalOffsetInput { get; set; }
	public string VerticalOffsetInput { get; set; }
	public Halo2HudEffectFunctions Decoded { get; set; }

	public bool HasFlag( string flag ) => Array.IndexOf( Flags, flag ) >= 0;
}

public sealed class Halo2HudEffectFunctions {
	public Halo2HudFunction HorizontalScale { get; set; }
	public Halo2HudFunction VerticalScale { get; set; }
	public Halo2HudFunction Theta { get; set; }
	public Halo2HudFunction HorizontalOffset { get; set; }
	public Halo2HudFunction VerticalOffset { get; set; }
}

// A Halo function decoded by the mount: its type, output range or colours, and 65 samples of it over 0 to 1.
public sealed class Halo2HudFunction {
	public string Type { get; set; }
	public bool Range { get; set; }
	public float? Minimum { get; set; }
	public float? Maximum { get; set; }
	public List<float[]> Colors { get; set; }
	public float[] Curve { get; set; }
	public float[] RangeCurve { get; set; }

	// Halo passes 1 as the range input, so a ranged function reads its upper curve.
	public float Evaluate( float x ) {
		var curve = Range && RangeCurve is { Length: > 1 } upper ? upper : Curve;
		if ( curve is not { Length: > 1 } ) return x;
		x = Type == "periodic" ? x - MathF.Floor( x ) : Math.Clamp( x, 0, 1 );
		var at = x * (curve.Length - 1);
		var i = Math.Min( (int)at, curve.Length - 2 );
		return curve[i] + (curve[i + 1] - curve[i]) * (at - i);
	}

	public float Scalar( float x ) {
		var v = Evaluate( x );
		var min = Minimum ?? 0;
		var max = Maximum ?? 1;
		return min + (max - min) * v;
	}

	// The colours are ARGB bytes; alpha is unused.
	public Vector3 Color( float x ) {
		if ( Colors is not { Count: 2 } ) return Vector3.Zero;
		var v = Evaluate( x );
		var a = new Vector3( Colors[0][1], Colors[0][2], Colors[0][3] ) / 255f;
		var b = new Vector3( Colors[1][1], Colors[1][2], Colors[1][3] ) / 255f;
		return a + (b - a) * v;
	}
}

public sealed class Halo2HudShader {
	public string Template { get; set; }
	public List<Halo2HudShaderPass> Passes { get; set; } = new();
}

public sealed class Halo2HudShaderPass {
	// Pixel shader constants by register and components, e.g. "c2.xyz": [r, g, b] or "c1.w": 0.5.
	public Dictionary<string, JsonElement> Constants { get; set; } = new();
	public List<Halo2HudShaderAnimation> Animations { get; set; } = new();
}

// A constant driven by a HUD input, a named value or, with no input, time over the period.
public sealed class Halo2HudShaderAnimation {
	public string Target { get; set; }
	public string Input { get; set; }
	public float Period { get; set; }
	public Halo2HudFunction Function { get; set; }
}

public sealed class Halo2HudBitmap {
	public List<Halo2HudBitmapSequence> Sequences { get; set; } = new();
}

public sealed class Halo2HudBitmapSequence {
	public int? FirstBitmapIndex { get; set; }
	public int BitmapCount { get; set; }
}
