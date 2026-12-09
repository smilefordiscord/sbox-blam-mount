using System;
using System.Collections.Generic;
using System.Linq;

namespace Blam;

// Node names made unique in case a model repeats one (bones are linked by name): how the mount names the bones of every game's models.
public static class UniqueBoneNames
{
	public static string[] Of( IEnumerable<string> nodeNames )
	{
		var used = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		var names = nodeNames.ToArray();
		for ( var i = 0; i < names.Length; i++ )
		{
			var name = string.IsNullOrWhiteSpace( names[i] ) ? $"node {i}" : names[i];
			names[i] = used.Add( name ) ? name : $"{name} {i}";
			used.Add( names[i] );
		}

		return names;
	}
}
