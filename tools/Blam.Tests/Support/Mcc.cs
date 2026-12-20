using System.Text.RegularExpressions;

namespace Blam.Tests.Support;

// The installed MCC (Steam app 976730), found as the mount finds it: through Steam's library folders.
public static class Mcc
{
	public const string AppId = "976730";

	// Set BLAM_MCC_DIR to point the tests at an install Steam doesn't know about.
	public const string DirectoryVariable = "BLAM_MCC_DIR";

	static readonly Lazy<string> Found = new( Find );

	// The MCC folder, or null when it isn't installed.
	public static string Directory => Found.Value;

	// A game's folder (halo1, halo2, halo3, halo3odst) when that game is installed, otherwise null.
	public static string Game( string game )
	{
		if ( Directory is null )
			return null;
		var maps = MapsDirectory( game );
		return maps is not null && System.IO.Directory.Exists( maps ) && System.IO.Directory.EnumerateFiles( maps, "*.map" ).Any() ? Path.Combine( Directory, game ) : null;
	}

	public static string MapsDirectory( string game ) => Directory is null ? null : game switch
	{
		"halo1" => Path.Combine( Directory, "halo1", "maps" ),
		"halo2" => Path.Combine( Directory, "halo2", "h2_maps_win64_dx11" ),
		"halo3" => Path.Combine( Directory, "halo3", "maps" ),
		"halo3odst" => Path.Combine( Directory, "halo3odst", "maps" ),
		"haloreach" => Path.Combine( Directory, "haloreach", "maps" ),
		_ => throw new ArgumentException( game ),
	};

	static string Find()
	{
		var overridden = Environment.GetEnvironmentVariable( DirectoryVariable );
		if ( !string.IsNullOrEmpty( overridden ) )
			return System.IO.Directory.Exists( overridden ) ? overridden : null;

		foreach ( var steam in SteamDirectories() )
		{
			var libraries = Path.Combine( steam, "steamapps", "libraryfolders.vdf" );
			if ( !File.Exists( libraries ) )
				continue;
			foreach ( var library in LibrariesWithApp( File.ReadAllText( libraries ) ).Append( steam ) )
			{
				var manifest = Path.Combine( library, "steamapps", $"appmanifest_{AppId}.acf" );
				if ( !File.Exists( manifest ) )
					continue;
				var installDir = Regex.Match( File.ReadAllText( manifest ), "\"installdir\"\\s+\"([^\"]+)\"" );
				var folder = Path.Combine( library, "steamapps", "common", installDir.Success ? installDir.Groups[1].Value : "Halo The Master Chief Collection" );
				if ( System.IO.Directory.Exists( folder ) )
					return folder;
			}
		}
		return null;
	}

	// Library folders from libraryfolders.vdf, the ones listing the app first.
	public static IEnumerable<string> LibrariesWithApp( string vdf )
	{
		var libraries = new List<(string Path, bool HasApp)>();
		foreach ( Match library in Regex.Matches( vdf, "\"path\"\\s+\"([^\"]+)\"(.*?)(?=\"path\"|\\z)", RegexOptions.Singleline ) )
		{
			var path = library.Groups[1].Value.Replace( "\\\\", "\\" );
			var hasApp = Regex.IsMatch( library.Groups[2].Value, $"\"{AppId}\"\\s+\"" );
			libraries.Add( (path, hasApp) );
		}
		return libraries.OrderByDescending( l => l.HasApp ).Select( l => l.Path );
	}

	static IEnumerable<string> SteamDirectories()
	{
		if ( OperatingSystem.IsWindows() )
		{
			foreach ( var key in new[] { @"HKEY_CURRENT_USER\Software\Valve\Steam", @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam" } )
			{
				var value = Microsoft.Win32.Registry.GetValue( key, key.StartsWith( "HKEY_CURRENT_USER" ) ? "SteamPath" : "InstallPath", null ) as string;
				if ( !string.IsNullOrEmpty( value ) )
					yield return value.Replace( '/', '\\' );
			}
			yield return @"C:\Program Files (x86)\Steam";
		}
		else
		{
			var home = Environment.GetFolderPath( Environment.SpecialFolder.UserProfile );
			yield return Path.Combine( home, ".steam", "steam" );
			yield return Path.Combine( home, ".local", "share", "Steam" );
		}
	}
}
