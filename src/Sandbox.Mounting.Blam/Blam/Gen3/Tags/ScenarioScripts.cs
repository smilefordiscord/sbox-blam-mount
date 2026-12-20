namespace Blam.Gen3.Tags;

// A scenario's compiled HaloScript (Assembly's Halo3MCC scnr.xml as documentation): +0x3D8 string data, +0x3EC scripts (0x34), +0x3F8 globals (0x28), +0x49C expressions (0x18).
public sealed class ScenarioScripts
{
	public enum ScriptType { Startup, Dormant, Continuous, Static, CommandScript, Stub }

	// ParameterTypes are the parameters' hs types (parameter block element +0x20), in Parameters' order.
	public sealed record Script( string Name, ScriptType Type, int ReturnType, uint Root, List<string> Parameters, List<int> ParameterTypes );

	public sealed record Global( string Name, int Type, uint Initial );

	// An expression: a call (its value the datum of its function name node, the arguments following that by Next) or a primitive (flags 1).
	public readonly record struct Node( int Opcode, int Type, int Flags, uint Next, string Text, uint Value )
	{
		public bool IsPrimitive => (Flags & 0x1) != 0;
		public bool IsVariable => (Flags & 0x4) != 0;
		public bool IsParameter => (Flags & 0x10) != 0;
	}

	public const uint None = uint.MaxValue;
	public const int FreeSlotFlags = 0xBABA;

	// Value types of primitives (hs types).
	public const int Boolean = 5, Real = 6, Short = 7, Long = 8;

	public IReadOnlyList<Script> Scripts { get; }
	public IReadOnlyList<Global> Globals { get; }
	public IReadOnlyList<Node> Nodes => _nodes;
	readonly Node[] _nodes;
	internal bool IsReachTypes { get; }

	// Internal so the headless tests can build scripts without a map.
	internal ScenarioScripts( IReadOnlyList<Script> scripts, IReadOnlyList<Global> globals, Node[] nodes, bool isReachTypes = false )
	{
		Scripts = scripts;
		Globals = globals;
		_nodes = nodes;
		IsReachTypes = isReachTypes;
	}

	public bool IsEmpty => Scripts.Count == 0;

	// The node a datum names (its low 16 bits), or null for none or a Reach 0xBABA free slot.
	public Node? Get( uint datum )
	{
		if ( datum == None )
			return null;
		var index = (int)(datum & 0xFFFF);
		if ( index >= _nodes.Length )
			return null;
		var node = _nodes[index];
		return node.Flags == FreeSlotFlags ? null : node;
	}

	// A call's arguments, after its function name node.
	public List<uint> Arguments( Node call )
	{
		var list = new List<uint>();
		if ( call.IsPrimitive || Get( call.Value ) is not { } name )
			return list;
		for ( var next = name.Next; next != None && list.Count < _nodes.Length; next = Get( next )?.Next ?? None )
			list.Add( next );
		return list;
	}

	// The function a call names, or null for a primitive.
	public string FunctionName( Node call ) => call.IsPrimitive ? null : Get( call.Value )?.Text;

	// The trigger volumes the scripts pass to a function anywhere, as indices: an argument's value holds its volume's index, else its name finds the first volume so named.
	public HashSet<int> TriggerVolumeArguments( string function, IReadOnlyList<string> volumeNames )
	{
		var found = new HashSet<int>();
		foreach ( var node in _nodes )
		{
			if ( FunctionName( node ) != function )
				continue;
			foreach ( var argument in Arguments( node ) )
			{
				if ( Get( argument ) is not { IsPrimitive: true, Text.Length: > 0 } volume )
					continue;
				var index = (int)(volume.Value & 0xFFFF);
				if ( index >= volumeNames.Count || volumeNames[index] != volume.Text )
					index = IndexOf( volumeNames, volume.Text );
				if ( index >= 0 )
					found.Add( index );
			}
		}
		return found;
	}

	static int IndexOf( IReadOnlyList<string> names, string name )
	{
		for ( var i = 0; i < names.Count; i++ )
		{
			if ( names[i] == name )
				return i;
		}
		return -1;
	}

	// The names of the objects the scripts start scenery animations on (they need an animatable renderer from the start).
	public HashSet<string> AnimatedObjects()
	{
		var names = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		foreach ( var node in _nodes )
		{
			if ( node.Flags == FreeSlotFlags )
				continue;
			if ( FunctionName( node ) is { } function && function.StartsWith( "scenery_animation_start", StringComparison.Ordinal ) && Arguments( node ) is [var first, ..] && Get( first ) is { Text.Length: > 0 } target )
				names.Add( target.Text );
		}
		return names;
	}

	// The weather palette names passed to weather_animate or weather_animate_force anywhere in the scenario's scripts.
	public HashSet<string> WeatherStates()
	{
		var names = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		foreach ( var node in _nodes )
		{
			if ( node.Flags == FreeSlotFlags )
				continue;
			if ( FunctionName( node ) is "weather_animate" or "weather_animate_force" && Arguments( node ) is [var first, ..] && Get( first ) is { IsPrimitive: true, Text.Length: > 0 } state )
				names.Add( state.Text );
		}
		return names;
	}

	// A hash of everything the scripts are made of, so a translation can be reused while it holds.
	public string Fingerprint()
	{
		using var hash = System.Security.Cryptography.IncrementalHash.CreateHash( System.Security.Cryptography.HashAlgorithmName.SHA256 );
		var text = new System.Text.StringBuilder();
		foreach ( var n in _nodes )
			text.Append( n.Opcode ).Append( ',' ).Append( n.Type ).Append( ',' ).Append( n.Flags ).Append( ',' ).Append( n.Next ).Append( ',' ).Append( n.Value ).Append( ',' ).Append( n.Text ).Append( '\0' );
		foreach ( var s in Scripts )
			text.Append( s.Name ).Append( ',' ).Append( (int)s.Type ).Append( ',' ).Append( s.ReturnType ).Append( ',' ).Append( s.Root ).Append( ',' ).AppendJoin( ';', s.Parameters ).Append( ',' ).AppendJoin( ';', s.ParameterTypes ).Append( '\0' );
		foreach ( var g in Globals )
			text.Append( g.Name ).Append( ',' ).Append( g.Type ).Append( ',' ).Append( g.Initial ).Append( '\0' );
		hash.AppendData( System.Text.Encoding.UTF8.GetBytes( text.ToString() ) );
		return Convert.ToHexString( hash.GetHashAndReset() );
	}

	public static ScenarioScripts Read( TagEntry scenario )
	{
		var d = scenario?.Data ?? default;
		if ( d.IsNull )
			return new ScenarioScripts( [], [], [] );

		var at = scenario.Cache.Game.Offsets.Scenario;
		var strings = d.Data( at.ScriptStrings ).ToArray();
		string Text( uint offset )
		{
			if ( offset >= strings.Length )
				return "";
			var end = Array.IndexOf( strings, (byte)0, (int)offset );
			return System.Text.Encoding.Latin1.GetString( strings, (int)offset, (end < 0 ? strings.Length : end) - (int)offset );
		}
		static string Name( TagView v ) => System.Text.Encoding.Latin1.GetString( v.Bytes( 0, 0x20 ) ).Split( '\0' )[0];

		var nodes = d.Block( at.ScriptExpressions, 0x18 ).Select( e =>
		{
			var flags = e.U16( 0x6 );
			if ( at.ScriptHasFreeSlots && flags == FreeSlotFlags )
				return new Node( 0, 0, FreeSlotFlags, None, "", None );
			return new Node( e.U16( 0x2 ), e.U16( 0x4 ), flags, e.U32( 0x8 ), Text( e.U32( 0xC ) ), e.U32( 0x10 ) );
		} ).ToArray();
		var scripts = at.ScriptNameIsStringId
			? d.Block( at.Scripts, at.ScriptSize ).Select( s => new Script( s.StringId( 0 ) ?? "", (ScriptType)s.U16( 0x4 ), s.U16( 0x6 ), s.U32( 0x8 ), s.Block( 0xC, 0x24 ).Select( Name ).ToList(), s.Block( 0xC, 0x24 ).Select( p => (int)p.U16( 0x20 ) ).ToList() ) ).ToList()
			: d.Block( at.Scripts, at.ScriptSize ).Select( s => new Script( Name( s ), (ScriptType)s.U16( 0x20 ), s.U16( 0x22 ), s.U32( 0x24 ), s.Block( 0x28, 0x24 ).Select( Name ).ToList(), s.Block( 0x28, 0x24 ).Select( p => (int)p.U16( 0x20 ) ).ToList() ) ).ToList();
		var globals = d.Block( at.ScriptGlobals, 0x28 )
			.Select( g => new Global( Name( g ), g.U16( 0x20 ), g.U32( 0x24 ) ) ).ToList();
		return new ScenarioScripts( scripts, globals, nodes, at.ScriptNameIsStringId );
	}
}
