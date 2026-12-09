using System.Reflection;
using System.Runtime.InteropServices;
using Sandbox.Mounting.Blam;

// Reads the installed s&box's assemblies as metadata and checks every hook in EngineHooks.All against them, so an engine update that renames or removes one fails the build instead of a feature at run time.
// Arguments: the s&box managed folder, then the file to touch when every hook is there (the build's incremental stamp).
if ( args.Length < 2 )
{
	Console.Error.WriteLine( "usage: EngineHookCheck <s&box managed folder> <stamp file>" );
	return 2;
}

var managed = Path.GetFullPath( args[0] );
var stamp = args[1];
if ( !Directory.Exists( managed ) )
{
	Console.Error.WriteLine( $"error EHC0002: s&box's managed folder {managed} doesn't exist" );
	return 1;
}

// The engine's assemblies first, then the runtime's for the framework types they use.
var paths = Directory.EnumerateFiles( managed, "*.dll" )
	.Concat( Directory.EnumerateFiles( RuntimeEnvironment.GetRuntimeDirectory(), "*.dll" ) )
	.GroupBy( p => Path.GetFileNameWithoutExtension( p ), StringComparer.OrdinalIgnoreCase )
	.Select( g => g.First() );
using var context = new MetadataLoadContext( new PathAssemblyResolver( paths ), "System.Private.CoreLib" );

var missing = new List<string>();
foreach ( var hook in EngineHooks.All )
{
	try
	{
		var type = context.LoadFromAssemblyName( hook.Assembly ).GetType( hook.Type );
		if ( type is null )
			missing.Add( $"{hook}: type {hook.Type} isn't in {hook.Assembly}" );
		else if ( hook.Find( type ) is null )
			missing.Add( $"{hook}: no such {hook.Kind.ToString().ToLowerInvariant()} on {hook.Type}{(hook.Returns is null ? "" : $" of type {hook.Returns}")}" );
	}
	catch ( Exception e ) when ( e is FileNotFoundException or FileLoadException or BadImageFormatException or TypeLoadException )
	{
		missing.Add( $"{hook}: {e.Message}" );
	}
}

if ( missing.Count > 0 )
{
	foreach ( var line in missing )
		Console.WriteLine( $"error EHC0001: s&box engine hook missing, {line}. Update the hook in src/Sandbox.Mounting.Blam/EngineHooks.cs and its use in EngineInternals.cs." );
	return 1;
}

Console.WriteLine( $"EngineHookCheck: all {EngineHooks.All.Length} engine hooks found in {managed}" );
Directory.CreateDirectory( Path.GetDirectoryName( Path.GetFullPath( stamp ) ) );
File.WriteAllText( stamp, string.Join( "\n", EngineHooks.All.Select( h => h.ToString() ) ) );
return 0;
