using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using Blam.Halo3.Tags;
using Blam.HaloScript;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Sandbox.Mounting.Blam.Halo3;

// Turns a level's HaloScript into a loaded LevelScript class: translated to C# (Translator), compiled in process with the Roslyn s&box ships, and loaded into a collectible context that shares the mount's runtime types.
// Compiled translations are kept per user, keyed by the scripts' fingerprint, the translator version and the runtime's public surface, so a map compiles once.
// Uses nothing from the engine, so it runs the same in an offline harness.
public static class LevelScriptCompiler
{
	public sealed record Result( Type Type, AssemblyLoadContext Context, string Key, string Source, bool Cached, double TranslateMs, double CompileMs, double LoadMs, TranslationStats Stats );

	// %LOCALAPPDATA%/sbox-blam-mount/haloscript: the mount's own folder is read-only on staging.
	public static string DefaultCacheDirectory
	{
		get
		{
			var root = Environment.GetFolderPath( Environment.SpecialFolder.LocalApplicationData );
			return System.IO.Path.Combine( string.IsNullOrEmpty( root ) ? System.IO.Path.GetTempPath() : root, "sbox-blam-mount", "haloscript" );
		}
	}

	static readonly object ReferencesLock = new();
	static List<MetadataReference> _references;
	static string _runtimeHash;

	// The runtime types translations are built on.
	static Assembly Runtime => typeof( LevelScript ).Assembly;

	// What a cached translation is filed under.
	public static string Key( string map, string fingerprint ) => $"{map}.{fingerprint[..16]}.v{Translator.Version}.{RuntimeHash}";

	// The map's LevelScript class, from the cache when it has it (cacheDirectory null: no cache); throws with the compiler's errors when it doesn't compile.
	public static Result For( ScenarioScripts scripts, string map, string cacheDirectory )
	{
		var fingerprint = scripts.Fingerprint();
		var key = Key( map, fingerprint );
		var dll = cacheDirectory is null ? null : System.IO.Path.Combine( cacheDirectory, key + ".dll" );

		var clock = System.Diagnostics.Stopwatch.StartNew();
		if ( dll is not null && File.Exists( dll ) )
		{
			try
			{
				var cached = Load( File.ReadAllBytes( dll ), out var cachedContext );
				return new Result( LevelScriptType( cached ), cachedContext, key, null, true, 0, 0, clock.Elapsed.TotalMilliseconds, null );
			}
			catch ( Exception )
			{
				// A cached file that doesn't load is made again.
			}
		}

		clock.Restart();
		var translator = new Translator( scripts, map, fingerprint );
		var source = translator.Translate();
		var translateMs = clock.Elapsed.TotalMilliseconds;

		clock.Restart();
		var image = Compile( source, "HaloScript." + key );
		var compileMs = clock.Elapsed.TotalMilliseconds;

		if ( dll is not null )
			Store( cacheDirectory, map, key, image, source );

		clock.Restart();
		var assembly = Load( image, out var context );
		return new Result( LevelScriptType( assembly ), context, key, source, false, translateMs, compileMs, clock.Elapsed.TotalMilliseconds, translator.Stats );
	}

	static Type LevelScriptType( Assembly assembly ) => assembly.GetExportedTypes().FirstOrDefault( t => t.IsSubclassOf( typeof( LevelScript ) ) && !t.IsAbstract )
		?? throw new InvalidOperationException( $"{assembly.GetName().Name} has no LevelScript" );

	// Compiles generated C# against the runtime types only; throws with the errors when it doesn't compile.
	public static byte[] Compile( string source, string assemblyName )
	{
		var tree = CSharpSyntaxTree.ParseText( source, new CSharpParseOptions( LanguageVersion.CSharp14 ), path: assemblyName + ".cs", encoding: Encoding.UTF8 );
		var options = new CSharpCompilationOptions( OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release, nullableContextOptions: NullableContextOptions.Disable, deterministic: true );
		var compilation = CSharpCompilation.Create( assemblyName, [tree], References(), options );

		using var stream = new MemoryStream();
		var emitted = compilation.Emit( stream );
		if ( !emitted.Success )
		{
			var errors = emitted.Diagnostics.Where( d => d.Severity == DiagnosticSeverity.Error ).Take( 10 ).Select( d => d.ToString() );
			throw new InvalidOperationException( $"{assemblyName} doesn't compile:\n{string.Join( "\n", errors )}" );
		}
		return stream.ToArray();
	}

	// Loads a compiled translation into its own collectible context, whose references to the mount resolve to the copy of the mount running this.
	public static Assembly Load( byte[] image, out AssemblyLoadContext context )
	{
		var scriptContext = new ScriptContext( Runtime );
		context = scriptContext;
		using var stream = new MemoryStream( image );
		return scriptContext.LoadFromStream( stream );
	}

	sealed class ScriptContext( Assembly runtime ) : AssemblyLoadContext( "HaloScript", isCollectible: true )
	{
		readonly string _runtimeName = runtime.GetName().Name;

		protected override Assembly Load( AssemblyName name ) => string.Equals( name.Name, _runtimeName, StringComparison.OrdinalIgnoreCase ) ? runtime : null;
	}

	// The core library and the mount, read from the loaded images: the mount is loaded from bytes, so it has no file to reference.
	static List<MetadataReference> References()
	{
		lock ( ReferencesLock )
		{
			if ( _references is not null )
				return _references;
			var assemblies = new[] { typeof( object ).Assembly, Assembly.Load( new AssemblyName( "System.Runtime" ) ), Runtime };
			_references = assemblies.Distinct().Select( Reference ).ToList();
			return _references;
		}
	}

	static unsafe MetadataReference Reference( Assembly assembly )
	{
		if ( !System.Reflection.Metadata.AssemblyExtensions.TryGetRawMetadata( assembly, out var blob, out var length ) )
			throw new InvalidOperationException( $"can't read the metadata of {assembly.GetName().Name}" );
		// The image lives as long as the assembly, which isn't collectible.
		return Microsoft.CodeAnalysis.AssemblyMetadata.Create( ModuleMetadata.CreateFromMetadata( (IntPtr)blob, length ) ).GetReference( display: assembly.GetName().Name );
	}

	// A hash of the runtime's public surface: a translation compiled against another one may not bind.
	static string RuntimeHash
	{
		get
		{
			if ( _runtimeHash is not null )
				return _runtimeHash;
			Type[] types = [typeof( LevelScript ), typeof( IHaloScriptHost ), typeof( HsObject ), typeof( HsObjectList ), typeof( HsName ), typeof( Result<> ), typeof( GameDifficulty ), typeof( ThreadKind ), typeof( HsFunctionAttribute ), typeof( MapAttribute )];
			var text = new StringBuilder();
			foreach ( var type in types )
			{
				text.Append( type.FullName ).Append( '\n' );
				var members = type.GetMembers( BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly )
					.Where( m => m switch
					{
						MethodBase b => b.IsPublic || b.IsFamily || b.IsFamilyOrAssembly,
						FieldInfo f => f.IsPublic || f.IsFamily || f.IsFamilyOrAssembly,
						PropertyInfo p => p.GetMethod is { } g && (g.IsPublic || g.IsFamily || g.IsFamilyOrAssembly),
						_ => false,
					} )
					.Select( m => m.ToString() ).Order( StringComparer.Ordinal );
				foreach ( var member in members )
					text.Append( member ).Append( '\n' );
			}
			return _runtimeHash = Convert.ToHexString( SHA256.HashData( Encoding.UTF8.GetBytes( text.ToString() ) ) )[..8];
		}
	}

	// Writes the compiled translation and its source, replacing the map's older ones.
	static void Store( string directory, string map, string key, byte[] image, string source )
	{
		try
		{
			System.IO.Directory.CreateDirectory( directory );
			foreach ( var old in System.IO.Directory.EnumerateFiles( directory, map + ".*" ) )
			{
				var name = System.IO.Path.GetFileName( old );
				if ( !name.StartsWith( key + ".", StringComparison.Ordinal ) )
					File.Delete( old );
			}
			Write( System.IO.Path.Combine( directory, key + ".cs" ), Encoding.UTF8.GetBytes( source ) );
			Write( System.IO.Path.Combine( directory, key + ".dll" ), image );
		}
		catch ( Exception )
		{
			// Another session may hold the files; the translation is only not cached.
		}
	}

	static void Write( string path, byte[] bytes )
	{
		var temporary = path + "." + Guid.NewGuid().ToString( "N" ) + ".tmp";
		File.WriteAllBytes( temporary, bytes );
		File.Move( temporary, path, true );
	}
}
