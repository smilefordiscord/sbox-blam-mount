using System;
using System.Runtime.CompilerServices;
using HaloShared;
using Sandbox.Mounting.Blam;
using Sandbox.Mounting.Blam.Halo3;
using Sandbox.UI;
using WorldUnits = HaloShared.WorldUnits;

namespace HaloWeapons;

// The seven iconic Halo 3 multiplayer deployable equipment types.
public enum Halo3EquipmentKind {
	BubbleShield = 0,
	GravityLift = 1,
	Regenerator = 2,
	PowerDrain = 3,
	TripMine = 4,
	Flare = 5,
	DeployableCover = 6,
}

// Halo 3 deployable equipment item: works both in a player's Sandbox inventory (Slot 5: Left-Click throws & deploys,
// Right-Click deploys at feet) AND when placed in the world / on Halo 3 maps (Use / IPressable picks up or deploys).
[Title( "Halo 3 Equipment" ), Icon( "deployed_code" )]
public sealed class Halo3EquipmentItem : BaseCombatWeapon {
	/// <summary>Ident of the Gen3 game whose equipment this is.</summary>
	[Property] public string GameIdent { get; set; } = "halo3";
	[Property] public Halo3EquipmentKind Kind { get; set; } = Halo3EquipmentKind.BubbleShield;
	[Property] public string PickupModelPath { get; set; } = "";

	[Sync( SyncFlags.FromHost ), Change( nameof( OnIsDroppedChanged ) )]
	public bool IsDropped { get; set; } = true;

	GameObject _droppedVisual;
	RealTimeSince _sinceDeployed;
	bool _deployRequested;

	public Halo3EquipmentItem() {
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

	public void OnIsDroppedChanged( bool oldValue, bool newValue ) {
		if ( _droppedVisual.IsValid() ) _droppedVisual.Enabled = newValue;
	}

	public static string DisplayTitle( Halo3EquipmentKind kind ) => kind switch {
		Halo3EquipmentKind.BubbleShield => "Bubble Shield",
		Halo3EquipmentKind.GravityLift => "Portable Gravity Lift",
		Halo3EquipmentKind.Regenerator => "Regenerator",
		Halo3EquipmentKind.PowerDrain => "Power Drain",
		Halo3EquipmentKind.TripMine => "Trip Mine",
		Halo3EquipmentKind.Flare => "Flare",
		Halo3EquipmentKind.DeployableCover => "Deployable Cover",
		_ => "Halo 3 Equipment",
	};

	// Folder name of each kind under objects/equipment.
	public static string ModelFolder( Halo3EquipmentKind kind ) => kind switch {
		Halo3EquipmentKind.BubbleShield => "bubbleshield",
		Halo3EquipmentKind.GravityLift => "gravlift",
		Halo3EquipmentKind.Regenerator => "regenerator",
		Halo3EquipmentKind.PowerDrain => "powerdrain",
		Halo3EquipmentKind.TripMine => "tripmine",
		Halo3EquipmentKind.Flare => "superflare",
		Halo3EquipmentKind.DeployableCover => "instantcover",
		_ => null,
	};

	public static string DefaultPickupModel( Halo3EquipmentKind kind, string game ) =>
		ModelFolder( kind ) is { } folder ? $"mount://{game}/objects/equipment/{folder}_equipment/{folder}_equipment.vmdl" : "";

	public static Color AccentColor( Halo3EquipmentKind kind ) => kind switch {
		Halo3EquipmentKind.BubbleShield => new Color( 1.0f, 0.72f, 0.25f ),
		Halo3EquipmentKind.GravityLift => new Color( 0.25f, 0.72f, 1.0f ),
		Halo3EquipmentKind.Regenerator => new Color( 0.30f, 1.0f, 0.45f ),
		Halo3EquipmentKind.PowerDrain => new Color( 0.35f, 0.65f, 1.0f ),
		Halo3EquipmentKind.TripMine => new Color( 1.0f, 0.32f, 0.2f ),
		Halo3EquipmentKind.Flare => new Color( 1.0f, 0.96f, 0.75f ),
		Halo3EquipmentKind.DeployableCover => new Color( 0.25f, 0.85f, 0.95f ),
		_ => Color.White,
	};

	protected override void OnAwake() {
		base.OnAwake();
		if ( string.IsNullOrEmpty( DisplayName ) ) DisplayName = DisplayTitle( Kind );
		if ( !Application.IsDedicatedServer && DisplayIcon is null && GameObject.PrefabInstanceSource is { Length: > 0 } prefab )
			DisplayIcon = Texture.Load( $"thumb:{prefab}" );
		SetupDroppedVisual();
	}

	void SetupDroppedVisual() {
		if ( _droppedVisual.IsValid() ) return;
		_droppedVisual = new GameObject( GameObject, true, "dropped" );
		_droppedVisual.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;

		var renderer = _droppedVisual.AddComponent<ModelRenderer>();
		var model = HaloMountAssets.LoadModel( PickupModelPath, DefaultPickupModel( Kind, GameIdent ) );
		if ( model is not null ) {
			renderer.Model = model;
		}
		else {
			renderer.Model = Model.Cube;
			_droppedVisual.LocalScale = new Vector3( 0.32f, 0.32f, 0.22f );
			renderer.Tint = AccentColor( Kind );
		}

		var bounds = model is not null ? model.Bounds : new BBox( new Vector3( -8, -8, 0 ), new Vector3( 8, 8, 14 ) );
		var box = GetOrAddComponent<BoxCollider>();
		box.Center = bounds.Center;
		box.Scale = Vector3.Max( bounds.Size, new Vector3( 12, 12, 12 ) );

		var body = GetOrAddComponent<Rigidbody>();
		body.MassOverride = 10f;
	}

	protected override void OnUpdate() {
		base.OnUpdate();
		if ( GetComponent<BoxCollider>( true ) is { } box ) box.Enabled = IsDropped;
		if ( _droppedVisual.IsValid() ) _droppedVisual.Enabled = IsDropped;
		if ( WorldModel.IsValid() && !IsDropped && Owner?.Renderer is { IsValid: true } body && body.TryGetBoneTransform( HoldBone, out var hold ) )
			WorldModel.WorldTransform = hold.ToWorld( new Transform( new Vector3( 4f, 0f, 0f ), Rotation.Identity ) ).WithScale( 0.75f );
	}

	protected override void OnAdded( BaseInventoryComponent inventory ) {
		IsDropped = false;
		_deployRequested = false;
		base.OnAdded( inventory );
		HaloMountAssets.PlaySound( WorldPosition, !IsProxy,
			$"mount://{GameIdent}/sound/weapons/equipment/equipment_pickup.sound" );
	}

	protected override void OnEquipped() {
		_deployRequested = false;
		_sinceDeployed = 0;
		base.OnEquipped();
	}

	protected override void CreateWorldModel() {
		var renderer = GetComponentInParent<PlayerController>()?.Renderer;
		if ( !renderer.IsValid() ) return;
		if ( Networking.IsHost ) IsDropped = false;

		var go = new GameObject( renderer.GameObject, true, "halo3 equipment world" );
		go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		go.Tags.Add( "firstperson-hidden" );
		var mr = go.AddComponent<ModelRenderer>();
		var model = HaloMountAssets.LoadModel( PickupModelPath, DefaultPickupModel( Kind, GameIdent ) );
		if ( model is not null ) {
			mr.Model = model;
		}
		else {
			mr.Model = Model.Cube;
			go.LocalScale = new Vector3( 0.25f );
			mr.Tint = AccentColor( Kind );
		}
		WorldModel = go;
	}

	protected override void DestroyWorldModel() {
		base.DestroyWorldModel();
	}

	protected override bool OnDrop() {
		var owner = Owner;
		var eye = owner.IsValid() ? owner.EyeTransform : WorldTransform;
		var velocity = owner.IsValid() ? owner.Velocity + eye.Forward * 180f + Vector3.Up * 80f : Vector3.Up * 40f;

		Network.DropOwnership();
		GameObject.SetParent( null, true );
		GameObject.Enabled = true;
		WorldPosition = owner.IsValid() ? eye.Position + eye.Forward * 44f : WorldPosition;
		GameObject.Tags.Add( "removable" );
		IsDropped = true;

		if ( GetComponent<Rigidbody>( true ) is { } body ) {
			body.Velocity = velocity;
			body.AngularVelocity = Vector3.Random * 5f;
		}
		return true;
	}

	protected override void OnControl() {
		if ( _deployRequested || _sinceDeployed < 0.15f ) return;
		var owner = Owner;
		if ( !owner.IsValid() || owner.Health <= 0f ) return;

		if ( Input.Pressed( "attack1" ) ) {
			_deployRequested = true;
			var eye = owner.EyeTransform;
			HostDeployFromHand( eye.Position, eye.Forward, owner.Velocity, dropAtFeet: false );
		}
		else if ( Input.Pressed( "attack2" ) ) {
			_deployRequested = true;
			var eye = owner.EyeTransform;
			HostDeployFromHand( eye.Position, eye.Forward, owner.Velocity, dropAtFeet: true );
		}
	}

	public override void DrawCrosshair( Painter painter, Vector2 center ) {
		using var scope = painter.Scope();
		var color = AccentColor( Kind ).WithAlpha( 0.85f );
		painter.BlendMode = BlendMode.Lighten;
		painter.Stroke = Stroke.Solid( color, 2f );
		painter.Circle( center, 14f );
		painter.Fill = Fill.Solid( color );
		painter.Circle( center, 2f );
	}

	[Rpc.Host]
	void HostDeployFromHand( Vector3 eyePos, Vector3 forward, Vector3 ownerVelocity, bool dropAtFeet ) {
		if ( !GameObject.IsValid() ) return;
		if ( Rpc.Caller != Network.Owner && !(Rpc.Caller?.IsHost ?? true) ) return;

		var owner = Owner;
		var dir = forward.LengthSquared > 1e-4f ? forward.Normal : Vector3.Forward;
		var flatDir = dir.WithZ( 0f );
		var facing = flatDir.LengthSquared > 1e-4f ? Rotation.LookAt( flatDir.Normal, Vector3.Up ) : Rotation.Identity;

		Vector3 spawnPos;
		Vector3 launchVelocity;
		if ( dropAtFeet && owner.IsValid() ) {
			spawnPos = owner.WorldPosition + facing.Forward * 36f + Vector3.Up * 18f;
			launchVelocity = facing.Forward * 60f;
		}
		else {
			var target = eyePos + dir * 32f;
			var tr = Scene.Trace.Ray( eyePos, target )
				.WithoutTags( "playercontroller", "player", "trigger", "viewmodel" )
				.IgnoreGameObjectHierarchy( owner?.GameObject )
				.Run();
			spawnPos = tr.Hit ? tr.HitPosition - dir * 8f : target;

			var speed = Kind switch {
				Halo3EquipmentKind.DeployableCover => 170f,
				Halo3EquipmentKind.GravityLift => 210f,
				Halo3EquipmentKind.BubbleShield => 230f,
				Halo3EquipmentKind.TripMine => 250f,
				Halo3EquipmentKind.Regenerator => 280f,
				Halo3EquipmentKind.PowerDrain => 320f,
				Halo3EquipmentKind.Flare => 350f,
				_ => 240f,
			};
			launchVelocity = ownerVelocity * 0.35f + (dir + Vector3.Up * 0.22f).Normal * speed;
		}

		Halo3DeployedEquipment.Spawn( Scene, GameIdent, Kind, spawnPos, facing, launchVelocity, owner?.GameObject );

		// Remove the consumed equipment from the player's inventory (holsters, destroys and switches to best weapon).
		if ( Inventory.IsValid() ) Inventory.Remove( this );
		else GameObject.Destroy();
	}
}

// Standalone world Halo 3 equipment pod deployable directly in place with Use (IPressable).
[Title( "Halo 3 Equipment Pod" ), Icon( "bolt" )]
public sealed class Halo3EquipmentPod : Component, Component.IPressable {
	/// <summary>Ident of the Gen3 game whose equipment this is.</summary>
	[Property] public string GameIdent { get; set; } = "halo3";
	[Property] public Halo3EquipmentKind Kind { get; set; } = Halo3EquipmentKind.BubbleShield;
	[Property] public string PickupModelPath { get; set; } = "";

	GameObject _visual;

	protected override void OnStart() {
		if ( _visual.IsValid() ) return;
		_visual = new GameObject( GameObject, true, "pod" );
		_visual.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;

		var renderer = _visual.AddComponent<ModelRenderer>();
		var model = HaloMountAssets.LoadModel( PickupModelPath, Halo3EquipmentItem.DefaultPickupModel( Kind, GameIdent ) );
		if ( model is not null ) {
			renderer.Model = model;
		}
		else {
			renderer.Model = Model.Cube;
			_visual.LocalScale = new Vector3( 0.32f, 0.32f, 0.22f );
			renderer.Tint = Halo3EquipmentItem.AccentColor( Kind );
		}

		var bounds = model is not null ? model.Bounds : new BBox( new Vector3( -8, -8, 0 ), new Vector3( 8, 8, 14 ) );
		var box = GetOrAddComponent<BoxCollider>();
		box.Center = bounds.Center;
		box.Scale = Vector3.Max( bounds.Size, new Vector3( 12, 12, 12 ) );

		var body = GetOrAddComponent<Rigidbody>();
		body.MassOverride = 10f;
	}

	public bool CanPress( IPressable.Event e ) => e.Source is PlayerController { Health: > 0f };

	public bool Press( IPressable.Event e ) {
		if ( e.Source is not PlayerController player || player.Health <= 0f ) return false;
		HostDeploy( player.GameObject );
		return true;
	}

	public IPressable.Tooltip? GetTooltip( IPressable.Event e ) =>
		new IPressable.Tooltip( $"Deploy {Halo3EquipmentItem.DisplayTitle( Kind )}", "bolt", "" ) { Enabled = CanPress( e ) };

	[Rpc.Host]
	void HostDeploy( GameObject deployer ) {
		if ( !GameObject.IsValid() ) return;
		var yaw = deployer.IsValid() ? deployer.WorldRotation.Yaw() : WorldRotation.Yaw();
		Halo3DeployedEquipment.Spawn( Scene, GameIdent, Kind, WorldPosition + Vector3.Up * 6f, Rotation.FromYaw( yaw ), Vector3.Up * 25f, deployer );
		GameObject.Destroy();
	}
}

// Host-authoritative deployed Halo 3 equipment pod with real Halo 3 models, looping sounds, effects and gameplay behavior.
[Title( "Halo 3 Deployed Equipment" ), Icon( "bolt" )]
public sealed class Halo3DeployedEquipment : Component, Component.IDamageable {
	// Radii in inches (matching real Halo 3 phmo / mode / eqip tags; 1 Halo wu = WorldUnits.WorldScale inches).
	static readonly float BubbleRadius = WorldUnits.ToInches( 1.428f );        // bubbleshield.mode physical dome radius
	static readonly float BubbleCenterZ = WorldUnits.ToInches( 0.09f );        // bubbleshield.mode dome center Z (+10.8")
	static readonly float GravLiftRadius = WorldUnits.ToInches( 0.40f );       // gravlift.phmo pill radius
	static readonly float GravLiftHeight = WorldUnits.ToInches( 2.25f );       // gravlift.phmo pill height + endcap
	static readonly float RegeneratorRadius = WorldUnits.ToInches( 2.2f );     // regenerator.phmo sphere phantom
	static readonly float PowerDrainRadius = WorldUnits.ToInches( 2.2f );      // powerdrain.phmo sphere phantom
	static readonly float PowerDrainBlastRadius = WorldUnits.ToInches( 1.75f );// powerdrain_explosion.jpt!
	static readonly float TripMineTriggerRadius = WorldUnits.ToInches( 0.75f );// tripmine.phmo phantom[0] player sphere
	static readonly float TripMineVehicleRadius = WorldUnits.ToInches( 1.75f );// tripmine.phmo phantom[1] vehicle sphere
	static readonly float TripMineBlastRadius = WorldUnits.ToInches( 3.2f );
	static readonly float TripMineMinSpeed = WorldUnits.ToInches( 1.25f );     // tripmine.eqip trigger_velocity (1.25 wu/s)
	const float TripMineTriggerHoldSeconds = 0.1f;                             // tripmine.eqip trigger_time
	static readonly float FlareBlindRadius = WorldUnits.ToInches( 10.5f );

	static readonly string[] SightSkip = ["playercontroller", "player", "npc", "trigger", "projectile", "debris", "ragdoll", "viewmodel"];
	static readonly Dictionary<float, Model> _bubbleShellColliderModels = new();
	internal static readonly HashSet<Halo3DeployedEquipment> ActiveFlares = new();

	[Sync( SyncFlags.FromHost )] public string GameIdent { get; set; } = "halo3";
	[Sync( SyncFlags.FromHost )] public int KindValue { get; set; }
	[Sync( SyncFlags.FromHost ), Change( nameof( OnActivatedChanged ) )] public bool Activated { get; set; }
	[Sync( SyncFlags.FromHost ), Change( nameof( OnPhysicsLockedChanged ) )] public bool PhysicsLocked { get; set; }
	[Sync( SyncFlags.FromHost ), Change( nameof( OnShieldUpChanged ) )] public bool CoverShieldUp { get; set; } = true;
	[Sync( SyncFlags.FromHost )] public float ActiveAge { get; set; }
	[Sync( SyncFlags.FromHost )] public float Duration { get; set; } = 20f;

	public Halo3EquipmentKind Kind => (Halo3EquipmentKind)KindValue;
	public Guid DeployerId { get; set; }

	GameObject _modelGo;
	SkinnedModelRenderer _podRenderer;
	GameObject _domeGo;
	GameObject _activeEffect;
	PointLight _glowLight;
	Rigidbody _body;
	Halo3SoundPlayer.ActiveLoop _loopSound;
	string _deployAnimName;
	string _loopAnimName;
	bool _deployAnimDone;
	float _airborneTime;
	float _tripHoldTimer;
	float _armTimer;
	float _pulseTimer;
	float _health = 100f;
	float _coverShield = 220f;
	float _coverRechargeDelay;
	bool _finished;
	bool? _usesHalo3MapPhantoms;

	public static Halo3DeployedEquipment Spawn( Scene scene, string game, Halo3EquipmentKind kind, Vector3 position, Rotation rotation, Vector3 velocity, GameObject deployer ) {
		if ( !Networking.IsHost || scene is null ) return null;

		var go = new GameObject( false, $"halo3_{kind.ToString().ToLowerInvariant()}" );
		go.WorldPosition = position;
		go.WorldRotation = rotation;
		go.NetworkMode = NetworkMode.Object;
		go.Flags |= GameObjectFlags.NotSaved;
		go.Tags.Add( "removable" );
		go.Tags.Add( "halo3_deployed_equipment" );

		var eq = go.AddComponent<Halo3DeployedEquipment>();
		eq.GameIdent = game;
		eq.KindValue = (int)kind;
		eq.DeployerId = deployer.IsValid() ? deployer.Id : Guid.Empty;
		eq.Duration = DefaultDuration( kind );
		eq._health = DefaultHealth( kind );
		eq._armTimer = DefaultArmDelay( kind );

		var rb = go.AddComponent<Rigidbody>();
		rb.MassOverride = 18f;
		rb.LinearDamping = 0.6f;
		rb.AngularDamping = 2.0f;

		var box = go.AddComponent<BoxCollider>();
		box.Scale = new Vector3( 16f, 16f, 12f );
		box.Center = new Vector3( 0f, 0f, 6f );

		go.NetworkSpawn( true, null );
		rb.Velocity = velocity;
		return eq;
	}

	static float DefaultDuration( Halo3EquipmentKind kind ) => kind switch {
		Halo3EquipmentKind.BubbleShield => 20f,
		Halo3EquipmentKind.GravityLift => 30f,     // gravlift.eqip
		Halo3EquipmentKind.Regenerator => 15f,     // regenerator.eqip
		Halo3EquipmentKind.PowerDrain => 6.5f,     // powerdrain.eqip self_dest = 6.5s
		Halo3EquipmentKind.TripMine => 90f,        // tripmine.eqip
		Halo3EquipmentKind.Flare => 5f,            // superflare.eqip self_dest = 5.0s
		Halo3EquipmentKind.DeployableCover => 30f, // instantcover_mp.eqip
		_ => 15f,
	};

	static float DefaultHealth( Halo3EquipmentKind kind ) => kind switch {
		Halo3EquipmentKind.TripMine => 25f,
		Halo3EquipmentKind.Regenerator => 60f,
		Halo3EquipmentKind.PowerDrain => 60f,
		Halo3EquipmentKind.DeployableCover => 120f,
		_ => 10000f,
	};

	static float DefaultArmDelay( Halo3EquipmentKind kind ) => kind switch {
		Halo3EquipmentKind.BubbleShield => 0.45f,
		Halo3EquipmentKind.GravityLift => 0.45f,
		Halo3EquipmentKind.Regenerator => 0.65f,
		Halo3EquipmentKind.PowerDrain => 0.65f,
		Halo3EquipmentKind.TripMine => 1.0f,
		Halo3EquipmentKind.Flare => 0.5f,
		Halo3EquipmentKind.DeployableCover => 0.45f,
		_ => 0.5f,
	};

	static bool IsStationaryDeployable( Halo3EquipmentKind kind ) => kind is
		Halo3EquipmentKind.BubbleShield or Halo3EquipmentKind.GravityLift
		or Halo3EquipmentKind.DeployableCover or Halo3EquipmentKind.TripMine;

	public void OnActivatedChanged( bool oldValue, bool newValue ) {
		if ( Kind == Halo3EquipmentKind.Flare ) {
			if ( newValue ) ActiveFlares.Add( this );
			else ActiveFlares.Remove( this );
		}
		if ( newValue ) SetupActiveVisuals();
	}

	public void OnPhysicsLockedChanged( bool oldValue, bool newValue ) {
		ApplyPhysicsLock( newValue );
	}

	void ApplyPhysicsLock( bool locked ) {
		if ( !_body.IsValid() ) _body = Components.Get<Rigidbody>();
		if ( !_body.IsValid() ) return;
		if ( locked ) {
			_body.Velocity = Vector3.Zero;
			_body.AngularVelocity = Vector3.Zero;
		}
		_body.MotionEnabled = !locked;
	}

	public void OnShieldUpChanged( bool oldValue, bool newValue ) {
		if ( Kind != Halo3EquipmentKind.DeployableCover ) return;
		if ( _domeGo.IsValid() ) _domeGo.Enabled = newValue;
		if ( _podRenderer.IsValid() ) _podRenderer.SetBodyGroup( "shield", newValue ? 1 : 0 );
	}

	protected override void OnStart() {
		_body = Components.Get<Rigidbody>();
		BuildPodVisual( deployed: Activated );
		if ( PhysicsLocked ) ApplyPhysicsLock( true );
		if ( Activated ) {
			if ( Kind == Halo3EquipmentKind.Flare ) ActiveFlares.Add( this );
			SetupActiveVisuals();
		}
	}

	protected override void OnEnabled() {
		if ( Activated && Kind == Halo3EquipmentKind.Flare ) ActiveFlares.Add( this );
	}

	protected override void OnDisabled() {
		ActiveFlares.Remove( this );
	}

	protected override void OnDestroy() {
		ActiveFlares.Remove( this );
		CleanupLocalVisuals();
	}

	void BuildPodVisual( bool deployed ) {
		if ( !_modelGo.IsValid() ) {
			_modelGo = new GameObject( GameObject, true, "pod" );
			_modelGo.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
			_podRenderer = _modelGo.AddComponent<SkinnedModelRenderer>();
			_podRenderer.UseAnimGraph = false;
			_podRenderer.CreateAttachments = true;
		}

		// Show the compact pickup pod while flying through the air; swap to the full deployed model on activation
		// (prevents Bubble Shield's 343"-wide dome from flying through the air before landing).
		var model = deployed
			? LoadDeployedModel( Kind, GameIdent )
			: HaloMountAssets.LoadModel( Halo3EquipmentItem.DefaultPickupModel( Kind, GameIdent ) ) ?? LoadDeployedModel( Kind, GameIdent );
		if ( model is not null ) {
			_modelGo.LocalScale = Vector3.One;
			_podRenderer.Tint = Color.White;
			_podRenderer.Model = model;

			// Fit the pod collider to the actual model bounds so models sit flush on the ground instead of sinking.
			if ( Components.Get<BoxCollider>( FindMode.EverythingInSelf ) is { } box ) {
				var b = model.Bounds;
				// For Bubble Shield, keep the pod collider compact around the generator core (dome has its own shell collider).
				if ( deployed && Kind == Halo3EquipmentKind.BubbleShield ) {
					box.Center = new Vector3( 0f, 0f, 8f );
					box.Scale = new Vector3( 18f, 18f, 16f );
				}
				else if ( deployed && Kind == Halo3EquipmentKind.DeployableCover ) {
					box.Center = new Vector3( 0f, 0f, 10f );
					box.Scale = new Vector3( 16f, 44f, 20f );
				}
				else if ( b.Size.LengthSquared > 1f ) {
					box.Center = b.Center;
					box.Scale = Vector3.Max( b.Size, new Vector3( 10f, 10f, 8f ) );
				}
			}

			if ( deployed ) {
				if ( Kind == Halo3EquipmentKind.DeployableCover )
					_podRenderer.SetBodyGroup( "shield", CoverShieldUp ? 1 : 0 );
				StartPodAnimations( model );
			}
		}
		else {
			_podRenderer.Model = Kind == Halo3EquipmentKind.TripMine || Kind == Halo3EquipmentKind.GravityLift ? Model.Cube : Model.Sphere;
			_modelGo.LocalScale = Kind switch {
				Halo3EquipmentKind.TripMine => new Vector3( 0.45f, 0.45f, 0.14f ),
				Halo3EquipmentKind.GravityLift => new Vector3( 0.55f, 0.55f, 0.18f ),
				Halo3EquipmentKind.DeployableCover => new Vector3( 0.25f, 1.4f, 0.3f ),
				_ => new Vector3( 0.38f ),
			};
			_podRenderer.Tint = Halo3EquipmentItem.AccentColor( Kind );
		}
	}

	void StartPodAnimations( Model model ) {
		_deployAnimName = FindAnimation( model, "any:deploy", "deploy" );
		_loopAnimName = FindAnimation( model, "any:emitting", "emitting", "any:any:idle", "any:idle", "idle" );
		_deployAnimDone = string.IsNullOrEmpty( _deployAnimName );
		var first = !_deployAnimDone ? _deployAnimName : _loopAnimName;
		if ( !string.IsNullOrEmpty( first ) && _podRenderer.IsValid() ) {
			_podRenderer.Sequence.Name = first;
			_podRenderer.Sequence.Looping = _deployAnimDone;
			_podRenderer.Sequence.Time = 0f;
			_podRenderer.PlaybackRate = 1f;
		}
	}

	static string FindAnimation( Model model, params string[] names ) {
		if ( model is null || model.AnimationCount <= 0 ) return null;
		foreach ( var wanted in names ) {
			for ( var i = 0; i < model.AnimationCount; i++ ) {
				var name = model.GetAnimationName( i );
				if ( string.Equals( name, wanted, StringComparison.OrdinalIgnoreCase ) )
					return name;
			}
		}
		foreach ( var wanted in names ) {
			for ( var i = 0; i < model.AnimationCount; i++ ) {
				var name = model.GetAnimationName( i );
				if ( name is not null && name.EndsWith( wanted, StringComparison.OrdinalIgnoreCase ) )
					return name;
			}
		}
		return null;
	}

	static Model LoadDeployedModel( Halo3EquipmentKind kind, string game ) =>
		Halo3EquipmentItem.ModelFolder( kind ) is { } folder
			? HaloMountAssets.LoadModel( $"mount://{game}/objects/equipment/{folder}/{folder}.vmdl", Halo3EquipmentItem.DefaultPickupModel( kind, game ) )
			: null;

	void SetupActiveVisuals() {
		if ( _domeGo.IsValid() || _activeEffect.IsValid() || _glowLight.IsValid() ) return;

		BuildPodVisual( deployed: true );
		var pos = WorldPosition;

		// Subtle accent light for non-Halo-3 maps or fallback clarity (keep Trip Mine low on its warning beacon).
		var lightGo = Scene.CreateLocalObject( "equipment_light" );
		lightGo.SetParent( GameObject, false );
		if ( Kind == Halo3EquipmentKind.TripMine && _podRenderer.IsValid() && _podRenderer.GetAttachmentObject( "light" ) is { IsValid: true } lightMarker )
			lightGo.WorldPosition = lightMarker.WorldPosition;
		else
			lightGo.LocalPosition = Vector3.Up * (Kind switch {
				Halo3EquipmentKind.BubbleShield => 72f,
				Halo3EquipmentKind.TripMine => 5f,
				_ => 18f,
			});
		_glowLight = lightGo.AddComponent<PointLight>();
		_glowLight.Shadows = false;
		_glowLight.LightColor = Halo3EquipmentItem.AccentColor( Kind ) * (Kind == Halo3EquipmentKind.Flare ? 16f : 3.0f);
		_glowLight.Radius = Kind switch {
			Halo3EquipmentKind.Flare => 900f,
			Halo3EquipmentKind.BubbleShield => BubbleRadius * 1.4f,
			Halo3EquipmentKind.Regenerator => RegeneratorRadius * 1.2f,
			Halo3EquipmentKind.PowerDrain => PowerDrainRadius * 1.2f,
			Halo3EquipmentKind.GravityLift => 240f,
			Halo3EquipmentKind.TripMine => 80f,
			Halo3EquipmentKind.DeployableCover => 180f,
			_ => 120f,
		};

		switch ( Kind ) {
			case Halo3EquipmentKind.BubbleShield:
				BuildBubbleDome();
				_activeEffect = PlayHalo3Effect( "objects/equipment/bubbleshield/fx/active", looping: false );
				StartLoopingSound( "sound/weapons/equipment/bubble_shield/bubble_loop/bubble_loop" );
				break;

			case Halo3EquipmentKind.GravityLift:
				_activeEffect = PlayHalo3Effect( "objects/equipment/gravlift/fx/gravlift", looping: true );
				StartLoopingSound( "sound/weapons/equipment/gravlift/gravlift_loop/gravlift_loop" );
				break;

			case Halo3EquipmentKind.Regenerator:
				_activeEffect = PlayHalo3Effect( "objects/equipment/regenerator/fx/active", looping: false );
				HaloMountAssets.PlaySound( pos, false, $"mount://{GameIdent}/sound/weapons/equipment/regenerator/regenerator_arm.sound" );
				StartLoopingSound( "sound/weapons/equipment/regenerator/regenerator_looping/regenerator_looping" );
				break;

			case Halo3EquipmentKind.PowerDrain:
				_activeEffect = PlayHalo3Effect( "objects/equipment/powerdrain/fx/active", looping: false );
				StartLoopingSound( "sound/weapons/equipment/power_drain/power_drain_loop/power_drain_loop" );
				break;

			case Halo3EquipmentKind.TripMine:
				PlayHalo3Effect( "objects/equipment/tripmine/tripmine_creation_effect_for_sound", looping: false );
				HaloMountAssets.PlaySound( pos, false, $"mount://{GameIdent}/sound/weapons/equipment/tripmine/tripmine_armed.sound" );
				StartLoopingSound( "sound/weapons/equipment/tripmine/tripmine_beep/tripmine_beep" );
				break;

			case Halo3EquipmentKind.Flare:
				ActiveFlares.Add( this );
				HaloFlareScreenOverlay.Ensure( Scene );
				_activeEffect = PlayHalo3Effect( "objects/equipment/superflare/fx/active", looping: false );
				HaloMountAssets.PlaySound( pos, false, $"mount://{GameIdent}/sound/weapons/equipment/superflare/superflare_arm.sound" );
				StartLoopingSound( "sound/weapons/equipment/superflare/superflare_loop/superflare_loop" );
				break;

			case Halo3EquipmentKind.DeployableCover:
				BuildDeployableCoverBarrier();
				PlayHalo3Effect( "objects/equipment/instantcover/fx/shield_recharge", looping: false );
				HaloMountAssets.PlaySound( pos, false, $"mount://{GameIdent}/sound/weapons/equipment/instantcover/shield_redeploy.sound" );
				StartLoopingSound( "sound/weapons/equipment/instantcover/instantcover_loop/instantcover_loop" );
				break;
		}
	}

	// Builds a hollow double-sided geodesic shell mesh at the requested radius so traces from inside to inside pass freely,
	// while traces crossing the dome wall (in->out or out->in) hit the surface cleanly with StartedSolid == false.
	static Model GetBubbleShellColliderModel() => GetBubbleShellColliderModel( BubbleRadius );

	internal static Model GetBubbleShellColliderModel( float radius ) {
		var key = MathF.Round( radius * 10f ) * 0.1f;
		if ( _bubbleShellColliderModels.TryGetValue( key, out var cached ) ) return cached;
		const int rings = 10;
		const int sectors = 20;
		var verts = new List<Vector3>( (rings + 1) * (sectors + 1) );
		for ( var r = 0; r <= rings; r++ ) {
			var phi = MathF.PI * r / rings;
			var sinPhi = MathF.Sin( phi );
			var cosPhi = MathF.Cos( phi );
			for ( var s = 0; s <= sectors; s++ ) {
				var theta = 2f * MathF.PI * s / sectors;
				verts.Add( new Vector3(
					MathF.Cos( theta ) * sinPhi * radius,
					MathF.Sin( theta ) * sinPhi * radius,
					cosPhi * radius ) );
			}
		}
		var indices = new List<int>( rings * sectors * 12 );
		var stride = sectors + 1;
		for ( var r = 0; r < rings; r++ ) {
			for ( var s = 0; s < sectors; s++ ) {
				var a = r * stride + s;
				var b = (r + 1) * stride + s;
				var c = (r + 1) * stride + (s + 1);
				var d = r * stride + (s + 1);
				// Outward-facing shell (blocks outside->inside shots).
				indices.Add( a ); indices.Add( b ); indices.Add( c );
				indices.Add( a ); indices.Add( c ); indices.Add( d );
				// Inward-facing shell (blocks inside->outside shots while keeping inside->inside clear!).
				indices.Add( a ); indices.Add( c ); indices.Add( b );
				indices.Add( a ); indices.Add( d ); indices.Add( c );
			}
		}
		var model = Model.Builder
			.AddCollisionMesh( verts.ToArray(), indices.ToArray() )
			.Create();
		_bubbleShellColliderModels[key] = model;
		return model;
	}

	// Protective Bubble Shield dome: nocollide_props lets players walk freely through while the hollow shell blocks
	// bullets, Halo projectiles, and explosions crossing the dome wall in either direction.
	void BuildBubbleDome() {
		if ( _domeGo.IsValid() ) return;
		_domeGo = new GameObject( GameObject, true, "bubble_dome" );
		_domeGo.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		_domeGo.LocalPosition = Vector3.Up * BubbleCenterZ;
		_domeGo.Tags.Add( "nocollide_props" );
		_domeGo.Tags.Add( "camera_entity" );
		_domeGo.Tags.Add( "halo3_bubble_shield" );

		var shell = _domeGo.AddComponent<ModelCollider>();
		shell.Model = GetBubbleShellColliderModel();
		shell.Static = true;
		shell.IsTrigger = false;

		var absorber = _domeGo.AddComponent<Halo3ShieldWall>();
		absorber.OwnerEquipment = this;
		absorber.Destructible = false;

		// Visual fallback translucent dome only if Halo 3's bubbleshield.vmdl isn't mounted.
		if ( !HaloMountAssets.MountHas( $"mount://{GameIdent}/objects/equipment/bubbleshield/bubbleshield.vmdl" ) ) {
			var vis = new GameObject( _domeGo, true, "fallback_dome" );
			vis.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
			vis.LocalScale = BubbleRadius / 25f;
			var mr = vis.AddComponent<ModelRenderer>();
			mr.Model = Model.Sphere;
			mr.Tint = new Color( 1.0f, 0.78f, 0.32f, 0.22f );
			mr.RenderType = ModelRenderer.ShadowRenderType.Off;
		}
	}

	// Destructible Deployable Cover shield wall (blocks movement, projectiles and explosions until depleted).
	void BuildDeployableCoverBarrier() {
		if ( _domeGo.IsValid() ) return;
		_domeGo = new GameObject( GameObject, true, "cover_shield" );
		_domeGo.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		_domeGo.LocalPosition = new Vector3( 0f, 0f, 54f );
		_domeGo.Tags.Add( "halo3_deployable_cover" );

		// Match instantcover.mode's curved active shield (~166" wide x 108" tall, never scaled via GameObject.LocalScale).
		var wall = _domeGo.AddComponent<BoxCollider>();
		wall.Scale = new Vector3( 14f, 156f, 108f );
		wall.Static = true;
		wall.IsTrigger = false;

		var wallDamage = _domeGo.AddComponent<Halo3ShieldWall>();
		wallDamage.OwnerEquipment = this;
		wallDamage.Destructible = true;

		if ( !HaloMountAssets.MountHas( $"mount://{GameIdent}/objects/equipment/instantcover/instantcover.vmdl" ) ) {
			var vis = new GameObject( _domeGo, true, "fallback_shield" );
			vis.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
			vis.LocalScale = new Vector3( 0.28f, 3.0f, 2.1f );
			var mr = vis.AddComponent<ModelRenderer>();
			mr.Model = Model.Cube;
			mr.Tint = new Color( 0.25f, 0.88f, 1.0f, 0.45f );
			mr.RenderType = ModelRenderer.ShadowRenderType.Off;
		}

		_domeGo.Enabled = CoverShieldUp;
		if ( _podRenderer.IsValid() ) _podRenderer.SetBodyGroup( "shield", CoverShieldUp ? 1 : 0 );
	}

	GameObject PlayHalo3Effect( string effectPath, bool looping ) {
		var fx = HaloExplosiveBarrel.SpawnEffectPrefab( GameIdent, effectPath, WorldPosition, WorldRotation, looping, muteSounds: false, parent: GameObject );
		if ( fx.IsValid() && _podRenderer.IsValid() ) {
			GameObject Marker( string name ) => _podRenderer.IsValid() ? _podRenderer.GetAttachmentObject( name ) : null;
			EffectLocations.Place( fx, Marker, '_' );
		}
		return fx;
	}

	void StartLoopingSound( string lsndPath ) {
		if ( Application.IsHeadless || _loopSound is not null ) return;
		_loopSound = Halo3SoundPlayer.StartLoop( GameIdent, lsndPath, WorldPosition, firstPerson: false, source: this );
	}

	void CleanupLocalVisuals() {
		if ( _loopSound is not null ) {
			_loopSound.Stop( WorldPosition, playEnd: true );
			_loopSound = null;
		}
		if ( _activeEffect.IsValid() ) _activeEffect.Destroy();
		if ( _domeGo.IsValid() ) _domeGo.Destroy();
		if ( _glowLight.IsValid() ) _glowLight.GameObject.Destroy();
		_activeEffect = null;
		_domeGo = null;
		_glowLight = null;
	}

	public void OnDamage( in DamageInfo damage ) {
		if ( !Networking.IsHost || _finished || !(damage.Damage > 0f) ) return;
		ReceiveEquipmentDamage( damage.Damage, damage.Attacker );
	}

	internal void ReceiveCoverShieldDamage( float amount, GameObject attacker ) {
		if ( !Networking.IsHost || _finished || !(amount > 0f) ) return;
		if ( Kind != Halo3EquipmentKind.DeployableCover || !CoverShieldUp ) return;

		_coverRechargeDelay = 5.0f;
		_coverShield -= amount;
		if ( _coverShield <= 0f ) {
			_coverShield = 0f;
			CoverShieldUp = false;
			BroadcastCoverShieldState( GameIdent, WorldPosition, WorldRotation, up: false );
		}
	}

	void ReceiveEquipmentDamage( float amount, GameObject attacker ) {
		if ( Kind is Halo3EquipmentKind.BubbleShield or Halo3EquipmentKind.GravityLift or Halo3EquipmentKind.Flare )
			return;

		_health -= amount;
		if ( _health > 0f ) return;

		if ( Kind == Halo3EquipmentKind.TripMine ) {
			DetonateTripMine( attacker );
		}
		else if ( Kind == Halo3EquipmentKind.PowerDrain ) {
			DetonatePowerDrain( attacker );
		}
		else {
			ExpireEquipment();
		}
	}

	protected override void OnUpdate() {
		if ( !Activated ) return;

		// Transition from one-shot deploy animation into looping emitting/idle animation.
		if ( !_deployAnimDone && _podRenderer.IsValid() && _podRenderer.Sequence.Duration > 0f
			&& _podRenderer.Sequence.Time >= _podRenderer.Sequence.Duration - 0.02f ) {
			_deployAnimDone = true;
			if ( !string.IsNullOrEmpty( _loopAnimName ) ) {
				_podRenderer.Sequence.Name = _loopAnimName;
				_podRenderer.Sequence.Looping = true;
				_podRenderer.Sequence.Time = 0f;
			}
		}

		// Keep spatial looping sound tracked to mobile equipment (Regenerator, Power Drain, Flare).
		if ( _loopSound is not null && !IsStationaryDeployable( Kind ) )
			_loopSound.Update( WorldPosition, 1f );

		if ( !_glowLight.IsValid() ) return;

		if ( Kind == Halo3EquipmentKind.TripMine ) {
			// Iconic Halo 3 Trip Mine red/amber blink.
			var blink = MathF.Sin( Time.Now * 10f ) > 0.25f ? 1f : 0.15f;
			_glowLight.LightColor = new Color( 1.0f, 0.25f, 0.12f ) * (3.5f * blink);
		}
		else if ( Kind == Halo3EquipmentKind.Flare ) {
			var fade = Duration > 0f ? Math.Clamp( 1f - ActiveAge / Duration, 0f, 1f ) : 0f;
			_glowLight.LightColor = new Color( 1.0f, 0.96f, 0.85f ) * (18f * MathF.Sqrt( fade ));
		}
		else if ( Kind is Halo3EquipmentKind.Regenerator or Halo3EquipmentKind.PowerDrain ) {
			var pulse = 0.65f + 0.35f * MathF.Sin( Time.Now * 8f );
			_glowLight.LightColor = Halo3EquipmentItem.AccentColor( Kind ) * (3.2f * pulse);
		}
	}

	bool HasGroundSupport( out SceneTraceResult hit ) {
		hit = Scene.Trace.Ray( WorldPosition + Vector3.Up * 12f, WorldPosition + Vector3.Down * 28f )
			.WithoutTags( "playercontroller", "player", "trigger", "projectile", "debris", "viewmodel" )
			.IgnoreGameObjectHierarchy( GameObject )
			.Run();
		return hit.Hit;
	}

	// Halo 3 maps drive gravlift.vmdl via PhantomVolumes automatically once activated.
	bool UsesHalo3MapPhantoms =>
		_usesHalo3MapPhantoms ??= HaloSceneMarkers.HasGen3Map( Scene );

	protected override void OnFixedUpdate() {
		if ( !Game.IsPlaying || Scene.IsEditor ) return;

		// Local owner player lift boost for Portable Gravity Lift on non-Halo-3 maps (Halo 3 maps use gravlift.phmo via PhantomVolumes).
		if ( Activated && Kind == Halo3EquipmentKind.GravityLift && !UsesHalo3MapPhantoms )
			ApplyLocalGravityLift();

		if ( !Networking.IsHost || _finished ) return;

		var dt = Time.Delta;
		if ( !Activated ) {
			_armTimer -= dt;
			_airborneTime += dt;
			var speed = _body.IsValid() ? _body.Velocity.Length : 0f;
			var grounded = HasGroundSupport( out var groundHit );
			if ( IsStationaryDeployable( Kind ) ) {
				// Never freeze in mid-air at throw apex: wait for actual ground contact (or 4s safety timeout).
				var settled = grounded && speed < 48f && _armTimer <= 0.15f;
				if ( (grounded && _armTimer <= 0f) || settled || _airborneTime >= 4.0f )
					ActivateHost( grounded ? groundHit : null );
			}
			else {
				// Mobile equipment (Regenerator, Power Drain, Flare) keep rolling/bouncing and activate on timer or settling.
				var settled = grounded && speed < 24f && _armTimer < DefaultArmDelay( Kind ) - 0.15f;
				if ( _armTimer <= 0f || settled )
					ActivateHost( null );
			}
			return;
		}

		ActiveAge += dt;

		switch ( Kind ) {
			case Halo3EquipmentKind.GravityLift:
				if ( !UsesHalo3MapPhantoms )
					TickGravityLiftObjects();
				break;

			case Halo3EquipmentKind.Regenerator:
				TickRegenerator( dt );
				break;

			case Halo3EquipmentKind.PowerDrain:
				TickPowerDrain( dt );
				break;

			case Halo3EquipmentKind.TripMine:
				TickTripMine( dt );
				break;

			case Halo3EquipmentKind.DeployableCover:
				TickDeployableCover( dt );
				break;
		}

		if ( ActiveAge >= Duration ) {
			if ( Kind == Halo3EquipmentKind.PowerDrain ) DetonatePowerDrain( null );
			else if ( Kind == Halo3EquipmentKind.TripMine ) SelfDestructTripMine();
			else ExpireEquipment();
		}
	}

	float GroundLiftOffset() {
		// Keep each deployed model sitting cleanly on the floor rather than buried underground.
		return Kind switch {
			Halo3EquipmentKind.BubbleShield => 29f,
			Halo3EquipmentKind.Regenerator => 29f,
			Halo3EquipmentKind.Flare => 22f,
			Halo3EquipmentKind.PowerDrain => 11f,
			Halo3EquipmentKind.GravityLift => 6f,
			Halo3EquipmentKind.TripMine => 2.5f,
			Halo3EquipmentKind.DeployableCover => 1f,
			_ => 4f,
		};
	}

	void ActivateHost( SceneTraceResult? groundHit ) {
		if ( Activated ) return;

		if ( IsStationaryDeployable( Kind ) ) {
			var tr = groundHit ?? Scene.Trace.Ray( WorldPosition + Vector3.Up * 16f, WorldPosition + Vector3.Down * 48f )
				.WithoutTags( "playercontroller", "player", "trigger", "projectile", "debris", "viewmodel" )
				.IgnoreGameObjectHierarchy( GameObject )
				.Run();
			if ( tr.Hit ) {
				var normal = tr.Normal.LengthSquared > 0.01f ? tr.Normal.Normal : Vector3.Up;
				WorldPosition = tr.HitPosition + normal * GroundLiftOffset();
				var fwd = WorldRotation.Forward;
				if ( Kind == Halo3EquipmentKind.TripMine ) {
					var proj = fwd - normal * Vector3.Dot( fwd, normal );
					if ( proj.LengthSquared < 0.01f ) proj = Vector3.Cross( normal, Vector3.Right );
					WorldRotation = Rotation.LookAt( proj.Normal, normal );
				}
				else {
					WorldRotation = Rotation.FromYaw( WorldRotation.Yaw() );
				}
				PhysicsLocked = true;
				ApplyPhysicsLock( true );
			}
		}

		Activated = true;
		ActiveAge = 0f;
		if ( Kind == Halo3EquipmentKind.Flare ) ActiveFlares.Add( this );
	}

	// Computes flare blinding intensity (0..1) for a viewer at eye looking along forward.
	public float EvaluateFlareBlindness( Vector3 eye, Vector3 forward ) {
		if ( !Activated || Kind != Halo3EquipmentKind.Flare || Duration <= 0f ) return 0f;
		var remaining = Math.Clamp( 1f - ActiveAge / Duration, 0f, 1f );
		if ( remaining <= 0f ) return 0f;

		var source = WorldPosition + Vector3.Up * 10f;
		var toFlare = source - eye;
		var dist = toFlare.Length;
		if ( dist > FlareBlindRadius || dist < 1f ) return 0f;

		// Occlusion check: walls block the flare's glare.
		var tr = Scene.Trace.Ray( eye, source )
			.WithoutTags( SightSkip )
			.IgnoreGameObjectHierarchy( GameObject )
			.Run();
		if ( tr.Hit && !tr.StartedSolid && tr.Fraction < 0.96f ) return 0f;

		var dir = toFlare / dist;
		var facing = Vector3.Dot( forward.Normal, dir );
		var angleWeight = Math.Clamp( (facing - 0.1f) / 0.85f, 0f, 1f );
		var distWeight = Math.Clamp( 1f - dist / FlareBlindRadius, 0f, 1f );
		var timeWeight = MathF.Min( 1f, remaining * 2.5f );

		// Even when turned slightly away, standing right next to the flare gives soft glare.
		var peripheral = distWeight * 0.35f;
		var direct = MathF.Pow( angleWeight, 1.35f ) * MathF.Pow( distWeight, 0.7f ) * 0.95f;
		return Math.Clamp( MathF.Max( direct, peripheral ) * timeWeight, 0f, 0.94f );
	}

	void ApplyLocalGravityLift() {
		var player = PlayerController.FindLocalPlayer();
		if ( !player.IsValid() || !player.Active || player.IsSeated || player.Health <= 0f || !player.Body.IsValid() )
			return;

		var local = WorldTransform.WithScale( 1f ).PointToLocal( player.WorldPosition + Vector3.Up * 24f );
		if ( local.z < -12f || local.z > GravLiftHeight ) return;
		if ( local.x * local.x + local.y * local.y > GravLiftRadius * GravLiftRadius ) return;

		player.PreventGrounding( 0.18f );
		var vel = player.Body.Velocity;
		// Straight up along the lift column (matching gravlift.phmo's direction_up; scaled for s&box gravity).
		var targetUp = 680f;
		if ( vel.z < targetUp )
			vel.z = MathF.Min( targetUp, vel.z + 2400f * Time.Delta );
		player.Body.Velocity = vel;
	}

	void TickGravityLiftObjects() {
		var center = WorldPosition + Vector3.Up * (GravLiftHeight * 0.45f);
		foreach ( var found in Scene.FindInPhysics( new Sphere( center, GravLiftHeight * 0.6f ) ) ) {
			if ( !found.IsValid() || found == GameObject || GameObject.IsDescendant( found ) ) continue;
			if ( found.GetComponentInParent<PlayerController>( true ) is not null ) continue;

			var rb = found.GetComponentInParent<Rigidbody>();
			if ( !rb.IsValid() || !rb.MotionEnabled ) continue;

			var local = WorldTransform.WithScale( 1f ).PointToLocal( found.WorldPosition );
			if ( local.z < -8f || local.z > GravLiftHeight ) continue;
			if ( local.x * local.x + local.y * local.y > GravLiftRadius * GravLiftRadius ) continue;

			var push = Vector3.Up * (640f * Time.Delta * 3.5f);
			HaloPush.Host( rb.GameObject, found.WorldPosition, push, byMass: true );
		}
	}

	void TickRegenerator( float dt ) {
		_pulseTimer -= dt;
		if ( _pulseTimer > 0f ) return;
		_pulseTimer = 0.25f;

		var pos = WorldPosition + Vector3.Up * 12f;
		var rSq = RegeneratorRadius * RegeneratorRadius;
		foreach ( var player in Scene.GetAllComponents<PlayerController>() ) {
			if ( !player.IsValid() || !player.Active || player.Health <= 0f ) continue;
			var center = player.WorldPosition + Vector3.Up * 36f;
			if ( center.DistanceSquared( pos ) > rSq || !HasBlastSight( pos, center, player.GameObject ) ) continue;

			HaloPlayerVitals.TryHeal( player, 9f );
			var armour = HaloPlayerVitals.GetArmour( player );
			var maxArmour = HaloPlayerVitals.GetMaxArmour( player );
			if ( armour < maxArmour )
				HaloPlayerVitals.TrySetArmour( player, MathF.Min( maxArmour, armour + 12f ) );
		}

		foreach ( var npc in Scene.GetAllComponents<Sandbox.Npcs.BaseNpc>() ) {
			if ( !npc.IsValid() || !npc.Active || npc.Health <= 0f ) continue;
			var center = npc.WorldPosition + Vector3.Up * 36f;
			if ( center.DistanceSquared( pos ) > rSq || !HasBlastSight( pos, center, npc.GameObject ) ) continue;
			if ( npc.Health < npc.MaxHealth )
				npc.Health = MathF.Min( npc.MaxHealth, npc.Health + 9f );
		}
	}

	void TickPowerDrain( float dt ) {
		_pulseTimer -= dt;
		if ( _pulseTimer > 0f ) return;
		_pulseTimer = 0.25f;

		var pos = WorldPosition + Vector3.Up * 12f;
		var rSq = PowerDrainRadius * PowerDrainRadius;

		// Halo 3's powerdrain_field.jpt! is shields-only (never lethally damages unshielded health; only the final blast deals body damage).
		foreach ( var player in Scene.GetAllComponents<PlayerController>() ) {
			if ( !player.IsValid() || !player.Active || player.Health <= 0f ) continue;
			var center = player.WorldPosition + Vector3.Up * 36f;
			if ( center.DistanceSquared( pos ) > rSq || !HasBlastSight( pos, center, player.GameObject ) ) continue;

			player.GameObject.Components.Get<HaloPowerupEffects>()?.DrainOvershield( 35f );
			var armour = HaloPlayerVitals.GetArmour( player );
			if ( armour > 0f )
				HaloPlayerVitals.TrySetArmour( player, MathF.Max( 0f, armour - 28f ) );
		}

		// EMP nearby Halo vehicles (stalls propulsion while letting momentum/gravity continue).
		foreach ( var vehicle in Scene.GetAllComponents<HaloVehicle>() ) {
			if ( !vehicle.IsValid() || !vehicle.Active ) continue;
			var vPos = vehicle.WorldPosition + Vector3.Up * 24f;
			if ( vPos.DistanceSquared( pos ) > rSq || !HasBlastSight( pos, vPos, vehicle.GameObject ) ) continue;
			Halo3VehicleEmp.Apply( vehicle, 3.5f );
		}
	}

	void TickTripMine( float dt ) {
		var pos = WorldPosition + WorldRotation.Up * 6f;
		var playerRSq = TripMineTriggerRadius * TripMineTriggerRadius;
		var vehicleRSq = TripMineVehicleRadius * TripMineVehicleRadius;
		var minSpeedSq = TripMineMinSpeed * TripMineMinSpeed;
		var triggered = false;

		foreach ( var player in Scene.GetAllComponents<PlayerController>() ) {
			if ( !player.IsValid() || !player.Active || player.Health <= 0f ) continue;
			if ( ActiveAge < 1.5f && player.GameObject.Id == DeployerId ) continue;
			var center = player.WorldPosition + Vector3.Up * 24f;
			if ( center.DistanceSquared( pos ) > playerRSq ) continue;
			// Halo 3 tripmine.eqip: requires speed >= 1.25 wu/s so crouch-walking slowly passes safely.
			if ( player.Velocity.LengthSquared < minSpeedSq ) continue;
			if ( !HasBlastSight( pos, center, player.GameObject ) ) continue;
			triggered = true;
			break;
		}

		if ( !triggered ) {
			foreach ( var npc in Scene.GetAllComponents<Sandbox.Npcs.BaseNpc>() ) {
				if ( !npc.IsValid() || !npc.Active || npc.Health <= 0f ) continue;
				var center = npc.WorldPosition + Vector3.Up * 24f;
				if ( center.DistanceSquared( pos ) <= playerRSq && HasBlastSight( pos, center, npc.GameObject ) ) {
					triggered = true;
					break;
				}
			}
		}

		if ( !triggered ) {
			foreach ( var vehicle in Scene.GetAllComponents<HaloVehicle>() ) {
				if ( !vehicle.IsValid() || !vehicle.Active ) continue;
				var vPos = vehicle.WorldPosition + Vector3.Up * 24f;
				if ( vPos.DistanceSquared( pos ) <= vehicleRSq && HasBlastSight( pos, vPos, vehicle.GameObject ) ) {
					triggered = true;
					break;
				}
			}
		}

		if ( triggered ) {
			_tripHoldTimer += dt;
			if ( _tripHoldTimer >= TripMineTriggerHoldSeconds )
				DetonateTripMine( null );
		}
		else {
			_tripHoldTimer = 0f;
		}
	}

	void TickDeployableCover( float dt ) {
		if ( CoverShieldUp ) return;
		_coverRechargeDelay -= dt;
		if ( _coverRechargeDelay > 0f ) return;

		_coverShield = 220f;
		CoverShieldUp = true;
		BroadcastCoverShieldState( GameIdent, WorldPosition, WorldRotation, up: true );
	}

	void DetonateTripMine( GameObject detonatedBy ) {
		if ( _finished ) return;
		_finished = true;

		var pos = WorldPosition + Vector3.Up * 6f;
		var attacker = detonatedBy.IsValid() ? detonatedBy : (DeployerId != Guid.Empty ? Scene.Directory.FindByGuid( DeployerId ) : null);
		ApplyBlastDamage( pos, TripMineBlastRadius, maxDamage: 165f, pushWu: 5.5f, shock: false, attacker );
		BroadcastEndEffect( GameIdent, (int)Kind, pos, WorldRotation, exploded: true );
		GameObject.Destroy();
	}

	void SelfDestructTripMine() {
		if ( _finished ) return;
		_finished = true;
		BroadcastEndEffect( GameIdent, (int)Kind, WorldPosition, WorldRotation, exploded: false );
		GameObject.Destroy();
	}

	void DetonatePowerDrain( GameObject detonatedBy ) {
		if ( _finished ) return;
		_finished = true;

		var pos = WorldPosition + Vector3.Up * 12f;
		var attacker = detonatedBy.IsValid() ? detonatedBy : (DeployerId != Guid.Empty ? Scene.Directory.FindByGuid( DeployerId ) : null);
		ApplyBlastDamage( pos, PowerDrainBlastRadius, maxDamage: 80f, pushWu: 3.5f, shock: true, attacker );

		foreach ( var vehicle in Scene.GetAllComponents<HaloVehicle>() ) {
			if ( vehicle.IsValid() && vehicle.Active && vehicle.WorldPosition.Distance( pos ) <= PowerDrainRadius )
				Halo3VehicleEmp.Apply( vehicle, 4.5f );
		}

		BroadcastEndEffect( GameIdent, (int)Kind, pos, WorldRotation, exploded: true );
		GameObject.Destroy();
	}

	void ExpireEquipment() {
		if ( _finished ) return;
		_finished = true;
		BroadcastEndEffect( GameIdent, (int)Kind, WorldPosition, WorldRotation, exploded: false );
		GameObject.Destroy();
	}

	void ApplyBlastDamage( Vector3 epicenter, float radius, float maxDamage, float pushWu, bool shock, GameObject attacker ) {
		var damaged = new HashSet<GameObject>();
		var attackerId = attacker.IsValid() ? attacker.Id : Guid.Empty;

		foreach ( var player in Scene.GetAllComponents<PlayerController>().ToArray() ) {
			if ( !player.IsValid() || !player.Active || player.Health <= 0f ) continue;
			var go = player.GameObject;
			if ( !damaged.Add( go ) || ReachArmorAbilityController.IsInvulnerable( go ) ) continue;

			var center = go.WorldPosition + Vector3.Up * 36f;
			var dist = center.Distance( epicenter );
			if ( dist > radius || !HasBlastSight( epicenter, center, go ) ) continue;

			var scale = Math.Clamp( 1f - dist / radius, 0.1f, 1f );
			var info = new DamageInfo( maxDamage * scale, attacker, GameObject ) {
				Position = center,
				Origin = epicenter,
			};
			info.Tags.Add( "explosion" );
			if ( shock ) info.Tags.Add( "shock" );
			go.GetComponentInParent<Component.IDamageable>()?.OnDamage( info );
		}

		foreach ( var npc in Scene.GetAllComponents<Sandbox.Npcs.BaseNpc>().ToArray() ) {
			if ( !npc.IsValid() || !npc.Active || npc.Health <= 0f ) continue;
			var go = npc.GameObject;
			if ( !damaged.Add( go ) ) continue;

			var center = go.WorldPosition + Vector3.Up * 36f;
			var dist = center.Distance( epicenter );
			if ( dist > radius || !HasBlastSight( epicenter, center, go ) ) continue;

			var scale = Math.Clamp( 1f - dist / radius, 0.1f, 1f );
			var info = new DamageInfo( maxDamage * scale, attacker, GameObject ) {
				Position = center,
				Origin = epicenter,
			};
			info.Tags.Add( "explosion" );
			go.GetComponentInParent<Component.IDamageable>()?.OnDamage( info );
		}

		foreach ( var found in Scene.FindInPhysics( new Sphere( epicenter, radius ) ) ) {
			if ( !found.IsValid() || found == GameObject || GameObject.IsDescendant( found ) ) continue;
			if ( found.Tags.Has( "debris", false ) || found.Tags.Has( "trigger", false ) ) continue;

			var barrel = found.GetComponentInParent<HaloExplosiveBarrel>();
			var target = barrel.IsValid() ? barrel.GameObject
				: HaloPush.Pushable( found ) ?? (found.GetComponentInParent<Component.IDamageable>() as Component)?.GameObject;
			if ( !target.IsValid() || target == GameObject || !damaged.Add( target ) ) continue;
			if ( target.GetComponentInParent<PlayerController>( true ) is not null || target.GetComponentInParent<Sandbox.Npcs.BaseNpc>( true ) is not null )
				continue;

			var dist = target.WorldPosition.Distance( epicenter );
			if ( dist > radius || !HasBlastSight( epicenter, target.WorldPosition, target ) ) continue;

			var scale = Math.Clamp( 1f - dist / radius, 0.1f, 1f );
			var dir = (target.WorldPosition - epicenter).LengthSquared > 1e-4f ? (target.WorldPosition - epicenter).Normal : Vector3.Up;
			if ( barrel.IsValid() ) {
				barrel.ApplyHaloDamage( maxDamage * scale * 1.5f, areaOfEffect: true, specialDeath: true, attackerId, GameObject.Name, target.WorldPosition, dir );
			}
			else {
				var info = new DamageInfo( maxDamage * scale, attacker, GameObject ) {
					Position = target.WorldPosition,
					Origin = epicenter,
				};
				info.Tags.Add( "explosion" );
				target.GetComponentInParent<Component.IDamageable>()?.OnDamage( info );
			}

			HaloPush.Host( target, target.WorldPosition, HaloPush.Velocity( HaloPush.Tip( dir, 0.25f ), pushWu * scale ), byMass: true );
		}
	}

	bool HasBlastSight( Vector3 from, Vector3 to, GameObject target ) {
		var tr = Scene.Trace.Ray( from, to )
			.WithoutTags( SightSkip )
			.IgnoreGameObjectHierarchy( GameObject )
			.IgnoreGameObjectHierarchy( target )
			.Run();
		return !tr.Hit || tr.Fraction > 0.96f;
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void BroadcastCoverShieldState( string game, Vector3 position, Rotation rotation, bool up ) {
		var effect = up ? "objects/equipment/instantcover/fx/shield_recharge" : "objects/equipment/instantcover/fx/shield_down";
		HaloExplosiveBarrel.SpawnEffectPrefab( game, effect, position, rotation, looping: false, muteSounds: false, parent: null );
		var sound = up
			? $"mount://{game}/sound/weapons/equipment/instantcover/shield_redeploy.sound"
			: $"mount://{game}/sound/weapons/equipment/instantcover/shield_down/shield_down/in.sound";
		HaloMountAssets.PlaySound( position, false, sound );
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void BroadcastEndEffect( string game, int kindInt, Vector3 position, Rotation rotation, bool exploded ) {
		var kind = (Halo3EquipmentKind)kindInt;
		switch ( kind ) {
			case Halo3EquipmentKind.BubbleShield:
				HaloExplosiveBarrel.SpawnEffectPrefab( game, "objects/equipment/bubbleshield/fx/detonation", position, rotation, looping: false, muteSounds: false, parent: null );
				HaloMountAssets.PlaySound( position, false, $"mount://{game}/sound/weapons/equipment/bubble_shield/bubble_deativate.sound" );
				HaloMountAssets.FlashLight( Game.ActiveScene, position + Vector3.Up * 64f, Halo3EquipmentItem.AccentColor( kind ), 240f, 0.22f );
				break;

			case Halo3EquipmentKind.GravityLift:
				HaloMountAssets.PlaySound( position, false, $"mount://{game}/sound/weapons/equipment/gravlift/gravlift_death.sound" );
				break;

			case Halo3EquipmentKind.Regenerator:
				HaloExplosiveBarrel.SpawnEffectPrefab( game, "objects/equipment/regenerator/fx/transition", position, rotation, looping: false, muteSounds: false, parent: null );
				HaloMountAssets.PlaySound( position, false, $"mount://{game}/sound/weapons/equipment/regenerator/regenerator_expl.sound" );
				HaloMountAssets.FlashLight( Game.ActiveScene, position + Vector3.Up * 16f, Halo3EquipmentItem.AccentColor( kind ), 220f, 0.25f );
				break;

			case Halo3EquipmentKind.PowerDrain:
				HaloExplosiveBarrel.SpawnEffectPrefab( game, "objects/equipment/powerdrain/fx/transition", position, rotation, looping: false, muteSounds: false, parent: null );
				HaloMountAssets.PlaySound( position, false, $"mount://{game}/sound/weapons/equipment/power_drain/power_drain_flash.sound" );
				HaloMountAssets.FlashLight( Game.ActiveScene, position + Vector3.Up * 24f, new Color( 0.4f, 0.75f, 1.0f ), 360f, 0.35f );
				break;

			case Halo3EquipmentKind.TripMine:
				if ( exploded ) {
					HaloExplosiveBarrel.SpawnEffectPrefab( game, "objects/equipment/tripmine/fx/detonation", position, rotation, looping: false, muteSounds: false, parent: null );
					HaloMountAssets.PlaySound( position, false, $"mount://{game}/sound/weapons/equipment/tripmine/tripmine_explosion.sound" );
					HaloMountAssets.FlashLight( Game.ActiveScene, position + Vector3.Up * 24f, new Color( 1.0f, 0.55f, 0.15f ), 420f, 0.35f );
				}
				break;

			case Halo3EquipmentKind.Flare:
				HaloExplosiveBarrel.SpawnEffectPrefab( game, "objects/equipment/superflare/fx/transition", position, rotation, looping: false, muteSounds: false, parent: null );
				HaloMountAssets.PlaySound( position, false, $"mount://{game}/sound/weapons/equipment/superflare/superflare_expl.sound" );
				break;

			case Halo3EquipmentKind.DeployableCover:
				HaloExplosiveBarrel.SpawnEffectPrefab( game, "objects/equipment/instantcover/fx/shield_collapse", position, rotation, looping: false, muteSounds: false, parent: null );
				break;
		}
	}
}

// Damage receiver for Bubble Shield dome, Deployable Cover barrier, and Reach Drop Shield dome.
public sealed class Halo3ShieldWall : Component, Component.IDamageable {
	public Halo3DeployedEquipment OwnerEquipment { get; set; }
	public Action<float, GameObject> OnShieldDamage { get; set; }
	public bool Destructible { get; set; }

	public void OnDamage( in DamageInfo damage ) {
		if ( !(damage.Damage > 0f) ) return;
		var hitPos = damage.Position != Vector3.Zero ? damage.Position : WorldPosition;
		HaloMountAssets.FlashLight( Scene, hitPos, Destructible ? new Color( 0.3f, 0.85f, 1f ) : new Color( 1f, 0.82f, 0.35f ), 90f, 0.12f );
		if ( Destructible && Networking.IsHost ) {
			if ( OnShieldDamage is not null ) OnShieldDamage( damage.Damage, damage.Attacker );
			else if ( OwnerEquipment.IsValid() ) OwnerEquipment.ReceiveCoverShieldDamage( damage.Damage, damage.Attacker );
		}
	}
}

// Temporary EMP stall applied to HaloVehicle or HavokVehicle by Power Drain or Reach Armor Lock EMP.
public sealed class Halo3VehicleEmp : Component {
	[Sync( SyncFlags.FromHost )] public float Remaining { get; set; }

	HaloVehicle _vehicle;
	HavokVehicle _havokVehicle;
	bool _frozeVehicle;
	PointLight _sparkLight;

	public static void Apply( HaloVehicle vehicle, float seconds ) {
		if ( !Networking.IsHost || !vehicle.IsValid() ) return;
		var emp = vehicle.GameObject.Components.Get<Halo3VehicleEmp>() ?? vehicle.GameObject.AddComponent<Halo3VehicleEmp>();
		emp.Refresh( vehicle, seconds );
	}

	public static void Apply( HavokVehicle vehicle, float seconds ) {
		if ( !Networking.IsHost || !vehicle.IsValid() ) return;
		var emp = vehicle.GameObject.Components.Get<Halo3VehicleEmp>() ?? vehicle.GameObject.AddComponent<Halo3VehicleEmp>();
		emp.Refresh( vehicle, seconds );
	}

	void Refresh( HaloVehicle vehicle, float seconds ) {
		_vehicle = vehicle;
		Remaining = MathF.Max( Remaining, seconds );
		if ( !vehicle.Frozen ) {
			vehicle.Frozen = true;
			_frozeVehicle = true;
		}
	}

	void Refresh( HavokVehicle vehicle, float seconds ) {
		_havokVehicle = vehicle;
		Remaining = MathF.Max( Remaining, seconds );
		if ( !vehicle.Frozen ) {
			vehicle.Frozen = true;
			_frozeVehicle = true;
		}
	}

	protected override void OnFixedUpdate() {
		if ( !Networking.IsHost ) return;
		if ( Remaining <= 0f ) {
			Release();
			Destroy();
			return;
		}
		Remaining = MathF.Max( 0f, Remaining - Time.Delta );
		if ( Remaining <= 0f ) {
			Release();
			Destroy();
		}
	}

	protected override void OnUpdate() {
		if ( Application.IsHeadless ) return;
		if ( Remaining > 0f ) {
			if ( !_sparkLight.IsValid() ) {
				var go = Scene.CreateLocalObject( "emp_spark_light" );
				go.SetParent( GameObject, false );
				go.LocalPosition = Vector3.Up * 36f;
				_sparkLight = go.AddComponent<PointLight>();
				_sparkLight.Shadows = false;
				_sparkLight.Radius = 150f;
			}
			var flicker = Game.Random.Float( 0.4f, 1.0f );
			_sparkLight.LightColor = new Color( 0.35f, 0.72f, 1.0f ) * (4.0f * flicker);
		}
		else if ( _sparkLight.IsValid() ) {
			_sparkLight.GameObject.Destroy();
			_sparkLight = null;
		}
	}

	protected override void OnDestroy() {
		Release();
		if ( _sparkLight.IsValid() ) _sparkLight.GameObject.Destroy();
		_sparkLight = null;
	}

	void Release() {
		if ( !Networking.IsHost || !_frozeVehicle ) return;
		if ( _vehicle.IsValid() ) _vehicle.Frozen = false;
		if ( _havokVehicle.IsValid() ) _havokVehicle.Frozen = false;
		_frozeVehicle = false;
	}
}

// Local screen glare overlay driven by active Halo 3 Flares in the scene.
public sealed class HaloFlareScreenOverlay : PanelComponent {
	static readonly ConditionalWeakTable<Scene, HaloFlareScreenOverlay> _byScene = new();
	readonly List<Halo3DeployedEquipment> _staleFlares = new();
	Panel _glare;
	float _currentIntensity;

	public static void Ensure( Scene scene ) {
		if ( scene is null || Application.IsHeadless ) return;
		if ( _byScene.TryGetValue( scene, out var cached ) && cached.IsValid() ) return;
		var existing = scene.GetAllComponents<HaloFlareScreenOverlay>().FirstOrDefault( o => o.IsValid() );
		if ( existing.IsValid() ) {
			_byScene.AddOrUpdate( scene, existing );
			return;
		}

		var go = scene.CreateLocalObject( "halo3_flare_overlay" );
		go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.Hidden;
		go.AddComponent<ScreenPanel>();
		_byScene.AddOrUpdate( scene, go.AddComponent<HaloFlareScreenOverlay>() );
	}

	protected override void OnStart() {
		base.OnStart();
		EnsureGlarePanel();
	}

	void EnsureGlarePanel() {
		if ( _glare is not null || Panel is null ) return;
		Panel.Style.Position = PositionMode.Absolute;
		Panel.Style.Left = 0;
		Panel.Style.Top = 0;
		Panel.Style.Width = Length.Percent( 100 );
		Panel.Style.Height = Length.Percent( 100 );
		Panel.Style.PointerEvents = PointerEvents.None;

		_glare = Panel.Add.Panel( "glare" );
		_glare.Style.Position = PositionMode.Absolute;
		_glare.Style.Left = 0;
		_glare.Style.Top = 0;
		_glare.Style.Width = Length.Percent( 100 );
		_glare.Style.Height = Length.Percent( 100 );
		_glare.Style.PointerEvents = PointerEvents.None;
		_glare.Style.BackgroundColor = Color.Transparent;
	}

	protected override void OnUpdate() {
		EnsureGlarePanel();
		if ( _glare is null ) return;

		var target = 0f;
		var flares = Halo3DeployedEquipment.ActiveFlares;
		if ( flares.Count > 0 ) {
			var camera = Scene.Camera;
			if ( camera.IsValid() ) {
				var eye = camera.WorldPosition;
				var forward = camera.WorldRotation.Forward;
				_staleFlares.Clear();
				foreach ( var eq in flares ) {
					if ( !eq.IsValid() || !eq.Active ) {
						_staleFlares.Add( eq );
						continue;
					}
					if ( eq.Scene != Scene || !eq.Activated || eq.Kind != Halo3EquipmentKind.Flare ) continue;
					target = MathF.Max( target, eq.EvaluateFlareBlindness( eye, forward ) );
				}
				for ( var i = 0; i < _staleFlares.Count; i++ ) flares.Remove( _staleFlares[i] );
				_staleFlares.Clear();
			}
		}
		else if ( _currentIntensity <= 0f ) {
			return;
		}

		// Instant ramp up into flash, smooth eye recovery fade out.
		var rate = target > _currentIntensity ? 14f : 2.6f;
		_currentIntensity = MathX.Lerp( _currentIntensity, target, Math.Clamp( Time.Delta * rate, 0f, 1f ) );
		if ( _currentIntensity < 0.005f ) {
			_currentIntensity = 0f;
			_glare.Style.BackgroundColor = Color.Transparent;
			return;
		}

		_glare.Style.BackgroundColor = new Color( 1.0f, 0.98f, 0.90f, _currentIntensity );
	}
}
