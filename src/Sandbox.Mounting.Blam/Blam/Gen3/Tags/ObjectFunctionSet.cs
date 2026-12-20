using System;
using System.Collections.Generic;
using System.Linq;

namespace Blam.Gen3.Tags;

// An object's functions (Halo 3 obje +0xAC, 0x2C: flags +0x0 (1 invert), import +0x4, export +0x8, turn off with +0xC, min value +0x10, function data +0x14, scale by +0x28; Reach's by its layout): what its attachments' scales read, from the object's inputs (a script's function variables, "one", "zero") and each other.
public sealed class ObjectFunctionSet
{
	public sealed record Function( int Flags, string Import, string Export, string TurnOffWith, float MinValue, Gen3Function Curve, string ScaleBy )
	{
		// Reach's easing of the output over time, rising then falling (empty: none, and always on Halo 3 and ODST); internal so Halo 3's tag snapshots stay as they were.
		internal IReadOnlyList<FunctionInterpolation> Interpolation { get; init; } = [];

		// Reach's "ranged interpolation name" (+0x10), the value used as the curve's range input (0 when empty, as on Halo 3 and ODST).
		internal string RangedName { get; init; } = "";
	}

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
		var interpolation = e.Has( "interpolation" ) ? e.Offset( "interpolation" ) : -1;
		var ranged = e.Has( "ranged interpolation name" ) ? e.Offset( "ranged interpolation name" ) : -1;
		Functions = objectTag.Data.Block( l.Offset( "functions" ), e.Size ).Select( f => new Function( f.I32( e.Offset( "flags" ) ), f.StringId( e.Offset( "import name" ) ) ?? "", f.StringId( e.Offset( "export name" ) ) ?? "",
			f.StringId( e.Offset( "turn off with" ) ) ?? "", f.F32( e.Offset( "minimum value" ) ), new Gen3Function( f.Data( e.Offset( "default function" ) ).ToArray() ), f.StringId( e.Offset( "scale by" ) ) ?? "" )
		{
			Interpolation = interpolation >= 0 ? FunctionInterpolation.Read( f, interpolation ) : [],
			RangedName = ranged >= 0 ? f.StringId( ranged ) ?? "" : "",
		} ).ToList();
	}

	internal ObjectFunctionSet( IReadOnlyList<Function> functions ) => Functions = functions;

	public bool Exports( string name ) => Functions.Any( f => string.Equals( f.Export, name, StringComparison.OrdinalIgnoreCase ) );

	// A value an attachment or another function reads: a function's export, else an input (variables, else 1 for "one" and 0 for anything unknown).
	public float Value( string name, Func<string, float?> input, int depth = 0 ) => Value( name, input, null, depth );

	// As Value, Reach's interpolated functions easing toward it in the object's interpolation state (none without one).
	internal float Value( string name, Func<string, float?> input, ObjectFunctionInterpolation interpolation, int depth = 0 )
	{
		if ( string.IsNullOrEmpty( name ) )
			return 1;
		if ( depth > 8 )
			return 0;

		var index = IndexOf( name );
		if ( index < 0 )
			return Input( name, input );

		var function = Functions[index];
		var x = string.Equals( function.Import, name, StringComparison.OrdinalIgnoreCase ) ? Input( name, input ) : Value( function.Import, input, interpolation, depth + 1 );
		var v = function.Curve.IsEmpty ? x : function.Curve.Evaluate( x, RangeInput( function, input, interpolation, depth ) );
		if ( (function.Flags & 1) != 0 )
			v = 1 - v;
		if ( !string.IsNullOrEmpty( function.ScaleBy ) )
			v *= Value( function.ScaleBy, input, interpolation, depth + 1 );
		if ( !string.IsNullOrEmpty( function.TurnOffWith ) && Value( function.TurnOffWith, input, interpolation, depth + 1 ) <= 0 )
			v = 0;
		return interpolation is not null && function.Interpolation.Count > 0 ? interpolation.Step( index, function.Interpolation, v ) : v;
	}

	// A value and whether it's active, as Halo 2's object_get_function_value decides it (docs/halo3/vehicles/audio.md section 2): an input clamped to 0..1 and active above 0, else the function exporting the name through its curve, scale, minimum value, flags and turn-off input.
	// Flags: bit 0 invert, bit 1 the mapping doesn't decide active, bit 2 always active.
	public (float Value, bool Active) Evaluate( string name, Func<string, float?> input, int depth = 0 ) => Evaluate( name, input, null, depth );

	// As Evaluate, Reach's interpolated functions easing toward it in the object's interpolation state: active while the eased value is above 0.
	internal (float Value, bool Active) Evaluate( string name, Func<string, float?> input, ObjectFunctionInterpolation interpolation, int depth = 0 )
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

		var index = IndexOf( name );
		if ( index < 0 )
			return (0, false);

		var function = Functions[index];
		var (x, active) = string.Equals( function.Import, name, StringComparison.OrdinalIgnoreCase ) ? (0, false) : Evaluate( function.Import, input, interpolation, depth + 1 );
		var mappingDecides = (function.Flags & 2) == 0;
		var value = x;
		if ( active || mappingDecides )
		{
			value = function.Curve.IsEmpty ? x : function.Curve.Evaluate( x, string.IsNullOrEmpty( function.RangedName ) || !function.Curve.IsRange ? 0 : Evaluate( function.RangedName, input, interpolation, depth + 1 ).Value );
			if ( (function.Flags & 1) != 0 )
				value = 1 - value;
			if ( mappingDecides )
				active = value > 0;
		}
		if ( !string.IsNullOrEmpty( function.ScaleBy ) )
		{
			var (scale, scaleActive) = Evaluate( function.ScaleBy, input, interpolation, depth + 1 );
			value *= scale;
			active &= scaleActive;
		}
		if ( active && function.MinValue > 0 )
			active = value > function.MinValue;
		if ( (function.Flags & 4) != 0 )
			active = true;
		if ( active && !string.IsNullOrEmpty( function.TurnOffWith ) )
			active = Evaluate( function.TurnOffWith, input, interpolation, depth + 1 ).Active;
		var result = active ? Math.Clamp( value, 0, 1 ) : 0;
		if ( interpolation is null || function.Interpolation.Count == 0 )
			return (result, active);

		var eased = Math.Clamp( interpolation.Step( index, function.Interpolation, result ), 0, 1 );
		return (eased, eased > 0 || (function.Flags & 4) != 0);
	}

	// The range input of a function's curve: its ranged name's value clamped to 0..1, 0 without one.
	float RangeInput( Function function, Func<string, float?> input, ObjectFunctionInterpolation interpolation, int depth ) =>
		string.IsNullOrEmpty( function.RangedName ) || !function.Curve.IsRange ? 0 : Math.Clamp( Value( function.RangedName, input, interpolation, depth + 1 ), 0, 1 );

	int IndexOf( string export )
	{
		for ( var i = 0; i < Functions.Count; i++ )
		{
			if ( string.Equals( Functions[i].Export, export, StringComparison.OrdinalIgnoreCase ) )
				return i;
		}
		return -1;
	}

	static float Input( string name, Func<string, float?> input ) => input?.Invoke( name ) ?? name.ToLowerInvariant() switch
	{
		"one" => 1,
		_ => 0,
	};
}

// Reach's object function interpolation (0x18): mode 0x0 (0 constant velocity, 1 linear acceleration, 2 damped spring, 3 fractional), linear travel time 0x4, acceleration 0x8, spring k 0xC, spring c 0x10, fraction 0x14.
internal sealed record FunctionInterpolation( int Mode, float LinearTravelTime, float Acceleration, float SpringK, float SpringC, float Fraction )
{
	public static IReadOnlyList<FunctionInterpolation> Read( TagView function, int block ) =>
		function.Block( block, 0x18 ).Select( p => new FunctionInterpolation( p.I32( 0 ), p.F32( 4 ), p.F32( 8 ), p.F32( 0xC ), p.F32( 0x10 ), p.F32( 0x14 ) ) ).ToList();

	// One step toward the target over dt seconds from value and velocity (units per second).
	public (float Value, float Velocity) Advance( float value, float velocity, float target, float dt )
	{
		var gap = target - value;
		if ( gap == 0 || dt <= 0 )
			return (value, gap == 0 ? 0 : velocity);

		switch ( Mode )
		{
			// Travel time is the seconds a change of 1 takes.
			case 0 when LinearTravelTime > 0:
				return (Toward( value, target, dt / LinearTravelTime ), 0);

			// Speeds up by the acceleration toward the target, up to a change of 1 per travel time when there is one.
			case 1 when Acceleration > 0:
			{
				var direction = MathF.Sign( gap );
				var speed = MathF.Sign( velocity ) == direction ? MathF.Abs( velocity ) : 0;
				speed += Acceleration * dt;
				if ( LinearTravelTime > 0 )
					speed = MathF.Min( speed, 1 / LinearTravelTime );
				var next = Toward( value, target, speed * dt );
				return (next, next == target ? 0 : direction * speed);
			}
			case 1 when LinearTravelTime > 0:
				return (Toward( value, target, dt / LinearTravelTime ), 0);

			// A spring of stiffness k and damping c, stepped at Halo's 30 ticks a second.
			case 2 when SpringK > 0:
			{
				var steps = Math.Max( 1, (int)MathF.Ceiling( dt * 30 ) );
				var h = dt / steps;
				for ( var i = 0; i < steps; i++ )
				{
					velocity += (SpringK * (target - value) - SpringC * velocity) * h;
					value += velocity * h;
				}
				return (value, velocity);
			}

			// Covers the fraction of what is left each 30th of a second.
			case 3 when Fraction is > 0 and < 1:
			{
				var next = target - gap * MathF.Pow( 1 - Fraction, dt * 30 );
				return (MathF.Abs( target - next ) < 1e-5f ? target : next, 0);
			}
		}
		return (target, 0);
	}

	static float Toward( float value, float target, float step ) =>
		target > value ? MathF.Min( value + step, target ) : MathF.Max( value - step, target );
}

// One object's Reach interpolated function outputs: each eases toward its function's value, by the first interpolation element while rising and the second (when there is one) while falling.
// The modes follow their field names and the tag data (with two elements the first rises and the second falls: night vision fades in over 1 s and drops at once); haloreach.dll's update routine is not located yet.
internal sealed class ObjectFunctionInterpolation
{
	sealed class Entry
	{
		public double Time, PreviousTime;
		public float Value, Velocity, PreviousValue, PreviousVelocity;
	}

	readonly Dictionary<int, Entry> _entries = new();

	// The object's game time in seconds, set by its owner before evaluating; evaluating again at the same time repeats the same step.
	public double Time { get; set; }

	public float Step( int function, IReadOnlyList<FunctionInterpolation> interpolation, float target )
	{
		if ( !_entries.TryGetValue( function, out var e ) || Time < e.PreviousTime )
		{
			_entries[function] = new Entry { Time = Time, PreviousTime = Time, Value = target, PreviousValue = target };
			return target;
		}

		if ( Time > e.Time )
			(e.PreviousTime, e.PreviousValue, e.PreviousVelocity) = (e.Time, e.Value, e.Velocity);

		var rising = target >= e.PreviousValue;
		var step = rising || interpolation.Count < 2 ? interpolation[0] : interpolation[1];
		(e.Value, e.Velocity) = step.Advance( e.PreviousValue, e.PreviousVelocity, target, (float)Math.Min( Time - e.PreviousTime, 1 ) );
		e.Time = Time;
		return e.Value;
	}
}
