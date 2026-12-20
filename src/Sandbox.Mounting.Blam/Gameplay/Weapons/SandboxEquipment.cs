using System;
using Blam.Gen3;
using HaloShared;
using Sandbox.Mounting.Blam;
using WorldUnits = HaloShared.WorldUnits;

namespace HaloWeapons;

// Registers Sandbox spawn-menu prefabs for:
// - Halo CE / Halo 2 / Halo 3 / Reach powerups (Health Pack, Overshield, Active Camouflage) and ODST's health pack -> Entities ("item")
// - Halo 3 and ODST deployable equipment (Bubble Shield, Portable Gravity Lift, Regenerator, Power Drain, Trip Mine, Flare, Deployable Cover) -> Weapons ("weapon", Slot 5)
// - Standalone throwable Halo CE & Halo 2 Frag and Plasma Grenade weapons -> Weapons ("weapon", Slot 4)
public static class SandboxEquipment {
	internal static readonly (string Tag, string Title)[] Halo3Grenades = [
		("frag_grenade", "Frag Grenade"), ("plasma_grenade", "Plasma Grenade"),
		("claymore_grenade", "Spike Grenade"), ("firebomb_grenade", "Firebomb Grenade")
	];
	internal static string Halo3GrenadePath( int type ) => $"entities/items/{Halo3Grenades[type].Tag}.prefab";
	public const string HealthPackPath = "entities/items/health_pack.prefab";
	public const string OvershieldPath = "entities/items/overshield.prefab";
	public const string ActiveCamoPath = "entities/items/active_camouflage.prefab";

	public const string FragGrenadePath = "entities/weapons/frag_grenade.prefab";
	public const string PlasmaGrenadePath = "entities/weapons/plasma_grenade.prefab";

	public static string Halo3EquipmentPrefabPath( Halo3EquipmentKind kind ) => kind switch {
		Halo3EquipmentKind.BubbleShield => "entities/equipment/bubble_shield.prefab",
		Halo3EquipmentKind.GravityLift => "entities/equipment/gravity_lift.prefab",
		Halo3EquipmentKind.Regenerator => "entities/equipment/regenerator.prefab",
		Halo3EquipmentKind.PowerDrain => "entities/equipment/power_drain.prefab",
		Halo3EquipmentKind.TripMine => "entities/equipment/trip_mine.prefab",
		Halo3EquipmentKind.Flare => "entities/equipment/flare.prefab",
		Halo3EquipmentKind.DeployableCover => "entities/equipment/deployable_cover.prefab",
		_ => "entities/equipment/bubble_shield.prefab",
	};

	public static string ReachAbilityPrefabPath( ReachArmorAbilityKind kind ) => kind switch {
		ReachArmorAbilityKind.Sprint => "entities/equipment/sprint.prefab",
		ReachArmorAbilityKind.Jetpack => "entities/equipment/jet_pack.prefab",
		ReachArmorAbilityKind.ArmorLock => "entities/equipment/armor_lock.prefab",
		ReachArmorAbilityKind.ActiveCamo => "entities/equipment/active_camo.prefab",
		ReachArmorAbilityKind.Hologram => "entities/equipment/hologram.prefab",
		ReachArmorAbilityKind.DropShield => "entities/equipment/drop_shield.prefab",
		ReachArmorAbilityKind.Evade => "entities/equipment/evade.prefab",
		_ => "entities/equipment/sprint.prefab",
	};

	public static void RegisterHaloCe( MountContext context ) {
		RegisterPowerup( context, HealthPackPath, "Health Pack", HaloPowerupKind.HealthPack, "haloce",
			"mount://haloce/powerups/healthpack/healthpack.vmdl" );
		RegisterPowerup( context, OvershieldPath, "Overshield", HaloPowerupKind.Overshield, "haloce",
			"mount://haloce/powerups/over shield/over shield.vmdl" );
		RegisterPowerup( context, ActiveCamoPath, "Active Camouflage", HaloPowerupKind.ActiveCamo, "haloce",
			"mount://haloce/powerups/active camoflage/active camoflage.vmdl" );

		RegisterGrenade( context, FragGrenadePath, "M9 Frag Grenade", halo2: false, grenadeType: 0, slotOrder: 21,
			"mount://haloce/weapons/frag grenade/frag grenade.vmdl" );
		RegisterGrenade( context, PlasmaGrenadePath, "Plasma Grenade", halo2: false, grenadeType: 1, slotOrder: 22,
			"mount://haloce/weapons/plasma grenade/plasma grenade.vmdl" );
	}

	public static void RegisterHalo2( MountContext context ) {
		RegisterPowerup( context, OvershieldPath, "Overshield", HaloPowerupKind.Overshield, "halo2",
			"mount://halo2/objects/powerups/overshield/overshield.vmdl" );
		RegisterPowerup( context, ActiveCamoPath, "Active Camouflage", HaloPowerupKind.ActiveCamo, "halo2",
			"mount://halo2/objects/powerups/active_camouflage/active_camouflage.vmdl" );

		RegisterGrenade( context, FragGrenadePath, "M9 Frag Grenade", halo2: true, grenadeType: 0, slotOrder: 31,
			"mount://halo2/objects/weapons/grenade/frag_grenade/frag_grenade.vmdl" );
		RegisterGrenade( context, PlasmaGrenadePath, "Plasma Grenade", halo2: true, grenadeType: 1, slotOrder: 32,
			"mount://halo2/objects/weapons/grenade/plasma_grenade/plasma_grenade.vmdl" );
	}

	public static void RegisterGen3( MountContext context, string ident ) {
		RegisterGen3Grenades( context, ident, Halo3Grenades.Length );
		// Halo 3 multiplayer: powerup_red is Overshield, powerup_blue is Active Camo, powerup_yellow is Custom Powerup.
		RegisterPowerup( context, OvershieldPath, "Overshield", HaloPowerupKind.Overshield, ident,
			$"mount://{ident}/objects/multi/powerups/powerup_red/powerup_red.vmdl" );
		RegisterPowerup( context, ActiveCamoPath, "Active Camouflage", HaloPowerupKind.ActiveCamo, ident,
			$"mount://{ident}/objects/multi/powerups/powerup_blue/powerup_blue.vmdl" );
		RegisterPowerup( context, HealthPackPath, "Health Pack", HaloPowerupKind.HealthPack, ident,
			$"mount://{ident}/objects/multi/powerups/powerup_yellow/powerup_yellow.vmdl" );
		RegisterGen3Equipment( context, ident );
	}

	// ODST has no multiplayer powerups; its health pack and active camouflage come from the campaign tags.
	public static void RegisterOdst( MountContext context, string ident ) {
		RegisterGen3Grenades( context, ident, Halo3Grenades.Length );
		RegisterPowerup( context, HealthPackPath, "Health Pack", HaloPowerupKind.HealthPack, ident,
			$"mount://{ident}/objects/gear/atlas/military/health_pack/health_pack.vmdl" );
		RegisterPowerup( context, ActiveCamoPath, "Active Camouflage", HaloPowerupKind.ActiveCamo, ident,
			$"mount://{ident}/objects/equipment/invisibility_equipment/invisibility_equipment.vmdl" );
		RegisterGen3Equipment( context, ident );
	}

	// Reach: frag and plasma grenades, health pack, overshield and camo powerups, and the seven armor abilities.
	public static void RegisterReach( MountContext context, string ident ) {
		// Reach has only the first two of Halo 3's grenade types.
		RegisterGen3Grenades( context, ident, 2 );
		RegisterPowerup( context, HealthPackPath, "Health Pack", HaloPowerupKind.HealthPack, ident,
			$"mount://{ident}/objects/equipment/health_pack/health_pack.vmdl" );
		RegisterPowerup( context, OvershieldPath, "Overshield", HaloPowerupKind.Overshield, ident,
			$"mount://{ident}/objects/multi/powerups/powerup_red/powerup_red.vmdl" );
		RegisterPowerup( context, ActiveCamoPath, "Active Camouflage", HaloPowerupKind.ActiveCamo, ident,
			$"mount://{ident}/objects/multi/powerups/powerup_blue/powerup_blue.vmdl" );
		RegisterReachEquipment( context, ident );
	}

	static void RegisterGen3Grenades( MountContext context, string ident, int count ) {
		for ( int i = 0; i < count; i++ ) {
			var (tag, title) = Halo3Grenades[i];
			RegisterPowerup( context, Halo3GrenadePath( i ), title, HaloPowerupKind.FragGrenade + i, ident,
				$"mount://{ident}/objects/weapons/grenade/{tag}/{tag}_equipment.vmdl" );
		}
	}

	static void RegisterGen3Equipment( MountContext context, string ident ) {
		var equipmentKinds = new[] {
			Halo3EquipmentKind.BubbleShield,
			Halo3EquipmentKind.GravityLift,
			Halo3EquipmentKind.Regenerator,
			Halo3EquipmentKind.PowerDrain,
			Halo3EquipmentKind.TripMine,
			Halo3EquipmentKind.Flare,
			Halo3EquipmentKind.DeployableCover,
		};

		for ( var i = 0; i < equipmentKinds.Length; i++ ) {
			var kind = equipmentKinds[i];
			var path = Halo3EquipmentPrefabPath( kind );
			var title = Halo3EquipmentItem.DisplayTitle( kind );
			var preview = Halo3EquipmentItem.DefaultPickupModel( kind, ident );
			var slotOrder = 20 + i;
			var loader = new EquipmentPrefabLoader( title, preview, "halo3_equipment_item", ( root, prefabPath ) => {
				var item = root.AddComponent<Halo3EquipmentItem>();
				item.GameIdent = ident;
				item.Kind = kind;
				item.PickupModelPath = preview;
				item.DisplayName = title;
				item.PreferredSlot = 5;
				item.SlotOrder = slotOrder;
				item.Value = 25;
				if ( !Application.IsDedicatedServer )
					item.DisplayIcon = Texture.Load( $"thumb:{prefabPath}" );
			} );
			loader.Tags.Add( "weapon" );
			context.Add( ResourceType.PrefabFile, path, loader );
		}
	}

	static void RegisterReachEquipment( MountContext context, string ident ) {
		for ( var i = 0; i < ReachArmorAbilityReader.Entries.Length; i++ ) {
			var (kind, _, title, _) = ReachArmorAbilityReader.Entries[i];
			var path = ReachAbilityPrefabPath( kind );
			var preview = ReachArmorAbilityItem.DefaultPickupModel( kind, ident );
			var slotOrder = 20 + i;
			var loader = new EquipmentPrefabLoader( title, preview, "halo_reach_armor_ability", ( root, prefabPath ) => {
				var item = root.AddComponent<ReachArmorAbilityItem>();
				item.GameIdent = ident;
				item.Kind = kind;
				item.PickupModelPath = preview;
				item.DisplayName = title;
				item.PreferredSlot = 5;
				item.SlotOrder = slotOrder;
				item.Value = 25;
				if ( !Application.IsDedicatedServer )
					item.DisplayIcon = Texture.Load( $"thumb:{prefabPath}" );
			} );
			loader.Tags.Add( "weapon" );
			context.Add( ResourceType.PrefabFile, path, loader );
		}
	}

	static void RegisterPowerup( MountContext context, string path, string title, HaloPowerupKind kind, string game, string previewModel ) {
		var loader = new PowerupPrefabLoader( title, kind, game, previewModel );
		loader.Tags.Add( "item" );
		context.Add( ResourceType.PrefabFile, path, loader );
	}

	static void RegisterGrenade( MountContext context, string path, string title, bool halo2, int grenadeType, int slotOrder, string previewModel ) {
		var loader = new GrenadePrefabLoader( title, halo2, grenadeType, slotOrder, previewModel );
		loader.Tags.Add( "weapon" );
		context.Add( ResourceType.PrefabFile, path, loader );
	}
}

sealed class PowerupPrefabLoader( string title, HaloPowerupKind kind, string game, string previewModel ) : ResourceLoader<BaseGameMount> {
	PrefabFile _prefab;

	protected override Task<object> LoadAsync() {
		if ( EngineInternals.IsCallbackBatchOpen() || (ThreadSafe.IsMainThread && kind >= HaloPowerupKind.FragGrenade) )
			return Task.FromResult<object>( BuildPrefab() );

		return LoadPreparedPrefabAsync();
	}

	async Task<object> LoadPreparedPrefabAsync() {
		try {
			await MccMount.LoadPreparedModelAsync( previewModel );
		}
		catch ( Exception ) {
		}

		if ( !ThreadSafe.IsMainThread )
			await GameTask.MainThread();

		return BuildPrefab();
	}

	PrefabFile BuildPrefab() {
		var builder = new PrefabBuilder().WithName( Path ).WithMetadata( "Title", title ).WithMetadata( "PreviewModel", previewModel );
		using ( builder.Scope() ) {
			Game.ActiveScene.Enabled = false;
			var root = new GameObject( true, System.IO.Path.GetFileNameWithoutExtension( Path ) );
			root.NetworkMode = NetworkMode.Object;
			root.Tags.Add( "removable" );
			root.Tags.Add( "halo_powerup" );

			var pickup = root.AddComponent<HaloPowerupPickup>();
			pickup.Kind = kind;
			pickup.GameIdent = game;
			pickup.ModelPath = previewModel;
			pickup.FloatingSpin = kind is HaloPowerupKind.Overshield or HaloPowerupKind.ActiveCamo;
		}
		return _prefab = builder.Create();
	}

	protected override void Shutdown() {
		PrefabBuilder.Destroy( _prefab );
		base.Shutdown();
	}
}

sealed class EquipmentPrefabLoader( string title, string previewModel, string rootTag, Action<GameObject, string> setup ) : ResourceLoader<BaseGameMount> {
	PrefabFile _prefab;

	protected override Task<object> LoadAsync() {
		if ( EngineInternals.IsCallbackBatchOpen() || ThreadSafe.IsMainThread )
			return Task.FromResult<object>( BuildPrefab() );

		return LoadPreparedPrefabAsync();
	}

	async Task<object> LoadPreparedPrefabAsync() {
		try {
			await MccMount.LoadPreparedModelAsync( previewModel );
		}
		catch ( Exception ) {
		}

		if ( !ThreadSafe.IsMainThread )
			await GameTask.MainThread();

		return BuildPrefab();
	}

	PrefabFile BuildPrefab() {
		var builder = new PrefabBuilder().WithName( Path ).WithMetadata( "Title", title ).WithMetadata( "PreviewModel", previewModel );
		using ( builder.Scope() ) {
			Game.ActiveScene.Enabled = false;
			var root = new GameObject( true, System.IO.Path.GetFileNameWithoutExtension( Path ) );
			root.NetworkMode = NetworkMode.Object;
			root.Tags.Add( "removable" );
			root.Tags.Add( rootTag );
			setup( root, Path );
		}
		return _prefab = builder.Create();
	}

	protected override void Shutdown() {
		PrefabBuilder.Destroy( _prefab );
		base.Shutdown();
	}
}

sealed class GrenadePrefabLoader( string title, bool halo2, int grenadeType, int slotOrder, string previewModel ) : ResourceLoader<BaseGameMount> {
	PrefabFile _prefab;

	protected override Task<object> LoadAsync() {
		if ( EngineInternals.IsCallbackBatchOpen() || ThreadSafe.IsMainThread )
			return Task.FromResult<object>( BuildPrefab() );

		return LoadPreparedPrefabAsync();
	}

	async Task<object> LoadPreparedPrefabAsync() {
		try {
			await MccMount.LoadPreparedModelAsync( previewModel );
		}
		catch ( Exception ) {
		}

		if ( !ThreadSafe.IsMainThread )
			await GameTask.MainThread();

		return BuildPrefab();
	}

	PrefabFile BuildPrefab() {
		var builder = new PrefabBuilder().WithName( Path ).WithMetadata( "Title", title ).WithMetadata( "PreviewModel", previewModel );
		using ( builder.Scope() ) {
			Game.ActiveScene.Enabled = false;
			var root = new GameObject( true, System.IO.Path.GetFileNameWithoutExtension( Path ) );
			root.NetworkMode = NetworkMode.Object;
			root.Tags.Add( "removable" );
			root.Tags.Add( "halo_grenade_weapon" );

			var weapon = root.AddComponent<HaloGrenadeWeapon>();
			weapon.IsHalo2 = halo2;
			weapon.GrenadeType = grenadeType;
			weapon.ModelPath = previewModel;
			weapon.DisplayName = title;
			weapon.PreferredSlot = 4;
			weapon.SlotOrder = slotOrder;
			weapon.Value = 18;
			if ( !Application.IsDedicatedServer )
				weapon.DisplayIcon = Texture.Load( $"thumb:{Path}" );
		}
		return _prefab = builder.Create();
	}

	protected override void Shutdown() {
		PrefabBuilder.Destroy( _prefab );
		base.Shutdown();
	}
}

// Standalone throwable Halo Frag / Plasma Grenade weapon for Sandbox's spawn menu and map grenade pickups.
// Left-Click throws full Halo velocity; Right-Click lobs softly. Launches real Halo CE / Halo 2 grenade projectiles
// with authentic bounce, sticky plasma adhesion, timers, effects, sounds and blast damage.
[Title( "Halo Grenade Weapon" ), Icon( "crisis_alert" )]
public sealed class HaloGrenadeWeapon : BaseCombatWeapon {
	[Property] public bool IsHalo2 { get; set; }
	// 0 = Frag Grenade, 1 = Plasma Grenade.
	[Property] public int GrenadeType { get; set; }
	[Property] public string ModelPath { get; set; } = "";

	[Sync( SyncFlags.FromHost ), Change( nameof( OnIsDroppedChanged ) )]
	public bool IsDropped { get; set; } = true;

	GameObject _droppedVisual;
	RealTimeUntil _nextThrow;

	public HaloGrenadeWeapon() {
		UsesAmmo = true;
		UsesClips = true;
		ClipMaxSize = HaloGrenades.Maximum;
		StartingAmmo = 0;
		DeployTime = 0.1f;
		PrimaryAutomatic = false;
		PreferredSlot = 4;
		SlotOrder = 25;
		Value = 18;
		UsableByNpcs = false;
		HoldType = "Pistol";
	}

	public void OnIsDroppedChanged( bool oldValue, bool newValue ) {
		if ( _droppedVisual.IsValid() ) _droppedVisual.Enabled = newValue;
	}

	int Shooter => Math.Abs( (Network.Owner?.Id ?? Guid.Empty).GetHashCode() ) % 4096;

	protected override void OnAwake() {
		base.OnAwake();
		UsesAmmo = true;
		UsesClips = true;
		ClipMaxSize = HaloGrenades.Maximum;
		if ( string.IsNullOrEmpty( DisplayName ) )
			DisplayName = GrenadeType == 1 ? "Plasma Grenade" : "M9 Frag Grenade";
		if ( !Application.IsDedicatedServer && DisplayIcon is null && GameObject.PrefabInstanceSource is { Length: > 0 } prefab )
			DisplayIcon = Texture.Load( $"thumb:{prefab}" );
		SetupDroppedVisual();
	}

	void SetupDroppedVisual() {
		if ( _droppedVisual.IsValid() ) return;
		_droppedVisual = new GameObject( GameObject, true, "dropped" );
		_droppedVisual.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;

		var renderer = _droppedVisual.AddComponent<ModelRenderer>();
		var model = HaloMountAssets.LoadModel( ModelPath );
		if ( model is not null ) {
			renderer.Model = model;
		}
		else {
			renderer.Model = Model.Sphere;
			_droppedVisual.LocalScale = new Vector3( 0.16f );
			renderer.Tint = GrenadeType == 1 ? new Color( 0.25f, 0.72f, 1.0f ) : new Color( 0.35f, 0.45f, 0.3f );
		}

		var box = GetOrAddComponent<BoxCollider>();
		var bounds = model is not null ? model.Bounds : new BBox( new Vector3( -5, -5, -5 ), new Vector3( 5, 5, 5 ) );
		box.Center = bounds.Center;
		box.Scale = Vector3.Max( bounds.Size, new Vector3( 10, 10, 10 ) );

		var body = GetOrAddComponent<Rigidbody>();
		body.MassOverride = 3f;
	}

	protected override void OnAdded( BaseInventoryComponent inventory ) {
		IsDropped = false;
		base.OnAdded( inventory );
		if ( !Networking.IsHost ) return;

		var existing = inventory.GameObject.GetComponentsInChildren<HaloGrenadeWeapon>( true )
			.FirstOrDefault( w => w != this && w.IsValid() && w.IsHalo2 == IsHalo2 && w.GrenadeType == GrenadeType );
		if ( existing.IsValid() ) {
			var donate = Clip1 > 0 ? Clip1 : 2;
			existing.Clip1 = Math.Clamp( existing.Clip1 + donate, 0, HaloGrenades.Maximum );
			if ( Owner is { } player && HaloGrenades.For( player ) is { } g )
				g.Add( GrenadeType == 0 ? donate : 0, GrenadeType == 1 ? donate : 0 );
			inventory.Remove( this );
			return;
		}

		if ( Clip1 <= 0 )
			Clip1 = HaloGrenades.Maximum;
	}

	protected override void OnUpdate() {
		base.OnUpdate();
		if ( GetComponent<BoxCollider>( true ) is { } box ) box.Enabled = IsDropped;
		if ( _droppedVisual.IsValid() ) _droppedVisual.Enabled = IsDropped;
		if ( WorldModel.IsValid() && !IsDropped && Owner?.Renderer is { IsValid: true } body && body.TryGetBoneTransform( HoldBone, out var hold ) )
			WorldModel.WorldTransform = hold.ToWorld( new Transform( new Vector3( 3f, 0f, 0f ), Rotation.Identity ) );
	}

	protected override void CreateWorldModel() {
		var renderer = GetComponentInParent<PlayerController>()?.Renderer;
		if ( !renderer.IsValid() ) return;
		if ( Networking.IsHost ) IsDropped = false;

		var go = new GameObject( renderer.GameObject, true, "halo grenade world" );
		go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		go.Tags.Add( "firstperson-hidden" );
		var mr = go.AddComponent<ModelRenderer>();
		var model = HaloMountAssets.LoadModel( ModelPath );
		if ( model is not null ) {
			mr.Model = model;
		}
		else {
			mr.Model = Model.Sphere;
			go.LocalScale = new Vector3( 0.14f );
			mr.Tint = GrenadeType == 1 ? new Color( 0.25f, 0.72f, 1.0f ) : new Color( 0.35f, 0.45f, 0.3f );
		}
		WorldModel = go;
	}

	protected override void DestroyWorldModel() {
		base.DestroyWorldModel();
		if ( Networking.IsHost ) IsDropped = true;
	}

	protected override bool OnDrop() {
		var owner = Owner;
		var eye = owner.IsValid() ? owner.EyeTransform : WorldTransform;
		var velocity = owner.IsValid() ? owner.Velocity + eye.Forward * 200f + Vector3.Up * 80f : Vector3.Up * 40f;

		Network.DropOwnership();
		GameObject.SetParent( null, true );
		GameObject.Enabled = true;
		WorldPosition = owner.IsValid() ? eye.Position + eye.Forward * 36f : WorldPosition;
		GameObject.Tags.Add( "removable" );
		IsDropped = true;

		if ( GetComponent<Rigidbody>( true ) is { } body ) {
			body.Velocity = velocity;
			body.AngularVelocity = Vector3.Random * 8f;
		}
		return true;
	}

	protected override int GetReserveAmmo( BaseAmmoResource ammoType ) => 0;

	protected override void OnControl() {
		if ( _nextThrow > 0f || Clip1 <= 0 ) return;
		var owner = Owner;
		if ( !owner.IsValid() || owner.Health <= 0f ) return;

		var hard = Input.Pressed( "attack1" );
		var lob = Input.Pressed( "attack2" );
		if ( !hard && !lob ) return;

		_nextThrow = 0.65f;
		var speedScale = lob ? 0.55f : 1.0f;
		var eye = owner.EyeTransform;
		var aim = eye.Rotation;
		var origin = ComputeThrowOrigin( eye.Position, aim );
		var speed = ComputeThrowSpeed() * speedScale;
		var velocity = aim.Forward * speed;
		var tick = (int)HaloTick.Count;

		Owner?.Controller?.Renderer?.Animation.Parameters.TrySet( "b_attack", true );
		PlayThrowEffect( eye.Position, aim.Forward );
		LaunchProjectile( origin, velocity, tick );
		BroadcastThrow( origin, velocity, tick );
		HostConsumeGrenade();
	}

	Vector3 ComputeThrowOrigin( Vector3 eye, Rotation aim ) {
		var origin = eye;
		float[] offset = IsHalo2
			? Halo2.Data.HaloDataStore.Game?.Globals?.Player?.GrenadeOrigin
			: Halo.Data.HaloDataStore.Game?.Globals?.Player?.GrenadeOrigin;
		if ( offset is { Length: >= 3 } o )
			origin += aim.Forward * WorldUnits.ToInches( o[0] ) + aim.Left * WorldUnits.ToInches( o[1] ) + aim.Up * WorldUnits.ToInches( o[2] );
		else
			origin += aim.Forward * 18f + aim.Left * 6f;

		var tr = Scene.Trace.Ray( eye, origin )
			.WithoutTags( "playercontroller", "player", "trigger", "viewmodel" )
			.IgnoreGameObjectHierarchy( Owner?.GameObject )
			.Run();
		return tr.Hit && !tr.StartedSolid ? tr.HitPosition + tr.Normal * 2f : origin;
	}

	float ComputeThrowSpeed() {
		var wuPerSec = IsHalo2
			? Halo2.Data.HaloDataStore.SpartanBiped?.GrenadeVelocity ?? 10f
			: Halo.Data.HaloDataStore.Spartan.Biped?.GrenadeVelocity ?? 10f;
		return WorldUnits.PerSecondToInchesPerSecond( wuPerSec );
	}

	void PlayThrowEffect( Vector3 position, Vector3 forward ) {
		if ( IsHalo2 ) {
			var fx = Halo2.Data.HaloDataStore.Game?.Globals?.Grenades.ElementAtOrDefault( GrenadeType )?.ThrowingEffect;
			if ( !string.IsNullOrEmpty( fx ) && Owner is { } owner )
				Halo2.Combat.HaloEffects.Play( fx, position, source: owner, own: !IsProxy );
		}
		else {
			var fx = Halo.Data.HaloDataStore.Game?.Globals?.Grenades.ElementAtOrDefault( GrenadeType )?.ThrowingEffect;
			if ( !string.IsNullOrEmpty( fx ) )
				Halo.Combat.HaloEffects.Play( fx, position, forward, source: this, own: !IsProxy );
		}
	}

	void LaunchProjectile( Vector3 origin, Vector3 velocity, int tick ) {
		if ( IsHalo2 ) {
			var info = Halo2.Data.HaloDataStore.Game?.Globals?.Grenades.ElementAtOrDefault( GrenadeType );
			if ( info is null ) return;
			Halo2.Combat.ProjectileSimulation.Get( Scene )?.Spawn( new Halo2.Combat.ProjectileLaunch {
				Projectile = info.Projectile,
				Origin = origin,
				Velocity = velocity,
				Owner = Owner?.GameObject.Id ?? Guid.Empty,
				Weapon = info.Equipment,
				Thrown = true,
				Seed = Halo2.Combat.CombatSim.ShotSeed( tick, Shooter, 4 ),
				Key = Halo2.Combat.ProjectileKey.Grenade( Shooter, tick ),
			}, Networking.IsHost, Halo2.Combat.RewindContext.None );
		}
		else {
			var info = Halo.Data.HaloDataStore.Game?.Globals?.Grenades.ElementAtOrDefault( GrenadeType );
			if ( info is null ) return;
			Halo.Combat.ProjectileSimulation.Get( Scene )?.Spawn( new Halo.Combat.ProjectileLaunch {
				Projectile = info.Projectile,
				Origin = origin,
				Velocity = velocity,
				Owner = Owner?.GameObject.Id ?? Guid.Empty,
				Weapon = info.Equipment,
				Thrown = true,
				Seed = Halo.Combat.CombatSim.ShotSeed( tick, Shooter, 4 ),
				Key = Halo.Combat.ProjectileKey.Grenade( Shooter, tick ),
			}, Networking.IsHost );
		}
	}

	[Rpc.Broadcast]
	void BroadcastThrow( Vector3 origin, Vector3 velocity, int tick ) {
		if ( Rpc.Caller == Connection.Local ) return;
		PlayThrowEffect( origin, velocity.Normal );
		LaunchProjectile( origin, velocity, tick );
	}

	[Rpc.Host]
	void HostConsumeGrenade() {
		if ( !GameObject.IsValid() ) return;
		if ( Rpc.Caller != Network.Owner && !(Rpc.Caller?.IsHost ?? true) ) return;
		Clip1 = Math.Max( 0, Clip1 - 1 );
		if ( Clip1 <= 0 ) {
			if ( Inventory.IsValid() ) Inventory.Remove( this );
			else GameObject.Destroy();
		}
	}

	public override void DrawCrosshair( Painter painter, Vector2 center ) {
		using var scope = painter.Scope();
		var color = GrenadeType == 1
			? new Color( 0.35f, 0.85f, 1.0f, 0.9f )
			: new Color( 0.72f, 0.92f, 0.65f, 0.9f );
		painter.BlendMode = BlendMode.Lighten;
		painter.Stroke = Stroke.Solid( color, 2f );
		painter.Circle( center, 11f );
		painter.Fill = Fill.Solid( color );
		painter.Circle( center, 2f );
	}
}
