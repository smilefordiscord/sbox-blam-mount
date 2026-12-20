using System;
using System.Collections.Generic;
using System.Linq;
using Halo2.Combat;
using Halo2.Data;
using HaloShared;
using Sandbox.Mounting.Blam;
using Sandbox.Mounting.Blam.Gen3;

namespace HaloWeapons;

public sealed partial class Gen3Weapon
{
	// Current primary barrel error in [0, 1], read by Reach's blooming CHUD reticles.
	public float WeaponError => _state.Slot0.Barrel0.Error;

	// Halo 3's exact state transition blend durations (first_person_weapons.cpp).
	static float BlendSecondsFor( string label ) => label switch
	{
		"fire_1" or "fire_2" or "ready" or "overheated" or "misfire_1" or "misfire_2" or "ready_overheated" or "reload_exit" => 0f,
		"melee" or "melee_1sthit" or "reload_empty" or "reload_full" or "reload_enter"
			or "melee_strike_1" or "melee_strike_2" or "melee_strike_3" or "melee_strike_4" => Gen3FirstPersonPose.ShortBlend,
		_ => Gen3FirstPersonPose.LongBlend,
	};

	static bool IsLoopingAction( HandView part, in WeaponSlotState slot, WeaponTag tag ) => part.Action switch
	{
		"idle" => true,
		"overheated" => slot.Overheated,
		"overheating" => slot.Overheated && part.Clip( "overheated" ) is null,
		"vent_loop" => slot.Venting is VentingState.Held or VentingState.Released,
		"overcharged" => slot.Trigger0.Phase == TriggerPhase.Charged || slot.Trigger1.Phase == TriggerPhase.Charged,
		"fire_1" or "fire_2" => tag?.HasFlag( "loop fp firing animation" ) == true && part.FireHold > 0,
		_ => false,
	};

	static bool HoldsLastFrame( string label ) => label is "put_away"
		or "reload_enter" or "reload_continue_empty" or "reload_continue_full";

	const int FireHoldTicks = 4; // Halo 3 first_person_weapons.cpp:955 (state_timer = 4 ticks at 30 Hz)
	const int NeedlerRampStartTick = 44;
	const float NeedlerRampTicks = 5f;

	// Per-hand first-person animation, posing, cue and attachment state.
	sealed class HandView( FirstPersonViews views, string weapon, bool dual, bool left, bool elite )
	{
		public readonly FirstPersonViews Views = views;
		public readonly string Weapon = weapon;
		public readonly bool Left = left;
		public readonly bool Elite = elite;
		public bool Dual = dual;
		public GameObject Root;
		public SkinnedModelRenderer Arms, Gun;
		public Gen3FirstPersonPose Pose;
		public WeaponDisplay Display;
		public FirstPersonViews.ViewData ViewData;

		public string Action = "idle";
		public FirstPersonViews.ActionVariant Variant;
		public string Sequence;
		public int Frame, DrawFrom;
		public int Frames = 1;
		public int LoopFrame;
		public bool JustStarted;
		public bool DisableOverlays;
		public bool Hold;
		public int FireHold;
		public int ReloadElapsedTicks;
		public float ShownRounds, ShownRoundsPrev;

		public bool Visible;
		public bool Revealed;
		public bool PosedLastFrame;
		public int RevealWaits;

		public FirstPersonViews.ActionVariant Audio;
		public int NextSound;
		public int NextEffect;
		public readonly List<SoundHandle> Sounds = new();
		public readonly CarriedEffects Effects = new( '_' );

		public FirstPersonViews.ActionClip Clip( string label ) => Views?.Action( Weapon, label, Dual, Elite );

		public Transform AnimationRoot()
		{
			var t = Gun.SceneModel.IsValid() ? Gun.SceneModel.Transform : Gun.WorldTransform;
			return t.WithScale( MathF.Max( t.Scale.x, MathF.Max( t.Scale.y, t.Scale.z ) ) );
		}

		public void PlaceMarkers( Transform cameraSpread )
		{
			if ( !Gun.SceneModel.IsValid() || Gun.Model is null ) return;
			var root = AnimationRoot();
			var scale = cameraSpread.Scale;
			foreach ( var attachment in Gun.Model.Attachments.All )
			{
				if ( attachment.Bone is null ) continue;
				var marker = Gun.GetAttachmentObject( attachment );
				if ( !marker.IsValid() ) continue;
				Transform local;
				if ( Pose?.GunModelBone( attachment.Bone.Index ) is { } posed )
				{
					local = posed.ToWorld( attachment.LocalTransform );
				}
				else if ( Gun.TryGetBoneTransformAnimation( attachment.Bone, out var animated ) )
				{
					local = root.ToLocal( animated ).ToWorld( attachment.LocalTransform );
				}
				else
				{
					continue;
				}
				marker.WorldPosition = Gun.WorldTransform.PointToWorld( local.Position );
				// Transform forward & up axes through the non-uniform (1, spread, spread) viewmodel scale so
				// muzzle flashes and beams aim along the spread-projected barrel instead of off-angle.
				var f = local.Rotation.Forward;
				var u = local.Rotation.Up;
				var sf = new Vector3( f.x * scale.x, f.y * scale.y, f.z * scale.z ).Normal;
				var su = new Vector3( u.x * scale.x, u.y * scale.y, u.z * scale.z ).Normal;
				marker.WorldRotation = Gun.WorldRotation * Rotation.LookAt( sf, su );
			}
		}

		public void Destroy()
		{
			Effects.Drop();
			Pose?.Destroy();
			foreach ( var sound in Sounds ) if ( sound.IsValid ) sound.Stop( 0.03f );
			Sounds.Clear();
			if ( Root.IsValid() ) Root.Destroy();
		}

		public void Show( bool visible )
		{
			if ( Visible && !visible )
			{
				Effects.Drop();
				Pose?.Hidden();
				Revealed = false;
				PosedLastFrame = false;
				RevealWaits = 0;
			}
			Visible = visible;
			var draw = visible && Revealed;
			if ( Gun.IsValid() && Gun.SceneObject.IsValid() ) Gun.SceneObject.RenderingEnabled = draw;
			if ( Arms.IsValid() && Arms.SceneObject.IsValid() ) Arms.SceneObject.RenderingEnabled = draw;
		}

		public void UpdateReveal()
		{
			if ( !Visible || Revealed ) return;
			if ( Pose is not null )
			{
				if ( !Pose.Primed ) { PosedLastFrame = false; if ( ++RevealWaits <= 30 ) return; }
				else if ( !PosedLastFrame ) { PosedLastFrame = true; return; }
			}
			else if ( Arms.IsValid() && ++RevealWaits <= 2 )
			{
				return;
			}
			Revealed = true;
			if ( Gun.IsValid() && Gun.SceneObject.IsValid() ) Gun.SceneObject.RenderingEnabled = true;
			if ( Arms.IsValid() && Arms.SceneObject.IsValid() ) Arms.SceneObject.RenderingEnabled = true;
		}
	}

	HandView _rightView, _leftView;
	Gen3WeaponAttachments _rightAttachments, _leftAttachments;
	readonly FirstPersonSway _sway = new();
	readonly FirstPersonOverlayFade _overlayFade = new();
	readonly Gen3IdleTimer _idleTimer = new();
	Transform _lastViewSpread = default;

	// The camera_control pose ModifyCamera moved this frame's camera by (removed before placing the viewmodel to prevent feedback).
	Transform? _cameraControl;

	HandView ViewOf( Hand hand ) => hand == Hand.Left ? _leftView : _rightView;

	ModelRenderer ViewRenderer( Hand hand ) =>
		ViewOf( hand ) is { Visible: true } part && part.Gun.IsValid() ? part.Gun : null;

	protected override void CreateViewModel()
	{
		DestroyViewModel();
		if ( IsProxy || Owner is null || Application.IsDedicatedServer || Tag is null ) return;
		SyncAttachments();
		if ( IsSupportWeapon ) return;
		_sway.Reset();
		_idleTimer.Reset();
		_rightView = CreateHand( WeaponTag, DualWielding, false );
		if ( DualWielding ) _leftView = CreateHand( LeftWeaponTag, true, true );
	}

	void SyncAttachments()
	{
		if ( IsProxy || Application.IsDedicatedServer || Data is null ) return;
		var rightPan = DualWielding ? 1 : 0;
		if ( _rightAttachments is null || _rightAttachments.WeaponPath != WeaponTag )
		{
			_rightAttachments?.Stop( EyePosition, playEnd: false );
			_rightAttachments = string.IsNullOrEmpty( WeaponTag ) ? null
				: new Gen3WeaponAttachments( Data, WeaponTag, (GameObject.Id, Hand.Right), firstPerson: !IsSupportWeapon, dualPan: rightPan, localSound: true );
		}
		var left = DualWielding ? LeftWeaponTag : null;
		if ( left is null )
		{
			_leftAttachments?.Stop( EyePosition, playEnd: false );
			_leftAttachments = null;
		}
		else if ( _leftAttachments is null || _leftAttachments.WeaponPath != left )
		{
			_leftAttachments?.Stop( EyePosition, playEnd: false );
			_leftAttachments = new Gen3WeaponAttachments( Data, left, (GameObject.Id, Hand.Left), firstPerson: true, dualPan: -1 );
		}
	}

	bool WantEliteHands( string weapon ) =>
		string.Equals( GameIdent, "haloreach", StringComparison.OrdinalIgnoreCase )
		&& Views?.HasElite( weapon ) == true
		&& HaloBodyPose.IsEliteModel( Owner?.Controller?.Renderer?.Model );

	void SyncHands()
	{
		SyncAttachments();
		if ( _rightView is null ) return;
		var wantElite = WantEliteHands( WeaponTag );
		if ( _rightView.Weapon != WeaponTag || _rightView.Elite != wantElite )
		{
			_rightView.Destroy();
			_rightView = CreateHand( WeaponTag, DualWielding, false );
		}
		else if ( _rightView.Dual != DualWielding )
		{
			_rightView.Dual = DualWielding;
			_rightView.Pose?.SetDual( DualWielding );
			PlayAction( _rightView, "idle" );
		}
		var left = DualWielding ? LeftWeaponTag : null;
		if ( _leftView?.Weapon == left ) return;
		_leftView?.Destroy();
		_leftView = left is null ? null : CreateHand( left, true, true );
	}

	HandView CreateHand( string weapon, bool dual, bool left )
	{
		if ( Data?.Weapon( weapon ) is not { } tag ) return null;
		var elite = !dual && WantEliteHands( weapon );
		var views = Views;
		var part = new HandView( views, weapon, dual, left, elite );
		Model arms = null, gun = null;
		if ( views is not null && part.Clip( "idle" ) is not null )
		{
			var armsPath = views.ModelPath( weapon, true, elite );
			var gunPath = views.ModelPath( weapon, false, elite );
			using var prewarm = ModelPrewarm.Start( [armsPath, gunPath] );
			arms = Model.Load( armsPath );
			gun = Model.Load( gunPath );
		}
		var animated = arms is { IsError: false, AnimationCount: > 0 } && gun is { IsError: false, AnimationCount: > 0 };
		if ( !animated ) gun = MountResources.LoadModel( GameIdent, tag.Model );
		if ( gun is null || gun.IsError ) return null;

		part.Root = Scene.CreateObject( false );
		part.Root.Name = left ? "halo 3 left view model" : "halo 3 view model";
		part.Root.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		part.Root.Tags.Add( "viewmodel", "firstperson" );
		if ( animated ) part.Arms = AddPart( part.Root, arms, "arms" );
		part.Gun = AddPart( part.Root, gun, "weapon" );
		part.Gun.CreateAttachments = true;
		part.Display = new WeaponDisplay( part.Gun );
		part.ViewData = Views?.DataFor( weapon, elite );
		if ( animated && part.ViewData is not null )
			part.Pose = Gen3FirstPersonPose.Create( part.Arms, part.Gun, part.ViewData, dual, left );
		part.Root.Enabled = true;
		part.Show( false );
		part.ShownRounds = part.ShownRoundsPrev = left ? (LeftWeapon?.Loaded ?? 0) : Math.Max( 0, Loaded );
		PlayAction( part, "ready", playSound: true );
		return part;
	}

	static SkinnedModelRenderer AddPart( GameObject root, Model model, string name )
	{
		var part = new GameObject( root, true, name );
		part.Tags.Add( "viewmodel", "firstperson" );
		var renderer = part.AddComponent<SkinnedModelRenderer>();
		renderer.UseAnimGraph = false;
		renderer.Model = model;
		renderer.PlaybackRate = 0;
		renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
		renderer.RenderOptions.Game = false;
		renderer.RenderOptions.Overlay = true;
		renderer.Attributes.Set( "HaloSunShadows", 0f );
		renderer.Attributes.Set( "HaloOverlayOnly", 1f );
		return renderer;
	}

	protected override void DestroyViewModel()
	{
		_rightView?.Destroy();
		_leftView?.Destroy();
		_rightView = _leftView = null;
		_rightAttachments?.Stop( EyePosition, playEnd: false );
		_leftAttachments?.Stop( EyePosition, playEnd: false );
		_rightAttachments = _leftAttachments = null;
		_cameraControl = null;
		base.DestroyViewModel();
	}

	// Called once per 30 Hz HaloTick from Step(). Drives sway springs, moving bob, overlay fade,
	// idle posing timer, animation frame stepping, and weapon attachment loops/effects.
	void TickView()
	{
		if ( IsProxy || Application.IsDedicatedServer ) return;
		SyncHands();

		var throttle = new Vector2( Input.AnalogMove.x, Input.AnalogMove.y );
		var grounded = Owner?.Controller?.IsOnGround ?? true;
		_sway.Tick( throttle, EyeAngles, Tag );

		var rightSlot = _state.SlotOf( _state.ActiveSlot );
		var leftSlot = _state.SlotOf( _state.LeftSlot );

		TickHand( _rightView, Hand.Right, rightSlot, throttle.Length, grounded );
		TickHand( _leftView, Hand.Left, leftSlot, throttle.Length, grounded );

		var disable = (_rightView?.DisableOverlays ?? false) || (_leftView?.DisableOverlays ?? false);
		_overlayFade.Tick( !disable );

		// Idle posing fidget (single-wield right hand).
		if ( _rightView is not null && !DualWielding && _rightView.Clip( "posing" ) is not null )
		{
			var wantsFire = (_state.Buttons & HaloButtons.Fire) != 0;
			var wantsGrenade = (_state.Buttons & HaloButtons.Grenade) != 0;
			var idleChange = _idleTimer.Tick( Data?.Player, _sway, wantsFire, wantsGrenade, _state.ZoomLevel,
				_rightView.Action == "idle", _rightView.Action == "posing" );
			if ( idleChange == FirstPersonIdle.Change.Pose ) PlayAction( _rightView, "posing", justStarted: false );
			else if ( idleChange == FirstPersonIdle.Change.Idle ) PlayAction( _rightView, "idle", justStarted: false );
		}

		// Update weapon object attachments (SMG loop, Sentinel Beam, Flamethrower, Sword hum/activate, Plasma/Laser charge, Beam overheat, Turret spin).
		// When viewing from outside (3P or support weapon), WorldModel handles visuals so 1P only runs local audio.
		var inFirstPerson = !SeenFromOutside( Owner?.Controller, Scene ) && !IsSupportWeapon;
		UpdateHandAttachments( _rightAttachments, Hand.Right, rightSlot, inFirstPerson ? _rightView?.Gun : WorldModel?.GetComponent<ModelRenderer>(), visualsEnabled: inFirstPerson );
		UpdateHandAttachments( _leftAttachments, Hand.Left, leftSlot, inFirstPerson ? _leftView?.Gun : _leftModel?.GetComponent<ModelRenderer>(), visualsEnabled: inFirstPerson );
	}

	Gen3WeaponAttachments.Inputs BuildAttachmentInputs( Hand hand, in WeaponSlotState slot, WeaponTag tag )
	{
		var isLeft = hand == Hand.Left;
		var fireBit = isLeft ? CombatButtons.FireLeft : HaloButtons.Fire;
		var triggerDown = (_state.Buttons & fireBit) != 0;
		var b = slot.Barrel0;
		var primaryFiring = b.Phase == BarrelPhase.Firing ? MathF.Max( b.RateOfFire, 0.001f ) : 0f;
		var mag = tag?.Magazine( 0 );
		var ammo = mag is { RoundsLoadedMaximum: > 0 } ? (float)slot.Loaded / mag.RoundsLoadedMaximum : (slot.Age < 0.9999f ? 1f : 0f);
		var charge = HandChargeLevel( hand, slot, tag );
		var venting = slot.Venting != VentingState.None;
		var ventingTime = venting && tag?.HeatVentingTime > 0
			? Math.Clamp( slot.VentingTicks * WorldUnits.TickInterval / tag.HeatVentingTime, 0f, 1f ) : 0f;
		var tether = !isLeft ? TetherStatus : default;
		return new Gen3WeaponAttachments.Inputs(
			PrimaryFiring: primaryFiring,
			DualWielding: DualWielding,
			IsLeft: isLeft,
			TriggerDown: triggerDown,
			Ammunition: ammo,
			Charge: charge,
			Heat: slot.Heat,
			Age: slot.Age,
			Overheated: slot.Overheated,
			SinceReadied: _sinceReadied,
			TurnOnTime: tag?.TurnOnTime ?? 0f,
			Venting: venting,
			VentingTime: ventingTime,
			PrimaryRateOfFire: b.RateOfFire,
			TetherActive: tether.Active,
			TetherArmed: tether.Armed );
	}

	void UpdateHandAttachments( Gen3WeaponAttachments attachments, Hand hand, in WeaponSlotState slot, ModelRenderer renderer, bool visualsEnabled = true )
	{
		if ( attachments is null ) return;
		var tag = Data?.Weapon( attachments.WeaponPath );
		var inputs = BuildAttachmentInputs( hand, slot, tag );
		attachments.Update( inputs, EyePosition, EyeAngles.Forward, renderer, Owner?.GameObject ?? GameObject, visualsEnabled: visualsEnabled, owner: Owner?.Controller );
	}

	static float HandChargeLevel( Hand hand, in WeaponSlotState slot, WeaponTag tag )
	{
		var trigger = tag?.Trigger( 0 );
		if ( trigger is null || trigger.ChargingTime <= 0 ) return 0f;
		return slot.Trigger0.Phase switch
		{
			TriggerPhase.Charged => 1f,
			TriggerPhase.Charging => Math.Clamp( 1f - slot.Trigger0.Timer / (trigger.ChargingTime * WorldUnits.TicksPerSecond), 0f, 1f ),
			_ => 0f,
		};
	}

	static int HandOverheatTicksLeft( in WeaponSlotState slot, WeaponTag tag )
	{
		if ( tag is null || !slot.Overheated ) return 0;
		var rate = tag.HeatLoss( true, slot.Heat, slot.Age );
		var loss = rate * WorldUnits.TickInterval;
		if ( tag.AgeHeatRecoveryPenalty > 0 ) loss *= 1f - slot.Age * tag.AgeHeatRecoveryPenalty;
		return loss > 0 ? (int)MathF.Ceiling( (slot.Heat - tag.HeatRecoveryThreshold) / loss ) : int.MaxValue;
	}

	void TickHand( HandView part, Hand hand, in WeaponSlotState slot, float throttle, bool grounded )
	{
		if ( part is null ) return;
		var tag = Data?.Weapon( part.Weapon );

		// Needler ammunition ramp: during reload_empty/reload_full, ticks >= 44 interpolate crystals over 5 ticks.
		part.ShownRoundsPrev = part.ShownRounds;
		var reloading = part.Action is "reload_empty" or "reload_full";
		if ( reloading ) part.ReloadElapsedTicks++;
		else part.ReloadElapsedTicks = 0;

		if ( tag?.WeaponType == "needler" && reloading && part.ReloadElapsedTicks >= NeedlerRampStartTick )
		{
			var mag = tag.Magazine( 0 );
			var max = Math.Min( slot.Loaded + slot.Reserve, mag?.RoundsLoadedMaximum ?? slot.Loaded );
			var t = Math.Clamp( (part.ReloadElapsedTicks - NeedlerRampStartTick) / NeedlerRampTicks, 0f, 1f );
			part.ShownRounds = slot.Loaded + (max - slot.Loaded) * t;
		}
		else
		{
			part.ShownRounds = slot.Loaded;
		}

		var charge = HandChargeLevel( hand, slot, tag );
		var overcharged = slot.Trigger0.Phase == TriggerPhase.Charged || slot.Trigger1.Phase == TriggerPhase.Charged;

		// Proactive overheat exit: start o_h_exit early so vent closing finishes right at recovery.
		if ( slot.Overheated && part.Action is "overheating" or "overheated" && part.Clip( "o_h_exit" ) is { } exitClip )
		{
			if ( exitClip.Timing.Frames >= HandOverheatTicksLeft( slot, tag ) )
				PlayAction( part, "o_h_exit" );
		}

		// Plasma Pistol overcharged hold state (never play button_press; Spartan Laser charges in fire_1/idle).
		if ( !slot.Overheated && overcharged )
		{
			if ( part.Clip( "overcharged" ) is not null && part.Action is "idle" or "posing" )
				PlayAction( part, "overcharged" );
		}
		else if ( !overcharged && part.Action == "overcharged" )
		{
			PlayAction( part, "idle" );
		}

		if ( part.FireHold > 0 ) part.FireHold--;

		// Step animation frame by 1 tick at 30 Hz, matching Halo 3 where objects_update sets states (e.g. fire_1)
		// at frame 0 and first_person_weapon_update advances them 0 -> 1 in the same tick, firing cues in [start, end).
		var justStarted = part.JustStarted;
		part.JustStarted = false;
		if ( !justStarted ) part.Pose?.ClearJump();

		if ( part.Hold )
		{
			part.DrawFrom = part.Frame;
			var reloadActive = slot.Magazine is MagazineState.Entering or MagazineState.Continuing or MagazineState.Reloading;
			if ( part.Action is "reload_enter" or "reload_continue_empty" or "reload_continue_full" && !reloadActive )
				PlayAction( part, part.Clip( "reload_exit" ) is not null ? "reload_exit" : "idle", justStarted: false );
			else if ( part.Action == "put_away" && !_state.PuttingAway && !(part.Left && _state.PuttingAwayLeft) )
				PlayAction( part, "idle", justStarted: false );
		}
		else
		{
			var startFrame = part.Frame;
			PlayCues( part, startFrame );
			part.Frame++;
			part.DrawFrom = justStarted ? part.Frame : startFrame;

			if ( part.Frame >= part.Frames )
			{
				PlayCues( part, int.MaxValue );
				var loops = IsLoopingAction( part, slot, tag );

				if ( loops )
				{
					part.Pose?.Jumped();
					if ( part.LoopFrame == 0 && part.Clip( part.Action ) is { Variants.Length: > 1 } clip )
					{
						var v = clip.PickVariant();
						if ( v is not null )
						{
							part.Variant = v;
							part.Sequence = FirstPersonViews.Sequence( v.Name, part.Dual, part.Left );
							part.Frames = Math.Max( 1, v.Timing.Frames );
							part.LoopFrame = Math.Clamp( v.LoopFrame, 0, Math.Max( 0, part.Frames - 1 ) );
							part.DisableOverlays = v.DisableOverlays;
							part.Audio = v;
						}
					}
					part.Frame = Math.Clamp( part.LoopFrame, 0, Math.Max( 0, part.Frames - 1 ) );
					part.DrawFrom = part.Frame;
					part.NextSound = 0;
					part.NextEffect = 0;
					PlayCues( part, part.Frame );
				}
				else if ( HoldsLastFrame( part.Action ) )
				{
					part.Frame = part.Frames - 1;
					part.DrawFrom = part.Frame;
					part.Hold = true;
				}
				else
				{
					// Natural end-of-action transitions matching Halo 3 first_person_weapon_next_state (runs after update_state_animation).
					var next = NextStateAfter( part, slot );
					PlayAction( part, next, justStarted: false );
				}
			}
		}

		// Step procedural pose (moving bob, overcharged_jitter, Reach New Function Overlays, state blend).
		Func<string, float> evalFunction = null;
		if ( part.ViewData?.FunctionOverlays is { Length: > 0 } )
		{
			var att = hand == Hand.Left ? _leftAttachments : _rightAttachments;
			if ( att is not null )
			{
				var fnInputs = BuildAttachmentInputs( hand, slot, tag );
				evalFunction = name => att.Evaluate( name, fnInputs );
			}
		}
		part.Pose?.Tick( throttle, grounded, part.Action == "idle", part.Action == "overcharged", charge, evalFunction );
	}

	static string NextStateAfter( HandView part, in WeaponSlotState slot )
	{
		if ( part.Action == "melee_dash" && part.Clip( "melee_lunge" ) is not null ) return "melee_lunge";
		if ( part.Action == "melee_dash_airborne" && part.Clip( "melee_lunge_airborne" ) is not null ) return "melee_lunge_airborne";
		if ( part.Action is "overheating" or "ready_overheated" or "throw_overheated" or "fire_2" )
		{
			if ( slot.Overheated && part.Clip( "overheated" ) is not null ) return "overheated";
			if ( part.Action != "fire_2" && part.Clip( "o_h_exit" ) is not null ) return "o_h_exit";
		}
		if ( part.Action == "overheated" && part.Clip( "o_h_exit" ) is not null ) return "o_h_exit";
		// The exit starts a tick or two before the weapon recovers, so it never falls back into the overheated loop.
		if ( part.Action == "o_h_exit" ) return "idle";
		if ( part.Action == "vent_enter" )
		{
			if ( slot.Venting is VentingState.Held or VentingState.Released && part.Clip( "vent_loop" ) is not null ) return "vent_loop";
			if ( part.Clip( "vent_exit" ) is not null ) return "vent_exit";
			return "idle";
		}
		if ( part.Action == "vent_loop" ) return part.Clip( "vent_exit" ) is not null ? "vent_exit" : "idle";
		if ( part.Action == "vent_exit" ) return "idle";
		if ( slot.Overheated )
		{
			if ( part.Clip( "overheated" ) is not null ) return "overheated";
			if ( part.Clip( "overheating" ) is not null ) return "overheating";
		}
		return "idle";
	}

	void ViewMessage( string label, Hand hand = Hand.Right )
	{
		SyncHands();
		if ( ViewOf( hand ) is not { } part ) return;
		var tag = Data?.Weapon( part.Weapon );

		if ( label is "fire_1" or "fire_2" )
		{
			_sway.Fired( hand );
			var held = part.FireHold > 0;
			part.FireHold = FireHoldTicks;
			// Automatic weapons flagged "loop fp firing animation" keep looping smoothly instead of restarting frame 0 every shot.
			if ( part.Action == label && tag?.HasFlag( "loop fp firing animation" ) == true && !part.Hold )
				return;
			if ( part.Action == label && held && tag?.HasFlag( "hold fp firing animation" ) == true )
				return;
		}

		// Halo 3 first_person_weapons.cpp:836-840: Plasma Pistol & Spartan Laser finish fire_2 before entering overheated.
		if ( label == "overheating" && part.Action == "fire_2" && part.Frame < part.Frames - 1
			&& tag?.WeaponType is "plasma pistol" or "splaser" )
			return;

		if ( _state.SlotOf( _state.HandSlot( hand ) ).Overheated )
		{
			if ( label == "ready" && part.Clip( "ready_overheated" ) is not null ) label = "ready_overheated";
			if ( label == "throw_grenade" && part.Clip( "throw_overheated" ) is not null ) label = "throw_overheated";
		}

		// Don't restart ready / ready_overheated if already playing (e.g. CreateHand + Readied on the same equip).
		if ( label == part.Action && label is "ready" or "ready_overheated" )
			return;

		// Reload and overheat fallbacks when a graph omits a variant (Reach shotgun has no reload_exit; laser/designator have overheated without overheating).
		if ( part.Clip( label ) is null )
		{
			if ( label == "reload_full" && part.Clip( "reload_empty" ) is not null ) label = "reload_empty";
			else if ( label == "reload_empty" && part.Clip( "reload_full" ) is not null ) label = "reload_full";
			else if ( label == "reload_exit" ) label = "idle";
			else if ( label == "overheating" && part.Clip( "overheated" ) is not null ) label = "overheated";
		}

		PlayAction( part, label );
	}

	void PlayAction( HandView part, string label, bool playSound = true, bool justStarted = true )
	{
		var clip = part.Clip( label );
		if ( clip is null && part.Arms.IsValid() ) return;

		var previousAction = part.Action;
		var blend = BlendSecondsFor( label );
		var interruptingReload = label == "fire_1" && previousAction.StartsWith( "reload", StringComparison.OrdinalIgnoreCase );
		if ( interruptingReload || label is "ready" or "melee_strike_1" or "melee_strike_2" or "melee_strike_3" or "melee_strike_4" or "melee_lunge" or "melee_lunge_airborne" or "melee_lunge_unaimed" )
		{
			part.Pose?.CancelInterpolation();
			if ( interruptingReload ) blend = 0f;
		}

		if ( blend > 0f ) part.Pose?.StartInterpolation( Gen3FirstPersonPose.BlendTicks( blend ) );
		else part.Pose?.Jumped();

		// Stop active animation sounds when interrupted by a different state (preserving continuous reload/overheat transitions).
		var keepSounds = label == previousAction
			|| label is "reload_continue_empty" or "reload_continue_full" or "reload_exit" or "overheated" or "o_h_exit" or "vent_loop" or "vent_exit"
			|| previousAction is "overheating" or "vent_enter";
		if ( !keepSounds )
		{
			foreach ( var sound in part.Sounds ) if ( sound.IsValid ) sound.Stop( 0.04f );
			part.Sounds.Clear();
		}

		var variant = clip?.PickVariant();
		part.Action = label;
		part.Variant = variant;
		part.Audio = playSound ? variant : null;
		part.NextSound = 0;
		part.NextEffect = 0;
		part.Frame = 0;
		part.DrawFrom = 0;
		part.JustStarted = justStarted;
		part.Hold = false;
		part.Sequence = FirstPersonViews.Sequence( variant?.Name ?? clip?.Name, part.Dual, part.Left );
		part.Frames = Math.Max( 1, variant?.Timing.Frames ?? clip?.Timing.Frames ?? (label.StartsWith( "fire_" ) ? 5 : 30) );
		part.LoopFrame = Math.Clamp( variant?.LoopFrame ?? clip?.LoopFrame ?? 0, 0, Math.Max( 0, part.Frames - 1 ) );
		part.DisableOverlays = variant?.DisableOverlays ?? clip?.DisableOverlays ?? false;
		PlayCues( part, 0 );
	}

	void PlayCues( HandView part, int frame )
	{
		if ( part.Audio is not { } variant ) return;
		var dualPan = DualWielding ? (part.Left ? -1 : 1) : 0;
		var source = (GameObject.Id, part.Left ? Hand.Left : Hand.Right);

		while ( part.NextSound < variant.Sounds.Length && variant.Sounds[part.NextSound].Frame <= frame )
		{
			var cue = variant.Sounds[part.NextSound++];
			if ( !cue.ForHand( part.Left ) ) continue;
			var handle = Gen3SoundPlayer.Play( GameIdent, cue.Path, EyePosition, firstPerson: true, source: source, scale: 1f, dualPan: dualPan );
			if ( handle is not null && handle.IsValid )
			{
				part.Sounds.RemoveAll( s => !s.IsValid || s.IsStopped || s.Finished );
				part.Sounds.Add( handle );
			}
		}

		while ( part.NextEffect < variant.Effects.Length && variant.Effects[part.NextEffect].Frame <= frame )
		{
			var cue = variant.Effects[part.NextEffect++];
			if ( !cue.ForHand( part.Left ) ) continue;
			var effect = Play( GameIdent, cue.Path + ".effe", EyePosition, EyeAngles.Forward, firstPerson: part.Visible, dualPan: dualPan, owner: Owner?.Controller );
			if ( effect.IsValid() && part.Gun.IsValid() )
			{
				GameObject Marker( string name ) => part.Gun.IsValid() ? part.Gun.GetAttachmentObject( name ) : null;
				EffectLocations.Place( effect, Marker, '_' );
				part.Effects.Add( effect, Marker );
			}
		}
	}

	// Returns the centered offset when non-zero, otherwise falls back to the lowered offset (Halo 3 and Reach field names).
	static Vector3 WeaponViewOffset( WeaponTag tag )
	{
		if ( tag is null ) return Vector3.Zero;
		static bool NonZero( float[] v ) => v is { Length: >= 3 } && (v[0] != 0 || v[1] != 0 || v[2] != 0);
		if ( NonZero( tag.FirstPersonWeaponOffsetOverride ) ) return WorldUnits.ToWorld( tag.FirstPersonWeaponOffsetOverride );
		if ( NonZero( tag.CenteredFirstPersonWeaponOffset ) ) return WorldUnits.ToWorld( tag.CenteredFirstPersonWeaponOffset );
		if ( NonZero( tag.FirstPersonWeaponOffset ) ) return WorldUnits.ToWorld( tag.FirstPersonWeaponOffset );
		return WorldUnits.ToWorld( tag.LoweredFirstPersonWeaponOffset );
	}

	protected override void PlaceViewModel( CameraComponent camera, in CameraView view )
	{
		SyncHands();
		var visible = Magnification <= 1 && !SeenFromOutside( Owner?.Controller, Scene )
			&& !ReachArmorAbilityController.HidesWeapon( Owner );

		// Undo camera_control motion applied in ModifyCamera so the node doesn't feed back into itself.
		var baseView = new Transform( view.Position, view.Rotation );
		if ( visible && _cameraControl is { } c )
		{
			var back = c.Rotation.Inverse;
			baseView = baseView.ToWorld( new Transform( -(back * c.Position), back ) );
		}

		// Scale the centered offset and both models in the camera's transverse axes.
		var spread = global::Blam.Gen3.FirstPersonWeapon.ViewSpread( camera.ViewVerticalFieldOfView(), Mount?.Game.ReferenceFovDegrees ?? 70f );
		var at = new Transform( baseView.Position, baseView.Rotation, new Vector3( 1f, spread, spread ) );
		_lastViewSpread = at;

		PlaceHand( _rightView, Hand.Right, _state.SlotOf( _state.ActiveSlot ), at, visible );
		PlaceHand( _leftView, Hand.Left, _state.SlotOf( _state.LeftSlot ), at, visible );
	}

	void PlaceHand( HandView part, Hand hand, in WeaponSlotState slot, Transform at, bool visible )
	{
		if ( part is null || !part.Root.IsValid() || !part.Gun.IsValid() ) return;
		part.Show( visible );
		if ( !visible ) return;

		var fraction = HaloTick.Fraction;
		var interpolatedFrame = part.Hold ? part.Frame : part.DrawFrom + (part.Frame - part.DrawFrom) * fraction;

		if ( !part.Arms.IsValid() )
		{
			var progress = Math.Clamp( interpolatedFrame / Math.Max( 1, part.Frames ), 0f, 1f );
			var dip = part.Action.StartsWith( "reload" ) ? MathF.Sin( progress * MathF.PI ) : part.Action == "ready" ? 1f - progress : 0f;
			var kick = part.Action.StartsWith( "fire_" ) ? 1f - progress : 0f;
			var offset = new Vector3( 22f - kick, part.Left ? 6f : -6f, -5f - 7f * dip ) - part.Gun.Model.Bounds.Center;
			part.Root.WorldTransform = at.ToWorld( new Transform( offset, Rotation.FromPitch( 25f * dip - 4f * kick ) ) );
			part.UpdateReveal();
			return;
		}

		var tag = Data.Weapon( part.Weapon );
		var position = WeaponViewOffset( tag );
		if ( part.Left ) position = position.WithY( -position.y );
		part.Root.WorldTransform = at.ToWorld( new Transform( position, Rotation.Identity ) );

		var seconds = Math.Clamp( interpolatedFrame, 0f, Math.Max( 0, part.Frames - 1 ) ) * WorldUnits.TickInterval;
		PoseSequence( part.Arms, part.Sequence, seconds );
		PoseSequence( part.Gun, part.Sequence, seconds );

		// Apply Halo 3's exact procedural overlays: moving bob, overcharged_jitter, pitch_and_turn,
		// 9-frame sway & pushback, ammunition overlay, state blending, and hand-welded gun root.
		if ( part.Pose is not null )
		{
			var pitchUpRad = MathX.DegreeToRadian( -EyeAngles.pitch );
			var rounds = part.ShownRoundsPrev.LerpTo( part.ShownRounds, fraction );
			if ( part.ViewData?.AmmunitionIsNormalized == true && part.ViewData.Ammunition is { Length: > 1 } ammoFrames )
			{
				var max = Math.Max( 1, tag?.Magazine( 0 )?.RoundsLoadedMaximum ?? 1 );
				rounds = Math.Clamp( rounds / max, 0f, 1f ) * (ammoFrames.Length - 1);
			}
			var layers = new FirstPersonLayers( _sway.Position, _sway.Turning, _sway.PushBack( hand ), pitchUpRad, rounds, _overlayFade.Value );
			var charge = HandChargeLevel( hand, slot, tag );
			part.Pose.Apply( layers, part.Variant?.Name, part.Sequence, part.DrawFrom, part.Frame, part.Action == "overcharged", charge );
		}

		var tether = !part.Left ? TetherStatus : default;
		var tetherDist = tether.Active ? Math.Clamp( (int)MathF.Round( tether.DistanceMeters ), 0, 999 ) : 0;
		part.Display.Update( slot.Loaded, at.Rotation.Angles().yaw, tetherDist, tether.Active ? 1 : 0 );
		part.PlaceMarkers( at );
		part.Effects.Follow();
		(hand == Hand.Left ? _leftAttachments : _rightAttachments)?.Follow( part.Gun, EyePosition, EyeAngles.Forward );
		Mount?.Materials.Animate( Time.Now );
		part.UpdateReveal();
	}

	static void PoseSequence( SkinnedModelRenderer renderer, string animation, float seconds )
	{
		if ( !renderer.SceneModel.IsValid() || string.IsNullOrEmpty( animation ) ) return;
		var sequence = renderer.Sequence;
		if ( sequence.Name != animation )
		{
			sequence.Blending = false;
			sequence.Looping = false;
			sequence.Name = animation;
		}
		sequence.Time = MathF.Min( seconds, sequence.Duration );
	}
}
