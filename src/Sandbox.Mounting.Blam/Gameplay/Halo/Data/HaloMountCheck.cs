using HaloShared;

namespace Halo.Data;

// Why the Halo CE gameplay data doesn't read.
public enum HaloMountStatus {
	// Mounted, and the gameplay data reads.
	Ready,

	// The haloce mount isn't registered with s&box.
	MountMissing,

	// The mount can't find MCC with Halo CE installed.
	GameMissing,

	// The mount is installed but not enabled.
	NotMounted,

	// Mounted, but mount://haloce/game.json doesn't read because the Halo CE maps weren't found.
	DataMissing,
}

// The Halo CE mount's state; every level, model, sound and gameplay value comes from it.
public sealed class HaloMountCheck : GameMount<HaloCeGame> {
	HaloMountCheck() { }

	// Cheap: the data read behind it is cached.
	public static HaloMountStatus Status {
		get {
			var mount = Mount;
			if ( mount is null ) return HaloMountStatus.MountMissing;
			if ( !mount.IsMounted ) return mount.IsInstalled ? HaloMountStatus.NotMounted : HaloMountStatus.GameMissing;
			return HaloDataStore.Game is null ? HaloMountStatus.DataMissing : HaloMountStatus.Ready;
		}
	}

	// For the log line HaloDataStore writes when game.json doesn't read.
	public static string Title( HaloMountStatus status ) => status switch {
		HaloMountStatus.MountMissing => "The haloce mount isn't registered.",
		HaloMountStatus.GameMissing => "Halo: The Master Chief Collection wasn't found.",
		HaloMountStatus.NotMounted => "Halo: Combat Evolved isn't enabled.",
		HaloMountStatus.DataMissing => "Halo: Combat Evolved's files weren't found.",
		_ => "Ready.",
	};
}
