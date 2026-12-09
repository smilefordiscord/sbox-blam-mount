using HaloShared;

namespace Halo;

// Halo CE, for the code both games share.
public sealed class HaloCeGame : IHaloGame {
	public static string Ident => "haloce";
	public static bool LocalObjectsStayBehind => true;
	public static bool CameraShakeEasesBetweenTicks => false;
	public static float FadeFunction( string function, float value ) => HaloFunctions.Transition( function, value );
}

// Halo CE's resource paths: "weapons/pistol/fp/fp.mod2" -> "mount://haloce/weapons/pistol/fp/fp.vmdl".
public sealed class HaloResources : MountResources<HaloCeGame> {
	HaloResources() { }
}
