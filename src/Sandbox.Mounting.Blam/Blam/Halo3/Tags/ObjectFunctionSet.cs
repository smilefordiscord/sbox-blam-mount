using System;
using System.Collections.Generic;
using System.Linq;

namespace Blam.Halo3.Tags;

// An object's functions (obje +0xAC, 0x2C: flags +0x0 (1 invert), import +0x4, export +0x8, turn off with +0xC, min value +0x10, function data +0x14, scale by +0x28): what its attachments' scales read, from the object's inputs (a script's function variables, "one", "zero") and each other.
public sealed class ObjectFunctionSet
{
	public sealed record Function( int Flags, string Import, string Export, string TurnOffWith, float MinValue, Halo3Function Curve, string ScaleBy );

	public IReadOnlyList<Function> Functions { get; }

	public ObjectFunctionSet( TagEntry objectTag )
	{
		Functions = ObjectTag.IsObject( objectTag )
			? objectTag.Data.Block( 0xAC, 0x2C ).Select( f => new Function( f.I32( 0x0 ), f.StringId( 0x4 ) ?? "", f.StringId( 0x8 ) ?? "", f.StringId( 0xC ) ?? "", f.F32( 0x10 ), new Halo3Function( f.Data( 0x14 ).ToArray() ), f.StringId( 0x28 ) ?? "" ) ).ToList()
			: [];
	}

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

	static float Input( string name, Func<string, float?> input ) => input?.Invoke( name ) ?? name.ToLowerInvariant() switch
	{
		"one" => 1,
		_ => 0,
	};
}
