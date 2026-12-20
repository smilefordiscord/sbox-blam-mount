using Blam.Halo3.Tags;
using Node = Blam.Halo3.Tags.ScenarioScripts.Node;

namespace Blam.Tests.Support;

// Builds compiled HaloScript as a scenario stores it (expression nodes chained by Next, a call's value pointing at its function name node), without a map.
public sealed class ScriptBuilder
{
	const int PrimitiveFlag = 0x1, VariableFlag = 0x4;
	const uint Salt = 0xE7410000;

	readonly List<Node> _nodes = [];
	readonly List<ScenarioScripts.Script> _scripts = [];
	readonly List<ScenarioScripts.Global> _globals = [];

	uint Add( Node node )
	{
		_nodes.Add( node );
		return Salt | (uint)(_nodes.Count - 1);
	}

	void Link( uint datum, uint next )
	{
		var index = (int)(datum & 0xFFFF);
		_nodes[index] = _nodes[index] with { Next = next };
	}

	public uint Call( string function, int type, params uint[] arguments )
	{
		var name = Add( new Node( 0, 0, PrimitiveFlag, ScenarioScripts.None, function, 0 ) );
		var previous = name;
		foreach ( var argument in arguments )
		{
			Link( previous, argument );
			previous = argument;
		}
		Link( previous, ScenarioScripts.None );
		return Add( new Node( 0, type, 0, ScenarioScripts.None, null, name ) );
	}

	public uint Begin( params uint[] statements ) => Call( "begin", Hs.Void, statements );

	public uint Do( string function, params uint[] arguments ) => Call( function, Hs.Void, arguments );

	public uint Int( int value ) => Add( new Node( 0, Hs.Long, PrimitiveFlag, ScenarioScripts.None, null, (uint)value ) );

	public uint Short( short value ) => Add( new Node( 0, Hs.Short, PrimitiveFlag, ScenarioScripts.None, null, (ushort)value ) );

	public uint Real( float value ) => Add( new Node( 0, Hs.Real, PrimitiveFlag, ScenarioScripts.None, null, BitConverter.SingleToUInt32Bits( value ) ) );

	public uint Bool( bool value ) => Add( new Node( 0, Hs.Boolean, PrimitiveFlag, ScenarioScripts.None, null, value ? 1u : 0 ) );

	public uint Str( string value ) => Add( new Node( 0, Hs.String, PrimitiveFlag, ScenarioScripts.None, value, 0 ) );

	// A scenario-named thing (object, trigger volume, ai...) of the given type, or a script's name.
	public uint Named( int type, string name ) => Add( new Node( 0, type, PrimitiveFlag, ScenarioScripts.None, name, 0 ) );

	// A scenario-named thing whose value holds its index, as Halo 3's compiler stores trigger volumes (0xFFFF0000 | index).
	public uint NamedAt( int type, string name, int index ) => Add( new Node( 0, type, PrimitiveFlag, ScenarioScripts.None, name, 0xFFFF0000u | (uint)index ) );

	// A scenario global by index, or an engine global (index with the high bit set).
	public uint Variable( int type, string name, int index ) => Add( new Node( 0, type, PrimitiveFlag | VariableFlag, ScenarioScripts.None, name, (uint)index ) );

	public uint Global( string name, int type, uint initial = ScenarioScripts.None )
	{
		_globals.Add( new ScenarioScripts.Global( name, type, initial ) );
		return (uint)(_globals.Count - 1);
	}

	public uint GlobalRef( string name ) => Variable( _globals[_globals.FindIndex( g => g.Name == name )].Type, name, _globals.FindIndex( g => g.Name == name ) );

	public void Script( string name, ScenarioScripts.ScriptType kind, uint root, int returnType = Hs.Void, params (string Name, int Type)[] parameters ) =>
		_scripts.Add( new ScenarioScripts.Script( name, kind, returnType, root, parameters.Select( p => p.Name ).ToList(), parameters.Select( p => p.Type ).ToList() ) );

	public ScenarioScripts Build() => new( _scripts, _globals, _nodes.ToArray() );
}

// HaloScript value types, MCC Halo 3 numbering (as Translator reads them).
public static class Hs
{
	public const int Void = 4, Boolean = 5, Real = 6, Short = 7, Long = 8, String = 10, TriggerVolume = 13, Ai = 19, ObjectList = 31, Difficulty = 50, Object = 65, Scenery = 70;
}
