using System;
using System.Collections.Generic;
using System.Linq;
using Blam.Gen3;
using Blam.Vehicles;
using Halo2.Combat;
using Halo2.Data;
using HaloShared;
using Sandbox.Mounting.Blam;
using Sandbox.Mounting.Blam.Gen3;

namespace HaloWeapons;

// Vehicle weapons, horns, projectile firing and replication for Halo 2 and Halo 3 Havok vehicles; riders' crosshairs are Halo's own HUD (HavokRiderHud).
public sealed partial class HavokVehicle
{
	static ushort _testHavokGun;
	static RealTimeUntil _testHavokGunFor;

	// Holds vehicle triggers (1 = primary, 2 = secondary) for automated testing.
	[ConCmd( "halo_havok_gun_hold" )]
	public static void TestHavokGun( int buttons, float seconds )
	{
		_testHavokGun = (ushort)(buttons & 3);
		_testHavokGunFor = seconds;
	}

	GameObject RootVehicleObject => ParentVehicle.IsValid() ? ParentVehicle.GameObject : GameObject;
	int GunShooter => Math.Abs( GameObject.Id.GetHashCode() ) % 4096;

	VehicleCombatData _combatData;
	readonly CombatSim _primarySim = new();
	readonly CombatSim _secondarySim = new();
	CombatState _primaryState = CombatState.Empty;
	CombatState _secondaryState = CombatState.Empty;
	VehicleWeaponEvents _primaryEvents;
	VehicleWeaponEvents _secondaryEvents;
	readonly FiringEffectCycle[] _firingEffects = [new(), new(), new(), new()];
	readonly int[] _staggerCounters = new int[4];

	string _primaryPath;
	string _secondaryPath;
	string _primarySimKey;
	string _secondarySimKey;
	WeaponTag _primaryTag;
	WeaponTag _secondaryTag;
	bool _secondaryFromSecondTrigger;
	bool _weaponReady;
	int _halo2DataGen = -1;

	PlayerController _gunner;
	Vector3 _gunLook;
	ushort _primaryButtons;
	ushort _secondaryButtons;

	bool HasSecondaryWeapon => _secondaryTag is not null && !string.IsNullOrEmpty( _secondarySimKey );

	partial void InitWeapon()
	{
		_weaponReady = false;
		_primaryTag = null;
		_secondaryTag = null;
		_primaryPath = null;
		_secondaryPath = null;
		_primarySimKey = null;
		_secondarySimKey = null;
		_secondaryFromSecondTrigger = false;
		_primaryState = CombatState.Empty;
		_secondaryState = CombatState.Empty;
		_primaryEvents ??= new VehicleWeaponEvents( this, 0 );
		_secondaryEvents ??= new VehicleWeaponEvents( this, 1 );
		EnsureWeaponData();
	}

	void EnsureWeaponData()
	{
		if ( !IsGen3 && _halo2DataGen != HaloDataStore.Generation )
		{
			_halo2DataGen = HaloDataStore.Generation;
			_weaponReady = false;
		}
		if ( _weaponReady ) return;

		var def = Definition;
		if ( def is null || def.WeaponPaths.Count == 0 )
		{
			_weaponReady = true;
			return;
		}

		ICombatData inner = IsGen3 ? Gen3Mount.Find( GameIdent )?.Combat : GameCombatData.Instance;
		if ( inner is null || (!IsGen3 && !HaloDataStore.IsAvailable) ) return;

		_primaryPath = def.WeaponPaths[0];
		_primaryTag = ResolveWeaponTag( inner, _primaryPath );
		if ( _primaryTag is null ) return;

		_secondaryPath = null;
		_secondaryTag = null;
		_secondaryFromSecondTrigger = false;

		if ( def.WeaponPaths.Count >= 2 )
		{
			var second = ResolveWeaponTag( inner, def.WeaponPaths[1] );
			if ( second is not null )
			{
				_secondaryPath = def.WeaponPaths[1];
				_secondaryTag = second;
			}
		}

		if ( _secondaryTag is null && _primaryTag.NewTriggers is { Count: >= 2 } )
		{
			var t1 = _primaryTag.Trigger( 1 );
			if ( t1 is not null && _primaryTag.Barrel( t1.PrimaryBarrel ) is not null )
			{
				_secondaryPath = _primaryPath;
				_secondaryTag = _primaryTag;
				_secondaryFromSecondTrigger = true;
			}
		}

		_combatData = new VehicleCombatData( inner, !IsGen3 );
		if ( _secondaryFromSecondTrigger )
		{
			_primarySimKey = _primaryPath + "#0";
			_secondarySimKey = _primaryPath + "#1";
			_combatData.RegisterOverride( _primarySimKey, CloneWithSingleTrigger( _primaryTag, 0 ) );
			_combatData.RegisterOverride( _secondarySimKey, CloneWithSingleTrigger( _primaryTag, 1 ) );
		}
		else
		{
			_primarySimKey = _primaryPath;
			_secondarySimKey = _secondaryTag is not null ? _secondaryPath : null;
			_combatData.RegisterOverride( _primarySimKey, _primaryTag );
			if ( _secondaryTag is not null ) _combatData.RegisterOverride( _secondarySimKey, _secondaryTag );
		}

		_primarySim.Data = _combatData;
		_secondarySim.Data = _combatData;
		_primaryState = CreateWeaponState( _primarySimKey, _primaryTag );
		_secondaryState = HasSecondaryWeapon ? CreateWeaponState( _secondarySimKey, _secondaryTag ) : CombatState.Empty;

		if ( !Application.IsDedicatedServer )
		{
			if ( IsGen3 )
			{
				var h3 = Gen3Mount.Find( GameIdent )?.Combat;
				Gen3SoundPlayer.PreloadWeapon( GameIdent, h3, _primaryPath );
				if ( !string.IsNullOrEmpty( _secondaryPath ) && _secondaryPath != _primaryPath )
					Gen3SoundPlayer.PreloadWeapon( GameIdent, h3, _secondaryPath );
			}
			else
			{
				HaloSounds.PreloadWeapon( _primaryPath );
				if ( !string.IsNullOrEmpty( _secondaryPath ) && _secondaryPath != _primaryPath )
					HaloSounds.PreloadWeapon( _secondaryPath );
			}
		}

		_weaponReady = true;
	}

	WeaponTag ResolveWeaponTag( ICombatData inner, string path )
	{
		if ( string.IsNullOrEmpty( path ) ) return null;
		var tag = inner.Weapon( path );
		if ( tag is not null || IsGen3 ) return tag;
		return HaloDataStore.Tag<WeaponTag>( path );
	}

	static CombatState CreateWeaponState( string key, WeaponTag tag )
	{
		var state = CombatState.Empty;
		var mag = tag?.Magazine( 0 );
		var loaded = mag is null ? 0 : (mag.RoundsLoadedMaximum > 0 ? mag.RoundsLoadedMaximum : mag.RoundsTotalInitial);
		var reserve = mag is null ? 0 : Math.Max( mag.RoundsInventoryMaximum, 9999 );
		state.Slot0 = WeaponSlotState.For( key, loaded, reserve, 0f );
		state.Slot0.Trigger0.Armed = true;
		state.Slot0.Trigger1.Armed = true;
		state.ActiveSlot = 0;
		state.DesiredSlot = 0;
		state.ReadiedPath = key;
		return state;
	}

	static WeaponTag CloneWithSingleTrigger( WeaponTag source, int triggerIndex ) => new()
	{
		HudInterface = source.HudInterface,
		Model = source.Model,
		MaterialEffects = source.MaterialEffects,
		WeaponFlags = source.WeaponFlags,
		HeatRecoveryThreshold = source.HeatRecoveryThreshold,
		OverheatedThreshold = source.OverheatedThreshold,
		ExternalAgingAmount = source.ExternalAgingAmount,
		HeatLossPerSecond = source.HeatLossPerSecond,
		OverheatedHeatLossPerSecond = source.OverheatedHeatLossPerSecond,
		AgeHeatRecoveryPenalty = source.AgeHeatRecoveryPenalty,
		AgeRateOfFirePenalty = source.AgeRateOfFirePenalty,
		Overheated = source.Overheated,
		OverheatedDamageEffect = source.OverheatedDamageEffect,
		AutoaimAngle = source.AutoaimAngle,
		AutoaimRange = source.AutoaimRange,
		MagnetismAngle = source.MagnetismAngle,
		MagnetismRange = source.MagnetismRange,
		DeviationAngle = source.DeviationAngle,
		WeaponType = source.WeaponType,
		Magazines = source.Magazines,
		Barrels = source.Barrels,
		NewTriggers = [source.Trigger( triggerIndex )],
	};

	partial void ReadGunControls( PlayerController gunner, Connection input, bool isDriver )
	{
		_primaryButtons = 0;
		_secondaryButtons = 0;

		if ( !gunner.IsValid() )
		{
			_gunner = null;
			return;
		}

		_gunner = gunner;
		_gunLook = gunner.EyeTransform.Forward;
		GunAimDirection = _gunLook;

		var test = _testHavokGunFor > 0 ? _testHavokGun : (ushort)0;
		var firePrimary = (test & 1) != 0 || (input is not null && input.Down( "attack1" ));
		var fireSecondary = (test & 2) != 0 || (input is not null && input.Down( "attack2" ));
		var reload = input is not null && input.Down( "reload" );

		if ( firePrimary ) _primaryButtons |= CombatButtons.Fire;
		if ( reload ) _primaryButtons |= CombatButtons.Reload;

		if ( HasSecondaryWeapon )
		{
			// Ghost, Wraith, and Chopper reserve attack2 for boost unless a secondary barrel exists.
			if ( fireSecondary ) _secondaryButtons |= CombatButtons.Fire;
			if ( reload ) _secondaryButtons |= CombatButtons.Reload;
		}
	}

	partial void TickWeapon()
	{
		EnsureWeaponData();
		if ( _primaryTag is null || _combatData is null ) return;

		KeepInfiniteReserve( ref _primaryState, _primaryTag );
		var env = new CombatEnvironment { CommandTick = (int)HaloTick.Count };
		var hasGunner = _gunner.IsValid();

		_primarySim.Tick( ref _primaryState, hasGunner ? _primaryButtons : (ushort)0, env, _primaryEvents );

		if ( HasSecondaryWeapon )
		{
			KeepInfiniteReserve( ref _secondaryState, _secondaryTag );
			_secondarySim.Tick( ref _secondaryState, hasGunner ? _secondaryButtons : (ushort)0, env, _secondaryEvents );
		}

		GunHeat = _primaryState.Slot0.Heat;
		GunOverheated = _primaryState.Slot0.Overheated;

		var primaryBarrelIndex = _primaryTag.Trigger( 0 )?.PrimaryBarrel ?? 0;
		var primaryBarrelState = CombatState.Barrel( ref _primaryState.Slot0, Math.Clamp( primaryBarrelIndex, 0, 1 ) );
		var primaryBarrelTag = _primaryTag.Barrel( primaryBarrelIndex );

		var primaryMagBusy = _primaryState.Slot0.Magazine != MagazineState.Idle;
		var primaryRecoveryTime = primaryBarrelTag?.FireRecoveryTime ?? 0f;
		var primaryRecovering = primaryBarrelState.Phase is BarrelPhase.Recovering or BarrelPhase.SoftRecovering && primaryRecoveryTime >= 0.4f;
		GunReloading = primaryMagBusy || primaryRecovering;
	}

	static void KeepInfiniteReserve( ref CombatState state, WeaponTag tag )
	{
		if ( tag?.Magazine( 0 ) is { RoundsInventoryMaximum: > 0 } mag && state.Slot0.Reserve < mag.RoundsLoadedMaximum )
			state.Slot0.Reserve = Math.Max( mag.RoundsInventoryMaximum, 9999 );
	}

	void OnWeaponFired( int slotIndex, int barrelIndex, int shotCount, float error )
	{
		var path = slotIndex == 0 ? _primaryPath : _secondaryPath;
		var weapon = slotIndex == 0 ? _primaryTag : _secondaryTag;
		var barrel = weapon?.Barrel( barrelIndex );
		if ( weapon is null || barrel is null ) return;

		var look = _gunLook.LengthSquared > 0.25f ? _gunLook.Normal : WorldRotation.Forward;
		var aimPoint = ResolveAimPoint( look );
		var muzzles = ResolveMuzzleTransforms( barrel, slotIndex, barrelIndex );
		var gunnerId = _gunner.IsValid() ? _gunner.GameObject.Id : Guid.Empty;
		var gunnerUnit = _gunner.IsValid() ? Halo2Unit.For( _gunner.GameObject ) : null;
		var tick = (int)HaloTick.Count;
		var effectChannel = Math.Clamp( slotIndex * 2 + barrelIndex, 0, 3 );
		var autoaimWidth = IsGen3 ? Gen3Mount.Find( GameIdent )?.Combat?.Spartan?.AutoaimWidth : null;
		var playEffect = shotCount <= 1 || !barrel.HasFlag( "use 1 firing effect per burst" );
		var tracer = IsTracerShot( barrel.RoundsBetweenTracers, shotCount );

		for ( var i = 0; i < muzzles.Count; i++ )
		{
			var origin = muzzles[i].Position;
			var aim = ConvergeAim( look, origin, aimPoint );
			var targetId = Guid.Empty;

			if ( !string.IsNullOrEmpty( barrel.Projectile ) && weapon.AutoaimAngle > 0f && weapon.AutoaimRange > 0f )
			{
				var target = Halo2.Combat.AutoAim.FindTarget( gunnerUnit, weapon, -1, origin, aim, RewindContext.None, out var deflected, autoaimWidth );
				if ( target is not null )
				{
					aim = deflected;
					if ( barrel.HasFlag( "tracks fired projectile" ) )
						targetId = target.GameObject.Id;
				}
			}

			if ( !IsGen3 && !string.IsNullOrEmpty( barrel.Projectile ) )
				origin = ClearOwnVehicleHull( origin, aim );

			var seed = SetTracerBit( CombatSim.ShotSeed( tick, GunShooter, slotIndex * 2 + barrelIndex ) + i * 7919, tracer );
			var effectIndex = i == 0 && playEffect ? _firingEffects[effectChannel].Next( barrel ) : -1;

			FireShot( slotIndex, barrelIndex, i, shotCount, effectIndex, origin, aim, SimVelocity, seed, error, gunnerId, targetId, tick, true );
			BroadcastShot( slotIndex, barrelIndex, i, shotCount, effectIndex, origin, aim, SimVelocity, seed, error, gunnerId, targetId, tick );
		}
	}

	void OnWeaponOverheated( int slotIndex )
	{
		var weapon = slotIndex == 0 ? _primaryTag : _secondaryTag;
		if ( weapon is null || string.IsNullOrEmpty( weapon.Overheated ) ) return;

		var muzzle = ResolvePrimaryMarkerWorld( weapon.Barrel( 0 ), 0 );
		var gunnerId = _gunner.IsValid() ? _gunner.GameObject.Id : Guid.Empty;
		PlayOverheatEffect( slotIndex, muzzle.Position, muzzle.Rotation.Forward, gunnerId );
		BroadcastOverheat( slotIndex, muzzle.Position, muzzle.Rotation.Forward, gunnerId );
	}

	[Rpc.Broadcast( NetFlags.Unreliable )]
	void BroadcastShot( int slotIndex, int barrelIndex, int muzzleIndex, int shotCount, int effectIndex, Vector3 origin, Vector3 aim, Vector3 inherit, int seed, float error, Guid gunner, Guid target, int tick )
	{
		if ( Rpc.Caller is not { IsHost: true } || Networking.IsHost ) return;
		if ( aim.LengthSquared < 0.01f ) return;
		FireShot( slotIndex, barrelIndex, muzzleIndex, shotCount, effectIndex, origin, aim.Normal, inherit, seed, error, gunner, target, tick, false );
	}

	[Rpc.Broadcast( NetFlags.Unreliable )]
	void BroadcastOverheat( int slotIndex, Vector3 origin, Vector3 forward, Guid gunner )
	{
		if ( Rpc.Caller is not { IsHost: true } || Networking.IsHost ) return;
		PlayOverheatEffect( slotIndex, origin, forward, gunner );
	}

	void FireShot( int slotIndex, int barrelIndex, int muzzleIndex, int shotCount, int effectIndex, Vector3 origin, Vector3 aim, Vector3 inherit, int seed, float error, Guid gunner, Guid target, int tick, bool authority )
	{
		EnsureWeaponData();
		var path = slotIndex == 0 ? _primaryPath : _secondaryPath;
		var weapon = slotIndex == 0 ? _primaryTag : _secondaryTag;
		var barrel = weapon?.Barrel( barrelIndex );
		if ( weapon is null || barrel is null ) return;

		if ( !string.IsNullOrEmpty( barrel.Projectile ) )
		{
			if ( IsGen3 )
			{
				var projectile = Gen3Mount.Find( GameIdent )?.Combat?.Projectile( barrel.Projectile );
				if ( projectile is not null )
				{
					var gunnerObj = gunner != Guid.Empty ? Scene.Directory.FindByGuid( gunner ) : null;
					var tracer = (seed & 1) == 1;
					Gen3Shots.Get( Scene )?.FireFromVehicle( GameIdent, gunnerObj, GameObject, RootVehicleObject, path, barrel, projectile, origin, aim, inherit, seed, Math.Clamp( error, -1f, 1f ), tracer, target );
				}
			}
			else
			{
				var key = ProjectileKey.Shot( GunShooter, tick, slotIndex == 0 ? Hand.Right : Hand.Left, barrelIndex )
					.Nth( muzzleIndex * Math.Max( 1, barrel.ProjectilesPerShot ) );
				var sim = ProjectileSimulation.Get( Scene );
				foreach ( var launch in ShotLaunches.Build( barrel, origin, aim, seed, Math.Clamp( error, -1f, 1f ), 0f, inherit, target, gunner, path, key ) )
					sim?.Spawn( launch, authority, RewindContext.None );
			}
		}

		if ( effectIndex >= 0 && !Application.IsDedicatedServer )
			PlayFiringEffect( path, barrel, slotIndex, barrelIndex, effectIndex, shotCount, origin, aim, gunner );
	}

	void PlayFiringEffect( string weaponPath, BarrelTag barrel, int slotIndex, int barrelIndex, int effectIndex, int shotCount, Vector3 origin, Vector3 forward, Guid gunner )
	{
		var own = gunner != Guid.Empty && PlayerController.FindLocalPlayer()?.Controller?.GameObject.Id == gunner;
		var source = (GameObject.Id, slotIndex, barrelIndex);
		var entry = barrel.FiringEffects is { Count: > 0 } list && effectIndex < list.Count
			? list[effectIndex]
			: FiringEffectEntry.ForShot( barrel.FiringEffects, shotCount );
		var effectTag = entry?.FiringEffect;

		if ( IsGen3 )
		{
			if ( string.IsNullOrEmpty( effectTag ) ) return;
			if ( effectTag.EndsWith( ".lsnd", StringComparison.OrdinalIgnoreCase ) )
			{
				Gen3SoundPlayer.StartLoop( GameIdent, effectTag, origin, firstPerson: own, source: source, follow: GameObject );
				return;
			}
			if ( effectTag.EndsWith( ".snd!", StringComparison.OrdinalIgnoreCase ) )
			{
				Gen3SoundPlayer.Play( GameIdent, effectTag, origin, firstPerson: own, source: source, follow: GameObject );
				return;
			}
			var gunnerPlayer = gunner != Guid.Empty ? Scene.Directory.FindByGuid( gunner )?.Components.Get<PlayerController>() : null;
			CarryOnGun( Gen3Weapon.Play( GameIdent, effectTag, origin, forward, firstPerson: false, localSound: own, source: source, owner: gunnerPlayer ), barrel, barrelIndex, origin );
			return;
		}

		// Halo 2 firing effect: direct sound tag, weapon role prefab, raw effect prefab, or sound-only fallback.
		if ( !string.IsNullOrEmpty( effectTag ) && (effectTag.EndsWith( ".snd!", StringComparison.OrdinalIgnoreCase ) || effectTag.EndsWith( ".lsnd", StringComparison.OrdinalIgnoreCase )) )
		{
			var handle = HaloSounds.Play( effectTag, origin, source: source, own: own );
			if ( handle is not null && !handle.ListenLocal )
			{
				handle.Parent = GameObject;
				handle.FollowParent = true;
			}
			return;
		}

		var role = HaloEffects.Role( weaponPath, effectIndex == 0 ? $"barrel{barrelIndex}_fire" : $"barrel{barrelIndex}_fire_{effectIndex}" );
		GameObject spawned = null;
		if ( !string.IsNullOrEmpty( role ) )
			spawned = HaloEffects.SpawnEffect( role, origin, forward, parent: GameObject, source: source, own: own );
		if ( spawned is null && !string.IsNullOrEmpty( effectTag ) )
			spawned = HaloEffects.SpawnEffect( effectTag, origin, forward, parent: GameObject, source: source, own: own );
		if ( spawned is null && !string.IsNullOrEmpty( effectTag ) )
			HaloEffects.PlaySounds( effectTag, origin, source: source, own: own );
		CarryOnGun( spawned, barrel, barrelIndex, origin );
	}

	void PlayOverheatEffect( int slotIndex, Vector3 origin, Vector3 forward, Guid gunner )
	{
		if ( Application.IsDedicatedServer ) return;
		EnsureWeaponData();
		var path = slotIndex == 0 ? _primaryPath : _secondaryPath;
		var weapon = slotIndex == 0 ? _primaryTag : _secondaryTag;
		if ( weapon is null || string.IsNullOrEmpty( weapon.Overheated ) ) return;

		var own = gunner != Guid.Empty && PlayerController.FindLocalPlayer()?.Controller?.GameObject.Id == gunner;
		var source = (GameObject.Id, "overheat", slotIndex);

		if ( IsGen3 )
		{
			var gunnerPlayer = gunner != Guid.Empty ? Scene.Directory.FindByGuid( gunner )?.Components.Get<PlayerController>() : null;
			CarryOnGun( Gen3Weapon.Play( GameIdent, weapon.Overheated, origin, forward, firstPerson: false, localSound: own, source: source, owner: gunnerPlayer ), weapon.Barrel( 0 ), 0, origin );
			return;
		}

		var role = HaloEffects.Role( path, "overheated" );
		var spawned = !string.IsNullOrEmpty( role ) ? HaloEffects.SpawnEffect( role, origin, forward, parent: GameObject, source: source, own: own ) : null;
		spawned ??= HaloEffects.SpawnEffect( weapon.Overheated, origin, forward, parent: GameObject, source: source, own: own );
		if ( spawned is null )
			HaloEffects.PlaySounds( weapon.Overheated, origin, source: source, own: own );
		CarryOnGun( spawned, weapon.Barrel( 0 ), 0, origin );
	}

	// Halo plays a gun's effect with each location on the gun marker it names (flash down the barrel, casings out the ejection port), riding the firing muzzle's bone as the gun aims.
	void CarryOnGun( GameObject effect, BarrelTag barrel, int barrelIndex, Vector3 muzzle )
	{
		if ( !effect.IsValid() ) return;
		var fired = CandidateMarkerNames( barrel, barrelIndex ).Select( name => NearestMarker( name, muzzle ) ).FirstOrDefault( m => m is not null );
		effect.SetParent( fired is { } m && BoneObject( m.Node ) is { } bone ? bone : GameObject, true );
		effect.Transform.ClearInterpolation();
		foreach ( var location in effect.Children )
		{
			if ( !location.Tags.Has( "halo_effect_location" ) || NearestMarker( location.Name, muzzle ) is not { } at ) continue;
			location.WorldPosition = at.World.Position;
			location.WorldRotation = at.World.Rotation;
			location.Transform.ClearInterpolation();
		}
	}

	// The instance of a marker nearest a point, as a gun firing from several muzzles plays its effect at the one that fired.
	(Transform World, int Node)? NearestMarker( string name, Vector3 near )
	{
		var def = Definition;
		var count = def?.CountMarkers( name ) ?? 0;
		(Transform World, int Node)? nearest = null;
		var best = float.MaxValue;
		for ( var i = 0; i < count; i++ )
		{
			var world = MarkerWorld( name, i );
			var distance = world.Position.DistanceSquared( near );
			if ( distance >= best ) continue;
			best = distance;
			nearest = (world, def.FindMarker( name, i )?.NodeIndex ?? -1);
		}
		return nearest;
	}

	GameObject BoneObject( int node ) =>
		node >= 0 && _renderer.IsValid() && _renderer.Model is { } model && node < model.Bones.AllBones.Count
		&& _renderer.GetBoneObject( node ) is { IsValid: true } bone ? bone : null;

	Vector3 ResolveAimPoint( Vector3 look )
	{
		if ( _gunner.IsValid() )
		{
			var seat = SeatOf( _gunner ) ?? ParentVehicle?.SeatOf( _gunner );
			if ( seat.IsValid() )
				return seat.Vehicle.AimPoint( seat, look );
		}

		var start = Center;
		var hit = Scene.Trace.Ray( start, start + look * HaloShared.WorldUnits.ToInches( 1000f ) )
			.IgnoreGameObjectHierarchy( RootVehicleObject )
			.WithoutTags( "trigger", "projectile", "debris", "ragdoll", "viewmodel" )
			.Run();
		return hit.Hit ? hit.HitPosition : hit.EndPosition;
	}

	static Vector3 ConvergeAim( Vector3 look, Vector3 origin, Vector3 aimPoint )
	{
		if ( aimPoint.Distance( origin ) <= HaloShared.WorldUnits.ToInches( 1f ) ) return look;
		var toPoint = (aimPoint - origin).Normal;
		// Fall back to look if converging would bend more than 60 degrees off view.
		return Vector3.Dot( toPoint, look ) > 0.5f ? toPoint : look;
	}

	Vector3 ClearOwnVehicleHull( Vector3 origin, Vector3 aim )
	{
		var root = RootVehicleObject;
		var tr = Scene.Trace.Ray( origin, origin + aim * 16f )
			.WithoutTags( "player", "npc", "trigger", "projectile", "debris" )
			.Run();
		if ( tr.Hit && IsDescendantOf( tr.GameObject, root ) )
			return tr.HitPosition + aim * 2f;
		return origin;
	}

	static bool IsDescendantOf( GameObject child, GameObject ancestor )
	{
		for ( var cur = child; cur.IsValid(); cur = cur.Parent )
			if ( cur == ancestor ) return true;
		return false;
	}

	List<Transform> ResolveMuzzleTransforms( BarrelTag barrel, int slotIndex, int barrelIndex )
	{
		var results = new List<Transform>( 4 );
		var def = Definition;
		if ( def is null )
		{
			results.Add( WorldTransform );
			return results;
		}

		var candidates = CandidateMarkerNames( barrel, barrelIndex );
		string matchedName = null;
		var matchedCount = 0;

		foreach ( var name in candidates )
		{
			var count = def.CountMarkers( name );
			if ( count > 0 )
			{
				matchedName = name;
				matchedCount = count;
				break;
			}
		}

		if ( matchedName is not null )
		{
			if ( matchedCount > 1 && barrel.HasFlag( "stagger fire across multiple markers" ) )
			{
				var ch = Math.Clamp( slotIndex * 2 + barrelIndex, 0, 3 );
				var idx = _staggerCounters[ch]++ % matchedCount;
				results.Add( MarkerWorld( matchedName, idx ) );
				return results;
			}
			if ( matchedCount > 1 && barrel.HasFlag( "projectiles use weapon origin" ) )
			{
				for ( var i = 0; i < matchedCount; i++ )
					results.Add( MarkerWorld( matchedName, i ) );
				return results;
			}
			results.Add( MarkerWorld( matchedName, 0 ) );
			return results;
		}

		// Try numbered marker names (e.g. primary_trigger_0, primary_trigger_1) or attachment objects.
		foreach ( var baseName in candidates )
		{
			var numbered = new List<Transform>();
			for ( var i = 0; i < 8; i++ )
			{
				var n = $"{baseName}_{i}";
				if ( def.CountMarkers( n ) > 0 ) numbered.Add( MarkerWorld( n, 0 ) );
				else if ( i > 0 ) break;
			}
			if ( numbered.Count > 0 )
			{
				if ( numbered.Count > 1 && barrel.HasFlag( "stagger fire across multiple markers" ) )
				{
					var ch = Math.Clamp( slotIndex * 2 + barrelIndex, 0, 3 );
					results.Add( numbered[_staggerCounters[ch]++ % numbered.Count] );
					return results;
				}
				if ( numbered.Count > 1 && barrel.HasFlag( "projectiles use weapon origin" ) )
					return numbered;
				results.Add( numbered[0] );
				return results;
			}

			if ( Renderer.IsValid() && Renderer.GetAttachmentObject( baseName ) is { IsValid: true } att )
			{
				results.Add( att.WorldTransform );
				return results;
			}
		}

		results.Add( WorldTransform );
		return results;
	}

	Transform ResolvePrimaryMarkerWorld( BarrelTag barrel, int barrelIndex )
	{
		var def = Definition;
		if ( def is null ) return WorldTransform;
		foreach ( var name in CandidateMarkerNames( barrel, barrelIndex ) )
			if ( def.CountMarkers( name ) > 0 ) return MarkerWorld( name, 0 );
		return WorldTransform;
	}

	static IEnumerable<string> CandidateMarkerNames( BarrelTag barrel, int barrelIndex )
	{
		if ( !string.IsNullOrEmpty( barrel?.OptionalBarrelMarkerName ) )
		{
			var opt = barrel.OptionalBarrelMarkerName;
			yield return opt;
			if ( opt.Contains( ' ' ) ) yield return opt.Replace( ' ', '_' );
			else if ( opt.Contains( '_' ) ) yield return opt.Replace( '_', ' ' );
		}
		if ( barrelIndex == 1 )
		{
			yield return "secondary_trigger";
			yield return "secondary trigger";
		}
		yield return "primary_trigger";
		yield return "primary trigger";
	}

	static bool IsTracerShot( int between, int shotCount ) =>
		shotCount <= 1 || (shotCount - 1) % (Math.Max( 0, between ) + 1) == 0;

	static int SetTracerBit( int seed, bool tracer ) => (seed & ~1) | (tracer ? 1 : 0);

	// Halo's own HUD draws a rider's crosshairs (see HavokRiderHud); make sure the game's HUD is in the scene.
	partial void DrawWeaponHud()
	{
		if ( Application.IsDedicatedServer || SeatOf( PlayerController.FindLocalPlayer() ) is null ) return;
		if ( IsGen3 ) global::Gen3.UI.Gen3WeaponHud.Ensure( Scene );
		else global::Halo2.UI.Halo2WeaponHud.Ensure( Scene );
	}

	// The primary weapon as a HUD reads it, with the heat every peer syncs.
	public WeaponTag GunTag
	{
		get
		{
			EnsureWeaponData();
			return _primaryTag;
		}
	}

	public string GunPath => _primaryPath;
	public WeaponSlotState GunSlot => _primaryState.Slot0 with { Heat = GunHeat, Overheated = GunOverheated };

	partial void CleanupWeapon()
	{
		_gunner = null;
		_primaryButtons = 0;
		_secondaryButtons = 0;
		_primaryState = CombatState.Empty;
		_secondaryState = CombatState.Empty;
	}

	// Routes Halo 2 / Halo 3 CombatSim weapon tags, splitting 2-trigger vehicle weapons cleanly.
	sealed class VehicleCombatData( ICombatData inner, bool allowHalo2TagFallback ) : ICombatData
	{
		readonly Dictionary<string, WeaponTag> _overrides = new( StringComparer.OrdinalIgnoreCase );

		public bool Halo2CancelsAndBuffering => inner.Halo2CancelsAndBuffering;
		public int GrenadeTypes => inner.GrenadeTypes;
		public PlayerInformationTag Player => inner.Player;

		public void RegisterOverride( string key, WeaponTag tag )
		{
			if ( !string.IsNullOrEmpty( key ) && tag is not null )
				_overrides[key] = tag;
		}

		public WeaponTag Weapon( string path )
		{
			if ( string.IsNullOrEmpty( path ) ) return null;
			if ( _overrides.TryGetValue( path, out var ov ) ) return ov;
			var tag = inner.Weapon( path );
			if ( tag is not null || !allowHalo2TagFallback ) return tag;
			tag = HaloDataStore.Tag<WeaponTag>( path );
			if ( tag is not null ) _overrides[path] = tag;
			return tag;
		}

		public AnimationTiming? FirstPerson( string weapon, string label, bool dual )
		{
			if ( string.IsNullOrEmpty( label ) || !label.StartsWith( "reload_", StringComparison.OrdinalIgnoreCase ) )
				return null;
			var mag = Weapon( weapon )?.Magazine( 0 );
			var frames = mag?.ReloadTime > 0f ? HaloShared.WorldUnits.SecondsToTicks( mag.ReloadTime ) : 60;
			return new AnimationTiming( frames, frames, 0, 0 );
		}

		public AnimationTiming? ThirdPerson( WeaponTag weapon, string label ) => null;
		public AnimationTiming? WeaponModel( WeaponTag weapon, string label, bool dual ) => null;
	}

	sealed class VehicleWeaponEvents( HavokVehicle vehicle, int slotIndex ) : ICombatEvents
	{
		public void Fired( Hand hand, int slot, int barrel, int shotCount, float error, float dual, float recoil ) =>
			vehicle.OnWeaponFired( slotIndex, barrel, shotCount, error );
		public void DryFired( Hand hand, int slot, int barrel ) { }
		public void Overheated( Hand hand, int slot, bool superRecoil ) => vehicle.OnWeaponOverheated( slotIndex );
		public void ReloadStarted( Hand hand, int slot, MagazineState state, bool empty ) { }
		public void ReloadEnded( Hand hand, bool full ) { }
		public void Chambered( Hand hand, int slot ) { }
		public void Readied( Hand hand, string weapon ) { }
		public void PutAway( Hand hand, string weapon ) { }
		public void LeftDropped( int slot, WeaponSlotState weapon ) { }
		public void MeleeStarted( MeleeAnimation animation, int strike ) { }
		public void MeleeStruck( MeleeAnimation animation ) { }
		public void ThrowStarted( int type ) { }
		public void GrenadeToHand( int type ) { }
		public void GrenadeReleased( int type ) { }
		public void ThrowEnded() { }
		public void Swap() { }
		public void DualPickup() { }
	}
}

// Vehicle firing extension on Gen3Shots so vehicle projectiles launch from muzzle markers and ignore their own vehicle hull.
public sealed partial class Gen3Shots
{
	internal void FireFromVehicle( string game, GameObject attacker, GameObject vehicle, GameObject ignoreRoot, string weaponPath,
		BarrelTag barrel, WeaponProjectile projectile, Vector3 origin, Vector3 aim, Vector3 inheritVelocity,
		int seed, float error, bool tracer, Guid target = default, float damageScale = 1f )
	{
		var source = new Source( attacker.IsValid() ? attacker : vehicle, vehicle, weaponPath, game );
		if ( DataOf( source ) is null || barrel is null || projectile is null ) return;

		var cone = projectile.ConicalSpread.FirstOrDefault();
		var count = cone?.Count ?? Math.Max( 1, barrel.ProjectilesPerShot );
		var identicalError = barrel.HasFlag( "projectiles have identical error" );
		var sharedDir = aim;

		if ( identicalError && cone is null && error >= 0f && barrel.ErrorAngle is { Length: >= 2 } )
		{
			var sharedRand = new HaloRandom( seed );
			var (low, high) = barrel.ErrorAngleBounds( 0f );
			sharedDir = sharedRand.InCone( aim, barrel.MinimumError, low + error * (high - low) );
		}

		for ( var i = 0; i < count; i++ )
		{
			var random = new HaloRandom( seed + i * 7919 );
			var direction = identicalError ? sharedDir : aim;
			if ( cone is not null )
			{
				var (radius, azimuth) = cone.Sample( i, random.Float(), random.Float() );
				var (sin, cos) = MathF.SinCos( azimuth );
				var angle = radius.DegreeToRadian();
				direction = Rotation.LookAt( aim ) * new Vector3( MathF.Cos( angle ), cos * MathF.Sin( angle ), sin * MathF.Sin( angle ) );
			}
			else if ( !identicalError && error >= 0f && barrel.ErrorAngle is { Length: >= 2 } )
			{
				var (low, high) = barrel.ErrorAngleBounds( 0f );
				direction = random.InCone( aim, barrel.MinimumError, low + error * (high - low) );
			}

			var speed = HaloShared.WorldUnits.ToInches( projectile.InitialVelocity ) + MathF.Max( 0f, Vector3.Dot( inheritVelocity, direction ) );
			LaunchVehicleShot( source, ignoreRoot, projectile, origin, direction * speed, (int)random.NextUInt(), tracer, target, damageScale );
		}
	}

	void LaunchVehicleShot( Source source, GameObject ignoreRoot, WeaponProjectile p, Vector3 position, Vector3 velocity,
		int seed, bool tracer, Guid target, float scale )
	{
		if ( DataOf( source ) is not { } data ) return;
		var random = new HaloRandom( seed );
		var shot = new Shot
		{
			Source = source,
			Ignore = ignoreRoot,
			Projectile = p,
			Position = position,
			PrevPosition = position,
			Velocity = velocity,
			DamageScale = scale,
			Target = target,
			Generation = 0,
			Limit = p.MaximumRange > 0 ? HaloShared.WorldUnits.ToInches( p.MaximumRange ) : float.PositiveInfinity,
			TurnRate = random.Float( p.GuidedAngularVelocityLower, p.GuidedAngularVelocityUpper ),
			Fuse = p.Fuse( random.Float(), false ),
			Random = random
		};

		if ( Networking.IsHost && p.Timer is [> 0, ..] )
			foreach ( var attachment in p.Attachments )
				if ( attachment.Type?.EndsWith( ".effe" ) == true )
					foreach ( var (part, _) in data.ShotParts( attachment.Type ) )
						if ( part.Type.Class.ToString() == "jpt!" ) shot.Burn = part.Type.ToString().Replace( '\\', '/' );

		if ( !Application.IsDedicatedServer )
		{
			shot.Attachment = p.TrailAttachment( false );
			if ( shot.Attachment?.Type is { } trail )
			{
				var token = Gen3ParticleLibrary.Token( source.Game, HaloPaths.WithoutExtension( trail ).Replace( '/', '\\' ) );
				var events = Gen3ParticleLibrary.Of( token )?.Get( token )?.Tag?.Events;
				shot.Tracer = events is { Count: > 0 } && events.All( e => e.ParticleSystems.Count == 0
					&& e.Parts.Count > 0 && e.Parts.All( part => part.Type?.Class.ToString() == "cntl" ) );
				if ( (tracer || !shot.Tracer) && events?.Any( e => e.ParticleSystems.Count > 0 || e.Parts.Count > 0 ) != false )
					shot.Trail = Gen3Weapon.Play( source.Game, trail, position, velocity.Normal, looping: true );
				if ( shot.Trail.IsValid() )
				{
					shot.Controls = EffectControls.Find( shot.Trail, Gen3ParticleEffects.ControlsName );
					if ( shot.Tracer ) Gen3ParticleWorld.SeedTracer( shot.Trail, position );
				}
			}
			if ( MountResources.LoadModel( source.Game, p.Model ) is { } model )
			{
				shot.Model = Scene.CreateLocalObject( "projectile" );
				shot.Model.Tags.Add( "projectile" );
				shot.Renderer = shot.Model.AddComponent<ModelRenderer>();
				shot.Renderer.Model = model;
			}
			shot.SoundAttachment = p.SoundAttachment( false );
			shot.DrawEffects = shot.Trail.IsValid() || shot.Model.IsValid() || p.Attachments.Length > 1 || (shot.Attachment is null && p.Attachments.Length > 0);
		}

		if ( p.Instant && !Advance( shot ) ) { shot.Destroy( finish: true ); return; }
		shot.Draw( 1f );
		_flying.Add( shot );
	}
}
