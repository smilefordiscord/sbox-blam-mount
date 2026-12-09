namespace HaloShared;

// What the code both games share needs to know about the game it runs for: HaloCeGame or Halo2Game.
public interface IHaloGame {
	// The game's mount, as in mount://<ident>/.
	static abstract string Ident { get; }

	// Whether the game's local objects are also NotNetworked, so a host handoff leaves them behind; Halo 2's aren't yet.
	static abstract bool LocalObjectsStayBehind { get; }
}

// A game's mount; every level, model, sound and gameplay value comes from it.
public abstract class GameMount<TGame> where TGame : IHaloGame {
	protected GameMount() { }

	public static string Ident => TGame.Ident;

	public static BaseGameMount Mount => Sandbox.Mounting.Directory.Get( Ident );

	// Changes when the mount appears, mounts or unmounts, so data stores know to retry a failed read.
	public static int MountState => Mount is { } m ? m.IsMounted ? 2 : 1 : 0;
}
