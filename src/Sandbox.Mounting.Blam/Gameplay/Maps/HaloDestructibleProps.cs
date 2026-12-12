using System;
using Blam;
using HaloShared;
using Sandbox.Mounting.Blam;
using Sandbox.Mounting.Blam.Halo2;
using Sandbox.Mounting.Blam.Halo3;
using WorldUnits = HaloShared.WorldUnits;

namespace HaloWeapons;

// Makes Halo 2 and Halo 3 non-explosive destructible props & cover (Zanzibar/Last Resort bridge latches
// & glass panels, High Ground/Standoff/Ghost Town/Turf/Burial Mounds barricades, shutters, pallets, crates,
// glass shields, traffic barriers) destructible both when placed in maps and when spawned as Sandbox props.
// Explicitly skips models handled as explosive barrels by ExplosiveBarrelCatalog / HaloExplosiveBarrels.
public sealed class HaloDestructibleProps : GameObjectSystem<HaloDestructibleProps> {
	const float ScanIntervalSeconds = 0.1f;

	readonly Dictionary<GameObject, HaloDestructibleProp> _props = new();
	TimeUntil _nextScan;

	public HaloDestructibleProps( Scene scene ) : base( scene ) {
		Listen( Stage.StartUpdate, 0, Update, "Halo.DestructibleProps" );
	}

	void Update() {
		if ( !Game.IsPlaying || Scene.IsEditor ) return;
		if ( DestructiblePropCatalog.Count == 0 ) return;
		if ( _nextScan > 0 ) return;
		_nextScan = ScanIntervalSeconds;

		Prune();
		Scan();
	}

	void Prune() {
		if ( _props.Count == 0 ) return;
		List<GameObject> gone = null;
		foreach ( var (go, prop) in _props ) {
			if ( !go.IsValid() || !prop.IsValid() ) (gone ??= new()).Add( go );
		}
		if ( gone is null ) return;
		foreach ( var go in gone ) _props.Remove( go );
	}

	void Scan() {
		foreach ( var renderer in Scene.GetAllComponents<ModelRenderer>() ) {
			if ( !renderer.IsValid() || !renderer.Active ) continue;
			TryAttach( renderer.GameObject, renderer.Model );
		}

		foreach ( var prop in Scene.GetAllComponents<Prop>() ) {
			if ( !prop.IsValid() || !prop.Active ) continue;
			TryAttach( prop.GameObject, prop.Model );
		}
	}

	HaloDestructibleProp TryAttach( GameObject go, Model model ) {
		if ( !go.IsValid() ) return null;
		if ( _props.TryGetValue( go, out var existing ) && existing.IsValid() ) return existing;
		if ( go.Tags.Has( "debris", false ) || go.Tags.Has( "sky", false ) || go.Tags.Has( "halo3_sky_object", false ) ) return null;
		if ( go.Components.Get<HaloExplosiveBarrel>() is { IsValid: true } ) return null;
		if ( model is null || string.IsNullOrEmpty( model.Name ) ) return null;

		// Never double-handle models owned by ExplosiveBarrelCatalog.
		if ( ExplosiveBarrelCatalog.FindByModel( model.Name ) is not null ) return null;

		var def = DestructiblePropCatalog.FindByModel( model.Name );
		if ( def is null ) return null;

		var destructible = go.Components.Get<HaloDestructibleProp>() ?? go.AddComponent<HaloDestructibleProp>();
		destructible.Initialize( def );
		_props[go] = destructible;
		return destructible;
	}

	// Returns the destructible prop component on go or an ancestor, attaching it immediately if not scanned yet.
	public static HaloDestructibleProp FindOrAttach( GameObject go ) {
		if ( !go.IsValid() || DestructiblePropCatalog.Count == 0 ) return null;
		if ( go.GetComponentInParent<HaloDestructibleProp>() is { IsValid: true } existing ) return existing;

		var system = go.Scene?.GetSystem<HaloDestructibleProps>();
		if ( system is null ) return null;

		if ( go.GetComponentInParent<Prop>() is { IsValid: true } prop && system.TryAttach( prop.GameObject, prop.Model ) is { } fromProp )
			return fromProp;
		if ( go.GetComponentInParent<ModelRenderer>() is { IsValid: true } renderer && system.TryAttach( renderer.GameObject, renderer.Model ) is { } fromModel )
			return fromModel;

		return null;
	}

	// Finds a non-networked map-placed destructible prop matching its initial position and model across host and clients.
	internal HaloDestructibleProp FindSceneProp( Vector3 initialPosition, string gameIdent, string modelPath ) {
		Scan();
		HaloDestructibleProp best = null;
		var bestDistSq = 16f * 16f;
		foreach ( var prop in _props.Values ) {
			if ( !prop.IsValid() || prop.Definition is not { } def ) continue;
			if ( !string.Equals( def.GameIdent, gameIdent, StringComparison.OrdinalIgnoreCase )
				|| !string.Equals( def.ModelPath, modelPath, StringComparison.OrdinalIgnoreCase ) )
				continue;

			var distSq = prop.InitialPosition.DistanceSquared( initialPosition );
			if ( distSq < bestDistSq ) {
				bestDistSq = distSq;
				best = prop;
			}
		}
		return best;
	}
}

// Runtime damage, region body-group transitions, shatter/break effects, debris and networked destruction for a Halo 2 / Halo 3 prop.
public sealed class HaloDestructibleProp : Component, Component.IDamageable, Component.ICollisionListener {
	// Sandbox DamageInfo.Damage uses 100 health = 150 Halo damage points (SandboxUnit.HealthPerDamagePoint / Halo2Unit).
	const float HaloDamagePerSandboxPoint = 150f / 100f;

	// High sentinel health on a Sandbox Prop so Prop.OnDamage always invokes OnPropTakeDamage without running Source 2's generic break.
	const float PropSentinelHealth = 1_000_000f;

	// Minimum impact speed (in/s) before slamming a simulated prop into geometry deals collision damage, and grace period after spawn.
	const float MinImpactSpeed = 400f;
	const float ImpactDamagePerSpeed = 0.08f;
	const float SpawnImpactGraceSeconds = 0.6f;

	static readonly string[] DestroyedChoiceNames = ["destroyed", "broken", "damaged_destroyed", "none", ""];
	static readonly string[] MinorChoiceNames = ["minor_damage", "minor", "damaged", "damage"];
	static readonly string[] MediumChoiceNames = ["medium_damage", "medium", "damaged", "damage"];
	static readonly string[] MajorChoiceNames = ["major_damage", "major", "damaged", "damage"];

	readonly List<DestructibleAction> _actions = new();
	readonly List<GameObject> _attachedEffects = new();
	readonly Dictionary<string, GameObject> _regionLoopEffects = new( StringComparer.OrdinalIgnoreCase );

	DestructiblePropState _state;
	Prop _prop;
	bool _propHooked;
	float _tickAccumulator;
	float _spawnTime;
	bool _destroyed;

	public DestructiblePropDefinition Definition { get; private set; }
	public Vector3 InitialPosition { get; private set; }
	public Guid LastAttackerId { get; private set; }
	public string LastWeaponName { get; private set; }

	internal void Initialize( DestructiblePropDefinition definition ) {
		if ( Definition is not null ) return;
		Definition = definition;
		InitialPosition = WorldPosition;
		_spawnTime = Time.Now;
		_state = new DestructiblePropState( definition, () => Game.Random.Float() );
		HookProp();
	}

	void HookProp() {
		if ( _propHooked ) return;
		_prop = Components.Get<Prop>();
		if ( !_prop.IsValid() ) return;

		_propHooked = true;
		_prop.OnPropTakeDamage += OnPropTakeDamage;
		if ( !_prop.IsProxy ) _prop.Health = PropSentinelHealth;
	}

	protected override void OnDestroy() {
		if ( _propHooked && _prop.IsValid() ) {
			_prop.OnPropTakeDamage -= OnPropTakeDamage;
			_propHooked = false;
		}
		ClearAttachedEffects();
	}

	void OnPropTakeDamage( DamageInfo damage ) {
		if ( _prop.IsValid() && !_prop.IsProxy ) _prop.Health = PropSentinelHealth;
		ReceiveSandboxDamage( damage );
	}

	public void OnDamage( in DamageInfo damage ) {
		ReceiveSandboxDamage( damage );
	}

	// Impact damage when a simulated destructible prop is thrown or blasted hard into geometry.
	public void OnCollisionStart( Collision collision ) {
		if ( !Networking.IsHost || _destroyed || Definition is null ) return;
		if ( Time.Now - _spawnTime < SpawnImpactGraceSeconds ) return;
		if ( collision.Other.GameObject is { IsValid: true } other && other.Tags.Has( "debris", false ) ) return;

		var speed = collision.Contact.Speed.Length;
		if ( speed < MinImpactSpeed ) return;

		var points = (speed - MinImpactSpeed) * ImpactDamagePerSpeed;
		if ( points <= 0 ) return;

		ApplyHaloDamage( points, areaOfEffect: false, specialDeath: false, LastAttackerId, "impact", collision.Contact.Point, -collision.Contact.Normal );
	}

	void ReceiveSandboxDamage( in DamageInfo damage ) {
		if ( _destroyed || Definition is null || !(damage.Damage > 0) ) return;

		var haloPoints = damage.Damage * HaloDamagePerSandboxPoint;
		var isExplosion = damage.Tags.Contains( "explosion" );
		var attackerId = damage.Attacker.IsValid() ? damage.Attacker.Id : Guid.Empty;
		var weaponName = damage.Weapon.IsValid() ? damage.Weapon.Name : null;
		var dir = damage.Position != damage.Origin ? (damage.Position - damage.Origin).Normal : Vector3.Up;

		if ( Networking.IsHost ) {
			ApplyHaloDamage( haloPoints, areaOfEffect: isExplosion, specialDeath: isExplosion, attackerId, weaponName, damage.Position, dir );
			return;
		}

		if ( GameObject.Network.Active ) {
			HaloDestructiblePropsNet.ReportNetworkedDamage( GameObject, haloPoints, isExplosion, isExplosion, attackerId, weaponName, damage.Position, dir );
		}
		else {
			HaloDestructiblePropsNet.ReportSceneDamage( InitialPosition, Definition.GameIdent, Definition.ModelPath, haloPoints, isExplosion, isExplosion, attackerId, weaponName, damage.Position, dir );
		}
	}

	// Host only. Applies Halo damage points directly (used by Halo CE weapons, Halo 2 weapons, Sandbox damage and physics impacts).
	public void ApplyHaloDamage( float haloPoints, bool areaOfEffect, bool specialDeath, Guid attackerId, string weaponName, Vector3 position, Vector3 direction, string globalMaterial = null ) {
		if ( !Networking.IsHost || _destroyed || _state is null || !(haloPoints > 0) ) return;

		if ( attackerId != Guid.Empty ) {
			LastAttackerId = attackerId;
			LastWeaponName = weaponName;
		}

		_actions.Clear();
		_state.ApplyDamage( haloPoints, areaOfEffect, specialDeath, _actions, globalMaterial );
		ProcessActions();
	}

	protected override void OnFixedUpdate() {
		if ( !Networking.IsHost || _destroyed || _state is null ) return;

		_tickAccumulator += Time.Delta;
		const float step = 1f / DestructiblePropState.TicksPerSecond;
		while ( _tickAccumulator >= step && !_destroyed ) {
			_tickAccumulator -= step;
			_actions.Clear();
			_state.Tick( _actions );
			ProcessActions();
		}
	}

	void ProcessActions() {
		for ( var i = 0; i < _actions.Count; i++ ) {
			var action = _actions[i];
			switch ( action.Kind ) {
				case DestructibleActionKind.DelayEffect:
					StartAttachedEffect( action.GenericEffect, action.EffectMarker, looping: false );
					break;

				case DestructibleActionKind.RegionState:
					BroadcastRegionState( action );
					break;

				case DestructibleActionKind.Transition:
					PlayTransition( action );
					break;
			}
		}

		if ( _state.Destroyed && !_destroyed ) {
			DestroyProp();
		}
	}

	void StartAttachedEffect( string effectPath, string marker, bool looping ) {
		if ( string.IsNullOrEmpty( effectPath ) ) return;

		if ( GameObject.Network.Active ) {
			HaloDestructiblePropsNet.BroadcastNetworkedAttachedEffect( GameObject, Definition.GameIdent, Definition.ModelPath, effectPath, marker ?? "", looping );
		}
		else {
			HaloDestructiblePropsNet.BroadcastSceneAttachedEffect( InitialPosition, Definition.GameIdent, Definition.ModelPath, effectPath, marker ?? "", looping );
		}
	}

	void BroadcastRegionState( in DestructibleAction action ) {
		if ( GameObject.Network.Active ) {
			HaloDestructiblePropsNet.BroadcastNetworkedRegionState(
				GameObject,
				Definition.GameIdent,
				Definition.ModelPath,
				action.Region ?? "",
				action.NewState,
				action.PermutationName ?? "",
				action.GenericEffect ?? "",
				action.EffectMarker ?? "" );
		}
		else {
			HaloDestructiblePropsNet.BroadcastSceneRegionState(
				InitialPosition,
				Definition.GameIdent,
				Definition.ModelPath,
				action.Region ?? "",
				action.NewState,
				action.PermutationName ?? "",
				action.GenericEffect ?? "",
				action.EffectMarker ?? "" );
		}
	}

	void PlayTransition( in DestructibleAction action ) {
		var effectFrame = MarkerTransform( action.EffectMarker, useCenterFallback: true );
		var velocity = Components.Get<Rigidbody>() is { IsValid: true } rb ? rb.Velocity : Vector3.Zero;

		BarrelDamageEffect jpt = null;
		if ( !string.IsNullOrEmpty( action.DamageEffect ) )
			Definition.DamageEffects.TryGetValue( action.DamageEffect, out jpt );

		if ( !string.IsNullOrEmpty( action.GenericEffect ) || !string.IsNullOrEmpty( action.SpecificEffect ) || !string.IsNullOrEmpty( jpt?.Sound ) ) {
			HaloDestructiblePropsNet.BroadcastTransition(
				Definition.GameIdent,
				Definition.ModelPath,
				action.GenericEffect ?? "",
				action.SpecificEffect ?? "",
				action.SkipGenericSounds,
				jpt?.Sound ?? "",
				effectFrame.Position,
				effectFrame.Rotation,
				velocity );
		}

		if ( jpt is not null && (jpt.CameraShakingDuration > 0 || jpt.TemporaryCameraImpulseDuration > 0) ) {
			var damageFrame = string.Equals( action.DamageMarker, action.EffectMarker, StringComparison.OrdinalIgnoreCase )
				? effectFrame
				: MarkerTransform( action.DamageMarker, useCenterFallback: true );
			HaloDestructiblePropsNet.BroadcastShake( Definition.GameIdent, Definition.ModelPath, action.DamageEffect, damageFrame.Position );
		}
	}

	void DestroyProp() {
		_destroyed = true;

		// Disable colliders right away so subsequent shots/traces pass straight through on the same tick.
		foreach ( var collider in Components.GetAll<Collider>( FindMode.EverythingInSelfAndDescendants ) )
			collider.Enabled = false;

		if ( GameObject.Network.Active ) {
			HaloDestructiblePropsNet.BroadcastDestroyNetworked( GameObject );
		}
		else {
			HaloDestructiblePropsNet.BroadcastDestroyScene( InitialPosition, Definition.GameIdent, Definition.ModelPath );
		}
	}

	internal Transform MarkerTransform( string marker, bool useCenterFallback = false ) {
		var renderer = Components.Get<ModelRenderer>();
		if ( renderer.IsValid() && !string.IsNullOrEmpty( marker ) ) {
			Transform? found = renderer is SkinnedModelRenderer skinned
				? skinned.GetAttachment( marker ) ?? skinned.GetAttachment( marker + "_marker" )
				: (renderer.Model?.Attachments?.GetTransform( marker ) ?? renderer.Model?.Attachments?.GetTransform( marker + "_marker" )) is { } local
					? renderer.WorldTransform.ToWorld( local )
					: null;
			if ( found is { } f ) return f;
		}

		if ( useCenterFallback && renderer.IsValid() )
			return new Transform( renderer.Bounds.Center, Rotation.LookAt( Vector3.Up, Vector3.Forward ) );

		return new Transform( WorldPosition, WorldRotation );
	}

	internal void ApplyLocalRegionState( string gameIdent, string modelPath, string region, int newState, string permutationName, string loopingEffect, string marker ) {
		if ( !GameObject.IsValid() || string.IsNullOrEmpty( region ) ) return;

		var renderer = Components.Get<ModelRenderer>();
		if ( renderer.IsValid() && renderer.Model is { } model ) {
			ApplyRegionBodyGroup( renderer, model, region, newState, permutationName );
		}

		if ( !string.IsNullOrEmpty( loopingEffect ) ) {
			if ( _regionLoopEffects.TryGetValue( region, out var previous ) && previous.IsValid() ) {
				_attachedEffects.Remove( previous );
				previous.Destroy();
			}

			var spawned = SpawnLocalAttachedEffect( gameIdent, modelPath, loopingEffect, marker, looping: true );
			if ( spawned is not null )
				_regionLoopEffects[region] = spawned;
		}
	}

	static void ApplyRegionBodyGroup( ModelRenderer renderer, Model model, string region, int newState, string permutationName ) {
		var bit = 0;
		foreach ( var part in model.Parts.All ) {
			var choices = part.Choices;
			var count = choices.Count;

			bool TryFindChoice( string name, out int index ) {
				for ( var i = 0; i < count; i++ ) {
					if ( string.Equals( choices[i].Name ?? "", name, StringComparison.OrdinalIgnoreCase ) ) {
						index = i;
						return true;
					}
				}
				index = -1;
				return false;
			}

			if ( string.Equals( part.Name, region, StringComparison.OrdinalIgnoreCase ) ) {
				// 1. Explicit permutation name from hlmt variant state.
				if ( !string.IsNullOrEmpty( permutationName ) && TryFindChoice( permutationName, out var explicitIndex ) ) {
					renderer.SetBodyGroup( part.Name, explicitIndex );
					return;
				}

				// 2. Destroyed state: switch to "destroyed"/"broken"/"none" choice, or clear this part's bits to hide it.
				if ( newState >= (int)DestructibleRegionDamageState.Destroyed ) {
					for ( var i = 0; i < DestroyedChoiceNames.Length; i++ ) {
						if ( TryFindChoice( DestroyedChoiceNames[i], out var idx ) ) {
							renderer.SetBodyGroup( part.Name, idx );
							return;
						}
					}

					if ( count > 0 && bit + count <= 64 ) {
						var partMask = (count == 64 ? ulong.MaxValue : (1UL << count) - 1) << bit;
						renderer.BodyGroups &= ~partMask;
					}
					return;
				}

				// 3. Partial damage states (minor/medium/major): pick a matching damaged choice if the model has one.
				var candidates = newState switch {
					(int)DestructibleRegionDamageState.MinorDamage => MinorChoiceNames,
					(int)DestructibleRegionDamageState.MediumDamage => MediumChoiceNames,
					(int)DestructibleRegionDamageState.MajorDamage => MajorChoiceNames,
					_ => null,
				};
				if ( candidates is not null ) {
					for ( var i = 0; i < candidates.Length; i++ ) {
						if ( TryFindChoice( candidates[i], out var idx ) ) {
							renderer.SetBodyGroup( part.Name, idx );
							return;
						}
					}
				}
				return;
			}
			bit += count;
		}
	}

	internal void PlayLocalAttachedEffect( string gameIdent, string modelPath, string effectPath, string marker, bool looping ) {
		SpawnLocalAttachedEffect( gameIdent, modelPath, effectPath, marker, looping );
	}

	GameObject SpawnLocalAttachedEffect( string gameIdent, string modelPath, string effectPath, string marker, bool looping ) {
		if ( !GameObject.IsValid() || string.IsNullOrEmpty( effectPath ) ) return null;

		var frame = MarkerTransform( marker );
		var spawned = HaloExplosiveBarrel.SpawnEffectPrefab( gameIdent, effectPath, frame.Position, frame.Rotation, looping, muteSounds: false, parent: GameObject );
		if ( spawned is null ) return null;

		var def = Definition ?? DestructiblePropCatalog.Find( gameIdent, modelPath );
		if ( def?.Effects.TryGetValue( effectPath, out var meta ) == true && !string.IsNullOrEmpty( meta.LoopingSound ) ) {
			var resources = gameIdent == "halo3"
				? Halo3Sounds.GetLoopingSound( meta.LoopingSound )
				: gameIdent == "halo2"
					? Halo2Mount.Current?.Sounds?.GetLoopingSound( meta.LoopingSound )
					: null;
			if ( resources is not null )
				LevelSoundPoints.AddLoopingSound( spawned, resources, null, Random.Shared );
		}

		_attachedEffects.Add( spawned );
		return spawned;
	}

	internal void DestroyLocal() {
		_destroyed = true;
		ClearAttachedEffects();

		if ( GameObject.Network.Active ) {
			if ( !GameObject.IsProxy ) GameObject.Destroy();
		}
		else {
			GameObject.Destroy();
		}
	}

	void ClearAttachedEffects() {
		for ( var i = 0; i < _attachedEffects.Count; i++ ) {
			if ( _attachedEffects[i].IsValid() ) _attachedEffects[i].Destroy();
		}
		_attachedEffects.Clear();
		_regionLoopEffects.Clear();
	}
}

// Network RPCs for Halo 2 & Halo 3 non-explosive destructible props (supports both networked Sandbox Props and map placements).
public static class HaloDestructiblePropsNet {
	[Rpc.Host]
	public static void ReportNetworkedDamage( GameObject target, float haloPoints, bool areaOfEffect, bool specialDeath, Guid attackerId, string weaponName, Vector3 position, Vector3 direction ) {
		if ( !target.IsValid() ) return;
		var prop = target.GetComponentInParent<HaloDestructibleProp>();
		prop?.ApplyHaloDamage( haloPoints, areaOfEffect, specialDeath, attackerId, weaponName, position, direction );
	}

	[Rpc.Host]
	public static void ReportSceneDamage( Vector3 initialPosition, string gameIdent, string modelPath, float haloPoints, bool areaOfEffect, bool specialDeath, Guid attackerId, string weaponName, Vector3 position, Vector3 direction ) {
		var prop = Game.ActiveScene?.GetSystem<HaloDestructibleProps>()?.FindSceneProp( initialPosition, gameIdent, modelPath );
		prop?.ApplyHaloDamage( haloPoints, areaOfEffect, specialDeath, attackerId, weaponName, position, direction );
	}

	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	public static void BroadcastNetworkedAttachedEffect( GameObject target, string gameIdent, string modelPath, string effectPath, string marker, bool looping ) {
		if ( !target.IsValid() ) return;
		target.GetComponentInParent<HaloDestructibleProp>()?.PlayLocalAttachedEffect( gameIdent, modelPath, effectPath, marker, looping );
	}

	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	public static void BroadcastSceneAttachedEffect( Vector3 initialPosition, string gameIdent, string modelPath, string effectPath, string marker, bool looping ) {
		var prop = Game.ActiveScene?.GetSystem<HaloDestructibleProps>()?.FindSceneProp( initialPosition, gameIdent, modelPath );
		prop?.PlayLocalAttachedEffect( gameIdent, modelPath, effectPath, marker, looping );
	}

	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	public static void BroadcastNetworkedRegionState( GameObject target, string gameIdent, string modelPath, string region, int newState, string permutationName, string loopingEffect, string marker ) {
		if ( !target.IsValid() ) return;
		target.GetComponentInParent<HaloDestructibleProp>()?.ApplyLocalRegionState( gameIdent, modelPath, region, newState, permutationName, loopingEffect, marker );
	}

	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	public static void BroadcastSceneRegionState( Vector3 initialPosition, string gameIdent, string modelPath, string region, int newState, string permutationName, string loopingEffect, string marker ) {
		var prop = Game.ActiveScene?.GetSystem<HaloDestructibleProps>()?.FindSceneProp( initialPosition, gameIdent, modelPath );
		prop?.ApplyLocalRegionState( gameIdent, modelPath, region, newState, permutationName, loopingEffect, marker );
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	public static void BroadcastTransition( string gameIdent, string modelPath, string genericEffect, string specificEffect, bool skipGenericSounds, string damageSound, Vector3 position, Rotation rotation, Vector3 velocity ) {
		var def = DestructiblePropCatalog.Find( gameIdent, modelPath );

		if ( !string.IsNullOrEmpty( genericEffect ) ) {
			HaloExplosiveBarrel.SpawnEffectPrefab( gameIdent, genericEffect, position, rotation, looping: false, muteSounds: skipGenericSounds, parent: null );
			if ( def?.Effects.TryGetValue( genericEffect, out var meta ) == true )
				HaloExplosiveBarrel.SpawnLocalDebris( gameIdent, meta, position, rotation, velocity );
		}

		if ( !string.IsNullOrEmpty( specificEffect ) ) {
			HaloExplosiveBarrel.SpawnEffectPrefab( gameIdent, specificEffect, position, rotation, looping: false, muteSounds: false, parent: null );
			if ( def?.Effects.TryGetValue( specificEffect, out var meta ) == true )
				HaloExplosiveBarrel.SpawnLocalDebris( gameIdent, meta, position, rotation, velocity );
		}

		if ( !string.IsNullOrEmpty( damageSound ) ) {
			var soundPath = $"mount://{gameIdent}/{damageSound}.sound";
			if ( Sandbox.Mounting.Directory.Get( gameIdent )?.GetByPath( soundPath ) is not null && GameResource.Load<SoundEvent>( soundPath ) is { } ev )
				Sandbox.Sound.Play( ev, position );
		}
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	public static void BroadcastShake( string gameIdent, string modelPath, string damageEffectPath, Vector3 epicenter ) {
		var player = PlayerController.FindLocalPlayer();
		if ( !player.IsValid() ) return;
		var def = DestructiblePropCatalog.Find( gameIdent, modelPath );
		if ( def is null || !def.DamageEffects.TryGetValue( damageEffectPath, out var dmg ) ) return;

		var radiusWu = dmg.ShakeRadius > 0 ? dmg.ShakeRadius : dmg.CutoffRadius * 2f;
		if ( !(radiusWu > 0) ) return;
		var distWu = WorldUnits.ToWorldUnits( player.EyeTransform.Position.Distance( epicenter ) );
		if ( distWu >= radiusWu ) return;

		var scale = Math.Clamp( 1f - distWu / radiusWu, 0f, 1f );
		var adapter = new HaloExplosiveBarrel.ShakeAdapter( dmg );
		var dir = (player.EyeTransform.Position - epicenter).Normal;
		var yaw = player.EyeAngles.yaw;

		Halo2.Combat.CameraShake.Apply( adapter, scale );
		Halo2.Combat.CameraShake.Impulse( adapter, dir, yaw, scale );
		Halo.Combat.CameraShake.Apply( adapter, scale );
		Halo.Combat.CameraShake.Impulse( adapter, dir, yaw, scale );
	}

	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	public static void BroadcastDestroyNetworked( GameObject target ) {
		if ( target.IsValid() )
			target.GetComponentInParent<HaloDestructibleProp>()?.DestroyLocal();
	}

	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	public static void BroadcastDestroyScene( Vector3 initialPosition, string gameIdent, string modelPath ) {
		var prop = Game.ActiveScene?.GetSystem<HaloDestructibleProps>()?.FindSceneProp( initialPosition, gameIdent, modelPath );
		prop?.DestroyLocal();
	}
}
