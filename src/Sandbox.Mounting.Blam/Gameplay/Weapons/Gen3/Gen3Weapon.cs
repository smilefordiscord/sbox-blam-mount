using System;
using System.Linq;
using Halo2.Combat;
using Halo2.Data;
using HaloShared;
using Sandbox.Mounting.Blam.Gen3;

namespace HaloWeapons;

// The active weapon steps both hands at 30 Hz. Each inventory item owns its
// ammunition and battery, including when borrowed by the left hand.
[Title( "Halo 3 Weapon" ), Icon( "sports_esports" ), Alias( "Halo3Weapon" )]
public sealed partial class Gen3Weapon : HaloSandboxWeapon, ICombatEvents
{
	[Property] public override string WeaponTag { get; set; } = "objects/weapons/rifle/assault_rifle/assault_rifle.weap";
	/// <summary>
	/// The Gen3 mount the weapon comes from: halo3, halo3odst or haloreach.
	/// </summary>
	[Property] public string GameIdent { get; set; } = "halo3";
	[Sync] public int Loaded { get; set; } = -1;
	[Sync] public int Reserve { get; set; } = -1;
	[Sync] public float Age { get; set; }
	[Sync] public float Heat { get; set; }
	[Sync] public bool Overheated { get; set; }
	[Sync] public Gen3Weapon LeftWeapon { get; set; }
	public bool DualWielding => LeftWeapon.IsValid() && LeftWeapon != this && Inventory is not null && LeftWeapon.Inventory == Inventory;
	public string LeftWeaponTag => DualWielding ? LeftWeapon.WeaponTag : null;
	public bool IsSupportWeapon => Tag?.HasFlag( "uses 3rd person camera" ) == true;
	public int ZoomLevel => _state.ZoomLevel;
	public int SelectedGrenade => _state.SelectedGrenade;
	public int GrenadeCount( int type ) => type switch {
		0 => _state.Frags, 1 => _state.Plasmas, 2 => _state.Spikes, 3 => _state.Firebombs, _ => 0
	};
	public float ChargeLevel { get; private set; }
	public bool IsLocked => _state.Slot0.Tracking.Locked;
	public bool IsTracking => _state.Slot0.Tracking.Phase != TrackingPhase.None;
	public bool IsRemoteDetonateActive => TetherStatus.Active;

	internal (bool Active, bool Armed, float DistanceMeters) TetherStatus
	{
		get
		{
			if ( !_state.Slot0.Trigger0.Tethered ) return default;
			if ( Gen3Shots.Get( Scene )?.TetheredStatus( GameObject, EyePosition, out var dist, out var armed ) == true )
				return (true, armed, dist);
			return default;
		}
	}

	Gen3Mount Mount => Gen3Mount.Find( GameIdent );
	Gen3CombatData Data => Mount?.Combat;
	FirstPersonViews Views => Mount?.FirstPerson;
	public WeaponTag Tag => Data?.Weapon( WeaponTag );
	protected override Model HaloModel => MountResources.LoadModel( GameIdent, Tag?.Model );
	protected override bool HasTag => Tag is not null;
	protected override int? MagazineSize => Tag?.Magazine( 0 )?.RoundsLoadedMaximum;
	protected override (int Loaded, int Reserve, float Age) Ammo => (Loaded, Reserve, Age);
	protected override float DroppedScale => Tag?.MultiplayerOnGroundScale is > 0 and var s ? s : 1;
	protected override string WorldModelObjectName => "halo 3 world model";
	protected override string HoldTypeOfTag()
	{
		var path = WeaponTag?.Replace( '\\', '/' ) ?? "";
		if ( path.Contains( "/pistol/" ) || (Tag?.MeleeOnly ?? false) ) return "Pistol";
		if ( path.Contains( "/support_" ) || path.Contains( "/turret/" ) ) return "RPG";
		if ( Tag?.WeaponType == "shotgun" ) return "Shotgun";
		return "Rifle";
	}

	// Third-person body animation and hand placement are implemented in Gen3Weapon.Body.cs.

	readonly CombatSim _sim = new();
	readonly FiringEffectCycle[] _firingEffects = [new(), new(), new(), new()];
	CombatState _state = CombatState.Empty;
	TimeSince _sinceReadied;
	float _holsteredAt = -1;
	float _lastHealth = -1;
	int _airborneTicks;
	int _soundedZoom = -1;
	Gen3SoundPlayer.ActiveLoop _trackingLoop;
	string _trackingLoopTag;

	bool IsAirborne => !(Owner?.Controller?.IsOnGround ?? true);

	protected override ushort ButtonMask => HaloButtons.Fire | HaloButtons.Zoom | HaloButtons.Reload | HaloButtons.Melee
		| HaloButtons.Grenade | HaloButtons.SwitchGrenade | HaloButtons.Use | CombatButtons.FireLeft;
	protected override ushort ExtraButtons() => (ushort)((Input.Keyboard.Down( "mouse4" ) ? HaloButtons.Use : 0)
		| (Input.Keyboard.Down( "g" ) ? HaloButtons.SwitchGrenade : 0));

	protected override bool OnAdding( BaseInventoryComponent inventory )
	{
		// Sandbox normally consumes a second copy of the same prefab.
		if ( Tag?.CanDualWield == true && inventory.Items.OfType<Gen3Weapon>().Count( x => x.WeaponTag == WeaponTag ) < 2 )
			return true;
		return base.OnAdding( inventory );
	}

	protected override void FirstPickedUp()
	{
		if ( Tag?.Magazine( 0 ) is not { } magazine )
		{
			Loaded = Reserve = 0;
		}
		else
		{
			Loaded = Math.Min( magazine.RoundsTotalInitial, magazine.RoundsLoadedMaximum );
			Reserve = Math.Clamp( magazine.RoundsTotalInitial - Loaded, 0, Math.Max( 0, magazine.RoundsInventoryMaximum ) );
		}
		if ( !IsProxy && !string.IsNullOrEmpty( Tag?.PickupSound ) )
			Gen3SoundPlayer.Play( GameIdent, Tag.PickupSound, EyePosition, firstPerson: true, source: GameObject.Id, scale: 1f );
	}

	protected override void Ready()
	{
		// Cool any heat that built up before the weapon was holstered.
		if ( _holsteredAt >= 0 && Heat > 0 && Tag is { } tag )
		{
			var elapsed = MathF.Max( 0f, Time.Now - _holsteredAt );
			var rate = tag.HeatLoss( Overheated, Heat, Age );
			if ( tag.AgeHeatRecoveryPenalty > 0 ) rate *= MathF.Max( 0f, 1f - Age * tag.AgeHeatRecoveryPenalty );
			Heat = MathF.Max( 0f, Heat - rate * elapsed );
			if ( Overheated && Heat <= tag.HeatRecoveryThreshold ) Overheated = false;
		}
		_holsteredAt = -1;

		_state = CombatState.Empty;
		if ( !IsProxy ) _state.Buttons = ClearButtons();
		_sinceReadied = 0;
		_soundedZoom = -1;
		_lastHealth = Owner?.Health ?? -1;
		_airborneTicks = 0;
		ResetZoom();
		StopMelee();
		if ( !IsProxy ) Gen3SoundPlayer.PreloadWeapon( GameIdent, Data, WeaponTag );
	}

	protected override void PutAway()
	{
		// Only rounds already transferred at the keyframe survive a switch.
		if ( !IsProxy && _state.ZoomLevel >= 0 ) PlayZoomSound( -1 );
		if ( !IsProxy && _state.Slot0.Trigger0.Tethered )
		{
			var heldTicks = _state.Slot0.Trigger0.TetherTicks;
			Gen3Shots.Get( Scene )?.ReleaseTether( GameObject, heldTicks );
			ReleaseTetherRemote( heldTicks );
		}
		StopTrackingSound();
		if ( !IsProxy ) Unpair();
		_holsteredAt = Time.Now;
		_pendingAge = 0;
		_soundedZoom = -1;
		_lastHealth = -1;
		_cameraControl = null;
		ResetSupportObserver();
		EndSupportCamera();
		StopMelee();
		DestroyLeftModel();
		_rightAttachments?.Stop( EyePosition, playEnd: false );
		_leftAttachments?.Stop( EyePosition, playEnd: false );
		ChargeLevel = 0;
		_state = CombatState.Empty;
		ResetZoom();
	}

	protected override void Step()
	{
		if ( Loaded < 0 || Reserve < 0 ) return;
		if ( !_state.Holds( 0 ) ) _state.Slot0 = NewSlot();

		// Descope immediately when taking damage, as in Halo 3.
		if ( Owner is { } owner )
		{
			if ( _lastHealth >= 0 && owner.Health < _lastHealth - 0.01f && _state.ZoomLevel >= 0 )
				_state.DesiredZoom = -1;
			_lastHealth = owner.Health;
		}

		_airborneTicks = IsAirborne ? _airborneTicks + 1 : 0;
		MoveMelee();

		var buttons = TakeButtons();
		UpdateHands( ref buttons );
		var grenades = HaloGrenades.For( Owner );
		if ( grenades is not null )
		{
			_state.Frags = grenades.Frags;
			_state.Plasmas = grenades.Plasmas;
			_state.Spikes = grenades.Spikes;
			_state.Firebombs = grenades.Firebombs;
			_state.SelectedGrenade = grenades.Halo3Selection;
		}
		_sim.Data = Data;
		_sim.Tick( ref _state, buttons, EnvironmentFor( buttons ), this );
		_melee.Follow( _state );
		TickView();

		_state.Slot0.Age = MathF.Min( 1, _state.Slot0.Age + _pendingAge );
		_pendingAge = 0;
		Store( _state.Slot0 );
		if ( DualWielding && _state.Holds( 1 ) ) LeftWeapon.Store( _state.Slot1 );
		if ( grenades is not null )
		{
			GiveGrenades( grenades, _state.Frags, _state.Plasmas );
			grenades.Spikes = _state.Spikes;
			grenades.Firebombs = _state.Firebombs;
			grenades.Halo3Selection = SelectedGrenade;
		}
		if ( _soundedZoom != _state.ZoomLevel )
		{
			_soundedZoom = _state.ZoomLevel;
			PlayZoomSound( _soundedZoom );
		}
		UpdateTrackingSound();
	}

	void UpdateTrackingSound()
	{
		if ( IsProxy || Application.IsDedicatedServer ) return;
		var tracking = Tag?.TargetTracking.FirstOrDefault();
		var want = tracking is null ? null : _state.Slot0.Tracking.Phase switch
		{
			TrackingPhase.Locked or TrackingPhase.Decaying => tracking.LockedSound,
			TrackingPhase.Acquiring => tracking.TrackingSound,
			_ => null,
		};
		if ( string.IsNullOrEmpty( want ) )
		{
			StopTrackingSound();
			return;
		}
		if ( _trackingLoopTag != want || _trackingLoop is not { IsActive: true } )
		{
			StopTrackingSound();
			_trackingLoopTag = want;
			_trackingLoop = Gen3SoundPlayer.StartLoop( GameIdent, want, EyePosition, firstPerson: true, source: (GameObject.Id, "tracking") );
		}
		_trackingLoop?.Update( EyePosition, 1f );
	}

	void StopTrackingSound()
	{
		_trackingLoop?.Stop( EyePosition, playEnd: false );
		_trackingLoop = null;
		_trackingLoopTag = null;
	}

	void PlayZoomSound( int level )
	{
		var tag = Tag;
		var player = Data?.Player;
		var own = (tag?.MagnificationLevels ?? 0) > 0;
		var sound = own ? (level >= 0 ? tag.ZoomInSound : tag.ZoomOutSound) : (level >= 0 ? player?.BinocularsZoomInSound : player?.BinocularsZoomOutSound);
		var levels = own ? tag.MagnificationLevels : (player?.BinocularsZoomCount ?? 0);
		var scale = level >= 0 && levels > 1 ? (float)level / (levels - 1) : 1f;
		if ( !string.IsNullOrEmpty( sound ) )
			Gen3SoundPlayer.Play( GameIdent, sound, EyePosition, firstPerson: true, source: GameObject.Id, scale: scale );
	}

	protected override void SendClip( int loaded ) => HostSetClip( loaded );

	[Rpc.Host]
	void HostSetClip( int loaded )
	{
		if ( Rpc.Caller == Network.Owner && loaded >= 0 && loaded <= ClipMaxSize ) Clip1 = loaded;
	}

	public override float Magnification => Zoom.Of( Tag, _state.ZoomLevel, Data?.Player );

	protected override void UpdateOwned()
	{
		Gen3.UI.Gen3WeaponHud.Ensure( Scene );
		if ( IsSupportWeapon && Owner.Controller is { ThirdPerson: false } controller )
		{
			_supportCamera = controller;
			_forcedThirdPerson = true;
			controller.ThirdPerson = true;
		}
	}

	static bool UsableCameraControl( Transform t ) =>
		float.IsFinite( t.Position.x ) && float.IsFinite( t.Position.y ) && float.IsFinite( t.Position.z ) && t.Position.Length < 100f
		&& float.IsFinite( t.Rotation.x ) && float.IsFinite( t.Rotation.y ) && float.IsFinite( t.Rotation.z ) && float.IsFinite( t.Rotation.w );

	protected override void ModifyCamera( CameraComponent camera, ref CameraView view )
	{
		if ( IsSupportWeapon )
			ApplySupportCamera( camera, ref view );

		SteadyAndShake( ref view, Gen3CameraShake.Sample() );

		// Apply Halo 3's animated first-person camera_control node (recoil, melee, reload, ready motion).
		_cameraControl = null;
		var thirdPerson = SeenFromOutside( Owner?.Controller, Scene );
		if ( !thirdPerson && Magnification <= 1 && _rightView?.Pose?.CameraControl is { } control && UsableCameraControl( control ) )
		{
			view.Position += view.Rotation * control.Position;
			view.Rotation *= control.Rotation;
			_cameraControl = control;
		}

		view.FieldOfView = ZoomedVerticalFov( view.FieldOfView, Magnification );
	}

	public override void DrawCrosshair( Painter painter, Vector2 center )
	{
		if ( ReachArmorAbilityController.HidesReticule( Owner ) ) return;
		if ( Gen3.UI.Gen3WeaponHud.DrawsCrosshair ) return;
		if ( _state.ZoomLevel >= 0 && (Tag?.MagnificationLevels ?? 0) > 0 ) return;
		DrawPlainCrosshair( painter, center, _state.Slot0.Barrel0.Error );
	}

	void ICombatEvents.Fired( Hand hand, int slot, int barrel, int shotCount, float error, float dual, float recoil )
	{
		ReachArmorAbilityController.NotifyCombatAction( Owner, fired: true );
		var tag = Data.Weapon( _sim.Current.SlotWeapon( slot ) );
		if ( tag is null ) return;
		var aim = EyeAngles.Forward;
		var target = Halo2.Combat.AutoAim.FindTarget( Halo2Unit.For( Owner.GameObject ), tag, _sim.Current.ZoomLevel,
			EyePosition, aim, RewindContext.None, out var direction, Data.Spartan?.AutoaimWidth ?? 0 );
		var barrelTag = tag.Barrel( barrel );
		Guid targetId;
		if ( tag.TargetTracking is [_, ..] )
		{
			var proj = Data.Projectile( barrelTag?.Projectile );
			var guided = proj is not null && (proj.GuidedAngularVelocityLower > 0 || proj.GuidedAngularVelocityUpper > 0);
			var tracking = _sim.Current.SlotOf( slot ).Tracking;
			targetId = guided && tracking.Locked ? FindTrackTarget( Scene, tracking.Target ) : Guid.Empty;
		}
		else
		{
			targetId = barrelTag?.HasFlag( "tracks fired projectile" ) == true ? target?.GameObject.Id ?? Guid.Empty : Guid.Empty;
		}
		var seed = CombatSim.ShotSeed( (int)HaloTick.Count, Shooter, (int)hand * 2 + barrel );
		var effectIndex = _firingEffects[Math.Clamp( (int)hand * 2 + barrel, 0, 3 )].Next( barrelTag );
		Shoot( hand, barrel, shotCount, direction, seed, error, dual, targetId, effectIndex );
		FireRemote( hand == Hand.Left, barrel, shotCount, direction, seed, error, dual, targetId, effectIndex );

		// Firing camera shake and directional impulse from the barrel's firing damage response (drdf or jpt!).
		var firingEntry = effectIndex >= 0 && barrelTag?.FiringEffects is { Count: > 0 } fe && effectIndex < fe.Count
			? fe[effectIndex] : FiringEffectEntry.ForShot( barrelTag?.FiringEffects, shotCount );
		if ( Data.CameraResponse( firingEntry?.FiringDamage ) is { } firingDamage )
		{
			Gen3CameraShake.Impulse( firingDamage, -aim, EyeAngles.yaw );
			Gen3CameraShake.Apply( firingDamage );
		}

		if ( tag.Trigger( 0 )?.Behavior != "spew-charge" || (barrel == 1 && shotCount == 1) )
			ViewMessage( barrel == 0 ? "fire_1" : "fire_2", hand );
		if ( recoil != 0 && Owner?.Controller is { } controller )
		{
			var eyes = controller.EyeAngles;
			eyes.pitch = Math.Clamp( eyes.pitch - recoil, -85.5f, 85.5f );
			controller.EyeAngles = eyes;
		}
	}

	// Only the equipped owner can cause a shot. The receiving machine resolves its
	// origin, projectile, damage and inherited velocity from its own copy of the holder.
	bool RemoteOwner => Rpc.Caller != Connection.Local && Rpc.Caller == Network.Owner && Owner is { Health: > 0 } && IsActive;

	[Rpc.Broadcast( NetFlags.Unreliable )]
	void FireRemote( bool left, int barrel, int shotCount, Vector3 direction, int seed, float error, float dual, Guid target, int effectIndex )
	{
		if ( RemoteOwner && (!left || (DualWielding && Tag?.CanDualWield == true && LeftWeapon?.Tag?.CanDualWield == true && SameGame( LeftWeapon )))
			&& direction.LengthSquared is > 0.99f and < 1.01f && error is >= -1 and <= 1 && dual is >= 0 and <= 1 )
			Shoot( left ? Hand.Left : Hand.Right, barrel, shotCount, direction.Normal, seed, error, dual, target, effectIndex );
	}

	static GameObject ResolveMuzzleMarker( ModelRenderer renderer, BarrelTag barrel, int shotCount )
	{
		if ( !renderer.IsValid() ) return null;
		var baseName = !string.IsNullOrEmpty( barrel.OptionalBarrelMarkerName ) ? barrel.OptionalBarrelMarkerName : "primary_trigger";
		if ( barrel.HasFlag( "stagger fire across multiple markers" ) && shotCount > 0 )
		{
			var staggered = renderer.GetAttachmentObject( $"{baseName}_{shotCount % 4}" );
			if ( staggered.IsValid() ) return staggered;
		}
		return renderer.GetAttachmentObject( baseName ) ?? renderer.GetAttachmentObject( "primary_trigger" );
	}

	void Shoot( Hand hand, int index, int shotCount, Vector3 direction, int seed, float error, float dual, Guid target, int effectIndex = -1 )
	{
		var left = hand == Hand.Left;
		var path = left ? LeftWeaponTag : WeaponTag;
		if ( Data?.Weapon( path )?.Barrel( index ) is not { } barrel || Data.Projectile( barrel.Projectile ) is not { } projectile ) return;
		var model = left ? _leftModel : WorldModel;
		var renderer = ViewRenderer( hand );
		if ( renderer.IsValid() ) ViewOf( hand ).PlaceMarkers( _lastViewSpread );
		else renderer = model.IsValid() ? model.GetComponent<ModelRenderer>() : null;
		var trigger = ResolveMuzzleMarker( renderer, barrel, shotCount );
		Vector3 muzzle;
		if ( trigger.IsValid() )
		{
			muzzle = trigger.WorldPosition;
		}
		else if ( !IsProxy && Magnification > 1 )
		{
			// When zoomed the FP viewmodel is hidden: offset the visual trail slightly below/right of the eye
			// so Beam Rifle & Sniper contrails don't sit degenerate straight down the camera ray.
			var r = EyeAngles.ToRotation();
			muzzle = EyePosition + r.Forward * 18f + r.Right * 3.5f - r.Up * 4.5f;
		}
		else
		{
			muzzle = EyePosition;
		}
		if ( shotCount <= 1 || !barrel.HasFlag( "use 1 firing effect per burst" ) )
		{
			var entry = effectIndex >= 0 && barrel.FiringEffects is { Count: > 0 } fe && effectIndex < fe.Count
				? fe[effectIndex] : FiringEffectEntry.ForShot( barrel.FiringEffects, shotCount );
			Vector3? beamEnd = null;
			if ( barrel.HasFlag( "beam follows child marker" ) )
			{
				var range = projectile.MaximumRange > 0 ? WorldUnits.ToInches( projectile.MaximumRange ) : WorldUnits.ToInches( 120f );
				var tr = Scene.Trace.Ray( EyePosition, EyePosition + direction * range )
					.WithoutTags( "trigger", "viewmodel", "firstperson", "projectile" )
					.IgnoreGameObjectHierarchy( Owner?.GameObject )
					.Run();
				beamEnd = tr.Hit ? tr.HitPosition : tr.EndPosition;
			}
			HandEffect( hand, entry?.FiringEffect, muzzle, direction, renderer, beamEnd );
		}
		Owner.Controller?.Renderer?.Animation.Parameters.TrySet( "b_attack", true );
		BodyAnimation?.Fired( hand, index );
		var damage = barrel.DualWieldDamageScale > 0 ? 1 + dual * (barrel.DualWieldDamageScale - 1) : 1;
		Gen3Shots.Get( Scene )?.Fire( this, barrel, projectile, direction, seed, error, muzzle,
			IsTracer( barrel.RoundsBetweenTracers, shotCount ), target, damage, left, path, dual );
	}

	void HandEffect( Hand hand, string tag, Vector3 position, Vector3 direction, ModelRenderer renderer = null, Vector3? beamChildEnd = null )
	{
		if ( string.IsNullOrEmpty( tag ) ) return;
		var ownLocalSound = !IsProxy;
		var ownFirstPerson = !IsProxy && !SeenFromOutside( Owner?.Controller, Scene );
		var view = ViewRenderer( hand ).IsValid() ? ViewOf( hand ) : null;
		renderer ??= view?.Gun;
		var dualPan = ownLocalSound && DualWielding ? (hand == Hand.Left ? -1 : 1) : 0;
		var effect = Play( GameIdent, tag, position, direction, firstPerson: ownFirstPerson, localSound: ownLocalSound, dualPan: dualPan, source: (GameObject.Id, hand), owner: Owner?.Controller );
		if ( !effect.IsValid() ) return;
		if ( beamChildEnd is { } endPos )
		{
			foreach ( var child in effect.Children )
			{
				if ( string.Equals( child.Name, "child", StringComparison.OrdinalIgnoreCase ) )
				{
					child.WorldPosition = endPos;
					child.Transform.ClearInterpolation();
				}
			}
		}
		if ( !renderer.IsValid() ) return;
		GameObject Marker( string name ) =>
			beamChildEnd is not null && string.Equals( name, "child", StringComparison.OrdinalIgnoreCase )
				? null
				: (renderer.IsValid() ? renderer.GetAttachmentObject( name ) : null);
		EffectLocations.Place( effect, Marker, '_' );
		view?.Effects.Add( effect, Marker );
	}

	void ICombatEvents.MeleeStarted( MeleeAnimation animation, int strike )
	{
		ReachArmorAbilityController.NotifyCombatAction( Owner, melee: true );
		var airborne = _sim.Current.MeleeAirborne;
		var label = animation switch {
			MeleeAnimation.Dash => airborne ? "melee_dash_airborne" : "melee_dash",
			MeleeAnimation.Lunge when _sim.Current.MeleeTarget == 0 => "melee_lunge_unaimed",
			MeleeAnimation.Lunge => airborne ? "melee_lunge_airborne" : "melee_lunge",
			_ => CombatSim.StrikeLabel( strike )
		};
		ViewMessage( label );
		BodyAction( BodyAct.Melee, Hand.Right, label );
		Owner.Controller?.Renderer?.Animation.Parameters.TrySet( "b_attack", true );
	}

	string MeleeResponseTag( MeleeAnimation animation, bool empty ) =>
		(empty ? Tag?.EmptyMeleeResponse : animation == MeleeAnimation.Lunge ? Tag?.LungeMeleeResponse : Tag?.FirstHitMeleeResponse)
		?? Tag?.PlayerMeleeResponse;

	void ICombatEvents.MeleeStruck( MeleeAnimation animation )
	{
		var aim = EyeAngles.Forward;
		var primary = animation == MeleeAnimation.Lunge;
		var empty = _sim.Current.Slot0.Age >= 1;
		var scale = _sim.Current.MeleeScale;
		var hit = Gen3Shots.Get( Scene )?.Strike( this, aim, primary, empty, scale ) ?? false;
		StrikeRemote( aim, primary, empty, scale );
		if ( hit && !IsProxy && Data?.CameraResponse( MeleeResponseTag( animation, empty ) ) is { } response )
		{
			Gen3CameraShake.Impulse( response, -aim, EyeAngles.yaw );
			Gen3CameraShake.Apply( response );
		}
		if ( primary && !empty ) _pendingAge += Tag.ExternalAgingAmount;
	}

	[Rpc.Broadcast]
	void StrikeRemote( Vector3 aim, bool primary, bool empty, float scale )
	{
		if ( RemoteOwner && aim.LengthSquared is > 0.99f and < 1.01f )
			Gen3Shots.Get( Scene )?.Strike( this, aim.Normal, primary && Tag?.MeleeOnly == true, empty, Math.Clamp( scale, 0f, 1f ) );
	}

	void ICombatEvents.ReloadStarted( Hand hand, int slot, MagazineState state, bool empty )
	{
		ViewMessage( state switch {
			MagazineState.Entering => "reload_enter",
			MagazineState.Continuing => empty ? "reload_continue_empty" : "reload_continue_full",
			_ => empty ? "reload_empty" : "reload_full"
		}, hand );
		HandEffect( hand, Data.Weapon( _sim.Current.SlotWeapon( slot ) )?.Magazine( 0 )?.ReloadingEffect, EyePosition, EyeAngles.Forward );
		BodyAction( BodyAct.Reload, hand );
		Owner.Controller?.Renderer?.Animation.Parameters.TrySet( "b_reload", true );
	}

	void ICombatEvents.DryFired( Hand hand, int slot, int barrel ) =>
		HandEffect( hand, Data.Weapon( _sim.Current.SlotWeapon( slot ) )?.Barrel( barrel )?.FiringEffects.FirstOrDefault()?.EmptyEffect, EyePosition, EyeAngles.Forward );
	void ICombatEvents.Chambered( Hand hand, int slot )
	{
		HandEffect( hand, Data.Weapon( _sim.Current.SlotWeapon( slot ) )?.Magazine( 0 )?.ChamberingEffect, EyePosition, EyeAngles.Forward );
		BodyAction( BodyAct.Chamber, hand );
	}
	void ICombatEvents.ReloadEnded( Hand hand, bool full ) => ViewMessage( "reload_exit", hand );
	void ICombatEvents.Readied( Hand hand, string weapon )
	{
		if ( hand == Hand.Right ) _sinceReadied = 0;
		ViewMessage( "ready", hand );
		BodyAction( BodyAct.Ready, hand );
	}
	void ICombatEvents.PutAway( Hand hand, string weapon )
	{
		ViewMessage( "put_away", hand );
		BodyAction( BodyAct.PutAway, hand );
	}

	void ICombatEvents.Overheated( Hand hand, int slot, bool superRecoil )
	{
		if ( !superRecoil ) ViewMessage( "overheating", hand );
		BodyAction( BodyAct.Overheat, hand );
		var wtag = Data.Weapon( _sim.Current.SlotWeapon( slot ) );
		HandEffect( hand, wtag?.Overheated, EyePosition, EyeAngles.Forward );
		if ( !IsProxy && Data.CameraResponse( wtag?.OverheatedDamageEffect ) is { } ohResponse )
		{
			Gen3CameraShake.Impulse( ohResponse, -EyeAngles.Forward, EyeAngles.yaw );
			Gen3CameraShake.Apply( ohResponse );
		}
	}
	void ICombatEvents.ThrowStarted( int type )
	{
		ReachArmorAbilityController.NotifyCombatAction( Owner, grenade: true );
		ViewMessage( "throw_grenade" );
		BodyAction( BodyAct.Throw );
		if ( Data?.GrenadeThrowingEffects is { Length: > 0 } effects && (uint)type < effects.Length && !string.IsNullOrEmpty( effects[type] ) )
			Play( GameIdent, effects[type], EyePosition, EyeAngles.Forward, firstPerson: !IsProxy, source: GameObject.Id, owner: Owner?.Controller );
	}
	void ICombatEvents.GrenadeToHand( int type ) { }
	void ICombatEvents.GrenadeReleased( int type )
	{
		var aim = EyeAngles.Forward;
		var seed = CombatSim.ShotSeed( (int)HaloTick.Count, Shooter, 4 + type );
		Gen3Shots.Get( Scene )?.Grenade( this, type, aim, seed );
		ThrowRemote( type, aim, seed );
	}

	[Rpc.Broadcast]
	void ThrowRemote( int type, Vector3 aim, int seed )
	{
		if ( RemoteOwner && HaloGrenades.Throwable && type is >= 0 and < 4 && aim.LengthSquared is > 0.99f and < 1.01f )
			Gen3Shots.Get( Scene )?.Grenade( this, type, aim.Normal, seed );
	}
	void ICombatEvents.ThrowEnded() { }
	void ICombatEvents.Swap() { }
	void ICombatEvents.DualPickup() { }

	void ICombatEvents.TetherReleased( Hand hand, int slot, int heldTicks )
	{
		Gen3Shots.Get( Scene )?.ReleaseTether( GameObject, heldTicks );
		ReleaseTetherRemote( heldTicks );
	}

	[Rpc.Broadcast]
	void ReleaseTetherRemote( int heldTicks )
	{
		if ( RemoteOwner )
			Gen3Shots.Get( Scene )?.ReleaseTether( GameObject, Math.Clamp( heldTicks, 0, 3600 ) );
	}

	void ICombatEvents.VentStarted( Hand hand, int slot ) => ViewMessage( "vent_enter", hand );
	void ICombatEvents.VentEnding( Hand hand, int slot ) => ViewMessage( "vent_exit", hand );

	// Plays one of a Gen3 game's effect or sound tags.
	internal static GameObject Play( string game, string tag, Vector3 position, Vector3 forward, Vector3 velocity = default,
		bool looping = false, bool firstPerson = false, int dualPan = 0, object source = null, bool? localSound = null, PlayerController owner = null )
	{
		if ( string.IsNullOrEmpty( tag ) || Application.IsDedicatedServer ) return null;
		var isLocalSound = localSound ?? firstPerson;
		if ( tag.EndsWith( ".snd!", StringComparison.OrdinalIgnoreCase ) )
		{
			Gen3SoundPlayer.Play( game, tag, position, firstPerson: isLocalSound, source: source, scale: 1f, dualPan: dualPan );
			return null;
		}
		var path = HaloPaths.WithoutExtension( tag ) + (looping ? "__loop" : "");
		if ( !tag.EndsWith( ".effe", StringComparison.OrdinalIgnoreCase ) || Gen3Mount.Find( game )?.Combat?.Effects.Get( path ) is not { } prefab ) return null;
		if ( forward.LengthSquared < 0.0001f ) forward = Vector3.Up;
		var go = GameObject.Clone( prefab, new Transform( position, Rotation.LookAt( forward ) ), null, false );
		if ( !go.IsValid() ) return null;
		go.MakeLocal();
		if ( source is not null )
			Gen3ParticleEffects.SetSoundSource( go, source );
		if ( owner is not null )
			Gen3ParticleEffects.SetOwner( go, owner );
		if ( firstPerson )
			go.Tags.Add( Gen3ParticleEffects.FirstPersonTag );
		if ( isLocalSound )
		{
			go.Tags.Add( Gen3ParticleEffects.LocalSoundTag );
			if ( dualPan < 0 ) go.Tags.Add( "halo3_fp_left" );
			else if ( dualPan > 0 ) go.Tags.Add( "halo3_fp_right" );
		}
		EffectLocations.Aim( go, forward, velocity );
		go.Enabled = true;
		return go;
	}
}
