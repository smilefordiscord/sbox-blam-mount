using System;
using Halo;
using Halo.Combat;
using Halo.Data;
using HaloShared;

namespace HaloWeapons;

// A Halo CE weapon in Sandbox: its weapon tag (WeaponTag) from the mount's game data, fired by Halo's own rules.
// The owner runs halo1sbox's CombatSim at Halo's 30 Hz (triggers, rate of fire ramps, spread, heat, batteries, magazines,
// chambering, zoom, melee and grenade throws) and every shot is Halo projectiles (ProjectileSimulation), simulated on
// every machine from the same seed; only the host's copy deals damage.
// Keys: attack1 fire, attack2 zoom, reload, mouse5 melee, middle mouse grenade (when HaloGrenades.Throwable).
[Title( "Halo Weapon" ), Icon( "sports_esports" )]
public sealed partial class HaloWeapon : HaloSandboxWeapon, ICombatEvents {
	// The weapon tag, e.g. "weapons/pistol/pistol.weap".
	[Property] public override string WeaponTag { get; set; } = "weapons/pistol/pistol.weap";

	public WeaponTag Tag => HaloDataStore.Game?.Weapon( WeaponTag );

	// The magazine and battery, kept on the weapon so a dropped gun keeps them. -1 until first picked up.
	[Sync] public int Loaded { get; set; } = -1;
	[Sync] public int Reserve { get; set; } = -1;
	[Sync] public float Age { get; set; }
	[Sync] public float Heat { get; set; }
	[Sync] public bool Firing { get; set; }
	[Sync] public bool IsOverheated { get; set; }

	CombatState _state = CombatState.Empty;
	readonly CombatSim _sim = new() { Data = GameCombatData.Instance };
	readonly FiringEffectCycle[] _firingEffects = { new(), new() };
	HaloViewModel _view;
	ObjectAttachments _heldAttachments, _droppedAttachments;
	ModelRenderer _heldFor, _droppedFor;
	GameObject _overheatEffect;
	bool _overheatFirstPerson;
	bool _firedThisTick;
	bool _stateOwned;
	bool _droppedNeedsReload;
	float _lastHealth = float.NaN;
	TimeSince _sinceFired = 100;
	int _soundedZoom = -1;
	float _fov, _fovVelocity, _fovAcceleration, _fovTarget, _fovTimer;

	// Halo PC's "primary firing on": true continuously while the primary trigger is actively firing,
	// without flickering between 12 rps flamethrower shots (2-3 ticks apart).
	bool IsPrimaryFiring() {
		if ( _firedThisTick ) return true;
		var slot = _state.Slot0;
		if ( !slot.Trigger0.Held || slot.Overheated || slot.Magazine != MagazineState.Idle || _state.ReadyTicks > 0 ) return false;
		var tag = Tag;
		var trigger = tag?.Triggers.FirstOrDefault();
		if ( trigger is null ) return false;
		if ( trigger.AgeGeneratedPerRound > 0 && slot.Age >= 1 ) return false;
		if ( tag.Magazine( 0 ) is { RoundsLoadedMaximum: > 0 } && slot.Loaded <= 0 ) return false;
		return true;
	}

	// The weapon's A-D function outputs, for its gauges, glows and attachments.
	public float?[] FunctionOutputs => WeaponFunctions.Outputs( WeaponTag, Tag, new WeaponFunctions.Inputs {
		Heat = _state.Slot0.Heat,
		Age = _state.Slot0.Age,
		SinceFired = _sinceFired,
		Charge = Tag?.Triggers.FirstOrDefault()?.ChargingTime is > 0 and var charging ? _state.Slot0.Trigger0.Charge / charging : 0,
		Loaded = _state.Slot0.Loaded,
		PrimaryFiring = IsPrimaryFiring(),
		Compass = WeaponFunctions.Compass( this, EyeAngles.Forward ),
	} );

	// What the view model asks.
	public bool ReloadsByShell => Tag?.Magazine( 0 ) is { RoundsReloaded: > 0 } m && m.RoundsReloaded < m.RoundsLoadedMaximum;
	public bool Reloading => _state.Slot0.Magazine == MagazineState.Reloading;
	public bool Overheated => _state.Slot0.Overheated;
	public bool OverheatedExit => _state.Slot0.OverheatedExit;
	public bool Overcharged => _state.Slot0.Overcharged;
	public int ZoomLevel => _state.ZoomLevel;
	public bool OwnerGrounded => Owner?.Controller?.IsOnGround ?? true;
	public bool OwnerMoving => OwnerGrounded && (Owner?.Controller?.Velocity.WithZ( 0 ).Length ?? 0) > HaloUnits.ToInches( 0.5f );

	// What Halo's weapon HUD (HaloWeaponHud) reads, on the owner.
	public bool WantsFire => (_state.Buttons & CombatButtons.Fire) != 0;
	public bool WantsGrenade => (_state.Buttons & CombatButtons.Grenade) != 0;
	public bool IsReady => _state.ReadyTicks <= 0;
	public bool NightVisionOn => _state.NightVision;
	public int SelectedGrenade => _state.SelectedGrenade;
	public int Frags => HaloGrenades.For( Owner )?.Frags ?? 0;
	public int Plasmas => HaloGrenades.For( Owner )?.Plasmas ?? 0;

	// The unit the weapon's autoaim is fully on (level 1), which turns Halo's reticle red.
	public IHaloUnit AimTarget() {
		var owner = Owner;
		if ( owner is null ) return null;
		var eye = owner.EyeTransform;
		var target = AutoAim.FindTarget( Scene, OwnerUnit, Tag, _state.ZoomLevel >= 0, Magnification, eye.Position, eye.Forward, out _, out var level );
		return level >= 1 ? target : null;
	}

	// The zoom's magnification, 1 unzoomed: min x (max/min)^(level/(levels-1)), as halo1.dll computes it.
	public override float Magnification {
		get {
			var tag = Tag;
			if ( _state.ZoomLevel < 0 || tag is not { ZoomLevels: > 0 } || _state.ZoomLevel >= tag.ZoomLevels ) return 1;
			var range = tag.ZoomMagnificationRange;
			var min = range is { Length: > 0 } && range[0] > 0 ? range[0] : 1;
			var max = range is { Length: > 1 } && range[1] > 0 ? range[1] : 1;
			var t = tag.ZoomLevels > 1 ? (float)_state.ZoomLevel / (tag.ZoomLevels - 1) : 0;
			return MathF.Pow( max / min, t ) * min;
		}
	}

	// The share of the unzoomed field of view angle the eased view shows, 1 unzoomed.
	public float ViewFovFraction => _fov > 0 ? _fov : 1;

	// halo1.dll divides the field of view angle by the magnification, not its tangent (kept only inside pi/100..pi-pi/100);
	// MCC's field of view is the horizontal angle at 16:9, as Sandbox's is, and the camera here takes it as vertical.
	public static float ZoomedVerticalFov( float vertical, float fraction ) {
		if ( fraction == 1 ) return vertical;
		var horizontal = 2 * MathF.Atan( MathF.Tan( vertical.DegreeToRadian() / 2 ) * 16f / 9f );
		var zoomed = horizontal * fraction;
		if ( zoomed <= MathF.PI / 100 || zoomed >= MathF.PI - MathF.PI / 100 ) return vertical;
		return (2 * MathF.Atan( MathF.Tan( zoomed / 2 ) * 9f / 16f )).RadianToDegree();
	}

	// halo1.dll's first person camera gives every field of view change 0.18 s, and its observer moves there on a
	// minimum jerk curve from its current speed and acceleration; a change mid-way starts a fresh 0.18 s.
	const float ZoomSeconds = 0.18f;

	void EaseZoom() {
		var target = 1 / Magnification;
		if ( _fov <= 0 ) _fov = _fovTarget = target;
		if ( target != _fovTarget ) {
			_fovTarget = target;
			_fovTimer = ZoomSeconds;
		}

		var dt = Time.Delta;
		if ( _fovTimer <= dt ) {
			_fov = target;
			_fovVelocity = _fovAcceleration = _fovTimer = 0;
			return;
		}

		var T = _fovTimer;
		var d = target - _fov;
		var v = _fovVelocity;
		var a = _fovAcceleration;
		var c3 = (20 * d - 12 * v * T - 3 * a * T * T) / (2 * T * T * T);
		var c4 = (-30 * d + 16 * v * T + 3 * a * T * T) / (2 * T * T * T * T);
		var c5 = (12 * d - 6 * v * T - a * T * T) / (2 * T * T * T * T * T);
		_fov += ((((c5 * dt + c4) * dt + c3) * dt + a / 2) * dt + v) * dt;
		_fovVelocity = (((5 * c5 * dt + 4 * c4) * dt + 3 * c3) * dt + a) * dt + v;
		_fovAcceleration = ((20 * c5 * dt + 12 * c4) * dt + 6 * c3) * dt + a;
		_fovTimer -= dt;
	}

	// Every zoom change plays the weapon's zoom in sound, scaled by depth, or its zoom out sound.
	void ZoomSounds() {
		var level = _state.ZoomLevel;
		if ( level == _soundedZoom ) return;
		_soundedZoom = level;
		var tag = Tag;
		var sound = level >= 0 ? tag?.ZoomInSound : tag?.ZoomOutSound;
		var scale = level >= 0 && tag?.ZoomLevels > 1 ? (float)level / (tag.ZoomLevels - 1) : 1;
		if ( sound is not null ) HaloSounds.PlayLocal( sound, scale: scale );
	}

	protected override Model HaloModel => HaloResources.LoadModel( Tag?.Model );
	protected override bool HasTag => Tag is not null;
	protected override int? MagazineSize => Tag?.Magazine( 0 )?.RoundsLoadedMaximum;
	protected override (int Loaded, int Reserve, float Age) Ammo => (Loaded, Reserve, Age);
	protected override string WorldModelObjectName => "halo world model";
	protected override ushort ButtonMask => ushort.MaxValue;

	// Pistol-like weapons are held in one hand, launchers on the shoulder.
	protected override string HoldTypeOfTag() => Tag?.Label switch {
		"hp" or "pp" or "ne" or "pistol" or "plasma pistol" or "needler" => "Pistol",
		"rl" or "pc" or "rocket launcher" or "plasma cannon" or "fuel rod gun" => "RPG",
		"sg" or "shotgun" => "Shotgun",
		_ => "Rifle",
	};

	protected override float DroppedScale => Tag?.Scale is > 0 and var s ? s : 1;

	protected override void UpdateOwned() {
		Halo.UI.HaloWeaponHud.Ensure( Scene );
		ZoomSounds();
		EaseZoom();
	}

	// Applies the weapon's object functions and attachments to its third person held and dropped models,
	// maintains its looping overheat effect while overheated, and ticks dropped weapons on the host.
	protected override void UpdateWorldModels() {
		if ( IsProxy ) _stateOwned = false;
		if ( IsDropped && !IsHeld && Networking.IsHost ) TickDropped();

		var owned = !IsProxy && !IsDropped && Owner is not null && !string.IsNullOrEmpty( _state.Slot0.Weapon );
		var outputs = owned
			? FunctionOutputs
			: WeaponFunctions.Outputs( WeaponTag, Tag, new WeaponFunctions.Inputs {
				Heat = Heat,
				Age = Age,
				SinceFired = 100,
				Loaded = Loaded >= 0 ? Loaded : MagazineSize ?? 0,
				PrimaryFiring = !IsDropped && Firing,
			} );

		var held = WorldModel.IsValid() && !IsDropped ? WorldModel.GetComponent<ModelRenderer>() : null;
		if ( held != _heldFor ) {
			_heldAttachments?.Destroy();
			_heldAttachments = held.IsValid() ? ObjectAttachments.Create( WeaponTag, held, firstPerson: false, holder: Owner?.GameObject ) : null;
			_heldFor = held;
		}
		if ( held.IsValid() ) {
			// The owner in first person uses the view model's own attachments so flames and looping sounds aren't doubled.
			_heldAttachments?.SetVisible( IsActive && (IsProxy || Owner is null || SeenFromOutside( Owner.Controller, Scene )) );
			_heldAttachments?.Update( outputs );
			WeaponFunctions.Apply( held, outputs );
		}

		var dropped = DroppedGameObject.IsValid() && IsDropped ? DroppedGameObject.GetComponent<ModelRenderer>() : null;
		if ( dropped != _droppedFor ) {
			_droppedAttachments?.Destroy();
			_droppedAttachments = dropped.IsValid() ? ObjectAttachments.Create( WeaponTag, dropped, firstPerson: false, holder: DroppedGameObject ) : null;
			_droppedFor = dropped;
		}
		if ( dropped.IsValid() ) {
			_droppedAttachments?.Update( outputs );
			WeaponFunctions.Apply( dropped, outputs );
		}

		UpdateOverheatEffect( owned ? _state.Slot0.Overheated : IsOverheated );
	}

	void UpdateOverheatEffect( bool overheated ) {
		var tag = Tag?.Overheated;
		if ( !overheated || !IsActive || IsDropped || Owner is null || string.IsNullOrEmpty( tag ) ) {
			StopOverheatEffect();
			return;
		}

		var firstPerson = !IsProxy && !HaloView.ThirdPerson && _view is { IsValid: true };
		if ( _overheatEffect.IsValid() && _overheatFirstPerson == firstPerson )
			return;

		StopOverheatEffect();
		_overheatFirstPerson = firstPerson;

		if ( firstPerson ) {
			var anchor = _view.Marker( "steam vent01" ) ?? _view.Marker( "steam vent02" ) ?? _view.Muzzle ?? _view.Root;
			if ( !anchor.IsValid() ) return;
			var fx = HaloEffects.SpawnEffect( tag, anchor.WorldPosition, anchor.WorldRotation.Forward, "__fp__loop", anchor, this, own: true );
			if ( fx is null ) return;
			HaloEffects.SoundsOn( fx, GameObject );
			HaloEffects.PlaceLocations( fx, _view.Marker );
			_view.Carry( fx );
			_overheatEffect = fx;
			return;
		}

		var held = WorldModel.IsValid() ? WorldModel.GetComponent<ModelRenderer>() : null;
		GameObject HeldMarker( string name ) => held.IsValid() && held.GetAttachmentObject( name ) is { } m && m.IsValid() ? m : null;
		var worldAnchor = HeldMarker( "steam vent01" ) ?? HeldMarker( "steam vent02" );
		if ( !worldAnchor.IsValid() ) return;
		var worldFx = HaloEffects.SpawnEffect( tag, worldAnchor.WorldPosition, worldAnchor.WorldRotation.Forward, "__loop", worldAnchor, this, own: !IsProxy );
		if ( worldFx is null ) return;
		HaloEffects.SoundsOn( worldFx, GameObject );
		HaloEffects.PlaceLocations( worldFx, HeldMarker );
		_overheatEffect = worldFx;
	}

	void StopOverheatEffect() {
		if ( !_overheatEffect.IsValid() ) {
			_overheatEffect = null;
			return;
		}
		_overheatEffect.Enabled = false;
		_overheatEffect.Destroy();
		_overheatEffect = null;
	}

	protected override void OnDisabled() {
		StopOverheatEffect();
		_heldAttachments?.Destroy();
		_heldAttachments = null;
		_heldFor = null;
		_droppedAttachments?.Destroy();
		_droppedAttachments = null;
		_droppedFor = null;
		base.OnDisabled();
	}

	protected override void DestroyWorldModel() {
		if ( !_overheatFirstPerson ) StopOverheatEffect();
		_heldAttachments?.Destroy();
		_heldAttachments = null;
		_heldFor = null;
		base.DestroyWorldModel();
	}

	protected override void OnDestroy() {
		HaloWeaponHolsterSystem.Unregister( this );
		base.OnDestroy();
	}

	// A gun picked up for the first time comes loaded with the tag's starting rounds.
	protected override void FirstPickedUp() {
		var magazine = Tag?.Magazine( 0 );
		Loaded = magazine?.RoundsLoadedMaximum ?? 0;
		Reserve = magazine is null ? 0 : Math.Max( 0, magazine.RoundsTotalInitial - magazine.RoundsLoadedMaximum );
	}

	void InitSlotFromSynced() {
		var magazine = Tag?.Magazine( 0 );
		var loaded = Loaded >= 0 ? Loaded : magazine?.RoundsLoadedMaximum ?? 0;
		var reserve = Reserve >= 0 ? Reserve : magazine is null ? 0 : Math.Max( 0, magazine.RoundsTotalInitial - magazine.RoundsLoadedMaximum );
		_state = CombatState.Empty;
		_state.Slot0 = WeaponSlotState.For( WeaponTag, Math.Max( 0, loaded ), Math.Max( 0, reserve ), Age );
		_state.Slot0.Heat = Heat;
		_state.Slot0.Overheated = IsOverheated && Heat >= (Tag?.HeatRecoveryThreshold ?? 0);
		_state.ActiveSlot = _state.DesiredSlot = 0;
	}

	protected override void Ready() {
		HaloWeaponHolsterSystem.Unregister( this );
		_soundedZoom = -1;
		_fov = _fovTarget = _fovVelocity = _fovAcceleration = _fovTimer = 0;
		_lastHealth = Owner?.Health ?? float.NaN;

		if ( IsProxy ) {
			_stateOwned = false;
			_state = CombatState.Empty;
			return;
		}

		if ( Tag is null ) {
			if ( !_stateOwned || _state.Slot0.Weapon != WeaponTag ) _state = CombatState.Empty;
			return;
		}

		// Preserve holstered weapon state across swaps so backpack reloads, pocket reloads on early re-draw,
		// and overheat recovery carry over as in Halo CE.
		if ( !_stateOwned || _state.Slot0.Weapon != WeaponTag )
			InitSlotFromSynced();

		_stateOwned = true;
		_state.Buttons = ClearButtons();
		_sim.ReadyWeapon( ref _state, 0, this );
		Publish();
	}

	protected override void PutAway() {
		StopOverheatEffect();
		if ( !IsProxy && _state.ZoomLevel >= 0 ) {
			if ( Tag?.ZoomOutSound is { } zoomOut ) HaloSounds.PlayLocal( zoomOut );
			_state.ZoomLevel = -1;
		}
		_soundedZoom = -1;
		_fov = _fovTarget = _fovVelocity = _fovAcceleration = _fovTimer = 0;
		if ( !IsProxy && !string.IsNullOrEmpty( _state.Slot0.Weapon ) ) {
			// A reload pressed on the same frame as switching while reloading/chambering/recoiling (or a sub-tick R, R) queues the backpack reload before PutAway resets the magazine.
			if ( (HasPendingButton( HaloButtons.Reload ) && (_state.Slot0.Magazine is MagazineState.Reloading or MagazineState.Chambering || _state.Slot0.WeaponState != 0))
				|| HasPendingDoublePress( HaloButtons.Reload ) )
				_state.Slot0.NeedsReload = true;
			_sim.PutAway( ref _state, 0 );
			_state.MeleeTicks = 0;
			_state.MeleeAttackTick = 0;
			_state.ThrowTick = -1;
			_state.GrenadeInHand = false;
			_firedThisTick = false;
			Publish();
			// DestroyWorldModel sets IsDropped = true on holster too, so check Inventory/Owner rather than IsDropped.
			if ( Owner.IsValid() && Inventory.IsValid() )
				HaloWeaponHolsterSystem.Register( this );
		}
		if ( !IsProxy ) Firing = false;
	}

	protected override bool OnDrop() {
		HaloWeaponHolsterSystem.Unregister( this );

		var needsReload = false;
		if ( !IsProxy && !string.IsNullOrEmpty( _state.Slot0.Weapon ) ) {
			if ( (HasPendingButton( HaloButtons.Reload ) && (_state.Slot0.Magazine is MagazineState.Reloading or MagazineState.Chambering || _state.Slot0.WeaponState != 0))
				|| HasPendingDoublePress( HaloButtons.Reload ) )
				_state.Slot0.NeedsReload = true;
			_sim.PutAway( ref _state, 0 );
			_state.MeleeTicks = 0;
			_state.MeleeAttackTick = 0;
			_state.ThrowTick = -1;
			_state.GrenadeInHand = false;
			_firedThisTick = false;
			Publish();
			needsReload = _state.Slot0.NeedsReload;
		}
		if ( !IsProxy ) Firing = false;

		if ( !Networking.IsHost && !IsProxy && needsReload )
			HostSetDroppedReload();

		var dropped = base.OnDrop();
		_stateOwned = Networking.IsHost && !string.IsNullOrEmpty( _state.Slot0.Weapon );
		return dropped;
	}

	[Rpc.Host]
	void HostSetDroppedReload() {
		if ( Rpc.Caller != Network.Owner && !(Rpc.Caller?.IsHost ?? true) ) return;
		_droppedNeedsReload = true;
	}

	// first person

	protected override void CreateViewModel() {
		DestroyViewModel();
		if ( IsProxy || Owner is null ) return;
		_view = new HaloViewModel( this );
	}

	protected override void DestroyViewModel() {
		if ( _overheatFirstPerson ) StopOverheatEffect();
		_view?.Destroy();
		_view = null;
		base.DestroyViewModel();
	}

	protected override void PlaceViewModel( CameraComponent camera, in CameraView view ) {
		var thirdPerson = SeenFromOutside( Owner?.Controller, Scene );
		HaloView.ThirdPerson = thirdPerson;
		_view?.Place( view, !thirdPerson );
	}

	// The unzoomed vertical field of view: Sandbox's own, which Halo weapons keep.
	public static float VerticalFieldOfView => Screen.CreateVerticalFieldOfView( Preferences.FieldOfView, 9.0f / 16.0f );

	protected override void ModifyCamera( CameraComponent camera, ref CameraView view ) {
		// Halo CE has no camera recoil: the kick is the fire animation plus each shot's firing damage shaking the camera; the weapon draws from the shaken camera, so it holds still on screen.
		SteadyAndShake( ref view, CameraShake.Sample() );
		view.FieldOfView = ZoomedVerticalFov( view.FieldOfView, ViewFovFraction );
	}

	// the combat step

	protected override void Step() {
		if ( string.IsNullOrEmpty( _state.Slot0.Weapon ) ) {
			InitSlotFromSynced();
			_stateOwned = true;
			_state.Buttons = ClearButtons();
			_sim.ReadyWeapon( ref _state, 0, this );
		}

		if ( Owner is { } owner ) {
			// Taking damage while zoomed descopes immediately, as Halo CE's unit_damage_aftermath does.
			if ( !float.IsNaN( _lastHealth ) && owner.Health < _lastHealth && _state.ZoomLevel >= 0 )
				_state.ZoomLevel = -1;
			_lastHealth = owner.Health;
		}

		_firedThisTick = false;
		var grenades = TakeGrenades( ref _state.Frags, ref _state.Plasmas, ref _state.SelectedGrenade );
		var buttons = TakeButtons( out var repressed );
		_state.Buttons &= (ushort)~repressed;
		_sim.Tick( ref _state, buttons, default, this );
		_view?.Tick();
		GiveGrenades( grenades, _state.Frags, _state.Plasmas );
		Publish();
	}

	// One Halo tick while carried in the backpack: cools heat, winds down triggers and runs any queued backpack reload silently.
	// Note: IsDropped is true whenever a weapon is holstered (DestroyWorldModel sets it), so check Inventory/Owner instead.
	internal void StepHolstered() {
		if ( IsProxy || IsActive || !Owner.IsValid() || !Inventory.IsValid() || Tag is null || string.IsNullOrEmpty( _state.Slot0.Weapon ) ) return;
		_sim.TickHolstered( ref _state, 0 );
		PublishBackground();
	}

	// Host: dropped weapons keep cooling heat and finish any queued R, R ground reload, as Halo CE's weapon_update does.
	void TickDropped() {
		if ( !IsDropped || IsHeld || !Networking.IsHost || Tag is null ) return;
		var ticks = HaloTick.Advanced;
		if ( ticks <= 0 ) return;

		var hasPending = _droppedNeedsReload || Heat > 0 || IsOverheated;
		if ( _state.Slot0.Weapon != WeaponTag ) {
			if ( !hasPending ) return;
			InitSlotFromSynced();
			_stateOwned = true;
		}
		if ( _droppedNeedsReload ) {
			_state.Slot0.NeedsReload = true;
			_droppedNeedsReload = false;
		}

		ref var slot = ref _state.Slot0;
		if ( slot.Heat <= 0 && !slot.Overheated && !slot.NeedsReload && slot.Magazine == MagazineState.Idle && slot.WeaponState == 0 )
			return;

		for ( var i = 0; i < ticks; i++ )
			_sim.TickHolstered( ref _state, 0 );
		PublishBackground();
	}

	void PublishBackground() {
		var slot = _state.Slot0;
		if ( Loaded != slot.Loaded ) Loaded = slot.Loaded;
		if ( Reserve != slot.Reserve ) Reserve = slot.Reserve;
		if ( Age != slot.Age ) Age = slot.Age;
		if ( Heat != slot.Heat ) Heat = slot.Heat;
		if ( IsOverheated != slot.Overheated ) IsOverheated = slot.Overheated;
		if ( Networking.IsHost && UsesClips && Clip1 != slot.Loaded ) Clip1 = slot.Loaded;
	}

	protected override void SendClip( int loaded ) => HostSetClip( loaded );

	[Rpc.Host]
	void HostSetClip( int loaded ) {
		if ( Rpc.Caller == Network.Owner ) Clip1 = loaded;
	}

	void Publish() {
		PublishClip( _state.Slot0.Loaded );
		Loaded = _state.Slot0.Loaded;
		Reserve = _state.Slot0.Reserve;
		Age = _state.Slot0.Age;
		Heat = _state.Slot0.Heat;
		Firing = IsPrimaryFiring();
		IsOverheated = _state.Slot0.Overheated;
	}

	// shots

	IHaloUnit OwnerUnit => Owner is { } player ? SandboxUnit.For( player.GameObject ) : null;

	void ICombatEvents.Fired( int slot, int triggerIndex, int shotCount, float error ) {
		var tag = Tag;
		var trigger = tag?.Triggers.ElementAtOrDefault( triggerIndex );
		var owner = Owner;
		if ( trigger is null || owner is null ) return;

		var aim = owner.EyeTransform.Rotation;
		var eye = owner.EyeTransform.Position;
		var origin = MuzzleOrigin( trigger, aim, eye );
		// Autoaim bends the shot toward its target, and homing projectiles steer at it.
		var target = AutoAim.FindTarget( Scene, OwnerUnit, tag, _state.ZoomLevel >= 0, Magnification, eye, aim.Forward, out var deflected, out _ );
		var tick = (int)HaloTick.Count;
		var seed = TracerSeed( CombatSim.ShotSeed( tick, Shooter, triggerIndex ), IsTracer( trigger, shotCount ) );
		var inherit = owner.Controller?.Velocity ?? Vector3.Zero;
		var targetId = target?.GameObject.Id ?? Guid.Empty;

		_sinceFired = 0;
		_firedThisTick = true;
		Shoot( triggerIndex, shotCount, origin, deflected, inherit, seed, error, targetId, tick );
		BroadcastShot( triggerIndex, shotCount, origin, deflected, inherit, seed, error, targetId, tick );
		_view?.Fired( triggerIndex );
	}

	// Every other machine fires the same pellets from the same seed; the host's copy deals the damage.
	[Rpc.Broadcast( NetFlags.Unreliable )]
	void BroadcastShot( int triggerIndex, int shotCount, Vector3 origin, Vector3 aim, Vector3 inherit, int seed, float error, Guid target, int tick ) {
		if ( Rpc.Caller == Connection.Local ) return;
		Shoot( triggerIndex, shotCount, origin, aim, inherit, seed, error, target, tick );
	}

	void Shoot( int triggerIndex, int shotCount, Vector3 origin, Vector3 aim, Vector3 inherit, int seed, float error, Guid target, int tick ) {
		var tag = Tag;
		var trigger = tag?.Triggers.ElementAtOrDefault( triggerIndex );
		if ( trigger is null ) return;

		var ownerId = Owner?.GameObject.Id ?? Guid.Empty;
		var sim = ProjectileSimulation.Get( Scene );
		foreach ( var launch in ShotLaunches.Build( tag, trigger, origin, aim, seed, error, inherit, target, ownerId, WeaponTag, ProjectileKey.Shot( Shooter, tick, triggerIndex ) ) )
			sim?.Spawn( launch, Networking.IsHost );

		Body?.Animation.Fired( triggerIndex );
		PlayFiringEffect( _firingEffects[Math.Clamp( triggerIndex, 0, 1 )].Next( trigger ), origin, aim, inherit );
		if ( !IsProxy ) CameraShake.Apply( HaloEffects.FiringDamage( trigger, shotCount ) );
		Owner?.Controller?.Renderer?.Animation.Parameters.TrySet( "b_attack", true );
	}

	// The camera, moved forward to the weapon marker's depth, plus the trigger's first person offset, as Halo fires from the camera.
	// Triggers flagged "projectiles use weapon origin" (the flamethrower) start at the weapon marker itself instead.
	Vector3 MuzzleOrigin( TriggerTag trigger, Rotation aim, Vector3 eye ) {
		var forward = aim.Forward;
		var origin = eye;
		if ( trigger.HasFlag( "projectiles use weapon origin" ) ) {
			if ( HaloView.LocalMuzzle is { } fpMuzzle && !HaloView.ThirdPerson )
				origin = fpMuzzle.Position;
			else if ( WorldModel.IsValid() && WorldModel.GetComponent<ModelRenderer>()?.GetAttachmentObject( "primary trigger" ) is { } worldMuzzle && worldMuzzle.IsValid() )
				origin = worldMuzzle.WorldPosition;
		}
		else {
			if ( HaloView.LocalMuzzle is { } muzzle && !HaloView.ThirdPerson )
				origin = eye + forward * MathF.Max( 0, Vector3.Dot( muzzle.Position - eye, forward ) );

			if ( trigger.FirstPersonOffset is { Length: >= 3 } o ) {
				var left = Vector3.Cross( Vector3.Up, forward );
				left = left.LengthSquared > 0.0001f ? left.Normal : Vector3.Left;
				var up = Vector3.Cross( forward, left ).Normal;
				origin += forward * HaloUnits.ToInches( o[0] ) + left * HaloUnits.ToInches( o[1] ) + up * HaloUnits.ToInches( o[2] );
			}
		}

		// Never from inside a wall.
		var tr = Scene.Trace.Ray( eye, origin ).IgnoreGameObjectHierarchy( Owner?.GameObject ).WithoutTags( "playercontroller", "trigger", "viewmodel" ).Run();
		return tr.Hit ? tr.HitPosition - forward * 2 : origin;
	}

	// Halo draws a tracer contrail only every few rounds.
	static bool IsTracer( TriggerTag trigger, int shotCount ) => IsTracer( trigger.ProjectilesBetweenContrails, shotCount );

	// The firing effect rides the drawn weapon as Halo's does, its locations on the weapon's markers: the first person weapon's view of it for the owner, the held model's for everyone else.
	// Its loose particles (smoke, casings) leave with the shooter's velocity.
	void PlayFiringEffect( string effect, Vector3 origin, Vector3 forward, Vector3 velocity ) {
		if ( effect is null ) return;
		var own = !IsProxy;
		if ( own && !HaloView.ThirdPerson && _view?.Muzzle is { } muzzle
			&& PlayOnMarker( effect, muzzle, forward, velocity, "__fp", _view.Marker, own ) is { } fp ) {
			_view.Carry( fp );
			return;
		}

		var held = WorldModel.IsValid() ? WorldModel.GetComponent<ModelRenderer>() : null;
		GameObject HeldMarker( string name ) => held.IsValid() && held.GetAttachmentObject( name ) is { } m && m.IsValid() ? m : null;
		if ( HeldMarker( "primary trigger" ) is { } trigger && PlayOnMarker( effect, trigger, forward, velocity, null, HeldMarker, own ) is not null ) return;
		HaloEffects.Play( effect, origin, forward, source: this, own: own );
	}

	// Sounds play on the weapon, so putting the view model away never cuts them off. Null when the mount has no prefab.
	GameObject PlayOnMarker( string effect, GameObject muzzle, Vector3 forward, Vector3 velocity, string variant, Func<string, GameObject> marker, bool own ) {
		if ( HaloEffects.SpawnEffect( effect, muzzle.WorldPosition, forward, variant, muzzle, this, own ) is not { } fx ) return null;
		HaloEffects.SetCarrierVelocity( fx, velocity );
		HaloEffects.SoundsOn( fx, GameObject );
		HaloEffects.PlaceLocations( fx, marker );
		return fx;
	}

	void PlayWeaponEffect( string effect ) {
		if ( effect is null ) return;
		if ( effect.EndsWith( ".snd!", StringComparison.OrdinalIgnoreCase ) ) {
			HaloSounds.Play( effect, EyePosition, source: this, own: !IsProxy );
			return;
		}
		HaloEffects.Play( effect, EyePosition, EyeAngles.Forward, source: this, own: !IsProxy );
	}

	void ICombatEvents.DryFired( int slot, int trigger ) =>
		PlayWeaponEffect( Tag?.Triggers.ElementAtOrDefault( trigger )?.FiringEffects?.FirstOrDefault()?.EmptyEffect );

	void ICombatEvents.Overheated( bool superRecoil ) {
		_view?.Overheated( superRecoil );
		UpdateOverheatEffect( true );
	}

	void ICombatEvents.ReloadStarted( int slot, bool inHand, bool empty, bool firstShell ) {
		if ( !inHand ) return;
		PlayWeaponEffect( Tag?.Magazine( 0 )?.ReloadingEffect );
		if ( firstShell ) _view?.ReloadStarted( empty );
		else _view?.ReloadShell();
		BodyAction( UnitAnimation.PrimaryReload );
		Owner?.Controller?.Renderer?.Animation.Parameters.TrySet( "b_reload", true );
	}

	void ICombatEvents.ReloadEnded( bool full ) => _view?.ReloadFinished();

	void ICombatEvents.Chambered( int slot, bool inHand ) {
		if ( inHand ) PlayWeaponEffect( Tag?.Magazine( 0 )?.ChamberingEffect );
	}

	void ICombatEvents.Readied( string weapon ) => PlayWeaponEffect( Tag?.ReadyEffect );

	// melee

	void ICombatEvents.MeleeStarted() {
		_view?.Meleed();
		BodyAction( UnitAnimation.Melee );
		Owner?.Controller?.Renderer?.Animation.Parameters.TrySet( "b_attack", true );
	}

	// The key frame: the host deals the damage, the owner hears its own hit at once.
	void ICombatEvents.MeleeStruck() {
		var owner = Owner;
		if ( owner is null ) return;
		var eye = owner.EyeTransform.Position;
		var aim = owner.EyeTransform.Forward;
		var velocity = owner.Controller?.Velocity ?? Vector3.Zero;
		var longFall = !(owner.Controller?.IsOnGround ?? true) && velocity.z < -HaloUnits.ToInches( 3 );

		if ( !Networking.IsHost ) {
			var seen = HaloCombat.MeleeTrace( Scene, OwnerUnit, eye, aim );
			HaloCombat.MeleeSound( owner.GameObject, seen.Material, MeleeDamageEffect, own: true );
		}
		HostMelee( eye, aim, velocity, longFall );
	}

	string MeleeDamageEffect => Tag?.PlayerMeleeDamage ?? HaloDataStore.Spartan.Biped?.MeleeDamage;

	[Rpc.Host]
	void HostMelee( Vector3 eye, Vector3 aim, Vector3 velocity, bool longFall ) {
		if ( Owner is not { } owner || Rpc.Caller != owner.Network.Owner && !(Rpc.Caller?.IsHost ?? true) ) return;
		var hit = HaloCombat.Melee( Scene, OwnerUnit, eye, velocity, longFall, aim, MeleeDamageEffect );
		if ( hit.Material >= 0 ) MeleeSoundEveryone( hit.Material );
	}

	[Rpc.Broadcast( NetFlags.Unreliable )]
	void MeleeSoundEveryone( int material ) {
		if ( Owner is not { } owner || (!owner.IsProxy && !Networking.IsHost) ) return;
		HaloCombat.MeleeSound( owner.GameObject, material, MeleeDamageEffect, own: !owner.IsProxy );
	}

	// grenades

	void ICombatEvents.ThrowStarted( int type ) {
		_view?.Threw();
		BodyAction( ThrowAction );
		Owner?.Controller?.Renderer?.Animation.Parameters.TrySet( "b_attack", true );
		var effect = HaloDataStore.Game?.Globals?.Grenades.ElementAtOrDefault( type )?.ThrowingEffect;
		PlayWeaponEffect( effect );
	}

	// The grenade launches from the camera offset by the globals' grenade origin, pulled back if the level is in the way,
	// at the biped's grenade velocity along the aim.
	void ICombatEvents.GrenadeReleased( int type ) {
		var globals = HaloDataStore.Game?.Globals;
		var info = globals?.Grenades.ElementAtOrDefault( type );
		if ( info is null || Owner is not { } owner ) return;

		var aim = owner.EyeTransform.Rotation;
		var eye = owner.EyeTransform.Position;
		var origin = eye;
		if ( globals.Player?.GrenadeOrigin is { Length: >= 3 } o )
			origin += aim.Forward * HaloUnits.ToInches( o[0] ) + aim.Left * HaloUnits.ToInches( o[1] ) + aim.Up * HaloUnits.ToInches( o[2] );
		if ( ProjectileSimulation.Get( Scene )?.WorldTrace( eye, origin ) is { Hit: true, StartedSolid: false } blocked )
			origin = blocked.HitPosition + blocked.Normal * ProjectileSimulation.SurfaceSkin;

		var speed = HaloUnits.PerSecondToInchesPerSecond( HaloDataStore.Spartan.Biped?.GrenadeVelocity ?? 10 );
		var tick = (int)HaloTick.Count;
		Throw( type, origin, aim.Forward * speed, tick );
		BroadcastThrow( type, origin, aim.Forward * speed, tick );
	}

	[Rpc.Broadcast]
	void BroadcastThrow( int type, Vector3 origin, Vector3 velocity, int tick ) {
		if ( Rpc.Caller == Connection.Local ) return;
		Throw( type, origin, velocity, tick );
	}

	void Throw( int type, Vector3 origin, Vector3 velocity, int tick ) {
		var info = HaloDataStore.Game?.Globals?.Grenades.ElementAtOrDefault( type );
		if ( info is null ) return;
		ProjectileSimulation.Get( Scene )?.Spawn( new ProjectileLaunch {
			Projectile = info.Projectile,
			Origin = origin,
			Velocity = velocity,
			Owner = Owner?.GameObject.Id ?? Guid.Empty,
			Weapon = info.Equipment,
			Thrown = true,
			Seed = CombatSim.ShotSeed( tick, Shooter, 4 ),
			Key = ProjectileKey.Grenade( Shooter, tick ),
		}, Networking.IsHost );
	}

	void ICombatEvents.GrenadeToHand( int type ) { }
	void ICombatEvents.ThrowEnded() { }
	void ICombatEvents.DropObjective() { }
	void ICombatEvents.Action() { }
	void ICombatEvents.Swap() { }
	void ICombatEvents.FlashlightRefused() { }
	void ICombatEvents.GunFired( int trigger, int shotCount, float error ) { }

	// HUD

	// Halo's own crosshairs draw instead (HaloWeaponHud); this plain one only stands in when the mount's HUD data can't be read.
	public override void DrawCrosshair( Painter painter, Vector2 center ) {
		if ( Halo.UI.HaloWeaponHud.DrawsCrosshair ) return;
		DrawPlainCrosshair( painter, center, _state.Slot0.Trigger0.Error );
	}

}

// Ticks holstered local Halo CE weapons at Halo's 30 Hz even while Sandbox disables their GameObjects,
// so backpack reloads (including shotgun shell-by-shell reloads) and overheat cooling run in the background.
public sealed class HaloWeaponHolsterSystem : GameObjectSystem<HaloWeaponHolsterSystem> {
	readonly List<HaloWeapon> _weapons = new();

	public HaloWeaponHolsterSystem( Scene scene ) : base( scene ) {
		// Runs after HaloTickSystem (-10000) advances HaloTick.Advanced for this frame.
		Listen( Stage.StartUpdate, 10, Tick, "Halo.Weapon.Holstered" );
	}

	public static void Register( HaloWeapon weapon ) {
		if ( !weapon.IsValid() || weapon.Scene is null || Get( weapon.Scene ) is not { } system ) return;
		if ( !system._weapons.Contains( weapon ) ) system._weapons.Add( weapon );
	}

	public static void Unregister( HaloWeapon weapon ) {
		if ( weapon is null || weapon.Scene is null || Get( weapon.Scene ) is not { } system ) return;
		system._weapons.Remove( weapon );
	}

	void Tick() {
		var ticks = HaloTick.Advanced;
		if ( ticks <= 0 || _weapons.Count == 0 ) return;

		for ( var i = _weapons.Count - 1; i >= 0; i-- ) {
			var weapon = _weapons[i];
			// IsDropped is true while holstered too (set by DestroyWorldModel), so keep ticking while still carried in an inventory.
			if ( !weapon.IsValid() || weapon.IsProxy || weapon.IsActive || !weapon.Owner.IsValid() || !weapon.Inventory.IsValid() ) {
				_weapons.RemoveAt( i );
				continue;
			}
			for ( var t = 0; t < ticks; t++ )
				weapon.StepHolstered();
		}
	}

	public override void Dispose() {
		_weapons.Clear();
		base.Dispose();
	}
}
