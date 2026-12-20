using Halo2.Combat;
using HaloShared;

namespace HaloWeapons;

public sealed partial class Gen3Weapon
{
	WeaponSlotState NewSlot() => WeaponSlotState.For( WeaponTag, Loaded, Reserve, Age ) with {
		Heat = Heat, Overheated = Overheated,
		Trigger0 = new TriggerState { Armed = true }, Trigger1 = new TriggerState { Armed = true }
	};

	void Store( WeaponSlotState slot )
	{
		Loaded = slot.Loaded;
		Reserve = slot.Reserve;
		Age = slot.Age;
		Heat = slot.Heat;
		Overheated = slot.Overheated;
		ChargeLevel = slot.Trigger0.Phase switch {
			TriggerPhase.Charged => 1,
			TriggerPhase.Charging => 1 - slot.Trigger0.Timer / (float)Math.Max( 1, WorldUnits.SecondsToTicks( Tag.Trigger( 0 ).ChargingTime ) ),
			_ => 0
		};
		PublishClip( Loaded );
	}

	void UpdateHands( ref ushort buttons )
	{
		if ( !DualWielding && _state.Holds( 1 ) ) Unpair();
		if ( (buttons & ~_state.Buttons & HaloButtons.Use) != 0 && Tag.CanDualWield && !_state.Throwing && !_state.Meleeing )
		{
			if ( DualWielding ) Unpair();
			// Both hands read this weapon's game data, so only a weapon of the same game pairs with it.
			else if ( Inventory?.Items.OfType<Gen3Weapon>().FirstOrDefault( w => w != this && w.Loaded >= 0 && w.Tag?.CanDualWield == true && SameGame( w ) ) is { } other )
			{
				LeftWeapon = other;
				_state.Slot1 = other.NewSlot();
				_state.DesiredLeft = 1;
				_state.DesiredZoom = -1;
			}
		}
		if ( DualWielding && (buttons & HaloButtons.Zoom) != 0 )
			buttons = (ushort)((buttons & ~HaloButtons.Zoom) | CombatButtons.FireLeft);
	}

	bool SameGame( Gen3Weapon other ) => string.Equals( other.GameIdent, GameIdent, StringComparison.OrdinalIgnoreCase );

	void Unpair()
	{
		if ( LeftWeapon.IsValid() ) LeftWeapon.ChargeLevel = 0;
		LeftWeapon = null;
		_state.LeftSlot = _state.DesiredLeft = -1;
		_state.Slot1 = CombatState.EmptySlot;
		DestroyLeftModel();
	}

	void ICombatEvents.LeftDropped( int slot, WeaponSlotState weapon )
	{
		if ( DualWielding ) LeftWeapon.Store( weapon );
		Unpair();
	}

	PlayerController _supportCamera;
	bool _forcedThirdPerson;
	GameObject _leftModel;
	string _leftModelTag;
	Gen3WeaponAttachments _worldAttachments, _leftWorldAttachments;
	float _worldReadyTime;
	bool _worldWasActive;

	void EndSupportCamera()
	{
		if ( _forcedThirdPerson && _supportCamera.IsValid() ) _supportCamera.ThirdPerson = false;
		_forcedThirdPerson = false;
		_supportCamera = null;
	}

	void DestroyLeftModel()
	{
		_leftWorldAttachments?.Stop( WorldPosition, playEnd: false );
		_leftWorldAttachments = null;
		if ( _leftModel.IsValid() ) _leftModel.Destroy();
		_leftModel = null;
		_leftModelTag = null;
	}

	protected override void OnDisabled()
	{
		StopTrackingSound();
		_worldAttachments?.Stop( WorldPosition, playEnd: false );
		_worldAttachments = null;
		EndSupportCamera();
		DestroyLeftModel();
		StopMelee();
		base.OnDisabled();
	}

	protected override void UpdateWorldModels()
	{
		if ( Application.IsDedicatedServer || Data is null ) return;

		// Drive 3P held and dropped models' shader functions (e.g. Energy Sword blade) and attachments.
		var heldActive = IsActive && !IsDropped && WorldModel.IsValid();
		if ( heldActive && !_worldWasActive ) _worldReadyTime = 0f;
		else if ( heldActive ) _worldReadyTime += Time.Delta;
		else _worldReadyTime = 0f;
		_worldWasActive = heldActive;

		var activeRenderer = heldActive ? WorldModel.GetComponent<ModelRenderer>()
			: (IsDropped && DroppedGameObject.IsValid() ? DroppedGameObject.GetComponent<ModelRenderer>() : null);
		var showWorldVisuals = heldActive && (IsProxy || SeenFromOutside( Owner?.Controller, Scene ) || IsSupportWeapon);
		if ( activeRenderer.IsValid() && !string.IsNullOrEmpty( WeaponTag ) )
		{
			if ( _worldAttachments is null || _worldAttachments.WeaponPath != WeaponTag )
			{
				_worldAttachments?.Stop( WorldPosition, playEnd: false );
				_worldAttachments = new Gen3WeaponAttachments( Data, WeaponTag, (GameObject.Id, "world"), firstPerson: false, dualPan: 0, localSound: false );
			}
			var tag = Tag;
			var mag = tag?.Magazine( 0 );
			var ammo = mag is { RoundsLoadedMaximum: > 0 } ? (float)Loaded / mag.RoundsLoadedMaximum : (Age < 0.9999f ? 1f : 0f);
			var sinceReadied = !IsProxy ? (float)_sinceReadied : _worldReadyTime;
			var slot = !IsProxy ? _state.SlotOf( _state.ActiveSlot ) : default;
			var firing = !IsProxy && slot.Barrel0.Phase == BarrelPhase.Firing ? MathF.Max( slot.Barrel0.RateOfFire, 0.001f ) : 0f;
			var inputs = new Gen3WeaponAttachments.Inputs(
				PrimaryFiring: firing,
				DualWielding: DualWielding,
				IsLeft: false,
				TriggerDown: firing > 0f,
				Ammunition: ammo,
				Charge: ChargeLevel,
				Heat: Heat,
				Age: Age,
				Overheated: Overheated,
				SinceReadied: sinceReadied,
				TurnOnTime: tag?.TurnOnTime ?? 0f,
				Stowed: !heldActive );
			var pos = activeRenderer.WorldPosition;
			var fwd = activeRenderer.WorldRotation.Forward;
			_worldAttachments.Update( inputs, pos, fwd, activeRenderer, activeRenderer.GameObject,
				visualsEnabled: showWorldVisuals, audioEnabled: showWorldVisuals && IsProxy, owner: Owner?.Controller );
		}
		else if ( _worldAttachments is not null )
		{
			_worldAttachments.Stop( WorldPosition, playEnd: false );
			_worldAttachments = null;
		}

		if ( !IsActive || !DualWielding || Owner?.Controller?.Renderer is not { } renderer
			|| !renderer.TryGetBoneTransform( "hold_L", out var hold ) )
		{
			DestroyLeftModel();
			return;
		}
		if ( !_leftModel.IsValid() || _leftModelTag != LeftWeaponTag )
		{
			DestroyLeftModel();
			if ( LeftWeapon.HaloModel is not { } model ) return;
			_leftModel = new GameObject( renderer.GameObject, true, "halo 3 left weapon" );
			_leftModel.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
			_leftModel.Tags.Add( "firstperson-hidden" );
			var held = _leftModel.AddComponent<ModelRenderer>();
			held.Model = model;
			held.CreateAttachments = true;
			_leftModelTag = LeftWeaponTag;
		}
		if ( HeldPlacement( _leftModel, LeftWeapon?.Tag, left: true ) is { } posed )
			_leftModel.WorldTransform = posed;
		else
			_leftModel.WorldTransform = hold.ToWorld( new Transform( LeftWeapon.HoldOffset, LeftWeapon.HoldAngles.ToRotation() ) ).WithScale( 1 );

		var leftRenderer = _leftModel.GetComponent<ModelRenderer>();
		if ( leftRenderer.IsValid() && LeftWeapon.IsValid() && !string.IsNullOrEmpty( LeftWeaponTag ) )
		{
			if ( _leftWorldAttachments is null || _leftWorldAttachments.WeaponPath != LeftWeaponTag )
			{
				_leftWorldAttachments?.Stop( leftRenderer.WorldPosition, playEnd: false );
				_leftWorldAttachments = new Gen3WeaponAttachments( Data, LeftWeaponTag, (GameObject.Id, "world_left"), firstPerson: false, dualPan: 0, localSound: false );
			}
			var ltag = LeftWeapon.Tag;
			var lmag = ltag?.Magazine( 0 );
			var lammo = lmag is { RoundsLoadedMaximum: > 0 } ? (float)LeftWeapon.Loaded / lmag.RoundsLoadedMaximum : (LeftWeapon.Age < 0.9999f ? 1f : 0f);
			var linputs = new Gen3WeaponAttachments.Inputs(
				PrimaryFiring: 0f, DualWielding: true, IsLeft: true, TriggerDown: false,
				Ammunition: lammo, Charge: LeftWeapon.ChargeLevel, Heat: LeftWeapon.Heat, Age: LeftWeapon.Age,
				Overheated: LeftWeapon.Overheated, SinceReadied: 10f, TurnOnTime: ltag?.TurnOnTime ?? 0f, Stowed: false );
			var showLeft = IsProxy || SeenFromOutside( Owner?.Controller, Scene );
			_leftWorldAttachments.Update( linputs, leftRenderer.WorldPosition, leftRenderer.WorldRotation.Forward,
				leftRenderer, leftRenderer.GameObject, visualsEnabled: showLeft, audioEnabled: showLeft && IsProxy, owner: Owner?.Controller );
		}
	}

	MeleeMovement _melee;
	float _pendingAge;

	CombatEnvironment EnvironmentFor( ushort buttons )
	{
		var runForward = Data?.Player?.RunForward is > 0 and var rf ? rf : 2.25f;
		var forwardSpeed = WorldUnits.ToWorldUnits( Vector3.Dot( Owner.Controller?.Velocity ?? default, EyeAngles.Forward ) ) / runForward;
		var env = new CombatEnvironment {
			CommandTick = (int)HaloTick.Count,
			MeleeEta = _melee.CombatEta,
			Airborne = _airborneTicks > 0,
			MeleeScale = _airborneTicks > 7 ? 1f : forwardSpeed > 0.9f ? 127f / 255f : 0f,
		};

		var trigger = (buttons & HaloButtons.Fire) != 0;
		var meleeKey = (buttons & HaloButtons.Melee) != 0;
		var unit = Halo2Unit.For( Owner.GameObject );
		if ( unit is not null && Tag is { TargetTracking: [var tracking, ..] } )
			env.TrackTarget = FindTrackTargetId( unit, Tag, tracking, ZoomLevel, EyePosition, EyeAngles.Forward, Data?.Spartan?.AutoaimWidth ?? 0 );
		if ( unit is not null && Tag is not null && (meleeKey || (trigger && (Tag.MeleeOnly || Tag.HasFlag( "primary trigger melee attacks" )))) )
		{
			var aim = EyeAngles.ToRotation();
			// Standard Halo 3 melee lunge/magnetism for all weapons.
			env.StrikeTarget = MeleeTargets.Id( HaloCombat.StrikeTarget( unit, Tag, EyePosition, aim, RewindContext.None ) );
			if ( Tag.MeleeOnly && Age < 1 && trigger )
			{
				var target = Halo2.Combat.AutoAim.DashTarget( unit, Tag, ZoomLevel, EyePosition,
					Owner.WorldPosition, aim.Forward, RewindContext.None, Data.Spartan?.AutoaimWidth ?? 0 );
				env.DashTarget = MeleeTargets.Id( target );
			}
		}
		return env;
	}

	void MoveMelee()
	{
		var controller = Owner?.Controller;
		var move = controller is null ? null : HaloDrivenMove.For( controller );
		if ( move is null ) return;
		if ( !_melee.Active )
		{
			move.Velocity = null;
			return;
		}
		// Use the standing Spartan capsule in world units, with Sandbox positions and velocities in inches.
		var unit = MeleeTargets.Find( Scene, _melee.Target );
		MeleeBody? body = unit is null ? null : new( unit.WorldPosition, unit.MoveVelocity, 0.175f, 0.725f );
		var velocity = _melee.Tick( Owner.WorldPosition, controller.Velocity, 0.175f, 0.725f, EyeAngles.Forward, body );
		move.Velocity = _melee.Active ? velocity : null;
	}

	void StopMelee()
	{
		if ( !_melee.Active ) return;
		_melee = default;
		if ( Owner?.Controller?.GetComponent<HaloDrivenMove>( true ) is { } move ) move.Velocity = null;
	}

	// The multiplayer sword carries ten kills. Its external aging amount is zero.
	[Rpc.Owner( NetFlags.HostOnly )]
	internal void SwordKill()
	{
		if ( Tag?.HasFlag( "weapon ages with each kill" ) != true ) return;
		Age = MathF.Min( 1, Age + 0.1f );
		if ( _state.Holds( 0 ) ) _pendingAge += 0.1f;
	}

	static int TrackTargetId( GameObject go ) => go.IsValid() ? go.Id.GetHashCode() | 1 : 0;

	static Guid FindTrackTarget( Scene scene, int id )
	{
		if ( id == 0 || scene is null ) return Guid.Empty;
		foreach ( var u in Halo2Unit.All( scene ) )
			if ( TrackTargetId( u.GameObject ) == id ) return u.GameObject.Id;
		foreach ( var v in scene.GetAllComponents<HavokVehicle>() )
			if ( v.IsValid() && !v.IsAttachedTurret && TrackTargetId( v.GameObject ) == id ) return v.GameObject.Id;
		foreach ( var v in scene.GetAllComponents<HaloVehicle>() )
			if ( v.IsValid() && TrackTargetId( v.GameObject ) == id ) return v.GameObject.Id;
		return Guid.Empty;
	}

	static int FindTrackTargetId( Halo2Unit shooter, Halo2.Data.WeaponTag tag, Halo2.Data.TargetTrackingTag tracking,
		int zoomLevel, Vector3 origin, Vector3 forward, float autoaimWidth )
	{
		if ( !Halo2.Combat.AutoAim.GetParameters( tag, zoomLevel, out var parameters ) ) return 0;
		var scene = shooter.Scene;
		GameObject best = null;
		var bestAngle = float.MaxValue;
		var bestDist = float.MaxValue;

		if ( tracking.Tracks( "bipeds" ) && Halo2.Combat.AutoAim.Search( shooter, parameters, origin, forward, out var target, autoaimWidth )
			&& target.AutoaimLevel >= 1f )
		{
			best = target.Unit.GameObject;
			bestAngle = target.Angle;
			bestDist = target.Distance;
		}

		var wantAir = tracking.Tracks( "flying_vehicles" );
		var wantGround = tracking.Tracks( "ground_vehicles" );
		if ( (wantAir || wantGround) && scene is not null )
		{
			foreach ( var v in scene.GetAllComponents<HavokVehicle>() )
			{
				if ( !v.IsValid() || v.IsAttachedTurret || v.SeatOf( shooter.Player ) is not null ) continue;
				var kind = v.Definition?.Kind ?? Blam.Vehicles.HavokVehicleKind.HumanJeep;
				var isAir = kind is Blam.Vehicles.HavokVehicleKind.AlienFighter or Blam.Vehicles.HavokVehicleKind.Vtol or Blam.Vehicles.HavokVehicleKind.HumanPlane or Blam.Vehicles.HavokVehicleKind.SpaceFighter;
				var isGround = kind is Blam.Vehicles.HavokVehicleKind.HumanJeep or Blam.Vehicles.HavokVehicleKind.HumanTank or Blam.Vehicles.HavokVehicleKind.AlienScout or Blam.Vehicles.HavokVehicleKind.Chopper;
				if ( !(isAir && wantAir || isGround && wantGround) ) continue;
				var center = v.Center;
				var delta = center - origin;
				var dist = delta.Length;
				if ( dist <= 1f || dist > parameters.AutoaimRange ) continue;
				var angle = MathF.Acos( Math.Clamp( Vector3.Dot( forward, delta / dist ), -1f, 1f ) ).RadianToDegree();
				if ( angle > parameters.AutoaimAngle ) continue;
				var tr = scene.Trace.Ray( origin, center ).WithoutTags( Halo2Unit.NotLevel ).IgnoreGameObjectHierarchy( v.GameObject ).Run();
				if ( tr.Hit && tr.Fraction < 0.98f ) continue;
				if ( best is null || angle < bestAngle || (MathF.Abs( angle - bestAngle ) < 0.5f && dist < bestDist) )
				{
					best = v.GameObject;
					bestAngle = angle;
					bestDist = dist;
				}
			}
		}

		return best is not null ? TrackTargetId( best ) : 0;
	}
}
