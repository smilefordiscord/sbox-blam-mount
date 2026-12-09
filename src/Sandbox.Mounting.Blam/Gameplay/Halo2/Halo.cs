using HaloShared;

namespace Halo2.Combat;

// Halo 2, for the code both games share.
public sealed class Halo2Game : IHaloGame {
	public static string Ident => "halo2";
	public static bool LocalObjectsStayBehind => false;
	public static bool CameraShakeEasesBetweenTicks => true;
	public static float FadeFunction( string function, float value ) => HaloFunctions.Fade( function, value );
}

// Halo 2's resource paths: "objects/weapons/rifle/battle_rifle/battle_rifle.hlmt" -> "mount://halo2/objects/.../battle_rifle.vmdl".
public sealed class HaloResources : MountResources<Halo2Game> {
	HaloResources() { }
}
