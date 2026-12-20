using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Blam.Gen3;
using Halo.Vehicles;
using Halo2.Combat;
using HaloShared;
using Sandbox.Mounting.Blam.Gen3;
using Sandbox.UI;
using WorldUnits = HaloShared.WorldUnits;

namespace HaloWeapons;

// Halo: Reach armor ability item sharing Halo 3's Slot 5 pickup, drop and spawn-menu plumbing.
[Title( "Halo: Reach Armor Ability" ), Icon( "bolt" )]
public sealed class ReachArmorAbilityItem : BaseCombatWeapon
{
	/// <summary>Ident of the Gen3 game whose armor ability this is.</summary>
	[Property] public string GameIdent { get; set; } = "haloreach";
	/// <summary>Which Reach armor ability this pickup grants.</summary>
	[Property] public ReachArmorAbilityKind Kind { get; set; } = ReachArmorAbilityKind.Sprint;
	/// <summary>World pickup model path for this armor ability.</summary>
	[Property] public string PickupModelPath { get; set; } = "";

	[Sync( SyncFlags.FromHost ), Change( nameof( OnIsDroppedChanged ) )]
	public bool IsDropped { get; set; } = true;

	GameObject _droppedVisual;

	public ReachArmorAbilityItem()
	{
		UsesAmmo = false;
		UsesClips = false;
		DeployTime = 0.1f;
		PrimaryAutomatic = false;
		PreferredSlot = 5;
		SlotOrder = 20;
		Value = 25;
		UsableByNpcs = false;
		HoldType = "Pistol";
	}

	public void OnIsDroppedChanged( bool oldValue, bool newValue )
	{
		if ( _droppedVisual.IsValid() ) _droppedVisual.Enabled = newValue;
	}

	public static string DisplayTitle( ReachArmorAbilityKind kind )
	{
		foreach ( var entry in ReachArmorAbilityReader.Entries )
			if ( entry.Kind == kind ) return entry.Title;
		return "Armor Ability";
	}

	public static string DefaultPickupModel( ReachArmorAbilityKind kind, string game ) =>
		kind == ReachArmorAbilityKind.Jetpack
			? $"mount://{game}/objects/equipment/jet_pack/jet_pack.vmdl"
			: $"mount://{game}/objects/equipment/equipment_pack/equipment_pack.vmdl";

	public static Color PackTint( ReachEquipmentDefinition def, ReachArmorAbilityKind kind )
	{
		// Pack tint derived from the tag's color function value when present.
		if ( def?.PackColorValue is { } v )
		{
			return kind switch
			{
				ReachArmorAbilityKind.ArmorLock => new Color( 0.25f, 0.85f, 1.0f ),
				ReachArmorAbilityKind.Evade => new Color( 0.95f, 0.72f, 0.22f ),
				ReachArmorAbilityKind.DropShield => new Color( 0.30f, 0.90f, 0.55f ),
				ReachArmorAbilityKind.ActiveCamo => new Color( 0.65f, 0.75f, 1.0f ),
				ReachArmorAbilityKind.Sprint => new Color( 0.95f, 0.45f, 0.20f ),
				ReachArmorAbilityKind.Hologram => new Color( 0.50f, 0.80f, 1.0f ),
				_ => Color.Lerp( new Color( 0.25f, 0.8f, 1f ), new Color( 1f, 0.55f, 0.2f ), Math.Clamp( v, 0f, 1f ) ),
			};
		}
		return new Color( 0.35f, 0.82f, 1.0f );
	}

	ReachEquipmentDefinition Definition => Gen3Mount.Find( GameIdent )?.Combat?.ReachAbilities?.Get( Kind );

	protected override void OnAwake()
	{
		base.OnAwake();
		if ( string.IsNullOrEmpty( DisplayName ) ) DisplayName = DisplayTitle( Kind );
		if ( !Application.IsDedicatedServer && DisplayIcon is null && GameObject.PrefabInstanceSource is { Length: > 0 } prefab )
			DisplayIcon = Texture.Load( $"thumb:{prefab}" );
		SetupDroppedVisual();
	}

	void SetupDroppedVisual()
	{
		if ( _droppedVisual.IsValid() ) return;
		_droppedVisual = new GameObject( GameObject, true, "dropped" );
		_droppedVisual.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;

		var renderer = _droppedVisual.AddComponent<ModelRenderer>();
		var model = HaloMountAssets.LoadModel( PickupModelPath, DefaultPickupModel( Kind, GameIdent ) );
		if ( model is not null )
		{
			renderer.Model = model;
			var scale = Definition?.GroundScale is > 0f and var s ? s : 1f;
			_droppedVisual.LocalScale = scale;
		}
		else
		{
			renderer.Model = Model.Cube;
			_droppedVisual.LocalScale = new Vector3( 0.32f, 0.32f, 0.22f );
			renderer.Tint = PackTint( Definition, Kind );
		}

		var bounds = model is not null ? model.Bounds : new BBox( new Vector3( -8, -8, 0 ), new Vector3( 8, 8, 14 ) );
		var box = GetOrAddComponent<BoxCollider>();
		box.Center = bounds.Center;
		box.Scale = Vector3.Max( bounds.Size, new Vector3( 12, 12, 12 ) );

		var body = GetOrAddComponent<Rigidbody>();
		body.MassOverride = 10f;
	}

	protected override void OnUpdate()
	{
		base.OnUpdate();
		if ( GetComponent<BoxCollider>( true ) is { } box ) box.Enabled = IsDropped;
		if ( _droppedVisual.IsValid() ) _droppedVisual.Enabled = IsDropped;
		if ( WorldModel.IsValid() )
		{
			var hidden = IsDropped || ReachArmorAbilityController.HidesWeapon( Owner );
			WorldModel.Enabled = !hidden;
			if ( !hidden && Owner?.Renderer is { IsValid: true } body && body.TryGetBoneTransform( HoldBone, out var hold ) )
				WorldModel.WorldTransform = hold.ToWorld( new Transform( new Vector3( 4f, 0f, 0f ), Rotation.Identity ) ).WithScale( 0.65f );
		}
	}

	protected override void OnAdded( BaseInventoryComponent inventory )
	{
		IsDropped = false;
		base.OnAdded( inventory );

		if ( Networking.IsHost && inventory.IsValid() )
		{
			// Players carry one armor ability at a time; picking up another drops the previous one.
			foreach ( var other in inventory.GameObject.GetComponentsInChildren<ReachArmorAbilityItem>( true ).ToArray() )
			{
				if ( other == this || !other.IsValid() ) continue;
				inventory.Drop( other );
			}

			if ( inventory.GameObject.GetComponent<PlayerController>() is { IsValid: true } player )
				ReachArmorAbilityController.Ensure( player )?.Equip( GameIdent, Kind, this );
		}

		var pickupSound = Definition?.PickupSoundTag;
		if ( !string.IsNullOrEmpty( pickupSound ) )
			Gen3SoundPlayer.Play( GameIdent, pickupSound, WorldPosition, firstPerson: !IsProxy, source: GameObject.Id );
	}

	protected override void CreateWorldModel()
	{
		var renderer = GetComponentInParent<PlayerController>()?.Renderer;
		if ( !renderer.IsValid() ) return;
		if ( Networking.IsHost ) IsDropped = false;

		var go = new GameObject( renderer.GameObject, true, "reach ability world" );
		go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		go.Tags.Add( "firstperson-hidden" );
		var mr = go.AddComponent<ModelRenderer>();
		var model = HaloMountAssets.LoadModel( PickupModelPath, DefaultPickupModel( Kind, GameIdent ) );
		if ( model is not null )
		{
			mr.Model = model;
		}
		else
		{
			mr.Model = Model.Cube;
			go.LocalScale = new Vector3( 0.25f );
			mr.Tint = PackTint( Definition, Kind );
		}
		WorldModel = go;
	}

	protected override bool OnDrop()
	{
		var owner = Owner;
		if ( Networking.IsHost && owner.IsValid() )
			ReachArmorAbilityController.For( owner )?.Unequip( this );

		var eye = owner.IsValid() ? owner.EyeTransform : WorldTransform;
		var velocity = owner.IsValid() ? owner.Velocity + eye.Forward * 180f + Vector3.Up * 80f : Vector3.Up * 40f;

		Network.DropOwnership();
		GameObject.SetParent( null, true );
		GameObject.Enabled = true;
		WorldPosition = owner.IsValid() ? eye.Position + eye.Forward * 44f : WorldPosition;
		GameObject.Tags.Add( "removable" );
		IsDropped = true;

		if ( GetComponent<Rigidbody>( true ) is { } body )
		{
			body.Velocity = velocity;
			body.AngularVelocity = Vector3.Random * 5f;
		}
		return true;
	}

	protected override void OnDestroy()
	{
		if ( Networking.IsHost && Owner.IsValid() )
			ReachArmorAbilityController.For( Owner )?.Unequip( this );
		base.OnDestroy();
	}

	protected override void OnControl()
	{
		var owner = Owner;
		if ( !owner.IsValid() || owner.Health <= 0f ) return;
		ReachArmorAbilityController.For( owner )?.FeedSlotInput( Input.Pressed( "attack1" ), Input.Down( "attack1" ) );
	}

	public override void DrawCrosshair( Painter painter, Vector2 center )
	{
		if ( ReachArmorAbilityController.HidesReticule( Owner ) ) return;
		using var scope = painter.Scope();
		var color = PackTint( Definition, Kind ).WithAlpha( 0.85f );
		painter.BlendMode = BlendMode.Lighten;
		painter.Stroke = Stroke.Solid( color, 2f );
		painter.Circle( center, 13f );
		painter.Fill = Fill.Solid( color );
		painter.Circle( center, 2f );
	}
}

// Host-authoritative runtime controller for a player's equipped Halo: Reach armor ability.
[Title( "Reach Armor Ability Controller" ), Icon( "bolt" )]
public sealed class ReachArmorAbilityController : Component, ICameraModifier, PlayerController.IEvents
{
	static readonly string[] SightSkip = ["playercontroller", "player", "npc", "trigger", "projectile", "debris", "ragdoll", "viewmodel"];

	[Sync( SyncFlags.FromHost )] public string GameIdent { get; set; } = "haloreach";
	[Sync( SyncFlags.FromHost ), Change( nameof( OnAbilityChanged ) )] public int AbilityKindValue { get; set; } = -1;
	[Sync( SyncFlags.FromHost ), Change( nameof( OnPhaseChanged ) )] public int PhaseValue { get; set; }
	[Sync( SyncFlags.FromHost )] public float Energy { get; set; } = 1f;
	[Sync( SyncFlags.FromHost )] public float CamoLevel { get; set; }
	[Sync( SyncFlags.FromHost )] public int EvadeDirection { get; set; }
	[Sync( SyncFlags.FromHost )] public float EvadeYaw { get; set; }
	[Sync( SyncFlags.FromHost )] public float EvadeElapsed { get; set; }
	[Sync( SyncFlags.FromHost )] public bool JammerArmed { get; set; }
	[Sync( SyncFlags.FromHost )] public int ActivationCounter { get; set; }
	[Sync( SyncFlags.FromHost )] public bool ActivatedGrounded { get; set; }

	public bool HasAbility => AbilityKindValue >= 0 && AbilityKindValue < ReachArmorAbilityReader.Entries.Length;
	public ReachArmorAbilityKind AbilityKind => (ReachArmorAbilityKind)AbilityKindValue;
	public ReachAbilityPhase Phase => (ReachAbilityPhase)PhaseValue;
	public bool IsActivePhase => Phase == ReachAbilityPhase.Active;
	public bool IsRunningPhase => Phase is ReachAbilityPhase.Warmup or ReachAbilityPhase.Active or ReachAbilityPhase.Deactivating;
	public bool WantsBodyPose => HasAbility && IsRunningPhase && AbilityKind is ReachArmorAbilityKind.ArmorLock
		or ReachArmorAbilityKind.DropShield or ReachArmorAbilityKind.Evade or ReachArmorAbilityKind.Sprint or ReachArmorAbilityKind.Jetpack;
	bool WantsThirdPersonCamera => HasAbility && Definition is { } def
		&& (def.HasFlag( ReachEquipmentFlags.ThirdPersonCameraAlways )
			|| (IsRunningPhase && def.HasFlag( ReachEquipmentFlags.ThirdPersonCameraWhileActive )));

	ReachArmorAbilityCatalog Catalog => Gen3Mount.Find( GameIdent )?.Combat?.ReachAbilities;
	public ReachEquipmentDefinition Definition => HasAbility ? Catalog?.Get( AbilityKind ) : null;

	// Host state.
	readonly ReachArmorAbilityState _state = new();
	ReachArmorAbilityItem _equippedItem;
	bool _inputPressed;
	bool _inputHeld;
	bool _inputFiring;
	bool _combatFired;
	bool _combatMelee;
	bool _combatGrenade;
	int _inputEvadeDir;
	float _inputEyeYaw;
	Vector3 _inputEyePos;
	Vector3 _inputEyeForward = Vector3.Forward;
	bool _instantDone;
	float _sprintIdleTime;
	float _lockedHealth;
	float _lockedArmour;
	float _trackedHealth;
	float _trackedArmour;
	bool _vitalsTracked;
	BaseInventoryItem _trackedWeapon;
	int _trackedClip = -1;
	float _postShieldPeak;
	float _postShieldPreDecay;
	float _postShieldDecay;
	float _postShieldTimer;
	float _postShieldLastApplied;
	float _camoArmTimer;

	// Owner-local input & movement state.
	PlayerController _player;
	bool _slotPressed;
	bool _slotHeld;
	bool _lastSentHeld;
	bool _lastSentFiring;
	float _sprintFactor;
	bool _savedMoveSpeeds;
	float _savedWalkSpeed;
	float _savedRunSpeed;
	float _jetpackU;
	bool _wasGrounded;
	bool _drivingVelocity;

	// Owner-local camera override state.
	readonly HaloObserver _overrideObserver = new();
	readonly HaloObserver.Command _overridePending = new();
	float _lastOverrideCamera = -1f;
	bool _forcedThirdPerson;

	// Shared visuals, third-person body pose & audio state (all non-headless machines).
	GameObject _stowedPack;
	SkinnedModelRenderer _stowedPackRenderer;
	int _stowedPackKind = -1;
	float _jetpackPackOpen;
	HaloBodyPose _abilityBody;
	bool _abilityBodyTried;
	bool _abilityBodyElite;
	SkinnedModelRenderer _abilityBodyPosed;
	readonly List<GameObject> _activeEffects = new();
	Gen3SoundPlayer.ActiveLoop _activeLoopSound;
	PointLight _activeLight;

	public static ReachArmorAbilityController For( GameObject go ) =>
		go.IsValid() ? go.GetComponentInParent<ReachArmorAbilityController>( true ) : null;

	public static ReachArmorAbilityController For( PlayerController player ) =>
		player.IsValid() ? player.GameObject.Components.Get<ReachArmorAbilityController>( FindMode.EverythingInSelf ) : null;

	public static ReachArmorAbilityController Ensure( PlayerController player )
	{
		if ( !player.IsValid() ) return null;
		return For( player ) ?? player.GameObject.AddComponent<ReachArmorAbilityController>();
	}

	public static bool SuppressesWeapons( PlayerController player )
	{
		var c = For( player );
		if ( c is null || !c.IsRunningPhase || c.Definition is not { } def ) return false;
		return def.HasFlag( ReachEquipmentFlags.HidesWeaponOnActivation )
			|| (c.AbilityKind == ReachArmorAbilityKind.Evade && c.IsActivePhase);
	}

	public static bool HidesWeapon( PlayerController player )
	{
		var c = For( player );
		if ( c is null || !c.IsRunningPhase || c.Definition is not { } def ) return false;
		return def.HasFlag( ReachEquipmentFlags.HidesWeaponOnActivation );
	}

	public static bool HidesReticule( PlayerController player )
	{
		var c = For( player );
		if ( c is null || !c.IsRunningPhase || c.Definition is not { } def ) return false;
		return def.HasFlag( ReachEquipmentFlags.HideReticuleWhileActive );
	}

	// True when a Reach ability should drive the player's third-person skeleton directly instead of a non-Reach weapon.
	public static bool DrivesBodyDirectly( PlayerController player, string weaponGameIdent )
	{
		var c = For( player );
		return c is not null && c.WantsBodyPose
			&& !string.Equals( weaponGameIdent, "haloreach", StringComparison.OrdinalIgnoreCase );
	}

	// Builds the third-person Spartan/Elite animation state for the currently active Reach armor ability.
	public bool TryGetBodyAnimation( out SpartanAnimation.AbilityInput ability, out Rotation? rootRotationOverride )
	{
		ability = default;
		rootRotationOverride = null;
		if ( !WantsBodyPose || Definition is not { } def ) return false;

		switch ( AbilityKind )
		{
			case ReachArmorAbilityKind.ArmorLock:
			case ReachArmorAbilityKind.DropShield:
				ability = new SpartanAnimation.AbilityInput(
					SpartanAnimation.AbilityAnimationKind.ClipSequence,
					ActivationId: ActivationCounter,
					EnterLabel: def.ActivationAnimation,
					ActiveLabel: def.ActiveAnimation,
					ExitLabel: def.DeactivateAnimation,
					Entering: Phase == ReachAbilityPhase.Warmup,
					Active: Phase == ReachAbilityPhase.Active,
					Exiting: Phase == ReachAbilityPhase.Deactivating,
					FullBody: true );
				return true;

			case ReachArmorAbilityKind.Evade:
				ability = new SpartanAnimation.AbilityInput(
					SpartanAnimation.AbilityAnimationKind.Evade,
					ActivationId: ActivationCounter,
					ActiveLabel: CurrentDiveLabel( def ),
					Active: true,
					ElapsedSeconds: EvadeElapsed,
					FullBody: true );
				rootRotationOverride = Rotation.FromYaw( EvadeYaw );
				return true;

			case ReachArmorAbilityKind.Jetpack:
				ability = new SpartanAnimation.AbilityInput(
					SpartanAnimation.AbilityAnimationKind.Jetpack,
					ActivationId: ActivationCounter,
					Mode: _player?.IsDucking == true ? "flight_crouch" : "flight",
					EnterLabel: "takeoff",
					ActiveLabel: "idle",
					Entering: ActivatedGrounded,
					Active: true,
					FullBody: true );
				return true;

			case ReachArmorAbilityKind.Sprint:
				ability = new SpartanAnimation.AbilityInput(
					SpartanAnimation.AbilityAnimationKind.Sprint,
					ActivationId: ActivationCounter,
					Mode: !string.IsNullOrEmpty( Catalog?.Sprint?.Stance ) ? Catalog.Sprint.Stance : "sprint",
					ActiveLabel: "move_front_fast",
					Active: true,
					FullBody: false );
				return true;

			default:
				return false;
		}
	}

	string CurrentDiveLabel( ReachEquipmentDefinition def )
	{
		var sm = def?.SpecialMove;
		var name = EvadeDirection switch
		{
			1 => sm?.Backward,
			2 => sm?.Left,
			3 => sm?.Right,
			_ => sm?.Forward,
		};
		return !string.IsNullOrEmpty( name ) ? name : EvadeDirection switch
		{
			1 => "dive_back",
			2 => "dive_left",
			3 => "dive_right",
			_ => "dive_front",
		};
	}

	public static bool IsInvulnerable( GameObject go )
	{
		var c = For( go );
		return c is not null && c.HasAbility && c.AbilityKind == ReachArmorAbilityKind.ArmorLock
			&& c.Phase is ReachAbilityPhase.Warmup or ReachAbilityPhase.Active;
	}

	public static bool BlocksTracking( GameObject go )
	{
		var c = For( go );
		return c is not null && c.IsActivePhase && c.Definition?.HasFlag( ReachEquipmentFlags.BlocksTrackingWhileActive ) == true;
	}

	// Host: intercepts incoming Halo weapon, melee or explosion damage against an Armor-Locked player and reflects melee strikes.
	public static bool HandleIncomingDamage( GameObject target, GameObject attacker, string kind, Vector3 point, Vector3 direction )
	{
		var c = For( target );
		if ( c is null || !IsInvulnerable( target ) ) return false;
		if ( Networking.IsHost && string.Equals( kind, "melee", StringComparison.OrdinalIgnoreCase ) && attacker.IsValid() && attacker != c.GameObject )
			c.ReflectMeleeTo( attacker, point );
		return true;
	}

	// Host: intercepts vehicle ramming against an Armor-Locked player, negating splatter and applying cddf:armor_lock collision damage to the vehicle.
	public static bool HandleVehicleImpact( GameObject target, HavokVehicle vehicle, float impulse )
	{
		var c = For( target );
		if ( c is null || !IsInvulnerable( target ) || !vehicle.IsValid() ) return false;
		if ( Networking.IsHost && c.Definition?.Invincibility?.OverrideCollisionDamage is { } cddf && vehicle.Definition is { } def )
		{
			var scaledImpact = impulse * cddf.AbsoluteScale;
			var amount = global::Blam.Vehicles.VehicleCollisionDamage.ImpactAmount( scaledImpact, def.CollisionDamage );
			if ( amount > 0f && def.DamageInfo is { MaximumVitality: > 0f } info )
			{
				var points = global::Blam.Vehicles.VehicleCollisionDamage.ImpactPoints( amount, vehicle.Vitality * info.MaximumVitality, def.CollisionDamageUpperBound );
				if ( points > 0f )
					vehicle.ApplyHaloDamage( points, false, c.GameObject );
			}
		}
		return true;
	}

	// Owner: notifies the host of weapon fire, melee or grenade events so Sprint cancels and Active Camo dings even for battery weapons.
	public static void NotifyCombatAction( PlayerController player, bool fired = false, bool melee = false, bool grenade = false )
	{
		var c = For( player );
		if ( c is null || !c.HasAbility || !c.IsActivePhase ) return;
		if ( !fired && !melee && !grenade ) return;
		if ( Networking.IsHost )
		{
			c._combatFired |= fired;
			c._combatMelee |= melee;
			c._combatGrenade |= grenade;
		}
		else if ( !player.IsProxy )
		{
			c.HostNotifyCombatAction( fired, melee, grenade );
		}
	}

	[Rpc.Host]
	void HostNotifyCombatAction( bool fired, bool melee, bool grenade )
	{
		if ( Rpc.Caller != Network.Owner && !(Rpc.Caller?.IsHost ?? true) ) return;
		_combatFired |= fired;
		_combatMelee |= melee;
		_combatGrenade |= grenade;
	}

	public void OnAbilityChanged( int oldValue, int newValue )
	{
		RebuildStowedPack();
		if ( newValue < 0 )
		{
			CleanupActiveVisuals();
			ReleaseAbilityBody();
			ReleaseCameraOverride();
			RestoreMoveSpeeds();
			ReleaseDrivenMove();
			SetExternalCamo( 0f );
		}
	}

	public void OnPhaseChanged( int oldValue, int newValue )
	{
		var next = (ReachAbilityPhase)newValue;
		if ( next == ReachAbilityPhase.Active )
			StartActiveVisuals();
		else if ( next == ReachAbilityPhase.Idle )
		{
			CleanupActiveVisuals();
			ReleaseCameraOverride();
			SetExternalCamo( 0f );
		}
		else if ( next == ReachAbilityPhase.Deactivating )
		{
			CleanupActiveVisuals();
		}
	}

	// Host: equips a Reach armor ability on this player.
	public void Equip( string gameIdent, ReachArmorAbilityKind kind, ReachArmorAbilityItem item )
	{
		if ( !Networking.IsHost ) return;
		ForceResetHost();
		GameIdent = gameIdent;
		_equippedItem = item;
		AbilityKindValue = (int)kind;
		_state.Reset( 1f );
		SyncStateFromHost();
	}

	// Host: detaches the current armor ability when dropped or destroyed.
	public void Unequip( ReachArmorAbilityItem item )
	{
		if ( !Networking.IsHost ) return;
		if ( _equippedItem.IsValid() && item.IsValid() && _equippedItem != item ) return;
		ForceResetHost();
		_equippedItem = null;
		AbilityKindValue = -1;
		SyncStateFromHost();
	}

	internal void FeedSlotInput( bool pressed, bool held )
	{
		if ( pressed ) _slotPressed = true;
		if ( held ) _slotHeld = true;
	}

	protected override void OnAwake()
	{
		_player = Components.Get<PlayerController>();
	}

	protected override void OnStart()
	{
		_player ??= Components.Get<PlayerController>();
		if ( HasAbility )
		{
			RebuildStowedPack();
			if ( IsActivePhase ) StartActiveVisuals();
		}
	}

	protected override void OnDisabled()
	{
		CleanupActiveVisuals();
		DestroyStowedPack();
		ReleaseAbilityBody();
		ReleaseCameraOverride();
		RestoreMoveSpeeds();
		ReleaseDrivenMove();
		SetExternalCamo( 0f );
	}

	protected override void OnDestroy()
	{
		CleanupActiveVisuals();
		DestroyStowedPack();
		ReleaseAbilityBody();
		ReleaseCameraOverride();
		RestoreMoveSpeeds();
		ReleaseDrivenMove();
		SetExternalCamo( 0f );
	}

	// Local input sampling, third-person camera flag sync, direct ability body posing and HUD upkeep.
	protected override void OnUpdate()
	{
		_player ??= Components.Get<PlayerController>();
		if ( !_player.IsValid() ) return;

		if ( !_player.IsProxy )
		{
			if ( WantsThirdPersonCamera )
			{
				if ( !_player.ThirdPerson )
				{
					_player.ThirdPerson = true;
					_forcedThirdPerson = true;
				}
			}
			else if ( _forcedThirdPerson )
			{
				ReleaseCameraOverride();
			}
		}

		if ( !Application.IsHeadless )
		{
			UpdateDirectAbilityBodyPose();
			UpdateStowedPackTransform();
			UpdateActiveAudioAndVisuals();
			if ( !_player.IsProxy && HasAbility )
			{
				ReachArmorAbilityHud.Ensure( Scene );
				global::Gen3.UI.Gen3WeaponHud.Ensure( Scene );
			}
		}

		if ( !_player.IsProxy && HasAbility && Game.IsPlaying && !Scene.IsEditor )
			SampleLocalInput();
	}

	void SampleLocalInput()
	{
		var runPressed = Input.Pressed( "run" );
		var runHeld = Input.Down( "run" );
		var pressed = runPressed || _slotPressed;
		var held = runHeld || _slotHeld;
		var activeItem = _player.GameObject.GetComponentInChildren<BaseInventoryComponent>()?.ActiveItem;
		var firing = Input.Down( "attack1" ) && activeItem is not ReachArmorAbilityItem;
		_slotPressed = false;
		_slotHeld = false;

		if ( pressed || held != _lastSentHeld || firing != _lastSentFiring )
		{
			_lastSentHeld = held;
			_lastSentFiring = firing;
			var evadeDir = ChooseEvadeDirection( Input.AnalogMove );
			var eye = _player.EyeTransform;
			HostReceiveInput( pressed, held, firing, evadeDir, _player.EyeAngles.yaw, eye.Position, eye.Forward );
		}
	}

	static int ChooseEvadeDirection( Vector3 analogMove )
	{
		if ( analogMove.LengthSquared < 0.04f ) return 0;
		if ( MathF.Abs( analogMove.x ) >= MathF.Abs( analogMove.y ) )
			return analogMove.x >= 0f ? 0 : 1;
		return analogMove.y >= 0f ? 2 : 3;
	}

	[Rpc.Host]
	void HostReceiveInput( bool pressed, bool held, bool firing, int evadeDir, float eyeYaw, Vector3 eyePos, Vector3 eyeForward )
	{
		if ( Rpc.Caller != Network.Owner && !(Rpc.Caller?.IsHost ?? true) ) return;
		if ( pressed ) _inputPressed = true;
		_inputHeld = held;
		_inputFiring = firing;
		_inputEvadeDir = Math.Clamp( evadeDir, 0, 3 );
		_inputEyeYaw = eyeYaw;
		_inputEyePos = eyePos;
		if ( eyeForward.LengthSquared > 1e-4f ) _inputEyeForward = eyeForward.Normal;
	}

	protected override void OnFixedUpdate()
	{
		if ( !Game.IsPlaying || Scene.IsEditor ) return;
		_player ??= Components.Get<PlayerController>();
		if ( !_player.IsValid() ) return;

		if ( Networking.IsHost )
			TickHost( Time.Delta );

		if ( !_player.IsProxy )
			TickLocalMovement( Time.Delta );
	}

	void TickHost( float dt )
	{
		if ( !HasAbility )
			return;

		var health = HaloPlayerVitals.GetHealth( _player );
		var armour = HaloPlayerVitals.GetArmour( _player );
		if ( health <= 0f )
		{
			ForceResetHost();
			SyncStateFromHost();
			return;
		}

		var def = Definition;
		if ( def is null ) return;

		if ( !_vitalsTracked )
		{
			_trackedHealth = health;
			_trackedArmour = armour;
			_vitalsTracked = true;
		}

		// Armor Lock invulnerability backstop for non-Halo Sandbox damage chips.
		if ( AbilityKind == ReachArmorAbilityKind.ArmorLock && Phase is ReachAbilityPhase.Warmup or ReachAbilityPhase.Active )
		{
			if ( health < _lockedHealth - 0.01f )
			{
				HaloPlayerVitals.TryHeal( _player, _lockedHealth - health );
				health = _lockedHealth;
			}
			if ( armour < _lockedArmour - 0.01f )
			{
				HaloPlayerVitals.TrySetArmour( _player, _lockedArmour );
				armour = _lockedArmour;
			}
		}

		TickPostLockShield( dt, ref armour );

		var healthDrop = MathF.Max( 0f, _trackedHealth - health );
		var armourDrop = MathF.Max( 0f, _trackedArmour - armour );
		var fired = DetectCombatFire() || _combatFired;
		var meleed = _combatMelee;
		var threwGrenade = _combatGrenade;
		_combatFired = false;
		_combatMelee = false;
		_combatGrenade = false;
		var horizSpeedWu = WorldUnits.ToWorldUnits( _player.Velocity.WithZ( 0f ).Length );

		// Cancel Sprint if player crouches or stops below WalkSpeed.
		var sprintStopped = false;
		if ( AbilityKind == ReachArmorAbilityKind.Sprint && _state.Phase == ReachAbilityPhase.Active )
		{
			var stopThreshold = Catalog?.Sprint is { } sp ? MathF.Max( sp.MinMomentumVelocity, sp.WalkSpeed ) : 0f;
			if ( _player.IsDucking )
			{
				sprintStopped = true;
			}
			else if ( stopThreshold > 0f && horizSpeedWu < stopThreshold )
			{
				_sprintIdleTime += dt;
				if ( _sprintIdleTime >= 0.25f ) sprintStopped = true;
			}
			else
			{
				_sprintIdleTime = 0f;
			}
		}

		// Advance Evade timer to detect dive completion.
		if ( AbilityKind == ReachArmorAbilityKind.Evade && _state.Phase == ReachAbilityPhase.Active )
		{
			EvadeElapsed += dt;
			var track = CurrentDiveTrack();
			var dur = track?.DurationSeconds ?? 0f;
			if ( dur > 0f && EvadeElapsed >= dur )
				_instantDone = true;
		}

		var ignoreRelease = AbilityKind is ReachArmorAbilityKind.Hologram or ReachArmorAbilityKind.DropShield or ReachArmorAbilityKind.Evade;
		var deactivateDuration = !string.IsNullOrEmpty( def.DeactivateAnimation )
			&& Catalog?.AnimationDurations.TryGetValue( def.DeactivateAnimation, out var dDur ) == true
			? dDur : 0f;

		var stepInput = new ReachAbilityStepInput(
			Dt: dt,
			Pressed: _inputPressed,
			Held: _inputHeld,
			Grounded: _player.IsOnGround,
			InVehicle: _player.IsSeated,
			StandingOnBiped: IsStandingOnBiped(),
			HorizontalSpeedWu: horizSpeedWu,
			CombatCancelFired: fired,
			CombatCancelMelee: meleed,
			CombatCancelGrenade: threwGrenade,
			AbilityFinished: _instantDone || sprintStopped,
			IgnoreRelease: ignoreRelease,
			DeactivateDuration: deactivateDuration );
		_inputPressed = false;

		var result = _state.Step( def, stepInput );

		if ( result.Blocked )
		{
			if ( !string.IsNullOrEmpty( def.DisabledSoundTag ) )
				BroadcastSound( GameIdent, def.DisabledSoundTag, _player.WorldPosition, _player.GameObject );
		}

		if ( result.WarmupStarted )
		{
			_instantDone = false;
			ActivationCounter++;
			ActivatedGrounded = _player.IsOnGround;
			if ( def.HasFlag( ReachEquipmentFlags.DropsSupportWeaponsOnActivation ) )
				DropSupportWeaponHost();
			if ( !string.IsNullOrEmpty( def.ActivateEffectTag ) )
				BroadcastEffect( GameIdent, def.ActivateEffectTag, _player.WorldPosition, _player.WorldRotation, _player.GameObject );
			if ( AbilityKind == ReachArmorAbilityKind.ArmorLock )
				EnterArmorLockHost( health, armour );
		}

		if ( result.Activated )
		{
			_instantDone = false;
			_sprintIdleTime = 0f;
			if ( def.WarmupTime <= 0f )
			{
				ActivationCounter++;
				ActivatedGrounded = _player.IsOnGround;
				if ( def.HasFlag( ReachEquipmentFlags.DropsSupportWeaponsOnActivation ) )
					DropSupportWeaponHost();
				if ( !string.IsNullOrEmpty( def.ActivateEffectTag ) )
					BroadcastEffect( GameIdent, def.ActivateEffectTag, _player.WorldPosition, _player.WorldRotation, _player.GameObject );
			}
			OnAbilityActivatedHost( def, health, armour );
		}

		if ( _state.Phase == ReachAbilityPhase.Active )
		{
			if ( AbilityKind == ReachArmorAbilityKind.ActiveCamo )
				TickActiveCamoHost( def, dt, horizSpeedWu, fired || healthDrop > 0.1f || armourDrop > 0.1f, meleed, threwGrenade );
		}
		else if ( CamoLevel > 0f )
		{
			var interp = Catalog?.ActiveCamo?.ForTrait( def.PlayerTraitField?.ActiveCamoTrait ?? 4 )?.InterpTime ?? 1f;
			CamoLevel = MathF.Max( 0f, CamoLevel - (interp > 0f ? dt / interp : dt) );
			JammerArmed = false;
			_camoArmTimer = 0f;
		}

		if ( result.Deactivated )
		{
			if ( !string.IsNullOrEmpty( def.DeactivationEffectTag ) )
				BroadcastEffect( GameIdent, def.DeactivationEffectTag, _player.WorldPosition, _player.WorldRotation, _player.GameObject );
			if ( AbilityKind == ReachArmorAbilityKind.ArmorLock )
				ExitArmorLockHost( def, result.EnergyBurned, result.TriggeredThreshold );
		}

		_trackedHealth = HaloPlayerVitals.GetHealth( _player );
		_trackedArmour = HaloPlayerVitals.GetArmour( _player );
		SyncStateFromHost();
	}

	void DropSupportWeaponHost()
	{
		if ( _player.GameObject.GetComponentInChildren<BaseInventoryComponent>() is { IsValid: true, ActiveItem: Gen3Weapon { IsSupportWeapon: true } support } inv )
			inv.Drop( support );
	}

	void EnterArmorLockHost( float health, float armour )
	{
		_lockedHealth = health;
		_lockedArmour = armour;
		Gen3Shots.Get( Scene )?.DetachFrom( GameObject );
	}

	void OnAbilityActivatedHost( ReachEquipmentDefinition def, float health, float armour )
	{
		switch ( AbilityKind )
		{
			case ReachArmorAbilityKind.ArmorLock:
				EnterArmorLockHost( health, armour );
				break;

			case ReachArmorAbilityKind.ActiveCamo:
				_camoArmTimer = 0f;
				JammerArmed = false;
				break;

			case ReachArmorAbilityKind.Hologram:
			{
				var dest = ComputeHologramDestination();
				ReachHologramDecoy.Spawn( Scene, GameIdent, _player, dest );
				_instantDone = true;
				break;
			}

			case ReachArmorAbilityKind.DropShield:
			{
				var zOff = def.Spawner is not null ? WorldUnits.ToInches( def.Spawner.SpawnZOffset ) : 0f;
				ReachDropShieldDome.Spawn( Scene, GameIdent, _player.WorldPosition + Vector3.Up * zOff, Rotation.FromYaw( _inputEyeYaw ) );
				_instantDone = true;
				break;
			}

			case ReachArmorAbilityKind.Evade:
				EvadeDirection = _inputEvadeDir;
				EvadeYaw = _inputEyeYaw;
				EvadeElapsed = 0f;
				Gen3Shots.Get( Scene )?.BreakTrackingOn( GameObject );
				break;
		}
	}

	void ExitArmorLockHost( ReachEquipmentDefinition def, float energyBurned, ReachInvincibilityThreshold threshold )
	{
		if ( threshold is not null && !string.IsNullOrEmpty( threshold.EffectTag ) )
		{
			BroadcastEffect( GameIdent, threshold.EffectTag, _player.WorldPosition + Vector3.Up * 36f, _player.WorldRotation, _player.GameObject );
			if ( threshold.Damage is { } dmg )
				ApplyArmorLockEmp( dmg );
		}

		var inv = def.Invincibility;
		var post = Catalog?.ArmorLockPostShield;
		if ( inv is not null && !inv.PostShieldFunction.IsEmpty && post is { Vitality: > 0f } )
		{
			var level = Math.Clamp( inv.PostShieldFunction.Evaluate( energyBurned ), 0f, 1f );
			if ( level > 0.01f )
			{
				_postShieldPeak = post.Vitality * level;
				_postShieldPreDecay = post.PreDecayTime;
				_postShieldDecay = post.DecayTime;
				_postShieldTimer = 0f;
				_postShieldLastApplied = _postShieldPeak;
				var armour = HaloPlayerVitals.GetArmour( _player );
				HaloPlayerVitals.TrySetArmour( _player, MathF.Max( armour, _postShieldPeak ) );
			}
		}
	}

	void TickPostLockShield( float dt, ref float armour )
	{
		if ( !(_postShieldPeak > 0f) ) return;
		_postShieldTimer += dt;
		if ( _postShieldTimer <= _postShieldPreDecay ) return;

		var decayElapsed = _postShieldTimer - _postShieldPreDecay;
		var target = _postShieldDecay > 0f
			? _postShieldPeak * Math.Clamp( 1f - decayElapsed / _postShieldDecay, 0f, 1f )
			: 0f;

		var delta = _postShieldLastApplied - target;
		if ( delta > 0f && armour > 0f )
		{
			armour = MathF.Max( 0f, armour - delta );
			HaloPlayerVitals.TrySetArmour( _player, armour );
		}
		_postShieldLastApplied = target;
		if ( target <= 0.01f )
			_postShieldPeak = 0f;
	}

	void ApplyArmorLockEmp( ReachDamageEffectSummary dmg )
	{
		var radiusWu = dmg.EmpRadius > 0f ? dmg.EmpRadius : dmg.RadiusMax;
		if ( !(radiusWu > 0f) ) return;
		var radius = WorldUnits.ToInches( radiusWu );
		var radiusSq = radius * radius;
		var epicenter = _player.WorldPosition + Vector3.Up * 36f;

		if ( !string.IsNullOrEmpty( dmg.SoundTag ) )
			BroadcastSound( GameIdent, dmg.SoundTag, epicenter, null );

		// EMP drains enemy shields/armour and stalls vehicles; never damages unshielded body health.
		foreach ( var other in Scene.GetAllComponents<PlayerController>() )
		{
			if ( !other.IsValid() || !other.Active || other.Health <= 0f ) continue;
			if ( dmg.DoesNotHurtOwner && other == _player ) continue;
			if ( IsInvulnerable( other.GameObject ) ) continue;
			var center = other.WorldPosition + Vector3.Up * 36f;
			if ( center.DistanceSquared( epicenter ) > radiusSq || !HasSight( epicenter, center, other.GameObject ) ) continue;

			other.GameObject.Components.Get<HaloPowerupEffects>()?.DrainOvershield( HaloPowerupEffects.OvershieldChargeMax );
			if ( HaloPlayerVitals.GetArmour( other ) > 0f )
				HaloPlayerVitals.TrySetArmour( other, 0f );

			if ( dmg.InstantaneousAcceleration > 0f )
			{
				var dir = (center - epicenter).LengthSquared > 1e-4f ? (center - epicenter).Normal : Vector3.Up;
				HaloPush.Host( other.GameObject, center, HaloPush.Velocity( HaloPush.Tip( dir, 0.25f ), dmg.InstantaneousAcceleration ), byMass: true );
			}
		}

		foreach ( var vehicle in Scene.GetAllComponents<HaloVehicle>() )
		{
			if ( !vehicle.IsValid() || !vehicle.Active ) continue;
			var vPos = vehicle.WorldPosition + Vector3.Up * 24f;
			if ( vPos.DistanceSquared( epicenter ) <= radiusSq && HasSight( epicenter, vPos, vehicle.GameObject ) )
				Halo3VehicleEmp.Apply( vehicle, 3.5f );
		}

		foreach ( var vehicle in Scene.GetAllComponents<HavokVehicle>() )
		{
			if ( !vehicle.IsValid() || !vehicle.Active ) continue;
			var vPos = vehicle.WorldPosition + Vector3.Up * 24f;
			if ( vPos.DistanceSquared( epicenter ) <= radiusSq && HasSight( epicenter, vPos, vehicle.GameObject ) )
				Halo3VehicleEmp.Apply( vehicle, 3.5f );
		}
	}

	void ReflectMeleeTo( GameObject attacker, Vector3 point )
	{
		var reflect = Definition?.Invincibility?.PlayerMeleeReflect;
		if ( reflect is null ) return;

		if ( attacker.GetComponentInParent<PlayerController>() is { IsValid: true } enemy )
		{
			// player_armor_lockup_melee_reflect has OnlyHurtsShields: drain shield/armour only, never body health.
			var damage = reflect.DamageLower > 0f ? reflect.DamageLower : reflect.DamageUpperMax;
			if ( reflect.OnlyHurtsShields )
			{
				var armour = HaloPlayerVitals.GetArmour( enemy );
				if ( armour > 0f )
					HaloPlayerVitals.TrySetArmour( enemy, MathF.Max( 0f, armour - damage ) );
				enemy.GameObject.Components.Get<HaloPowerupEffects>()?.DrainOvershield( damage );
			}
			else
			{
				var info = new DamageInfo( damage, GameObject, GameObject ) { Position = point, Origin = WorldPosition + Vector3.Up * 36f };
				enemy.GameObject.GetComponentInParent<Component.IDamageable>()?.OnDamage( info );
			}

			var pushDir = (enemy.WorldPosition - WorldPosition).WithZ( 0.2f );
			var pushWu = reflect.InstantaneousAcceleration > 0f ? reflect.InstantaneousAcceleration : reflect.Stun;
			if ( pushDir.LengthSquared > 1e-4f && pushWu > 0f )
				HaloPush.Host( enemy.GameObject, enemy.WorldPosition + Vector3.Up * 36f, HaloPush.Velocity( pushDir.Normal, pushWu ), byMass: true );
		}
	}

	void TickActiveCamoHost( ReachEquipmentDefinition def, float dt, float horizSpeedWu, bool firedOrDamaged, bool meleed, bool threwGrenade )
	{
		var camoGlobals = Catalog?.ActiveCamo;
		var trait = def.PlayerTraitField?.ActiveCamoTrait ?? 4;
		var level = camoGlobals?.ForTrait( trait );
		if ( camoGlobals is null || level is null ) return;

		if ( meleed || threwGrenade || firedOrDamaged )
		{
			var penalty = meleed ? level.MeleePenalty
				: threwGrenade ? level.GrenadePenalty
				: MathF.Max( level.MeleePenalty, level.GrenadePenalty );
			CamoLevel = MathF.Max( level.MinDinged, CamoLevel - penalty );
		}
		else
		{
			var speedRef = camoGlobals.BipedSpeedReference > 0f ? camoGlobals.BipedSpeedReference : 1f;
			var target = !level.SpeedToMaxCamo.IsEmpty
				? level.SpeedToMaxCamo.Evaluate( Math.Clamp( horizSpeedWu / speedRef, 0f, 1f ) )
				: 1f;
			var rate = level.InterpTime > 0f ? dt / level.InterpTime : 1f;
			CamoLevel = CamoLevel < target
				? MathF.Min( target, CamoLevel + rate )
				: MathF.Max( target, CamoLevel - rate );
		}

		if ( def.MotionTrackerNoise is { } noise )
		{
			_camoArmTimer += dt;
			JammerArmed = _camoArmTimer >= noise.ArmTime;
		}
	}

	Vector3 ComputeHologramDestination()
	{
		var eyePos = _inputEyePos != Vector3.Zero ? _inputEyePos : _player.EyeTransform.Position;
		var eyeFwd = _inputEyeForward.LengthSquared > 1e-4f ? _inputEyeForward.Normal : _player.EyeTransform.Forward;
		// Standard MP raycast horizon (25 wu) when aiming at open sky or distant geometry.
		var maxDist = WorldUnits.ToInches( 25f );
		var tr = Scene.Trace.Ray( eyePos, eyePos + eyeFwd * maxDist )
			.WithoutTags( SightSkip )
			.IgnoreGameObjectHierarchy( GameObject )
			.Run();
		var end = tr.Hit ? tr.HitPosition : eyePos + eyeFwd.WithZ( 0f ).Normal * WorldUnits.ToInches( 12f );
		var down = Scene.Trace.Ray( end + Vector3.Up * 24f, end + Vector3.Down * 256f )
			.WithoutTags( SightSkip )
			.IgnoreGameObjectHierarchy( GameObject )
			.Run();
		return down.Hit ? down.HitPosition : end;
	}

	bool IsStandingOnBiped()
	{
		var tr = Scene.Trace.Ray( _player.WorldPosition + Vector3.Up * 6f, _player.WorldPosition + Vector3.Down * 12f )
			.IgnoreGameObjectHierarchy( GameObject )
			.Run();
		return tr.Hit && (tr.GameObject?.GetComponentInParent<PlayerController>() is not null
			|| tr.GameObject?.GetComponentInParent<Sandbox.Npcs.BaseNpc>() is not null);
	}

	bool DetectCombatFire()
	{
		var active = _player.GameObject.GetComponentInChildren<BaseInventoryComponent>()?.ActiveItem;
		if ( !active.IsValid() || active is ReachArmorAbilityItem )
		{
			_trackedWeapon = null;
			_trackedClip = -1;
			return false;
		}

		var fired = false;
		if ( active is BaseCombatWeapon weapon )
		{
			if ( _trackedWeapon == active && _trackedClip > 0 && weapon.Clip1 < _trackedClip )
				fired = true;
			_trackedClip = weapon.Clip1;
		}
		_trackedWeapon = active;

		if ( fired ) return true;
		if ( _inputFiring ) return true;
		if ( !_player.IsProxy && Input.Down( "attack1" ) ) return true;
		return false;
	}

	void ForceResetHost()
	{
		if ( Definition is { } def )
			_state.ForceDeactivate( def, 0f, out _, out _ );
		else
			_state.Reset( 1f );
		_inputPressed = false;
		_inputHeld = false;
		_inputFiring = false;
		_instantDone = false;
		_sprintIdleTime = 0f;
		_postShieldPeak = 0f;
		_camoArmTimer = 0f;
		CamoLevel = 0f;
		JammerArmed = false;
		EvadeElapsed = 0f;
	}

	void SyncStateFromHost()
	{
		PhaseValue = (int)_state.Phase;
		Energy = _state.Energy;
	}

	// Owner-local movement physics for Sprint, Jetpack, Armor Lock, Drop Shield and Evade.
	void TickLocalMovement( float dt )
	{
		var def = Definition;
		if ( def is null || _player.Health <= 0f || _player.IsSeated )
		{
			RestoreMoveSpeeds();
			ReleaseDrivenMove();
			_jetpackU = 0f;
			_wasGrounded = _player.IsOnGround;
			return;
		}

		// 1. Sprint: speed ramp/decay from matg PlayerInformation[0].
		if ( AbilityKind == ReachArmorAbilityKind.Sprint && Catalog?.Sprint is { } sprint )
		{
			if ( !_savedMoveSpeeds )
			{
				_savedWalkSpeed = _player.WalkSpeed;
				_savedRunSpeed = _player.RunSpeed;
				_savedMoveSpeeds = true;
			}

			if ( IsActivePhase && Input.AnalogMove.x > 0.3f )
			{
				var rampRate = sprint.SecondsToFullSpeed > 0f ? dt / sprint.SecondsToFullSpeed : 1f;
				_sprintFactor = MathF.Min( 1f, _sprintFactor + rampRate );
			}
			else if ( _sprintFactor > 0f )
			{
				var decayRate = sprint.DecayRate > 0f ? sprint.DecayRate * dt : dt;
				_sprintFactor = MathF.Max( 0f, _sprintFactor - decayRate );
			}

			if ( _sprintFactor > 0.001f )
			{
				var target = MathX.Lerp( _savedRunSpeed, _savedRunSpeed * sprint.FullSpeedMultiplier, _sprintFactor );
				_player.WalkSpeed = target;
				_player.RunSpeed = target;
			}
			else
			{
				RestoreMoveSpeeds();
			}
		}
		else if ( _savedMoveSpeeds )
		{
			RestoreMoveSpeeds();
		}

		// 2. Jetpack: vertical thrust from ThrustToAcceleration cubic curve, scaled to s&box gravity via HaloUnits.GravityPerSecond.
		if ( AbilityKind == ReachArmorAbilityKind.Jetpack && def.Jetpack is { } jp && _player.Body.IsValid() )
		{
			if ( IsActivePhase )
			{
				var attack = jp.ThrustAttackTime > 0f ? dt / jp.ThrustAttackTime : 1f;
				_jetpackU = MathF.Min( 1f, _jetpackU + attack );

				var thrustWuPerTick = jp.ThrustToAcceleration.Evaluate( _jetpackU );
				var sceneGravity = MathF.Abs( Scene.PhysicsWorld.Gravity.z );
				var accel = (thrustWuPerTick * WorldUnits.TicksPerSecond / HaloUnits.GravityPerSecond) * sceneGravity;

				var vel = _player.Body.Velocity;
				if ( vel.z < 0f && jp.NegativeVelocityAccelerationScale > 0f )
					accel *= jp.NegativeVelocityAccelerationScale;
				if ( _wasGrounded && jp.GroundedAccelerationMagnitude > 0f )
					accel *= jp.GroundedAccelerationMagnitude;

				_player.PreventGrounding( 0.15f );
				vel.z += accel * dt;
				_player.Body.Velocity = vel;
			}
			else if ( _jetpackU > 0f )
			{
				var decay = jp.ThrustDecayTime > 0f ? dt / jp.ThrustDecayTime : 1f;
				_jetpackU = MathF.Max( 0f, _jetpackU - decay );
			}
		}
		else
		{
			_jetpackU = 0f;
		}

		// 3. Armor Lock / Drop Shield movement lock & Evade root-motion velocity via HaloDrivenMove.
		if ( (AbilityKind == ReachArmorAbilityKind.ArmorLock && IsRunningPhase)
			|| (AbilityKind == ReachArmorAbilityKind.DropShield && IsRunningPhase) )
		{
			var move = HaloDrivenMove.For( _player );
			if ( move is not null )
			{
				move.PreserveGravity = false;
				move.Velocity = Vector3.Zero;
				_drivingVelocity = true;
			}
		}
		else if ( AbilityKind == ReachArmorAbilityKind.Evade && IsActivePhase && CurrentDiveTrack() is { } dive )
		{
			var move = HaloDrivenMove.For( _player );
			if ( move is not null )
			{
				var vWu = dive.SampleVelocityWuPerSec( EvadeElapsed );
				var local = new Vector3(
					WorldUnits.PerSecondToInchesPerSecond( vWu.X ),
					WorldUnits.PerSecondToInchesPerSecond( vWu.Y ),
					0f );
				var world = Rotation.FromYaw( EvadeYaw ) * local;
				move.PreserveGravity = true;
				move.Velocity = world;
				_drivingVelocity = true;
			}
		}
		else if ( _drivingVelocity )
		{
			ReleaseDrivenMove();
		}

		_wasGrounded = _player.IsOnGround;
	}

	ReachDiveTrack CurrentDiveTrack()
	{
		var sm = Definition?.SpecialMove;
		if ( sm is null || Catalog is null ) return null;
		var name = EvadeDirection switch
		{
			1 => sm.Backward,
			2 => sm.Left,
			3 => sm.Right,
			_ => sm.Forward,
		};
		return !string.IsNullOrEmpty( name ) && Catalog.DiveTracks.TryGetValue( name, out var track ) ? track : null;
	}

	void RestoreMoveSpeeds()
	{
		if ( !_savedMoveSpeeds ) return;
		if ( _player.IsValid() )
		{
			_player.WalkSpeed = _savedWalkSpeed;
			_player.RunSpeed = _savedRunSpeed;
		}
		_savedMoveSpeeds = false;
		_sprintFactor = 0f;
	}

	void ReleaseDrivenMove()
	{
		if ( !_drivingVelocity ) return;
		if ( _player.IsValid() && _player.GetComponent<HaloDrivenMove>( true ) is { } move )
			move.Velocity = null;
		_drivingVelocity = false;
	}

	// Look turn-rate clamp during Sprint (matg PlayerInformation TurnMultiplier & MaxLookYaw/PitchVelocityRad).
	void PlayerController.IEvents.OnEyeAngles( ref Angles angles )
	{
		if ( _player is null || _player.IsProxy || !HasAbility ) return;
		if ( AbilityKind == ReachArmorAbilityKind.Sprint && IsActivePhase && Catalog?.Sprint is { } sprint )
		{
			if ( sprint.TurnMultiplier > 0f )
				angles.yaw *= sprint.TurnMultiplier;
			var dt = MathF.Max( Time.Delta, 1e-4f );
			var maxYaw = sprint.MaxLookYawVelocityRad.RadianToDegree() * dt;
			var maxPitch = sprint.MaxLookPitchVelocityRad.RadianToDegree() * dt;
			if ( maxYaw > 0f ) angles.yaw = Math.Clamp( angles.yaw, -maxYaw, maxYaw );
			if ( maxPitch > 0f ) angles.pitch = Math.Clamp( angles.pitch, -maxPitch, maxPitch );
		}
	}

	// Override third-person camera for Armor Lock and Drop Shield from trak control points.

	int ICameraModifier.CameraOrder => 160;

	void ICameraModifier.ModifyCamera( CameraComponent camera, ref CameraView view )
	{
		if ( _player is null || _player.IsProxy || !WantsThirdPersonCamera )
		{
			ReleaseCameraOverride();
			return;
		}

		if ( !_player.ThirdPerson )
		{
			_player.ThirdPerson = true;
			_forcedThirdPerson = true;
		}

		if ( Definition?.OverrideCamera is not { TrackPoints.Count: >= 4 } cam )
		{
			_lastOverrideCamera = -1f;
			return;
		}

		// Clamp pitch to override_camera.pitch_range (Halo up-positive -> s&box down-positive).
		var eyes = _player.EyeAngles;
		var minDeg = cam.PitchMinRad.RadianToDegree();
		var maxDeg = cam.PitchMaxRad.RadianToDegree();
		if ( maxDeg > minDeg )
		{
			var clamped = Math.Clamp( eyes.pitch, -maxDeg, -minDeg );
			if ( clamped != eyes.pitch )
			{
				eyes.pitch = clamped;
				_player.EyeAngles = eyes;
			}
		}

		var dt = Time.Delta;
		var starting = _lastOverrideCamera < 0f || Time.Now - _lastOverrideCamera > 0.5f;
		var eyePos = _player.EyeTransform.Position;
		if ( starting )
		{
			_overrideObserver.Clear();
			_overridePending.Clear();
			_overridePending.Valid = true;
			_overridePending.FocusPosition = eyePos / HaloUnits.WorldScale;
			_overridePending.Forward = eyes.Forward;
			_overridePending.Up = eyes.ToRotation().Up;
			_overridePending.FocusDistance = 0f;
			_overridePending.Fov = view.FieldOfView.DegreeToRadian();
			_overrideObserver.Update( _overridePending, 0f, OverrideLevelTest );
		}
		_lastOverrideCamera = Time.Now;

		var yaw = eyes.yaw.DegreeToRadian();
		var pitch = Math.Clamp( -eyes.pitch.DegreeToRadian(), -MathF.PI / 2f, MathF.PI / 2f );
		var forward = new Vector3( MathF.Cos( yaw ) * MathF.Cos( pitch ), MathF.Sin( yaw ) * MathF.Cos( pitch ), MathF.Sin( pitch ) );
		var right = new Vector3( forward.y, -forward.x, 0f );
		right = right.Length > 0f ? right.Normal : new Vector3( 1f, 0f, 0f );
		var up = Vector3.Cross( right, forward );

		var track = SampleTrack( cam.TrackPoints, pitch );
		var depth = track.Length;

		_overridePending.Clear();
		_overridePending.Valid = true;
		_overridePending.FocusPosition = eyePos / HaloUnits.WorldScale;
		_overridePending.FocusOffset = new Vector3( depth * MathF.Cos( pitch ) + track.x, -track.y, depth * MathF.Sin( pitch ) + track.z );
		_overridePending.FocusDistance = MathF.Max( depth, 0.5f );
		_overridePending.Forward = forward;
		_overridePending.Up = up;
		_overridePending.FocusVelocity = Vector3.Zero;
		_overridePending.Fov = cam.OverrideFovRad > 0f ? cam.OverrideFovRad : view.FieldOfView.DegreeToRadian();
		if ( starting )
		{
			_overridePending.Timer = 0.25f;
			_overridePending.ForceTime = true;
		}

		_overrideObserver.Update( _overridePending, dt, OverrideLevelTest );
		view.Position = _overrideObserver.Position * HaloUnits.WorldScale;
		view.Rotation = Rotation.LookAt( _overrideObserver.ResultForward, _overrideObserver.ResultUp );
		camera.WorldPosition = view.Position;
		camera.WorldRotation = view.Rotation;
	}

	void ICameraModifier.PostCameraSetup( CameraComponent camera, in CameraView view ) { }

	void ReleaseCameraOverride()
	{
		_lastOverrideCamera = -1f;
		if ( _forcedThirdPerson && _player.IsValid() )
			_player.ThirdPerson = false;
		_forcedThirdPerson = false;
	}

	bool OverrideLevelTest( Vector3 from, Vector3 to, out float fraction )
	{
		var tr = Scene.Trace.Ray( from * HaloUnits.WorldScale, to * HaloUnits.WorldScale )
			.WithoutTags( "player", "trigger", "viewmodel", "firstperson", "projectile" )
			.IgnoreGameObjectHierarchy( GameObject )
			.Run();
		fraction = tr.Fraction;
		return tr.Hit;
	}

	static Vector3 SampleTrack( IReadOnlyList<System.Numerics.Vector3> points, float pitch )
	{
		var count = points.Count;
		var t = Math.Clamp( (pitch + MathF.PI * 0.5f) / MathF.PI, 0f, 1f );
		var frame = (int)((count - 1) * t);
		var index = Math.Clamp( frame - 1, 0, count - 4 );
		var h = 1f / (count - 1);
		var t0 = index * h;
		return new Vector3(
			NewtonCubic( points[index].X, points[index + 1].X, points[index + 2].X, points[index + 3].X, t0, h, t ),
			NewtonCubic( points[index].Y, points[index + 1].Y, points[index + 2].Y, points[index + 3].Y, t0, h, t ),
			NewtonCubic( points[index].Z, points[index + 1].Z, points[index + 2].Z, points[index + 3].Z, t0, h, t ) );
	}

	static float NewtonCubic( float f0, float f1, float f2, float f3, float t0, float h, float t )
	{
		f3 -= f2;
		f2 -= f1;
		f1 -= f0;
		f3 -= f2;
		f2 -= f1;
		return f0 + (t - t0) / h * (f1 + (t - (t0 + h)) * (f2 + (t - (t0 + 2 * h)) * (f3 - f2) / (3 * h)) / (2 * h));
	}

	// ---- Direct Third-Person Body Posing (when not holding a Reach Gen3Weapon) ----

	bool HasActiveReachGen3Weapon()
	{
		var active = _player?.GameObject.GetComponentInChildren<BaseInventoryComponent>()?.ActiveItem;
		return active is Gen3Weapon w && w.IsValid() && w.Active && !w.IsDropped
			&& string.Equals( w.GameIdent, "haloreach", StringComparison.OrdinalIgnoreCase );
	}

	void UpdateDirectAbilityBodyPose()
	{
		var renderer = _player?.Renderer;
		if ( !WantsBodyPose || !renderer.IsValid() || _player.IsSeated || _player.Health <= 0f || HasActiveReachGen3Weapon() )
		{
			ReleaseAbilityBody();
			return;
		}

		if ( !TryGetBodyAnimation( out var ability, out var rootRotOverride ) )
		{
			ReleaseAbilityBody();
			return;
		}

		var elite = HaloBodyPose.IsEliteModel( renderer.Model );
		if ( _abilityBodyTried && _abilityBody is not null && elite != _abilityBodyElite )
		{
			ReleaseAbilityBody();
			_abilityBody = null;
			_abilityBodyTried = false;
		}
		if ( !_abilityBodyTried )
		{
			_abilityBodyTried = true;
			_abilityBodyElite = elite;
			_abilityBody = HaloBodyPose.CreateGen3( GameIdent, renderer.Model );
		}
		if ( _abilityBody is null ) return;

		if ( _abilityBodyPosed.IsValid() && _abilityBodyPosed != renderer )
			_abilityBodyPosed.ClearPhysicsBones();

		var root = renderer.WorldTransform;
		if ( rootRotOverride is { } rot )
			root = root.WithRotation( rot );

		var yaw = ((_player.EyeAngles.yaw - root.Rotation.Yaw()) % 360f + 540f) % 360f - 180f;
		var local = root.Rotation.Inverse * _player.Velocity;
		var throttle = new Vector2( local.x, local.y ) / (2.25f * WorldUnits.WorldScale);
		if ( throttle.Length > 1f ) throttle = throttle.Normal;

		var input = new SpartanAnimation.Input(
			throttle,
			new Angles( _player.EyeAngles.pitch, yaw, 0f ),
			local / HaloUnits.WorldScale,
			!_player.IsOnGround,
			_player.IsDucking,
			null,
			false,
			null,
			false,
			ability );

		if ( _abilityBody.Apply( renderer, root, input, upperBody: !ability.FullBody ) )
			_abilityBodyPosed = renderer;
	}

	void ReleaseAbilityBody()
	{
		if ( _abilityBodyPosed.IsValid() )
			_abilityBodyPosed.ClearPhysicsBones();
		_abilityBodyPosed = null;
		_abilityBody?.Reset();
	}

	// ---- Stowed Pack Visual, Looping Effects & Audio ----

	void RebuildStowedPack()
	{
		if ( Application.IsHeadless ) return;
		if ( !HasAbility )
		{
			DestroyStowedPack();
			return;
		}
		if ( _stowedPack.IsValid() && _stowedPackKind == AbilityKindValue )
			return;

		DestroyStowedPack();
		var body = _player?.Renderer;
		if ( !body.IsValid() ) return;

		var def = Definition;
		var modelPath = !string.IsNullOrEmpty( def?.ModelTagPath )
			? $"mount://{GameIdent}/{def.ModelTagPath}.vmdl"
			: ReachArmorAbilityItem.DefaultPickupModel( AbilityKind, GameIdent );
		var model = HaloMountAssets.LoadModel( modelPath );
		if ( model is null ) return;

		_stowedPack = new GameObject( body.GameObject, true, "reach_stowed_pack" );
		_stowedPack.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		_stowedPack.Tags.Add( "firstperson-hidden" );
		var mr = _stowedPack.AddComponent<SkinnedModelRenderer>();
		mr.UseAnimGraph = false;
		mr.Model = model;
		mr.CreateAttachments = true;
		_stowedPackRenderer = mr;
		_jetpackPackOpen = 0f;
		var stowedScale = def?.MediumStowedScale is > 0f and var s ? s : 1f;
		_stowedPack.LocalScale = stowedScale;
		_stowedPackKind = AbilityKindValue;
	}

	void UpdateStowedPackTransform()
	{
		if ( !HasAbility ) return;
		if ( !_stowedPack.IsValid() ) RebuildStowedPack();
		if ( !_stowedPack.IsValid() || !_player.IsValid() || !_player.Renderer.IsValid() ) return;

		var body = _player.Renderer;
		var markerName = Definition?.UnitStowMarkerName;
		if ( !string.IsNullOrEmpty( markerName ) && body.GetAttachmentObject( markerName ) is { IsValid: true } marker )
		{
			_stowedPack.WorldTransform = marker.WorldTransform;
			return;
		}
		var isBackpack = string.Equals( markerName, "backpack", StringComparison.OrdinalIgnoreCase );
		if ( body.TryGetBoneTransform( "spine_2", out var spine ) )
		{
			var localOffset = isBackpack ? new Vector3( -7f, 0f, 3f ) : new Vector3( -7f, 0f, -6f );
			_stowedPack.WorldTransform = spine.ToWorld( new Transform( localOffset, Rotation.FromYaw( 180f ) ) );
		}
	}

	void DestroyStowedPack()
	{
		if ( _stowedPack.IsValid() ) _stowedPack.Destroy();
		_stowedPack = null;
		_stowedPackRenderer = null;
		_stowedPackKind = -1;
		_jetpackPackOpen = 0f;
	}

	void StartActiveVisuals()
	{
		if ( Application.IsHeadless || Definition is not { } def ) return;
		CleanupActiveVisuals();

		var parent = _stowedPack.IsValid() ? _stowedPack : GameObject;
		var pos = _player.IsValid() ? _player.WorldPosition + Vector3.Up * 36f : WorldPosition;

		if ( !string.IsNullOrEmpty( def.LoopingEffectTag ) )
		{
			var fx = HaloExplosiveBarrel.SpawnEffectPrefab( GameIdent, def.LoopingEffectTag, pos, WorldRotation, looping: true, muteSounds: false, parent: parent, owner: _player );
			if ( fx.IsValid() ) _activeEffects.Add( fx );
		}

		foreach ( var att in def.Attachments )
		{
			// Skip ground-only pickup loop / icon attachments when active on a player.
			if ( att.TagPath.EndsWith( "equipment_loop", StringComparison.OrdinalIgnoreCase )
				|| att.TagPath.EndsWith( "equipment_icon", StringComparison.OrdinalIgnoreCase ) )
				continue;

			if ( att.TagClass == "lsnd" && _activeLoopSound is null )
			{
				// Match Elite vs Spartan jetpack loop sound to the player's current biped model.
				if ( AbilityKind == ReachArmorAbilityKind.Jetpack )
				{
					var isElite = HaloBodyPose.IsEliteModel( _player?.Renderer?.Model );
					var eliteSound = att.TagPath.Contains( "elite", StringComparison.OrdinalIgnoreCase );
					if ( isElite != eliteSound ) continue;
				}
				_activeLoopSound = Gen3SoundPlayer.StartLoop( GameIdent, att.TagPath, pos, firstPerson: !_player.IsProxy, source: this, follow: GameObject );
			}
			else if ( att.TagClass == "effe" )
			{
				var fx = HaloExplosiveBarrel.SpawnEffectPrefab( GameIdent, att.TagPath, pos, WorldRotation, looping: true, muteSounds: false, parent: parent, owner: _player );
				if ( fx.IsValid() ) _activeEffects.Add( fx );
			}
		}

		if ( AbilityKind is ReachArmorAbilityKind.ArmorLock or ReachArmorAbilityKind.Jetpack )
		{
			var lightGo = Scene.CreateLocalObject( "reach_ability_light" );
			lightGo.SetParent( parent, false );
			lightGo.LocalPosition = Vector3.Up * 12f;
			_activeLight = lightGo.AddComponent<PointLight>();
			_activeLight.Shadows = false;
			_activeLight.Radius = 120f;
			_activeLight.LightColor = AbilityKind == ReachArmorAbilityKind.ArmorLock
				? new Color( 0.25f, 0.85f, 1.0f ) * 3.2f
				: new Color( 1.0f, 0.65f, 0.25f ) * 2.5f;
		}
	}

	void UpdateActiveAudioAndVisuals()
	{
		if ( _activeLoopSound is not null && _player.IsValid() )
			_activeLoopSound.Update( _player.WorldPosition + Vector3.Up * 36f, 1f );

		UpdateJetpackPackAnimation();

		if ( AbilityKind == ReachArmorAbilityKind.ActiveCamo && CamoLevel > 0.01f )
		{
			var camoGlobals = Catalog?.ActiveCamo;
			var transp = camoGlobals is not null && !camoGlobals.CamoToTransparency.IsEmpty
				? camoGlobals.CamoToTransparency.Evaluate( CamoLevel )
				: CamoLevel;
			SetExternalCamo( Math.Clamp( transp, 0f, 1f ) );
		}
		else
		{
			SetExternalCamo( 0f );
		}
	}

	void UpdateJetpackPackAnimation()
	{
		if ( AbilityKind != ReachArmorAbilityKind.Jetpack || !_stowedPackRenderer.IsValid() || _stowedPackRenderer.Model is not { AnimationCount: > 0 } model )
			return;
		var target = IsActivePhase ? 1f : 0f;
		_jetpackPackOpen = _jetpackPackOpen.LerpTo( target, Math.Clamp( Time.Delta * 6f, 0f, 1f ) );
		var seq = _stowedPackRenderer.Sequence;
		if ( !string.Equals( seq.Name, "any:open_close", StringComparison.OrdinalIgnoreCase ) )
		{
			for ( var i = 0; i < model.AnimationCount; i++ )
			{
				var name = model.GetAnimationName( i );
				if ( name is not null && name.EndsWith( "open_close", StringComparison.OrdinalIgnoreCase ) )
				{
					seq.Name = name;
					seq.Looping = false;
					_stowedPackRenderer.PlaybackRate = 0f;
					break;
				}
			}
		}
		if ( !string.IsNullOrEmpty( seq.Name ) && seq.Duration > 0f )
			seq.Time = _jetpackPackOpen * seq.Duration;
	}

	void SetExternalCamo( float strength )
	{
		if ( !_player.IsValid() ) return;
		if ( strength > 0.01f )
		{
			var fx = HaloPowerupEffects.Ensure( _player );
			if ( fx is not null ) fx.ExternalCamoStrength = strength;
		}
		else if ( _player.GameObject.Components.Get<HaloPowerupEffects>() is { } fx )
		{
			fx.ExternalCamoStrength = 0f;
		}
	}

	void CleanupActiveVisuals()
	{
		if ( _activeLoopSound is not null )
		{
			_activeLoopSound.Stop( WorldPosition, playEnd: true );
			_activeLoopSound = null;
		}
		for ( var i = 0; i < _activeEffects.Count; i++ )
			if ( _activeEffects[i].IsValid() ) _activeEffects[i].Destroy();
		_activeEffects.Clear();
		if ( _activeLight.IsValid() ) _activeLight.GameObject.Destroy();
		_activeLight = null;
	}

	bool HasSight( Vector3 from, Vector3 to, GameObject target )
	{
		var tr = Scene.Trace.Ray( from, to )
			.WithoutTags( SightSkip )
			.IgnoreGameObjectHierarchy( GameObject )
			.IgnoreGameObjectHierarchy( target )
			.Run();
		return !tr.Hit || tr.Fraction > 0.96f;
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void BroadcastEffect( string game, string effectTag, Vector3 position, Rotation rotation, GameObject subject = null )
	{
		if ( string.IsNullOrEmpty( effectTag ) ) return;
		if ( effectTag.StartsWith( "sound/", StringComparison.OrdinalIgnoreCase ) )
		{
			Gen3SoundPlayer.Play( game, effectTag, position, firstPerson: false );
			return;
		}
		var owner = subject.IsValid() ? subject.Components.Get<PlayerController>() : null;
		HaloExplosiveBarrel.SpawnEffectPrefab( game, effectTag, position, rotation, looping: false, muteSounds: false, parent: null, owner: owner );
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void BroadcastSound( string game, string soundTag, Vector3 position, GameObject localOnlyFor )
	{
		if ( string.IsNullOrEmpty( soundTag ) ) return;
		if ( localOnlyFor.IsValid() )
		{
			var local = PlayerController.FindLocalPlayer();
			if ( !local.IsValid() || local.GameObject != localOnlyFor ) return;
			Gen3SoundPlayer.Play( game, soundTag, position, firstPerson: true, source: localOnlyFor.Id );
			return;
		}
		Gen3SoundPlayer.Play( game, soundTag, position, firstPerson: false );
	}
}

// Local bottom-left HUD readout for the player's equipped Halo: Reach armor ability and energy bar.
public sealed class ReachArmorAbilityHud : PanelComponent
{
	static readonly ConditionalWeakTable<Scene, ReachArmorAbilityHud> _byScene = new();
	Panel _root;
	Label _title;
	Panel _barBg;
	Panel _barFill;

	public static void Ensure( Scene scene )
	{
		if ( scene is null || Application.IsHeadless ) return;
		if ( _byScene.TryGetValue( scene, out var cached ) && cached.IsValid() ) return;
		var existing = scene.GetAllComponents<ReachArmorAbilityHud>().FirstOrDefault( o => o.IsValid() );
		if ( existing.IsValid() )
		{
			_byScene.AddOrUpdate( scene, existing );
			return;
		}

		var go = scene.CreateLocalObject( "reach_armor_ability_hud" );
		go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.Hidden;
		go.AddComponent<ScreenPanel>();
		_byScene.AddOrUpdate( scene, go.AddComponent<ReachArmorAbilityHud>() );
	}

	protected override void OnStart()
	{
		base.OnStart();
		EnsurePanels();
	}

	void EnsurePanels()
	{
		if ( _root is not null || Panel is null ) return;
		Panel.Style.Position = PositionMode.Absolute;
		Panel.Style.Left = 0;
		Panel.Style.Top = 0;
		Panel.Style.Width = Length.Percent( 100 );
		Panel.Style.Height = Length.Percent( 100 );
		Panel.Style.PointerEvents = PointerEvents.None;

		_root = Panel.Add.Panel( "reach_aa_box" );
		_root.Style.Position = PositionMode.Absolute;
		_root.Style.Left = Length.Pixels( 36 );
		_root.Style.Bottom = Length.Pixels( 96 );
		_root.Style.Width = Length.Pixels( 196 );
		_root.Style.PaddingLeft = Length.Pixels( 10 );
		_root.Style.PaddingRight = Length.Pixels( 10 );
		_root.Style.PaddingTop = Length.Pixels( 10 );
		_root.Style.PaddingBottom = Length.Pixels( 10 );
		_root.Style.FlexDirection = FlexDirection.Column;
		_root.Style.BackgroundColor = new Color( 0.04f, 0.08f, 0.14f, 0.65f );
		var borderColor = new Color( 0.45f, 0.78f, 1.0f, 0.55f );
		_root.Style.BorderLeftWidth = Length.Pixels( 1 );
		_root.Style.BorderRightWidth = Length.Pixels( 1 );
		_root.Style.BorderTopWidth = Length.Pixels( 1 );
		_root.Style.BorderBottomWidth = Length.Pixels( 1 );
		_root.Style.BorderLeftColor = borderColor;
		_root.Style.BorderRightColor = borderColor;
		_root.Style.BorderTopColor = borderColor;
		_root.Style.BorderBottomColor = borderColor;
		_root.Style.Display = DisplayMode.None;

		_title = new Label { Text = "", Classes = "reach_aa_title" };
		_title.Style.FontSize = Length.Pixels( 14 );
		_title.Style.FontColor = new Color( 0.85f, 0.94f, 1.0f, 0.95f );
		_title.Style.MarginBottom = Length.Pixels( 6 );
		_root.AddChild( _title );

		_barBg = _root.Add.Panel( "reach_aa_bar_bg" );
		_barBg.Style.Width = Length.Percent( 100 );
		_barBg.Style.Height = Length.Pixels( 8 );
		_barBg.Style.BackgroundColor = new Color( 0.08f, 0.12f, 0.18f, 0.85f );

		_barFill = _barBg.Add.Panel( "reach_aa_bar_fill" );
		_barFill.Style.Height = Length.Percent( 100 );
		_barFill.Style.Width = Length.Percent( 100 );
		_barFill.Style.BackgroundColor = new Color( 0.35f, 0.85f, 1.0f, 0.95f );
	}

	protected override void OnUpdate()
	{
		EnsurePanels();
		if ( _root is null ) return;

		var player = PlayerController.FindLocalPlayer();
		var ctrl = player.IsValid() && player.Health > 0f ? ReachArmorAbilityController.For( player ) : null;
		if ( ctrl is null || !ctrl.HasAbility || ctrl.Definition is not { } def || global::Gen3.UI.Gen3WeaponHud.DrawsReachAbilityMeter )
		{
			_root.Style.Display = DisplayMode.None;
			return;
		}

		_root.Style.Display = DisplayMode.Flex;
		var title = ReachArmorAbilityItem.DisplayTitle( ctrl.AbilityKind );
		var energyPct = Math.Clamp( ctrl.Energy, 0f, 1f );
		_title.Text = $"{title}  [Shift]";
		_barFill.Style.Width = Length.Percent( energyPct * 100f );

		var ready = energyPct + 1e-4f >= def.MinimumActivationEnergy;
		_barFill.Style.BackgroundColor = ctrl.IsRunningPhase
			? new Color( 0.95f, 0.98f, 1.0f, 0.98f )
			: ready
				? new Color( 0.35f, 0.85f, 1.0f, 0.95f )
				: new Color( 0.95f, 0.30f, 0.22f, 0.90f );
	}
}
