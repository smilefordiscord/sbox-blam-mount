using System;
using System.Collections.Generic;
using System.Linq;

namespace Blam.Halo3.Tags;

// An object's functions (Halo 3 obje +0xAC, 0x2C: flags +0x0 (1 invert), import +0x4, export +0x8, turn off with +0xC, min value +0x10, function data +0x14, scale by +0x28; Reach's by its layout): what its attachments' scales read, from the object's inputs (a script's function variables, "one", "zero") and each other.
public sealed class ObjectFunctionSet
{
	public sealed record Function( int Flags, string Import, string Export, string TurnOffWith, float MinValue, Halo3Function Curve, string ScaleBy );

	public IReadOnlyList<Function> Functions { get; }

	public ObjectFunctionSet( TagEntry objectTag )
	{
		if ( !ObjectTag.IsObject( objectTag ) )
		{
			Functions = [];
			return;
		}

		var l = objectTag.Cache.Layouts.ObjectDefinition;
		var e = l.Element( "functions" );
		Functions = objectTag.Data.Block( l.Offset( "functions" ), e.Size ).Select( f => new Function( f.I32( e.Offset( "flags" ) ), f.StringId( e.Offset( "import name" ) ) ?? "", f.StringId( e.Offset( "export name" ) ) ?? "",
			f.StringId( e.Offset( "turn off with" ) ) ?? "", f.F32( e.Offset( "minimum value" ) ), new Halo3Function( f.Data( e.Offset( "default function" ) ).ToArray() ), f.StringId( e.Offset( "scale by" ) ) ?? "" ) ).ToList();
	}

	internal ObjectFunctionSet( IReadOnlyList<Function> functions ) => Functions = functions;

	public bool Exports( string name ) => Functions.Any( f => string.Equals( f.Export, name, StringComparison.OrdinalIgnoreCase ) );

	// A value an attachment or another function reads: a function's export, else an input (variables, else 1 for "one" and 0 for anything unknown).
	public float Value( string name, Func<string, float?> input, int depth = 0 )
	{
		if ( string.IsNullOrEmpty( name ) )
			return 1;
		if ( depth > 8 )
			return 0;

		var function = Functions.FirstOrDefault( f => string.Equals( f.Export, name, StringComparison.OrdinalIgnoreCase ) );
		if ( function is null )
			return Input( name, input );

		var x = string.Equals( function.Import, name, StringComparison.OrdinalIgnoreCase ) ? Input( name, input ) : Value( function.Import, input, depth + 1 );
		var v = function.Curve.IsEmpty ? x : function.Curve.Evaluate( x );
		if ( (function.Flags & 1) != 0 )
			v = 1 - v;
		if ( !string.IsNullOrEmpty( function.ScaleBy ) )
			v *= Value( function.ScaleBy, input, depth + 1 );
		if ( !string.IsNullOrEmpty( function.TurnOffWith ) && Value( function.TurnOffWith, input, depth + 1 ) <= 0 )
			v = 0;
		return v;
	}

	// A value and whether it's active, as Halo 2's object_get_function_value decides it (docs/halo3/vehicles/audio.md section 2): an input clamped to 0..1 and active above 0, else the function exporting the name through its curve, scale, minimum value, flags and turn-off input.
	// Flags: bit 0 invert, bit 1 the mapping doesn't decide active, bit 2 always active.
	public (float Value, bool Active) Evaluate( string name, Func<string, float?> input, int depth = 0 )
	{
		if ( string.IsNullOrEmpty( name ) || string.Equals( name, "one", StringComparison.OrdinalIgnoreCase ) )
			return (1, true);
		if ( string.Equals( name, "zero", StringComparison.OrdinalIgnoreCase ) || depth > 8 )
			return (0, false);
		if ( input?.Invoke( name ) is { } engine )
		{
			engine = Math.Clamp( engine, 0, 1 );
			return (engine, engine > 0);
		}

		var function = Functions.FirstOrDefault( f => string.Equals( f.Export, name, StringComparison.OrdinalIgnoreCase ) );
		if ( function is null )
			return (0, false);

		var (x, active) = string.Equals( function.Import, name, StringComparison.OrdinalIgnoreCase ) ? (0, false) : Evaluate( function.Import, input, depth + 1 );
		var mappingDecides = (function.Flags & 2) == 0;
		var value = x;
		if ( active || mappingDecides )
		{
			value = function.Curve.IsEmpty ? x : function.Curve.Evaluate( x );
			if ( (function.Flags & 1) != 0 )
				value = 1 - value;
			if ( mappingDecides )
				active = value > 0;
		}
		if ( !string.IsNullOrEmpty( function.ScaleBy ) )
		{
			var (scale, scaleActive) = Evaluate( function.ScaleBy, input, depth + 1 );
			value *= scale;
			active &= scaleActive;
		}
		if ( active && function.MinValue > 0 )
			active = value > function.MinValue;
		if ( (function.Flags & 4) != 0 )
			active = true;
		if ( active && !string.IsNullOrEmpty( function.TurnOffWith ) )
			active = Evaluate( function.TurnOffWith, input, depth + 1 ).Active;
		return active ? (Math.Clamp( value, 0, 1 ), true) : (0, false);
	}

	static float Input( string name, Func<string, float?> input ) => input?.Invoke( name ) ?? name.ToLowerInvariant() switch
	{
		"one" => 1,
		_ => 0,
	};
}
