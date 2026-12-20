using System;
using HaloShared;

namespace HaloWeapons;

// What our Halo weapons share beyond the engine's weapon: a model shown while lying in the world, a throw when dropped, the holder's look slowed while zoomed, the buttons, the ammo panel, the held model and the holder's posed body.
// Each game's weapon keeps its combat state, its networked state and its RPCs; this only reaches them through the abstract members.
public abstract class HaloSandboxWeapon : BaseCombatWeapon, PlayerController.IEvents
{
	[Property, Feature( "WorldModel" )] public GameObject DroppedGameObject { get; set; }

	// Where the third person model sits on the holder's hold bone.
	[Property, Feature( "WorldModel" )] public Vector3 HoldOffset { get; set; }
	[Property, Feature( "WorldModel" )] public Angles HoldAngles { get; set; }

	[Sync( SyncFlags.FromHost ), Change( nameof( OnIsDroppedChanged ) )]
	public bool IsDropped { get; set; } = true;

	protected HaloSandboxWeapon()
	{
		UsesAmmo = true;
		DeployTime = 0;
		PrimaryAutomatic = false;
		// Halo weapons need a player holder for now.
		UsableByNpcs = false;
	}

	// Public: the type library only lists this assembly's public members, and [Change] finds its callback there.
	public void OnIsDroppedChanged( bool oldValue, bool newValue )
	{
		if ( DroppedGameObject.IsValid() ) DroppedGameObject.Enabled = newValue;
	}

	// The weapon's tag path, its model, and whether its tag reads.
	public abstract string WeaponTag { get; set; }
	protected abstract Model HaloModel { get; }
	protected abstract bool HasTag { get; }

	// The magazine size, null without a magazine, and the synced rounds loaded, in reserve and the battery's age.
	protected abstract int? MagazineSize { get; }
	protected abstract (int Loaded, int Reserve, float Age) Ammo { get; }

	// The zoom's magnification, 1 unzoomed.
	public abstract float Magnification { get; }

	public Vector3 EyePosition => Owner?.EyeTransform.Position ?? WorldPosition;
	public Angles EyeAngles => Owner?.Controller?.EyeAngles ?? WorldRotation.Angles();

	protected override void OnAwake()
	{
		base.OnAwake();
		HoldType = HoldTypeOfTag();
		SetUpAmmo();
		if ( string.IsNullOrEmpty( DisplayName ) ) DisplayName = WorldModelName();
		// Recover the icon when a dedicated server spawned the weapon without one.
		if ( !Application.IsDedicatedServer && DisplayIcon is null && GameObject.PrefabInstanceSource is { Length: > 0 } prefab )
			DisplayIcon = SandboxWeapons.Icon( prefab );
		if ( (DroppedModel ?? HaloModel) is { } model ) SetUpDropped( model );
	}

	// Sandbox's hold type for the weapon's animation.
	protected abstract string HoldTypeOfTag();

	// Sandbox's ammo panel shows the Halo magazine (GetReserveAmmo); set on every wake and equip so no saved or hot-reloaded weapon misses it.
	protected void SetUpAmmo()
	{
		var size = MagazineSize;
		UsesAmmo = true;
		UsesClips = size is > 0;
		ClipMaxSize = size ?? 0;
		if ( UsesClips && Networking.IsHost && Ammo.Loaded >= 0 ) Clip1 = Ammo.Loaded;
	}

	string WorldModelName()
	{
		var name = WeaponTag?.Replace( '\\', '/' ) ?? "";
		name = name[(name.LastIndexOf( '/' ) + 1)..];
		var dot = name.LastIndexOf( '.' );
		return dot > 0 ? name[..dot] : name;
	}

	// The model lying in the world; games with a physics model override this to return it.
	protected virtual Model DroppedModel => HaloModel;

	// Multiplayer's on-ground item scale for the dropped weapon; 0 or less means 1.
	protected virtual float DroppedScale => 1;

	// The model lying in the world, made once, colliding with its physics shapes at DroppedScale or a box around its bounds without any.
	void SetUpDropped( Model model )
	{
		if ( !DroppedGameObject.IsValid() )
		{
			DroppedGameObject = new GameObject( GameObject, true, "dropped" );
			DroppedGameObject.Flags |= GameObjectFlags.NotNetworked;
			var renderer = DroppedGameObject.AddComponent<ModelRenderer>();
			renderer.Model = model;
		}

		var scale = DroppedScale is > 0 and var s ? s : 1;
		DroppedGameObject.LocalScale = scale;
		var body = GetOrAddComponent<Rigidbody>();

		if ( model.Physics is { Parts.Count: > 0 } )
		{
			GetComponent<BoxCollider>( true )?.Destroy();
			DroppedGameObject.GetOrAddComponent<ModelCollider>().Model = model;
			ConfigureDroppedBody( body, model, scale );
			return;
		}

		var box = GetOrAddComponent<BoxCollider>();
		var bounds = model.Bounds;
		box.Center = bounds.Center * scale;
		box.Scale = Vector3.Max( bounds.Size * scale, 2 );
		ConfigureDroppedBody( body, model, scale );
	}

	// Carries the model's authored mass and damping onto the rigidbody so Rigidbody.UpdateBody keeps them.
	protected virtual void ConfigureDroppedBody( Rigidbody body, Model model, float scale )
	{
		if ( model.Physics is not { Parts.Count: > 0 } physics ) return;
		var mass = physics.Parts.Sum( p => MathF.Max( 0, p.Mass ) );
		if ( mass > 0 ) body.MassOverride = mass;
		if ( physics.Parts[0].LinearDamping > 0 ) body.LinearDamping = physics.Parts[0].LinearDamping;
		if ( physics.Parts[0].AngularDamping > 0 ) body.AngularDamping = physics.Parts[0].AngularDamping;
	}

	protected override void OnUpdate()
	{
		base.OnUpdate();
		TickCombat();
		if ( !IsProxy && IsActive && Owner is not null ) UpdateOwned();
		if ( GetComponent<BoxCollider>( true ) is { } box ) box.Enabled = IsDropped;
		// The dropped model can be made after the weapon was already picked up, which Sandbox's dropped state change never hides.
		if ( DroppedGameObject.IsValid() ) DroppedGameObject.Enabled = IsDropped;
		PoseBody();
		UpdateWorldModels();
	}

	// Every machine's frame for the held and dropped models once placed: their attachments and object functions.
	protected virtual void UpdateWorldModels() { }

	// The owner's frame: the HUD, the zoom sounds and the game's zoom easing.
	protected abstract void UpdateOwned();

	protected override void OnDisabled()
	{
		ReleaseBody();
		base.OnDisabled();
	}

	protected override void OnAdded( BaseInventoryComponent inventory )
	{
		IsDropped = false;
		base.OnAdded( inventory );
		if ( Ammo.Loaded < 0 ) FirstPickedUp();
	}

	// Host: the starting rounds of a gun picked up for the first time.
	protected abstract void FirstPickedUp();

	// Stays put away while seated in a seat that doesn't allow weapons (driver, gunner).
	bool SeatForbidsWeapons => Owner?.GetComponentInParent<Sandbox.Movement.ISitTarget>( false ) is { AllowWeapons: false };

	protected override bool OnCanSwitchTo() => !SeatForbidsWeapons && base.OnCanSwitchTo();

	// Equipping readies it again, as Halo readies a weapon switched to.
	protected override void OnEquipped()
	{
		Ready();
		SetUpAmmo();
		base.OnEquipped();
	}

	// Clears the combat state for a fresh ready.
	protected abstract void Ready();

	protected override void OnHolstered()
	{
		ReleaseBody();
		PutAway();
		ClearButtons();
		base.OnHolstered();
	}

	// Puts the weapon away in the combat state and publishes what's left in it.
	protected abstract void PutAway();

	protected override void DestroyWorldModel()
	{
		base.DestroyWorldModel();
		if ( Networking.IsHost ) IsDropped = true;
	}

	// Thrown ahead of the holder's eyes, as Sandbox drops its weapons.
	protected override bool OnDrop()
	{
		var owner = Owner;
		var eye = owner.IsValid() ? owner.EyeTransform : WorldTransform;
		var velocity = owner.IsValid() ? owner.Velocity + eye.Forward * 200 + Vector3.Up * 100 : Vector3.Up * 50;

		Network.DropOwnership();
		GameObject.SetParent( null, true );
		GameObject.Enabled = true;
		WorldPosition = owner.IsValid() ? eye.Position + eye.Forward * 48 : WorldPosition;
		GameObject.Tags.Add( "removable" );
		IsDropped = true;

		if ( GetComponent<Rigidbody>( true ) is { } body )
		{
			body.Velocity = velocity;
			body.AngularVelocity = Vector3.Random * 8;
		}
		return true;
	}

	// first person

	// Sandbox's third person camera, or any camera that leaves out first person objects (a camera entity's view), as the engine's weapons decide.
	public static bool SeenFromOutside( PlayerController controller, Scene scene ) =>
		(controller?.ThirdPerson ?? false) || (scene.Camera.IsValid() && scene.Camera.RenderExcludeTags.Has( "firstperson" ));

	// Halo slows the look by the zoom level's magnification at once, not by the eased view.
	public virtual void OnCameraMove( PlayerController player, ref Angles angles )
	{
		var magnification = Magnification;
		if ( magnification > 1 ) angles /= magnification;
	}

	void PlayerController.IEvents.OnEyeAngles( ref Angles angles )
	{
		if ( IsActive && !IsProxy && Owner is { } owner ) OnCameraMove( owner, ref angles );
	}

	// Halo's camera never rolls (Sandbox tilts it when strafing), and the firing and damage shakes go in camera space on top of the final camera.
	protected static void SteadyAndShake( ref CameraView view, (Rotation Rotation, Vector3 Offset) shake )
	{
		view.Rotation = view.Rotation.Angles().WithRoll( 0 ).ToRotation();
		view.Position += view.Rotation * shake.Offset;
		view.Rotation *= shake.Rotation;
	}

	// third person

	// The name of the held model's object.
	protected abstract string WorldModelObjectName { get; }

	protected override void CreateWorldModel()
	{
		var renderer = GetComponentInParent<PlayerController>()?.Renderer;
		var model = HaloModel;
		if ( renderer is null || model is null ) return;

		if ( Networking.IsHost ) IsDropped = false;

		// Placed every frame on the posed hand (PoseBody).
		var go = new GameObject( renderer.GameObject, true, WorldModelObjectName );
		go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		// The engine's first person body copies everything under the body except what's under the hold bones or tagged this; it still casts its shadow.
		go.Tags.Add( "firstperson-hidden" );
		var held = go.AddComponent<ModelRenderer>();
		held.Model = model;
		held.CreateAttachments = true;
		WorldModel = go;
		PlaceOnHoldBone( renderer );
	}

	// The Spartan runs at about 2.25 world units a second in both games; the body's throttle is the holder's speed over that.
	const float RunSpeed = 2.25f * WorldUnits.WorldScale;

	HaloBodyPose _body;
	bool _bodyTried;
	SkinnedModelRenderer _bodyPosed;
	bool _worldModelHiddenByAbility;

	// The holder's Halo body, null until posed or when the game's Spartan can't be loaded.
	protected HaloBodyPose Body => _body;

	// Gen3 game ident for this weapon, or null for Halo CE / Halo 2.
	protected virtual string BodyGameIdent => null;

	// Recreates the Halo body when the holder swaps between Spartan and Elite models.
	protected void ResetBody()
	{
		if ( _bodyPosed.IsValid() ) _bodyPosed.ClearPhysicsBones();
		_bodyPosed = null;
		_body = null;
		_bodyTried = false;
	}

	// Optional hook to check whether the cached body matches the current player renderer.
	protected virtual void SyncBodyForRenderer( SkinnedModelRenderer renderer ) { }

	// Creates the Halo body once, so actions arriving before the first pose (like equipping) are not dropped.
	protected HaloBodyPose EnsureBody()
	{
		if ( !_bodyTried )
		{
			_bodyTried = true;
			_body = CreateBody();
		}
		return _body;
	}

	protected abstract HaloBodyPose CreateBody();

	// Whether the weapon goes on Sandbox's hold bone each frame when the game's Spartan can't be loaded.
	protected virtual bool HoldsWithoutBody => false;

	// The holder in third person, as everyone sees them: Halo's Spartan animation on their body with the weapon on its hand, or Sandbox's own animation when it can't.
	void PoseBody()
	{
		var owner = Owner;
		var controller = owner?.Controller;
		var renderer = controller?.Renderer;
		if ( renderer is null || IsDropped || owner.IsSeated || !Active )
		{
			if ( _bodyPosed is not null ) ReleaseBody();
			RestoreHiddenWorldModel();
			return;
		}

		// Hide the third-person world model during abilities flagged HidesWeaponOnActivation (Armor Lock, Drop Shield).
		var hideWeapon = ReachArmorAbilityController.HidesWeapon( owner );
		if ( hideWeapon )
		{
			if ( WorldModel.IsValid() && WorldModel.Enabled )
			{
				WorldModel.Enabled = false;
				_worldModelHiddenByAbility = true;
			}
		}
		else
		{
			RestoreHiddenWorldModel();
		}

		// Yield the body pose to ReachArmorAbilityController when a Reach ability runs over a non-Reach weapon.
		if ( ReachArmorAbilityController.DrivesBodyDirectly( owner, BodyGameIdent ) )
		{
			if ( _bodyPosed is not null ) ReleaseBody( restoreWorldModel: !hideWeapon );
			if ( !hideWeapon && HoldsWithoutBody ) PlaceOnHoldBone( renderer );
			return;
		}

		SyncBodyForRenderer( renderer );
		if ( EnsureBody() is null )
		{
			if ( !hideWeapon && HoldsWithoutBody ) PlaceOnHoldBone( renderer );
			return;
		}
		if ( _bodyPosed is not null && renderer != _bodyPosed ) ReleaseBody();

		// Halo aims and moves relative to the body, which Sandbox turns after the view.
		var root = renderer.WorldTransform;
		var yaw = ((controller.EyeAngles.yaw - root.Rotation.Yaw()) % 360 + 540) % 360 - 180;
		var local = root.Rotation.Inverse * controller.Velocity;
		var throttle = new Vector2( local.x, local.y ) / RunSpeed;
		if ( throttle.Length > 1 ) throttle = throttle.Normal;

		if ( !ApplyBody( renderer, root, controller, throttle, yaw, local ) )
		{
			if ( !hideWeapon ) PlaceOnHoldBone( renderer );
			return;
		}
		_bodyPosed = renderer;
		if ( !hideWeapon ) PlaceOnHand( renderer );
	}

	void RestoreHiddenWorldModel()
	{
		if ( !_worldModelHiddenByAbility ) return;
		if ( WorldModel.IsValid() ) WorldModel.Enabled = true;
		_worldModelHiddenByAbility = false;
	}

	// Steps and draws the game's Spartan animation on the renderer; false if the model can't take it.
	protected abstract bool ApplyBody( SkinnedModelRenderer renderer, Transform root, PlayerController controller, Vector2 throttle, float yaw, Vector3 local );

	// Places the held model on the posed body's hand.
	protected abstract void PlaceOnHand( SkinnedModelRenderer renderer );

	// A model the pose can't take holds the weapon on Sandbox's hold bone.
	protected void PlaceOnHoldBone( SkinnedModelRenderer renderer )
	{
		if ( WorldModel.IsValid() && renderer.TryGetBoneTransform( HoldBone, out var hold ) )
			WorldModel.WorldTransform = hold.ToWorld( new Transform( HoldOffset, HoldAngles.ToRotation() ) ).WithScale( 1 );
	}

	// Hands the body back to Sandbox's own animation.
	void ReleaseBody( bool restoreWorldModel = true )
	{
		if ( _bodyPosed.IsValid() ) _bodyPosed.ClearPhysicsBones();
		_bodyPosed = null;
		_body?.Reset();
		if ( restoreWorldModel ) RestoreHiddenWorldModel();
	}

	// input and the combat step

	ushort _downLast;
	ushort _pressed;
	ushort _released;
	ushort _repress;
	ushort _doublePressed;

	// Read every frame on the owner; presses, releases and fast re-presses wait for the next Halo tick so none are lost between ticks.
	protected override void OnControl() => SampleButtons();

	void SampleButtons()
	{
		var now = Buttons();
		var fell = (ushort)(_downLast & ~now);
		var rose = (ushort)(now & ~_downLast);
		var prevPressed = _pressed;
		_released |= fell;
		_pressed |= rose;
		// A button released and pressed again between two 30 Hz Halo ticks (e.g. a fast R, R backpack reload or rapid click) still registers as a fresh press.
		_repress |= (ushort)(rose & _released);
		// Two rising edges of the same button before a single 30 Hz tick runs (e.g. a sub-33ms R, R double tap).
		_doublePressed |= (ushort)(rose & prevPressed);
		_downLast = now;
	}

	// Whether a fresh press of bit arrived since the last Halo tick and hasn't been stepped yet.
	protected bool HasPendingButton( ushort bit )
	{
		SampleButtons();
		return ((_pressed | _repress) & bit) != 0;
	}

	// Whether bit was pressed twice since the last Halo tick without being stepped yet.
	protected bool HasPendingDoublePress( ushort bit )
	{
		SampleButtons();
		return (_doublePressed & bit) != 0;
	}

	// Clears buffered button edges and returns what is currently held, so a newly equipped weapon doesn't treat held keys as fresh presses.
	protected ushort ClearButtons()
	{
		_pressed = 0;
		_released = 0;
		_repress = 0;
		_doublePressed = 0;
		_downLast = Buttons();
		if ( !HaloGrenades.Throwable ) _downLast &= unchecked((ushort)~(HaloButtons.Grenade | HaloButtons.SwitchGrenade));
		return _downLast;
	}

	// The game's combat buttons, which the keys and halo_hold are kept to.
	protected abstract ushort ButtonMask { get; }
	protected virtual ushort ExtraButtons() => 0;

	static ushort _held;
	static RealTimeUntil _heldFor;

	// Holds Halo buttons (1 fire, 2 zoom, 4 melee, 8 grenade, 16 reload, the same bits in both games) as if pressed, for testing without a keyboard.
#if DEBUG
	[ConCmd( "halo_hold" )]
#endif
	public static void Hold( int buttons, float seconds )
	{
		_held = (ushort)buttons;
		_heldFor = seconds;
	}

	// The buttons halo_hold is holding, 0 when none.
	public static ushort TestButtons => _heldFor > 0 ? _held : (ushort)0;

	ushort Buttons()
	{
		if ( SeatForbidsWeapons || ReachArmorAbilityController.SuppressesWeapons( Owner ) ) return 0;
		ushort b = TestButtons;
		if ( Input.Down( "attack1" ) ) b |= HaloButtons.Fire;
		if ( Input.Down( "attack2" ) ) b |= HaloButtons.Zoom;
		if ( Input.Down( "reload" ) ) b |= HaloButtons.Reload;
		if ( Input.Keyboard.Down( "mouse5" ) ) b |= HaloButtons.Melee;
		if ( Input.Keyboard.Down( "mouse3" ) ) b |= HaloButtons.Grenade;
		return (ushort)((b | ExtraButtons()) & ButtonMask);
	}

	// This tick's buttons: the presses since the last tick and what's held, without the grenade ones while grenades are off.
	// repressed reports buttons that were released and pressed again between two 30 Hz Halo ticks so edge-triggered actions still register.
	protected ushort TakeButtons( out ushort repressed )
	{
		SampleButtons();
		var now = _downLast;
		var repress = _repress;
		var doublePressed = _doublePressed;
		var buttons = (ushort)(_pressed | now);
		ushort nextPressed = 0;
		ushort nextRepress = 0;

		// A fast release-and-click of fire between two 30 Hz ticks delivers the release first so semi-auto triggers unlatch and the plasma pistol fires instead of sticking in charge.
		if ( (repress & HaloButtons.Fire) != 0 )
		{
			buttons &= unchecked((ushort)~HaloButtons.Fire);
			repress &= unchecked((ushort)~HaloButtons.Fire);
			nextPressed |= HaloButtons.Fire;
		}

		// Two reload taps before one 30 Hz tick runs: deliver the first tap now and carry the second to the next tick (or PutAway) so R, R backpack reloads never drop a tap.
		if ( (doublePressed & HaloButtons.Reload) != 0 )
		{
			nextPressed |= HaloButtons.Reload;
			nextRepress |= HaloButtons.Reload;
		}

		if ( !HaloGrenades.Throwable )
		{
			const ushort grenadeMask = unchecked((ushort)~(HaloButtons.Grenade | HaloButtons.SwitchGrenade));
			buttons &= grenadeMask;
			repress &= grenadeMask;
		}

		_pressed = nextPressed;
		_released = 0;
		_repress = nextRepress;
		_doublePressed = 0;
		repressed = repress;
		return buttons;
	}

	protected ushort TakeButtons() => TakeButtons( out _ );

	// One combat step per Halo tick, on the frame clock (HaloTick).
	void TickCombat()
	{
		if ( IsProxy || !IsActive || Owner is null || !HasTag ) return;
		for ( var i = 0; i < HaloTick.Advanced; i++ ) Step();
	}

	protected abstract void Step();

	// The holder's grenades into the combat state, the selection moved off a type that ran out; null without a holder's grenades.
	protected HaloGrenades TakeGrenades( ref int frags, ref int plasmas, ref int selected )
	{
		var grenades = HaloGrenades.For( Owner );
		if ( grenades is not null ) (frags, plasmas) = (grenades.Frags, grenades.Plasmas);
		if ( selected == 0 && frags == 0 && plasmas > 0 ) selected = 1;
		else if ( selected == 1 && plasmas == 0 && frags > 0 ) selected = 0;
		return grenades;
	}

	// The combat state's grenades back to the holder's, when they changed.
	protected static void GiveGrenades( HaloGrenades grenades, int frags, int plasmas )
	{
		if ( grenades is not null && (grenades.Frags != frags || grenades.Plasmas != plasmas) )
			grenades.Set( frags, plasmas );
	}

	// Sandbox's ammo panel shows the magazine as the clip and the rounds in reserve, or the battery's charge in percent.
	protected override int GetReserveAmmo( BaseAmmoResource ammoType )
	{
		var ammo = Ammo;
		return UsesClips ? Math.Max( 0, ammo.Reserve ) : (int)MathF.Round( Math.Clamp( 1 - ammo.Age, 0, 1 ) * 100 );
	}

	// The loaded rounds as Sandbox's clip, set by the host.
	protected void PublishClip( int loaded )
	{
		if ( UsesClips && Clip1 != loaded )
		{
			if ( Networking.IsHost ) Clip1 = loaded;
			else SendClip( loaded );
		}
	}

	// Asks the host to set the clip, through the game's own RPC.
	protected abstract void SendClip( int loaded );

	// shots

	// Projectile keys and shot seeds tell shooters apart by their connection.
	protected int Shooter => Math.Abs( (Network.Owner?.Id ?? Guid.Empty).GetHashCode() ) % 4096;

	// The first shot of a burst keeps its contrail, then one after every "between" shots; the seed's low bit says which, so everyone draws the same.
	protected static bool IsTracer( int between, int shotCount ) => shotCount <= 1 || (shotCount - 1) % (Math.Max( 0, between ) + 1) == 0;
	protected static int TracerSeed( int seed, bool tracer ) => (seed & ~1) | (tracer ? 1 : 0);

	// HUD

	// The plain crosshair that stands in when the mount's HUD data can't be read: a circle widening with the spread error.
	protected static void DrawPlainCrosshair( Painter painter, Vector2 center, float error )
	{
		using var scope = painter.Scope();
		painter.BlendMode = BlendMode.Lighten;
		var color = new Color( 0.45f, 0.75f, 1f, 0.9f );
		painter.Stroke = Stroke.Solid( color, 2 );
		var radius = 10 + MathF.Max( 0, error ) * 24;
		painter.Circle( center, radius );
		painter.Fill = Fill.Solid( color );
		painter.Circle( center, 1.5f );
	}
}
