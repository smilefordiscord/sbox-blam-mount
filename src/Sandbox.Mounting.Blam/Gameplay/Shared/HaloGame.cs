namespace HaloShared;

// What the code both games share needs to know about the game it runs for: HaloCeGame or Halo2Game.
public interface IHaloGame {
	// The game's mount, as in mount://<ident>/.
	static abstract string Ident { get; }

	// Whether the game's local objects are also NotNetworked, so a host handoff leaves them behind; Halo 2's aren't yet.
	static abstract bool LocalObjectsStayBehind { get; }

	// Halo 2 counts camera shakes down at the end of each tick and eases their fades between ticks; CE counts them down as frames draw.
	static abstract bool CameraShakeEasesBetweenTicks { get; }

	// A damage effect's fade function by name, at 0 to 1: CE's function types, Halo 2's transition functions.
	static abstract float FadeFunction( string function, float value );
}

// A game's mount; every level, model, sound and gameplay value comes from it.
public abstract class GameMount<TGame> where TGame : IHaloGame {
	protected GameMount() { }

	public static string Ident => TGame.Ident;

	public static BaseGameMount Mount => Sandbox.Mounting.Directory.Get( Ident );

	// Changes when the mount appears, mounts or unmounts, so data stores know to retry a failed read.
	public static int MountState => Mount is { } m ? m.IsMounted ? 2 : 1 : 0;
}

// Which family of Halo games a mount ident belongs to, for code that serves several.
public static class HaloGames {
	// Halo 3, ODST or Reach: the MCC Gen3 games, which share one runtime.
	public static bool IsGen3( string ident ) => Blam.Gen3.Gen3Game.IsGen3( ident );

	// Strips a Gen3 game's <ident>_ physics surface prefix (halo3_, halo3odst_, haloreach_), or returns null.
	public static string StripGen3SurfacePrefix( string surfaceName ) {
		if ( string.IsNullOrEmpty( surfaceName ) ) return null;
		foreach ( var game in Blam.Gen3.Gen3Game.All ) {
			var len = game.Ident.Length;
			if ( surfaceName.Length > len && surfaceName[len] == '_'
				&& surfaceName.StartsWith( game.Ident, System.StringComparison.OrdinalIgnoreCase ) )
				return surfaceName[(len + 1)..];
		}
		return null;
	}

	// Strips halo2_ or any Gen3 <ident>_ physics surface prefix, leaving unprefixed names intact.
	public static string StripSurfacePrefix( string surfaceName ) {
		if ( string.IsNullOrEmpty( surfaceName ) ) return null;
		if ( StripGen3SurfacePrefix( surfaceName ) is { } gen3 ) return gen3;
		if ( surfaceName.StartsWith( "halo2_", System.StringComparison.OrdinalIgnoreCase ) ) return surfaceName[6..];
		return surfaceName;
	}
}
