using Sandbox.Mounting.Blam;

namespace HaloWeapons;

// Halo's multiplayer weapons as weapon prefabs tagged "weapon", which Sandbox lists under the game's name in its spawn menu and puts in the player's inventory, the way Facepunch's mounts expose theirs.
static class SandboxWeapons
{
	// Slot is Sandbox's weapon bucket: 0 melee, 1 sidearm, 2 primary, 3 shotgun or precision, 4 explosive, 5 equipment.
	public sealed record Entry( string Tag, string Title, int Slot, int Order, int Value );

	public static readonly Entry[] HaloCe =
	[
		new( "weapons/pistol/pistol.weap", "M6D Pistol", 1, 1, 10 ),
		new( "weapons/plasma pistol/plasma pistol.weap", "Plasma Pistol", 1, 2, 10 ),
		new( "weapons/needler/mp_needler.weap", "Needler", 1, 3, 15 ),
		new( "weapons/assault rifle/assault rifle.weap", "MA5B Assault Rifle", 2, 1, 20 ),
		new( "weapons/plasma rifle/plasma rifle.weap", "Plasma Rifle", 2, 2, 20 ),
		new( "weapons/sniper rifle/sniper rifle.weap", "S2 AM Sniper Rifle", 3, 3, 30 ),
		new( "weapons/shotgun/shotgun.weap", "M90 Shotgun", 3, 1, 25 ),
		new( "weapons/flamethrower/flamethrower.weap", "M7057 Flamethrower", 3, 2, 25 ),
		new( "weapons/rocket launcher/rocket launcher.weap", "M19 SSM Rocket Launcher", 4, 1, 40 ),
		new( "weapons/plasma_cannon/plasma_cannon.weap", "Fuel Rod Gun", 4, 2, 35 ),
	];

	public static readonly Entry[] Halo2 =
	[
		new( "objects/weapons/pistol/magnum/magnum.weap", "M6C Magnum", 1, 11, 10 ),
		new( "objects/weapons/pistol/plasma_pistol/plasma_pistol.weap", "Plasma Pistol", 1, 12, 10 ),
		new( "objects/weapons/pistol/needler/needler.weap", "Needler", 1, 13, 15 ),
		new( "objects/weapons/rifle/smg/smg.weap", "M7 SMG", 2, 11, 15 ),
		new( "objects/weapons/rifle/battle_rifle/battle_rifle.weap", "BR55 Battle Rifle", 2, 12, 20 ),
		new( "objects/weapons/rifle/plasma_rifle/plasma_rifle.weap", "Plasma Rifle", 2, 13, 20 ),
		new( "objects/weapons/rifle/brute_plasma_rifle/brute_plasma_rifle.weap", "Brute Plasma Rifle", 2, 14, 20 ),
		new( "objects/weapons/rifle/covenant_carbine/covenant_carbine.weap", "Covenant Carbine", 2, 15, 25 ),
		new( "objects/weapons/rifle/sniper_rifle/sniper_rifle.weap", "S2 AM Sniper Rifle", 3, 13, 30 ),
		new( "objects/weapons/rifle/beam_rifle/beam_rifle.weap", "Beam Rifle", 3, 14, 30 ),
		new( "objects/weapons/rifle/shotgun/shotgun.weap", "M90 Shotgun", 3, 11, 25 ),
		new( "objects/weapons/melee/energy_blade/energy_blade.weap", "Energy Sword", 0, 11, 30 ),
		new( "objects/weapons/support_low/brute_shot/brute_shot.weap", "Brute Shot", 4, 11, 35 ),
		new( "objects/weapons/support_high/rocket_launcher/rocket_launcher.weap", "M19 SSM Rocket Launcher", 4, 12, 40 ),
		new( "objects/weapons/support_high/flak_cannon/flak_cannon.weap", "Fuel Rod Gun", 4, 13, 35 ),
	];

	public static readonly Entry[] Halo3 =
	[
		new( "objects/weapons/melee/energy_blade/energy_blade.weap", "Energy Sword", 0, 21, 30 ),
		new( "objects/weapons/melee/gravity_hammer/gravity_hammer.weap", "Gravity Hammer", 0, 22, 30 ),
		new( "objects/weapons/pistol/magnum/magnum.weap", "M6G Magnum", 1, 21, 10 ),
		new( "objects/weapons/pistol/automag/automag.weap", "Automag", 1, 22, 10 ),
		new( "objects/weapons/pistol/plasma_pistol/plasma_pistol.weap", "Plasma Pistol", 1, 23, 10 ),
		new( "objects/weapons/pistol/needler/needler.weap", "Needler", 1, 24, 15 ),
		new( "objects/weapons/pistol/excavator/excavator.weap", "Mauler", 1, 25, 20 ),
		new( "objects/weapons/rifle/smg/smg.weap", "M7 SMG", 2, 21, 15 ),
		new( "objects/weapons/rifle/smg_silenced/smg_silenced.weap", "Suppressed SMG", 2, 22, 15 ),
		new( "objects/weapons/rifle/spike_rifle/spike_rifle.weap", "Spiker", 2, 23, 15 ),
		new( "objects/weapons/rifle/assault_rifle/assault_rifle.weap", "MA5C Assault Rifle", 2, 24, 20 ),
		new( "objects/weapons/rifle/battle_rifle/battle_rifle.weap", "BR55HB Battle Rifle", 2, 25, 20 ),
		new( "objects/weapons/rifle/covenant_carbine/covenant_carbine.weap", "Covenant Carbine", 2, 26, 25 ),
		new( "objects/weapons/rifle/plasma_rifle/plasma_rifle.weap", "Plasma Rifle", 2, 27, 20 ),
		new( "objects/weapons/rifle/plasma_rifle_red/plasma_rifle_red.weap", "Brute Plasma Rifle", 2, 28, 20 ),
		new( "objects/weapons/support_low/sentinel_gun/sentinel_gun.weap", "Sentinel Beam", 2, 29, 25 ),
		new( "objects/weapons/rifle/shotgun/shotgun.weap", "M90 Shotgun", 3, 21, 25 ),
		new( "objects/weapons/rifle/sniper_rifle/sniper_rifle.weap", "Sniper Rifle", 3, 22, 30 ),
		new( "objects/weapons/rifle/beam_rifle/beam_rifle.weap", "Beam Rifle", 3, 23, 30 ),
		new( "objects/weapons/support_low/brute_shot/brute_shot.weap", "Brute Shot", 4, 21, 35 ),
		new( "objects/weapons/support_high/rocket_launcher/rocket_launcher.weap", "Rocket Launcher", 4, 22, 40 ),
		new( "objects/weapons/support_high/flak_cannon/flak_cannon.weap", "Fuel Rod Gun", 4, 23, 35 ),
		new( "objects/weapons/support_high/spartan_laser/spartan_laser.weap", "Spartan Laser", 4, 24, 40 ),
		new( "objects/weapons/turret/missile_pod/missile_pod.weap", "Missile Pod", 4, 25, 40 ),
		new( "objects/weapons/turret/flamethrower/flamethrower.weap", "Flamethrower", 4, 26, 35 ),
		new( "objects/weapons/turret/machinegun_turret/machinegun_turret.weap", "Machine Gun Turret", 4, 27, 35 ),
		new( "objects/weapons/turret/plasma_cannon/plasma_cannon.weap", "Plasma Cannon", 4, 28, 35 ),
	];

	// ODST's scenarios place its own silenced SMG and automag beside every Halo 3 multiplayer weapon, so it lists them all under ODST's names.
	// Halo 3's magnum and SMG are left out: ODST keeps their tags but nulls their HUD interface on every map.
	public static readonly Entry[] Halo3Odst =
	[
		new( "objects/weapons/rifle/smg_silenced/smg_silenced.weap", "M7S SMG", 2, 31, 15 ),
		new( "objects/weapons/pistol/automag/automag.weap", "M6C/SOCOM", 1, 31, 10 ),
		.. Halo3.Where( e => !e.Tag.Contains( "/smg_silenced/" ) && !e.Tag.Contains( "/automag/" ) && !e.Tag.EndsWith( "/magnum.weap" ) && !e.Tag.EndsWith( "/smg.weap" ) )
			.Select( e => e with { Order = e.Order + 11 } ),
	];

	// Reach's Forge World palette: the human and Covenant weapons, the golf club, MCC's target designator and both detachable turrets.
	public static readonly Entry[] HaloReach =
	[
		new( "objects/weapons/melee/energy_sword/energy_sword.weap", "Energy Sword", 0, 41, 30 ),
		new( "objects/weapons/melee/gravity_hammer/gravity_hammer.weap", "Gravity Hammer", 0, 42, 30 ),
		new( "objects/levels/shared/golf_club/golf_club.weap", "Golf Club", 0, 43, 5 ),
		new( "objects/weapons/pistol/magnum/magnum.weap", "M6G Magnum", 1, 41, 10 ),
		new( "objects/weapons/pistol/plasma_pistol/plasma_pistol.weap", "Plasma Pistol", 1, 42, 10 ),
		new( "objects/weapons/pistol/needler/needler.weap", "Needler", 1, 43, 15 ),
		new( "objects/weapons/pistol/target_laser/target_laser.weap", "Target Designator", 1, 44, 40 ),
		new( "objects/weapons/rifle/assault_rifle/assault_rifle.weap", "MA37 Assault Rifle", 2, 41, 20 ),
		new( "objects/weapons/rifle/dmr/dmr.weap", "M392 DMR", 2, 42, 20 ),
		new( "objects/weapons/rifle/needle_rifle/needle_rifle.weap", "Needle Rifle", 2, 43, 20 ),
		new( "objects/weapons/rifle/plasma_repeater/plasma_repeater.weap", "Plasma Repeater", 2, 44, 20 ),
		new( "objects/weapons/rifle/plasma_rifle/plasma_rifle.weap", "Plasma Rifle", 2, 45, 20 ),
		new( "objects/weapons/rifle/spike_rifle/spike_rifle.weap", "Spiker", 2, 46, 15 ),
		new( "objects/weapons/rifle/shotgun/shotgun.weap", "M45 Shotgun", 3, 41, 25 ),
		new( "objects/weapons/rifle/sniper_rifle/sniper_rifle.weap", "SRS99 Sniper Rifle", 3, 42, 30 ),
		new( "objects/weapons/rifle/focus_rifle/focus_rifle.weap", "Focus Rifle", 3, 43, 30 ),
		new( "objects/weapons/rifle/grenade_launcher/grenade_launcher.weap", "M319 Grenade Launcher", 4, 41, 30 ),
		new( "objects/weapons/rifle/concussion_rifle/concussion_rifle.weap", "Concussion Rifle", 4, 42, 30 ),
		new( "objects/weapons/support_high/rocket_launcher/rocket_launcher.weap", "M41 Rocket Launcher", 4, 43, 40 ),
		new( "objects/weapons/support_high/spartan_laser/spartan_laser.weap", "Spartan Laser", 4, 44, 40 ),
		new( "objects/weapons/support_high/plasma_launcher/plasma_launcher.weap", "Plasma Launcher", 4, 45, 40 ),
		new( "objects/weapons/support_high/flak_cannon/flak_cannon.weap", "Fuel Rod Gun", 4, 46, 35 ),
		new( "objects/vehicles/human/turrets/machinegun/weapon/machinegun_turret/machinegun_turret.weap", "Machine Gun Turret", 4, 47, 35 ),
		new( "objects/vehicles/covenant/turrets/plasma_turret/weapon/plasma_turret/plasma_turret.weap", "Plasma Turret", 4, 48, 35 ),
		new( "objects/weapons/turret/machinegun_turret_jorge/machinegun_turret_jorge.weap", "Jorge's Machine Gun Turret", 4, 49, 40 ),
	];

	// entities/weapons/<the weapon tag's name>.prefab
	public static string PrefabPath( string weaponTag ) => $"entities/weapons/{Name( weaponTag )}.prefab";

	// The tag's path as the cache files name it: backslashes, no class extension.
	public static string CachePath( string weaponTag ) => System.IO.Path.ChangeExtension( weaponTag, null ).Replace( '/', '\\' );

	static string Name( string weaponTag ) => System.IO.Path.GetFileNameWithoutExtension( weaponTag ).Replace( ' ', '_' );

	// A weapon outside the lists (a campaign weapon, the flag, the ball), for game code to spawn by its tag; not listed in spawn menus.
	public static Entry Unlisted( string weaponTag ) => new( weaponTag, Name( weaponTag ).Replace( '_', ' ' ), 2, 99, 0 );

	// The icon is Halo's own weapon glyph, registered beside the prefab; without one the weapon keeps its spawn menu thumbnail. Setup fills in anything else the game's component needs.
	public static void Register<TWeapon>( MountContext context, Entry entry, string previewModel, ResourceLoader<BaseGameMount> icon = null, bool listed = true, Action<TWeapon> setup = null )
		where TWeapon : HaloSandboxWeapon, new()
	{
		var loader = new WeaponPrefabLoader<TWeapon>( entry, previewModel, setup );
		if ( listed ) loader.Tags.Add( "weapon" );
		context.Add( ResourceType.PrefabFile, PrefabPath( entry.Tag ), loader );
		if ( icon is not null ) context.Add( ResourceType.Texture, IconName( entry.Tag ), icon );
	}

	// entities/weapons/<the weapon tag's name>_icon
	static string IconName( string weaponTag ) => $"entities/weapons/{Name( weaponTag )}_icon";

	// Sandbox's weapon bar and kill feed icon for a weapon prefab: Halo's glyph for it, else the prefab's spawn menu thumbnail.
	public static Texture Icon( string prefab )
	{
		var path = $"{System.IO.Path.ChangeExtension( prefab, null )}_icon.vtex";
		if ( MccMount.FindLoaderByPath( path ) is not null && Texture.Load( path, false ) is { IsError: false } icon )
			return icon;
		return Texture.Load( $"thumb:{prefab}" );
	}
}

// One weapon's prefab: a networked object with the weapon component naming its tag; the component loads the rest from the mount's game data when it wakes.
sealed class WeaponPrefabLoader<TWeapon>( SandboxWeapons.Entry entry, string previewModel, Action<TWeapon> setup ) : ResourceLoader<BaseGameMount>
	where TWeapon : HaloSandboxWeapon, new()
{
	PrefabFile _prefab;

	protected override Task<object> LoadAsync()
	{
		// Avoid yielding inside a scene deserialization callback batch where SyncContext.RunBlocking would pump the main thread queue.
		// A Halo 3 template only needs its tag and preview path. The spawned
		// component loads the model and icon once the prefab is registered.
		if ( EngineInternals.IsCallbackBatchOpen() || (ThreadSafe.IsMainThread && typeof( TWeapon ) == typeof( Gen3Weapon )) )
			return Task.FromResult<object>( BuildPrefab() );

		return LoadPreparedPrefabAsync();
	}

	async Task<object> LoadPreparedPrefabAsync()
	{
		try
		{
			await MccMount.LoadPreparedModelAsync( previewModel );
		}
		catch ( Exception )
		{
		}

		if ( !ThreadSafe.IsMainThread )
			await GameTask.MainThread();

		return BuildPrefab();
	}

	PrefabFile BuildPrefab()
	{
		var builder = new PrefabBuilder().WithName( Path ).WithMetadata( "Title", entry.Title ).WithMetadata( "PreviewModel", previewModel );
		using ( builder.Scope() )
		{
			// Nothing wakes while it's built, so the prefab holds only what's set here.
			Game.ActiveScene.Enabled = false;
			var root = new GameObject( true, System.IO.Path.GetFileNameWithoutExtension( Path ) );
			root.NetworkMode = NetworkMode.Object;
			root.Tags.Add( "removable" );

			var weapon = root.AddComponent<TWeapon>();
			weapon.WeaponTag = entry.Tag;
			weapon.DisplayName = entry.Title;
			if ( !Application.IsDedicatedServer )
				weapon.DisplayIcon = SandboxWeapons.Icon( Path );
			weapon.PreferredSlot = entry.Slot;
			weapon.SlotOrder = entry.Order;
			weapon.Value = entry.Value;
			setup?.Invoke( weapon );
		}
		return _prefab = builder.Create();
	}

	protected override void Shutdown()
	{
		PrefabBuilder.Destroy( _prefab );
		base.Shutdown();
	}
}
